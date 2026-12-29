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
    internal IReadOnlyList<PackImage> Images => _images;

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
            float total = 0f;
            foreach (var token in variants)
            {
                var variant = ObjectValue(token);
                RequireFields(variant, "texture", "weight");
                float weight = Positive(variant["weight"]);
                if (total + weight <= total)
                {
                    throw new InvalidDataException($"{variant.Path} / 구분할 수 없는 변형 가중치입니다.");
                }
                total += weight;
                _images.Add(loader.VariantImage(definition.Key, variant));
                // 0은 기본 Sprite다. 팩의 PNG는 목록에 추가한 순서대로 1부터 참조한다.
                _variants.Add(new FloorVariantElement { PackTextureIndex = _images.Count, Weight = weight });
            }
        }
        catch (Exception error)
        {
            throw new InvalidDataException($"{definition.Source} ({definition.Key}) / {error.Message}", error);
        }
    }

    private readonly Dictionary<int, string> _names = new();

    internal void AppendTo(ref WorldGenerationConfigData config)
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
        float total = 0f;
        foreach (var existing in floor.Biomes) total += existing.SelectionWeight;
        foreach (var entry in _biomes)
        {
            if (!float.IsFinite(total + entry.SelectionWeight) || total + entry.SelectionWeight <= total)
            {
                throw new InvalidDataException($"{_names[entry.Id]} / 구분할 수 없는 바이옴 가중치입니다.");
            }
            total += entry.SelectionWeight;
            var biome = entry;
            biome.VariantStart += insertion;
            floor.Biomes.Add(biome);
        }
        floor.Variants.InsertRange(insertion, _variants);
        if (floor.Settings.CornerTiles.IsConfigured)
        {
            floor.Settings.CornerTiles.VariantStart += _variants.Count;
        }
        AppendWeights(ref config);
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
