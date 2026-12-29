using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using UnityEngine;
using static PackFields;

/// <summary>외부 바닥 정의를 기본 바이옴 뒤, 기존 코너 타일 앞에 추가한다. 모든 번호는 현재 World에서만 유효하다.</summary>
internal sealed class PackBiomes
{
    private const int MaxVariants = 512;
    private readonly Dictionary<int, Dictionary<int, float>> _weightsByTile = new();
    private readonly List<FloorBiomeElement> _biomes = new();
    private readonly List<FloorVariantElement> _variants = new();
    private readonly List<PackImage> _images = new();
    private readonly List<string> _selectionLocations = new();
    private readonly List<string> _variantLocations = new();
    private readonly Dictionary<int, string> _names = new();
    internal IReadOnlyList<PackImage> Images => _images;
    internal IReadOnlyList<string> Warnings { get; private set; } = Array.Empty<string>();
    internal string DisplayName(int id) => _names.GetValueOrDefault(id);

    internal void Add(LocalContentLoader loader, ContentDefinition definition, int id)
    {
        var row = loader.Definition(definition.Key);
        try
        {
            RequireFields(row, "id", "displayName", "selectionWeight", "floorVariants", "resources?");
            if (row["resources"] != null)
            {
                foreach (var entry in ArrayField(row, "resources"))
                {
                    var rule = ObjectValue(entry);
                    RequireFields(rule, "resource", "weight");
                    int tile = loader.ResourceTile(rule["resource"]);
                    if (!_weightsByTile.TryGetValue(tile, out var weights))
                    {
                        _weightsByTile.Add(tile, weights = new Dictionary<int, float>());
                    }
                    if (!weights.TryAdd(id, NumberInRange(rule["weight"], 0, 1)))
                    {
                        throw new InvalidDataException($"{Location(entry)} / 중복 자원 가중치");
                    }
                }
            }
            string name = Label(row["displayName"], default(FixedString128Bytes).Capacity);
            var variants = ArrayField(row, "floorVariants");
            if (variants.Count == 0 || _variants.Count + variants.Count > MaxVariants)
            {
                throw new InvalidDataException($"{FieldLocation(row, "floorVariants")} / 각 바이옴에 최소 한 장, 외부 전체 {MaxVariants}장까지 허용합니다.");
            }
            _biomes.Add(new FloorBiomeElement
            {
                Id = id, SelectionWeight = Positive(row["selectionWeight"]),
                VariantStart = _variants.Count, VariantCount = variants.Count
            });
            _names.Add(id, name);
            string source = $"{definition.Key} / manifest.json";
            _selectionLocations.Add($"{source} / {FieldLocation(row, "selectionWeight")}");
            foreach (var token in variants)
            {
                var variant = ObjectValue(token);
                RequireFields(variant, "texture", "weight");
                float weight = Positive(variant["weight"]);
                _images.Add(loader.VariantImage(definition.Key, variant));
                _variantLocations.Add($"{source} / {FieldLocation(variant, "weight")}");
                // 0은 기본 Sprite다. 팩의 PNG는 목록에 추가한 순서대로 1부터 참조한다.
                _variants.Add(new FloorVariantElement { PackTextureIndex = _images.Count, Weight = weight });
            }
        }
        catch (Exception error)
        {
            throw new InvalidDataException($"{definition.Source} ({definition.Key}) / {error.Message}", error);
        }
    }

    internal void AppendTo(ref WorldGenerationConfigData config, ContentCatalog catalog)
    {
        var floor = config.Floor;
        int insertion = floor.Settings.CornerTiles.IsConfigured ? floor.Settings.CornerTiles.VariantStart : floor.Variants.Count;
        // 바닥 텍스처 배열은 바이옴 변형만 담는다. 앞쪽 전환 변형과 뒤쪽 코너 타일은 레이어 수에서 뺀다.
        int layers = insertion - floor.Settings.TransitionVariantCount + _variants.Count;
        if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null &&
            (layers > SystemInfo.maxTextureArraySlices || layers > SystemInfo.maxTextureSize))
        {
            throw new InvalidDataException($"바닥 변형 {layers}개가 그래픽 장치 한도를 초과했습니다.");
        }
        foreach (var entry in _biomes)
        {
            var biome = entry;
            biome.VariantStart += insertion;
            floor.Biomes.Add(biome);
        }
        DiagnoseWeights(floor.Biomes, catalog);
        floor.Variants.InsertRange(insertion, _variants);
        if (floor.Settings.CornerTiles.IsConfigured)
        {
            floor.Settings.CornerTiles.VariantStart += _variants.Count;
        }
        AppendWeights(ref config);
    }

    // 같은 팩과 시드로 저장한 지형을 보존하기 위해 선택할 수 없는 행도 순서와 원래 가중치를 유지한다.
    // 모든 외부 팩을 더해야 앞선 팩과 기본 바이옴의 실제 추첨 간격도 정해진다.
    private void DiagnoseWeights(List<FloorBiomeElement> biomes, ContentCatalog catalog)
    {
        var warnings = new List<string>();
        int baseCount = biomes.Count - _biomes.Count;
        var edges = new float[Math.Max(biomes.Count, _variants.Count) + 1];
        for (int i = 0; i < biomes.Count; i++)
        {
            edges[i + 1] = edges[i] + biomes[i].SelectionWeight;
        }
        if (!float.IsFinite(edges[biomes.Count]))
        {
            throw new InvalidDataException("바이옴 가중치 합계가 단정밀도 범위를 벗어났습니다.");
        }
        for (int i = 0; i < biomes.Count; i++)
        {
            string warning = WeightWarning(edges, i, biomes.Count);
            if (warning == null) continue;
            string location;
            if (i < baseCount)
            {
                int entry = catalog.ResolveId(ContentKindEnum.Biome, biomes[i].Id, WorldGenerationConfigLoader.DefaultResourcePath);
                location = $"{catalog[entry].Key} / WorldGenerationConfig.json / floor.biomes[{i}].selectionWeight";
            }
            else
            {
                location = _selectionLocations[i - baseCount];
            }
            warnings.Add($"{location} / {warning}");
        }

        for (int i = 0; i < _biomes.Count; i++)
        {
            var biome = _biomes[i];
            for (int j = 0; j < biome.VariantCount; j++)
            {
                edges[j + 1] = edges[j] + _variants[biome.VariantStart + j].Weight;
            }
            for (int j = 0; j < biome.VariantCount; j++)
            {
                string warning = WeightWarning(edges, j, biome.VariantCount);
                if (warning != null)
                {
                    warnings.Add($"{_variantLocations[biome.VariantStart + j]} / {warning}");
                }
            }
        }
        Warnings = warnings.AsReadOnly();
    }

    private static string WeightWarning(float[] edges, int index, int count)
    {
        float start = edges[index];
        float end = edges[index + 1];
        if (start == end)
        {
            return $"WEIGHT_PRECISION / 단정밀도 누적합 {start:G9}이 증가하지 않습니다. 가중치 비율을 조절하세요.";
        }
        if (FloorBiomeSampler.CountDraws(start, end, edges[count], index == count - 1) == 0)
        {
            return $"WEIGHT_UNREACHABLE / 24비트 추첨값이 [{start:G9}, {end:G9})에 없습니다. 이 행의 비율을 높이세요.";
        }
        return null;
    }

    // 외부 광맥과 유체원까지 등록한 후 설정이 있는 자원만 바이옴 순서의 연속 구간으로 변환한다. 미지정 바이옴은 원래 가중치를 쓴다.
    private void AppendWeights(ref WorldGenerationConfigData config)
    {
        if (_weightsByTile.Count == 0) return;
        var values = new List<BiomeResourceWeightElement>();
        int matched = 0;
        for (int i = 0; i < config.Resources.Count; i++)
        {
            var resource = config.Resources[i];
            if (!_weightsByTile.TryGetValue(resource.TileId, out var weights)) continue;
            matched++;
            resource.BiomeWeightOffset = values.Count + 1;
            foreach (var biome in config.Floor.Biomes)
            {
                float weight = weights.GetValueOrDefault(biome.Id, resource.Weight);
                resource.MaxBiomeWeight = Math.Max(resource.MaxBiomeWeight, weight);
                values.Add(new BiomeResourceWeightElement { Weight = weight });
            }
            config.Resources[i] = resource;
        }
        if (matched != _weightsByTile.Count)
        {
            throw new InvalidDataException("바이옴 가중치에 광맥 또는 유체원이 없는 자원이 포함되어 있습니다.");
        }
        config.BiomeWeights = values;
    }
}
