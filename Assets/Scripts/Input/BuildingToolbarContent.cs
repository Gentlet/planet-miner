using System;
using System.Collections.Generic;
using System.Text;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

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
    private readonly SortedDictionary<ItemTypeEnum, long> _total = new();
    private bool _materialsPublished;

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

    public Texture2D GetTexture(int buildingId) => _textures.TryGetValue(buildingId, out var texture) ? texture : null;

    public void ReadMaterials(World world)
    {
        _materials.Clear();
        _materialsPublished = false;
        if (!BuildingToolWorld.IsAvailable(world))
        {
            return;
        }

        using var config = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<BuildingConfig>(),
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

        var text = new StringBuilder();
        foreach (var entry in _total)
        {
            if (text.Length > 0)
            {
                text.Append(" / ");
            }
            text.Append(BuildingInfoItemCatalog.GetName(entry.Key)).Append(' ').Append(entry.Value.ToString("N0")).Append('개');
        }
        return text.ToString();
    }

    public static string DescribeRejection(PlacementValidationCode code) => code switch
    {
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

        if (node.ResourceType == ItemTypeEnum.None || node.Amount <= 0)
        {
            return string.Empty;
        }

        using var settings = manager.CreateEntityQuery(ComponentType.ReadOnly<ResourceConfig>());
        string amount = settings.TryGetSingleton<ResourceConfig>(out var resourceConfig) && resourceConfig.IsResourceInfinite
            ? "무한" : $"{node.Amount:N0}개";
        return $"{BuildingInfoItemCatalog.GetName(node.ResourceType)} / 남은 매장량 {amount}";
    }
}
