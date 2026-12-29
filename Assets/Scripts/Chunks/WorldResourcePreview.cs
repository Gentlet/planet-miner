using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>원점 중심 정사각형 안의 생성 셀 수다. 넓은 범위에 가까운 범위를 포함한다.</summary>
internal readonly struct ResourcePreviewRow
{
    internal readonly string Key;
    internal readonly bool IsFluidSource;
    internal readonly bool HasIntake;
    internal readonly bool HasGenerationRule;
    internal readonly bool CanGenerate;
    internal readonly int NearCells;
    internal readonly int WideCells;

    internal ResourcePreviewRow(string key, bool isFluidSource, bool hasIntake, bool canGenerate, int2 counts,
        bool hasGenerationRule = true)
    {
        Key = key;
        IsFluidSource = isFluidSource;
        HasIntake = hasIntake;
        HasGenerationRule = hasGenerationRule;
        CanGenerate = canGenerate;
        NearCells = counts.x;
        WideCells = counts.y;
    }
}

/// <summary>
/// 초기화한 World의 설정만 읽어 건설 전의 분포를 계산한다. 사용자가 선택한 시드는 호출 동안만 사용한다.
/// 실물, 자원 원형, 기존 점유와 청크 진행 상태를 읽거나 쓰지 않고 수명이 독립된 결과를 반환한다.
/// </summary>
internal static class WorldResourcePreview
{
    private const int NearRadiusInChunks = 1;
    private const int WideRadiusInChunks = 4;

    internal static uint CurrentSeed(EntityManager manager)
    {
        using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<ResourceGenerationSettings>());
        return query.HasSingleton<ResourceGenerationSettings>()
            ? query.GetSingleton<ResourceGenerationSettings>().WorldSeed : 0;
    }

    internal static IReadOnlyList<ResourcePreviewRow> Sample(EntityManager manager, uint seed)
    {
        if (seed == 0) throw new ArgumentOutOfRangeException(nameof(seed), "시드는 1 이상이어야 합니다.");
        var content = manager.World.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        using var generation = manager.CreateEntityQuery(ComponentType.ReadOnly<ResourceGenerationSettings>(),
            ComponentType.ReadOnly<ResourceGenerationConfigElement>());
        using var buildingQuery = manager.CreateEntityQuery(ComponentType.ReadOnly<BuildingConfig>(),
            ComponentType.ReadOnly<BuildingConfigElement>());
        using var itemQuery = manager.CreateEntityQuery(ComponentType.ReadOnly<ItemRegistry>(),
            ComponentType.ReadOnly<ItemConfigElement>());
        if (content?.Catalog == null || generation.CalculateEntityCount() != 1 ||
            buildingQuery.CalculateEntityCount() != 1 || itemQuery.CalculateEntityCount() != 1 ||
            SimulationFailureUtility.HasFatalError(manager))
        {
            throw new InvalidOperationException("월드 생성 미리보기에 필요한 설정이 준비되지 않았습니다.");
        }
        var buildings = buildingQuery.GetSingletonBuffer<BuildingConfigElement>(true);
        if (!BuildingConfigLookupUtility.TryGetMainFacilityConfig(buildings, out var facility))
        {
            throw new InvalidOperationException("시작 주 시설의 점유 크기를 확인할 수 없습니다.");
        }

        Entity settings = generation.GetSingletonEntity();
        var configs = manager.GetBuffer<ResourceGenerationConfigElement>(settings, true);
        var rules = manager.HasComponent<FloorGenerationSettings>(settings)
            ? new ResourceGenerationUtility.BiomeRules(manager, settings) : default;
        var counts = CountCells(seed, configs, rules, facility.Footprint);
        var items = itemQuery.GetSingletonBuffer<ItemConfigElement>(true);
        var intakes = new HashSet<int>();
        foreach (var building in buildings)
        {
            if (building.Fluid.Role == FluidBuildingRole.WaterIntake) intakes.Add(building.Fluid.ProducedFluidId);
        }

        var selectable = rules.SelectableBiomes();
        var result = new List<ResourcePreviewRow>(configs.Length);
        for (int i = 0; i < configs.Length; i++)
        {
            var config = configs[i];
            int id = config.IsFluidSource ? config.FluidId : items[config.ResourceType.Value].ItemId;
            string key = ResourceKey(content, id, config.IsFluidSource);
            bool hasIntake = config.IsFluidSource && intakes.Remove(id);
            result.Add(new ResourcePreviewRow(key, config.IsFluidSource, hasIntake,
                rules.CanGenerate(config, selectable), counts[i]));
        }
        // 레시피로 생산할 수 있는 액체도 자연 유체원 정의가 없으면 해당 취수기는 놓을 수 없다.
        foreach (var building in buildings)
        {
            int id = building.Fluid.ProducedFluidId;
            if (building.Fluid.Role != FluidBuildingRole.WaterIntake || !intakes.Remove(id)) continue;
            result.Add(new ResourcePreviewRow(ResourceKey(content, id, true), true, true, false, default,
                hasGenerationRule: false));
        }
        return result.AsReadOnly();
    }

    private static string ResourceKey(ContentCatalogInitializationSystem content, int id, bool fluid)
    {
        if (content.Packs != null && content.Packs.TryGetKey(id, out string key)) return key;
        var kind = fluid ? ContentKindEnum.Fluid : ContentKindEnum.Item;
        return content.Catalog[content.Catalog.ResolveId(kind, id, WorldGenerationConfigLoader.DefaultResourcePath)].Key;
    }

    private readonly struct CellCounter : ResourceGenerationUtility.IMineralOutput
    {
        private readonly int2[] _counts;
        private readonly int2 _increment;

        internal CellCounter(int2[] counts, int2 chunk)
        {
            _counts = counts;
            _increment = new int2(math.all(math.abs(chunk) <= NearRadiusInChunks) ? 1 : 0, 1);
        }

        internal void Count(int index) => _counts[index] += _increment;

        public void Record(int configIndex, int2 cell, in ResourceNode node) => Count(configIndex);
    }

    private static int2[] CountCells(uint seed, in DynamicBuffer<ResourceGenerationConfigElement> configs,
        ResourceGenerationUtility.BiomeRules rules, int2 mainSize)
    {
        var counts = new int2[configs.Length];
        using var occupied = new NativeParallelHashSet<int2>(ChunkUtility.CellCount, Allocator.Temp);
        using var sources = new NativeList<ResourceGenerationUtility.FluidSourceCandidate>(Allocator.Temp);
        for (int y = -WideRadiusInChunks; y <= WideRadiusInChunks; y++)
        {
            for (int x = -WideRadiusInChunks; x <= WideRadiusInChunks; x++)
            {
                var chunk = new int2(x, y);
                var counter = new CellCounter(counts, chunk);
                occupied.Clear();
                sources.Clear();
                ResourceGenerationUtility.SampleChunkResources(chunk, seed, configs, counter, occupied, sources, rules);
                foreach (var source in sources)
                {
                    if (ResourceGenerationUtility.TryClaimFluidSource(source.Cell, mainSize, occupied))
                    {
                        counter.Count(source.ConfigIndex);
                    }
                }
            }
        }
        return counts;
    }
}
