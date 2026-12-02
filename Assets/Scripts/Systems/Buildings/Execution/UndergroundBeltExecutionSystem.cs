using Unity.Burst;
using Unity.Entities;
using Unity.Mathematics;

[UpdateInGroup(typeof(BuildingExecutionGroup))]
[BurstCompile]
public partial struct UndergroundBeltExecutionSystem : ISystem
{
    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        state.Dependency = new AdvanceUndergroundBeltJob().ScheduleParallel(state.Dependency);
    }
}

[BurstCompile]
internal partial struct AdvanceUndergroundBeltJob : IJobEntity
{
    public void Execute(in UndergroundBeltDecision plan, ref DynamicBuffer<UndergroundBeltCargo> queue)
    {
        if (plan.Travel <= 0) return;
        double limit = plan.HeadLimit;
        for (int i = 0; i < queue.Length; i++)
        {
            var item = queue[i];
            double previous = item.Distance;
            item.Distance = math.max(previous, math.min(previous + plan.Travel, limit));
            queue[i] = item;
            limit = previous - GameConstants.ItemSpacing;
        }
    }
}
