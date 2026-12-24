using System;
using System.Collections.Generic;
using System.Text;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

internal enum BuildingToolbarCategory
{
    Production,
    Logistics,
    Power,
    Fluids,
    Drones
}

internal sealed class BuildingToolbarContent
{
    [Serializable]
    private sealed class BuildingTextureTable
    {
        public BuildingTextureRow[] buildingDefinitions;
    }

    [Serializable]
    private sealed class BuildingTextureRow
    {
        public int buildingId;
        public string textureResourcePath;
    }

    private readonly Dictionary<int, Texture2D> _textures = new();
    private readonly Dictionary<int, List<BuildingConstructionMaterialElement>> _materials = new();
    private readonly SortedDictionary<ItemIndex, long> _total = new();
    private readonly Dictionary<ItemIndex, long> _stored = new();
    private readonly Dictionary<int, string> _researchNames = new();
    private bool _materialsPublished;
    private bool _stockPublished;

    public BuildingToolbarContent()
    {
        var asset = Resources.Load<TextAsset>(BuildingConfigLoader.DefaultResourcePath);
        if (asset == null)
        {
            return;
        }

        var table = JsonUtility.FromJson<BuildingTextureTable>(asset.text);
        if (table?.buildingDefinitions == null)
        {
            return;
        }

        foreach (var row in table.buildingDefinitions)
        {
            if (!string.IsNullOrEmpty(row.textureResourcePath))
            {
                _textures[row.buildingId] = Resources.Load<Texture2D>(row.textureResourcePath);
            }
        }
    }

    public Texture2D GetTexture(int buildingId)
    {
        if (_textures.TryGetValue(buildingId, out var texture))
        {
            return texture;
        }
        var world = World.DefaultGameObjectInjectionWorld;
        var catalog = world != null && world.IsCreated ? world.GetExistingSystemManaged<ContentCatalogInitializationSystem>() : null;
        if (catalog?.Buildings == null || !catalog.Buildings.TryGet(buildingId, out var building))
        {
            return null;
        }
        return building.Image != null ? catalog.Visuals?.Texture(building.Image) : _textures.GetValueOrDefault(building.TemplateId);
    }

    public static BuildingToolbarCategory GetCategory(in BuildingConfigElement config)
    {
        if (config.DroneStation.IsPresent || config.DroneCharging) return BuildingToolbarCategory.Drones;
        if (config.Power.Grid.IsPresent || config.Power.Generation.IsPresent) return BuildingToolbarCategory.Power;
        if (config.Mining.IsPresent || config.Crafting.IsPresent || config.Research.IsPresent)
            return BuildingToolbarCategory.Production;
        if (config.Fluid.Role != FluidBuildingRole.None || config.Underground.Kind == UndergroundTransportKind.Pipe)
            return BuildingToolbarCategory.Fluids;
        return BuildingToolbarCategory.Logistics;
    }

    public static string GetCategoryName(BuildingToolbarCategory category) => category switch
    {
        BuildingToolbarCategory.Production => "생산",
        BuildingToolbarCategory.Logistics => "물류",
        BuildingToolbarCategory.Power => "전력",
        BuildingToolbarCategory.Fluids => "유체",
        BuildingToolbarCategory.Drones => "드론",
        _ => string.Empty
    };

    public static string GetBuildingName(IReadOnlyList<BuildingToolCatalogEntry> catalog, int id)
    {
        foreach (var entry in catalog)
        {
            if (entry.Config.BuildingId == id)
                return PlanetMinerUiNames.Building(entry.Config.DisplayName.ToString());
        }
        return "설비";
    }

    public static string GetBuildingName(EntityManager manager, Entity entity)
    {
        int id = manager.HasComponent<BuildingIdentity>(entity) ? manager.GetComponentData<BuildingIdentity>(entity).BuildingId :
            manager.HasComponent<ConstructionSite>(entity) ? manager.GetComponentData<ConstructionSite>(entity).TargetBuildingId : 0;
        if (id == 0) return "설비";
        using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<BuildingConfig>(), ComponentType.ReadOnly<BuildingConfigElement>());
        if (query.TryGetSingletonBuffer<BuildingConfigElement>(out var definitions, true) &&
            BuildingConfigLookupUtility.TryGetConfig(definitions.AsNativeArray(), id, out var config))
            return PlanetMinerUiNames.Building(config.DisplayName.ToString());
        return "설비";
    }

    public void RefreshStock(World world)
    {
        _stockPublished = _materialsPublished && BuildingToolWorld.IsAvailable(world);
        if (_stockPublished)
        {
            FactoryInventoryView.ReadStoredItems(world.EntityManager, _stored, out _, out _);
        }
        else
        {
            _stored.Clear();
        }
    }

    public void ReadMaterials(World world)
    {
        _materials.Clear();
        _researchNames.Clear();
        _materialsPublished = false;
        if (!BuildingToolWorld.IsAvailable(world))
        {
            return;
        }

        var manager = world.EntityManager;
        using var research = manager.CreateEntityQuery(ComponentType.ReadOnly<ResearchRegistry>(),
            ComponentType.ReadOnly<ResearchDefinitionElement>());
        if (research.TryGetSingletonBuffer<ResearchDefinitionElement>(out var definitions, true))
        {
            foreach (var definition in definitions)
                _researchNames[definition.StableId] = definition.DisplayName.ToString();
        }
        using var config = manager.CreateEntityQuery(ComponentType.ReadOnly<BuildingConfig>(),
            ComponentType.ReadOnly<BuildingConstructionMaterialElement>());
        if (!config.TryGetSingletonBuffer<BuildingConstructionMaterialElement>(out var materials, true))
        {
            return;
        }

        foreach (var material in materials)
        {
            if (!_materials.TryGetValue(material.BuildingId, out var entries))
            {
                entries = new List<BuildingConstructionMaterialElement>();
                _materials.Add(material.BuildingId, entries);
            }
            entries.Add(material);
        }
        _materialsPublished = true;
    }

    public string DescribeResearchLock(int researchId) => _researchNames.TryGetValue(researchId, out string name)
        ? "잠김 / " + name : "잠김 / 연구 열기";

    public string DescribeCost(int buildingId)
    {
        _total.Clear();
        AddMaterials(buildingId);
        return FormatCost();
    }

    public string DescribeBatchCost(IReadOnlyList<BuildingToolPreviewItem> preview)
    {
        _total.Clear();
        foreach (var item in preview)
        {
            // 기존 벨트 방향 변경은 현장이나 자재 요구를 만들지 않는다.
            if (item.Validation.Code != PlacementValidationCode.BeltUpgradeAllowed)
            {
                AddMaterials(item.Candidate.BuildingId);
            }
        }
        return FormatCost();
    }

    private void AddMaterials(int buildingId)
    {
        if (!_materials.TryGetValue(buildingId, out var materials))
        {
            return;
        }

        foreach (var material in materials)
        {
            _total.TryGetValue(material.ItemType, out long count);
            _total[material.ItemType] = count + material.Quantity;
        }
    }

    private string FormatCost()
    {
        if (!_materialsPublished)
        {
            return "자재 정보 확인 중";
        }
        if (_total.Count == 0)
        {
            return "필요 자재 없음";
        }

        var required = new StringBuilder();
        var owned = new StringBuilder();
        foreach (var entry in _total)
        {
            if (required.Length > 0) required.Append(" / ");
            string item = BuildingInfoItemCatalog.GetName(entry.Key);
            required.Append(item).Append(' ').Append(entry.Value.ToString("N0")).Append("개 필요");
            if (_stockPublished)
            {
                if (owned.Length > 0) owned.Append(" / ");
                _stored.TryGetValue(entry.Key, out long stored);
                bool shortage = stored < entry.Value;
                if (shortage) owned.Append("<color=#ffad93>");
                if (_total.Count > 1) owned.Append(item).Append(' ');
                owned.Append("보유 ").Append(stored.ToString("N0"));
                if (shortage) owned.Append("</color>");
            }
        }
        if (owned.Length > 0) required.AppendLine().Append(owned);
        return required.ToString();
    }

    public static string DescribeRejection(PlacementValidationCode code) => code switch
    {
        PlacementValidationCode.BlockedByBuilding => "기존 건물과 겹침",
        PlacementValidationCode.InvalidFootprint => "점유 크기 오류",
        PlacementValidationCode.BlockedByConstructionSite => "공사 현장 또는 다른 후보 점유",
        PlacementValidationCode.BatchAllOrNothingRolledBack => "다른 후보가 막혀 묶음 배치 불가",
        PlacementValidationCode.UnknownBuildingId => "건물 정의를 찾을 수 없음",
        _ => WorldUiRequestResultConsumptionSystem.PlacementReason(code).TrimEnd('.')
    };

    public static string DescribeWorldResource(World world, int2 cell)
    {
        if (!BuildingToolWorld.IsAvailable(world))
        {
            return string.Empty;
        }

        var manager = world.EntityManager;
        using var chunks = manager.CreateEntityQuery(ComponentType.ReadOnly<GeneratedChunkTracker>());
        if (!chunks.TryGetSingleton<GeneratedChunkTracker>(out var tracker) || !tracker.Map.IsCreated ||
            !tracker.Map.Contains(ChunkUtility.ToChunkPosition(cell)))
        {
            return string.Empty;
        }

        using var resources = manager.CreateEntityQuery(ComponentType.ReadOnly<ResourceSpatialIndex>(),
            ComponentType.ReadOnly<ResourceSpatialIndexFence>());
        if (!resources.TryGetSingleton<ResourceSpatialIndex>(out var index) || !index.Map.IsCreated)
        {
            return string.Empty;
        }

        resources.GetSingleton<ResourceSpatialIndexFence>().State.GetReaderDependency().Complete();
        if (!index.TryGetResource(cell, out Entity nodeEntity) || !manager.HasComponent<ResourceNode>(nodeEntity) ||
            !manager.HasComponent<GridPosition>(nodeEntity) ||
            !manager.GetComponentData<GridPosition>(nodeEntity).Value.Equals(cell))
        {
            return string.Empty;
        }

        var node = manager.GetComponentData<ResourceNode>(nodeEntity);
        if (node.IsFluidSource)
        {
            using var sources = manager.CreateEntityQuery(ComponentType.ReadOnly<FluidSourceElement>());
            if (sources.TryGetSingletonBuffer<FluidSourceElement>(out var published, true) &&
                FluidSourceElement.TryGetFluidId(published, cell, out int fluidId) &&
                FluidConfigLoader.TryGetDefinition(manager, fluidId, out var fluid))
            {
                return $"유체원 / {fluid.DisplayName}";
            }
            return string.Empty;
        }

        if (node.ResourceType == ItemIndex.None || node.Amount <= 0)
        {
            return string.Empty;
        }

        using var settings = manager.CreateEntityQuery(ComponentType.ReadOnly<ResourceConfig>());
        string amount = settings.TryGetSingleton<ResourceConfig>(out var resourceConfig) && resourceConfig.IsResourceInfinite
            ? "무한" : $"{node.Amount:N0}개";
        return $"{BuildingInfoItemCatalog.GetName(node.ResourceType)} / 남은 매장량 {amount}";
    }
}
