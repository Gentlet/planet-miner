using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>월드 수원 좌표의 원본. 시작 생성 또는 저장 복원이 한 번 게시하며 취수기 건설과 표시가 읽는다.</summary>
public struct WaterSourceWorldState : IComponentData
{
    public FixedList32Bytes<int2> Cells;

    public bool Contains(int2 cell)
    {
        for (int i = 0; i < Cells.Length; i++)
        {
            if (math.all(Cells[i] == cell))
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>임시 시스템. 시작 청크와 주 시설이 준비되면 Command에서 시작 지역의 샘을 한 번 선정하고 게시한다.</summary>
[UpdateInGroup(typeof(CommandGroup))]
[UpdateAfter(typeof(ChunkLoadCommandSystem))]
[UpdateBefore(typeof(BuildingPlacementCommandSystem))]
public partial class WaterSourceInitializationSystem : SystemBase
{
    protected override void OnCreate()
    {
        RequireForUpdate<ResourceGenerationSettings>();
        RequireForUpdate<GeneratedChunkTracker>();
        RequireForUpdate<GameBootstrapState>();
        RequireForUpdate<BuildingConfig>();
    }

    protected override void OnUpdate()
    {
        var settings = SystemAPI.GetSingleton<ResourceGenerationSettings>();
        if (settings.StartingWaterSourceCount == 0 || SystemAPI.HasSingleton<WaterSourceWorldState>())
        {
            Enabled = false;
            return;
        }
        var tracker = SystemAPI.GetSingleton<GeneratedChunkTracker>();
        if (!WaterSourcePlacementUtility.HasCompletedStartingChunks(settings, tracker))
        {
            return;
        }

        var facility = SystemAPI.GetSingleton<GameBootstrapState>().MainFacility;
        var sources = WaterSourcePlacementUtility.Select(EntityManager, settings, facility);
        if (sources.Cells.Length != settings.StartingWaterSourceCount)
        {
            SimulationFailureUtility.RecordInitializationFailure(EntityManager,
                "[WaterSourceInitializationSystem] The unoccupied starting area has too few water source positions.",
                "Starting water sources could not be placed.");
            Enabled = false;
            return;
        }
        WaterSourcePlacementUtility.Publish(EntityManager, sources);
        Enabled = false;
    }
}

internal static class WaterSourcePlacementUtility
{
    internal static bool HasCompletedStartingChunks(in ResourceGenerationSettings settings, in GeneratedChunkTracker tracker)
    {
        int minimum = -(settings.InitialChunkSize / 2);
        int maximum = minimum + settings.InitialChunkSize;
        for (int y = minimum; y < maximum; y++)
        {
            for (int x = minimum; x < maximum; x++)
            {
                if (!tracker.Map.Contains(new int2(x, y)))
                {
                    return false;
                }
            }
        }
        return true;
    }

    internal static WaterSourceWorldState Select(EntityManager manager, in ResourceGenerationSettings settings, Entity facility)
    {
        var occupied = ReadOccupiedCells(manager);
        int minimum = -(settings.InitialChunkSize / 2) * GameConstants.ChunkSize;
        int maximum = minimum + settings.InitialChunkSize * GameConstants.ChunkSize;
        var configs = manager.GetBuffer<BuildingConfigElement>(GetConfigEntity(manager), true);
        int facilityId = manager.GetComponentData<BuildingIdentity>(facility).BuildingId;
        if (!BuildingConfigLookupUtility.TryGetConfig(configs, facilityId, out var facilityConfig))
        {
            return default;
        }
        var activity = DroneStationRangeUtility.GetActivityBounds(manager.GetComponentData<GridPosition>(facility).Value,
            manager.GetComponentData<BuildingFootprint>(facility).Size, manager.GetComponentData<Direction>(facility).dir,
            facilityConfig.DroneStation.RangeInChunks);

        var candidates = new List<(int2 Cell, uint Rank)>();
        for (int y = minimum; y < maximum; y++)
        {
            for (int x = minimum; x < maximum; x++)
            {
                var cell = new int2(x, y);
                if (activity.Contains(cell) && !occupied.Contains(cell))
                {
                    uint rank = math.hash(new uint3(unchecked((uint)x), unchecked((uint)y), settings.WorldSeed));
                    candidates.Add((cell, rank));
                }
            }
        }
        candidates.Sort(CompareCandidates);
        var result = new WaterSourceWorldState();
        int count = math.min(settings.StartingWaterSourceCount, candidates.Count);
        for (int i = 0; i < count; i++)
        {
            result.Cells.Add(candidates[i].Cell);
        }
        return result;
    }

    internal static void Publish(EntityManager manager, in WaterSourceWorldState sources)
    {
        Entity entity = manager.CreateEntity(typeof(WaterSourceWorldState));
        manager.SetComponentData(entity, sources);
    }

    private static Entity GetConfigEntity(EntityManager manager)
    {
        using var query = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        return query.GetSingletonEntity();
    }

    private static HashSet<int2> ReadOccupiedCells(EntityManager manager)
    {
        var occupied = new HashSet<int2>();
        using var buildings = manager.CreateEntityQuery(typeof(GridPosition), typeof(BuildingFootprint), typeof(Direction));
        using var entityArray = buildings.ToEntityArray(Allocator.Temp);
        foreach (Entity entity in entityArray)
        {
            int2 origin = manager.GetComponentData<GridPosition>(entity).Value;
            int2 size = BuildingFootprintUtility.GetEffectiveSize(manager.GetComponentData<BuildingFootprint>(entity).Size,
                manager.GetComponentData<Direction>(entity).dir);
            for (int y = 0; y < size.y; y++)
            {
                for (int x = 0; x < size.x; x++)
                {
                    occupied.Add(origin + new int2(x, y));
                }
            }
        }
        using var resources = manager.CreateEntityQuery(typeof(ResourceNode), typeof(GridPosition));
        using var positions = resources.ToComponentDataArray<GridPosition>(Allocator.Temp);
        foreach (var position in positions)
        {
            occupied.Add(position.Value);
        }
        return occupied;
    }

    private static int CompareCandidates((int2 Cell, uint Rank) left, (int2 Cell, uint Rank) right)
    {
        int comparison = left.Rank.CompareTo(right.Rank);
        if (comparison != 0)
        {
            return comparison;
        }
        comparison = left.Cell.x.CompareTo(right.Cell.x);
        return comparison != 0 ? comparison : left.Cell.y.CompareTo(right.Cell.y);
    }
}
