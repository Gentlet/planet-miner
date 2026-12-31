using Unity.Burst;
using Unity.Collections;
using Unity.Entities;

public struct FluidPumpWorkPreparation : IComponentData
{
    public bool CanTransfer;
}

/// <summary>지난 EndBuilding에서 확정된 양쪽 망으로 작업 자격을 얻는다. 기존 건물 전력 수요 시스템이 요청을 작성한다.</summary>
[UpdateInGroup(typeof(SimulationPreparationGroup))]
[UpdateBefore(typeof(BuildingPowerDemandPreparationSystem))]
public partial class FluidPumpWorkPreparationSystem : SystemBase
{
    private EntityQuery _fluidConfig;
    private EntityQuery _pumps;

    protected override void OnCreate()
    {
        _fluidConfig = GetEntityQuery(ComponentType.ReadOnly<FluidConfig>());
        _pumps = GetEntityQuery(ComponentType.ReadOnly<FluidBuilding>(), ComponentType.ReadWrite<FluidPumpWorkPreparation>());
        RequireForUpdate(_pumps);
    }

    protected override void OnUpdate()
    {
        Entity configEntity = _fluidConfig.IsEmptyIgnoreFilter ? Entity.Null : _fluidConfig.GetSingletonEntity();
        FluidNetworkWorldState networkState = configEntity != Entity.Null && EntityManager.HasComponent<FluidNetworkWorldState>(configEntity)
            ? EntityManager.GetComponentObject<FluidNetworkWorldState>(configEntity) : null;
        using var pumps = _pumps.ToEntityArray(Allocator.Temp);
        foreach (Entity pump in pumps)
        {
            bool canTransfer = networkState != null && !EntityManager.HasComponent<PendingBuildingDemolition>(pump) &&
                FluidPumpConnectionUtility.TryGetNetworks(EntityManager, networkState, pump, out var source, out var target, out _) &&
                source.Amount > 0 && target.Amount < target.Capacity && (target.Amount == 0 || target.FluidId == source.FluidId);
            EntityManager.SetComponentData(pump, new FluidPumpWorkPreparation { CanTransfer = canTransfer });
        }

        // 관리 객체인 유체망의 판정은 위에서 끝내고, 다른 작업의 전력 쓰기와는 Job 의존성으로 연결한다.
        Dependency = new PreparePumpWorkPowerJob().ScheduleParallel(Dependency);
    }
}

[BurstCompile, WithAll(typeof(FluidBuilding))]
internal partial struct PreparePumpWorkPowerJob : IJobEntity
{
    private void Execute(in FluidPumpWorkPreparation pump, ref WorkPowerPreparation power)
    {
        power = WorkPowerPreparation.FromEligibility(prepared: true, canWork: pump.CanTransfer);
    }
}
