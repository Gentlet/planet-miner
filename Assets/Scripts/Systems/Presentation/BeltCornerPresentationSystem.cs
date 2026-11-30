using Unity.Burst;
using Unity.Entities;
using Unity.Jobs;
using Unity.Rendering;

[UpdateInGroup(typeof(PresentationSystemGroup))]
[UpdateBefore(typeof(EntitiesGraphicsSystem))]
[BurstCompile]
internal partial struct BeltCornerPresentationSystem : ISystem
{
    public void OnCreate(ref SystemState state)
    {
        state.RequireForUpdate(SystemAPI.QueryBuilder()
            .WithAll<BeltComponent, BuildingCornerRenderVariants>().Build());
        state.RequireForUpdate<BeltSpatialIndex>();
        state.RequireForUpdate<BeltSpatialIndexFence>();
        state.RequireForUpdate<BuildingSpatialIndex>();
        state.RequireForUpdate<BuildingSpatialIndexFence>();
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        ref var beltFence = ref SystemAPI.GetSingletonRW<BeltSpatialIndexFence>().ValueRW;
        ref var buildingFence = ref SystemAPI.GetSingletonRW<BuildingSpatialIndexFence>().ValueRW;
        var job = new SelectBeltVisualJob
        {
            Cells = new RuntimeBeltPathCells
            {
                RoutingBelts = new RuntimeRoutingBeltCells
                {
                    Belts = SystemAPI.GetSingleton<BeltSpatialIndex>().Map,
                    Directions = SystemAPI.GetComponentLookup<Direction>(true),
                    PlacementStamps = SystemAPI.GetComponentLookup<PlacementStamp>(true),
                    PendingDemolitions = SystemAPI.GetComponentLookup<PendingBuildingDemolition>(true)
                },
                Buildings = SystemAPI.GetSingleton<BuildingSpatialIndex>().Map,
                OutputDecisions = SystemAPI.GetComponentLookup<BuildingItemOutputDecision>(true),
                Splitters = SystemAPI.GetComponentLookup<SplitterRoutingState>(true),
                Mergers = SystemAPI.GetComponentLookup<MergerRoutingState>(true)
            }
        };

        var dependencies = JobHandle.CombineDependencies(state.Dependency,
            beltFence.State.GetReaderDependency(), buildingFence.State.GetReaderDependency());
        var handle = job.ScheduleParallel(dependencies);
        // 다음 Synchronization이 공간 맵을 비우기 전에 이번 외형 Job의 읽기를 끝낸다.
        beltFence.State.AddReader(handle);
        buildingFence.State.AddReader(handle);
        state.Dependency = handle;
    }
}

[BurstCompile]
[WithAll(typeof(BeltComponent))]
internal partial struct SelectBeltVisualJob : IJobEntity
{
    public RuntimeBeltPathCells Cells;

    public void Execute(ref MaterialMeshInfo visual, in BuildingCornerRenderVariants variants, in GridPosition position,
        in Direction direction)
    {
        DirectionEnum exit = direction.dir;
        DirectionEnum entry = BeltPathUtility.GetEntryDirection(position.Value, exit, Cells);
        MaterialMeshInfo selected = variants.Straight;
        if (entry != exit)
        {
            // Up 출구 기준 원본은 왼쪽 입구다. 오른쪽 입구에는 시계 방향으로 90도 돌린 UV를 사용한다.
            DirectionEnum fromLeft = RoutingDirectionUtility.RotateQuarterTurns(exit, RoutingDirectionUtility.RightQuarterTurns);
            selected = entry == fromLeft ? variants.Corner : variants.ClockwiseCorner;
        }

        if (visual.Material != selected.Material || visual.Mesh != selected.Mesh)
        {
            visual = selected;
        }
    }
}
