using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

/// <summary>이번 틱 선택/토폴로지와 준비된 수요/가용량에서 망별 유한 전력 예산을 배정한다.</summary>
[UpdateInGroup(typeof(PowerReservationGroup), OrderLast = true)]
[UpdateAfter(typeof(PowerGridTopologyReservationSystem))]
public partial struct PowerBudgetReservationSystem : ISystem
{
    private EntityQuery _generators;
    private EntityQuery _consumers;

    public void OnCreate(ref SystemState state)
    {
        _generators = SystemAPI.QueryBuilder().WithAll<PowerGenerator>().WithNone<PendingBuildingDemolition>().WithOptions(EntityQueryOptions.IgnoreComponentEnabledState).Build();
        _consumers = SystemAPI.QueryBuilder().WithAll<PowerConsumer>().WithNone<PendingBuildingDemolition>().WithOptions(EntityQueryOptions.IgnoreComponentEnabledState).Build();
    }

    public void OnUpdate(ref SystemState state)
    {
        var validationOwner = state.World.GetOrCreateSystemManaged<PowerValidationInitializationSystem>();
        var dependency = validationOwner.GetDependency(state.Dependency);
        // 입력 검증이 중단되거나 배정 대상이 없어도 지난 틱의 예약은 사용할 수 없다.
        dependency = new ResetPowerSupplyReservationJob().ScheduleParallel(dependency);
        Entity configEntity = SystemAPI.TryGetSingletonEntity<BuildingConfig>(out var config) ? config : Entity.Null;
        var generators = _generators.ToEntityListAsync(Allocator.TempJob, dependency, out var generatorsReady);
        var consumers = _consumers.ToEntityListAsync(Allocator.TempJob, dependency, out var consumersReady);
        var ready = new NativeReference<bool>(Allocator.TempJob);
        var generatorInputs = new NativeList<PowerGeneratorBudgetInput>(Allocator.TempJob);
        var consumerInputs = new NativeList<PowerConsumerBudgetInput>(Allocator.TempJob);
        var demands = SystemAPI.GetComponentLookup<PowerDemand>(true);

        var validation = new ValidatePowerBudgetsJob
        {
            Generators = generators.AsDeferredJobArray(), Consumers = consumers.AsDeferredJobArray(),
            DisabledLookup = SystemAPI.GetComponentLookup<Disabled>(true),
            PendingBuildingDemolitionLookup = SystemAPI.GetComponentLookup<PendingBuildingDemolition>(true),
            PowerDemandLookup = demands,
            PowerGeneratorSupplyPlanLookup = SystemAPI.GetComponentLookup<PowerGeneratorSupplyPlan>(true),
            PowerGridConnectionDecisionLookup = SystemAPI.GetComponentLookup<PowerGridConnectionDecision>(true),
            PowerGridTopologyDecisionLookup = SystemAPI.GetComponentLookup<PowerGridTopologyDecision>(true),
            PowerPoleLookup = SystemAPI.GetComponentLookup<PowerPole>(true),
            PrefabLookup = SystemAPI.GetComponentLookup<Prefab>(true),
            Validation = validationOwner.Validation,
            GeneratorInputs = generatorInputs, ConsumerInputs = consumerInputs,
            Ready = ready
        }.Schedule(JobHandle.CombineDependencies(JobHandle.CombineDependencies(generatorsReady, consumersReady), state.Dependency));
        var handle = new AllocatePowerBudgetsJob
        {
            Validation = validationOwner.Validation,
            GeneratorInputs = generatorInputs, ConsumerInputs = consumerInputs,
            Ready = ready,
            Generators = generators.AsDeferredJobArray(),
            Consumers = consumers.AsDeferredJobArray(),
            ConfigEntity = configEntity,
            ConfigLookup = SystemAPI.GetBufferLookup<BuildingConfigElement>(true),
            Identities = SystemAPI.GetComponentLookup<BuildingIdentity>(true),
            ConsumerLookup = SystemAPI.GetComponentLookup<PowerConsumer>(true),
            GeneratorLookup = SystemAPI.GetComponentLookup<PowerGenerator>(true),
            FuelLookup = SystemAPI.GetComponentLookup<FuelEnergyState>(true),
            FuelSlots = SystemAPI.GetComponentLookup<FuelStorageSlots>(true),
            Stored = SystemAPI.GetBufferLookup<StorageSlotElement>(true),
            FuelSpends = SystemAPI.GetBufferLookup<PowerFuelSpend>(),
            GeneratorPlans = SystemAPI.GetComponentLookup<PowerGeneratorSupplyPlan>(),
            Reservations = SystemAPI.GetComponentLookup<PowerSupplyReservation>(),
            DeltaTime = math.min(SystemAPI.Time.DeltaTime, GameConstants.MaxSimulationDeltaTime)
        }.Schedule(JobHandle.CombineDependencies(validation, state.Dependency));
        state.Dependency = JobHandle.CombineDependencies(
            JobHandle.CombineDependencies(generators.Dispose(handle), consumers.Dispose(handle), ready.Dispose(handle)),
            JobHandle.CombineDependencies(generatorInputs.Dispose(handle), consumerInputs.Dispose(handle)));
        validationOwner.Register(state.Dependency);
    }

}

[BurstCompile, WithOptions(EntityQueryOptions.IncludeDisabledEntities | EntityQueryOptions.IgnoreComponentEnabledState)]
internal partial struct ResetPowerSupplyReservationJob : IJobEntity
{
    private void Execute(ref PowerSupplyReservation reservation, EnabledRefRW<PowerSupplyReservation> prepared)
    {
        reservation = default;
        prepared.ValueRW = false;
    }
}

// 집계는 이 Job 안의 임시 파생 값이며 별도 ECS 원본이나 공개 망 상태가 아니다.
internal struct PowerGridBudget
{
    public Entity Representative;
    public PowerBudgetAmount Requested;
    public PowerBudgetAmount BaseAvailable;
    public PowerBudgetAmount FuelAvailable;
    public PowerBudgetAmount Assigned;
    public PowerBudgetAmount StartRequested;
    public PowerBudgetAmount StartAvailable;
    public double SupplyRatio;
    public float StartSupplyRatio;

    // 발전기별 내림과 연료 계획이 끝난 망에서만 이번 틱의 두 비율을 확정한다.
    public void CompleteAllocation()
    {
        SupplyRatio = Assigned.Ratio(Requested);
        StartSupplyRatio = Assigned.HasEnergy ? StartAvailable.StartRatio(StartRequested) : 0f;
    }
}

internal struct PowerGeneratorBudgetInput
{
    public Entity Representative;
    public bool PowerSettingsRead;
    public bool AtLimit;
    public float RatedEnergy;
}

internal struct PowerConsumerBudgetInput
{
    public Entity Representative;
    public float RequestedEnergy;
    public float RequestedWorkPower;
}

[BurstCompile]
internal struct AllocatePowerBudgetsJob : IJob
{
    [ReadOnly] public NativeReference<PowerValidationResult> Validation;
    [ReadOnly] public NativeReference<bool> Ready;
    [ReadOnly] public NativeArray<Entity> Generators;
    [ReadOnly] public NativeArray<Entity> Consumers;
    public NativeList<PowerGeneratorBudgetInput> GeneratorInputs;
    [ReadOnly] public NativeList<PowerConsumerBudgetInput> ConsumerInputs;
    public Entity ConfigEntity;
    [ReadOnly] public BufferLookup<BuildingConfigElement> ConfigLookup;
    [ReadOnly] public ComponentLookup<BuildingIdentity> Identities;
    [ReadOnly] public ComponentLookup<PowerConsumer> ConsumerLookup;
    [ReadOnly] public ComponentLookup<PowerGenerator> GeneratorLookup;
    [ReadOnly] public ComponentLookup<FuelEnergyState> FuelLookup;
    [ReadOnly] public ComponentLookup<FuelStorageSlots> FuelSlots;
    [ReadOnly] public BufferLookup<StorageSlotElement> Stored;
    public BufferLookup<PowerFuelSpend> FuelSpends;
    public ComponentLookup<PowerGeneratorSupplyPlan> GeneratorPlans;
    public ComponentLookup<PowerSupplyReservation> Reservations;
    public float DeltaTime;

    public void Execute()
    {
        if (Validation.Value.HasError || !Ready.Value)
        {
            return;
        }

        // 정밀 합계는 대표 전봇대마다 하나만 둔다. 장치 수만큼 큰 예산 구조체를 예약하거나 복사하지 않는다.
        using var indices = new NativeParallelHashMap<Entity, int>(math.max(1, Generators.Length + Consumers.Length), Allocator.Temp);
        using var budgets = new NativeList<PowerGridBudget>(Allocator.Temp);
        CollectBudgets(indices, budgets);
        DynamicBuffer<BuildingConfigElement> configs = default;
        for (int i = 0; i < budgets.Length; i++)
        {
            ref var budget = ref budgets.ElementAt(i);
            var baseAllocation = budget.Requested.Min(budget.BaseAvailable);
            var fuelAllocation = budget.Requested.Subtract(baseAllocation).Min(budget.FuelAvailable);
            AllocateGenerators(budget.Representative, usesFuel: false, baseAllocation, ref configs);
            AllocateGenerators(budget.Representative, usesFuel: true, fuelAllocation, ref configs);
        }
        // 발전기 float 예산을 반영한 합계로 공급률을 다시 계산하여 소비자에게 더 큰 예산을 게시하지 않는다.
        for (int i = 0; i < Generators.Length; i++)
        {
            Entity generator = Generators[i];
            Entity representative = GeneratorInputs[i].Representative;
            var plan = GeneratorPlans[generator];
            if (FuelSlots.TryGetComponent(generator, out var fuelSlots) && FuelSpends.TryGetBuffer(generator, out var spends))
            {
                if (!configs.IsCreated)
                    configs = ConfigLookup[ConfigEntity];
                spends.Clear();
                plan.ExpectedFuel = FuelLookup[generator];
                if (BuildingConfigLookupUtility.TryGetConfig(configs, Identities[generator].BuildingId, out var config) &&
                    PowerFuelUtility.TryPlan(plan.ExpectedFuel, plan.AllocatedEnergy, Stored[generator],
                        fuelSlots, config, out var planned, out plan.PlannedFuel))
                {
                    foreach (var spend in planned)
                        spends.Add(spend);
                }
            }
            GeneratorPlans[generator] = plan;
            if (representative == Entity.Null)
            {
                continue;
            }
            budgets.ElementAt(indices[representative]).Assigned.Add(plan.AllocatedEnergy);
        }
        for (int i = 0; i < budgets.Length; i++)
        {
            budgets.ElementAt(i).CompleteAllocation();
        }
        PrepareConsumerReservations(indices, budgets);
    }

    private static int GetBudgetIndex(Entity representative, NativeParallelHashMap<Entity, int> indices,
        NativeList<PowerGridBudget> budgets)
    {
        if (indices.TryGetValue(representative, out int index)) return index;
        index = budgets.Length;
        indices.Add(representative, index);
        budgets.Add(new PowerGridBudget { Representative = representative });
        return index;
    }

    private void CollectBudgets(NativeParallelHashMap<Entity, int> indices, NativeList<PowerGridBudget> budgets)
    {
        for (int i = 0; i < Generators.Length; i++)
        {
            Entity generator = Generators[i];
            Entity representative = GeneratorInputs[i].Representative;
            if (representative == Entity.Null)
            {
                continue;
            }
            int index = GetBudgetIndex(representative, indices, budgets);
            ref var budget = ref budgets.ElementAt(index);
            var plan = GeneratorPlans[generator];
            float available = GeneratorLookup.IsComponentEnabled(generator) ? plan.AvailableEnergy : 0f;
            // 작업/발전 정격은 틱 곱셈의 반올림 없이 비교한다. 연료 제한과 충전은 실제 에너지를 유지한다.
            budget.StartAvailable.Add(available > 0f && plan.AvailableRatedPower > 0f
                ? (double)plan.AvailableRatedPower * DeltaTime : available);
            if (!FuelSlots.HasComponent(generator))
            {
                budget.BaseAvailable.Add(available);
            }
            else
            {
                budget.FuelAvailable.Add(available);
            }
        }
        for (int i = 0; i < Consumers.Length; i++)
        {
            Entity consumer = Consumers[i];
            var input = ConsumerInputs[i];
            Entity representative = input.Representative;
            if (representative == Entity.Null)
            {
                continue;
            }
            int index = GetBudgetIndex(representative, indices, budgets);
            ref var budget = ref budgets.ElementAt(index);
            if (ConsumerLookup.IsComponentEnabled(consumer))
            {
                budget.Requested.Add(input.RequestedEnergy);
                budget.StartRequested.Add(input.RequestedWorkPower > 0f
                    ? (double)input.RequestedWorkPower * DeltaTime : input.RequestedEnergy);
            }
        }
    }

    private PowerGeneratorBudgetInput GetGeneratorPowerSettings(int index,
        ref DynamicBuffer<BuildingConfigElement> configs)
    {
        var input = GeneratorInputs[index];
        if (input.PowerSettingsRead)
        {
            return input;
        }
        if (!configs.IsCreated)
        {
            configs = ConfigLookup[ConfigEntity];
        }
        BuildingConfigLookupUtility.TryGetConfig(configs, Identities[Generators[index]].BuildingId, out var config);
        // 실제 배정은 가용량과 같은 float 틱 에너지에서 출발한다.
        input.RatedEnergy = config.Power.Generation.MaximumGeneration * DeltaTime;
        input.PowerSettingsRead = true;
        GeneratorInputs[index] = input;
        return input;
    }

    private void AllocateGenerators(Entity representative, bool usesFuel, PowerBudgetAmount remaining,
        ref DynamicBuffer<BuildingConfigElement> configs)
    {
        if (!remaining.HasEnergy)
        {
            return;
        }
        PowerBudgetAmount remainingRated = default;
        for (int i = 0; i < Generators.Length; i++)
        {
            if (FuelSlots.HasComponent(Generators[i]) == usesFuel && GeneratorInputs[i].Representative == representative)
            {
                remainingRated.Add(GetGeneratorPowerSettings(i, ref configs).RatedEnergy);
            }
        }
        while (remainingRated.HasEnergy && remaining.HasEnergy)
        {
            // 같은 순회 안에서는 제한 판정에 쓰는 총량을 유지한다.
            var passEnergy = remaining;
            var passRated = remainingRated;
            bool foundLimit = false;
            for (int i = 0; i < Generators.Length; i++)
            {
                Entity generator = Generators[i];
                if (FuelSlots.HasComponent(generator) != usesFuel || GeneratorInputs[i].Representative != representative)
                {
                    continue;
                }
                if (GeneratorInputs[i].AtLimit)
                {
                    continue;
                }
                var plan = GeneratorPlans[generator];
                float rated = GetGeneratorPowerSettings(i, ref configs).RatedEnergy;
                if (passEnergy.ExceedsLimit(rated, passRated, plan.AvailableEnergy))
                {
                    plan.AllocatedEnergy = plan.AvailableEnergy;
                    GeneratorPlans[generator] = plan;
                    remaining.Add(-plan.AvailableEnergy);
                    remainingRated.Add(-rated);
                    // 한 발전기는 한 망의 한 발전 방식에만 속한다. 이 틱의 다음 분배에서만 제외한다.
                    GeneratorInputs.ElementAt(i).AtLimit = true;
                    foundLimit = true;
                }
            }
            if (foundLimit)
            {
                continue;
            }
            double utilization = remaining.Ratio(remainingRated);
            for (int i = 0; i < Generators.Length; i++)
            {
                Entity generator = Generators[i];
                if (FuelSlots.HasComponent(generator) != usesFuel || GeneratorInputs[i].Representative != representative)
                {
                    continue;
                }
                if (GeneratorInputs[i].AtLimit)
                {
                    continue;
                }
                var plan = GeneratorPlans[generator];
                float rated = GetGeneratorPowerSettings(i, ref configs).RatedEnergy;
                plan.AllocatedEnergy = math.min(plan.AvailableEnergy, remaining.Allocate(rated, remainingRated, utilization));
                GeneratorPlans[generator] = plan;
            }
            break;
        }
    }

    private void PrepareConsumerReservations(NativeParallelHashMap<Entity, int> indices, NativeList<PowerGridBudget> budgets)
    {
        for (int i = 0; i < Consumers.Length; i++)
        {
            Entity consumer = Consumers[i];
            var input = ConsumerInputs[i];
            Entity representative = input.Representative;
            var reservation = default(PowerSupplyReservation);
            if (representative != Entity.Null)
            {
                ref var budget = ref budgets.ElementAt(indices[representative]);
                reservation.SupplyRatio = (float)budget.SupplyRatio;
                // 공통률이 float에서 0이 되어도 큰 개별 수요에 대한 몫은 표현할 수 있다.
                if (budget.SupplyRatio > 0d)
                {
                    reservation.AllocatedEnergy = budget.Assigned.Allocate(input.RequestedEnergy, budget.Requested, budget.SupplyRatio);
                    reservation.StartSupplyRatio = budget.StartSupplyRatio;
                }
            }
            Reservations[consumer] = reservation;
            Reservations.SetComponentEnabled(consumer, true);
        }
    }
}

[BurstCompile]
internal struct ValidatePowerBudgetsJob : IJob
{
    [ReadOnly] public NativeArray<Entity> Generators;
    [ReadOnly] public NativeArray<Entity> Consumers;
    [ReadOnly] public ComponentLookup<Disabled> DisabledLookup;
    [ReadOnly] public ComponentLookup<PendingBuildingDemolition> PendingBuildingDemolitionLookup;
    [ReadOnly] public ComponentLookup<PowerDemand> PowerDemandLookup;
    [ReadOnly] public ComponentLookup<PowerGeneratorSupplyPlan> PowerGeneratorSupplyPlanLookup;
    [ReadOnly] public ComponentLookup<PowerGridConnectionDecision> PowerGridConnectionDecisionLookup;
    [ReadOnly] public ComponentLookup<PowerGridTopologyDecision> PowerGridTopologyDecisionLookup;
    [ReadOnly] public ComponentLookup<PowerPole> PowerPoleLookup;
    [ReadOnly] public ComponentLookup<Prefab> PrefabLookup;
    public NativeReference<PowerValidationResult> Validation;
    public NativeReference<bool> Ready;
    public NativeList<PowerGeneratorBudgetInput> GeneratorInputs;
    public NativeList<PowerConsumerBudgetInput> ConsumerInputs;
    public void Execute()
    {
        if (Validation.Value.HasError || (Generators.Length == 0 && Consumers.Length == 0))
        {
            return;
        }
        foreach (Entity generator in Generators)
        {
            if (!PowerGeneratorSupplyPlanLookup.IsComponentEnabled(generator))
            {
                return;
            }
            if (!TryGetRepresentative(generator, out var representative))
            {
                return;
            }
            float available = PowerGeneratorSupplyPlanLookup[generator].AvailableEnergy;
            if (!math.isfinite(available) || available < 0f)
            {
                PowerValidationUtility.Fail(Validation, "[PowerBudgetReservationSystem] Invalid power frame input.");
                return;
            }
            GeneratorInputs.Add(new PowerGeneratorBudgetInput { Representative = representative });
        }
        foreach (Entity consumer in Consumers)
        {
            if (!PowerDemandLookup.IsComponentEnabled(consumer))
            {
                return;
            }
            if (!TryGetRepresentative(consumer, out var representative))
            {
                return;
            }
            var demand = PowerDemandLookup[consumer];
            float requested = demand.RequestedEnergy;
            if (!math.isfinite(requested) || requested < 0f)
            {
                PowerValidationUtility.Fail(Validation, "[PowerBudgetReservationSystem] Invalid power frame input.");
                return;
            }
            ConsumerInputs.Add(new PowerConsumerBudgetInput
            {
                Representative = representative,
                RequestedEnergy = requested,
                RequestedWorkPower = demand.RequestedWorkPower
            });
        }
        Ready.Value = true;
    }

    // 미연결은 정상 입력으로 Entity.Null을 반환한다. 잘못된 연결은 false로 거부한다.
    private bool TryGetRepresentative(Entity entity, out Entity representative)
    {
        representative = Entity.Null;
        Entity pole = entity;
        bool isPowerPole = PowerPoleLookup.HasComponent(entity);
        if (!isPowerPole)
        {
            if (!PowerGridConnectionDecisionLookup.TryGetComponent(entity, out var connection))
            {
                return false;
            }
            if (!PowerGridConnectionDecisionLookup.IsComponentEnabled(entity))
            {
                return false;
            }
            pole = connection.PowerPole;
            if (pole == Entity.Null)
            {
                return true;
            }
        }
        if (!isPowerPole && !PowerPoleLookup.HasComponent(pole))
        {
            return false;
        }
        if (!PowerGridTopologyDecisionLookup.TryGetComponent(pole, out var topology))
        {
            return false;
        }
        if (DisabledLookup.HasComponent(pole) || PrefabLookup.HasComponent(pole) ||
            PendingBuildingDemolitionLookup.HasComponent(pole))
        {
            return false;
        }
        representative = topology.RepresentativePole;
        if (representative == Entity.Null)
        {
            return false;
        }
        if (representative == pole)
        {
            return true;
        }
        if (!PowerPoleLookup.HasComponent(representative) ||
            !PowerGridTopologyDecisionLookup.TryGetComponent(representative, out var representativeTopology))
        {
            return false;
        }
        if (DisabledLookup.HasComponent(representative) || PrefabLookup.HasComponent(representative) ||
            PendingBuildingDemolitionLookup.HasComponent(representative))
        {
            return false;
        }
        return representativeTopology.RepresentativePole == representative;
    }
}
