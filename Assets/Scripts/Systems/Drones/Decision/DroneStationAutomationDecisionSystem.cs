using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>이전 틱의 실제 정거장 도착과 현재 작업 수요를 정거장 요청으로 전달한다. 실물 전환은 기존 소유자에게 맡긴다.</summary>
[UpdateInGroup(typeof(DroneDecisionGroup))]
[UpdateAfter(typeof(DroneTaskDecisionSystem))]
[UpdateBefore(typeof(DroneStationLifecycleDecisionSystem))]
public partial struct DroneStationAutomationDecisionSystem : ISystem
{
    private EntityQuery _stations, _workers, _tasks, _sites, _storages, _assignments, _requests, _results, _registry;
    private Entity _candidates;
    private EntityQuery _demolitionConfig;
    private EntityQueryMask _stationMask, _workerMask;
    private DroneStationEligibility _eligibility;

    public void OnCreate(ref SystemState state)
    {
        _candidates = DroneSchedulingUtility.GetOrCreateCandidates(state.EntityManager);
        _stations = SystemAPI.QueryBuilder().WithAll<DroneStation, DroneStationNetworkDecision, DroneStationStorage, Storage>()
            .WithAll<GridPosition, StorageSlotElement, DockedDroneElement>().WithNone<PendingBuildingDemolition>().Build();
        _workers = SystemAPI.QueryBuilder().WithAll<DroneWorker, DroneWorkerAssignment, DroneMovementState, DroneBatteryState>()
            .WithAll<DroneCargoState, DroneActivityState, LocalTransform>().Build();
        _tasks = SystemAPI.QueryBuilder().WithAll<DroneLogisticsTask>().Build();
        _sites = SystemAPI.QueryBuilder().WithAll<ConstructionSite, GridPosition>().Build();
        _storages = SystemAPI.QueryBuilder().WithAll<BuildingIdentity, Storage, StorageSlotElement, GridPosition>().Build();
        _assignments = SystemAPI.QueryBuilder().WithAll<DroneTaskAssignment>().Build();
        _requests = SystemAPI.QueryBuilder().WithAll<DroneStationRequest>().Build();
        _results = SystemAPI.QueryBuilder().WithAll<DroneAutomaticStationRequest, DroneStationResult>().Build();
        _registry = SystemAPI.QueryBuilder().WithAll<ItemRegistry, ItemConfigElement>().Build();
        _demolitionConfig = state.GetEntityQuery(ComponentType.ReadOnly<BuildingConstructionMaterialElement>());
        DroneStationEligibility.CreateMasks(ref state, out _stationMask, out _workerMask);
        _eligibility = DroneStationEligibility.Create(ref state, _stationMask, _workerMask);
        state.RequireForUpdate<PrefabDatabaseReady>();
        state.RequireForUpdate<DroneMovementConfig>();
        state.RequireForUpdate<DroneBatteryConfig>();
        state.RequireForUpdate<DroneCapacityState>();
        state.RequireForUpdate(_registry);
    }

    public void OnUpdate(ref SystemState state)
    {
        state.CompleteDependency();
        var manager = state.EntityManager;
        using (var results = _results.ToEntityArray(Allocator.Temp))
            foreach (Entity result in results) DroneStationRequestUtility.TryConsumeResult(manager, result, out _);
        using var stations = _stations.ToEntityArray(Allocator.Temp);
        using var networks = _stations.ToComponentDataArray<DroneStationNetworkDecision>(Allocator.Temp);
        // 작업자 쿼리에는 enableable 필터가 없어 같은 청크/행 순서로 순회할 수 있다.
        using var workerChunks = _workers.ToArchetypeChunkArray(Allocator.Temp);
        using var tasks = _tasks.ToEntityArray(Allocator.Temp);
        using var sites = _sites.ToEntityArray(Allocator.Temp);
        using var storages = _storages.ToEntityArray(Allocator.Temp);
        using var assignments = _assignments.ToEntityArray(Allocator.Temp);
        using var requests = _requests.ToComponentDataArray<DroneStationRequest>(Allocator.Temp);
        using var excludedWorkers = new NativeHashSet<Entity>(math.max(1, _workers.CalculateEntityCount()), Allocator.Temp);
        foreach (var request in requests) excludedWorkers.Add(request.Drone);
        using var dockedRetargets = new NativeHashMap<Entity, DroneTaskCandidateDecisionElement>(16, Allocator.Temp);
        using var evaluatingTargets = new NativeHashSet<Entity>(16, Allocator.Temp);
        DroneStationAutomationUtility.CollectTaskDecisionPriority(manager, _candidates,
            SystemAPI.GetComponentLookup<DroneWorkerObservation>(true), excludedWorkers, dockedRetargets, evaluatingTargets);
        var targetsUnderEvaluation = evaluatingTargets.AsReadOnly();
        using var flights = new NativeList<DroneFlightStation>(Allocator.TempJob);
        Entity registry = _registry.GetSingletonEntity();
        int maximumStack = ItemRegistry.GetMaxStack(manager.GetBuffer<ItemConfigElement>(registry, true), ItemTypeEnum.Drone);
        bool hasFlightStations = false;
        using var plans = new NativeList<DroneStationActivationPlan>(Allocator.TempJob);
        Entity demolitionConfig = _demolitionConfig.IsEmptyIgnoreFilter ? Entity.Null : _demolitionConfig.GetSingletonEntity();
        using var intents = new NativeList<DroneStationAutomationIntent>(Allocator.Temp);
        using var storageDiversions = new NativeList<DroneStationAutomationIntent>(Allocator.Temp);
        float maximum = SystemAPI.GetSingleton<DroneBatteryConfig>().MaximumCharge;
        int capacity = SystemAPI.GetSingleton<DroneCapacityState>().CarryingCapacity;
        var config = SystemAPI.GetSingleton<DroneMovementConfig>();
        _eligibility.Update(ref state);
        var eligibility = _eligibility;
        var dedicated = SystemAPI.GetComponentLookup<DroneStationStorage>(true);
        var storageLookup = SystemAPI.GetBufferLookup<StorageSlotElement>(true);
        using var slotRanges = new NativeParallelHashMap<Entity, DroneStationSlotRange>(1, Allocator.Temp);
        using var slotPreview = new NativeList<DroneStationSlot>(Allocator.Temp);
        bool hasReadInvalidations = false;
        DynamicBuffer<DroneTaskInvalidationDecisionElement> invalidations = default;
        using var demandTasks = new DroneStationAutomationUtility.DemandTasksByNetwork(manager, _candidates, tasks, sites, assignments, networks);
        using var storagesByNetwork = new StorageCandidatesByNetwork(manager, storages, requireStorageRole: true);
        using var endpointReads = new DroneStationAutomationUtility.DemandEndpointReads(manager, registry);

        var workerTypes = SystemAPI.GetEntityTypeHandle();
        var movementType = SystemAPI.GetComponentTypeHandle<DroneMovementState>(true);
        var activityType = SystemAPI.GetComponentTypeHandle<DroneActivityState>(true);
        var dockedType = SystemAPI.GetComponentTypeHandle<DroneDocked>(true);
        var relocationType = SystemAPI.GetComponentTypeHandle<DroneStationRelocation>(true);
        NativeList<DroneStationDockFootprint> dockFootprints = default;
        try
        {
            foreach (var chunk in workerChunks)
            {
                if (chunk.Has(ref relocationType)) continue;
                var workers = chunk.GetNativeArray(workerTypes);
                bool docked = chunk.Has(ref dockedType);
                var dockedStates = docked ? chunk.GetNativeArray(ref dockedType) : default;
                var movements = docked ? default : chunk.GetNativeArray(ref movementType);
                var activities = docked ? default : chunk.GetNativeArray(ref activityType);
                for (int i = 0; i < workers.Length; i++)
                {
                    Entity worker = workers[i];
                    if (excludedWorkers.Contains(worker)) continue;
                    Entity arrived = docked ? Entity.Null : movements[i].ChargingStation;
                    Entity station;
                    if (docked)
                    {
                        station = dockedStates[i].Station;
                    }
                    else if (arrived != Entity.Null && manager.Exists(arrived) && eligibility.StationMask.MatchesIgnoreFilter(arrived))
                    {
                        station = arrived;
                    }
                    else
                    {
                        if (activities[i].Activity != DroneActivityKind.Idle || !eligibility.TryReadWorkerCell(worker, out var cell))
                            continue;

                        if (!dockFootprints.IsCreated)
                        {
                            dockFootprints = new NativeList<DroneStationDockFootprint>(stations.Length, Allocator.Temp);
                            // 겹치는 footprint에서도 정거장 쿼리 순서대로 첫 유효한 후보를 선택한다.
                            foreach (Entity candidate in stations)
                            {
                                if (eligibility.TryReadDockFootprint(candidate, out var footprint)) dockFootprints.Add(footprint);
                            }
                        }
                        station = DroneStationAutomationUtility.FindDockableStationAtCell(worker, cell, dockFootprints, eligibility);
                    }
                    if (station == Entity.Null) continue;
                    if (!docked && manager.GetComponentData<DroneBatteryState>(worker).CurrentCharge == maximum &&
                        manager.HasComponent<DroneMovementDecision>(worker))
                    {
                        // 만석에서 정박 해제한 기체의 출발을 원점의 새 Dock 요청으로 다시 막지 않는다.
                        var departure = manager.GetComponentData<DroneMovementDecision>(worker);
                        if (departure.Ready && departure.Purpose == DroneFlightPurposeEnum.NormalReturn &&
                            departure.Station != station)
                        {
                            continue;
                        }
                    }
                    Entity assignment = manager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
                    bool linked = assignment != Entity.Null && manager.Exists(assignment);
                    bool invalidated = false;
                    bool cancellationPlanned = false;
                    if (!hasReadInvalidations)
                    {
                        invalidations = manager.GetBuffer<DroneTaskInvalidationDecisionElement>(_candidates, true);
                        hasReadInvalidations = true;
                    }
                    foreach (var invalidation in invalidations)
                    {
                        invalidated |= invalidation.Kind == DroneTaskInvalidationDecisionKindEnum.InvalidateAssignment && invalidation.Target == assignment;
                        cancellationPlanned |= invalidation.Kind == DroneTaskInvalidationDecisionKindEnum.CancelAssignment && invalidation.Target == assignment;
                    }
                    if (cancellationPlanned) continue;
                    if (invalidated)
                    {
                        if (!linked) continue;
                        // 화물이 보존된 Retargeting의 반복 정리는 공개된 충전 도착과 이후 재배정을 막지 않는다.
                        if (manager.GetComponentData<DroneTaskAssignment>(assignment).State != DroneTaskAssignmentStateEnum.Retargeting)
                        {
                            continue;
                        }
                        if (!docked && arrived != station) continue;
                    }
                    if (docked && linked && manager.GetComponentData<DroneBatteryState>(worker).AvailableFlightCharge > 0d)
                    {
                        DroneStationAutomationUtility.PrepareResume(manager, worker, station, assignment, dockedRetargets, plans);
                        continue;
                    }
                    if (docked && !linked && manager.GetComponentData<DroneCargoState>(worker).Quantity == 0)
                    {
                        DroneStationAutomationUtility.PrepareDemand(manager, worker, station, demandTasks, storagesByNetwork,
                            endpointReads, targetsUnderEvaluation, networks, registry, capacity, maximum, plans, demolitionConfig: demolitionConfig);
                    }
                    var request = new DroneStationRequest { Drone = worker, Station = station, Operation = DroneStationOperation.Store };
                    bool canStore = eligibility.Validate(request, maximum, true) == DroneStationRequestStatus.Applied;
                    if (canStore)
                    {
                        slotRanges.Clear();
                        slotPreview.Clear();
                        if (DroneStationLifecycleUtility.ReserveSlot(request, -1, maximumStack,
                            eligibility.Storages, dedicated, eligibility.FuelSlots, storageLookup, slotRanges, slotPreview, eligibility.Reserved) >= 0)
                        {
                            intents.Add(new DroneStationAutomationIntent { Drone = worker, Station = station, Operation = request.Operation });
                            continue;
                        }

                        if (docked)
                        {
                            if (!hasFlightStations)
                            {
                                DroneStationAutomationUtility.BuildStations(manager, stations, flights, maximumStack);
                                hasFlightStations = true;
                            }

                            var origin = manager.GetComponentData<LocalTransform>(worker).Position.xy;
                            var depart = new DroneStationRequest { Drone = worker, Station = station, Operation = DroneStationOperation.Activate };
                            int target = DroneFlightPlanningUtility.PlanReturn(origin, flights, maximum, maximum,
                                config.EnergyPerDistance, out _, allowChargingOnlyFallback: false, excludedDestination: station);
                            if (target >= 0 && flights[target].Entity != station &&
                                eligibility.Validate(depart, maximum, true) == DroneStationRequestStatus.Applied)
                            {
                                storageDiversions.Add(new DroneStationAutomationIntent { Drone = worker, Station = station, Operation = DroneStationOperation.Activate });
                            }
                        }
                    }

                    if (docked) continue;
                    request.Operation = DroneStationOperation.Dock;
                    if (eligibility.Validate(request, maximum, true) == DroneStationRequestStatus.Applied)
                    {
                        intents.Add(new DroneStationAutomationIntent { Drone = worker, Station = station, Operation = request.Operation });
                    }
                }
            }
        }
        finally
        {
            if (dockFootprints.IsCreated) dockFootprints.Dispose();
        }
        if (tasks.Length > 0)
        {
            foreach (Entity station in stations)
            {
                if (manager.HasComponent<PreparingStationDemolition>(station)) continue;
                var inventory = storageLookup[station];
                for (int slot = 0; slot < inventory.Length; slot++)
                {
                    if (inventory[slot].ItemType != ItemTypeEnum.Drone) continue;
                    int alreadyRequested = 0;
                    foreach (var request in requests)
                    {
                        if (request.Operation == DroneStationOperation.ActivateStored &&
                            request.Station == station && request.SourceSlotIndex == slot) alreadyRequested++;
                    }
                    int count = inventory[slot].Quantity - alreadyRequested;
                    if (count <= 0) continue;
                    DroneStationAutomationUtility.PrepareDemand(manager, Entity.Null, station, demandTasks, storagesByNetwork,
                        endpointReads, targetsUnderEvaluation, networks, registry, capacity, maximum, plans, slot, count, demolitionConfig);
                }
            }
        }
        using var resultIndexes = new NativeArray<int>(plans.Length, Allocator.TempJob);
        using var outcomes = new NativeArray<DroneFlightPlan>(plans.Length, Allocator.TempJob);
        if (plans.Length > 0)
        {
            if (!hasFlightStations)
            {
                DroneStationAutomationUtility.BuildStations(manager, stations, flights, maximumStack);
            }

            var constructionRoutes = DroneRouteKindEnum.None;
            foreach (var plan in plans)
            {
                if (!plan.RequiresReturnCharge) continue;
                constructionRoutes = plan.ViaSource ? DroneRouteKindEnum.ViaSource : DroneRouteKindEnum.Direct;
                if (plan.ViaSource) break;
            }
            using var searchCache = constructionRoutes == DroneRouteKindEnum.ViaSource
                ? new DroneFlightSearchCache(flights.Length, sites.Length, maximum, config.EnergyPerDistance, Allocator.TempJob) : default;
            var planBatch = plans.AsArray();
            JobHandle indexed = default;
            if (planBatch.Length == 1)
            {
                var plan = planBatch[0];
                if (plan.RequiresReturnCharge)
                {
                    plan.ReturnCharge = DroneFlightPlanningUtility.ConstructionReturnCharge(plan.Destination, flights, config.EnergyPerDistance);
                    planBatch[0] = plan;
                }
            }
            else
            {
                indexed = new IndexActivationRoutesJob
                {
                    Plans = planBatch, Stations = flights, Rate = config.EnergyPerDistance,
                    ResultIndexes = resultIndexes, HasConstruction = constructionRoutes != DroneRouteKindEnum.None
                }.Schedule();
            }
            new EvaluateActivationRoutesJob
            {
                Plans = planBatch, ResultIndexes = resultIndexes, Stations = flights,
                Results = outcomes, SearchCache = searchCache,
                Maximum = maximum, Rate = config.EnergyPerDistance
            }.Schedule(planBatch.Length, 32, indexed).Complete();
        }
        using var activated = new NativeHashSet<Entity>(math.max(1, plans.Length), Allocator.Temp);
        var plannedStock = new NativeHashMap<int3, int>(math.max(1, plans.Length), Allocator.Temp);
        var plannedDemand = new NativeHashMap<Entity, int>(math.max(1, tasks.Length), Allocator.Temp);
        for (int i = 0; i < plans.Length; i++)
        {
            var plan = plans[i];
            if (plan.StockSlot < 0 && activated.Contains(plan.Drone))
            {
                continue;
            }
            var outcome = outcomes[resultIndexes[i]];
            if (outcome.Status != DroneRouteEvaluationStatusEnum.Reachable)
            {
                continue;
            }
            if (outcome.GetChargingStationAtOrigin(plan.Origin) == plan.Station)
            {
                continue;
            }
            int demandUsed = 0;
            int remaining = 0;
            if (plan.Task != Entity.Null)
            {
                plannedDemand.TryGetValue(plan.Task, out demandUsed);
                remaining = demandTasks.GetPreparedDemand(plan.Task) - demandUsed;
                if (remaining <= 0)
                {
                    continue;
                }
            }
            if (plan.StockSlot < 0)
            {
                // 기존 배정의 재개는 수요를 새로 점유하지 않는다. 신규 정박 출고는 보관 재고와 같은 수요를 쓴다.
                int quantity = plan.Task == Entity.Null ? plan.Quantity : math.min(plan.Quantity, remaining);
                activated.Add(plan.Drone);
                intents.Add(new DroneStationAutomationIntent { Drone = plan.Drone, Station = plan.Station,
                    Operation = DroneStationOperation.Activate, DemandTask = plan.Task, Quantity = quantity });
                if (plan.Task != Entity.Null)
                {
                    plannedDemand[plan.Task] = demandUsed + quantity;
                }
                continue;
            }
            var stockKey = new int3(plan.Station.Index, plan.Station.Version, plan.StockSlot);
            plannedStock.TryGetValue(stockKey, out int departing);
            while (departing < plan.StockOrdinal && remaining > 0)
            {
                int quantity = math.min(plan.Quantity, remaining);
                intents.Add(new DroneStationAutomationIntent { Station = plan.Station, StockSlot = plan.StockSlot,
                    Operation = DroneStationOperation.ActivateStored, DemandTask = plan.Task, Quantity = quantity });
                departing++;
                remaining -= quantity;
                demandUsed += quantity;
            }
            plannedStock[stockKey] = departing;
            plannedDemand[plan.Task] = demandUsed;
        }
        plannedStock.Dispose();
        plannedDemand.Dispose();
        foreach (var diversion in storageDiversions)
        {
            if (!activated.Contains(diversion.Drone)) intents.Add(diversion);
        }
        // 요청 접수의 구조 변경 전에 모든 원본/Lookup 읽기를 끝낸다.
        foreach (var intent in intents)
        {
            if ((intent.Operation is DroneStationOperation.Dock or DroneStationOperation.Store) && activated.Contains(intent.Drone)) continue;
            Entity request = DroneStationRequestUtility.Submit(manager, intent.Drone, intent.Station, intent.Operation, intent.StockSlot);
            manager.AddComponentData(request, new DroneAutomaticStationRequest { DemandTask = intent.DemandTask, Quantity = intent.Quantity });
        }
    }

    private readonly struct ActivationRouteKey : IEquatable<ActivationRouteKey>
    {
        private readonly uint2 _origin, _source, _destination;
        private readonly ulong _charge;
        private readonly bool _viaSource, _requiresReturnCharge;

        public ActivationRouteKey(in DroneStationActivationPlan plan)
        {
            _origin = math.asuint(plan.Origin);
            _source = plan.ViaSource ? math.asuint(plan.Source) : default;
            _destination = math.asuint(plan.Destination);
            _charge = math.asulong(plan.Charge);
            _viaSource = plan.ViaSource;
            _requiresReturnCharge = plan.RequiresReturnCharge;
        }

        public bool Equals(ActivationRouteKey other) =>
            math.all(_origin == other._origin) && math.all(_source == other._source) &&
            math.all(_destination == other._destination) && _charge == other._charge && _viaSource == other._viaSource &&
            _requiresReturnCharge == other._requiresReturnCharge;

        public override bool Equals(object obj) => obj is ActivationRouteKey other && Equals(other);

        public override int GetHashCode() => (int)math.hash(new uint4(math.hash(_origin), math.hash(_source),
            math.hash(_destination), (uint)(_charge ^ (_charge >> 32)) ^ (_viaSource ? 1u : 0u) ^ (_requiresReturnCharge ? 2u : 0u)));
    }

    [BurstCompile]
    private struct IndexActivationRoutesJob : IJob
    {
        public NativeArray<DroneStationActivationPlan> Plans;
        [WriteOnly] public NativeArray<int> ResultIndexes;
        public bool HasConstruction;
        [ReadOnly] public NativeList<DroneFlightStation> Stations;
        public float Rate;

        public void Execute()
        {
            // 평가 입력만 공유한다. 출고 후보의 순서, 작업과 정거장별 차감은 원래 계획을 사용한다.
            using var routes = new NativeHashMap<ActivationRouteKey, int>(Plans.Length, Allocator.Temp);
            using var siteCharges = HasConstruction ? new NativeHashMap<uint2, float>(16, Allocator.Temp) : default;
            for (int i = 0; i < Plans.Length; i++)
            {
                var plan = Plans[i];
                var key = new ActivationRouteKey(plan);
                if (!routes.TryGetValue(key, out int first))
                {
                    first = i;
                    routes.Add(key, first);
                    if (plan.RequiresReturnCharge)
                    {
                        uint2 position = math.asuint(plan.Destination);
                        if (!siteCharges.TryGetValue(position, out float returnCharge))
                        {
                            returnCharge = DroneFlightPlanningUtility.ConstructionReturnCharge(plan.Destination, Stations, Rate);
                            siteCharges.Add(position, returnCharge);
                        }
                        plan.ReturnCharge = returnCharge;
                        Plans[i] = plan;
                    }
                }
                ResultIndexes[i] = first;
            }
        }
    }

    [BurstCompile]
    private struct EvaluateActivationRoutesJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<DroneStationActivationPlan> Plans;
        [ReadOnly] public NativeArray<int> ResultIndexes;
        [ReadOnly] public NativeList<DroneFlightStation> Stations;
        public NativeArray<DroneFlightPlan> Results;
        public DroneFlightSearchCache SearchCache;
        public float Maximum, Rate;
        public void Execute(int index)
        {
            if (ResultIndexes[index] != index)
            {
                return;
            }
            var plan = Plans[index];
            Results[index] = plan.ViaSource
                ? DroneFlightPlanningUtility.PlanViaSource(plan.Origin, plan.Source, plan.Destination, plan.Charge, Maximum, Rate, Stations, plan.ReturnCharge, SearchCache)
                : DroneFlightPlanningUtility.Plan(plan.Origin, plan.Destination, plan.Charge, Maximum, Rate, Stations, plan.ReturnCharge);
        }
    }
}
