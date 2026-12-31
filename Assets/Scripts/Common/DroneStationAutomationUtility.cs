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
    public int OptionStart, OptionCount;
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
    private readonly struct DemandEndpointReads : System.IDisposable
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

        public int GetRecoverySpace(Entity storage, ItemIndex type)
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

    // 한 Decision 호출에서 정박/보관 드론이 같은 작업 순서와 창고 후보, 목표점, 수요를 공유한다.
    // 출고 계획은 호출자의 목록에 추가하고, 탐색에 사용한 임시 자료만 여기서 해제한다.
    internal readonly struct ActivationDemand : System.IDisposable
    {
        private readonly EntityManager _manager;
        private readonly Entity _candidates;
        private readonly NativeArray<Entity> _tasks;
        private readonly NativeArray<Entity> _sites;
        private readonly NativeArray<Entity> _assignments;
        private readonly NativeArray<DroneStationNetworkDecision> _networks;
        private readonly NativeParallelMultiHashMap<Entity, DroneStationActivityBounds> _bounds;
        private readonly TaskCandidatesByNetwork<DemandTask> _tasksByNetwork;
        private readonly StorageCandidatesByNetwork _storagesByNetwork;
        private readonly DemandEndpointReads _endpoints;
        private readonly NativeHashMap<Entity, int> _demandByTask;
        private readonly Entity _registry;

        public ActivationDemand(EntityManager manager, Entity candidates, NativeArray<Entity> tasks,
            NativeArray<Entity> sites, NativeArray<Entity> assignments, NativeArray<DroneStationNetworkDecision> networks,
            NativeArray<Entity> storages, Entity registry)
        {
            _manager = manager;
            _candidates = candidates;
            _tasks = tasks;
            _sites = sites;
            _assignments = assignments;
            _networks = networks;
            _bounds = new NativeParallelMultiHashMap<Entity, DroneStationActivityBounds>(math.max(1, networks.Length), Allocator.Temp);
            _tasksByNetwork = new TaskCandidatesByNetwork<DemandTask>(Allocator.Temp);
            _demandByTask = new NativeHashMap<Entity, int>(1, Allocator.Temp);
            _storagesByNetwork = new StorageCandidatesByNetwork(manager, storages, requireStorageRole: true);
            _endpoints = new DemandEndpointReads(manager, registry);
            _registry = registry;
        }

        private int ReadTaskDemand(in DemandTask candidate)
        {
            if (!_demandByTask.TryGetValue(candidate.Entity, out int demand))
            {
                demand = ReadDemand(_manager, candidate.Entity, candidate.Task, _assignments, _candidates);
                _demandByTask.Add(candidate.Entity, demand);
            }
            return demand;
        }

        public int GetPreparedDemand(Entity task) => _demandByTask[task];

        public void AppendPlans(Entity drone, Entity station, NativeHashSet<Entity>.ReadOnly evaluatingTargets,
            int capacity, float maximum, Entity demolitionConfig, NativeList<DroneStationActivationPlan> plans,
            int stockSlot = -1, int stockOrdinal = 0)
        {
            if (_manager.HasComponent<PreparingStationDemolition>(station) ||
                _manager.HasComponent<DroneStationRelocation>(drone)) return;
            var battery = _manager.HasComponent<DroneBatteryState>(drone)
                ? _manager.GetComponentData<DroneBatteryState>(drone)
                : new DroneBatteryState { CurrentCharge = maximum };
            double charge = battery.AvailableFlightCharge;
            if (charge <= 0d || capacity <= 0) return;
            float2 origin = _manager.HasComponent<DroneWorker>(drone)
                ? _manager.GetComponentData<LocalTransform>(drone).Position.xy
                : (float2)_manager.GetComponentData<GridPosition>(station).Value;
            Entity network = DroneTaskNetworkUtility.FindWorkerNetwork(_networks, new float3(origin, 0));
            if (network == Entity.Null) return;
            if (!_tasksByNetwork.HasSearchedNetwork)
            {
                CollectInputs();
            }

            foreach (var candidate in _tasksByNetwork.GetTasks(network, _bounds))
            {
                var task = candidate.Task;
                // 새 경로의 출발점 또는 도착점과 작업 대상이 같으면 자동 출고를 보류한다.
                if (evaluatingTargets.Contains(task.Target)) continue;
                int demand = ReadTaskDemand(candidate);
                if (demand <= 0) continue;

                var plan = new DroneStationActivationPlan
                {
                    Drone = drone, Station = station, Task = candidate.Entity,
                    StockSlot = stockSlot, StockOrdinal = stockOrdinal, Origin = origin, Charge = charge
                };
                if (task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition)
                {
                    if (!_endpoints.TryGetPoint(task.Target, out float2 point)) continue;
                    using var costs = DroneDemolitionUtility.ReadRefunds(_manager, candidate.Entity, task, demolitionConfig);
                    plan.Quantity = 1;
                    if (costs.IsEmpty)
                    {
                        plan.Destination = point;
                        plans.Add(plan);
                        continue;
                    }

                    plan.ViaSource = true;
                    plan.Source = point;
                    foreach (Entity storage in _storagesByNetwork.GetTaskStorages(network, task, _networks, _bounds.AsReadOnly(), out _))
                    {
                        if (storage == task.Target || !_endpoints.TryGetPoint(storage, out plan.Destination)) continue;
                        bool canReceive = false;
                        foreach (var cost in costs)
                        {
                            canReceive |= DroneSchedulingUtility.CountStorageSpace(_manager, storage, cost.ItemType,
                                _registry, 1, generalOnly: true) > 0;
                        }
                        if (canReceive) plans.Add(plan);
                    }
                    continue;
                }

                bool supply = task.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply;
                bool sourceStorage = supply || task.Kind == DroneLogisticsTaskKindEnum.StorageImport;
                plan.ViaSource = true;
                plan.RequiresReturnCharge = supply;
                foreach (Entity storage in _storagesByNetwork.GetTaskStorages(network, task, _networks, _bounds.AsReadOnly(), out _))
                {
                    if (storage == task.Target) continue;
                    Entity source = sourceStorage ? storage : task.Target;
                    Entity destination = sourceStorage ? task.Target : storage;
                    if (DroneSchedulingUtility.IsTransportKind(task.Kind))
                    {
                        int quantity = math.min(math.min(capacity, demand),
                            DroneTransportEndpointUtility.SourceQuantity(_manager, task, source));
                        plan.Quantity = DroneTransportEndpointUtility.DestinationSpace(_manager, task, destination, _registry, quantity);
                    }
                    else if (task.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery)
                    {
                        plan.Quantity = _endpoints.GetRecoverySpace(destination, task.ItemType);
                    }
                    else
                    {
                        plan.Quantity = math.min(math.min(capacity, demand),
                            DroneSchedulingUtility.CountInventory(_manager, source, task.ItemType));
                    }
                    if (plan.Quantity <= 0 || !_endpoints.TryGetPoint(source, out plan.Source) ||
                        !_endpoints.TryGetPoint(destination, out plan.Destination)) continue;
                    plans.Add(plan);
                }
            }
        }

        private void CollectInputs()
        {
            DroneTaskNetworkUtility.CollectNetworkBoundsIfNeeded(_networks, _bounds);
            foreach (Entity taskEntity in _tasks)
            {
                var task = _manager.GetComponentData<DroneLogisticsTask>(taskEntity);
                if (!DroneSchedulingUtility.IsTaskValid(_manager, task, _sites) ||
                    DroneTaskRequestDecisionUtility.IsCancellationPlanned(_manager, _candidates, taskEntity) ||
                    DroneDemolitionUtility.IsDemolitionChildCancellationPlanned(_manager, _candidates, taskEntity))
                {
                    continue;
                }
                _tasksByNetwork.Add(_manager, task, new DemandTask { Entity = taskEntity, Task = task });
            }
        }

        public void Dispose()
        {
            _endpoints.Dispose();
            _storagesByNetwork.Dispose();
            _demandByTask.Dispose();
            _tasksByNetwork.Dispose();
            _bounds.Dispose();
        }

        private struct DemandTask
        {
            public Entity Entity;
            public DroneLogisticsTask Task;
        }
    }

    public static void BuildStations(EntityManager manager, NativeArray<Entity> owners, NativeList<DroneFlightStation> flights,
        int maximumStack = 0)
    {
        foreach (Entity station in owners)
        {
            if (!DroneTargetPointUtility.TryGetTargetPoint(manager, station, out float2 point, out int2 anchor)) continue;
            var network = manager.GetComponentData<DroneStationNetworkDecision>(station);
            bool hasStamp = manager.HasComponent<PlacementStamp>(station);
            bool canDock = CanDockAtStation(manager, station, network);
            flights.Add(new DroneFlightStation { Entity = station, Position = point, Network = network.RepresentativeStation,
                Bounds = network.ActivityBounds, Anchor = anchor,
                CanDock = canDock, CanStore = canDock && maximumStack > 0 && CanStoreAtStation(manager, station, maximumStack),
                HasStamp = hasStamp,
                Stamp = hasStamp ? manager.GetComponentData<PlacementStamp>(station) : default });
        }
    }

    internal static bool CanDockAtStation(EntityManager manager, Entity station, in DroneStationNetworkDecision network) =>
        !network.ChargingUnavailable && manager.HasBuffer<DockedDroneElement>(station) && !manager.HasComponent<PreparingStationDemolition>(station) &&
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

    public static Entity FindDockableStationAtCell(Entity worker, int2 cell,
        NativeList<DroneStationDockFootprint> dockFootprints, DroneStationEligibility eligibility)
    {
        foreach (var footprint in dockFootprints)
        {
            if (!footprint.Contains(cell)) continue;
            var request = new DroneStationRequest { Drone = worker, Station = footprint.Station, Operation = DroneStationOperation.Dock };
            if (eligibility.Validate(request, float.MaxValue, true) == DroneStationRequestStatus.Applied) return footprint.Station;
        }
        return Entity.Null;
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
            return DroneTransportReservationUtility.ProjectedRemaining(goal, progress, returningQuantity: 0);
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
