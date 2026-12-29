using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Collections;
using UnityEngine;

/// <summary>로더의 검증 성공 결과를 게시 단계로 전달하는 값. 게시 API는 월드/자원 값과 바닥 설정을 검사하며 바닥 목록의 항목/범위 검증은 로더가 담당한다.</summary>
public struct WorldGenerationConfigData
{
    public uint WorldSeed;
    public int InitialChunkSize;
    public List<ResourceGenerationConfigElement> Resources;
    public List<BiomeResourceWeightElement> BiomeWeights;
    public WorldGenerationConfigLoader.FloorGenerationDefinition Floor;
}

/// <summary>
/// 역할·목적: Resources의 월드/자원/바닥 JSON을 검증해 시드·초기 청크 범위·가중치/변형 목록을 ECS에 게시한다.
/// 입력·출력: JSON DTO를 검증된 managed 목록/바닥 정의로 바꾸며 오류는 로그와 false로 반환한다. 게시 함수는 새 설정 엔티티와 버퍼를 만든다.
/// 이용: WorldGenerationConfigLoadSystem(Initialization)이 호출하고 청크·자원 생성/바닥 선택은 ECS 상태를 읽는다.
/// 수명·소유권: DTO/목록은 게시 전 입력이다. 게시 시점·중복/World 수명은 호출자가 소유하며 런타임 공간/실물은 로더가 만들지 않는다.
/// </summary>
public static class WorldGenerationConfigLoader
{
    public const string DefaultResourcePath = "Config/WorldGenerationConfig";

    /// <summary>월드 시드·초기 청크 크기·자원/바닥 입력의 최상위 JSON DTO. ECS에 부착하는 상태가 아니다.</summary>
    [Serializable]
    public class WorldGenerationConfigFile
    {
        public uint worldSeed;
        public int initialChunkSize;
        public List<ResourceGenerationConfigData> configs;
        public FloorGenerationConfigData floor;
    }

    [Serializable]
    public class ResourceGenerationConfigData
    {
        public int itemId;
        public int fluidId;
        public bool isLake;
        public float weight;
        public int minPatchRadius;
        public int maxPatchRadius;
        public float cellFillChance;
        public string atlasResourcePath;
        public int minAmount;
        public int maxAmount;
    }

    /// <summary>바이옴 구역·경계 노이즈/전이 폭·기본/전이 변형 목록의 JSON 입력. 실제 셀 선택/렌더 객체는 포함하지 않는다.</summary>
    [Serializable]
    public class FloorGenerationConfigData
    {
        public int biomeRegionSizeInChunks;
        public int transitionWidthInChunks;
        public float boundaryNoiseScaleInCells;
        public float boundaryNoiseAmplitudeInCells;
        public float nearBiomePreferenceExponent;
        public List<FloorVariantConfigData> transitionFloorVariants;
        public List<FloorBiomeConfigData> biomes;
        public FloorCornerTileConfigData cornerTiles;
    }

    [Serializable]
    public class FloorCornerTileConfigData
    {
        public int grassBiomeId;
        public int dirtBiomeId;
        public List<string> spriteResourcePaths;
    }

    /// <summary>바이옴 ID·가중치·바닥 변형의 파싱 입력. 게시 시 평탄한 변형 목록의 시작/길이로 변환한다.</summary>
    [Serializable]
    public class FloorBiomeConfigData
    {
        public int biomeId;
        public float selectionWeight;
        public List<FloorVariantConfigData> floorVariants;
    }

    /// <summary>가중 변형 구간에 들어가는 바닥 Sprite Resources 경로와 선택 가중치다.</summary>
    [Serializable]
    public class FloorVariantConfigData
    {
        public string spriteResourcePath;
        public float weight;
    }

    /// <summary>검증 후 게시 전의 바닥 설정·바이옴·변형 목록. managed 값이며 PublishConfig가 World 버퍼로 복사한다.</summary>
    public sealed class FloorGenerationDefinition
    {
        public FloorGenerationSettings Settings;
        public List<FloorBiomeElement> Biomes;
        public List<FloorVariantElement> Variants;
    }

    public static bool TryLoadConfigFromResources(
        string resourcePath,
        out WorldGenerationConfigData result, IReadOnlyDictionary<int, ItemIndex> itemIds = null)
    {
        result = default;

        try
        {
            TextAsset asset = Resources.Load<TextAsset>(resourcePath);
            if (asset == null)
            {
                Debug.LogError($"[WorldGenerationConfigLoader] Config asset not found at Resources/{resourcePath}");
                return false;
            }

            return TryParseAndValidateJson(asset.text, itemIds, out result);
        }
        catch (Exception exception)
        {
            result = default;
            Debug.LogError($"[WorldGenerationConfigLoader] Failed to read config at '{resourcePath}': {exception.Message}");
            return false;
        }
    }

    /// <summary>모든 JSON 검증을 통과한 경우에만 결과를 완성한다. 실패 결과는 default다.</summary>
    public static bool TryParseAndValidateJson(
        string jsonText, IReadOnlyDictionary<int, ItemIndex> itemIds,
        out WorldGenerationConfigData result)
    {
        result = default;

        if (string.IsNullOrEmpty(jsonText))
        {
            Debug.LogError("[WorldGenerationConfigLoader] Config json text is empty.");
            return false;
        }

        WorldGenerationConfigFile configFile;
        try
        {
            if (!TryValidateConfigTokens(JObject.Parse(jsonText), out string tokenError))
            {
                Debug.LogError($"[WorldGenerationConfigLoader] {tokenError}");
                return false;
            }
            configFile = JsonUtility.FromJson<WorldGenerationConfigFile>(jsonText);
        }
        catch (Exception ex)
        {
            Debug.LogError($"[WorldGenerationConfigLoader] Failed to deserialize json: {ex.Message}");
            return false;
        }

        if (configFile == null)
        {
            Debug.LogError("[WorldGenerationConfigLoader] Deserialized config file object is null.");
            return false;
        }

        if (!TryValidateWorldSettings(configFile.worldSeed, configFile.initialChunkSize, out string settingsError))
        {
            Debug.LogError($"[WorldGenerationConfigLoader] {settingsError}");
            return false;
        }

        if (configFile.configs == null || configFile.configs.Count == 0)
        {
            Debug.LogError("[WorldGenerationConfigLoader] Configs list is null or empty.");
            return false;
        }

        var validatedList = new List<ResourceGenerationConfigElement>(configFile.configs.Count);
        var seenTypes = new HashSet<ItemIndex>();
        var seenFluids = new HashSet<int>();

        foreach (var entry in configFile.configs)
        {
            if (entry == null)
            {
                Debug.LogError("[WorldGenerationConfigLoader] Config entry is null.");
                return false;
            }

            ItemIndex type = ItemIndex.None;
            if (entry.fluidId == 0)
            {
                try
                {
                    type = ItemConfigInitSystem.ResolveItemId(entry.itemId, itemIds);
                }
                catch (ArgumentException error)
                {
                    Debug.LogError($"[WorldGenerationConfigLoader] {error.Message}");
                    return false;
                }
            }

            bool first = entry.fluidId == 0 ? seenTypes.Add(type) : seenFluids.Add(entry.fluidId);
            if (!first)
            {
                Debug.LogError($"[WorldGenerationConfigLoader] Duplicate resource entry: item {entry.itemId}, fluid {entry.fluidId}.");
                return false;
            }

            string path = entry.atlasResourcePath;
            if (path != null && Encoding.UTF8.GetByteCount(path) > FixedString128Bytes.UTF8MaxLengthInBytes)
            {
                Debug.LogError("[WorldGenerationConfigLoader] Resource atlasResourcePath is too long.");
                return false;
            }
            var element = new ResourceGenerationConfigElement(type, entry.weight, entry.minPatchRadius,
                entry.maxPatchRadius, entry.cellFillChance, entry.minAmount, entry.maxAmount)
            {
                FluidId = entry.fluidId,
                IsLake = entry.isLake,
                AtlasResourcePath = path == null ? default : new FixedString128Bytes(path)
            };
            if (!TryValidateResourceParameters(element, out string resourceError))
            {
                Debug.LogError($"[WorldGenerationConfigLoader] {resourceError}");
                return false;
            }
            validatedList.Add(element);
        }

        if (!TryValidateFloor(configFile.floor, out FloorGenerationDefinition validatedFloor))
        {
            return false;
        }

        result = new WorldGenerationConfigData
        {
            WorldSeed = configFile.worldSeed,
            InitialChunkSize = configFile.initialChunkSize > 0
                ? configFile.initialChunkSize
                : GameConstants.DefaultInitialChunkSize,
            Resources = validatedList,
            Floor = validatedFloor
        };
        return true;
    }

    private static bool TryValidateFloor(FloorGenerationConfigData config, out FloorGenerationDefinition floor)
    {
        floor = null;
        if (config == null)
        {
            Debug.LogError("[WorldGenerationConfigLoader] Invalid floor generation parameters.");
            return false;
        }

        var settings = new FloorGenerationSettings
        {
            GeneratorVersion = WorldGeneratorVersions.Current,
            BiomeRegionSizeInChunks = config.biomeRegionSizeInChunks,
            TransitionWidthInChunks = config.transitionWidthInChunks,
            BoundaryNoiseScaleInCells = config.boundaryNoiseScaleInCells,
            BoundaryNoiseAmplitudeInCells = config.boundaryNoiseAmplitudeInCells,
            NearBiomePreferenceExponent = config.nearBiomePreferenceExponent
        };
        if (!TryValidateFloorSettings(settings, out string floorError))
        {
            Debug.LogError($"[WorldGenerationConfigLoader] {floorError}");
            return false;
        }

        if (config.biomes == null || config.biomes.Count == 0 ||
            config.transitionFloorVariants == null || config.transitionFloorVariants.Count == 0)
        {
            Debug.LogError("[WorldGenerationConfigLoader] Floor biomes and transition variants are required.");
            return false;
        }

        var variants = new List<FloorVariantElement>();
        if (!TryAddVariants(config.transitionFloorVariants, "Transition", variants))
        {
            return false;
        }

        var biomes = new List<FloorBiomeElement>(config.biomes.Count);
        var ids = new HashSet<int>();
        float totalWeight = 0f;
        foreach (FloorBiomeConfigData biome in config.biomes)
        {
            if (biome == null)
            {
                Debug.LogError("[WorldGenerationConfigLoader] Floor biome entry is null.");
                return false;
            }
            int id = biome.biomeId;
            if (!ConfigIdUtility.IsInCategory(id, ConfigIdUtility.FloorBiomeCategory) ||
                !ids.Add(id) || !IsPositiveFinite(biome.selectionWeight))
            {
                Debug.LogError("[WorldGenerationConfigLoader] Invalid or duplicate floor biome id/weight.");
                return false;
            }

            int start = variants.Count;
            if (!TryAddVariants(biome.floorVariants, $"Biome {id}", variants))
            {
                return false;
            }

            biomes.Add(new FloorBiomeElement
            {
                Id = id,
                SelectionWeight = biome.selectionWeight,
                VariantStart = start,
                VariantCount = variants.Count - start
            });
            totalWeight += biome.selectionWeight;
        }

        if (!IsPositiveFinite(totalWeight))
        {
            Debug.LogError("[WorldGenerationConfigLoader] Floor biome total weight is invalid.");
            return false;
        }

        settings.TransitionVariantCount = config.transitionFloorVariants.Count;
        if (config.cornerTiles != null &&
            !TryAddCornerTiles(config.cornerTiles, biomes, variants, out settings.CornerTiles))
        {
            return false;
        }
        floor = new FloorGenerationDefinition
        {
            Settings = settings,
            Biomes = biomes,
            Variants = variants
        };
        return true;
    }

    private static bool TryAddCornerTiles(FloorCornerTileConfigData source, List<FloorBiomeElement> biomes,
        List<FloorVariantElement> variants, out FloorBiomeCornerTiles cornerTiles)
    {
        cornerTiles = new FloorBiomeCornerTiles
        {
            GrassBiomeIndex = biomes.FindIndex(biome => biome.Id == source.grassBiomeId),
            DirtBiomeIndex = biomes.FindIndex(biome => biome.Id == source.dirtBiomeId),
            VariantStart = variants.Count
        };
        int tileCount = source.spriteResourcePaths?.Count ?? 0;
        if (!HasValidCornerTileLayout(cornerTiles, biomes.Count, variants.Count + (long)tileCount))
        {
            Debug.LogError("[WorldGenerationConfigLoader] Floor corner tiles require a distinct grass and dirt biome pair and 14 Sprite paths.");
            return false;
        }

        foreach (string spritePath in source.spriteResourcePaths)
        {
            if (!IsValidFloorSpritePath(spritePath))
            {
                Debug.LogError($"[WorldGenerationConfigLoader] Invalid or missing floor corner Sprite: '{spritePath}'.");
                return false;
            }
            variants.Add(new FloorVariantElement { SpriteResourcePath = spritePath, Weight = 1f });
        }
        return true;
    }

    private static bool HasValidCornerTileLayout(in FloorBiomeCornerTiles tiles, int biomeCount, long variantCount)
    {
        return !tiles.IsConfigured ||
            (tiles.GrassBiomeIndex >= 0 && tiles.GrassBiomeIndex < biomeCount &&
             tiles.DirtBiomeIndex >= 0 && tiles.DirtBiomeIndex < biomeCount &&
             tiles.GrassBiomeIndex != tiles.DirtBiomeIndex && tiles.VariantStart > 0 &&
             (long)tiles.VariantStart + FloorBiomeCornerTiles.MixedTileCount == variantCount);
    }

    private static bool TryAddVariants(List<FloorVariantConfigData> source, string owner, List<FloorVariantElement> target)
    {
        if (source == null || source.Count == 0)
        {
            Debug.LogError($"[WorldGenerationConfigLoader] {owner} has no floor variants.");
            return false;
        }

        float totalWeight = 0f;
        foreach (FloorVariantConfigData variant in source)
        {
            if (variant == null)
            {
                Debug.LogError($"[WorldGenerationConfigLoader] Invalid floor variant or missing Sprite for {owner}: ''.");
                return false;
            }
            if (!IsPositiveFinite(variant.weight) || !IsValidFloorSpritePath(variant.spriteResourcePath))
            {
                Debug.LogError($"[WorldGenerationConfigLoader] Invalid floor variant or missing Sprite for {owner}: '{variant.spriteResourcePath}'.");
                return false;
            }

            totalWeight += variant.weight;
            target.Add(new FloorVariantElement { SpriteResourcePath = variant.spriteResourcePath, Weight = variant.weight });
        }

        if (!IsPositiveFinite(totalWeight))
        {
            Debug.LogError($"[WorldGenerationConfigLoader] {owner} floor variant total weight is invalid.");
            return false;
        }
        return true;
    }

    private static bool IsValidFloorSpritePath(string path) =>
        !string.IsNullOrWhiteSpace(path) && Encoding.UTF8.GetByteCount(path) <= FixedString128Bytes.UTF8MaxLengthInBytes &&
        Resources.Load<Sprite>(path) != null;

    private static bool IsPositiveFinite(float value) => value > 0f && !float.IsNaN(value) && !float.IsInfinity(value);
    private static bool IsNonNegativeFinite(float value) => value >= 0f && !float.IsNaN(value) && !float.IsInfinity(value);

    private static bool TryValidateConfigTokens(JObject config, out string error)
    {
        if (!TryValidateIntegerToken(config["initialChunkSize"], "initialChunkSize", out error))
            return false;

        if (config["configs"] is JArray resources)
        {
            foreach (JToken token in resources)
            {
                if (token is not JObject resource)
                    continue;
                bool item = resource["itemId"] != null;
                bool fluid = resource["fluidId"] != null;
                if (item == fluid)
                {
                    error = "Resource requires exactly one of itemId and fluidId.";
                    return false;
                }
                if (fluid ? resource["isLake"]?.Type != JTokenType.Boolean : resource["isLake"] != null)
                {
                    error = "fluidId 행에만 isLake를 불리언으로 지정해야 합니다.";
                    return false;
                }
                if (fluid && (resource["minAmount"] != null || resource["maxAmount"] != null))
                {
                    error = "Resource fluidId entries omit the finite amount range.";
                    return false;
                }
                if (resource["weight"]?.Type is not (JTokenType.Integer or JTokenType.Float) ||
                    resource["cellFillChance"]?.Type is not (JTokenType.Integer or JTokenType.Float))
                {
                    error = "Resource weight and cellFillChance must be numeric.";
                    return false;
                }
                if (!TryValidateIntegerToken(resource["fluidId"], "fluidId", out error) ||
                    !TryValidateIntegerToken(resource["itemId"], "itemId", out error) ||
                    !TryValidateIntegerToken(resource["minPatchRadius"], "minPatchRadius", out error) ||
                    !TryValidateIntegerToken(resource["maxPatchRadius"], "maxPatchRadius", out error) ||
                    !TryValidateIntegerToken(resource["minAmount"], "minAmount", out error) ||
                    !TryValidateIntegerToken(resource["maxAmount"], "maxAmount", out error))
                    return false;
            }
        }

        if (config["floor"] is JObject floor)
        {
            if (!TryValidateIntegerToken(floor["biomeRegionSizeInChunks"], "biomeRegionSizeInChunks", out error) ||
                !TryValidateIntegerToken(floor["transitionWidthInChunks"], "transitionWidthInChunks", out error))
                return false;

            if (floor["biomes"] is JArray biomes)
            {
                foreach (var biome in biomes)
                {
                    if (biome is JObject entry && !TryValidateIntegerToken(entry["biomeId"], "biomeId", out error))
                        return false;
                }
            }
            if (floor["cornerTiles"] is JObject cornerTiles &&
                (!TryValidateIntegerToken(cornerTiles["grassBiomeId"], "grassBiomeId", out error) ||
                 !TryValidateIntegerToken(cornerTiles["dirtBiomeId"], "dirtBiomeId", out error)))
                return false;
        }

        error = null;
        return true;
    }

    private static bool TryValidateIntegerToken(JToken token, string fieldName, out string error)
    {
        // 누락 시의 기존 DTO 값은 유지하되 JsonUtility의 숫자 변환으로 범위 밖 입력을 보정하지 않는다.
        if (token == null)
        {
            error = null;
            return true;
        }
        if (token.Type == JTokenType.Integer && int.TryParse(token.ToString(), out _))
        {
            error = null;
            return true;
        }
        error = $"{fieldName} must be an integer within the int range.";
        return false;
    }

    // 새 게임을 확정한 시작 화면만 게이트를 열기 직전에 호출한다. 복원은 저장한 시드를 별도 World에 설치한다.
    internal static bool TrySetNewGameSeed(EntityManager manager, Entity gate, uint seed, out string error)
    {
        using var gates = manager.CreateEntityQuery(ComponentType.ReadOnly<GameSessionStartPending>());
        using var ready = manager.CreateEntityQuery(ComponentType.ReadOnly<PrefabDatabaseReady>());
        using var generation = manager.CreateEntityQuery(ComponentType.ReadWrite<ResourceGenerationSettings>());
        using var trackers = manager.CreateEntityQuery(ComponentType.ReadOnly<GeneratedChunkTracker>());
        using var blocked = manager.CreateEntityQuery(new EntityQueryDesc
        {
            Any = new[]
            {
                ComponentType.ReadOnly<SimulationFatalError>(),
                ComponentType.ReadOnly<GameBootstrapRequest>(),
                ComponentType.ReadOnly<GameBootstrapState>(),
                ComponentType.ReadOnly<ResourceNode>()
            }
        });
        if (gates.CalculateEntityCount() != 1 || gates.GetSingletonEntity() != gate ||
            ready.CalculateEntityCount() != 1 || generation.CalculateEntityCount() != 1 ||
            trackers.CalculateEntityCount() != 1 || !blocked.IsEmptyIgnoreFilter)
        {
            error = "시드는 시작 대기 중인 새 월드에서만 설정할 수 있습니다.";
            return false;
        }

        var tracker = trackers.GetSingleton<GeneratedChunkTracker>();
        if (!tracker.Map.IsCreated || !tracker.Pending.IsCreated || tracker.Map.Count() != 0 || tracker.Pending.Count() != 0)
        {
            error = "청크 생성을 시작한 월드의 시드는 바꿀 수 없습니다.";
            return false;
        }
        Entity entity = generation.GetSingletonEntity();
        var settings = manager.GetComponentData<ResourceGenerationSettings>(entity);
        if (!TryValidateWorldSettings(seed, settings.InitialChunkSize, out error)) return false;
        settings.WorldSeed = seed;
        manager.SetComponentData(entity, settings);
        return true;
    }

    public static bool TryValidateWorldSettings(uint worldSeed, int initialChunkSize, out string error)
    {
        if (worldSeed == 0)
        {
            error = "WorldSeed cannot be 0. WorldSeed must be a positive integer >= 1.";
            return false;
        }
        if (initialChunkSize < 0 || initialChunkSize > GameConstants.MaxInitialChunkSize)
        {
            error = $"initialChunkSize must be between 0 and {GameConstants.MaxInitialChunkSize}; 0 uses the existing default.";
            return false;
        }
        error = null;
        return true;
    }

    internal static bool TryValidateResourceParameters(in ResourceGenerationConfigElement config, out string error)
    {
        string owner = config.IsFluidSource ? $"fluidId {config.FluidId}" : config.ResourceType.ToString();
        if ((config.FluidId != 0 && !ConfigIdUtility.IsInCategory(config.FluidId, ConfigIdUtility.FluidCategory)) ||
            (config.ResourceType == ItemIndex.None) != config.IsFluidSource)
        {
            error = $"Invalid resource identity for {owner}.";
            return false;
        }
        if (config.IsLake && (!config.IsFluidSource || config.PackSeed != 0 ||
            config.MinPatchRadius < 3 || config.CellFillChance != 1f))
        {
            error = $"{owner}의 isLake는 최소 반경 3 이상, cellFillChance 1인 기본 유체원만 지원합니다.";
            return false;
        }
        if (!TryValidatePatch(config.Patch, owner, out error))
        {
            return false;
        }
        if (config.IsFluidSource)
        {
            if (config.MinAmount != 0 || config.MaxAmount != 0)
            {
                error = $"A fluid source omits finite amounts: '{owner}'.";
                return false;
            }
            return TryValidateResourceAtlas(config.AtlasResourcePath, owner, out error);
        }
        if (!ResourceGenerationConfigLookupUtility.IsAmountRangeSupported(config.MinAmount, config.MaxAmount))
        {
            error = $"Invalid amount for type '{config.ResourceType}': min={config.MinAmount}, max={config.MaxAmount}. Must satisfy 1 <= min <= max < {int.MaxValue}.";
            return false;
        }
        return true;
    }

    private static bool TryValidatePatch(in ResourcePatchSettings patch, string owner, out string error)
    {
        if (!IsNonNegativeFinite(patch.Weight) || patch.Weight > 1f)
        {
            error = $"Invalid weight for type '{owner}': {patch.Weight}. Must be finite and between 0.0 and 1.0.";
            return false;
        }
        if (!ResourceGenerationConfigLookupUtility.IsPatchRadiusSupported(patch.MinRadius, patch.MaxRadius))
        {
            error = $"Invalid patch radius for type '{owner}': min={patch.MinRadius}, max={patch.MaxRadius}. Must satisfy 0 <= min <= max <= {GameConstants.MaxResourcePatchRadius}.";
            return false;
        }
        if (!IsNonNegativeFinite(patch.CellFillChance) || patch.CellFillChance > 1f)
        {
            error = $"Invalid cellFillChance for type '{owner}': {patch.CellFillChance}. Must be finite and between 0.0 and 1.0.";
            return false;
        }
        error = null;
        return true;
    }

    private static bool TryValidateFloorSettings(in FloorGenerationSettings settings, out string error)
    {
        if (!WorldGeneratorVersions.IsSupported(settings.GeneratorVersion))
        {
            error = $"Unsupported world generator version: {(int)settings.GeneratorVersion}.";
            return false;
        }
        if (settings.BiomeRegionSizeInChunks <= 0 ||
            settings.TransitionWidthInChunks < 0 || settings.TransitionWidthInChunks > settings.BiomeRegionSizeInChunks ||
            !IsPositiveFinite(settings.BoundaryNoiseScaleInCells) ||
            !IsNonNegativeFinite(settings.BoundaryNoiseAmplitudeInCells) ||
            !IsPositiveFinite(settings.NearBiomePreferenceExponent))
        {
            error = "Invalid floor generation parameters.";
            return false;
        }
        if (!FloorBiomeSampler.HasSafeCoordinateConversions(settings))
        {
            error = "Invalid floor generation parameters: noise or biome coordinates exceed the int conversion range.";
            return false;
        }
        error = null;
        return true;
    }

    public static bool TryValidatePreRegisteredConfig(EntityManager entityManager, Entity entity, out string error)
    {
        if (!entityManager.HasComponent<ResourceGenerationSettings>(entity))
        {
            error = "Pre-registered world configuration is missing resource settings.";
            return false;
        }
        if (!TryReadCompleteConfig(entityManager, entity, out var resources, out var biomes, out var variants))
        {
            error = "Pre-registered world configuration is missing resource or floor data.";
            return false;
        }
        var settings = entityManager.GetComponentData<ResourceGenerationSettings>(entity);
        if (!TryValidateWorldSettings(settings.WorldSeed, settings.InitialChunkSize, out error))
            return false;
        var identities = new HashSet<(ItemIndex, int)>();
        for (int i = 0; i < resources.Length; i++)
        {
            if (!TryValidatePublishedResource(entityManager, resources[i], identities, out error))
                return false;
        }
        var installed = entityManager.HasBuffer<BiomeResourceWeightElement>(entity)
            ? entityManager.GetBuffer<BiomeResourceWeightElement>(entity, true) : default;
        if (!ValidateWeightLayout(resources, installed, biomes.Length, out error)) return false;
        var floorSettings = entityManager.GetComponentData<FloorGenerationSettings>(entity);
        if (!TryValidateFloorSettings(floorSettings, out error))
            return false;

        var cornerTiles = floorSettings.CornerTiles;
        if (!HasValidCornerTileLayout(cornerTiles, biomes.Length, variants.Length))
        {
            error = "Pre-registered floor corner tiles have an invalid range or biome pair.";
            return false;
        }

        int variantCount = cornerTiles.IsConfigured ? cornerTiles.VariantStart : variants.Length;
        if (floorSettings.TransitionVariantCount < 0 || floorSettings.TransitionVariantCount > variantCount ||
            (floorSettings.TransitionWidthInChunks > 0 && floorSettings.TransitionVariantCount == 0))
        {
            error = "Pre-registered floor transition variants have an invalid range.";
            return false;
        }

        for (int i = 0; i < biomes.Length; i++)
        {
            var biome = biomes[i];
            long variantEnd = (long)biome.VariantStart + biome.VariantCount;
            if (biome.VariantStart < 0 || biome.VariantCount <= 0 || variantEnd > variantCount)
            {
                error = $"Pre-registered floor biome '{biome.Id}' has an invalid variant range.";
                return false;
            }
        }

        error = null;
        return true;
    }

    private static bool TryReadCompleteConfig(EntityManager entityManager, Entity entity,
        out DynamicBuffer<ResourceGenerationConfigElement> resources, out DynamicBuffer<FloorBiomeElement> biomes,
        out DynamicBuffer<FloorVariantElement> variants)
    {
        resources = default;
        biomes = default;
        variants = default;
        if (!entityManager.HasComponent<FloorGenerationSettings>(entity) ||
            !entityManager.HasBuffer<ResourceGenerationConfigElement>(entity) ||
            !entityManager.HasBuffer<FloorBiomeElement>(entity) ||
            !entityManager.HasBuffer<FloorVariantElement>(entity))
        {
            return false;
        }
        resources = entityManager.GetBuffer<ResourceGenerationConfigElement>(entity, true);
        if (resources.IsEmpty)
        {
            return false;
        }
        biomes = entityManager.GetBuffer<FloorBiomeElement>(entity, true);
        if (biomes.IsEmpty)
        {
            return false;
        }
        variants = entityManager.GetBuffer<FloorVariantElement>(entity, true);
        return !variants.IsEmpty;
    }

    public static Entity PublishConfig(EntityManager entityManager, in WorldGenerationConfigData config)
    {
        uint worldSeed = config.WorldSeed;
        int initialChunkSize = config.InitialChunkSize;
        var elements = config.Resources;
        var floor = config.Floor;

        if (!TryValidateWorldSettings(worldSeed, initialChunkSize, out string settingsError))
            throw new ArgumentException(settingsError);
        if (elements == null)
            throw new ArgumentNullException(nameof(elements));
        if (elements.Count == 0)
            throw new ArgumentException("Resource configuration must not be empty.", nameof(elements));
        var identities = new HashSet<(ItemIndex, int)>();
        foreach (ResourceGenerationConfigElement element in elements)
        {
            if (!TryValidatePublishedResource(entityManager, element, identities, out string resourceError))
                throw new ArgumentException(resourceError, nameof(elements));
        }
        if (floor != null)
        {
            if (!TryValidateFloorSettings(floor.Settings, out string floorError))
                throw new ArgumentException(floorError, nameof(floor));
            if (floor.Settings.CornerTiles.IsConfigured &&
                !HasValidCornerTileLayout(floor.Settings.CornerTiles, floor.Biomes.Count, floor.Variants.Count))
                throw new ArgumentException("Floor corner tiles have an invalid range or biome pair.", nameof(floor));
        }

        Entity entity = entityManager.CreateEntity(typeof(ResourceGenerationSettings));
        try
        {
            entityManager.SetComponentData(entity, new ResourceGenerationSettings(worldSeed, initialChunkSize));
            DynamicBuffer<ResourceGenerationConfigElement> buffer = entityManager.AddBuffer<ResourceGenerationConfigElement>(entity);
            for (int i = 0; i < elements.Count; i++)
            {
                buffer.Add(elements[i]);
            }

            if (config.BiomeWeights != null)
            {
                var weightRows = entityManager.AddBuffer<BiomeResourceWeightElement>(entity);
                foreach (var weight in config.BiomeWeights) weightRows.Add(weight);
            }

            // 자원 전용 명시적 게시도 허용하지만 제품 Init은 바닥을 포함한 완전한 구성을 요구한다.
            if (floor != null)
            {
                entityManager.AddComponentData(entity, floor.Settings);
                DynamicBuffer<FloorBiomeElement> biomes = entityManager.AddBuffer<FloorBiomeElement>(entity);
                foreach (FloorBiomeElement biome in floor.Biomes) biomes.Add(biome);
                DynamicBuffer<FloorVariantElement> variants = entityManager.AddBuffer<FloorVariantElement>(entity);
                foreach (FloorVariantElement variant in floor.Variants) variants.Add(variant);
            }
            var weights = config.BiomeWeights == null ? default : entityManager.GetBuffer<BiomeResourceWeightElement>(entity, true);
            if (!ValidateWeightLayout(entityManager.GetBuffer<ResourceGenerationConfigElement>(entity, true),
                weights, floor?.Biomes.Count ?? 0, out string layoutError))
            {
                throw new ArgumentException(layoutError);
            }
            RuntimeEntityDebugNames.SetConfig(entityManager, entity, "Config / World Generation");
            return entity;
        }
        catch
        {
            entityManager.DestroyEntity(entity);
            throw;
        }
    }

    private static bool ValidateWeightLayout(DynamicBuffer<ResourceGenerationConfigElement> resources,
        DynamicBuffer<BiomeResourceWeightElement> weights, int biomeCount, out string error)
    {
        error = "바이옴 자원 가중치 구간이 올바르지 않습니다.";
        int count = weights.IsCreated ? weights.Length : 0;
        int start = 0;
        foreach (var resource in resources)
        {
            if (resource.BiomeWeightOffset == 0) continue;
            if (biomeCount <= 0 || resource.BiomeWeightOffset != start + 1 || biomeCount > count - start) return false;
            float maximum = 0;
            for (int i = 0; i < biomeCount; i++)
            {
                float value = weights[start++].Weight;
                if (!(value >= 0 && value <= 1)) return false;
                maximum = Math.Max(maximum, value);
            }
            if (resource.MaxBiomeWeight != maximum) return false;
        }
        if (start != count) return false;
        error = null;
        return true;
    }

    private static bool TryValidatePublishedResource(EntityManager manager, in ResourceGenerationConfigElement entry,
        HashSet<(ItemIndex, int)> identities, out string error)
    {
        if (!TryValidateResourceParameters(entry, out error))
        {
            return false;
        }
        if (!identities.Add((entry.ResourceType, entry.FluidId)))
        {
            error = $"Duplicate resource entry: item {entry.ResourceType}, fluid {entry.FluidId}.";
            return false;
        }
        if (!entry.IsFluidSource)
        {
            return true;
        }
        if (!FluidConfigLoader.TryGetDefinition(manager, entry.FluidId, out var definition) || definition.Phase != FluidPhase.Liquid)
        {
            error = $"Resource fluidId {entry.FluidId} must reference a registered liquid.";
            return false;
        }
        return true;
    }

    private static bool TryValidateResourceAtlas(in FixedString128Bytes atlasPath, string owner, out string error)
    {
        string path = atlasPath.ToString();
        if (!path.StartsWith("Sprites/Resource/Atlases/", StringComparison.Ordinal))
        {
            error = $"Resource '{owner}' atlasResourcePath must name an atlas under Sprites/Resource/Atlases.";
            return false;
        }
        var atlas = Resources.Load<Texture2D>(path);
        if (atlas == null)
        {
            error = $"Resource '{owner}' atlasResourcePath was not found: '{path}'.";
            return false;
        }
        if (!ResourceTileAtlasLayout.IsSupportedAtlas(atlas.width, atlas.height))
        {
            error = $"Resource '{owner}' atlasResourcePath does not name a resource tile atlas: '{path}'.";
            return false;
        }
        error = null;
        return true;
    }
}
