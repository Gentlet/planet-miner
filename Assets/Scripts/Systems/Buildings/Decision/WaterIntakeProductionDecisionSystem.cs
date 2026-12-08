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
            double amount = FluidInventoryUtility.GetAmount(inventory, config.ProducedFluidId, FluidInventoryMode.Output);
            // 이송으로 비워지는 공간을 이 틱의 취수 생산에 사용하지 않는다.
            double maximumCycles = Math.Floor((config.OutputCapacity - amount) / config.AmountPerCycle);
            if (maximumCycles > 0)
            {
                decisions.Add(new WaterIntakeProductionDecisionElement { Building = intake, MaximumCycles = maximumCycles });
            }
        }
    }
}
