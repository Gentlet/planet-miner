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
        {
            foreach (Entity result in results)
            {
                DroneStationRequestUtility.TryConsumeResult(manager, result, out _);
            }
        }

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
        using var flights = new NativeList<DroneFlightStation>(Allocator.TempJob);
        using var plans = new NativeList<DroneStationActivationPlan>(Allocator.TempJob);
        using var intents = new NativeList<DroneStationAutomationIntent>(Allocator.Temp);
        using var storageDiversions = new NativeList<DroneStationAutomationIntent>(Allocator.Temp);
        Entity registry = _registry.GetSingletonEntity();
        int maximumStack = ItemRegistry.GetMaxStack(manager.GetBuffer<ItemConfigElement>(registry, true), ItemIndex.Drone);
        Entity demolitionConfig = _demolitionConfig.IsEmptyIgnoreFilter ? Entity.Null : _demolitionConfig.GetSingletonEntity();
        float maximumCharge = SystemAPI.GetSingleton<DroneBatteryConfig>().MaximumCharge;
        int capacity = SystemAPI.GetSingleton<DroneCapacityState>().CarryingCapacity;
        var movement = SystemAPI.GetSingleton<DroneMovementConfig>();
        _eligibility.Update(ref state);
        var planning = new StationPlanning
        {
            Manager = manager,
            Stations = stations,
            Flights = flights,
            MaximumStack = maximumStack,
            MaximumCharge = maximumCharge,
            Capacity = capacity,
            DemolitionConfig = demolitionConfig,
            EnergyPerDistance = movement.EnergyPerDistance,
            Storage = SystemAPI.GetBufferLookup<StorageSlotElement>(true)
        };
        using var demand = new DroneStationAutomationUtility.ActivationDemand(
            manager, _candidates, tasks, sites, assignments, networks, storages, registry);
        var batch = new ActivationBatch
        {
            Demand = demand,
            TargetsUnderEvaluation = evaluatingTargets.AsReadOnly(),
            Plans = plans
        };

        // 정박 중인 수행자와 도착 기체를 먼저 평가한 뒤 보관 기체도 같은 수요에 대해 계획한다.
        CollectWorkerIntents(ref state, workerChunks, excludedWorkers, dockedRetargets,
            ref planning, batch, intents, storageDiversions);
        if (tasks.Length > 0)
        {
            batch.AddStoredPlans(planning, requests);
        }

        using var resultIndexes = new NativeArray<int>(plans.Length, Allocator.TempJob);
        using var outcomes = new NativeArray<DroneFlightPlan>(plans.Length, Allocator.TempJob);
        if (plans.Length > 0)
        {
            planning.EvaluateRoutes(plans, sites.Length, resultIndexes, outcomes);
        }

        using var activated = new NativeHashSet<Entity>(math.max(1, plans.Length), Allocator.Temp);
        using var options = new NativeList<DroneStationActivationOption>(Allocator.Temp);
        CollectActivationOptions(batch, resultIndexes, outcomes, activated, intents, options);
        SubmitIntents(manager, activated, storageDiversions, intents, options);
    }

    // 이번 틱의 정거장과 출고 설정을 읽는다. 만석 우회와 경로 평가가 비행 목록을 한 번만 구성해 공유한다.
    private ref struct StationPlanning
    {
        public EntityManager Manager;
        public NativeArray<Entity> Stations;
        public BufferLookup<StorageSlotElement> Storage;
        public int MaximumStack;
        public float MaximumCharge;
        public int Capacity;
        public Entity DemolitionConfig;
        public float EnergyPerDistance;
        public NativeList<DroneFlightStation> Flights;
        private bool _hasFlightStations;

        public void PrepareFlightStations()
        {
            if (_hasFlightStations) return;
            DroneStationAutomationUtility.BuildStations(Manager, Stations, Flights, MaximumStack);
            _hasFlightStations = true;
        }

        // 결과 인덱스와 경로를 모두 확정해야 출고 수요를 배분하고 임시 탐색 자료를 해제할 수 있다.
        public void EvaluateRoutes(NativeList<DroneStationActivationPlan> plans, int siteCount,
            NativeArray<int> resultIndexes, NativeArray<DroneFlightPlan> outcomes)
        {
            PrepareFlightStations();
            var constructionRoutes = DroneRouteKindEnum.None;
            foreach (var plan in plans)
            {
                if (!plan.RequiresReturnCharge) continue;
                constructionRoutes = plan.ViaSource ? DroneRouteKindEnum.ViaSource : DroneRouteKindEnum.Direct;
                if (plan.ViaSource) break;
            }
            using var searchCache = constructionRoutes == DroneRouteKindEnum.ViaSource
                ? new DroneFlightSearchCache(Flights.Length, siteCount, MaximumCharge, EnergyPerDistance, Allocator.TempJob) : default;
            var planBatch = plans.AsArray();
            JobHandle indexed = default;
            if (planBatch.Length == 1)
            {
                var plan = planBatch[0];
                if (plan.RequiresReturnCharge)
                {
                    plan.ReturnCharge = DroneFlightPlanningUtility.ConstructionReturnCharge(plan.Destination, Flights, EnergyPerDistance);
                    planBatch[0] = plan;
                }
            }
            else
            {
                indexed = new IndexActivationRoutesJob
                {
                    Plans = planBatch, Stations = Flights, Rate = EnergyPerDistance,
                    ResultIndexes = resultIndexes, HasConstruction = constructionRoutes != DroneRouteKindEnum.None
                }.Schedule();
            }
            new EvaluateActivationRoutesJob
            {
                Plans = planBatch, ResultIndexes = resultIndexes, Stations = Flights,
                Results = outcomes, SearchCache = searchCache,
                Maximum = MaximumCharge, Rate = EnergyPerDistance
            }.Schedule(planBatch.Length, 32, indexed).Complete();
        }
    }

    // 정박 드론과 보관 기체의 계획을 같은 목록에 모은다. 목록과 수요 자료의 수명은 OnUpdate가 관리한다.
    private ref struct ActivationBatch
    {
        public DroneStationAutomationUtility.ActivationDemand Demand;
        public NativeHashSet<Entity>.ReadOnly TargetsUnderEvaluation;
        public NativeList<DroneStationActivationPlan> Plans;

        public readonly void AddDemandPlans(in StationPlanning planning, Entity worker, Entity station,
            int stockSlot = -1, int stockCount = 0)
        {
            Demand.AppendPlans(worker, station, TargetsUnderEvaluation, planning.Capacity, planning.MaximumCharge,
                planning.DemolitionConfig, Plans, stockSlot, stockCount);
        }

        public readonly void AddStoredPlans(in StationPlanning planning, NativeArray<DroneStationRequest> requests)
        {
            foreach (Entity station in planning.Stations)
            {
                if (planning.Manager.HasComponent<PreparingStationDemolition>(station)) continue;
                var inventory = planning.Storage[station];
                for (int slot = 0; slot < inventory.Length; slot++)
                {
                    if (inventory[slot].ItemType != ItemIndex.Drone) continue;
                    int alreadyRequested = 0;
                    foreach (var request in requests)
                    {
                        if (request.Operation == DroneStationOperation.ActivateStored &&
                            request.Station == station && request.SourceSlotIndex == slot) alreadyRequested++;
                    }
                    int count = inventory[slot].Quantity - alreadyRequested;
                    if (count <= 0) continue;
                    AddDemandPlans(planning, Entity.Null, station, slot, count);
                }
            }
        }
    }

    private void CollectWorkerIntents(ref SystemState state, NativeArray<ArchetypeChunk> workerChunks,
        NativeHashSet<Entity> excludedWorkers, NativeHashMap<Entity, DroneTaskCandidateDecisionElement> dockedRetargets,
        ref StationPlanning planning, in ActivationBatch batch, NativeList<DroneStationAutomationIntent> intents,
        NativeList<DroneStationAutomationIntent> storageDiversions)
    {
        var manager = state.EntityManager;
        using var slotRanges = new NativeParallelHashMap<Entity, DroneStationSlotRange>(1, Allocator.Temp);
        using var slotPreview = new NativeList<StorageSlotElement>(Allocator.Temp);
        DynamicBuffer<DroneTaskInvalidationDecisionElement> invalidations = default;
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
                    Entity station = docked ? dockedStates[i].Station :
                        FindArrivalStation(worker, arrived, activities[i].Activity, planning, ref dockFootprints);
                    if (station == Entity.Null) continue;

                    if (!CanProcessArrival(worker, station, docked, arrived, planning, ref invalidations, out var liveAssignment))
                    {
                        continue;
                    }

                    if (docked && liveAssignment != Entity.Null && manager.GetComponentData<DroneBatteryState>(worker).AvailableFlightCharge > 0d)
                    {
                        DroneStationAutomationUtility.PrepareResume(manager, worker, station, liveAssignment, dockedRetargets, batch.Plans);
                        continue;
                    }
                    if (docked && liveAssignment == Entity.Null && manager.GetComponentData<DroneCargoState>(worker).Quantity == 0)
                    {
                        batch.AddDemandPlans(planning, worker, station);
                    }
                    PlanStorageOrDock(worker, station, docked, ref planning, slotRanges, slotPreview, intents, storageDiversions);
                }
            }
        }
        finally
        {
            if (dockFootprints.IsCreated) dockFootprints.Dispose();
        }
    }

    private Entity FindArrivalStation(Entity worker, Entity arrived, DroneActivityKind activity, in StationPlanning planning,
        ref NativeList<DroneStationDockFootprint> dockFootprints)
    {
        if (arrived != Entity.Null && planning.Manager.Exists(arrived) && _eligibility.StationMask.MatchesIgnoreFilter(arrived))
        {
            return arrived;
        }
        if (activity != DroneActivityKind.Idle || !_eligibility.TryReadWorkerCell(worker, out var cell))
        {
            return Entity.Null;
        }

        if (!dockFootprints.IsCreated)
        {
            dockFootprints = new NativeList<DroneStationDockFootprint>(planning.Stations.Length, Allocator.Temp);
            // 겹치는 영역에서도 정거장 쿼리 순서대로 첫 유효한 후보를 선택한다.
            foreach (Entity candidate in planning.Stations)
            {
                if (_eligibility.TryReadDockFootprint(candidate, out var footprint)) dockFootprints.Add(footprint);
            }
        }
        return DroneStationAutomationUtility.FindDockableStationAtCell(worker, cell, dockFootprints, _eligibility);
    }

    // 취소/무효화는 원래 연결된 ID와 비교한다. 재개할 수 있는 배정이 없어도 정박/수납을 판단할 수 있다.
    private bool CanProcessArrival(Entity worker, Entity station, bool docked, Entity arrived,
        in StationPlanning planning, ref DynamicBuffer<DroneTaskInvalidationDecisionElement> invalidations, out Entity liveAssignment)
    {
        liveAssignment = Entity.Null;
        var manager = planning.Manager;
        Entity referencedAssignment = manager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
        if (referencedAssignment != Entity.Null && manager.Exists(referencedAssignment)) liveAssignment = referencedAssignment;
        if (!invalidations.IsCreated)
        {
            invalidations = manager.GetBuffer<DroneTaskInvalidationDecisionElement>(_candidates, true);
        }
        bool invalidated = false;
        foreach (var invalidation in invalidations)
        {
            if (invalidation.Target != referencedAssignment) continue;
            if (invalidation.Kind == DroneTaskInvalidationDecisionKindEnum.CancelAssignment) return false;
            if (invalidation.Kind == DroneTaskInvalidationDecisionKindEnum.InvalidateAssignment) invalidated = true;
        }

        // 화물이 보존된 재배정 대기는 이미 공개된 충전 도착을 막지 않는다.
        if (!invalidated) return true;
        return liveAssignment != Entity.Null &&
            manager.GetComponentData<DroneTaskAssignment>(liveAssignment).State == DroneTaskAssignmentStateEnum.Retargeting &&
            (docked || arrived == station);
    }

    private void PlanStorageOrDock(Entity worker, Entity station, bool docked, ref StationPlanning planning,
        NativeParallelHashMap<Entity, DroneStationSlotRange> slotRanges, NativeList<StorageSlotElement> slotPreview,
        NativeList<DroneStationAutomationIntent> intents, NativeList<DroneStationAutomationIntent> storageDiversions)
    {
        var request = new DroneStationRequest { Drone = worker, Station = station, Operation = DroneStationOperation.Store };
        bool canStore = _eligibility.Validate(request, planning.MaximumCharge, true) == DroneStationRequestStatus.Applied;
        if (canStore)
        {
            // 자동 결정은 이 기체가 수납 가능한지만 검사한다. 여러 요청의 경합은 Reservation이 맡는다.
            slotRanges.Clear();
            slotPreview.Clear();
            if (_eligibility.Slots.ReserveSlot(request, -1, planning.MaximumStack, planning.Storage, slotRanges, slotPreview) >= 0)
            {
                intents.Add(new DroneStationAutomationIntent { Drone = worker, Station = station, Operation = request.Operation });
                return;
            }
        }

        var manager = planning.Manager;
        bool noCharger = manager.HasComponent<DroneStationNetworkDecision>(station) &&
            manager.GetComponentData<DroneStationNetworkDecision>(station).ChargingUnavailable;
        if (docked)
        {
            // 기존 정박은 만석이거나 충전할 수 없을 때만 다른 목적지를 찾는다. 빈 배터리는 정박을 유지한다.
            if (!canStore && !noCharger) return;
            double charge = manager.GetComponentData<DroneBatteryState>(worker).AvailableFlightCharge;
            if (charge <= 0d) return;
            planning.PrepareFlightStations();
            var origin = manager.GetComponentData<LocalTransform>(worker).Position.xy;
            var departure = new DroneStationRequest
            {
                Drone = worker, Station = station, Operation = DroneStationOperation.Activate
            };
            int target = DroneFlightPlanningUtility.PlanReturn(origin, planning.Flights, charge, planning.MaximumCharge,
                planning.EnergyPerDistance, out _, allowChargingOnlyFallback: !canStore, excludedDestination: station);
            if (target >= 0 && _eligibility.Validate(departure, planning.MaximumCharge, true) == DroneStationRequestStatus.Applied)
            {
                storageDiversions.Add(new DroneStationAutomationIntent { Drone = worker, Station = station, Operation = departure.Operation });
            }
            return;
        }

        if (noCharger) return;
        // 현지 수납에는 충전 설비가 필요 없다. 만석에서 다른 정거장으로 떠나는 기체만 재정박을 막는다.
        if (manager.GetComponentData<DroneBatteryState>(worker).CurrentCharge == planning.MaximumCharge &&
            manager.HasComponent<DroneMovementDecision>(worker))
        {
            var departure = manager.GetComponentData<DroneMovementDecision>(worker);
            if (departure.Ready && departure.Purpose == DroneFlightPurposeEnum.NormalReturn && departure.Station != station)
                return;
        }
        request.Operation = DroneStationOperation.Dock;
        if (_eligibility.Validate(request, planning.MaximumCharge, true) == DroneStationRequestStatus.Applied)
        {
            intents.Add(new DroneStationAutomationIntent { Drone = worker, Station = station, Operation = request.Operation });
        }
    }

    // AppendPlans가 한 수행자 또는 한 보관 슬롯씩 연속해서 기록한다. 같은 작업의 첫 도달 가능 경로를 유지한다.
    private static void CollectActivationOptions(in ActivationBatch batch,
        NativeArray<int> resultIndexes, NativeArray<DroneFlightPlan> outcomes, NativeHashSet<Entity> activated,
        NativeList<DroneStationAutomationIntent> intents, NativeList<DroneStationActivationOption> options)
    {
        var plans = batch.Plans;
        using var seen = new NativeHashSet<Entity>(16, Allocator.Temp);
        for (int i = 0; i < plans.Length;)
        {
            var source = plans[i];
            int start = options.Length;
            seen.Clear();
            while (i < plans.Length)
            {
                var plan = plans[i];
                if (plan.Drone != source.Drone || plan.Station != source.Station || plan.StockSlot != source.StockSlot) break;
                var outcome = outcomes[resultIndexes[i++]];
                if (outcome.Status != DroneRouteEvaluationStatusEnum.Reachable ||
                    outcome.GetChargingStationAtOrigin(plan.Origin) == plan.Station || !seen.Add(plan.Task)) continue;

                if (plan.Task == Entity.Null)
                {
                    // 이미 배정된 정박 기체의 재개는 신규 출고 수요와 경합하지 않는다.
                    activated.Add(plan.Drone);
                    intents.Add(new DroneStationAutomationIntent { Drone = plan.Drone, Station = plan.Station,
                        Operation = DroneStationOperation.Activate, Quantity = plan.Quantity });
                    continue;
                }
                options.Add(new DroneStationActivationOption
                {
                    Task = plan.Task, Quantity = plan.Quantity, DemandLimit = batch.Demand.GetPreparedDemand(plan.Task)
                });
            }

            // 요청 수만 원본별 기체 수와 평가한 수요로 제한한다. 다른 원본의 수요나 재고를 선점하지 않는다.
            int available = source.StockSlot < 0 ? 1 : source.StockOrdinal;
            for (int j = start; j < options.Length && available > 0; j++)
            {
                var option = options[j];
                int demand = option.DemandLimit;
                while (available > 0 && demand > 0)
                {
                    int quantity = math.min(option.Quantity, demand);
                    if (source.StockSlot < 0) activated.Add(source.Drone);
                    intents.Add(new DroneStationAutomationIntent
                    {
                        Drone = source.Drone, Station = source.Station, StockSlot = source.StockSlot,
                        Operation = source.StockSlot < 0 ? DroneStationOperation.Activate : DroneStationOperation.ActivateStored,
                        DemandTask = option.Task, Quantity = quantity, OptionStart = start, OptionCount = options.Length - start
                    });
                    available--;
                    demand -= quantity;
                }
            }
        }
    }

    private static void SubmitIntents(EntityManager manager, NativeHashSet<Entity> activated,
        NativeList<DroneStationAutomationIntent> storageDiversions, NativeList<DroneStationAutomationIntent> intents,
        NativeList<DroneStationActivationOption> options)
    {
        // 출고와 수납/우회를 모두 평가한 정박 기체도 요청은 하나만 낸다. 수요 경합에서 밀리면 같은 요청에서 대안을 쓴다.
        using var idlePlans = new NativeHashMap<Entity, DroneStationIdlePlanEnum>(math.max(1, activated.Count), Allocator.Temp);
        foreach (var diversion in storageDiversions)
        {
            if (activated.Contains(diversion.Drone)) idlePlans.TryAdd(diversion.Drone, DroneStationIdlePlanEnum.Divert);
            else intents.Add(diversion);
        }
        foreach (var intent in intents)
        {
            if (intent.Operation == DroneStationOperation.Store && activated.Contains(intent.Drone))
                idlePlans.TryAdd(intent.Drone, DroneStationIdlePlanEnum.Store);
        }
        // 요청 접수의 구조 변경 전에 모든 원본/Lookup 읽기를 끝낸다.
        int currentStart = -1;
        Entity owner = Entity.Null;
        foreach (var intent in intents)
        {
            if ((intent.Operation is DroneStationOperation.Dock or DroneStationOperation.Store) && activated.Contains(intent.Drone)) continue;
            Entity request = DroneStationRequestUtility.Submit(manager, intent.Drone, intent.Station, intent.Operation, intent.StockSlot);
            manager.AddComponentData(request, new DroneAutomaticStationRequest { DemandTask = intent.DemandTask, Quantity = intent.Quantity });
            if (intent.OptionCount == 0) continue;
            if (currentStart != intent.OptionStart)
            {
                owner = request;
                currentStart = intent.OptionStart;
                manager.AddBuffer<DroneStationActivationOption>(owner)
                    .AddRange(options.AsArray().GetSubArray(currentStart, intent.OptionCount));
            }
            idlePlans.TryGetValue(intent.Drone, out var idlePlan);
            manager.SetComponentData(request, new DroneStationDecision { ActivationOptionOwner = owner, IdlePlan = idlePlan });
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
