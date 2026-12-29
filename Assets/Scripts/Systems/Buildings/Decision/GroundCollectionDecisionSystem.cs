using Unity.Burst;
using Unity.Collections;
using Unity.Entities;

/// <summary>확정 전력과 사전 탐색 결과로 이 틱의 수집 후보 우선순위와 수량 상한을 정한다.</summary>
[UpdateInGroup(typeof(BuildingDecisionGroup))]
public partial struct GroundCollectionDecisionSystem : ISystem
{
    public void OnCreate(ref SystemState state) => state.RequireForUpdate<GroundCollectionDecision>();

    public void OnUpdate(ref SystemState state)
    {
        state.Dependency = new DecideGroundCollectionJob
        {
            Demands = SystemAPI.GetComponentLookup<PowerDemand>(true),
            Supplies = SystemAPI.GetComponentLookup<PowerSupplyResult>(true)
        }.ScheduleParallel(state.Dependency);
    }
}

[BurstCompile]
internal partial struct DecideGroundCollectionJob : IJobEntity
{
    [ReadOnly] public ComponentLookup<PowerDemand> Demands;
    [ReadOnly] public ComponentLookup<PowerSupplyResult> Supplies;

    private void Execute(Entity entity, in BuildingBehavior behavior, ref DynamicBuffer<GroundCollectionCandidate> candidates,
        ref GroundCollectionDecision decision)
    {
        decision = default;
        if (candidates.IsEmpty ||
            !PowerFrameUtility.TryGetAllocatedPower(entity, Demands, Supplies, out var supply, out _) ||
            !supply.MeetsStartPower(behavior.MinimumPowerRatio))
        {
            return;
        }
        candidates.AsNativeArray().Sort();
        decision.Limit = behavior.Limit;
    }
}
