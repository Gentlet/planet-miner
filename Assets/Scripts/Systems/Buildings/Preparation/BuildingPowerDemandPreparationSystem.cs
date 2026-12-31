using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

/// <summary>작업 전력 자격과 정박 충전 계획으로 수요와 소비 의사를 작성한다. 공급 결과는 사용하지 않는다.</summary>
[UpdateInGroup(typeof(SimulationPreparationGroup))]
public partial struct BuildingPowerDemandPreparationSystem : ISystem
{
    private EntityQuery _consumerQuery;

    public void OnCreate(ref SystemState state)
    {
        _consumerQuery = SystemAPI.QueryBuilder().WithAll<PowerConsumer, PowerDemand>()
            .WithAll<BuildingIdentity>().WithNone<PendingBuildingDemolition>()
            .WithOptions(EntityQueryOptions.IgnoreComponentEnabledState).Build();
    }

    public void OnUpdate(ref SystemState state)
    {
        var validationOwner = state.World.GetOrCreateSystemManaged<PowerValidationInitializationSystem>();
        var dependency = validationOwner.GetDependency(state.Dependency);
        dependency = new ResetPowerDemandJob().ScheduleParallel(dependency);

        Entity configEntity = SystemAPI.TryGetSingletonEntity<BuildingConfig>(out var config) ? config : Entity.Null;
        var prepare = new PrepareBuildingPowerDemandJob
        {
            EntityHandle = SystemAPI.GetEntityTypeHandle(),
            PowerDemandHandle = SystemAPI.GetComponentTypeHandle<PowerDemand>(false),
            PowerConsumerHandle = SystemAPI.GetComponentTypeHandle<PowerConsumer>(false),
            IdentityHandle = SystemAPI.GetComponentTypeHandle<BuildingIdentity>(true),
            Validation = validationOwner.Validation, ConfigEntity = configEntity,
            ConfigLookup = SystemAPI.GetBufferLookup<BuildingConfigElement>(true),
            WorkLookup = SystemAPI.GetComponentLookup<WorkPowerPreparation>(true),
            ChargingLookup = SystemAPI.GetBufferLookup<DroneChargingPreparationElement>(true),
            DeltaTime = math.min(SystemAPI.Time.DeltaTime, GameConstants.MaxSimulationDeltaTime)
        }.ScheduleParallel(_consumerQuery, dependency);
        state.Dependency = prepare;
        validationOwner.Register(state.Dependency);
    }

}

[BurstCompile]
internal partial struct PrepareBuildingPowerDemandJob : IJobChunk
{
    [ReadOnly] public EntityTypeHandle EntityHandle;
    public ComponentTypeHandle<PowerDemand> PowerDemandHandle;
    public ComponentTypeHandle<PowerConsumer> PowerConsumerHandle;
    [ReadOnly] public ComponentTypeHandle<BuildingIdentity> IdentityHandle;

    private struct RegistryReadContext
    {
        public RegistryBufferReadCache<BuildingConfigElement> ConfigLookup;
    }

    public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
    {
        var entities = chunk.GetNativeArray(EntityHandle);
        var powerDemandValues = chunk.GetNativeArray(ref PowerDemandHandle);
        var powerDemandEnabled = chunk.GetEnabledMask(ref PowerDemandHandle);
        var powerConsumerEnabled = chunk.GetEnabledMask(ref PowerConsumerHandle);
        var buildingTypeValues = chunk.GetNativeArray(ref IdentityHandle);
        var registryRead = new RegistryReadContext();
        var enumerator = new ChunkEntityEnumerator(useEnabledMask, chunkEnabledMask, chunk.Count);
        while (enumerator.NextEntityIndex(out int index))
        {
            var demandRef = new RefRW<PowerDemand>(powerDemandValues, index);
            var typeValue = buildingTypeValues[index];
            ExecuteEntity(entities[index],
                ref demandRef.ValueRW,
                powerDemandEnabled.GetEnabledRefRW<PowerDemand>(index),
                powerConsumerEnabled.GetEnabledRefRW<PowerConsumer>(index),
                in typeValue, ref registryRead);
        }
    }

    [ReadOnly] public NativeReference<PowerValidationResult> Validation;
    public Entity ConfigEntity;
    [ReadOnly] public BufferLookup<BuildingConfigElement> ConfigLookup;
    [ReadOnly] public ComponentLookup<WorkPowerPreparation> WorkLookup;
    [ReadOnly] public BufferLookup<DroneChargingPreparationElement> ChargingLookup;
    public float DeltaTime;

    private void ExecuteEntity(Entity entity, ref PowerDemand demand, EnabledRefRW<PowerDemand> prepared, EnabledRefRW<PowerConsumer> intent, in BuildingIdentity type, ref RegistryReadContext registryRead)
    {
        if (Validation.Value.HasError)
        {
            return;
        }

        var configs = registryRead.ConfigLookup.Read(ConfigLookup, ConfigEntity);
        if (!BuildingConfigLookupUtility.TryGetConfig(configs, type.BuildingId, out var config))
        {
            return;
        }
        // 작업과 충전은 설정에서 상호 배타적이다. 작업 미준비는 정상적인 0 수요와 구별한다.
        if (config.Power.Work.IsPresent)
        {
            if (!WorkLookup.TryGetComponent(entity, out var work) || work.State == WorkPowerPreparationStateEnum.Unprepared)
            {
                return;
            }
            if (work.State == WorkPowerPreparationStateEnum.Requested)
            {
                demand.RequestedWorkPower = config.Power.Work.MaximumConsumption;
                demand.RequestedEnergy = demand.RequestedWorkPower * DeltaTime;
            }
        }
        else if (ChargingLookup.TryGetBuffer(entity, out var chargingPlan))
        {
            double chargingEnergy = 0d;
            foreach (var charging in chargingPlan)
            {
                chargingEnergy += charging.RequestedEnergy;
            }
            demand.RequestedEnergy = PowerFrameUtility.RoundEnergyUp(chargingEnergy);
        }
        intent.ValueRW = demand.RequestedEnergy > 0f;
        prepared.ValueRW = true;
    }
}
