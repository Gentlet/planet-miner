using System;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: Decision에서 필요한 공급/회수 작업, 무효화, 경로 평가와 배정 후보를 판단한다.
/// 입력: Command 반영 뒤의 현장 요구량, 보관품/공간, 기존 작업/배정과 수행자 관측. 경로는 이번 틱 내부 판단을 우선 읽고 없으면 기존 공개 결과를 읽는다.
/// 출력·소유권: 공통 생성/무효화/경로/배정 후보와 철거 root의 진행 표시를 작성한다. 실제 수량 확보와 인계는 후속 소유자가 처리한다.
/// 이용: Reservation이 후보와 현장 수량을 중재하고 Execution이 생성/경로 의도를 소비한다.
/// 정리·가시화: 후보는 매 틱 Clear한다. 별도 공개 대기 예약은 읽기만 하며 Reservation의 정산까지 보존한다.
/// 작업·경로 엔티티는 Execution의 EndSimulation 기록이 재생된 뒤 다음 Decision에서 조회한다.
/// </summary>
[UpdateInGroup(typeof(DroneDecisionGroup))]
public partial struct DroneTaskDecisionSystem : ISystem
{
    private Entity _candidates;
    private EntityQuery _tasks;
    private EntityQuery _sites;
    private EntityQuery _storages;
    private EntityQuery _workers;
    private EntityQuery _routes;
    private EntityQuery _assignments;
    private EntityQuery _transportReservations;
    private EntityQuery _registry;
    private EntityQuery _capacity;
    private EntityQuery _buildingCosts;
    private EntityQuery _taskRequests;
    private EntityQuery _stations;
    private EntityQuery _creationSites;
    private EntityQuery _creationItems;
    private EntityQuery _creationPendingRecoveryItems;
    private EntityQuery _creationFootprints;
    private EntityQuery _creationResearch;
    private EntityTypeHandle _recoveryItemEntityHandle;
    private ComponentTypeHandle<GridPosition> _recoveryItemPositionHandle;
    private ComponentTypeHandle<DroneRecoveryPending> _recoveryPendingHandle;
    private uint _evaluationRevision;

    public void OnCreate(ref SystemState state)
    {
        _candidates = DroneSchedulingUtility.GetOrCreateCandidates(state.EntityManager);
        _taskRequests = state.GetEntityQuery(typeof(DroneTaskRequest), typeof(DroneTaskRequestDecision));
        _tasks = state.GetEntityQuery(ComponentType.ReadOnly<DroneLogisticsTask>());
        _sites = state.GetEntityQuery(ComponentType.ReadOnly<ConstructionSite>(), ComponentType.ReadOnly<GridPosition>());
        _storages = state.GetEntityQuery(ComponentType.ReadOnly<BuildingIdentity>(), ComponentType.ReadOnly<Storage>(),
            ComponentType.ReadOnly<StorageSlotElement>(), ComponentType.ReadOnly<GridPosition>());
        _workers = state.GetEntityQuery(ComponentType.ReadOnly<DroneWorker>(), ComponentType.ReadOnly<DroneWorkerObservation>(),
            ComponentType.ReadOnly<DroneWorkerAssignment>(), ComponentType.ReadOnly<DroneCargoState>());
        _routes = state.GetEntityQuery(ComponentType.ReadOnly<DroneRouteEvaluationRequest>());
        _assignments = state.GetEntityQuery(ComponentType.ReadOnly<DroneTaskAssignment>());
        _transportReservations = state.GetEntityQuery(ComponentType.ReadOnly<DroneTransportReservation>());
        _registry = state.GetEntityQuery(ComponentType.ReadOnly<ItemRegistry>(), ComponentType.ReadOnly<ItemConfigElement>());
        _capacity = state.GetEntityQuery(ComponentType.ReadOnly<DroneCapacityState>());
        _buildingCosts = state.GetEntityQuery(ComponentType.ReadOnly<BuildingConstructionMaterialElement>());
        _stations = state.GetEntityQuery(ComponentType.ReadOnly<DroneStation>(), ComponentType.ReadOnly<DroneStationNetworkDecision>());
        _creationResearch = state.GetEntityQuery(ComponentType.ReadOnly<ResearchRecoveryElement>(),
            ComponentType.ReadOnly<StorageSlotElement>(), ComponentType.ReadOnly<ResearchCycleState>());
        _creationSites = state.GetEntityQuery(
            ComponentType.ReadOnly<ConstructionSite>(),
            ComponentType.ReadOnly<GridPosition>(),
            ComponentType.ReadOnly<ConstructionMaterialRequirementElement>());
        _creationItems = state.GetEntityQuery(ComponentType.ReadOnly<ItemIdentity>(),
            ComponentType.ReadOnly<GridPosition>());
        _creationPendingRecoveryItems = state.GetEntityQuery(ComponentType.ReadOnly<ItemIdentity>(),
            ComponentType.ReadOnly<GridPosition>(), ComponentType.ReadOnly<DroneRecoveryPending>());
        _creationFootprints = state.GetEntityQuery(ComponentType.ReadOnly<ConstructionSite>(),
            ComponentType.ReadOnly<GridPosition>(), ComponentType.ReadOnly<BuildingFootprint>());
        _recoveryItemEntityHandle = state.GetEntityTypeHandle();
        _recoveryItemPositionHandle = state.GetComponentTypeHandle<GridPosition>(true);
        _recoveryPendingHandle = state.GetComponentTypeHandle<DroneRecoveryPending>(true);
    }

    public void OnUpdate(ref SystemState state)
    {
        state.CompleteDependency();
        var manager = state.EntityManager;
        int carryingCapacity = DroneSchedulingUtility.ReadCarryingCapacity(_capacity);
        ClearDecisions(manager);
        using var tasks = _tasks.ToEntityArray(Allocator.Temp);
        using var taskReads = new NativeArray<TaskReadSnapshot>(tasks.Length, Allocator.Temp);
        using var sites = _sites.ToEntityArray(Allocator.Temp);
        using var storages = _storages.ToEntityArray(Allocator.Temp);
        using var workers = _workers.ToEntityArray(Allocator.Temp);
        using var routes = _routes.ToEntityArray(Allocator.Temp);
        using var assignments = _assignments.ToEntityArray(Allocator.Temp);
        // ToComponentDataArray는 같은 틱 정거장 Decision Writer 완료 뒤 준비된 결과만 읽는다.
        using var networks = _stations.ToComponentDataArray<DroneStationNetworkDecision>(Allocator.Temp);
        DroneTaskRequestDecisionUtility.Prepare(manager, _candidates, _taskRequests, tasks, sites, assignments);
        // Prepare가 취소 결정을 모두 기록한 뒤, 같은 Decision 호출 안에서만 읽는다.
        var cancellations = new DroneTaskRequestDecisionUtility.CancellationReadContext(manager, _candidates);
        BuildCreationDecisions(ref state, tasks, taskReads, ref cancellations);
        Entity config = _buildingCosts.IsEmptyIgnoreFilter ? Entity.Null : _buildingCosts.GetSingletonEntity();
        Entity registry = _registry.IsEmptyIgnoreFilter ? Entity.Null : _registry.GetSingletonEntity();
        using var networkBounds = new NativeParallelMultiHashMap<Entity, DroneStationActivityBounds>(math.max(1, networks.Length), Allocator.Temp);
        using var storagesByNetwork = new StorageCandidatesByNetwork(manager, storages);
        using var busyWorkers = new NativeHashSet<Entity>(16, Allocator.Temp);
        using var claimedRecoveryItems = new NativeHashSet<Entity>(16, Allocator.Temp);

        using var demolitionCrewCounts = new NativeHashMap<Entity, (int Assigned, int Arrived)>(4, Allocator.Temp);
        var review = new AssignmentReview
        {
            Invalidations = manager.GetBuffer<DroneTaskInvalidationDecisionElement>(_candidates),
            Confirmations = manager.GetBuffer<DroneDemolitionDecisionElement>(_candidates),
            BusyWorkers = busyWorkers,
            ClaimedRecoveryItems = claimedRecoveryItems,
            DemolitionCrews = demolitionCrewCounts
        };
        bool hasRetargetingAssignments = ReviewActiveWork(manager, tasks, taskReads, assignments, sites, registry,
            ref cancellations, review);
        UpdateDemolitionProgress(manager, tasks, demolitionCrewCounts.AsReadOnly(), networks, storagesByNetwork, networkBounds,
            config, registry, carryingCapacity);

        var search = new CandidateSearch
        {
            Manager = manager,
            Registry = registry,
            CarryingCapacity = carryingCapacity,
            Networks = networks,
            Assignments = assignments,
            Sites = sites,
            PendingPublications = manager.GetBuffer<DroneTaskPendingPublicationElement>(_candidates),
            RouteDecisions = manager.GetBuffer<DroneRouteDecisionElement>(_candidates),
            NetworkBounds = networkBounds,
            Storages = storagesByNetwork,
            Candidates = manager.GetBuffer<DroneTaskCandidateDecisionElement>(_candidates),
            TransportPlans = manager.GetBuffer<DroneTransportPlanDecisionElement>(_candidates)
        };
        BuildCandidateDecisions(search, tasks, taskReads, workers, routes, config, review, hasRetargetingAssignments,
            ref cancellations);
    }

    private void ClearDecisions(EntityManager manager)
    {
        // 미공개 예약은 Reservation이 반환할 때까지 유지한다.
        manager.GetBuffer<DroneTaskCandidateDecisionElement>(_candidates).Clear();
        manager.GetBuffer<DroneRouteDecisionElement>(_candidates).Clear();
        manager.GetBuffer<DroneTaskInvalidationDecisionElement>(_candidates).Clear();
        manager.GetBuffer<DroneDemolitionDecisionElement>(_candidates).Clear();
        manager.GetBuffer<DroneTransportPlanDecisionElement>(_candidates).Clear();
    }

    private bool ReviewActiveWork(EntityManager manager, NativeArray<Entity> tasks, NativeArray<TaskReadSnapshot> taskReads,
        NativeArray<Entity> assignments, NativeArray<Entity> sites, Entity registry,
        ref DroneTaskRequestDecisionUtility.CancellationReadContext cancellations, in AssignmentReview review)
    {
        using var transportChecks = new NativeHashMap<Entity, DroneSchedulingUtility.TransportTaskCheck>(
            math.max(1, tasks.Length), Allocator.Temp);
        BuildTaskInvalidations(manager, tasks, taskReads, sites, ref cancellations, transportChecks, review.Invalidations);
        return ReviewAssignments(manager, assignments, sites, registry, transportChecks.AsReadOnly(), ref cancellations, review);
    }

    private void BuildCandidateDecisions(CandidateSearch search, NativeArray<Entity> tasks,
        NativeArray<TaskReadSnapshot> taskReads, NativeArray<Entity> workers, NativeArray<Entity> routes,
        Entity config, in AssignmentReview review, bool hasRetargetingAssignments,
        ref DroneTaskRequestDecisionUtility.CancellationReadContext cancellations)
    {
        var manager = search.Manager;
        using var usedRoutes = new NativeHashSet<Entity>(16, Allocator.Temp);
        using var routesByKey = new NativeHashMap<RouteRequestKey, Entity>(math.max(1, routes.Length), Allocator.Temp);
        IndexCurrentRoutes(manager, routes, routesByKey, workers.Length, search.CarryingCapacity);
        search.RoutesByKey = routesByKey;
        search.UsedRoutes = usedRoutes;
        var pendingTransport = manager.GetBuffer<DroneTransportPendingReservationElement>(_candidates, true);
        // Retargeting 상태 배정이 있으면 신규 후보보다 먼저 판단하고 같은 호출의 창고 목록을 공유한다.
        if (hasRetargetingAssignments)
        {
            BuildRetargetCandidates(search, tasks, taskReads, ref cancellations);
        }
        BuildNewCandidates(search, workers, tasks, taskReads, config, pendingTransport, review, ref cancellations);

        // 기존 경로의 유지/제거도 명시적인 의도로 전달한다. Execution이 사용 여부를 재탐색하지 않는다.
        for (int r = 0; r < routes.Length; r++)
        {
            search.RouteDecisions.Add(new DroneRouteDecisionElement
            {
                Kind = usedRoutes.Contains(routes[r]) ? DroneRouteDecisionKindEnum.Retain : DroneRouteDecisionKindEnum.Remove,
                ExistingRequest = routes[r]
            });
        }
    }

    private static void BuildTaskInvalidations(EntityManager manager, NativeArray<Entity> tasks,
        NativeArray<TaskReadSnapshot> taskReads, NativeArray<Entity> sites,
        ref DroneTaskRequestDecisionUtility.CancellationReadContext cancellations,
        NativeHashMap<Entity, DroneSchedulingUtility.TransportTaskCheck> transportChecks,
        DynamicBuffer<DroneTaskInvalidationDecisionElement> invalidationDecisions)
    {
        // 무효 작업/배정을 신규 수집 후보에서 제외하되 여기서 원본을 닫거나 연결을 끊지 않는다.
        // 예약 해제는 Reservation, 종료 상태와 삭제 보류는 Lifecycle Apply가 각 소유 경계에서 처리한다.
        for (int t = 0; t < tasks.Length; t++)
        {
            if (cancellations.IsPlanned(tasks[t])) continue;
            var task = ReadTask(manager, tasks, taskReads, t);
            if (task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition &&
                manager.HasComponent<BuildingDemolitionResult>(tasks[t]) &&
                !DroneDemolitionUtility.IsCommittedPickup(manager, tasks[t], task))
                continue;
            if (task.State != DroneLogisticsTaskStateEnum.Open)
            {
                continue;
            }

            bool isTransport = DroneSchedulingUtility.IsTransportKind(task.Kind);
            bool isValid = DroneSchedulingUtility.IsTaskValid(manager, task, sites);
            // 같은 Decision 호출의 일반 운반 작업 판정만 배정 정리에 전달한다.
            if (isTransport && task.Purpose == DroneTransportPurposeEnum.Explicit && task.DemolitionRoot == Entity.Null)
            {
                transportChecks.Add(tasks[t], new DroneSchedulingUtility.TransportTaskCheck(task, isValid));
            }
            if (!isValid)
            {
                invalidationDecisions.Add(new DroneTaskInvalidationDecisionElement
                {
                    Kind = DroneTaskInvalidationDecisionKindEnum.CloseTask,
                    Target = tasks[t]
                });
            }
            else if (isTransport &&
                DroneTransportReservationUtility.IsCompleted(manager.GetComponentData<DroneTransportRequirement>(tasks[t]),
                    manager.GetComponentData<DroneTransportProgress>(tasks[t])))
            {
                invalidationDecisions.Add(new DroneTaskInvalidationDecisionElement
                {
                    Kind = DroneTaskInvalidationDecisionKindEnum.CompleteTransportTask,
                    Target = tasks[t]
                });
            }
        }
    }

    // 한 번의 배정 검사에서 얻는 결정과 현재 점유다. 실제 예약 해제와 배정 종료는 후속 단계에서 처리한다.
    private ref struct AssignmentReview
    {
        public DynamicBuffer<DroneTaskInvalidationDecisionElement> Invalidations;
        public DynamicBuffer<DroneDemolitionDecisionElement> Confirmations;
        public NativeHashSet<Entity> BusyWorkers;
        public NativeHashSet<Entity> ClaimedRecoveryItems;
        public NativeHashMap<Entity, (int Assigned, int Arrived)> DemolitionCrews;
    }

    // 반환값은 이번 틱에 적재품 재배정을 검사할 필요가 있는지 나타낸다.
    private bool ReviewAssignments(EntityManager manager, NativeArray<Entity> assignments, NativeArray<Entity> sites,
        Entity registry, NativeHashMap<Entity, DroneSchedulingUtility.TransportTaskCheck>.ReadOnly transportChecksRead,
        ref DroneTaskRequestDecisionUtility.CancellationReadContext cancellations, in AssignmentReview review)
    {
        bool hasRetargetingAssignments = false;
        using var invalidCrews = new NativeHashSet<Entity>(4, Allocator.Temp);
        for (int a = 0; a < assignments.Length; a++)
        {
            var assignment = manager.GetComponentData<DroneTaskAssignment>(assignments[a]);
            hasRetargetingAssignments |= assignment.State == DroneTaskAssignmentStateEnum.Retargeting;
            bool terminal = DroneSchedulingUtility.IsTerminal(assignment.State);
            bool demolition = assignment.NextAction == DroneActionKindEnum.DemolishBuilding;
            // 철거 진행 상태는 이번 틱의 취소/무효화를 적용하기 전에 공개된 배정 수를 사용한다.
            if (demolition && !terminal) CountDemolitionCrewAssignment(review.DemolitionCrews, assignment);
            bool collecting = assignment.NextAction == DroneActionKindEnum.CollectFromStorage ||
                assignment.NextAction == DroneActionKindEnum.RecoverWorldItem;
            if (!terminal && (cancellations.IsPlanned(assignment.Task) ||
                (collecting && DroneDemolitionUtility.IsDemolitionChildCancellationPlanned(manager, _candidates, assignment.Task))))
            {
                review.Invalidations.Add(new DroneTaskInvalidationDecisionElement
                {
                    Kind = DroneTaskInvalidationDecisionKindEnum.CancelAssignment,
                    Target = assignments[a],
                    AssignmentRevision = assignment.Revision
                });
                continue;
            }
            if (DroneSchedulingUtility.AssignmentNeedsCleanup(manager, assignments[a], assignment, sites, registry, transportChecksRead))
            {
                if (demolition && !terminal) invalidCrews.Add(assignment.Task);
                review.Invalidations.Add(new DroneTaskInvalidationDecisionElement
                {
                    Kind = DroneTaskInvalidationDecisionKindEnum.InvalidateAssignment,
                    Target = assignments[a],
                    AssignmentRevision = assignment.Revision
                });
                continue;
            }
            review.BusyWorkers.Add(assignment.Worker);
            if (assignment.NextAction == DroneActionKindEnum.RecoverWorldItem)
            {
                review.ClaimedRecoveryItems.Add(assignment.Source);
            }
            if (!demolition) continue;

            uint observed = manager.GetComponentData<DroneWorkerObservation>(assignment.Worker).Revision;
            if (!DroneDemolitionUtility.CanConfirm(manager, assignments[a], assignment.Revision, observed)) continue;
            if (assignment.ItemType != ItemIndex.None &&
                !DroneDemolitionUtility.CanReachRefundStorage(manager, assignment.Worker, assignment.Source,
                    assignment.Destination, arrived: true))
            {
                invalidCrews.Add(assignment.Task);
                continue;
            }
            review.Confirmations.Add(new DroneDemolitionDecisionElement
            {
                Assignment = assignments[a], AssignmentRevision = assignment.Revision,
                WorkerObservationRevision = observed
            });
        }
        if (!invalidCrews.IsEmpty)
        {
            foreach (Entity entity in assignments)
            {
                var assignment = manager.GetComponentData<DroneTaskAssignment>(entity);
                if (assignment.NextAction == DroneActionKindEnum.DemolishBuilding &&
                    !DroneSchedulingUtility.IsTerminal(assignment.State) && invalidCrews.Contains(assignment.Task))
                {
                    review.Invalidations.Add(new DroneTaskInvalidationDecisionElement
                    {
                        Kind = DroneTaskInvalidationDecisionKindEnum.CancelAssignment,
                        Target = entity, AssignmentRevision = assignment.Revision
                    });
                }
            }
        }
        return hasRetargetingAssignments;
    }

    private struct IdleWorker
    {
        public Entity Worker;
        public DroneWorkerObservation Observation;
        public Entity Network;
    }

    private void BuildNewCandidates(in CandidateSearch search, NativeArray<Entity> workers,
        NativeArray<Entity> tasks, NativeArray<TaskReadSnapshot> taskReads, Entity config,
        DynamicBuffer<DroneTransportPendingReservationElement> pendingTransport, in AssignmentReview review,
        ref DroneTaskRequestDecisionUtility.CancellationReadContext cancellations)
    {
        var manager = search.Manager;
        using var tasksByNetwork = new TaskCandidatesByNetwork<int>(Allocator.Temp);
        using var candidateReads = new TaskCandidateReads(manager, search.Registry);
        using var returningTransport = new NativeHashMap<Entity, long>(16, Allocator.Temp);
        bool collectedTransportReturns = false;
        using var pickupDestinations = new NativeList<PickupDestination>(Allocator.Temp);
        foreach (Entity worker in workers)
        {
            if (review.BusyWorkers.Contains(worker) ||
                !DroneSchedulingUtility.TryReadIdleWorker(manager, worker, search.CarryingCapacity, out var observation))
            {
                continue;
            }
            Entity network = DroneTaskNetworkUtility.FindWorkerNetwork(search.Networks, observation.Position);
            if (network == Entity.Null) continue;
            if (!tasksByNetwork.HasSearchedNetwork)
            {
                DroneTaskNetworkUtility.CollectNetworkBoundsIfNeeded(search.Networks, search.NetworkBounds);
                search.CollectEligibleTasks(tasks, taskReads, ref cancellations, tasksByNetwork);
            }

            var idle = new IdleWorker { Worker = worker, Observation = observation, Network = network };
            foreach (int t in tasksByNetwork.GetTasks(network, search.NetworkBounds))
            {
                var task = taskReads[t].Task;
                if (task.DemolitionRoot != Entity.Null && cancellations.IsPlanned(task.DemolitionRoot)) continue;
                if (task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition)
                {
                    AddDemolitionCandidates(search, idle, tasks[t], task, config);
                    continue;
                }

                int limit = 1;
                if (DroneSchedulingUtility.IsTransportKind(task.Kind))
                {
                    bool import = task.Kind == DroneLogisticsTaskKindEnum.StorageImport;
                    int available = import ? candidateReads.GetDestinationSpace(task, task.Target, 1)
                        : candidateReads.GetSourceQuantity(task, task.Target);
                    if (available <= 0) continue;

                    if (!collectedTransportReturns)
                    {
                        using var transportReservations = _transportReservations.ToEntityArray(Allocator.Temp);
                        DroneTransportReservationUtility.CollectReturningQuantities(manager, transportReservations,
                            pendingTransport, review.Invalidations, returningTransport);
                        collectedTransportReturns = true;
                    }
                    // 이번 Reservation에서 반환할 양까지 반영한다. 남은 수요가 있을 때만 경로를 요청한다.
                    limit = math.min(search.CarryingCapacity,
                        candidateReads.GetProjectedRemaining(tasks[t], returningTransport.AsReadOnly()));
                }
                else if (task.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply)
                {
                    limit = math.min(search.CarryingCapacity, search.RemainingSupply(task.Target, task.ItemType));
                }
                else if (review.ClaimedRecoveryItems.Contains(task.Target))
                {
                    continue;
                }
                if (limit <= 0) continue;
                AddPickupCandidates(search, idle, tasks[t], task, limit, candidateReads, pickupDestinations);
            }
        }
    }

    private void AddDemolitionCandidates(in CandidateSearch search, in IdleWorker idle, Entity root,
        in DroneLogisticsTask task, Entity config)
    {
        var manager = search.Manager;
        if (!manager.HasComponent<DroneDemolitionProgress>(root)) return;
        var progress = manager.GetComponentData<DroneDemolitionProgress>(root);
        if (progress.AwaitingSpace || progress.RequiredWorkers <= 0 || progress.AssignedWorkers != 0) return;

        using var costs = DroneDemolitionUtility.ReadRefunds(manager, root, task, config);
        if (costs.IsEmpty)
        {
            // 환급품이 없으면 수집할 출발지를 비워 철거 대상까지 직행한다.
            var key = new RouteRequestKey(idle.Worker, source: Entity.Null, destination: task.Target);
            Entity direct = FindOrRequestRoute(search, key, idle.Observation);
            if (direct != Entity.Null &&
                DroneSchedulingUtility.TryReadRoute(manager, direct, search.CarryingCapacity, out var result) &&
                result.Status == DroneRouteEvaluationStatusEnum.Reachable)
            {
                search.Candidates.Add(new DroneTaskCandidateDecisionElement
                {
                    Worker = idle.Worker, Task = root, Destination = task.Target, RouteRequest = direct,
                    WorkerObservationRevision = idle.Observation.Revision, Quantity = 1
                });
            }
            return;
        }

        // Reservation에서 철거 인원 전원의 슬롯을 함께 확보하도록 도달 가능한 창고와 품목 조합을 모두 남긴다.
        foreach (Entity store in search.GetTaskStorages(idle.Network, task, out _))
        {
            if (store == task.Target) continue;
            foreach (var cost in costs)
            {
                int quantity = DroneSchedulingUtility.CountStorageSpace(manager, store, cost.ItemType,
                    search.Registry, math.min(search.CarryingCapacity, cost.Quantity), generalOnly: true);
                if (quantity == 0) continue;
                var key = new RouteRequestKey(idle.Worker, task.Target, store, demolitionRoot: root);
                Entity route = FindOrRequestRoute(search, key, idle.Observation);
                if (route == Entity.Null ||
                    !DroneSchedulingUtility.TryReadRoute(manager, route, search.CarryingCapacity, out var result) ||
                    result.Status != DroneRouteEvaluationStatusEnum.Reachable) continue;
                search.Candidates.Add(new DroneTaskCandidateDecisionElement
                {
                    Worker = idle.Worker, Task = root, Source = task.Target, Destination = store,
                    ItemType = cost.ItemType, Quantity = quantity, RouteRequest = route,
                    WorkerObservationRevision = idle.Observation.Revision
                });
            }
        }
    }

    private void AddPickupCandidates(in CandidateSearch search, in IdleWorker idle, Entity taskEntity,
        in DroneLogisticsTask task, int limit, in TaskCandidateReads reads, NativeList<PickupDestination> destinations)
    {
        bool supply = task.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply;
        bool transport = DroneSchedulingUtility.IsTransportKind(task.Kind);
        bool sourceIsStorage = supply || task.Kind == DroneLogisticsTaskKindEnum.StorageImport;
        if (!TrySelectPickupRoutes(search, idle, task, transport, sourceIsStorage, reads, destinations)) return;

        foreach (var option in destinations)
        {
            Entity source = sourceIsStorage ? option.Storage : task.Target;
            Entity destination = sourceIsStorage ? task.Target : option.Storage;
            int quantity = limit;
            if (supply)
            {
                quantity = math.min(limit, DroneSchedulingUtility.CountInventory(search.Manager, source, task.ItemType));
            }
            else if (transport)
            {
                quantity = math.min(limit, reads.GetSourceQuantity(task, source));
                quantity = reads.GetDestinationSpace(task, destination, quantity);
            }
            if (quantity <= 0) continue;
            var candidate = new DroneTaskCandidateDecisionElement
            {
                Worker = idle.Worker, Task = taskEntity, Source = source, Destination = destination,
                SourceArea = transport ? DroneTransportEndpointUtility.SourceArea(task) : default,
                DestinationArea = transport ? DroneTransportEndpointUtility.DestinationArea(task) : default,
                RouteRequest = option.Route, ItemType = task.ItemType,
                WorkerObservationRevision = idle.Observation.Revision, Quantity = quantity
            };
            if (transport)
            {
                search.TransportPlans.Add(new DroneTransportPlanDecisionElement
                {
                    Candidate = candidate, OutsideWorkerNetwork = option.OutsideWorkerNetwork
                });
            }
            else
            {
                search.Candidates.Add(candidate);
            }
        }
    }

    private bool TrySelectPickupRoutes(in CandidateSearch search, in IdleWorker idle, in DroneLogisticsTask task,
        bool transport, bool sourceIsStorage, in TaskCandidateReads reads, NativeList<PickupDestination> destinations)
    {
        var manager = search.Manager;
        bool waitingForRoutes = false;
        destinations.Clear();
        var nearest = new PickupDestination();
        float bestDistance = float.MaxValue;
        // 공급은 재고가 있는 공급원을, 회수는 보관 가능한 목적지를 비교한다.
        // 빈 드론의 ViaSource 결과는 드론→공급원/월드 실물→목적지의 전체 실제 이동거리다.
        var networkStorages = search.GetTaskStorages(idle.Network, task, out int localCount);
        bool hasLocalWarehouse = false;
        for (int s = 0; s < networkStorages.Length; s++)
        {
            // 현지 일반 창고는 정거장 전용 경로 재검사가 없다. 이미 갈 수 있으면 다른 망의 평가는 생략한다.
            if (s == localCount && hasLocalWarehouse) break;
            Entity storage = networkStorages[s];
            if (storage == task.Target)
            {
                continue;
            }
            if (transport)
            {
                int available = sourceIsStorage
                    ? reads.GetSourceQuantity(task, storage)
                    : reads.GetDestinationSpace(task, storage, 1);
                if (available <= 0)
                {
                    continue;
                }
            }
            else if (sourceIsStorage)
            {
                if (DroneSchedulingUtility.CountInventory(manager, storage, task.ItemType) <= 0)
                {
                    continue;
                }
            }
            else if (!reads.HasRecoverySpace(storage, task.ItemType))
            {
                continue;
            }

            Entity source = sourceIsStorage ? storage : task.Target;
            Entity destination = sourceIsStorage ? task.Target : storage;
            var key = new RouteRequestKey(idle.Worker, source, destination, demolitionRoot: task.DemolitionRoot);
            Entity route = FindOrRequestRoute(search, key, idle.Observation);
            // 기존 경로의 자격과 revision은 인덱스 생성 때 확인했다.
            // 이번에 생성 요청만 기록한 경로와 아직 평가되지 않은 경로는 후보로 쓰지 않는다.
            if (route == Entity.Null || !manager.HasComponent<DroneRouteEvaluationResult>(route))
            {
                waitingForRoutes = true;
                continue;
            }
            var routeResult = DroneSchedulingUtility.ReadCurrentRouteResult(manager, route);
            if (routeResult.Status == DroneRouteEvaluationStatusEnum.None)
            {
                waitingForRoutes = true;
                continue;
            }
            if (routeResult.Status != DroneRouteEvaluationStatusEnum.Reachable) continue;
            float distance = routeResult.TotalDistance;
            var option = new PickupDestination { Storage = storage, Route = route, OutsideWorkerNetwork = s >= localCount };
            if (task.DemolitionRoot != Entity.Null)
            {
                // 정거장 목적지는 Reservation에서 임시 슬롯 확보와 경로 재검사를 거치므로 대안도 남긴다.
                destinations.Add(option);
                if (s < localCount && !manager.HasComponent<DroneStation>(storage)) hasLocalWarehouse = true;
            }
            else if (nearest.Storage == Entity.Null || distance < bestDistance ||
                (distance == bestDistance && DroneSchedulingUtility.ComparePlacement(manager, storage, nearest.Storage) < 0))
            {
                nearest = option;
                bestDistance = distance;
            }
        }

        // 정거장 반출은 새 경로를 기다리는 동안에도 이미 도달 가능한 곳을 사용한다.
        if (waitingForRoutes && (destinations.IsEmpty || !DroneStationRelocationUtility.IsStationRecovery(manager, task)))
            return false;
        if (nearest.Storage != Entity.Null) destinations.Add(nearest);
        return !destinations.IsEmpty;
    }

    // 재배정과 신규 배정이 한 번의 Decision에서만 공유한다. 임시 망/창고/경로 인덱스의 수명은 OnUpdate가 관리한다.
    // 후보와 경로 결정은 공유 버퍼 핸들을 통해 추가한다. 공개 대기 중인 예약은 읽기만 한다.
    private ref struct CandidateSearch
    {
        public EntityManager Manager;
        public Entity Registry;
        public int CarryingCapacity;
        public NativeArray<DroneStationNetworkDecision> Networks;
        public NativeArray<Entity> Assignments;
        public NativeArray<Entity> Sites;
        public DynamicBuffer<DroneTaskPendingPublicationElement> PendingPublications;
        public NativeParallelMultiHashMap<Entity, DroneStationActivityBounds> NetworkBounds;
        public StorageCandidatesByNetwork Storages;
        public NativeHashMap<RouteRequestKey, Entity> RoutesByKey;
        public NativeHashSet<Entity> UsedRoutes;

        public DynamicBuffer<DroneRouteDecisionElement> RouteDecisions;
        public DynamicBuffer<DroneTaskCandidateDecisionElement> Candidates;
        public DynamicBuffer<DroneTransportPlanDecisionElement> TransportPlans;

        public readonly NativeArray<Entity> GetStorages(Entity network) =>
            Storages.GetStorages(network, NetworkBounds.AsReadOnly());

        public readonly NativeArray<Entity> GetTaskStorages(Entity network, in DroneLogisticsTask task, out int localCount) =>
            Storages.GetTaskStorages(network, task, Networks, NetworkBounds.AsReadOnly(), out localCount);

        public readonly void CollectEligibleTasks(NativeArray<Entity> tasks, NativeArray<TaskReadSnapshot> taskReads,
            ref DroneTaskRequestDecisionUtility.CancellationReadContext cancellations, in TaskCandidatesByNetwork<int> tasksByNetwork)
        {
            for (int i = 0; i < tasks.Length; i++)
            {
                if (cancellations.IsPlanned(tasks[i])) continue;
                var task = ReadTask(Manager, tasks, taskReads, i);
                if (!DroneSchedulingUtility.IsTaskValid(Manager, task, Sites)) continue;
                tasksByNetwork.Add(Manager, task, i);
            }
        }

        public readonly int RemainingSupply(Entity site, ItemIndex type) =>
            DroneSchedulingUtility.ProjectedRemaining(Manager, site, type, Assignments, Sites, PendingPublications);
    }

    private struct PickupDestination
    {
        public bool OutsideWorkerNetwork;
        public Entity Storage;
        public Entity Route;
    }

    // 이번 Decision의 출고/입고 원본과 무효화 의도는 신규 후보 순회 중에 바뀌지 않는다.
    // 선택 이후 수량 경합과 실제 확보는 Reservation이 처리한다.
    private readonly struct TaskCandidateReads : IDisposable
    {
        private readonly EntityManager _manager;
        private readonly Entity _registry;
        private readonly NativeHashMap<TransportEndpointReadKey, int> _sourceQuantities;
        private readonly NativeHashMap<TransportEndpointReadKey, int> _destinationSpaces;
        private readonly NativeHashMap<Entity, int> _remainingQuantities;
        private readonly NativeHashMap<int3, bool> _recoverySpaces;

        public TaskCandidateReads(EntityManager manager, Entity registry)
        {
            _manager = manager;
            _registry = registry;
            _sourceQuantities = new NativeHashMap<TransportEndpointReadKey, int>(16, Allocator.Temp);
            _destinationSpaces = new NativeHashMap<TransportEndpointReadKey, int>(16, Allocator.Temp);
            _remainingQuantities = new NativeHashMap<Entity, int>(16, Allocator.Temp);
            _recoverySpaces = new NativeHashMap<int3, bool>(16, Allocator.Temp);
        }

        public bool HasRecoverySpace(Entity storage, ItemIndex type)
        {
            var key = new int3(storage.Index, storage.Version, (int)type);
            if (!_recoverySpaces.TryGetValue(key, out bool hasSpace))
            {
                hasSpace = DroneSchedulingUtility.HasStorageSpace(_manager, storage, type, _registry);
                _recoverySpaces.Add(key, hasSpace);
            }
            return hasSpace;
        }

        public int GetSourceQuantity(in DroneLogisticsTask task, Entity source)
        {
            var area = DroneTransportEndpointUtility.SourceArea(task);
            var key = new TransportEndpointReadKey(source, task.ItemType, area, task.Purpose, 0);
            if (!_sourceQuantities.TryGetValue(key, out int quantity))
            {
                quantity = DroneTransportEndpointUtility.SourceQuantity(_manager, task, source);
                _sourceQuantities.Add(key, quantity);
            }
            return quantity;
        }

        public int GetDestinationSpace(in DroneLogisticsTask task, Entity destination, int wanted)
        {
            var area = DroneTransportEndpointUtility.DestinationArea(task);
            var key = new TransportEndpointReadKey(destination, task.ItemType, area, task.Purpose, wanted);
            if (!_destinationSpaces.TryGetValue(key, out int space))
            {
                space = DroneTransportEndpointUtility.DestinationSpace(_manager, task, destination, _registry, wanted);
                _destinationSpaces.Add(key, space);
            }
            return space;
        }

        public int GetProjectedRemaining(Entity task, NativeHashMap<Entity, long>.ReadOnly returningQuantities)
        {
            if (!_remainingQuantities.TryGetValue(task, out int remaining))
            {
                returningQuantities.TryGetValue(task, out long returning);
                remaining = DroneTransportReservationUtility.ProjectedRemaining(
                    _manager.GetComponentData<DroneTransportRequirement>(task),
                    _manager.GetComponentData<DroneTransportProgress>(task), returning);
                _remainingQuantities.Add(task, remaining);
            }
            return remaining;
        }

        public void Dispose()
        {
            _recoverySpaces.Dispose();
            _remainingQuantities.Dispose();
            _destinationSpaces.Dispose();
            _sourceQuantities.Dispose();
        }
    }

    private readonly struct TransportEndpointReadKey : IEquatable<TransportEndpointReadKey>
    {
        private readonly Entity _owner;
        private readonly ItemIndex _itemType;
        private readonly DroneTransportAreaEnum _area;
        private readonly DroneTransportPurposeEnum _purpose;
        private readonly int _wanted;

        public TransportEndpointReadKey(Entity owner, ItemIndex itemType, DroneTransportAreaEnum area,
            DroneTransportPurposeEnum purpose, int wanted)
        {
            _owner = owner;
            _itemType = itemType;
            _area = area;
            _purpose = purpose;
            _wanted = wanted;
        }

        public bool Equals(TransportEndpointReadKey other) =>
            _owner == other._owner && _itemType == other._itemType && _area == other._area &&
            _purpose == other._purpose && _wanted == other._wanted;

        public override int GetHashCode() => HashCode.Combine(_owner, _itemType, _area, _purpose, _wanted);
    }

    private static void IndexCurrentRoutes(EntityManager manager, NativeArray<Entity> routes,
        NativeHashMap<RouteRequestKey, Entity> routesByKey, int workerCount, int carryingCapacity)
    {
        // 현재 요청과 존재하는 결과를 검증한다. 미평가 요청은 유지하고, 같은 키는 쿼리의 첫 유효 요청을 사용한다.
        // 인덱스 구성 동안 유휴 수행자의 자격/관측과 일반 경로 대상의 원본이 유지되므로 조회를 공유한다.
        int initialCapacity = math.max(1, math.min(workerCount, routes.Length));
        using var idleWorkerObservations = routes.Length > 1
            ? new NativeHashMap<Entity, DroneWorkerObservation>(initialCapacity, Allocator.Temp)
            : default;
        using var endpoints = routes.Length > 1
            ? new NativeHashMap<Entity, DroneSchedulingUtility.RouteEndpoint>(initialCapacity, Allocator.Temp)
            : default;
        for (int i = 0; i < routes.Length; i++)
        {
            Entity route = routes[i];
            var request = manager.GetComponentData<DroneRouteEvaluationRequest>(route);
            if (DroneSchedulingUtility.IsRouteInvalid(manager, route, request, carryingCapacity, idleWorkerObservations, endpoints))
            {
                continue;
            }
            var key = new RouteRequestKey(request.Worker, request.Source, request.Destination, request.Assignment,
                request.AssignmentRevision, request.IsDropPositionSearch, request.DemolitionRoot);
            routesByKey.TryAdd(key, route);
        }
    }

    private readonly struct RouteRequestKey : IEquatable<RouteRequestKey>
    {
        public readonly Entity Worker;
        public readonly Entity Source;
        public readonly Entity Destination;
        public readonly Entity Assignment;
        public readonly uint AssignmentRevision;
        public readonly bool IsDropPositionSearch;
        public readonly Entity DemolitionRoot;

        public RouteRequestKey(Entity worker, Entity source, Entity destination, Entity assignment = default,
            uint assignmentRevision = 0, bool isDropPositionSearch = false, Entity demolitionRoot = default)
        {
            Worker = worker;
            Source = source;
            Destination = destination;
            Assignment = assignment;
            AssignmentRevision = assignmentRevision;
            IsDropPositionSearch = isDropPositionSearch;
            DemolitionRoot = demolitionRoot;
        }

        // 기존 배정은 현재 위치에서 직행한다. 신규 배정은 수집할 출발지가 있으면 그곳을 경유한다.
        public DroneRouteKindEnum Kind => Assignment != Entity.Null ? DroneRouteKindEnum.Direct :
            Source == Entity.Null ? DroneRouteKindEnum.DirectToBuilding : DroneRouteKindEnum.ViaSource;

        public bool Equals(RouteRequestKey other) =>
            Worker == other.Worker && Source == other.Source && Destination == other.Destination &&
            Assignment == other.Assignment && AssignmentRevision == other.AssignmentRevision &&
            IsDropPositionSearch == other.IsDropPositionSearch && DemolitionRoot == other.DemolitionRoot;

        public override int GetHashCode() =>
            HashCode.Combine(Worker, Source, Destination, Assignment, AssignmentRevision, IsDropPositionSearch, DemolitionRoot);
    }

    private Entity FindOrRequestRoute(in CandidateSearch search, in RouteRequestKey key,
        in DroneWorkerObservation observation)
    {
        // Null 값은 이번 판단에서 생성 의도만 작성한 요청이다. EndSimulation 공개 전에는 사용하지 않는다.
        if (search.RoutesByKey.TryGetValue(key, out Entity route))
        {
            if (route != Entity.Null)
            {
                search.UsedRoutes.Add(route);
            }
            return route;
        }

        _evaluationRevision++;
        if (_evaluationRevision == 0) _evaluationRevision++;
        var next = new DroneRouteEvaluationRequest
        {
            Worker = key.Worker,
            Assignment = key.Assignment,
            AssignmentRevision = key.AssignmentRevision,
            EvaluationRevision = _evaluationRevision,
            WorkerObservationRevision = observation.Revision,
            Kind = key.Kind,
            IsDropPositionSearch = key.IsDropPositionSearch,
            DemolitionRoot = key.DemolitionRoot,
            OriginPosition = observation.Position,
            Source = key.Source,
            SourcePosition = key.Source == Entity.Null ? int2.zero : search.Manager.GetComponentData<GridPosition>(key.Source).Value,
            Destination = key.Destination,
            DestinationPosition = key.Destination == Entity.Null ? int2.zero : search.Manager.GetComponentData<GridPosition>(key.Destination).Value
        };
        search.RoutesByKey.Add(key, Entity.Null);
        search.RouteDecisions.Add(new DroneRouteDecisionElement { Kind = DroneRouteDecisionKindEnum.Create, Request = next });
        return Entity.Null;
    }

    private enum CargoDestinationSelectionEnum : byte
    {
        NoDestination,
        Waiting,
        Selected
    }

    private void BuildRetargetCandidates(in CandidateSearch search, NativeArray<Entity> tasks,
        NativeArray<TaskReadSnapshot> taskReads,
        ref DroneTaskRequestDecisionUtility.CancellationReadContext cancellations)
    {
        var manager = search.Manager;
        // 공급원에서 가져온 적재품은 필요한 현장→보관처 순서로 찾는다.
        // 월드 회수품은 보관처만 찾으며, 보관되기 전에는 건설 현장에 직접 공급하지 않는다.
        for (int i = 0; i < search.Assignments.Length; i++)
        {
            Entity entity = search.Assignments[i];
            if (!DroneSchedulingUtility.IsRetargetingWorker(manager, entity, out var assignment, out int cargo, includeDocked: true)) continue;
            if (cancellations.IsPlanned(assignment.Task)) continue;
            var observation = manager.GetComponentData<DroneWorkerObservation>(assignment.Worker);
            Entity network = DroneTaskNetworkUtility.FindWorkerNetwork(search.Networks, observation.Position);
            var origin = manager.GetComponentData<DroneCargoState>(assignment.Worker).Origin;
            var recovery = origin == DroneCargoOriginEnum.DemolitionRecovery && manager.HasComponent<DroneLogisticsTask>(assignment.Task)
                ? manager.GetComponentData<DroneLogisticsTask>(assignment.Task) : default;
            bool stationRecovery = DroneStationRelocationUtility.IsStationRecovery(manager, recovery) ||
                DroneStationRelocationUtility.IsStationDemolition(manager, recovery);
            if (network == Entity.Null && !stationRecovery)
            {
                continue;
            }
            var selection = CargoDestinationSelectionEnum.NoDestination;
            Entity destination = Entity.Null;
            Entity route = Entity.Null;
            Entity task = assignment.Task;
            var action = DroneActionKindEnum.DropCargo;
            int2 dropPosition = int2.zero;
            // 이미 운반 중인 실물은 공통 적재량 변경으로 줄이지 않는다. 목적지 필요량만 상한으로 삼는다.
            int quantity = cargo;
            if (origin == DroneCargoOriginEnum.Supply)
            {
                selection = FindCargoDestination(search, network, entity, assignment, observation, search.Sites,
                    supply: true, stationRecovery: false, out destination, out route);
                if (selection == CargoDestinationSelectionEnum.Waiting) continue;
                if (selection == CargoDestinationSelectionEnum.Selected)
                {
                    task = FindSupplyTask(manager, tasks, taskReads, destination, assignment.ItemType, ref cancellations);
                    // 새 현장의 작업은 EndSimulation에 게시될 수 있다. 게시 전에는 보관으로 우회하지 않는다.
                    if (task == Entity.Null) continue;
                    action = DroneActionKindEnum.SupplyConstructionSite;
                    quantity = math.min(cargo, search.RemainingSupply(destination, assignment.ItemType));
                }
            }
            if (selection == CargoDestinationSelectionEnum.NoDestination)
            {
                DroneTaskNetworkUtility.CollectNetworkBoundsIfNeeded(search.Networks, search.NetworkBounds);
                var networkStorages = search.GetStorages(network);
                selection = FindCargoDestination(search, network, entity, assignment, observation, networkStorages,
                    supply: false, stationRecovery, out destination, out route);
                // 정거장 철거 화물은 현지에 확정된 경로가 없으면 다른 망에서 이미 평가한 경로도 비교한다.
                if (stationRecovery && selection != CargoDestinationSelectionEnum.Selected)
                {
                    var alternatives = search.Storages.GetNetworkUnion(search.Networks, search.NetworkBounds.AsReadOnly());
                    // 취소로 다시 열린 원본도 수납 가능하다. 철거 중인 원본은 AvailableTransportSpace에서 계속 막는다.
                    selection = FindCargoDestination(search, network, entity, assignment, observation, alternatives,
                        supply: false, stationRecovery, out destination, out route);
                }
                if (selection == CargoDestinationSelectionEnum.Waiting) continue;
                if (selection == CargoDestinationSelectionEnum.Selected) action = DroneActionKindEnum.StoreCargo;
            }
            if (action == DroneActionKindEnum.DropCargo &&
                (origin == DroneCargoOriginEnum.DemolitionRecovery ||
                 !TrySelectDropPosition(search, network, entity, assignment, observation, out route, out dropPosition))) continue;
            if (quantity <= 0) continue;
            search.Candidates.Add(new DroneTaskCandidateDecisionElement
            {
                Worker = assignment.Worker,
                Assignment = entity,
                AssignmentRevision = assignment.Revision,
                NextAction = action,
                DropPosition = dropPosition,
                Task = task,
                Destination = destination,
                RouteRequest = route,
                ItemType = assignment.ItemType,
                WorkerObservationRevision = observation.Revision,
                Quantity = quantity
            });
        }
    }

    private bool TrySelectDropPosition(in CandidateSearch search, Entity network, Entity entity,
        in DroneTaskAssignment assignment, in DroneWorkerObservation observation, out Entity route, out int2 position)
    {
        var manager = search.Manager;
        route = Entity.Null;
        position = (int2)math.floor(observation.Position.xy);
        // 현재 셀이 현장 밖이면 그대로 방출 목표로 삼는다. 안쪽이면 외부 평가자에게 도달 가능한 외부 셀을 요청한다.
        // 선택 목표는 이동 결과가 아니며 실제 방출은 Lifecycle이 관측/요청 위치와 목표 일치를 다시 검사한다.
        if (ConstructionSiteWorldItemUtility.IsWorldPositionAllowed(manager, position)) return true;

        var key = new RouteRequestKey(assignment.Worker, Entity.Null, Entity.Null,
            entity, assignment.Revision, isDropPositionSearch: true);
        route = FindOrRequestRoute(search, key, observation);
        if (route == Entity.Null ||
            !DroneSchedulingUtility.TryReadRoute(manager, route, search.CarryingCapacity, out var result) ||
            result.Status != DroneRouteEvaluationStatusEnum.Reachable || !result.HasDropPosition)
        {
            return false;
        }
        // 현재 셀은 호출자의 네트워크 자격을 통과했다. 외부 평가 좌표도 같은 망 안이어야 한다.
        if (!DroneTaskNetworkUtility.IsCellInNetwork(search.Networks, network, result.DropPosition))
        {
            return false;
        }
        if (!ConstructionSiteWorldItemUtility.IsWorldPositionAllowed(manager, result.DropPosition)) return false;
        position = result.DropPosition;
        return true;
    }

    // 창고 후보는 호출자가 작업 자격에 맞는 망의 목록을 전달한다.
    private CargoDestinationSelectionEnum FindCargoDestination(in CandidateSearch search, Entity network, Entity entity,
        in DroneTaskAssignment assignment, in DroneWorkerObservation observation, NativeArray<Entity> destinations,
        bool supply, bool stationRecovery, out Entity bestDestination, out Entity bestRoute)
    {
        var manager = search.Manager;
        bestDestination = Entity.Null;
        bestRoute = Entity.Null;
        float bestDistance = float.MaxValue;
        bool bestNeedsDockAtOrigin = false;
        bool demolitionCargo = !supply && manager.GetComponentData<DroneCargoState>(assignment.Worker).Origin ==
            DroneCargoOriginEnum.DemolitionRecovery;
        bool evaluationPending = false;
        var selection = CargoDestinationSelectionEnum.NoDestination;
        // 적재품은 공급원을 다시 거치지 않는 Direct 경로를 비교한다.
        // 일반 운송은 모든 평가를 기다린다. 정거장 철거는 창고 필터가 계속 바뀌어도 완료된 경로로 납품한다.
        for (int i = 0; i < destinations.Length; i++)
        {
            Entity destination = destinations[i];
            if (supply)
            {
                if (!DroneTaskNetworkUtility.IsTargetInNetwork(manager, search.Networks, network, destination))
                {
                    continue;
                }
                if (!DroneSchedulingUtility.IsSite(manager, destination)) continue;
                if (DroneTaskRequestDecisionUtility.IsBlocked(manager, _candidates,
                    DroneTaskGenerationKey.From(DroneLogisticsTaskKindEnum.ConstructionSupply, destination, assignment.ItemType)))
                {
                    continue;
                }
                if (search.RemainingSupply(destination, assignment.ItemType) <= 0) continue;
            }
            else if (demolitionCargo)
            {
                if (DroneDemolitionStorageUtility.AvailableTransportSpace(manager, destination, assignment.ItemType, search.Registry, 1) == 0)
                    continue;
            }
            else if (!DroneSchedulingUtility.HasStorageSpace(manager, destination, assignment.ItemType, search.Registry))
            {
                continue;
            }
            var key = new RouteRequestKey(assignment.Worker, Entity.Null, destination, entity, assignment.Revision);
            Entity route = FindOrRequestRoute(search, key, observation);
            if (route == Entity.Null ||
                !DroneSchedulingUtility.TryReadRoute(manager, route, search.CarryingCapacity, out var routeResult, out bool needsDockAtOrigin))
            {
                evaluationPending = true;
                continue;
            }
            if (routeResult.Status != DroneRouteEvaluationStatusEnum.Reachable)
            {
                if (bestDestination == Entity.Null && routeResult.Status == DroneRouteEvaluationStatusEnum.WaitingForEnergy)
                    selection = CargoDestinationSelectionEnum.Waiting;
                continue;
            }
            float distance = routeResult.TotalDistance;
            // 같은 종류 안에서 바로 이동할 경로를 먼저 고른다. 모두 정박이 필요하면 거리·설치 순서로 고른다.
            bool preferred = bestDestination == Entity.Null || (bestNeedsDockAtOrigin && !needsDockAtOrigin);
            if (!preferred && needsDockAtOrigin == bestNeedsDockAtOrigin)
            {
                preferred = distance < bestDistance ||
                    (distance == bestDistance && DroneSchedulingUtility.ComparePlacement(manager, destination, bestDestination) < 0);
            }
            if (preferred)
            {
                bestNeedsDockAtOrigin = needsDockAtOrigin;
                bestDestination = destination;
                bestRoute = route;
                bestDistance = distance;
                selection = CargoDestinationSelectionEnum.Selected;
            }
        }
        if (evaluationPending && (!stationRecovery || bestDestination == Entity.Null)) return CargoDestinationSelectionEnum.Waiting;
        return selection;
    }

    // 같은 Decision 호출의 작업 원본만 재사용하고 취소 후보는 각 이용 시점에 확인한다.
    private struct TaskReadSnapshot
    {
        public bool HasRead;
        public DroneLogisticsTask Task;
    }

    private static DroneLogisticsTask ReadTask(EntityManager manager, NativeArray<Entity> tasks,
        NativeArray<TaskReadSnapshot> reads, int index)
    {
        var snapshot = reads[index];
        if (!snapshot.HasRead)
        {
            snapshot.Task = manager.GetComponentData<DroneLogisticsTask>(tasks[index]);
            snapshot.HasRead = true;
            reads[index] = snapshot;
        }
        return snapshot.Task;
    }

    private Entity FindSupplyTask(EntityManager manager, NativeArray<Entity> tasks, NativeArray<TaskReadSnapshot> taskReads,
        Entity site, ItemIndex type, ref DroneTaskRequestDecisionUtility.CancellationReadContext cancellations)
    {
        for (int i = 0; i < tasks.Length; i++)
        {
            if (cancellations.IsPlanned(tasks[i]))
            {
                continue;
            }
            var task = ReadTask(manager, tasks, taskReads, i);
            if (task.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply && task.State == DroneLogisticsTaskStateEnum.Open &&
                task.Target == site && task.ItemType == type) return tasks[i];
        }
        return Entity.Null;
    }

    private void BuildCreationDecisions(ref SystemState state, NativeArray<Entity> taskEntities,
        NativeArray<TaskReadSnapshot> taskReads, ref DroneTaskRequestDecisionUtility.CancellationReadContext cancellations)
    {
        var manager = state.EntityManager;
        var decisions = manager.GetBuffer<DroneTaskCreationDecisionElement>(_candidates);
        decisions.Clear();
        using var tasks = new NativeList<DroneLogisticsTask>(Allocator.Temp);
        for (int i = 0; i < taskEntities.Length; i++)
        {
            if (!cancellations.IsPlanned(taskEntities[i]))
            {
                tasks.Add(ReadTask(manager, taskEntities, taskReads, i));
            }
        }
        BuildSupplyCreationDecisions(manager, tasks.AsArray(), decisions);
        BuildRecoveryCreationDecisions(ref state, tasks.AsArray(), decisions);
        BuildResearchRecoveryCreationDecisions(manager, tasks.AsArray(), decisions);
        BuildDemolitionRecoveryCreationDecisions(manager, taskEntities, tasks.AsArray(), decisions, ref cancellations);
    }

    private static void CountDemolitionCrewAssignment(NativeHashMap<Entity, (int Assigned, int Arrived)> crewCounts,
        in DroneTaskAssignment assignment)
    {
        crewCounts.TryGetValue(assignment.Task, out var crew);
        crew.Assigned++;
        if (assignment.State == DroneTaskAssignmentStateEnum.AwaitingDelivery) crew.Arrived++;
        crewCounts[assignment.Task] = crew;
    }

    // 진행 표시는 현재 재고와 정지한 벨트 실물만 센다. 실제 차감은 인계가 성공할 때 수행한다.
    private int CountPrecollectionStock(EntityManager manager, Entity target)
    {
        int count = DroneDemolitionUtility.CountInventory(manager, target);
        if (!manager.HasComponent<BeltComponent>(target)) return count;
        using var items = _creationItems.ToEntityArray(Allocator.Temp);
        foreach (Entity item in items)
            if (DroneDemolitionUtility.IsStoppedBeltItem(manager, target, item)) count++;
        return count;
    }

    private void UpdateDemolitionProgress(EntityManager manager, NativeArray<Entity> tasks,
        NativeHashMap<Entity, (int Assigned, int Arrived)>.ReadOnly demolitionCrewCounts,
        NativeArray<DroneStationNetworkDecision> networks, in StorageCandidatesByNetwork storages,
        NativeParallelMultiHashMap<Entity, DroneStationActivityBounds> networkBounds, Entity config, Entity registry, int capacity)
    {
        foreach (Entity root in tasks)
        {
            if (!manager.HasComponent<DroneDemolitionProgress>(root) ||
                !DroneDemolitionUtility.TryGetDemolitionWork(manager, root, out var task)) continue;
            var progress = new DroneDemolitionProgress
            {
                AwaitingRelocation = !DroneDemolitionUtility.CanDrain(manager, task),
                RemainingStock = CountPrecollectionStock(manager, task.Target)
            };
            if (!progress.AwaitingRelocation && progress.RemainingStock == 0)
            {
                using var costs = DroneDemolitionUtility.ReadRefunds(manager, root, task, config);
                progress.RequiredWorkers = DroneDemolitionUtility.RequiredWorkers(costs, capacity);
                if (demolitionCrewCounts.TryGetValue(root, out var crew))
                {
                    progress.AssignedWorkers = crew.Assigned;
                    progress.ArrivedWorkers = crew.Arrived;
                }
                if (progress.AssignedWorkers == 0 && !costs.IsEmpty)
                {
                    using var destinations = DroneTaskNetworkUtility.ReadDemolitionDestinations(manager, task, networks, storages, networkBounds,
                        DroneStationRelocationUtility.IsStationDemolition(manager, task));
                    progress.AwaitingSpace = !DroneDemolitionStorageUtility.CanFitRefund(manager, registry,
                        destinations, costs, 0, costs[0].Quantity);
                }
            }
            else if (!progress.AwaitingRelocation)
            {
                using var destinations = DroneTaskNetworkUtility.ReadDemolitionDestinations(manager, task, networks, storages, networkBounds,
                    DroneStationRelocationUtility.IsStationDemolition(manager, task));
                foreach (Entity entity in tasks)
                {
                    var child = manager.GetComponentData<DroneLogisticsTask>(entity);
                    if (child.DemolitionRoot != root || child.State != DroneLogisticsTaskStateEnum.Open ||
                        (child.Kind == DroneLogisticsTaskKindEnum.StorageExport &&
                         DroneTransportEndpointUtility.SourceQuantity(manager, child, child.Target) <= 0)) continue;
                    bool hasSpace = false;
                    foreach (var storage in destinations)
                    {
                        if (DroneSchedulingUtility.CountStorageSpace(manager, storage.Key, child.ItemType, registry,
                            1, generalOnly: true) <= 0) continue;
                        hasSpace = true;
                        break;
                    }
                    progress.AwaitingSpace |= !hasSpace;
                }
            }
            manager.SetComponentData(root, progress);
        }
    }

    private void BuildDemolitionRecoveryCreationDecisions(EntityManager manager, NativeArray<Entity> taskEntities,
        NativeArray<DroneLogisticsTask> tasks, DynamicBuffer<DroneTaskCreationDecisionElement> decisions,
        ref DroneTaskRequestDecisionUtility.CancellationReadContext cancellations)
    {
        NativeArray<Entity> beltItems = default;
        try
        {
            foreach (Entity root in taskEntities)
            {
                if (!DroneDemolitionUtility.TryGetDemolitionWork(manager, root, out var task) ||
                    cancellations.IsPlanned(root) || !DroneDemolitionUtility.CanDrain(manager, task))
                    continue;

                Entity building = task.Target;
                if (manager.HasBuffer<StorageSlotElement>(building))
                {
                    var area = DroneDemolitionUtility.StorageArea(manager, building);
                    var slots = manager.GetBuffer<StorageSlotElement>(building, true);
                    AppendStorageDemolitionExports(manager, tasks, decisions, root, building, area, slots);
                    if (area == DroneTransportAreaEnum.GeneralStorage && manager.HasComponent<FuelStorageSlots>(building))
                        AppendStorageDemolitionExports(manager, tasks, decisions, root, building, DroneTransportAreaEnum.Input, slots);
                }

                if (manager.HasBuffer<ProductSlotElement>(building))
                {
                    using var quantities = new NativeHashMap<int, int>(8, Allocator.Temp);
                    foreach (var slot in manager.GetBuffer<ProductSlotElement>(building, true))
                        AddDemolitionQuantity(quantities, slot.ItemType, slot.Quantity);
                    AppendDemolitionExports(manager, tasks, decisions, root, building, DroneTransportAreaEnum.Product, quantities);
                }

                if (!manager.HasComponent<BeltComponent>(building))
                    continue;
                if (!beltItems.IsCreated)
                    beltItems = _creationItems.ToEntityArray(Allocator.Temp);
                foreach (Entity item in beltItems)
                {
                    if (!DroneDemolitionUtility.IsStoppedBeltItem(manager, building, item))
                        continue;
                    bool exists = false;
                    foreach (var active in tasks)
                        exists |= active.State == DroneLogisticsTaskStateEnum.Open && active.Target == item &&
                            active.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery;
                    if (!exists)
                        decisions.Add(new DroneTaskCreationDecisionElement
                        {
                            Kind = DroneLogisticsTaskKindEnum.WorldItemRecovery, Target = item,
                            ItemType = manager.GetComponentData<ItemIdentity>(item).Type,
                            Purpose = DroneTransportPurposeEnum.DemolitionRecovery,
                            RecoveryReason = DroneRecoveryReasonEnum.BuildingDemolition,
                            DemolitionRoot = root, Quantity = 1
                        });
                }
            }
        }
        finally
        {
            if (beltItems.IsCreated) beltItems.Dispose();
        }
    }

    private static void AppendStorageDemolitionExports(EntityManager manager, NativeArray<DroneLogisticsTask> tasks,
        DynamicBuffer<DroneTaskCreationDecisionElement> decisions, Entity root, Entity building,
        DroneTransportAreaEnum area, in DynamicBuffer<StorageSlotElement> slots)
    {
        DroneTransportEndpointUtility.ReadInventoryRange(manager, building, area, slots.Length, out int start, out int end);
        using var quantities = new NativeHashMap<int, int>(8, Allocator.Temp);
        for (int i = start; i < end; i++)
            AddDemolitionQuantity(quantities, slots[i].ItemType, slots[i].Quantity);
        AppendDemolitionExports(manager, tasks, decisions, root, building, area, quantities);
    }

    private static void AddDemolitionQuantity(NativeHashMap<int, int> quantities, ItemIndex type, int amount)
    {
        if (type == ItemIndex.None || amount <= 0)
            return;
        quantities.TryGetValue((int)type, out int previous);
        quantities[(int)type] = (int)math.min(int.MaxValue, (long)previous + amount);
    }

    private static void AppendDemolitionExports(EntityManager manager, NativeArray<DroneLogisticsTask> tasks,
        DynamicBuffer<DroneTaskCreationDecisionElement> decisions, Entity root, Entity building,
        DroneTransportAreaEnum area, NativeHashMap<int, int> quantities)
    {
        // 원본 건물과 철거 작업이 적재품 납품보다 먼저 사라질 수 있다.
        var reason = manager.HasComponent<PreparingStationDemolition>(building)
            ? DroneRecoveryReasonEnum.StationDemolition : DroneRecoveryReasonEnum.None;
        using var items = quantities.GetKeyArray(Allocator.Temp);
        foreach (var item in items)
        {
            bool exists = false;
            foreach (var task in tasks)
                exists |= task.State == DroneLogisticsTaskStateEnum.Open && task.DemolitionRoot == root &&
                    task.Area == area && (int)task.ItemType == item;
            if (!exists)
                decisions.Add(new DroneTaskCreationDecisionElement
                {
                    Kind = DroneLogisticsTaskKindEnum.StorageExport, Target = building, ItemType = (ItemIndex)item,
                    Area = area, Purpose = DroneTransportPurposeEnum.DemolitionRecovery,
                    DemolitionRoot = root, Quantity = quantities[item], RecoveryReason = reason
                });
        }
    }

    private void BuildResearchRecoveryCreationDecisions(EntityManager manager,
        NativeArray<DroneLogisticsTask> tasks, DynamicBuffer<DroneTaskCreationDecisionElement> decisions)
    {
        // Closed 작업도 배정 정리가 끝날 때까지 같은 목적의 새 root를 막는다.
        using var existingKeys = new NativeList<DroneTaskGenerationKey>(Allocator.Temp);
        foreach (var task in tasks)
        {
            if (task.Kind == DroneLogisticsTaskKindEnum.StorageExport &&
                task.Area == DroneTransportAreaEnum.Input && task.Purpose == DroneTransportPurposeEnum.ResearchRecovery)
            {
                existingKeys.Add(DroneTaskRequestDecisionUtility.Key(task));
            }
        }
        using var buildings = _creationResearch.ToEntityArray(Allocator.Temp);
        foreach (Entity building in buildings)
        {
            if (!ResearchRecoveryUtility.IsSource(manager, building))
            {
                continue;
            }
            using var types = new NativeHashSet<int>(8, Allocator.Temp);
            var sourceRead = new ResearchRecoveryUtility.ValidatedSourceReadContext(manager, building);
            foreach (var item in sourceRead.StoredItems)
            {
                if (!types.Add((int)item.ItemType))
                {
                    continue;
                }
                int quantity = sourceRead.Count(item.ItemType);
                var key = DroneTaskGenerationKey.From(DroneLogisticsTaskKindEnum.StorageExport, building, item.ItemType,
                    DroneTransportAreaEnum.Input, DroneTransportPurposeEnum.ResearchRecovery);
                if (quantity == 0 || DroneTaskRequestDecisionUtility.IsBlocked(manager, _candidates, key))
                {
                    continue;
                }
                if (DroneTaskRequestDecisionUtility.ContainsGenerationKey(existingKeys, key))
                {
                    continue;
                }
                decisions.Add(new DroneTaskCreationDecisionElement
                {
                    Kind = DroneLogisticsTaskKindEnum.StorageExport, Target = building,
                    ItemType = item.ItemType, Quantity = quantity,
                    Area = DroneTransportAreaEnum.Input, Purpose = DroneTransportPurposeEnum.ResearchRecovery
                });
                existingKeys.Add(key);
            }
        }
    }

    private void BuildSupplyCreationDecisions(EntityManager manager,
        NativeArray<DroneLogisticsTask> tasks, DynamicBuffer<DroneTaskCreationDecisionElement> decisions)
    {
        // Closed 작업도 연결 배정이 정리될 때까지 살아 있으므로 같은 품목의 새 root를 만들지 않는다.
        using var existingKeys = new NativeList<DroneTaskGenerationKey>(Allocator.Temp);
        for (int i = 0; i < tasks.Length; i++)
        {
            var task = tasks[i];
            if (task.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply)
            {
                existingKeys.Add(DroneTaskRequestDecisionUtility.Key(task));
            }
        }

        using var sites = _creationSites.ToEntityArray(Allocator.Temp);
        // 생성 의도부터 현장 PlacementStamp 순서로 기록한다. 품목마다 root 작업 하나를 두고 드론별 하위 배정을 만든다.
        SortCreationSitesByPlacement(manager, sites);
        for (int i = 0; i < sites.Length; i++)
        {
            Entity site = sites[i];
            if (!DroneSchedulingUtility.IsSite(manager, site))
            {
                continue;
            }

            var requirements = manager.GetBuffer<ConstructionMaterialRequirementElement>(site, true);
            for (int row = 0; row < requirements.Length; row++)
            {
                var requirement = requirements[row];
                if (requirement.ItemType == ItemIndex.None || requirement.IsSatisfied)
                {
                    continue;
                }

                var key = DroneTaskGenerationKey.From(DroneLogisticsTaskKindEnum.ConstructionSupply, site, requirement.ItemType);
                if (DroneTaskRequestDecisionUtility.ContainsGenerationKey(existingKeys, key))
                {
                    continue;
                }
                if (DroneTaskRequestDecisionUtility.IsBlocked(manager, _candidates, key))
                {
                    continue;
                }

                decisions.Add(new DroneTaskCreationDecisionElement
                {
                    Kind = DroneLogisticsTaskKindEnum.ConstructionSupply,
                    Target = site,
                    ItemType = requirement.ItemType,
                    RecoveryReason = DroneRecoveryReasonEnum.None
                });
                existingKeys.Add(key);
            }
        }
    }

    private void BuildRecoveryCreationDecisions(ref SystemState state,
        NativeArray<DroneLogisticsTask> tasks, DynamicBuffer<DroneTaskCreationDecisionElement> decisions)
    {
        var manager = state.EntityManager;
        // 이전에 방출된 실물과 현재 현장 footprint 안의 월드 실물만 회수 작업으로 만든다.
        // 취소 현장은 제외하고 방향을 한 번 적용하여 회수 필요 영역과 완공 차단 영역을 맞춘다.
        using var footprintSites = _creationFootprints.ToEntityArray(Allocator.Temp);
        using var footprints = new NativeList<ConstructionSiteWorldItemUtility.Footprint>(footprintSites.Length, Allocator.Temp);
        ConstructionSiteWorldItemUtility.CollectFootprints(manager, footprintSites, footprints);
        if (footprints.IsEmpty && _creationPendingRecoveryItems.IsEmptyIgnoreFilter)
        {
            return;
        }

        using var claimedItems = new NativeHashSet<Entity>(16, Allocator.Temp);
        for (int i = 0; i < tasks.Length; i++)
        {
            var task = tasks[i];
            if (task.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery &&
                task.State == DroneLogisticsTaskStateEnum.Open)
            {
                claimedItems.Add(task.Target);
            }
        }

        // 같은 쿼리의 청크와 청크 내 실물 순서를 따라 회수 작업 생성 순서를 유지한다.
        var activeFootprints = footprints.AsArray();
        _recoveryItemEntityHandle.Update(ref state);
        _recoveryItemPositionHandle.Update(ref state);
        _recoveryPendingHandle.Update(ref state);
        using var chunks = _creationItems.ToArchetypeChunkArray(Allocator.Temp);
        foreach (var chunk in chunks)
        {
            bool hasRecoveryMark = chunk.Has(ref _recoveryPendingHandle);
            if (!hasRecoveryMark && activeFootprints.Length == 0)
            {
                continue;
            }

            var entities = chunk.GetNativeArray(_recoveryItemEntityHandle);
            var marks = hasRecoveryMark ? chunk.GetNativeArray(ref _recoveryPendingHandle) : default;
            var positions = hasRecoveryMark ? default : chunk.GetNativeArray(ref _recoveryItemPositionHandle);
            for (int i = 0; i < entities.Length; i++)
            {
                DroneRecoveryReasonEnum reason;
                if (hasRecoveryMark)
                {
                    reason = marks[i].Reason;
                    if (reason == DroneRecoveryReasonEnum.None)
                    {
                        reason = DroneRecoveryReasonEnum.DroneDrop;
                    }
                }
                else
                {
                    if (ConstructionSiteWorldItemUtility.IsWorldPositionAllowed(activeFootprints, positions[i].Value))
                    {
                        continue;
                    }
                    reason = DroneRecoveryReasonEnum.SiteClearance;
                }
                AppendRecoveryCreationDecision(manager, entities[i], reason, claimedItems, decisions);
            }
        }
    }

    private void AppendRecoveryCreationDecision(EntityManager manager, Entity item, DroneRecoveryReasonEnum reason,
        NativeHashSet<Entity> claimedItems, DynamicBuffer<DroneTaskCreationDecisionElement> decisions)
    {
        var itemType = manager.GetComponentData<ItemIdentity>(item).Type;
        if (!DroneSchedulingUtility.IsWorldItem(manager, item, itemType))
        {
            return;
        }
        if (claimedItems.Contains(item))
        {
            return;
        }
        if (DroneTaskRequestDecisionUtility.IsBlocked(manager, _candidates,
            DroneTaskGenerationKey.From(DroneLogisticsTaskKindEnum.WorldItemRecovery, item, itemType)))
        {
            return;
        }

        decisions.Add(new DroneTaskCreationDecisionElement
        {
            Kind = DroneLogisticsTaskKindEnum.WorldItemRecovery,
            Target = item,
            ItemType = itemType,
            RecoveryReason = reason
        });
        claimedItems.Add(item);
    }

    private static void SortCreationSitesByPlacement(EntityManager manager, NativeArray<Entity> sites)
    {
        for (int i = 1; i < sites.Length; i++)
        {
            Entity site = sites[i];
            int destination = i;
            while (destination > 0 && DroneSchedulingUtility.ComparePlacement(manager, site, sites[destination - 1]) < 0)
            {
                sites[destination] = sites[destination - 1];
                destination--;
            }

            sites[destination] = site;
        }
    }
}
