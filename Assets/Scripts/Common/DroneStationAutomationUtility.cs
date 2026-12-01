using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

internal struct DroneStationAutomationIntent
{
    public Entity Drone, Station, DemandTask;
    public DroneStationOperation Operation;
    public int Quantity;
    public int StockSlot;
    public int StockOrdinal;
}

internal struct DroneStationActivationPlan
{
    public Entity Drone, Station, Task;
    public float2 Origin, Source, Destination;
    public double Charge;
    public float ReturnCharge;
    public int Quantity;
    public int StockSlot;
    public int StockOrdinal;
    public bool ViaSource;
    public bool RequiresReturnCharge;
}

/// <summary>자동 출고의 현재 수요/공간/경로 입력을 준비한다. 배정이나 실물 수량을 선점하지 않는다.</summary>
internal static class DroneStationAutomationUtility
{
    // 수요 계획을 준비하는 동안 창고 슬롯과 목표점 원본은 바뀌지 않는다.
    internal readonly struct DemandEndpointReads : System.IDisposable
    {
        private readonly EntityManager _manager;
        private readonly Entity _registry;
        private readonly NativeHashMap<int3, int> _recoverySpace;
        private readonly NativeHashMap<Entity, TargetPoint> _points;

        public DemandEndpointReads(EntityManager manager, Entity registry)
        {
            _manager = manager;
            _registry = registry;
            _recoverySpace = new NativeHashMap<int3, int>(16, Allocator.Temp);
            _points = new NativeHashMap<Entity, TargetPoint>(16, Allocator.Temp);
        }

        public int GetRecoverySpace(Entity storage, ItemTypeEnum type)
        {
            var key = new int3(storage.Index, storage.Version, (int)type);
            if (!_recoverySpace.TryGetValue(key, out int space))
            {
                space = DroneSchedulingUtility.CountStorageSpace(_manager, storage, type, _registry, 1);
                _recoverySpace.Add(key, space);
            }
            return space;
        }

        public bool TryGetPoint(Entity entity, out float2 point)
        {
            if (!_points.TryGetValue(entity, out var target))
            {
                target.IsValid = DroneTargetPointUtility.TryGetTargetPoint(_manager, entity, out target.Position);
                _points.Add(entity, target);
            }
            point = target.Position;
            return target.IsValid;
        }

        public void Dispose()
        {
            _points.Dispose();
            _recoverySpace.Dispose();
        }

        private struct TargetPoint
        {
            public bool IsValid;
            public float2 Position;
        }
    }

    // 정박/보관 드론의 출고 수요 탐색이 한 Decision 호출 안에서 같은 작업 순서를 읽는다.
    internal readonly struct DemandTasksByNetwork : System.IDisposable
    {
        private readonly EntityManager _manager;
        private readonly Entity _candidates;
        private readonly NativeArray<Entity> _tasks;
        private readonly NativeArray<Entity> _sites;
        private readonly NativeArray<Entity> _assignments;
        private readonly NativeArray<DroneStationNetworkDecision> _networks;
        private readonly NativeParallelMultiHashMap<Entity, DroneStationActivityBounds> _bounds;
        private readonly NativeList<NetworkTask> _eligibleTasks;
        private readonly NativeList<DemandTask> _networkTasks;
        private readonly NativeHashMap<Entity, int2> _ranges;
        private readonly NativeHashMap<Entity, int> _demandByTask;

        public DemandTasksByNetwork(EntityManager manager, Entity candidates, NativeArray<Entity> tasks,
            NativeArray<Entity> sites, NativeArray<Entity> assignments, NativeArray<DroneStationNetworkDecision> networks)
        {
            _manager = manager;
            _candidates = candidates;
            _tasks = tasks;
            _sites = sites;
            _assignments = assignments;
            _networks = networks;
            _bounds = new NativeParallelMultiHashMap<Entity, DroneStationActivityBounds>(math.max(1, networks.Length), Allocator.Temp);
            _eligibleTasks = new NativeList<NetworkTask>(Allocator.Temp);
            _networkTasks = new NativeList<DemandTask>(Allocator.Temp);
            _ranges = new NativeHashMap<Entity, int2>(1, Allocator.Temp);
            _demandByTask = new NativeHashMap<Entity, int>(1, Allocator.Temp);
        }

        public NativeParallelMultiHashMap<Entity, DroneStationActivityBounds>.ReadOnly NetworkBounds => _bounds.AsReadOnly();

        public int ReadTaskDemand(in DemandTask candidate)
        {
            if (!_demandByTask.TryGetValue(candidate.Entity, out int demand))
            {
                demand = ReadDemand(_manager, candidate.Entity, candidate.Task, _assignments, _candidates);
                _demandByTask.Add(candidate.Entity, demand);
            }
            return demand;
        }

        public int GetPreparedDemand(Entity task) => _demandByTask[task];

        // 다른 망의 후보가 추가되면 배열이 재할당될 수 있으므로 반환 범위는 즉시 순회한다.
        public NativeArray<DemandTask> GetTasks(Entity network)
        {
            if (!_ranges.TryGetValue(network, out int2 range))
            {
                if (_ranges.IsEmpty)
                {
                    CollectInputs();
                }
                int start = _networkTasks.Length;
                foreach (var candidate in _eligibleTasks)
                {
                    if (candidate.AllowsCrossNetworkAccess)
                    {
                        _networkTasks.Add(candidate.Demand);
                        continue;
                    }
                    foreach (var bounds in _bounds.GetValuesForKey(network))
                    {
                        if (bounds.Overlaps(candidate.Bounds))
                        {
                            _networkTasks.Add(candidate.Demand);
                            break;
                        }
                    }
                }
                range = new int2(start, _networkTasks.Length - start);
                _ranges.Add(network, range);
            }
            return _networkTasks.AsArray().GetSubArray(range.x, range.y);
        }

        private void CollectInputs()
        {
            foreach (var station in _networks)
            {
                _bounds.Add(station.RepresentativeStation, station.ActivityBounds);
            }
            foreach (Entity taskEntity in _tasks)
            {
                var task = _manager.GetComponentData<DroneLogisticsTask>(taskEntity);
                if (!DroneSchedulingUtility.IsTaskValid(_manager, task, _sites) ||
                    DroneTaskRequestDecisionUtility.IsCancellationPlanned(_manager, _candidates, taskEntity) ||
                    DroneDemolitionUtility.IsDemolitionChildCancellationPlanned(_manager, _candidates, taskEntity))
                {
                    continue;
                }
                bool crossNetwork = DroneStationRelocationUtility.IsStationDemolition(_manager, task);
                _eligibleTasks.Add(new NetworkTask
                {
                    Demand = new DemandTask { Entity = taskEntity, Task = task },
                    AllowsCrossNetworkAccess = crossNetwork,
                    Bounds = crossNetwork ? default : DroneTaskNetworkUtility.ReadTargetBounds(_manager, task.Target)
                });
            }
        }

        public void Dispose()
        {
            _demandByTask.Dispose();
            _ranges.Dispose();
            _networkTasks.Dispose();
            _eligibleTasks.Dispose();
            _bounds.Dispose();
        }

        private struct NetworkTask
        {
            public DemandTask Demand;
            public DroneStationActivityBounds Bounds;
            public bool AllowsCrossNetworkAccess;
        }
    }

    internal struct DemandTask
    {
        public Entity Entity;
        public DroneLogisticsTask Task;
    }

    public static void BuildStations(EntityManager manager, NativeArray<Entity> owners, NativeList<DroneFlightStation> flights,
        int maximumStack = 0)
    {
        foreach (Entity station in owners)
        {
            if (!DroneTargetPointUtility.TryGetTargetPoint(manager, station, out float2 point, out int2 anchor)) continue;
            var network = manager.GetComponentData<DroneStationNetworkDecision>(station);
            bool hasStamp = manager.HasComponent<PlacementStamp>(station);
            bool canDock = CanDockAtStation(manager, station);
            flights.Add(new DroneFlightStation { Entity = station, Position = point, Network = network.RepresentativeStation,
                Bounds = network.ActivityBounds, Anchor = anchor,
                CanDock = canDock, CanStore = canDock && maximumStack > 0 && CanStoreAtStation(manager, station, maximumStack),
                HasStamp = hasStamp,
                Stamp = hasStamp ? manager.GetComponentData<PlacementStamp>(station) : default });
        }
    }

    internal static bool CanDockAtStation(EntityManager manager, Entity station) =>
        manager.HasBuffer<DockedDroneElement>(station) && !manager.HasComponent<PreparingStationDemolition>(station) &&
        !manager.HasComponent<PendingBuildingDemolition>(station);

    private static bool CanStoreAtStation(EntityManager manager, Entity station, int maximumStack)
    {
        var items = manager.GetBuffer<StorageSlotElement>(station, true);
        int slotCount = StationStorageUtility.NonFuelSlotCount(manager, station, manager.GetComponentData<Storage>(station).SlotCount);
        int dedicated = StationStorageUtility.ReadDedicatedCount(manager, station);
        bool hasReservations = manager.HasBuffer<DroneStationReservedSlotElement>(station);
        var reservations = hasReservations ? manager.GetBuffer<DroneStationReservedSlotElement>(station, true) : default;
        return StationStorageUtility.CanStoreDrone(items, reservations, slotCount, dedicated, maximumStack);
    }

    /// <summary>수행자 우선권, 정박 재개 후보와 새 경로 평가 때문에 출고를 보류할 대상을 모은다.</summary>
    public static void CollectTaskDecisionPriority(EntityManager manager, Entity candidates,
        ComponentLookup<DroneWorkerObservation> observations, NativeHashSet<Entity> workers,
        NativeHashMap<Entity, DroneTaskCandidateDecisionElement> dockedRetargets, NativeHashSet<Entity> evaluatingTargets)
    {
        foreach (var candidate in manager.GetBuffer<DroneTaskCandidateDecisionElement>(candidates, true))
        {
            if (candidate.Quantity <= 0)
            {
                continue;
            }
            // 정박 중의 재배정 후보는 출고 자격에만 사용한다. 실제 배정은 정박 해제 공개 뒤 다시 판단한다.
            if (candidate.Assignment != Entity.Null && manager.HasComponent<DroneDocked>(candidate.Worker))
            {
                dockedRetargets.TryAdd(candidate.Worker, candidate);
            }
            else
            {
                workers.Add(candidate.Worker);
            }
        }
        foreach (var plan in manager.GetBuffer<DroneTransportPlanDecisionElement>(candidates, true))
        {
            if (plan.Candidate.Quantity > 0) workers.Add(plan.Candidate.Worker);
        }
        foreach (var route in manager.GetBuffer<DroneRouteDecisionElement>(candidates, true))
        {
            if (route.Kind == DroneRouteDecisionKindEnum.Create)
            {
                workers.Add(route.Request.Worker);
                if (route.Request.Source != Entity.Null)
                {
                    evaluatingTargets.Add(route.Request.Source);
                }
                if (route.Request.Destination != Entity.Null)
                {
                    evaluatingTargets.Add(route.Request.Destination);
                }
                continue;
            }
            if (route.Kind != DroneRouteDecisionKindEnum.Retain)
            {
                continue;
            }
            var request = manager.GetComponentData<DroneRouteEvaluationRequest>(route.ExistingRequest);
            if (workers.Contains(request.Worker)) continue;
            if (!observations.TryGetComponent(request.Worker, out var observation)) continue;
            if (request.WorkerObservationRevision != observation.Revision) continue;
            // 미평가 경로는 실행 불가가 아니다. 출고된 수행자 역할을 평가/선택이 끝날 때까지 유지한다.
            if (DroneSchedulingUtility.ReadCurrentRouteResult(manager, route.ExistingRequest).Status == DroneRouteEvaluationStatusEnum.None)
            {
                workers.Add(request.Worker);
            }
        }
    }

    public static Entity FindCurrentStation(EntityManager manager, Entity worker,
        NativeList<DroneStationDockFootprint> dockFootprints, DroneStationEligibility eligibility)
    {
        if (manager.HasComponent<DroneDocked>(worker)) return manager.GetComponentData<DroneDocked>(worker).Station;
        Entity arrived = manager.GetComponentData<DroneMovementState>(worker).ChargingStation;
        if (arrived != Entity.Null && manager.Exists(arrived) && eligibility.StationMask.MatchesIgnoreFilter(arrived)) return arrived;
        if (manager.GetComponentData<DroneActivityState>(worker).Activity != DroneActivityKind.Idle) return Entity.Null;
        if (!eligibility.TryReadWorkerCell(worker, out var cell)) return Entity.Null;
        foreach (var footprint in dockFootprints)
        {
            if (!footprint.Contains(cell)) continue;
            var request = new DroneStationRequest { Drone = worker, Station = footprint.Station, Operation = DroneStationOperation.Dock };
            if (eligibility.Validate(request, float.MaxValue, true) == DroneStationRequestStatus.Applied) return footprint.Station;
        }
        return Entity.Null;
    }

    public static void PrepareDemand(EntityManager manager, Entity drone, Entity station,
        in DemandTasksByNetwork demandTasks, in StorageCandidatesByNetwork storagesByNetwork,
        in DemandEndpointReads endpointReads, NativeHashSet<Entity>.ReadOnly evaluatingTargets,
        NativeArray<DroneStationNetworkDecision> networks, Entity registry, int capacity, float maximum,
        NativeList<DroneStationActivationPlan> plans, int stockSlot = -1, int stockOrdinal = 0,
        Entity demolitionConfig = default)
    {
        if (manager.HasComponent<PreparingStationDemolition>(station) || manager.HasComponent<DroneStationRelocation>(drone)) return;
        var battery = manager.HasComponent<DroneBatteryState>(drone)
            ? manager.GetComponentData<DroneBatteryState>(drone) : new DroneBatteryState { CurrentCharge = maximum };
        double charge = battery.AvailableFlightCharge;
        if (charge <= 0d || capacity <= 0) return;
        float2 origin = manager.HasComponent<DroneWorker>(drone)
            ? manager.GetComponentData<LocalTransform>(drone).Position.xy : (float2)manager.GetComponentData<GridPosition>(station).Value;
        Entity network = DroneTaskNetworkUtility.FindWorkerNetwork(networks, new float3(origin, 0));
        if (network == Entity.Null) return;
        foreach (var candidate in demandTasks.GetTasks(network))
        {
            Entity taskEntity = candidate.Entity;
            var task = candidate.Task;
            // 새 경로의 출발점 또는 도착점과 작업 대상이 같으면 자동 출고를 보류한다.
            if (evaluatingTargets.Contains(task.Target))
            {
                continue;
            }
            int demand = demandTasks.ReadTaskDemand(candidate);
            if (demand <= 0) continue;
            if (task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition)
            {
                if (!endpointReads.TryGetPoint(task.Target, out float2 point)) continue;
                using var costs = DroneDemolitionUtility.ReadRefunds(manager, taskEntity, task, demolitionConfig);
                if (costs.IsEmpty)
                {
                    plans.Add(new DroneStationActivationPlan { Drone = drone, Station = station, Task = taskEntity,
                        StockSlot = stockSlot, StockOrdinal = stockOrdinal,
                        Origin = origin, Destination = point, Charge = charge, Quantity = 1, ViaSource = false });
                    continue;
                }
                foreach (Entity storage in storagesByNetwork.GetStorages(network, demandTasks.NetworkBounds))
                {
                    if (storage == task.Target || !endpointReads.TryGetPoint(storage, out float2 destination)) continue;
                    bool canReceive = false;
                    foreach (var cost in costs)
                        canReceive |= DroneSchedulingUtility.CountStorageSpace(manager, storage, cost.ItemType, registry,
                            1, generalOnly: true) > 0;
                    if (canReceive)
                        plans.Add(new DroneStationActivationPlan { Drone = drone, Station = station, Task = taskEntity,
                            StockSlot = stockSlot, StockOrdinal = stockOrdinal, Origin = origin, Source = point,
                            Destination = destination, Charge = charge, Quantity = 1, ViaSource = true });
                }
                continue;
            }
            bool sourceStorage = task.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply || task.Kind == DroneLogisticsTaskKindEnum.StorageImport;
            bool recovery = task.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery;
            foreach (Entity storage in storagesByNetwork.GetStorages(network, demandTasks.NetworkBounds))
            {
                if (storage == task.Target)
                {
                    continue;
                }
                Entity source = sourceStorage ? storage : task.Target;
                Entity destination = sourceStorage ? task.Target : storage;
                int quantity = math.min(capacity, demand);
                quantity = math.min(quantity, recovery
                    ? 1 : (DroneSchedulingUtility.IsTransportKind(task.Kind)
                        ? DroneTransportEndpointUtility.SourceQuantity(manager, task, source)
                        : DroneSchedulingUtility.CountInventory(manager, source, task.ItemType)));
                if (DroneSchedulingUtility.IsTransportKind(task.Kind))
                {
                    quantity = DroneTransportEndpointUtility.DestinationSpace(manager, task, destination, registry, quantity);
                }
                else if (recovery)
                {
                    quantity = endpointReads.GetRecoverySpace(destination, task.ItemType);
                }
                if (quantity <= 0)
                {
                    continue;
                }
                if (!endpointReads.TryGetPoint(source, out float2 from))
                {
                    continue;
                }
                if (!endpointReads.TryGetPoint(destination, out float2 to))
                {
                    continue;
                }
                bool construction = task.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply;
                plans.Add(new DroneStationActivationPlan { Drone = drone, Station = station, Task = taskEntity,
                    StockSlot = stockSlot, StockOrdinal = stockOrdinal, RequiresReturnCharge = construction,
                    Origin = origin, Source = from, Destination = to,
                    Charge = charge, Quantity = quantity, ViaSource = true });
            }
        }
    }

    private static int ReadDemand(EntityManager manager, Entity entity, in DroneLogisticsTask task,
        NativeArray<Entity> assignments, Entity candidates)
    {
        if (task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition)
        {
            if (!DroneDemolitionUtility.TryGetDemolitionWork(manager, entity, out _) ||
                !manager.HasComponent<DroneDemolitionProgress>(entity)) return 0;
            var demolition = manager.GetComponentData<DroneDemolitionProgress>(entity);
            if (demolition.AwaitingSpace || demolition.AssignedWorkers > 0 || demolition.RequiredWorkers == 0) return 0;

            using var workers = new NativeHashSet<Entity>(4, Allocator.Temp);
            foreach (var candidate in manager.GetBuffer<DroneTaskCandidateDecisionElement>(candidates, true))
                if (candidate.Task == entity) workers.Add(candidate.Worker);
            // 현재 유휴 기체가 전량 배정되면 Activation Reservation이 새 출고 요청을 막는다.
            return math.max(1, demolition.RequiredWorkers - workers.Count);
        }

        if (task.State != DroneLogisticsTaskStateEnum.Open) return 0;
        if (DroneSchedulingUtility.IsTransportKind(task.Kind))
        {
            var goal = manager.GetComponentData<DroneTransportRequirement>(entity);
            var progress = manager.GetComponentData<DroneTransportProgress>(entity);
            return (int)math.max(0L, (long)goal.Quantity - progress.DeliveredQuantity - progress.ReservedQuantity);
        }
        if (task.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply)
            return ConstructionSupplyReservationUtility.Remaining(manager, task.Target, task.ItemType);
        foreach (Entity owner in assignments)
        {
            var assignment = manager.GetComponentData<DroneTaskAssignment>(owner);
            if (assignment.Source == task.Target && !DroneSchedulingUtility.IsTerminal(assignment.State)) return 0;
        }
        foreach (var pending in manager.GetBuffer<DroneTaskPendingPublicationElement>(candidates, true))
        {
            if (pending.Candidate.Source == task.Target && (pending.Quantity > 0 || pending.PublicationQueued)) return 0;
        }
        return 1;
    }

    public static void PrepareResume(EntityManager manager, Entity worker, Entity station, Entity assignmentEntity,
        NativeHashMap<Entity, DroneTaskCandidateDecisionElement> dockedRetargets, NativeList<DroneStationActivationPlan> plans)
    {
        var assignment = manager.GetComponentData<DroneTaskAssignment>(assignmentEntity);
        if (DroneSchedulingUtility.IsTerminal(assignment.State)) return;
        var battery = manager.GetComponentData<DroneBatteryState>(worker);
        var plan = new DroneStationActivationPlan { Drone = worker, Station = station, StockSlot = -1,
            Origin = manager.GetComponentData<LocalTransform>(worker).Position.xy,
            Charge = battery.AvailableFlightCharge };
        if (assignment.State == DroneTaskAssignmentStateEnum.Retargeting)
        {
            if (!dockedRetargets.TryGetValue(worker, out var candidate))
            {
                return;
            }
            if (candidate.NextAction == DroneActionKindEnum.DropCargo)
            {
                plan.Destination = candidate.DropPosition;
            }
            else if (!DroneTargetPointUtility.TryGetTargetPoint(manager, candidate.Destination, out plan.Destination))
            {
                return;
            }
            plan.RequiresReturnCharge = candidate.NextAction == DroneActionKindEnum.SupplyConstructionSite;
            plans.Add(plan);
            return;
        }
        plan.ViaSource = assignment.NextAction == DroneActionKindEnum.CollectFromStorage || assignment.NextAction == DroneActionKindEnum.RecoverWorldItem;
        if (plan.ViaSource && !DroneTargetPointUtility.TryGetTargetPoint(manager, assignment.Source, out plan.Source)) return;
        if (assignment.NextAction == DroneActionKindEnum.DropCargo)
        {
            plan.Destination = assignment.DropPosition;
            plans.Add(plan);
            return;
        }
        if (!DroneTargetPointUtility.TryGetTargetPoint(manager, assignment.Destination, out plan.Destination)) return;
        plan.RequiresReturnCharge = manager.HasComponent<ConstructionSite>(assignment.Destination) &&
            (manager.GetComponentData<ConstructionSite>(assignment.Destination).Flags & ConstructionSiteFlags.Cancelled) == 0;
        plans.Add(plan);
    }
}
