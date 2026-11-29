using System;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>승인된 취수기의 생산 경과 시간과 완료 생산량을 적용 결과로 작성한다.</summary>
[UpdateInGroup(typeof(BuildingExecutionGroup))]
public partial class WaterIntakeProductionExecutionSystem : SystemBase
{
    private EntityQuery _configuration;

    protected override void OnCreate()
    {
        _configuration = GetEntityQuery(ComponentType.ReadOnly<FluidConfig>(), ComponentType.ReadOnly<WaterIntakeProductionDecisionElement>(),
            ComponentType.ReadWrite<WaterIntakeProductionResult>());
        RequireForUpdate(_configuration);
    }

    protected override void OnUpdate()
    {
        Entity owner = _configuration.GetSingletonEntity();
        var results = EntityManager.GetBuffer<WaterIntakeProductionResult>(owner);
        results.Clear();
        double elapsed = math.clamp(SystemAPI.Time.DeltaTime, 0f, GameConstants.MaxSimulationDeltaTime);
        if (elapsed <= 0)
        {
            return;
        }

        foreach (var decision in EntityManager.GetBuffer<WaterIntakeProductionDecisionElement>(owner, true))
        {
            var config = EntityManager.GetComponentData<FluidBuilding>(decision.Building).Config;
            double seconds = EntityManager.GetComponentData<WaterIntakeState>(decision.Building).ElapsedSeconds + elapsed;
            double producedCycles = Math.Min(Math.Floor(seconds / config.CycleSeconds), decision.MaximumCycles);
            results.Add(new WaterIntakeProductionResult
            {
                Building = decision.Building,
                FluidId = config.ProducedFluidId,
                Amount = producedCycles * config.AmountPerCycle,
                ElapsedSeconds = producedCycles == decision.MaximumCycles ? 0 : Math.Max(0, seconds - producedCycles * config.CycleSeconds)
            });
        }
    }
}
