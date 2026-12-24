using Unity.Entities;

/// <summary>이송 뒤 취수 결과를 반영한다. 이번에 들어간 물은 다음 틱부터 출고한다.</summary>
[UpdateInGroup(typeof(BuildingStateApplyGroup))]
[UpdateAfter(typeof(FluidTransportApplySystem))]
[UpdateBefore(typeof(ConstructionLifecycleApplySystem))]
public partial class WaterIntakeProductionApplySystem : SystemBase
{
    private EntityQuery _configuration;

    protected override void OnCreate()
    {
        _configuration = GetEntityQuery(ComponentType.ReadOnly<FluidConfig>(), ComponentType.ReadOnly<WaterIntakeProductionResult>());
        RequireForUpdate(_configuration);
    }

    protected override void OnUpdate()
    {
        foreach (var result in EntityManager.GetBuffer<WaterIntakeProductionResult>(_configuration.GetSingletonEntity(), true))
        {
            if (result.CompletedCycles > 0)
            {
                var inventory = EntityManager.GetBuffer<FluidInventoryElement>(result.Building);
                var config = EntityManager.GetComponentData<FluidBuilding>(result.Building).Config;
                var current = FluidInventoryUtility.ReadOutput(inventory, result.FluidId);
                var total = FluidInventoryUtility.ProductionTotal(current, config.AmountPerCycle,
                    config.OutputCapacity, result.CompletedCycles);
                FluidInventoryUtility.SetAmount(ref inventory, total);
            }
            EntityManager.SetComponentData(result.Building, new WaterIntakeState { ElapsedSeconds = result.ElapsedSeconds });
        }
    }
}
