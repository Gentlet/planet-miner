using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

[UpdateInGroup(typeof(BuildingDecisionGroup))]
public partial struct UndergroundBeltDecisionSystem : ISystem
{
    public void OnCreate(ref SystemState state)
    {
        state.RequireForUpdate(SystemAPI.QueryBuilder().WithAll<UndergroundBeltDecision>()
            .WithOptions(EntityQueryOptions.IncludeDisabledEntities).Build());
        state.RequireForUpdate<ItemSpatialIndexFence>();
        state.RequireForUpdate<ResearchStatBonuses>();
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        ref var fence = ref SystemAPI.GetSingletonRW<ItemSpatialIndexFence>().ValueRW;
        var job = new PlanUndergroundBeltJob
        {
            Cells = SystemAPI.GetSingleton<ItemSpatialIndex>().Map,
            Positions = SystemAPI.GetComponentLookup<GridPosition>(true),
            Movement = SystemAPI.GetComponentLookup<BeltMovementState>(true),
            Destroy = SystemAPI.GetComponentLookup<DestroyItemRequest>(true),
            DisabledEnds = SystemAPI.GetComponentLookup<Disabled>(true),
            Demolition = SystemAPI.GetComponentLookup<PendingBuildingDemolition>(true),
            Cargo = SystemAPI.GetBufferLookup<UndergroundBeltCargo>(true),
            Bonus = SystemAPI.GetSingleton<ResearchStatBonuses>().UndergroundBeltSpeed,
            Delta = math.clamp(SystemAPI.Time.DeltaTime, 0f, GameConstants.MaxSimulationDeltaTime)
        };
        state.Dependency = job.ScheduleParallel(JobHandle.CombineDependencies(state.Dependency, fence.State.GetReaderDependency()));
        fence.State.AddReader(state.Dependency);
    }
}

[BurstCompile]
[WithOptions(EntityQueryOptions.IncludeDisabledEntities)]
internal partial struct PlanUndergroundBeltJob : IJobEntity
{
    [ReadOnly] public NativeParallelMultiHashMap<int2, Entity> Cells;
    [ReadOnly] public ComponentLookup<GridPosition> Positions;
    [ReadOnly] public ComponentLookup<BeltMovementState> Movement;
    [ReadOnly] public ComponentLookup<DestroyItemRequest> Destroy;
    [ReadOnly] public ComponentLookup<Disabled> DisabledEnds;
    [ReadOnly] public ComponentLookup<PendingBuildingDemolition> Demolition;
    [ReadOnly] public BufferLookup<UndergroundBeltCargo> Cargo;
    public double Bonus;
    public float Delta;

    public void Execute(Entity entrance, in UndergroundEndpoint end, ref UndergroundBeltDecision plan)
    {
        plan = default;
        var queue = Cargo[entrance];
        int2 start = Positions[entrance].Value;
        int2 finish = Positions[end.Partner].Value;
        double length = new UndergroundSegment(start, finish).Distance;
        if (Demolition.HasComponent(entrance))
        {
            // 거리 초과로 정지한 통로도 입구 공간이 비면 실물 하나를 드론이 회수할 수 있다.
            ReadSurface(start, UndergroundBeltPort.Entrance, out _, out float nearest);
            plan.RecoverAtEntrance = queue.Length > 0 && nearest >= GameConstants.ItemSpacing;
            return;
        }
        if (DisabledEnds.HasComponent(entrance) || DisabledEnds.HasComponent(end.Partner) ||
            length - 1 > end.Transport.MaximumGap || Delta <= 0) return;
        plan.Travel = (double)end.Transport.Speed * (1d + Bonus) * Delta;
        ReadSurface(finish, UndergroundBeltPort.Exit, out _, out float clearance);
        plan.HeadLimit = length - math.max(0f, GameConstants.ItemSpacing - clearance);
        plan.Release = queue.Length > 0 && queue[0].Distance >= length &&
            clearance >= GameConstants.ItemSpacing - GameConstants.AlignmentEpsilon;
        if (queue.Length == 0 || queue[queue.Length - 1].Distance >= GameConstants.ItemSpacing)
            ReadSurface(start, UndergroundBeltPort.Entrance, out plan.Incoming, out _);
    }

    private void ReadSurface(int2 cell, UndergroundBeltPort port, out Entity atCentre, out float clearance)
    {
        atCentre = Entity.Null;
        clearance = float.MaxValue;
        if (!Cells.TryGetFirstValue(cell, out var item, out var iterator)) return;
        do
        {
            if (!Movement.TryGetComponent(item, out var state) || !Movement.IsComponentEnabled(item) ||
                (Destroy.HasComponent(item) && Destroy.IsComponentEnabled(item))) continue;
            float offset = state.Progress - 0.5f;
            float distance = math.abs(offset);
            // 중심 이전에 복원된 출구 실물은 방출 위치로 다가오므로 중심을 지나 최소 간격을 확보할 때까지 기다린다.
            float itemClearance = port == UndergroundBeltPort.Exit ? math.max(0f, offset) : distance;
            clearance = math.min(clearance, itemClearance);
            if (distance <= GameConstants.AlignmentEpsilon) atCentre = item;
        } while (Cells.TryGetNextValue(out item, ref iterator));
    }
}
