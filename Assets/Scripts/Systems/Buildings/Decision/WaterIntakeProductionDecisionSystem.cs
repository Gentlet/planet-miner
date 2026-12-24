using System;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>샘과 현재 버퍼 공간으로 이번 틱의 취수 생산 자격과 주기 한도를 정한다.</summary>
[UpdateInGroup(typeof(BuildingDecisionGroup))]
public partial class WaterIntakeProductionDecisionSystem : SystemBase
{
    private EntityQuery _configuration;
    private EntityQuery _intakes;

    protected override void OnCreate()
    {
        _configuration = GetEntityQuery(ComponentType.ReadOnly<FluidConfig>(),
            ComponentType.ReadWrite<WaterIntakeProductionDecisionElement>());
        _intakes = GetEntityQuery(ComponentType.ReadOnly<FluidBuilding>(), ComponentType.ReadOnly<GridPosition>(),
            ComponentType.ReadOnly<WaterIntakeState>(), ComponentType.ReadOnly<FluidInventoryElement>(),
            ComponentType.Exclude<PendingBuildingDemolition>());
        RequireForUpdate(_configuration);
    }

    protected override void OnUpdate()
    {
        var decisions = EntityManager.GetBuffer<WaterIntakeProductionDecisionElement>(_configuration.GetSingletonEntity());
        decisions.Clear();
        if (!SystemAPI.TryGetSingletonBuffer<FluidSourceElement>(out var sources, true))
        {
            return;
        }
        if (sources.IsEmpty || _intakes.IsEmptyIgnoreFilter)
        {
            return;
        }

        using var sourceFluids = new NativeParallelHashMap<int2, int>(sources.Length, Allocator.Temp);
        foreach (var source in sources)
        {
            sourceFluids.TryAdd(source.Cell, source.FluidId);
        }

        using var intakes = _intakes.ToEntityArray(Allocator.Temp);
        foreach (Entity intake in intakes)
        {
            var config = EntityManager.GetComponentData<FluidBuilding>(intake).Config;
            if (!sourceFluids.TryGetValue(EntityManager.GetComponentData<GridPosition>(intake).Value, out int fluidId) ||
                fluidId != config.ProducedFluidId)
            {
                continue;
            }
            var inventory = EntityManager.GetBuffer<FluidInventoryElement>(intake, true);
            var output = FluidInventoryUtility.ReadOutput(inventory, config.ProducedFluidId);
            // 이송으로 비워지는 공간을 이 틱의 취수 생산에 사용하지 않는다.
            if (output.Amount >= config.OutputCapacity)
            {
                continue;
            }
            // 나눗셈을 내림하면 마지막 한 주기를 놓칠 수 있다. 실제 적용과 같은 주기량으로 최종 한도를 확인한다.
            double maximumCycles = Math.Ceiling((config.OutputCapacity - output.Amount) / config.AmountPerCycle);
            var total = FluidInventoryUtility.ProductionTotal(output, config.AmountPerCycle, config.OutputCapacity, maximumCycles);
            if (total.Amount > config.OutputCapacity)
            {
                maximumCycles--;
            }
            if (maximumCycles > 0)
            {
                decisions.Add(new WaterIntakeProductionDecisionElement { Building = intake, MaximumCycles = maximumCycles });
            }
        }
    }
}
