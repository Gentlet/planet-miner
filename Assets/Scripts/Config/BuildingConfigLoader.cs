using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

public static class BuildingConfigLoader
{
    // 통합 표에서 판정한 기능 충돌도 원래 팩의 필드로 돌아갈 수 있도록 숫자 ID와 필드명을 분리한다.
    internal sealed class FeatureException : JsonSerializationException
    {
        internal readonly int BuildingId;
        internal readonly string Field;
        internal readonly string Reason;

        internal FeatureException(int buildingId, string field, string reason, Exception cause = null)
            : base($"Building {buildingId}: {reason}", cause)
        {
            BuildingId = buildingId;
            Field = field;
            Reason = reason;
        }
    }

    public const string DefaultResourcePath = "Config/" + BuildingResourceName;
    public const string DefaultMaterialsResourcePath = "Config/" + MaterialsResourceName;
    private const int MaxFuelTypes = 63;
    private const string BuildingResourceName = "BuildingDefinitions";
    private const string MaterialsResourceName = "BuildingConstructionMaterials";

    /// <summary>생성된 건물·자재 리소스를 함께 읽는다. 별도 경로의 내장 자재는 해당 정의의 건물 ID로 연결한다.</summary>
    public static bool TryLoadConfigFromResources(
        string resourcePath,
        out List<BuildingConfigElement> configs,
        out List<BuildingConstructionMaterialElement> materials, IReadOnlyDictionary<int, ItemIndex> itemIds = null)
    {
        configs = null;
        materials = null;

        try
        {
            var textAsset = Resources.Load<TextAsset>(resourcePath);
            if (textAsset == null)
            {
                Debug.LogError($"[BuildingConfigLoader] Failed to load config TextAsset at Resources path: '{resourcePath}'.");
                return false;
            }

            var table = ReadBuildingDefinitions(textAsset.text);
            bool isDefaultResource = string.Equals(resourcePath, DefaultResourcePath, StringComparison.OrdinalIgnoreCase);
            string materialPath = GetMaterialsResourcePath(resourcePath);
            var materialAsset = Resources.Load<TextAsset>(materialPath);
            if (materialAsset == null)
            {
                Debug.LogError($"[BuildingConfigLoader] Failed to load config TextAsset at Resources path: '{materialPath}'.");
                return false;
            }
            DecodeTable(table, ReadConstructionMaterials(materialAsset.text), out configs, out materials, itemIds);
            if (isDefaultResource && !HasOneBootstrap(configs))
            {
                throw new JsonSerializationException("Exactly one BootstrapOnly building is required.");
            }
            return true;
        }
        catch (Exception exception)
        {
            configs = null;
            materials = null;
            Debug.LogError($"[BuildingConfigLoader] Failed to read config at '{resourcePath}': {exception.Message}");
            return false;
        }
    }

    private static string GetMaterialsResourcePath(string buildingPath)
    {
        int folderLength = buildingPath.LastIndexOf('/') + 1;
        string buildingName = buildingPath.Substring(folderLength);
        string materialName = string.Equals(buildingName, BuildingResourceName, StringComparison.OrdinalIgnoreCase)
            ? MaterialsResourceName
            : buildingName + "." + MaterialsResourceName;
        return buildingPath.Substring(0, folderLength) + materialName;
    }

    public static bool TryParseJson(
        string buildingJson,
        string materialJson,
        out List<BuildingConfigElement> configs,
        out List<BuildingConstructionMaterialElement> materials, IReadOnlyDictionary<int, ItemIndex> itemIds = null)
    {
        if (materialJson == null)
        {
            configs = null;
            materials = null;
            Debug.LogError("[BuildingConfigLoader] Missing BuildingConstructionMaterials JSON for the generated building table.");
            return false;
        }
        configs = null;
        materials = null;
        try
        {
            var table = ReadBuildingDefinitions(buildingJson);
            DecodeTable(table, ReadConstructionMaterials(materialJson), out var decodedConfigs, out var decodedMaterials, itemIds);
            configs = decodedConfigs;
            materials = decodedMaterials;
            return true;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            Debug.LogError($"[BuildingConfigLoader] Failed to decode building JSON: {error.Message}");
            return false;
        }
    }

    // 외부 행은 같은 테이블 해석 경로를 쓰되 누락된 참조의 예외를 팩 로더에 전달한다.
    internal static void ReadTables(string definitions, string costs, IReadOnlyDictionary<int, ItemIndex> itemIds,
        out List<BuildingConfigElement> configs, out List<BuildingConstructionMaterialElement> materials,
        IReadOnlyDictionary<int, BuildingBehavior> behaviors = null,
        IReadOnlyDictionary<int, BuildingFluidPorts> fluidPorts = null)
    {
        DecodeTable(ReadBuildingDefinitions(definitions), ReadConstructionMaterials(costs), out configs, out materials,
            itemIds, behaviors, fluidPorts);
        if (!HasOneBootstrap(configs))
        {
            throw new JsonSerializationException("Exactly one BootstrapOnly building is required.");
        }
    }

    private static BuildingDefinitions ReadBuildingDefinitions(string json)
    {
        var table = JsonConvert.DeserializeObject<BuildingDefinitions>(json, new JsonSerializerSettings
        {
            MissingMemberHandling = MissingMemberHandling.Error,
            Converters = { new StringEnumConverter { AllowIntegerValues = false } }
        });
        if (table == null)
        {
            throw new JsonSerializationException("Missing building table.");
        }
        if (table.Buildings == null)
        {
            throw new JsonSerializationException("Missing buildingDefinitions array.");
        }
        if (table.Buildings.Count == 0)
        {
            throw new JsonSerializationException("Empty buildingDefinitions array.");
        }
        return table;
    }

    private static List<ConstructionMaterialRow> ReadConstructionMaterials(string json)
    {
        var table = JsonConvert.DeserializeObject<ConstructionMaterialTable>(json);
        return table?.ConstructionMaterials ?? throw new JsonSerializationException("Missing buildingConstructionMaterials table.");
    }

    private static void DecodeTable(
        BuildingDefinitions table, List<ConstructionMaterialRow> materialRows,
        out List<BuildingConfigElement> configs,
        out List<BuildingConstructionMaterialElement> materials, IReadOnlyDictionary<int, ItemIndex> itemIds,
        IReadOnlyDictionary<int, BuildingBehavior> behaviors = null,
        IReadOnlyDictionary<int, BuildingFluidPorts> fluidPorts = null)
    {
        configs = new List<BuildingConfigElement>(table.Buildings.Count);
        materials = new List<BuildingConstructionMaterialElement>(materialRows.Count);
        var buildingIds = new HashSet<int>();

        foreach (var row in table.Buildings)
        {
            if (row == null)
            {
                throw new JsonSerializationException("Null building definition.");
            }
            if (row.BuildingId <= 0 || !buildingIds.Add(row.BuildingId))
            {
                throw new JsonSerializationException($"Missing, invalid, or duplicate buildingId {row.BuildingId}.");
            }
            BuildingConfigElement config;
            try
            {
                config = DecodeBuilding(row, itemIds);
            }
            catch (Exception error) when (error is JsonException or ArgumentException)
            {
                throw new FeatureException(row.BuildingId, null, error.Message, error);
            }
            if (behaviors != null && behaviors.TryGetValue(row.BuildingId, out var behavior))
            {
                config.Behavior = behavior;
            }
            if (fluidPorts != null && fluidPorts.TryGetValue(row.BuildingId, out var ports))
            {
                config.FluidPorts = ports;
            }
            // Normal / false 배치도 명시된 기능이지만 변환하면 기본값과 구별되지 않는다.
            if (!ValidateDefinition(config, out var reason, out var field, resolvedItems: true,
                declaresPlacement: row.Features.Placement != null))
            {
                throw new FeatureException(row.BuildingId, field, reason);
            }
            configs.Add(config);

        }

        foreach (var material in materialRows)
        {
            if (material == null)
            {
                throw new JsonSerializationException("Null buildingConstructionMaterials row.");
            }
            if (!buildingIds.Contains(material.BuildingId))
            {
                throw new JsonSerializationException($"buildingConstructionMaterials references unknown buildingId {material.BuildingId}.");
            }
            materials.Add(new BuildingConstructionMaterialElement(material.BuildingId,
                ItemConfigInitSystem.ResolveItemId(material.ItemId, itemIds), material.Quantity));
        }
    }

    private static BuildingConfigElement DecodeBuilding(BuildingRow row, IReadOnlyDictionary<int, ItemIndex> itemIds)
    {
        if (row.RequiredResearchId != 0 && !ConfigIdUtility.IsInCategory(row.RequiredResearchId, ConfigIdUtility.ResearchCategory))
        {
            throw new JsonSerializationException($"Building {row.BuildingId} requires a numeric requiredResearchId in category 140 or 0.");
        }
        if (row.Footprint.Length != 2)
        {
            throw new JsonSerializationException($"Building {row.BuildingId} footprint must contain two dimensions.");
        }

        var features = row.Features;
        var config = new BuildingConfigElement
        {
            BuildingId = row.BuildingId,
            DisplayName = new FixedString128Bytes(row.DisplayName),
            IsUnlocked = row.IsUnlockedByDefault,
            RequiredResearch = row.RequiredResearchId,
            Footprint = new int2(row.Footprint[0], row.Footprint[1]),
            BeltTransport = DecodeSpeed(features.BeltTransport),
            Mining = DecodeSpeed(features.Mining),
            MiningTargets = DecodeMiningTargets(features.Mining, itemIds),
            Crafting = DecodeSpeed(features.Crafting),
            Research = DecodeSpeed(features.Research),
            ItemIO = features.ItemIO?.Decode() ?? default,
            DroneCharging = features.DroneCharging != null,
            Fluid = BuildingFluidConfigLoader.Decode(features.FluidStorage, features.FluidPump, features.WaterIntake,
                features.Crafting != null, features.Crafting?.FluidInputPerSecond ?? 0, features.Crafting?.FluidOutputPerSecond ?? 0)
        };
        if (features.UndergroundBelt != null && features.UndergroundPipe != null)
            throw new JsonSerializationException("A building can have only one underground transport role.");
        if (features.UndergroundBelt != null)
            config.Underground = new UndergroundTransportConfig { Kind = UndergroundTransportKind.Belt,
                MaximumGap = features.UndergroundBelt.MaximumGap, Speed = features.UndergroundBelt.Speed };
        if (features.UndergroundPipe != null)
            config.Underground = new UndergroundTransportConfig { Kind = UndergroundTransportKind.Pipe,
                MaximumGap = features.UndergroundPipe.MaximumGap };
        if (features.ItemStorage is ItemStorageRow storage)
        {
            config.ItemStorage = new BuildingItemStorageConfig { IsPresent = true, Slots = storage.Slots, FilterEditable = storage.FilterEditable };
        }
        if (features.DroneStation is StationRow station)
            config.DroneStation = new BuildingDroneStationConfig
            {
                IsPresent = true, RangeInChunks = math.max(0, station.RangeInChunks), DroneSlots = station.DroneSlots
            };
        if (features.BeltRouting is RoutingRow routing)
        {
            config.BeltRouting = routing.Mode switch
            {
                "Split" => BeltRoutingMode.Split,
                "Merge" => BeltRoutingMode.Merge,
                _ => throw new JsonSerializationException($"Building {row.BuildingId} has an invalid routing mode.")
            };
        }
        if (features.Placement is PlacementRow placement)
        {
            config.Placement.BootstrapOnly = placement.Mode switch
            {
                "BootstrapOnly" => true,
                "Normal" => false,
                _ => throw new JsonSerializationException($"Building {row.BuildingId} has an invalid placement mode.")
            };
            config.Placement.Indestructible = placement.Indestructible;
        }
        if (features.PowerGrid is GridRow grid)
        {
            config.Power.Grid = new BuildingPowerGridConfig { IsPresent = true, SupplyRange = grid.SupplyRange, ConnectionRange = grid.ConnectionRange };
        }
        if (features.WorkPower is WorkPowerRow work)
        {
            config.Power.Work = new BuildingWorkPowerConfig { IsPresent = true, MaximumConsumption = work.MaximumConsumption };
        }
        if (features.PowerGeneration is GenerationRow generation)
        {
            config.Power.Generation.IsPresent = true;
            config.Power.Generation.MaximumGeneration = generation.MaximumGeneration;
            if (generation.FuelStorage is FuelStorageRow fuelStorage)
            {
                config.Power.Generation.FuelStorage = DecodeFuelStorage(fuelStorage, row.BuildingId, itemIds);
            }
        }
        return config;
    }

    private static MiningResourceFilter DecodeMiningTargets(MiningRow mining, IReadOnlyDictionary<int, ItemIndex> itemIds)
    {
        if (mining?.Targets == null) return default;
        if (mining.Targets.Count == 0)
            throw new JsonSerializationException("mining.targets must contain at least one mineral.");

        var filter = new MiningResourceFilter();
        foreach (var target in mining.Targets)
        {
            if (target == null) throw new JsonSerializationException("Null mining.targets entry.");
            var item = ItemConfigInitSystem.ResolveItemId(target.ItemId, itemIds);
            if (item.Value <= 0 || item.Value >= ItemMask.Capacity || filter.Items.IsSet(item.Value))
                throw new JsonSerializationException($"Invalid or duplicate mining.targets itemId {target.ItemId}.");
            filter.Items.Set(item.Value, true);
        }
        return filter;
    }

    private static BuildingSpeedConfig DecodeSpeed(SpeedRow row)
    {
        return row == null ? default : new BuildingSpeedConfig(row.Speed);
    }

    private static BuildingFuelStorageConfig DecodeFuelStorage(FuelStorageRow row, int buildingId,
        IReadOnlyDictionary<int, ItemIndex> itemIds)
    {
        var storage = new BuildingFuelStorageConfig { IsPresent = true, Slots = row.Slots, BeltOutput = row.BeltOutput };
        foreach (var fuel in row.Fuels)
        {
            if (fuel == null)
            {
                throw new JsonSerializationException($"Building {buildingId} has a null fuel row.");
            }
            if (storage.Fuels.Length == MaxFuelTypes)
            {
                throw new JsonSerializationException($"Building {buildingId} exceeds {MaxFuelTypes} fuel rows.");
            }
            storage.Fuels.Add(new BuildingFuelConfig(ItemConfigInitSystem.ResolveItemId(fuel.ItemId, itemIds), fuel.EnergyPerItem));
        }
        return storage;
    }

    private sealed class BuildingDefinitions
    {
        [JsonProperty("buildingDefinitions")]
        public List<BuildingRow> Buildings { get; set; }
    }

    private sealed class ConstructionMaterialTable
    {
        [JsonProperty("buildingConstructionMaterials", Required = Required.Always)]
        public List<ConstructionMaterialRow> ConstructionMaterials { get; set; }
    }

    private sealed class BuildingRow
    {
        public int BuildingId { get; set; }
        [JsonProperty(Required = Required.Always)]
        public FeaturesRow Features { get; set; }
        [JsonProperty(Required = Required.Always)]
        public string DisplayName { get; set; }
        public string TextureResourcePath { get; set; }
        public string CornerTextureResourcePath { get; set; }
        public bool IsUnlockedByDefault { get; set; } = true;
        public int RequiredResearchId { get; set; }
        [JsonProperty(Required = Required.Always)]
        public int[] Footprint { get; set; }
    }

    private sealed class FeaturesRow
    {
        public UndergroundBeltRow UndergroundBelt { get; set; }
        public UndergroundPipeRow UndergroundPipe { get; set; }
        public SpeedRow BeltTransport { get; set; }
        public MiningRow Mining { get; set; }
        public CraftingRow Crafting { get; set; }
        public SpeedRow Research { get; set; }
        public RoutingRow BeltRouting { get; set; }
        [JsonProperty("itemIO", Required = Required.DisallowNull)] public ItemIORow ItemIO { get; set; }
        public ItemStorageRow ItemStorage { get; set; }
        public GridRow PowerGrid { get; set; }
        public WorkPowerRow WorkPower { get; set; }
        public GenerationRow PowerGeneration { get; set; }
        public StationRow DroneStation { get; set; }
        public ChargingRow DroneCharging { get; set; }
        public PlacementRow Placement { get; set; }
        public BuildingFluidConfigLoader.StorageRow FluidStorage { get; set; }
        public BuildingFluidConfigLoader.PumpRow FluidPump { get; set; }
        public BuildingFluidConfigLoader.IntakeRow WaterIntake { get; set; }
    }

    private class UndergroundPipeRow
    {
        [JsonProperty(Required = Required.Always)] public int MaximumGap { get; set; }
    }

    private sealed class UndergroundBeltRow : UndergroundPipeRow
    {
        [JsonProperty(Required = Required.Always)] public float Speed { get; set; }
    }

    private class SpeedRow
    {
        [JsonProperty(Required = Required.Always)]
        public float Speed { get; set; }
    }

    private sealed class MiningRow : SpeedRow
    {
        [JsonProperty(Required = Required.DisallowNull)]
        public List<MiningTargetRow> Targets { get; set; }
    }

    private sealed class MiningTargetRow
    {
        [JsonProperty(Required = Required.Always)]
        public int ItemId { get; set; }
    }

    private sealed class CraftingRow : SpeedRow
    {
        public double FluidInputPerSecond { get; set; } = 4;
        public double FluidOutputPerSecond { get; set; } = 4;
    }

    private sealed class RoutingRow
    {
        [JsonProperty(Required = Required.Always)]
        public string Mode { get; set; }
    }

    private sealed class ItemIORow
    {
        [JsonProperty(Required = Required.Always)] public DirectionRow Input { get; set; }
        [JsonProperty(Required = Required.Always)] public DirectionRow Output { get; set; }

        public BuildingItemIOConfig Decode() => new BuildingItemIOConfig
        {
            IsPresent = true,
            BeltInput = ReadFlag(Input.Belt, "input.belt"),
            DroneInput = ReadFlag(Input.Drone, "input.drone"),
            BeltOutput = ReadFlag(Output.Belt, "output.belt"),
            DroneOutput = ReadFlag(Output.Drone, "output.drone")
        };

        private static bool ReadFlag(object value, string field) => value is bool flag
            ? flag : throw new JsonSerializationException($"itemIO.{field} requires a boolean.");
    }

    private sealed class DirectionRow
    {
        // bool로 바로 읽으면 문자열과 숫자도 자동 변환되므로 원본 타입을 확인한다.
        [JsonProperty(Required = Required.Always)] public object Belt { get; set; }
        [JsonProperty(Required = Required.Always)] public object Drone { get; set; }
    }

    private sealed class ItemStorageRow
    {
        [JsonProperty(Required = Required.Always)]
        public int Slots { get; set; }
        [JsonProperty(Required = Required.Always)]
        public bool FilterEditable { get; set; }
    }

    private sealed class GridRow
    {
        [JsonProperty(Required = Required.Always)]
        public int SupplyRange { get; set; }
        [JsonProperty(Required = Required.Always)]
        public int ConnectionRange { get; set; }
    }

    private sealed class WorkPowerRow
    {
        [JsonProperty(Required = Required.Always)]
        public float MaximumConsumption { get; set; }
    }

    private sealed class GenerationRow
    {
        [JsonProperty(Required = Required.Always)]
        public float MaximumGeneration { get; set; }
        public FuelStorageRow FuelStorage { get; set; }
    }

    private sealed class FuelStorageRow
    {
        [JsonProperty(Required = Required.Always)]
        public int Slots { get; set; }
        [JsonProperty(Required = Required.Always)]
        public bool BeltOutput { get; set; }
        [JsonProperty(Required = Required.Always)]
        public List<FuelRow> Fuels { get; set; }
    }

    private sealed class FuelRow
    {
        [JsonProperty(Required = Required.Always)]
        public int ItemId { get; set; }
        [JsonProperty(Required = Required.Always)]
        public float EnergyPerItem { get; set; }
    }

    private sealed class StationRow
    {
        [JsonProperty(Required = Required.Always)]
        public int RangeInChunks { get; set; }
        [JsonProperty(Required = Required.Always)]
        public int DroneSlots { get; set; }
    }

    private sealed class ChargingRow { }

    private sealed class PlacementRow
    {
        [JsonProperty(Required = Required.Always)]
        public string Mode { get; set; }
        [JsonProperty(Required = Required.Always)]
        public bool Indestructible { get; set; }
    }

    private sealed class ConstructionMaterialRow
    {
        public int BuildingId { get; set; }
        public int ItemId { get; set; }
        [JsonProperty(Required = Required.Always)]
        public int Quantity { get; set; }
    }

    /// <summary>사전 등록된 ECS 설정도 동일한 정의와 재료 계약을 검사한다.</summary>
    public static bool ValidatePublishedConfig(EntityManager entityManager, Entity entity)
    {
        return TryReadRegisteredBuildings(entityManager, entity, out var configs) &&
            ValidateFluidReferences(entityManager, configs) && ValidateMiningTargets(entityManager, configs);
    }

    // 팩이 합쳐질 때는 아직 유체 버퍼가 없을 수 있다. 구조와 재료를 먼저 검증하고 유체는 후보 표에 대조한다.
    internal static bool TryReadRegisteredBuildings(EntityManager entityManager, Entity entity,
        out List<BuildingConfigElement> configs)
    {
        configs = null;
        if (!entityManager.HasBuffer<BuildingConfigElement>(entity) ||
            !entityManager.HasBuffer<BuildingConstructionMaterialElement>(entity))
        {
            Debug.LogError("[BuildingConfigLoader] Pre-registered BuildingConfig is missing its configuration buffers.");
            return false;
        }

        configs = new List<BuildingConfigElement>();
        foreach (var entry in entityManager.GetBuffer<BuildingConfigElement>(entity, true))
        {
            configs.Add(entry);
        }
        var materials = new List<BuildingConstructionMaterialElement>();
        foreach (var entry in entityManager.GetBuffer<BuildingConstructionMaterialElement>(entity, true))
        {
            materials.Add(entry);
        }
        return ValidateDefinitions(configs, materials);
    }

    /// <summary>
    /// 검증된 설정 엘리먼트들을 ECS 월드의 BuildingConfig 싱글톤 엔티티로 게시.
    /// </summary>
    public static Entity PublishConfig(
        EntityManager entityManager,
        List<BuildingConfigElement> configs,
        List<BuildingConstructionMaterialElement> materials)
    {
        if (configs == null || configs.Count == 0)
        {
            Debug.LogError("[BuildingConfigLoader] Cannot publish null or empty config elements.");
            return Entity.Null;
        }

        if (!ValidateDefinitions(configs, materials))
        {
            return Entity.Null;
        }
        return PublishValidatedConfig(entityManager, configs, materials);
    }

    /// <summary>TableBuilder 산출물 또는 직접 검증한 ECS 설정을 함께 게시한다.</summary>
    internal static Entity PublishValidatedConfig(
        EntityManager entityManager,
        List<BuildingConfigElement> configs,
        List<BuildingConstructionMaterialElement> materials)
    {
        if (!ValidateFluidReferences(entityManager, configs) || !ValidateMiningTargets(entityManager, configs))
        {
            return Entity.Null;
        }
        var entity = entityManager.CreateEntity(
            typeof(BuildingConfig),
            typeof(ResearchStatBonuses),
            typeof(BuildingConfigElement),
            typeof(BuildingConstructionMaterialElement));

        try
        {
            var configBuffer = entityManager.GetBuffer<BuildingConfigElement>(entity);
            var materialBuffer = entityManager.GetBuffer<BuildingConstructionMaterialElement>(entity);

            for (int i = 0; i < configs.Count; i++)
            {
                configBuffer.Add(configs[i]);
            }

            if (materials != null)
            {
                for (int i = 0; i < materials.Count; i++)
                {
                    materialBuffer.Add(materials[i]);
                }
            }
            RuntimeEntityDebugNames.SetConfig(entityManager, entity, "Config / Buildings");
            return entity;
        }
        catch
        {
            entityManager.DestroyEntity(entity);
            throw;
        }
    }

    // 직접 전달되거나 사전 등록된 ECS 값은 TableBuilder를 거치지 않는다.
    private static bool ValidateDefinitions(List<BuildingConfigElement> configs, List<BuildingConstructionMaterialElement> materials)
    {
        var ids = new HashSet<int>();
        foreach (var config in configs)
        {
            if (config.BuildingId <= 0 || !ids.Add(config.BuildingId))
            {
                Debug.LogError($"[BuildingConfigLoader] Invalid or duplicate buildingId {config.BuildingId}.");
                return false;
            }
            if (!ValidateDefinition(config, out var reason, out _))
            {
                Debug.LogError($"[BuildingConfigLoader] Building {config.BuildingId}: {reason}");
                return false;
            }
        }
        if (!HasOneBootstrap(configs))
        {
            Debug.LogError("[BuildingConfigLoader] Exactly one BootstrapOnly building is required.");
            return false;
        }
        if (materials != null)
        {
            var pairedIds = new HashSet<int>();
            foreach (var config in configs)
                if (config.Underground.Kind != UndergroundTransportKind.None) pairedIds.Add(config.BuildingId);
            var materialKeys = new HashSet<(int BuildingId, ItemIndex ItemType)>();
            foreach (var material in materials)
            {
                if (!ids.Contains(material.BuildingId))
                {
                    Debug.LogError($"[BuildingConfigLoader] Construction material references undefined buildingId {material.BuildingId}.");
                    return false;
                }
                if (!material.ItemType.IsBuiltIn)
                {
                    Debug.LogError("[BuildingConfigLoader] Construction material has an invalid item type.");
                    return false;
                }
                if (material.Quantity <= 0)
                {
                    Debug.LogError("[BuildingConfigLoader] Construction material quantity must be positive.");
                    return false;
                }
                if (material.Quantity > int.MaxValue / 2 && pairedIds.Contains(material.BuildingId))
                {
                    Debug.LogError("[BuildingConfigLoader] Underground pair refund exceeds the supported quantity.");
                    return false;
                }
                // 한 건물 ID의 품목별 비용은 한 행으로 유지해 런타임 요구량 합산의 오버플로를 막는다.
                if (!materialKeys.Add((material.BuildingId, material.ItemType)))
                {
                    Debug.LogError($"[BuildingConfigLoader] Duplicate construction material '{material.ItemType}' for buildingId {material.BuildingId}.");
                    return false;
                }
            }
        }
        return true;
    }

    private static bool HasOneBootstrap(List<BuildingConfigElement> configs)
    {
        return configs.FindAll(config => config.Placement.BootstrapOnly).Count == 1;
    }

    private static bool ValidateDefinition(in BuildingConfigElement config, out string reason, out string field,
        bool resolvedItems = false, bool declaresPlacement = false)
    {
        field = null;
        if (config.MiningTargets.IsRestricted && (!config.Mining.IsPresent || config.MiningTargets.Items.IsSet(0)))
        {
            field = "mining";
            reason = "Invalid mining.targets or missing mining feature.";
            return false;
        }
        bool station = config.DroneStation.IsPresent;
        bool storage = config.ItemStorage.IsPresent;
        var power = config.Power;
        var fuels = power.Generation.FuelStorage;
        bool collector = config.Behavior.Action == BuildingActionEnum.Collect;
        if (collector && (!storage || station || fuels.IsPresent || config.Fluid.Role != FluidBuildingRole.None ||
            config.Behavior.Radius <= 0 || config.Behavior.Limit <= 0) ||
            config.Behavior.Action == BuildingActionEnum.Produce && !config.Crafting.IsPresent)
        {
            reason = "Invalid target for building behavior.";
            return false;
        }
        if (config.Footprint.x <= 0 || config.Footprint.y <= 0 || string.IsNullOrWhiteSpace(config.DisplayName.ToString()))
        {
            reason = "Invalid footprint or displayName.";
            return false;
        }
        if (!BuildingFluidConfigLoader.IsValid(config))
        {
            reason = "Invalid fluid role, capacity, production settings, or port layout.";
            return false;
        }
        var tunnel = config.Underground;
        bool underground = tunnel.Kind != UndergroundTransportKind.None;
        var rules = config.FeatureRules;
        // 입고와 라우팅이 같은 벨트 끝의 실물을 각각 승인하지 않도록 라우팅은 단독으로만 허용한다.
        if (rules.BeltRouting && (config.BeltRouting is not (BeltRoutingMode.Split or BeltRoutingMode.Merge) ||
            !math.all(config.Footprint == new int2(1)) || rules.BeltTransport || underground || rules.HasWork ||
            storage || station ||
            config.DroneCharging || power.Grid.IsPresent || power.Generation.IsPresent || power.Work.IsPresent ||
            config.Fluid.Role != FluidBuildingRole.None || config.FluidPorts.Entries.Length != 0 ||
            config.Behavior.Action != BuildingActionEnum.None || declaresPlacement ||
            config.Placement.BootstrapOnly || config.Placement.Indestructible))
        {
            field = "beltRouting";
            reason = "beltRouting은 1x1 건물에 다른 기능 없이 단독으로 지정하세요.";
            return false;
        }
        bool validTransport = tunnel.Kind switch
        {
            UndergroundTransportKind.None => tunnel.MaximumGap == 0 && tunnel.Speed == 0,
            UndergroundTransportKind.Belt => config.Fluid.Role == FluidBuildingRole.None && math.isfinite(tunnel.Speed) && tunnel.Speed > 0,
            UndergroundTransportKind.Pipe => config.Fluid.Role == FluidBuildingRole.Pipe && tunnel.Speed == 0,
            _ => false
        };
        if (!validTransport || underground && (tunnel.MaximumGap < 0 || !math.all(config.Footprint == new int2(1)) ||
            rules.HasWork || rules.BeltTransport || storage || station || rules.PowerGrid || rules.PowerGeneration ||
            config.Placement.BootstrapOnly || config.Placement.Indestructible))
        {
            reason = "Invalid underground transport configuration.";
            return false;
        }
        var conflict = rules.FindConflict();
        if (conflict == BuildingFeatureConflictEnum.MultipleWork)
        {
            field = config.Mining.IsPresent ? "mining" : config.Research.IsPresent ? "research" : "crafting";
            reason = "채굴, 제작, 연구, 펌프, 바닥 수집 중 한 가지 작업만 지정하세요.";
            return false;
        }
        if (conflict == BuildingFeatureConflictEnum.WorkPower)
        {
            field = "workPower";
            reason = rules.HasWork ? "작업 기능에는 workPower가 필요합니다." : "작업 기능이 없는 건물에서 workPower를 제거하세요.";
            return false;
        }
        if (conflict == BuildingFeatureConflictEnum.DroneCharging)
        {
            field = "droneCharging";
            reason = "드론 충전에는 droneStation이 필요하며 다른 작업과 결합할 수 없습니다.";
            return false;
        }
        if (conflict == BuildingFeatureConflictEnum.SharedInputStorage)
        {
            field = storage ? "itemStorage" : station ? "droneStation" : "powerGeneration";
            reason = "제작과 연구의 입력 칸을 창고, 드론 정거장 또는 연료 보관함과 공유할 수 없습니다.";
            return false;
        }
        if (conflict == BuildingFeatureConflictEnum.UnsupportedCombination || config.ItemStorage.FilterEditable && !storage)
        {
            reason = "건물 기능이 없거나 운송, 작업, 보관 기능의 조합이 올바르지 않습니다.";
            return false;
        }
        if (conflict == BuildingFeatureConflictEnum.ItemTransport)
        {
            field = "itemIO";
            reason = "이 건물이 지원하지 않는 입출고 방식입니다. 기능과 재고에 맞는 경로만 허용하세요.";
            return false;
        }
        if (config.Placement.BootstrapOnly && (!storage || !station || !config.Placement.Indestructible))
        {
            reason = "BootstrapOnly requires ItemStorage, DroneStation and indestructible placement.";
            return false;
        }
        if (!IsValidSpeed(config.BeltTransport) || !IsValidSpeed(config.Mining) ||
            !IsValidSpeed(config.Crafting) || !IsValidSpeed(config.Research) ||
            config.BeltTransport.Speed > GameConstants.MaxBeltSpeed)
        {
            reason = "Invalid speed for the declared feature.";
            return false;
        }
        if (storage != (config.ItemStorage.Slots > 0) || station != (config.DroneStation.DroneSlots > 0) ||
            fuels.IsPresent != (fuels.Slots > 0) || config.ItemStorage.Slots < 0 || fuels.Slots < 0 ||
            config.DroneStation.DroneSlots < 0 || config.DroneStation.RangeInChunks < 0 ||
            (!station && config.DroneStation.RangeInChunks != 0) ||
            (long)config.ItemStorage.Slots + config.DroneStation.DroneSlots + fuels.Slots > GameConstants.MaxStorageSlots)
        {
            reason = "Invalid general, drone, or fuel slot capacity or station range.";
            return false;
        }
        if ((!power.Grid.IsPresent && (power.Grid.SupplyRange != 0 || power.Grid.ConnectionRange != 0)) ||
            power.Grid.SupplyRange < 0 || power.Grid.ConnectionRange < 0 ||
            !math.isfinite(power.Generation.MaximumGeneration) || !math.isfinite(power.Work.MaximumConsumption) ||
            (power.Generation.IsPresent ? power.Generation.MaximumGeneration <= 0f : power.Generation.MaximumGeneration != 0f) ||
            (power.Work.IsPresent ? power.Work.MaximumConsumption <= 0f : power.Work.MaximumConsumption != 0f))
        {
            reason = "Invalid power settings for the declared features.";
            return false;
        }
        if (fuels.IsPresent && !power.Generation.IsPresent || fuels.BeltOutput && !fuels.IsPresent ||
            fuels.IsPresent != (fuels.Fuels.Length > 0) || fuels.Fuels.Length > MaxFuelTypes)
        {
            reason = "Fuel storage or allowed fuel rows do not match the generator settings.";
            return false;
        }

        var itemTypes = new HashSet<ItemIndex>();
        foreach (var fuel in fuels.Fuels)
        {
            if ((!resolvedItems && !fuel.ItemType.IsBuiltIn) || fuel.ItemType == ItemIndex.None || fuel.ItemType == ItemIndex.Drone ||
                !itemTypes.Add(fuel.ItemType) ||
                !math.isfinite(fuel.EnergyPerItem) || fuel.EnergyPerItem <= 0f)
            {
                reason = $"Invalid or duplicate energy settings for fuel {fuel.ItemType}.";
                return false;
            }
        }
        reason = null;
        return true;
    }
    private static bool IsValidSpeed(in BuildingSpeedConfig config)
    {
        return math.isfinite(config.Speed) && (config.IsPresent ? config.Speed > 0f : config.Speed == 0f);
    }

    // 월드 자원 생성 설정이 게시된 뒤 건물 정의를 검사한다. 생성 확률과 지도상의 출현 여부는 등록 조건이 아니다.
    private static bool ValidateMiningTargets(EntityManager manager, List<BuildingConfigElement> configs)
    {
        if (!configs.Exists(row => row.MiningTargets.IsRestricted)) return true;
        using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<ResourceGenerationConfigElement>());
        if (!query.TryGetSingletonBuffer<ResourceGenerationConfigElement>(out var resources, true))
        {
            Debug.LogError("[BuildingConfigLoader] mining.targets requires a resource generation configuration.");
            return false;
        }

        using var registry = manager.CreateEntityQuery(ComponentType.ReadOnly<ItemRegistry>(), ComponentType.ReadOnly<ItemConfigElement>());
        if (!registry.TryGetSingletonBuffer<ItemConfigElement>(out var itemConfigs, true))
        {
            Debug.LogError("[BuildingConfigLoader] mining.targets requires a single published item registry.");
            return false;
        }
        // 채굴 준비와 마찬가지로 현재 품목 표에 유효한 스택 한도가 있는 광물만 인정한다.
        ItemMask minerals = default;
        foreach (var resource in resources)
        {
            if (!resource.IsFluidSource && ItemRegistry.GetMaxStack(itemConfigs, resource.ResourceType) > 0)
                minerals.Set(resource.ResourceType.Value, true);
        }
        foreach (var building in configs)
        {
            var items = building.MiningTargets.Items;
            if (items.IsSubsetOf(minerals)) continue;
            for (int i = 0; i < ItemMask.Capacity; i++)
            {
                if (!items.IsSet(i) || minerals.IsSet(i)) continue;
                string reason = ItemRegistry.GetMaxStack(itemConfigs, (ItemIndex)i) > 0
                    ? "has no mineral deposit" : "is not registered";
                Debug.LogError($"[BuildingConfigLoader] Building {building.BuildingId} mining.targets item index {i} {reason}.");
                return false;
            }
        }
        return true;
    }

    private static bool ValidateFluidReferences(EntityManager manager, List<BuildingConfigElement> configs)
    {
        if (TryValidateFluidReferences(configs, id =>
            FluidConfigLoader.TryGetDefinition(manager, id, out var fluid) ? fluid.Phase : null, out var reason))
        {
            return true;
        }
        Debug.LogError($"[BuildingConfigLoader] {reason}");
        return false;
    }

    internal static bool TryValidateFluidReferences(IReadOnlyList<BuildingConfigElement> configs,
        Func<int, FluidPhase?> phase, out string reason)
    {
        reason = null;
        foreach (var config in configs)
        {
            foreach (var port in config.FluidPorts.Entries)
            {
                if (!phase(port.FluidId).HasValue)
                {
                    reason = $"Building {config.BuildingId} references unknown fluid {port.FluidId}.";
                    return false;
                }
            }
            if (config.Fluid.Role != FluidBuildingRole.WaterIntake)
            {
                continue;
            }
            if (phase(config.Fluid.ProducedFluidId) != FluidPhase.Liquid)
            {
                reason = $"Building {config.BuildingId} requires a registered liquid.";
                return false;
            }
        }
        return true;
    }

}
