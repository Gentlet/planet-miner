using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

/// <summary>
/// 적재 화물 재배정을 우선하고 신규 공급, 회수, 운반, 철거를 같은 수행자 예산으로 중재한다.
/// 일반 운반은 작업 목표량을 확보한다. 철거 화물의 선회수와 재배정은 목적지 슬롯도 먼저 확보하고, 신규 환급 집결은 전원분을 함께 확보한다.
/// 환급 배정 전체가 Publish에서 유효하면 배정을 공개한다. 납품 성공 또는 중단에서 슬롯 확보량을 정산한다.
/// </summary>
[UpdateInGroup(typeof(DroneReservationGroup))]
public partial struct DroneTaskReservationSystem : ISystem
{
    private Entity _candidates;
    private EntityQuery _assignments;
    private EntityQuery _registry;
    private EntityQuery _capacity;
    private EntityQuery _refundConfig;
    private EntityQuery _destinationClaims;
    private DroneRefundActivationSpace _refundActivationSpace;
    private EntityQuery _transportOwners;
    private ComponentLookup<DroneTransportRequirement> _requirements;
    private ComponentLookup<DroneTransportProgress> _progress;
    private BufferLookup<DroneTransportPendingReservationElement> _pendingTransport;
    private ComponentLookup<DroneTransportReservation> _transportReservations;
    private ComponentLookup<DroneTaskAssignment> _assignmentLookup;
    private BufferLookup<DroneTaskInvalidationDecisionElement> _decisions;

    public void OnCreate(ref SystemState state)
    {
        _candidates = DroneSchedulingUtility.GetOrCreateCandidates(state.EntityManager);
        _assignments = state.GetEntityQuery(ComponentType.ReadOnly<DroneTaskAssignment>());
        _registry = state.GetEntityQuery(ComponentType.ReadOnly<ItemRegistry>(), ComponentType.ReadOnly<ItemConfigElement>());
        _capacity = state.GetEntityQuery(ComponentType.ReadOnly<DroneCapacityState>());
        _refundConfig = state.GetEntityQuery(ComponentType.ReadOnly<BuildingConstructionMaterialElement>());
        _destinationClaims = state.GetEntityQuery(ComponentType.ReadWrite<DroneStationReservedSlotElement>());
        _refundActivationSpace = new DroneRefundActivationSpace(ref state);
        _transportOwners = state.GetEntityQuery(ComponentType.ReadWrite<DroneTransportReservation>());
        _requirements = state.GetComponentLookup<DroneTransportRequirement>(true);
        _progress = state.GetComponentLookup<DroneTransportProgress>(false);
        _pendingTransport = state.GetBufferLookup<DroneTransportPendingReservationElement>(false);
        _transportReservations = state.GetComponentLookup<DroneTransportReservation>(false);
        _assignmentLookup = state.GetComponentLookup<DroneTaskAssignment>(true);
        _decisions = state.GetBufferLookup<DroneTaskInvalidationDecisionElement>(true);
    }

    public void OnUpdate(ref SystemState state)
    {
        state.CompleteDependency();
        var manager = state.EntityManager;
        int carryingCapacity = DroneSchedulingUtility.ReadCarryingCapacity(_capacity);
        PrepareDemolitionStorage(manager);
        var candidates = manager.GetBuffer<DroneTaskCandidateDecisionElement>(_candidates);
        var pendingPublications = manager.GetBuffer<DroneTaskPendingPublicationElement>(_candidates);
        ReleasePendingReservations(manager, pendingPublications);
        using var usedWorkers = new NativeHashSet<Entity>(16, Allocator.Temp);
        using var claimedTargets = new NativeHashSet<Entity>(16, Allocator.Temp);
        ReleaseEndingSupplyAndCollectClaims(manager, usedWorkers, claimedTargets);

        Entity registry = _registry.IsEmptyIgnoreFilter ? Entity.Null : _registry.GetSingletonEntity();
        // 적재품 재배정을 신규 수집보다 먼저 선택한다. 기존 실물에는 변경된 공통 적재량을 소급 적용하지 않는다.
        SelectRetargetCandidates(manager, candidates, pendingPublications, registry, carryingCapacity, usedWorkers);
        var owners = _transportOwners.ToEntityArray(Allocator.TempJob);
        var selectedTransport = new NativeList<DroneTaskCandidateDecisionElement>(Allocator.TempJob);
        SelectNewCandidates(manager, registry, carryingCapacity, usedWorkers, claimedTargets, owners, selectedTransport);
        BlockActivationsWithoutRefundSpace(manager, registry, pendingPublications);
        ScheduleTransportReservations(ref state, owners, selectedTransport);
    }

    private void ReleaseEndingSupplyAndCollectClaims(EntityManager manager, NativeHashSet<Entity> usedWorkers,
        NativeHashSet<Entity> claimedTargets)
    {
        using var assignments = _assignments.ToEntityArray(Allocator.Temp);
        var invalidations = manager.GetBuffer<DroneTaskInvalidationDecisionElement>(_candidates, true);
        using var endingAssignments = new NativeHashMap<Entity, uint>(invalidations.Length, Allocator.Temp);
        foreach (var intent in invalidations)
        {
            if (intent.Kind == DroneTaskInvalidationDecisionKindEnum.CancelAssignment ||
                intent.Kind == DroneTaskInvalidationDecisionKindEnum.InvalidateAssignment)
            {
                endingAssignments.TryAdd(intent.Target, intent.AssignmentRevision);
            }
        }
        // 배정 상태를 닫기 전에 수량 예약만 해제한다. 연결/종료 상태 변경은 Lifecycle Apply의 책임이다.
        // 정상 배정의 드론/회수 실물/철거 건물은 새 작업에 중복 선택하지 않는다.
        for (int i = 0; i < assignments.Length; i++)
        {
            Entity entity = assignments[i];
            var assignment = manager.GetComponentData<DroneTaskAssignment>(entity);
            if (endingAssignments.TryGetValue(entity, out uint revision) && revision == assignment.Revision)
            {
                if (manager.HasComponent<ConstructionSupplyReservation>(entity))
                {
                    var reservation = manager.GetComponentData<ConstructionSupplyReservation>(entity);
                    ConstructionSupplyReservationUtility.Release(manager, reservation.Site, reservation.ItemType, reservation.RemainingQuantity);
                    reservation.RemainingQuantity = 0;
                    manager.SetComponentData(entity, reservation);
                }
                continue;
            }
            usedWorkers.Add(assignment.Worker);
            if (assignment.NextAction == DroneActionKindEnum.RecoverWorldItem) claimedTargets.Add(assignment.Source);
            if (assignment.NextAction == DroneActionKindEnum.DemolishBuilding &&
                manager.HasComponent<DroneLogisticsTask>(assignment.Task))
                claimedTargets.Add(manager.GetComponentData<DroneLogisticsTask>(assignment.Task).Target);
        }
    }

    private void BlockActivationsWithoutRefundSpace(EntityManager manager, Entity registry,
        DynamicBuffer<DroneTaskPendingPublicationElement> selected)
    {
        var blocks = manager.GetBuffer<DroneDemolitionActivationBlockElement>(_candidates);
        blocks.Clear();
        if (!_refundActivationSpace.HasRequests) return;
        using var blocked = new NativeHashSet<Entity>(4, Allocator.Temp);
        _refundActivationSpace.CollectBlocked(manager, registry, selected, blocked);
        foreach (Entity root in blocked)
            blocks.Add(new DroneDemolitionActivationBlockElement { Task = root });
    }

    private void SelectNewCandidates(EntityManager manager, Entity registry, int carryingCapacity,
        NativeHashSet<Entity> usedWorkers, NativeHashSet<Entity> claimedTargets, NativeArray<Entity> owners,
        NativeList<DroneTaskCandidateDecisionElement> selectedTransport)
    {
        using var candidates = new NativeList<DroneTaskCandidateDecisionElement>(Allocator.Temp);
        var taskCandidates = manager.GetBuffer<DroneTaskCandidateDecisionElement>(_candidates, true);
        for (int i = 0; i < taskCandidates.Length; i++)
        {
            if (taskCandidates[i].Assignment == Entity.Null)
            {
                candidates.Add(taskCandidates[i]);
            }
        }
        var transportPlans = manager.GetBuffer<DroneTransportPlanDecisionElement>(_candidates, true);
        int transportStart = candidates.Length;
        for (int i = 0; i < transportPlans.Length; i++)
        {
            candidates.Add(transportPlans[i].Candidate);
        }

        var pendingPublications = manager.GetBuffer<DroneTaskPendingPublicationElement>(_candidates);
        var oldTransport = manager.GetBuffer<DroneTransportPendingReservationElement>(_candidates, true);
        var decisions = manager.GetBuffer<DroneTaskInvalidationDecisionElement>(_candidates, true);
        using var returningTransport = new NativeHashMap<Entity, long>(16, Allocator.Temp);
        using var remainingTransport = new NativeHashMap<Entity, int>(16, Allocator.Temp);
        using var visitedWorkers = new NativeHashSet<Entity>(16, Allocator.Temp);
        using var rejectedPickups = new NativeHashSet<int>(4, Allocator.Temp);
        using var rejectedCrews = new NativeHashSet<Entity>(4, Allocator.Temp);
        Entity config = _refundConfig.IsEmptyIgnoreFilter ? Entity.Null : _refundConfig.GetSingletonEntity();
        var selection = new NewTaskSelection
        {
            Manager = manager,
            Registry = registry,
            Capacity = carryingCapacity,
            Candidates = candidates,
            TransportStart = transportStart,
            TransportPlans = transportPlans,
            UsedWorkers = usedWorkers,
            ClaimedTargets = claimedTargets,
            RejectedCrews = rejectedCrews,
            RejectedPickups = rejectedPickups,
            RemainingTransport = remainingTransport
        };
        try
        {
            for (int w = 0; w < candidates.Length; w++)
            {
                Entity worker = candidates[w].Worker;
                if (usedWorkers.Contains(worker) || !visitedWorkers.Add(worker)) continue;
                if (!selection.TryChooseForWorker(worker, owners, oldTransport, decisions, returningTransport,
                    out int selected, out int quantitySelected)) continue;

                var chosen = candidates[selected];
                var chosenTask = manager.GetComponentData<DroneLogisticsTask>(chosen.Task);
                if (chosenTask.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition)
                {
                    if (!selection.TrySelectDemolitionCrew(chosen, chosenTask, config, pendingPublications))
                    {
                        // 불가능한 집결을 제외한 뒤 같은 수행자의 다음 후보를 다시 중재한다.
                        visitedWorkers.Remove(worker);
                        w--;
                    }
                    continue;
                }
                if (chosenTask.DemolitionRoot != Entity.Null &&
                    !DroneDemolitionStorageUtility.TryReserveTransport(manager, registry, chosen, quantitySelected, ref selection.FlightReads))
                {
                    // 이번 중재의 로컬 후보만 제외한다. 같은 수행자의 다른 목적지와 작업은 여전히 유효하다.
                    rejectedPickups.Add(selected);
                    visitedWorkers.Remove(worker);
                    w--;
                    continue;
                }
                if (DroneSchedulingUtility.IsTransportKind(chosenTask.Kind))
                {
                    chosen.Quantity = quantitySelected;
                    selectedTransport.Add(chosen);
                    selection.RemainingTransport[chosen.Task] -= quantitySelected;
                }
                else
                {
                    int committedQuantity = 0;
                    if (chosenTask.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply)
                    {
                        committedQuantity = ConstructionSupplyReservationUtility.Reserve(manager,
                            chosen.Destination, chosen.ItemType, quantitySelected);
                        quantitySelected = committedQuantity;
                    }
                    else
                    {
                        claimedTargets.Add(chosen.Source);
                    }
                    if (quantitySelected <= 0)
                    {
                        continue;
                    }
                    pendingPublications.Add(new DroneTaskPendingPublicationElement
                    {
                        Candidate = chosen,
                        Quantity = quantitySelected,
                        CommittedQuantity = committedQuantity
                    });
                }
                usedWorkers.Add(worker);
            }
        }
        finally
        {
            selection.FlightReads.Dispose();
        }
    }

    private void PrepareDemolitionStorage(EntityManager manager)
    {
        using var existing = _destinationClaims.ToEntityArray(Allocator.Temp);
        foreach (Entity storage in existing)
        {
            var slots = manager.GetBuffer<DroneStationReservedSlotElement>(storage);
            for (int i = slots.Length - 1; i >= 0; i--)
            {
                var slot = slots[i];
                if (slot.TransportWorker == Entity.Null) continue;
                Entity assignment = manager.HasComponent<DroneWorkerAssignment>(slot.TransportWorker)
                    ? manager.GetComponentData<DroneWorkerAssignment>(slot.TransportWorker).Assignment : Entity.Null;
                if (manager.HasComponent<DroneTaskAssignment>(assignment))
                {
                    var current = manager.GetComponentData<DroneTaskAssignment>(assignment);
                    if (current.Task == slot.Task && current.Destination == storage &&
                        current.State != DroneTaskAssignmentStateEnum.Retargeting && !DroneSchedulingUtility.IsTerminal(current.State)) continue;
                }
                slots.RemoveAt(i);
            }
        }

        using var destinations = new NativeHashSet<Entity>(4, Allocator.Temp);
        foreach (var row in manager.GetBuffer<DroneTransportPlanDecisionElement>(_candidates, true))
            if (manager.GetComponentData<DroneLogisticsTask>(row.Candidate.Task).DemolitionRoot != Entity.Null)
                destinations.Add(row.Candidate.Destination);
        foreach (var candidate in manager.GetBuffer<DroneTaskCandidateDecisionElement>(_candidates, true))
        {
            if (candidate.Assignment != Entity.Null && candidate.NextAction == DroneActionKindEnum.StoreCargo &&
                manager.HasComponent<DroneCargoState>(candidate.Worker) &&
                manager.GetComponentData<DroneCargoState>(candidate.Worker).Origin == DroneCargoOriginEnum.DemolitionRecovery)
                destinations.Add(candidate.Destination);
            if (!manager.HasComponent<DroneLogisticsTask>(candidate.Task)) continue;
            var task = manager.GetComponentData<DroneLogisticsTask>(candidate.Task);
            if (task.DemolitionRoot != Entity.Null ||
                (task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition && candidate.ItemType != ItemIndex.None))
                destinations.Add(candidate.Destination);
        }
        foreach (Entity storage in destinations)
            if (DroneSchedulingUtility.IsStorage(manager, storage) &&
                !manager.HasBuffer<DroneStationReservedSlotElement>(storage))
                manager.AddBuffer<DroneStationReservedSlotElement>(storage);
    }

    // 한 번의 신규 배정 중재에서만 사용하는 후보와 확보 현황이다. 재배정이 먼저 사용한 수행자도 공유한다.
    // 컬렉션은 SelectNewCandidates 또는 OnUpdate가 소유하며 충전 경유지 조회는 중재 종료 시 해제한다.
    private ref struct NewTaskSelection
    {
        public EntityManager Manager;
        public Entity Registry;
        public int Capacity;
        public NativeList<DroneTaskCandidateDecisionElement> Candidates;
        public int TransportStart;
        public DynamicBuffer<DroneTransportPlanDecisionElement> TransportPlans;
        public NativeHashSet<Entity> UsedWorkers;
        public NativeHashSet<Entity> ClaimedTargets;
        public NativeHashSet<Entity> RejectedCrews;
        public NativeHashSet<int> RejectedPickups;
        public NativeHashMap<Entity, int> RemainingTransport;
        public DroneDemolitionUtility.RefundFlightReadContext FlightReads;
        private bool _collectedTransportReturns;

        public bool TryChooseForWorker(Entity worker, NativeArray<Entity> owners,
            DynamicBuffer<DroneTransportPendingReservationElement> oldTransport,
            DynamicBuffer<DroneTaskInvalidationDecisionElement> decisions, NativeHashMap<Entity, long> returningTransport,
            out int selected, out int quantitySelected)
        {
            int supplyHead = -1;
            int otherHead = -1;
            int supplyQuantity = 0;
            int otherQuantity = 0;
            for (int c = 0; c < Candidates.Length; c++)
            {
                var candidate = Candidates[c];
                if (candidate.Worker != worker || RejectedPickups.Contains(c))
                {
                    continue;
                }
                var task = Manager.GetComponentData<DroneLogisticsTask>(candidate.Task);
                if (IsTargetUnavailable(task, candidate)) continue;

                int quantity;
                if (DroneSchedulingUtility.IsTransportKind(task.Kind))
                {
                    if (!RemainingTransport.TryGetValue(candidate.Task, out int remaining))
                    {
                        if (!_collectedTransportReturns)
                        {
                            DroneTransportReservationUtility.CollectReturningQuantities(Manager, owners, oldTransport,
                                decisions, returningTransport);
                            _collectedTransportReturns = true;
                        }
                        returningTransport.TryGetValue(candidate.Task, out long returning);
                        remaining = DroneTransportReservationUtility.ProjectedRemaining(
                            Manager.GetComponentData<DroneTransportRequirement>(candidate.Task),
                            Manager.GetComponentData<DroneTransportProgress>(candidate.Task), returning);
                        RemainingTransport.Add(candidate.Task, remaining);
                    }
                    quantity = math.min(candidate.Quantity, remaining);
                    // 철거 선회수는 현재 공간만큼만 확보한다. 다른 반출도 앞선 예약이 있으면 가용량을 다시 제한한다.
                    if (quantity > 0 && (task.DemolitionRoot != Entity.Null ||
                        (Manager.HasBuffer<DroneStationReservedSlotElement>(candidate.Destination) &&
                         !Manager.GetBuffer<DroneStationReservedSlotElement>(candidate.Destination, true).IsEmpty)))
                    {
                        quantity = DroneTransportEndpointUtility.DestinationSpace(Manager, task, candidate.Destination, Registry, quantity);
                    }
                }
                else
                {
                    quantity = ReadCandidateQuantity(task, candidate);
                }
                if (quantity <= 0)
                {
                    continue;
                }
                if (task.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply)
                {
                    if (supplyHead < 0 || DroneSchedulingUtility.EarlierTask(Manager, candidate.Task, Candidates[supplyHead].Task))
                    {
                        supplyHead = c;
                        supplyQuantity = quantity;
                    }
                }
                else if (otherHead < 0 || PreferNonSupplyCandidate(task, c, otherHead))
                {
                    otherHead = c;
                    otherQuantity = quantity;
                }
            }

            // 공급끼리는 설치 순서를 먼저 적용한다. 두 종류의 대표가 정해진 뒤에만 서로 비교한다.
            bool selectOther = supplyHead < 0 || (otherHead >= 0 &&
                DroneSchedulingUtility.EarlierTask(Manager, Candidates[otherHead].Task, Candidates[supplyHead].Task));
            selected = selectOther ? otherHead : supplyHead;
            quantitySelected = selectOther ? otherQuantity : supplyQuantity;
            return selected >= 0;
        }

        private bool IsTargetUnavailable(in DroneLogisticsTask task, in DroneTaskCandidateDecisionElement candidate)
        {
            if (task.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery)
            {
                return ClaimedTargets.Contains(candidate.Source);
            }
            return task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition &&
                (ClaimedTargets.Contains(task.Target) || RejectedCrews.Contains(candidate.Task));
        }

        private int ReadCandidateQuantity(in DroneLogisticsTask task, in DroneTaskCandidateDecisionElement candidate)
        {
            return task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition
                ? DroneDemolitionUtility.CandidateQuantity(Manager, candidate, Registry, Capacity)
                : DroneSchedulingUtility.CandidateQuantity(Manager, candidate, Registry, Capacity);
        }

        private bool PreferNonSupplyCandidate(in DroneLogisticsTask task, int index, int previousIndex)
        {
            var candidate = Candidates[index];
            var previous = Candidates[previousIndex];
            if (candidate.Task != previous.Task)
                return DroneSchedulingUtility.EarlierTask(Manager, candidate.Task, previous.Task);
            if (task.DemolitionRoot == Entity.Null) return false;
            if (index >= TransportStart && previousIndex >= TransportStart)
            {
                bool outside = TransportPlans[index - TransportStart].OutsideWorkerNetwork;
                if (outside != TransportPlans[previousIndex - TransportStart].OutsideWorkerNetwork) return !outside;
            }
            float distance = DroneSchedulingUtility.ReadCurrentRouteResult(Manager, candidate.RouteRequest).TotalDistance;
            float previousDistance = DroneSchedulingUtility.ReadCurrentRouteResult(Manager, previous.RouteRequest).TotalDistance;
            return distance < previousDistance || (distance == previousDistance &&
                DroneSchedulingUtility.ComparePlacement(Manager, candidate.Destination, previous.Destination) < 0);
        }

        // 전원분이 확보된 경우에만 점유와 게시 대기 목록을 확정한다. 실패하면 이번 탐색에서 제외할 집결을 기록한다.
        public bool TrySelectDemolitionCrew(in DroneTaskCandidateDecisionElement chosen, in DroneLogisticsTask chosenTask,
            Entity config, DynamicBuffer<DroneTaskPendingPublicationElement> pendingPublications)
        {
            using var costs = DroneDemolitionUtility.ReadRefunds(Manager, chosen.Task, chosenTask, config);
            using var crew = new NativeList<DroneTaskCandidateDecisionElement>(Allocator.Temp);
            if (costs.IsEmpty)
            {
                crew.Add(chosen);
                UsedWorkers.Add(chosen.Worker);
            }
            else
            {
                using var earlierCrews = new NativeHashSet<Entity>(4, Allocator.Temp);
                using var available = new NativeList<DroneTaskCandidateDecisionElement>(Allocator.Temp);
                using var canJoin = new NativeHashMap<Entity, bool>(8, Allocator.Temp);
                foreach (var member in Candidates)
                {
                    if (member.Task != chosen.Task || UsedWorkers.Contains(member.Worker)) continue;
                    if (!canJoin.TryGetValue(member.Worker, out bool eligible))
                    {
                        eligible = !PrefersEarlierWork(member, earlierCrews);
                        canJoin.Add(member.Worker, eligible);
                    }
                    if (eligible) available.Add(member);
                }
                using var bounds = new RefundSearchBounds(Allocator.Temp);
                if (!TryReserveRefundCrew(chosen.Task, available, costs, 0, costs[0].Quantity, 0, crew, bounds))
                {
                    // 앞선 철거가 남은 수행자 전원을 써도 성립하지 않을 때만 우선권을 해제한다.
                    // 가능한 선행 작업은 원래 순서에 배정하도록 시험 확보한 슬롯을 모두 반환한다.
                    bool releasedPriority = false;
                    foreach (Entity earlier in earlierCrews)
                    {
                        if (ProbeRefundCrewWithTemporaryClaims(config, earlier)) continue;
                        RejectedCrews.Add(earlier);
                        releasedPriority = true;
                    }
                    if (!releasedPriority)
                        RejectedCrews.Add(chosen.Task);
                    return false;
                }
            }

            ClaimedTargets.Add(chosenTask.Target);
            foreach (var member in crew)
            {
                pendingPublications.Add(new DroneTaskPendingPublicationElement
                {
                    Candidate = member, Quantity = member.Quantity
                });
            }
            return true;
        }

        // 집결 참여를 판단할 때는 현재 수량을 다시 읽고 이미 계산한 운반 잔량을 상한으로 적용한다.
        private bool PrefersEarlierWork(in DroneTaskCandidateDecisionElement member, NativeHashSet<Entity> earlierCrews)
        {
            Entity supplyHead = Entity.Null;
            foreach (var candidate in Candidates)
            {
                if (candidate.Worker != member.Worker || candidate.Task == member.Task) continue;
                var task = Manager.GetComponentData<DroneLogisticsTask>(candidate.Task);
                if (IsTargetUnavailable(task, candidate)) continue;
                if (task.Kind != DroneLogisticsTaskKindEnum.ConstructionSupply &&
                    !DroneSchedulingUtility.EarlierTask(Manager, candidate.Task, member.Task)) continue;
                bool limited = RemainingTransport.TryGetValue(candidate.Task, out int remaining);
                if (limited && remaining <= 0) continue;
                int quantity = ReadCandidateQuantity(task, candidate);
                if (limited) quantity = math.min(quantity, remaining);
                if (quantity <= 0 || !DroneDemolitionStorageUtility.CheckPickupRouteWithTemporarySlotClaim(
                        Manager, Registry, task, candidate, quantity, ref FlightReads)) continue;
                if (task.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply)
                {
                    if (DroneSchedulingUtility.EarlierTask(Manager, candidate.Task, supplyHead)) supplyHead = candidate.Task;
                }
                else
                {
                    if (task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition)
                        earlierCrews.Add(candidate.Task);
                    return true;
                }
            }
            return supplyHead != Entity.Null && DroneSchedulingUtility.EarlierTask(Manager, supplyHead, member.Task);
        }

        private bool ProbeRefundCrewWithTemporaryClaims(Entity config, Entity root)
        {
            var task = Manager.GetComponentData<DroneLogisticsTask>(root);
            using var costs = DroneDemolitionUtility.ReadRefunds(Manager, root, task, config);
            if (costs.IsEmpty) return true;
            using var available = new NativeList<DroneTaskCandidateDecisionElement>(Allocator.Temp);
            foreach (var candidate in Candidates)
            {
                if (candidate.Task == root && !UsedWorkers.Contains(candidate.Worker))
                    available.Add(candidate);
            }
            using var crew = new NativeList<DroneTaskCandidateDecisionElement>(Allocator.Temp);
            using var bounds = new RefundSearchBounds(Allocator.Temp);
            try
            {
                return TryReserveRefundCrew(root, available, costs, 0, costs[0].Quantity, 0, crew, bounds);
            }
            finally
            {
                foreach (var member in crew)
                {
                    DroneDemolitionStorageUtility.ResizeClaim(Manager, member.Destination, member.Worker, 0);
                    FlightReads.RefreshDockAvailability(Manager, member.Destination);
                    UsedWorkers.Remove(member.Worker);
                }
            }
        }

        // 다음 자재까지 전량 확보할 수 없는 분기는 슬롯과 수행자 점유를 함께 되돌린다.
        private bool TryReserveRefundCrew(Entity root, NativeList<DroneTaskCandidateDecisionElement> available,
            NativeList<DroneDemolitionRefundElement> costs, int itemIndex, int remaining, int firstCandidate,
            NativeList<DroneTaskCandidateDecisionElement> crew, in RefundSearchBounds bounds)
        {
            if (itemIndex == costs.Length)
            {
                // 예약이 마지막 빈 정박 공간을 차지하면 기존 경로 결과가 도달 가능해도 사용할 수 없다.
                foreach (var member in crew)
                    if (!DroneDemolitionUtility.CanReachRefundStorage(Manager, member.Worker, member.Source, member.Destination, ref FlightReads))
                        return false;
                return true;
            }
            if (!bounds.CanFill(Manager, Registry, available, costs, itemIndex, remaining, firstCandidate, UsedWorkers))
                return false;

            for (int i = firstCandidate; i < available.Length; i++)
            {
                var candidate = available[i];
                if (candidate.ItemType != costs[itemIndex].ItemType || UsedWorkers.Contains(candidate.Worker)) continue;
                int quantity = math.min(remaining, DroneDemolitionUtility.CandidateQuantity(Manager, candidate, Registry, Capacity));
                while (quantity > 0 && DroneDemolitionStorageUtility.TryReserveRefund(Manager, candidate.Destination, Registry,
                    root, candidate.Worker, candidate.ItemType, quantity, out int withoutLastEmptySlot))
                {
                    // 재귀가 읽는 정거장 목록은 현재 분기에서 확보한 슬롯을 반영한다.
                    FlightReads.RefreshDockAvailability(Manager, candidate.Destination);
                    var member = candidate;
                    member.Quantity = quantity;
                    crew.Add(member);
                    UsedWorkers.Add(member.Worker);
                    int next = quantity == remaining ? itemIndex + 1 : itemIndex;
                    int nextQuantity = remaining - quantity;
                    if (next > itemIndex && next < costs.Length) nextQuantity = costs[next].Quantity;
                    if (TryReserveRefundCrew(root, available, costs, next, nextQuantity,
                        next == itemIndex ? i + 1 : 0, crew, bounds)) return true;

                    DroneDemolitionStorageUtility.ResizeClaim(Manager, member.Destination, member.Worker, 0);
                    FlightReads.RefreshDockAvailability(Manager, member.Destination);
                    UsedWorkers.Remove(member.Worker);
                    crew.RemoveAt(crew.Length - 1);
                    // 마지막 빈 슬롯을 다른 품목이나 충전에 남기는 감량만 별도 배치가 된다.
                    quantity = withoutLastEmptySlot;
                }
            }
            return false;
        }
    }

    // 분기마다 남은 후보를 다시 모으되 같은 집결 탐색 안에서 작업 메모리를 재사용한다.
    private struct RefundSearchBounds : System.IDisposable
    {
        private NativeHashMap<Entity, ItemMask> _destinations;
        private NativeHashMap<Entity, ItemMask> _workerOptions;
        private NativeHashMap<Entity, int> _workerLimits;
        private NativeList<int> _minimumByType;

        public RefundSearchBounds(Allocator allocator)
        {
            _destinations = new NativeHashMap<Entity, ItemMask>(8, allocator);
            _workerOptions = new NativeHashMap<Entity, ItemMask>(8, allocator);
            _workerLimits = new NativeHashMap<Entity, int>(8, allocator);
            _minimumByType = new NativeList<int>(allocator);
        }

        public bool CanFill(EntityManager manager, Entity registry,
            NativeList<DroneTaskCandidateDecisionElement> candidates, NativeList<DroneDemolitionRefundElement> costs,
            int firstItem, int firstQuantity, int firstCandidate, NativeHashSet<Entity> used)
        {
            _destinations.Clear();
            _workerOptions.Clear();
            _minimumByType.Clear();
            bool multipleTypes = firstItem + 1 < costs.Length;
            long requiredWorkers = 0;
            for (int item = firstItem; item < costs.Length; item++)
            {
                var type = costs[item].ItemType;
                int required = item == firstItem ? firstQuantity : costs[item].Quantity;
                _workerLimits.Clear();
                int largest = 0;
                long available = 0;
                for (int c = item == firstItem ? firstCandidate : 0; c < candidates.Length; c++)
                {
                    var candidate = candidates[c];
                    if (candidate.ItemType != type || used.Contains(candidate.Worker)) continue;
                    if (multipleTypes)
                    {
                        _workerOptions.TryGetValue(candidate.Worker, out var workerTypes);
                        workerTypes.Set((int)type, true);
                        _workerOptions[candidate.Worker] = workerTypes;
                    }
                    _workerLimits.TryGetValue(candidate.Worker, out int previous);
                    if (candidate.Quantity > previous)
                    {
                        available += candidate.Quantity - previous;
                        largest = math.max(largest, candidate.Quantity);
                        _workerLimits[candidate.Worker] = candidate.Quantity;
                    }
                    _destinations.TryGetValue(candidate.Destination, out var allowed);
                    allowed.Set((int)type, true);
                    _destinations[candidate.Destination] = allowed;
                }
                if (available < required) return false;
                if (multipleTypes)
                {
                    int minimum = MinimumWorkers(required, available, largest);
                    requiredWorkers += minimum;
                    _minimumByType.Add(minimum);
                }
            }
            if (multipleTypes && (_workerOptions.Count < requiredWorkers || !CanMatchWorkers(costs, firstItem))) return false;
            return DroneDemolitionStorageUtility.CanFitRefund(manager, registry, _destinations, costs, firstItem, firstQuantity);
        }

        private int MinimumWorkers(int required, long available, int largest)
        {
            if (available == (long)_workerLimits.Count * largest) return 1 + (required - 1) / largest;
            using var limits = _workerLimits.GetValueArray(Allocator.Temp);
            limits.Sort();
            int count = 0;
            for (int i = limits.Length - 1; required > 0; i--)
            {
                required -= limits[i];
                count++;
            }
            return count;
        }

        private bool CanMatchWorkers(NativeList<DroneDemolitionRefundElement> costs, int firstItem)
        {
            using var options = _workerOptions.GetValueArray(Allocator.Temp);
            using var owners = new NativeArray<ItemIndex>(options.Length, Allocator.Temp);
            for (int i = 0; i < _minimumByType.Length; i++)
            {
                var type = costs[firstItem + i].ItemType;
                for (int j = 0; j < _minimumByType[i]; j++)
                {
                    ItemMask visited = default;
                    if (!DroneDemolitionUtility.TryMatchRefundUnit(type, options, owners, ref visited)) return false;
                }
            }
            return true;
        }

        public void Dispose()
        {
            _minimumByType.Dispose();
            _workerLimits.Dispose();
            _workerOptions.Dispose();
            _destinations.Dispose();
        }
    }

    private void ScheduleTransportReservations(ref SystemState state, NativeArray<Entity> owners,
        NativeList<DroneTaskCandidateDecisionElement> selectedTransport)
    {
        _requirements.Update(ref state);
        _progress.Update(ref state);
        _pendingTransport.Update(ref state);
        _transportReservations.Update(ref state);
        _assignmentLookup.Update(ref state);
        _decisions.Update(ref state);
        var handle = new ReserveTransportQuantityJob
        {
            Candidates = _candidates,
            Requirements = _requirements,
            Progress = _progress,
            Selected = selectedTransport.AsArray(),
            Claims = SystemAPI.GetBufferLookup<DroneStationReservedSlotElement>(false),
            Pending = _pendingTransport,
            Owners = owners,
            Reservations = _transportReservations,
            Assignments = _assignmentLookup,
            Decisions = _decisions
        }.Schedule(state.Dependency);
        state.Dependency = JobHandle.CombineDependencies(owners.Dispose(handle), selectedTransport.Dispose(handle));
    }

    private static void ReleasePendingReservations(EntityManager manager,
        DynamicBuffer<DroneTaskPendingPublicationElement> pendingPublications)
    {
        // 이전 틱 미공개 확보량도 현장 예약 합계에 포함된다.
        // Decision이 보존한 별도 기록으로 합계를 되돌린 뒤 이번 틱 선택을 시작한다.
        for (int i = 0; i < pendingPublications.Length; i++)
        {
            var pending = pendingPublications[i];
            if (pending.PublicationQueued) continue;
            if (pending.HasRetargetStorageClaim)
                DroneDemolitionStorageUtility.ResizeClaim(manager, pending.Candidate.Destination, pending.Candidate.Worker, 0);
            if (pending.CommittedQuantity <= 0) continue;
            ConstructionSupplyReservationUtility.Release(manager, pending.Candidate.Destination,
                pending.Candidate.ItemType, pending.CommittedQuantity);
        }
        pendingPublications.Clear();
    }

    private static void SelectRetargetCandidates(EntityManager manager,
        DynamicBuffer<DroneTaskCandidateDecisionElement> candidates,
        DynamicBuffer<DroneTaskPendingPublicationElement> pendingPublications, Entity registry, int capacity,
        NativeHashSet<Entity> usedWorkers)
    {
        using var ordered = new NativeList<RetargetCandidateOrder>(Allocator.Temp);
        // 목적 작업이 바뀌어도 최초 작업 생성 순번을 유지하여 오래 운반 중인 자재부터 목적지를 확보한다.
        for (int i = 0; i < candidates.Length; i++)
        {
            Entity assignment = candidates[i].Assignment;
            if (assignment == Entity.Null)
            {
                continue;
            }
            ulong creationSequence = ulong.MaxValue;
            if (manager.HasComponent<DroneTaskAssignment>(assignment))
            {
                creationSequence = DroneSchedulingUtility.AssignmentCreationSequence(manager,
                    manager.GetComponentData<DroneTaskAssignment>(assignment));
            }
            ordered.Add(new RetargetCandidateOrder
            {
                CreationSequence = creationSequence,
                AssignmentIndex = assignment.Index,
                CandidateIndex = i
            });
        }
        ordered.AsArray().Sort();
        for (int i = 0; i < ordered.Length; i++)
        {
            var candidate = candidates[ordered[i].CandidateIndex];
            if (usedWorkers.Contains(candidate.Worker))
            {
                continue;
            }
            int quantity = DroneSchedulingUtility.CandidateQuantity(manager, candidate, registry, capacity);
            if (quantity <= 0)
            {
                continue;
            }
            int committedQuantity = 0;
            if (candidate.NextAction == DroneActionKindEnum.SupplyConstructionSite)
            {
                committedQuantity = ConstructionSupplyReservationUtility.Reserve(manager,
                    candidate.Destination, candidate.ItemType, quantity);
                quantity = committedQuantity;
            }
            if (quantity <= 0)
            {
                continue;
            }
            bool demolitionCargo = candidate.NextAction == DroneActionKindEnum.StoreCargo &&
                manager.GetComponentData<DroneCargoState>(candidate.Worker).Origin == DroneCargoOriginEnum.DemolitionRecovery;
            if (demolitionCargo && !DroneDemolitionStorageUtility.TryReserveTransport(manager, registry, candidate, quantity))
                continue;
            pendingPublications.Add(new DroneTaskPendingPublicationElement
            {
                Candidate = candidate,
                Quantity = quantity,
                CommittedQuantity = committedQuantity,
                HasRetargetStorageClaim = demolitionCargo
            });
            usedWorkers.Add(candidate.Worker);
        }
    }

    private struct RetargetCandidateOrder : System.IComparable<RetargetCandidateOrder>
    {
        public ulong CreationSequence;
        public int AssignmentIndex;
        public int CandidateIndex;

        public int CompareTo(RetargetCandidateOrder other)
        {
            int comparison = CreationSequence.CompareTo(other.CreationSequence);
            if (comparison != 0)
            {
                return comparison;
            }
            comparison = AssignmentIndex.CompareTo(other.AssignmentIndex);
            if (comparison != 0)
            {
                return comparison;
            }
            // 같은 배정의 대안은 Decision이 전달한 순서대로 시도한다.
            return CandidateIndex.CompareTo(other.CandidateIndex);
        }
    }

    [BurstCompile]
    private struct ReserveTransportQuantityJob : IJob
    {
        public Entity Candidates;
        [ReadOnly] public ComponentLookup<DroneTransportRequirement> Requirements;
        public ComponentLookup<DroneTransportProgress> Progress;
        [ReadOnly] public NativeArray<DroneTaskCandidateDecisionElement> Selected;
        public BufferLookup<DroneTransportPendingReservationElement> Pending;
        public BufferLookup<DroneStationReservedSlotElement> Claims;
        [ReadOnly] public NativeArray<Entity> Owners;
        public ComponentLookup<DroneTransportReservation> Reservations;
        [ReadOnly] public ComponentLookup<DroneTaskAssignment> Assignments;
        [ReadOnly] public BufferLookup<DroneTaskInvalidationDecisionElement> Decisions;

        public void Execute()
        {
            ReleaseInvalidatedOwners(Decisions[Candidates]);
            var pending = Pending[Candidates];
            ReleaseUnpublished(pending);
            ReserveSelected(pending);
        }

        private void ReleaseInvalidatedOwners(DynamicBuffer<DroneTaskInvalidationDecisionElement> decisions)
        {
            for (int i = 0; i < Owners.Length; i++)
            {
                var reservation = Reservations[Owners[i]];
                if (reservation.RemainingQuantity <= 0)
                {
                    continue;
                }
                // 같은 틱 Decision의 무효화 의도를 사용한다. 원본 배정/경로/실물을 여기서 다시 판단하지 않는다.
                if (!DroneTransportReservationUtility.ShouldRelease(Owners[i], Assignments.HasComponent(Owners[i]), decisions))
                {
                    continue;
                }
                if (Progress.TryGetComponent(reservation.Task, out var progress))
                {
                    DroneTransportReservationUtility.Release(ref progress, ref reservation);
                    Progress[reservation.Task] = progress;
                }
                else
                {
                    reservation.RemainingQuantity = 0;
                }
                Reservations[Owners[i]] = reservation;
            }
        }

        private void ReleaseUnpublished(DynamicBuffer<DroneTransportPendingReservationElement> pending)
        {
            for (int i = 0; i < pending.Length; i++)
            {
                var reservation = pending[i].Reservation;
                if (reservation.RemainingQuantity <= 0)
                {
                    continue;
                }
                // 원래 작업은 이전 EndSimulation에서 삭제됐을 수 있다. 반환 대상이 없으면 기록만 소비한다.
                if (!Progress.TryGetComponent(reservation.Task, out var progress))
                {
                    continue;
                }
                DroneTransportReservationUtility.Release(ref progress, ref reservation);
                Progress[reservation.Task] = progress;
            }
            pending.Clear();
        }

        private void ReserveSelected(DynamicBuffer<DroneTransportPendingReservationElement> pending)
        {
            for (int i = 0; i < Selected.Length; i++)
            {
                var candidate = Selected[i];
                var progress = Progress[candidate.Task];
                bool reserved = DroneTransportReservationUtility.TryReserve(candidate.Task, Requirements[candidate.Task],
                    ref progress, candidate.Quantity, out var reservation);
                int approved = reserved ? reservation.RemainingQuantity : 0;
                if (approved < candidate.Quantity && Claims.TryGetBuffer(candidate.Destination, out var claims))
                    DroneDemolitionStorageUtility.ResizeClaim(claims, candidate.Worker, approved, candidate.Task);
                if (!reserved) continue;
                Progress[candidate.Task] = progress;
                pending.Add(new DroneTransportPendingReservationElement { Candidate = candidate, Reservation = reservation });
            }
        }
    }
}
