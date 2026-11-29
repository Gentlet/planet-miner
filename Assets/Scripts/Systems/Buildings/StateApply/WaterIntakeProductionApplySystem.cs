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
            if (result.Amount > 0)
            {
                var inventory = EntityManager.GetBuffer<FluidInventoryElement>(result.Building);
                FluidInventoryUtility.ApplyAmount(ref inventory, result.FluidId, FluidInventoryMode.Output, result.Amount);
            }
            EntityManager.SetComponentData(result.Building, new WaterIntakeState { ElapsedSeconds = result.ElapsedSeconds });
        }
    }
}
