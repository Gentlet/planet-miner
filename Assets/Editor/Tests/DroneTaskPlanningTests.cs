using System.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 기존 배정 fixture가 다루지 않는 일반 운반 요청/계획 전용 경계와 이번 틱 네트워크 필터를 검증한다.
/// 실제 경로 평가/이동 대신 명시적인 결과를 제공하며 목표량 확보와 실물/완료량 변경을 구분한다.
/// 계획/정산 단독 검사는 Publish 전에 멈추고 실제 자동 배정 공개는 Scheduling fixture가 검증한다.
/// </summary>
public class DroneTaskPlanningTests : EcsWorldTestFixture
{
    private SystemHandle _decision;
    private SystemHandle _reservation;
    private SystemHandle _execution;
    private SystemHandle _lifecycle;
    private SystemHandle _publish;
    private EndSimulationEntityCommandBufferSystem _end;
    private Entity _candidates;
    private Entity _station;

    public override void SetUp()
    {
        base.SetUp();
        Entities.PrepareSimulationConfiguration();
        using var registry = _entityManager.CreateEntityQuery(typeof(ItemConfigElement));
        var configs = _entityManager.GetBuffer<ItemConfigElement>(registry.GetSingletonEntity());
        for (int i = 0; i < configs.Length; i++)
        {
            if (configs[i].ItemType == ItemIndex.Iron)
            {
                configs[i] = new ItemConfigElement(ItemIndex.Iron, 3, configs[i].ItemId);
            }
        }
        Entity capacity = _entityManager.CreateEntity(typeof(DroneCapacityState));
        _entityManager.SetComponentData(capacity, new DroneCapacityState { CarryingCapacity = 3 });
        _station = PreparedStation(-20, -20, 20, 20);
        _decision = _world.GetOrCreateSystem<DroneTaskDecisionSystem>();
        _reservation = _world.GetOrCreateSystem<DroneTaskReservationSystem>();
        _execution = _world.GetOrCreateSystem<DroneTaskExecutionSystem>();
        _lifecycle = _world.GetOrCreateSystem<DroneTaskLifecycleApplySystem>();
        _publish = _world.GetOrCreateSystem<DroneTaskAssignmentPublishSystem>();
        _end = _world.GetOrCreateSystemManaged<EndSimulationEntityCommandBufferSystem>();
        _candidates = DroneSchedulingUtility.GetOrCreateCandidates(_entityManager);
    }

    [TestCase(DroneLogisticsTaskKindEnum.StorageImport)]
    [TestCase(DroneLogisticsTaskKindEnum.StorageExport)]
    public void OneShotRequest_PublishesOneRoot_AndPlansOnlyAvailableQuantityWithoutAssignment(DroneLogisticsTaskKindEnum kind)
    {
        Entity source = Storage(new int2(-2, 0), 4);
        Entity destination = Storage(new int2(2, 0), 2);
        Entity worker = Worker(float3.zero);
        Entity target = kind == DroneLogisticsTaskKindEnum.StorageImport ? destination : source;
        Entity request = DroneTaskRequestUtility.SubmitCreate(_entityManager, kind, target, ItemIndex.Iron, 5);
        Entity duplicate = DroneTaskRequestUtility.SubmitCreate(_entityManager, kind, target, ItemIndex.Iron, 9);
        Simulation.UpdateAndComplete(_decision);
        Simulation.UpdateAndComplete(_execution);
        Simulation.UpdateAndComplete(_lifecycle);
        Assert.IsFalse(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, request, out _));
        using (var before = _entityManager.CreateEntityQuery(typeof(DroneTransportRequirement)))
        {
            Assert.AreEqual(0, before.CalculateEntityCount());
        }
        _end.Update();
        Entity task = Result(request).Task;
        var duplicateResult = Result(duplicate);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Existing, duplicateResult.Status);
        Assert.AreEqual(task, duplicateResult.Task);
        Assert.AreEqual(5, _entityManager.GetComponentData<DroneTransportRequirement>(task).Quantity);
        Tick();
        Assert.AreEqual(0, Plans().Length, "미평가 경로는 거리/도달 가능성을 만들지 않는다.");
        EvaluateRoutes();
        Tick();
        Assert.AreEqual(1, Plans().Length);
        var plan = Plans()[0].Candidate;
        Assert.AreEqual(worker, plan.Worker);
        Assert.AreEqual(source, plan.Source);
        Assert.AreEqual(destination, plan.Destination);
        Assert.AreEqual(1, plan.Quantity);
        Assert.AreEqual(0, _entityManager.GetBuffer<DroneTaskCandidateDecisionElement>(_candidates).Length);
        Assert.AreEqual(0, _entityManager.GetBuffer<DroneTaskPendingPublicationElement>(_candidates).Length);
        var transportPending = _entityManager.GetBuffer<DroneTransportPendingReservationElement>(_candidates, true);
        Assert.AreEqual(1, transportPending.Length);
        Assert.AreEqual(1, transportPending[0].Reservation.RemainingQuantity);
        var progress = _entityManager.GetComponentData<DroneTransportProgress>(task);
        Assert.AreEqual(0, progress.DeliveredQuantity);
        Assert.AreEqual(1, progress.ReservedQuantity);
        using (var assignments = _entityManager.CreateEntityQuery(typeof(DroneTaskAssignment)))
        {
            Assert.AreEqual(0, assignments.CalculateEntityCount());
        }
        Assert.AreEqual(Entity.Null, _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment);
        Assert.AreEqual(4, DroneSchedulingUtility.CountInventory(_entityManager, source, ItemIndex.Iron));
        Assert.AreEqual(2, DroneSchedulingUtility.CountInventory(_entityManager, destination, ItemIndex.Iron));
        Entities.CreateStoredItem(destination, ItemIndex.Iron);
        Tick();
        Assert.AreEqual(0, Plans().Length, "목적지 공간 변경을 다음 판단에 반영한다.");
        InventoryTestUtility.Take(_entityManager, destination, 0);
        Tick();
        EvaluateRoutes();
        Tick();
        Assert.AreEqual(1, Plans().Length);
        var sourceItems = _entityManager.GetBuffer<StorageSlotElement>(source);
        for (int index = 0; index < sourceItems.Length; index++) sourceItems[index] = default;
        Tick();
        Assert.AreEqual(0, Plans().Length, "재고 부족은 완료나 목표량 감소로 처리하지 않는다.");
        Assert.AreEqual(5, _entityManager.GetComponentData<DroneTransportRequirement>(task).Quantity);
        Assert.AreEqual(DroneLogisticsTaskStateEnum.Open, _entityManager.GetComponentData<DroneLogisticsTask>(task).State);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        Assert.IsFalse(_entityManager.Exists(task));
        Assert.AreEqual(0, Plans().Length);
        Assert.AreEqual(0, DroneSchedulingUtility.CountInventory(_entityManager, source, ItemIndex.Iron));
    }

    [Test]
    public void RotatedFootprintPartialOverlap_IsAllowed_AndMovingOutsideWaitsWithoutClosingTask()
    {
        Entity source = Storage(new int2(0, 0), 2);
        Entity destination = Storage(new int2(-22, 0), 0);
        _entityManager.SetComponentData(destination, new BuildingFootprint(new int2(1, 3)));
        _entityManager.SetComponentData(destination, new Direction(DirectionEnum.Right));
        Worker(float3.zero);
        Entity request = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport,
            destination, ItemIndex.Iron, 4);
        Tick();
        Entity task = Result(request).Task;
        Tick();
        EvaluateRoutes();
        Tick();
        Assert.AreEqual(1, Plans().Length, "기준점 밖이어도 회전 footprint 한 셀이 겹치면 포함한다.");
        _entityManager.SetComponentData(destination, new GridPosition(new int2(-23, 0)));
        Tick();
        Assert.AreEqual(0, Plans().Length);
        Assert.AreEqual(DroneLogisticsTaskStateEnum.Open, _entityManager.GetComponentData<DroneLogisticsTask>(task).State);
        Assert.AreEqual(2, DroneSchedulingUtility.CountInventory(_entityManager, source, ItemIndex.Iron));
        _entityManager.DestroyEntity(destination);
        Tick();
        Assert.IsFalse(_entityManager.Exists(task), "대상 소멸은 기존 무효화/수명주기 경계로 정리한다.");
    }

    [Test]
    public void WorkerUsesCurrentNetwork_AndSharedTargetDoesNotBridgeDisconnectedNetworks()
    {
        SetBounds(_station, -4, -4, 4, 4);
        PreparedStation(6, -4, 14, 4);
        Entity leftSource = Storage(new int2(-2, 0), 2);
        Entity rightSource = Storage(new int2(12, 0), 2);
        Entity destination = Storage(new int2(4, 0), 0);
        _entityManager.SetComponentData(destination, new BuildingFootprint(new int2(3, 1)));
        Entity worker = Worker(float3.zero);
        DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport, destination, ItemIndex.Iron, 2);
        Tick(); Tick(); EvaluateRoutes(); Tick();
        Assert.AreEqual(leftSource, Plans()[0].Candidate.Source);
        _entityManager.SetComponentData(worker, new DroneWorkerObservation
        {
            Position = new float3(10, 0, 0), Revision = 2, CanAcceptTask = true
        });
        Tick(); EvaluateRoutes(); Tick();
        Assert.AreEqual(1, Plans().Length);
        Assert.AreEqual(rightSource, Plans()[0].Candidate.Source);
        _entityManager.SetComponentData(worker, new DroneWorkerObservation
        {
            Position = new float3(5, 0, 0), Revision = 3, CanAcceptTask = true
        });
        Tick();
        Assert.AreEqual(0, Plans().Length, "네트워크 사이 빈 공간은 활동 영역이 아니다.");
    }

    [Test]
    public void SharedSource_IsConsideredInBothNetworks_InStorageQueryOrder()
    {
        SetBounds(_station, -4, -4, 4, 4);
        PreparedStation(6, -4, 14, 4);
        Entity sharedSource = Storage(new int2(4, 0), 2);
        _entityManager.SetComponentData(sharedSource, new BuildingFootprint(new int2(1, 3)));
        _entityManager.SetComponentData(sharedSource, new Direction(DirectionEnum.Right));
        // X 끝점이 앞의 넓은 창고보다 작다. 두 망 사이의 빈 셀이라 후보에 들어가지 않는다.
        Storage(new int2(5, 1), 2);
        Entity leftSource = Storage(new int2(-2, 0), 2);
        Entity rightSource = Storage(new int2(10, 0), 2);
        Entity destination = Storage(new int2(4, 2), 0);
        _entityManager.SetComponentData(destination, new BuildingFootprint(new int2(3, 1)));
        Entity leftWorker = Worker(float3.zero);
        Entity rightWorker = Worker(new float3(12, 0, 0));

        using var storageQuery = _entityManager.CreateEntityQuery(ComponentType.ReadOnly<BuildingIdentity>(),
            ComponentType.ReadOnly<Storage>(), ComponentType.ReadOnly<StorageSlotElement>(), ComponentType.ReadOnly<GridPosition>());
        using var storageOrder = storageQuery.ToEntityArray(Allocator.Temp);
        Entity[] orderedStorages = storageOrder.ToArray();
        DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport,
            destination, ItemIndex.Iron, 2);
        Tick();
        Tick();

        using var routeQuery = _entityManager.CreateEntityQuery(typeof(DroneRouteEvaluationRequest));
        using var requests = routeQuery.ToComponentDataArray<DroneRouteEvaluationRequest>(Allocator.Temp);
        var orderedRequests = requests.ToArray().OrderBy(route => route.EvaluationRevision).ToArray();
        Assert.AreEqual(4, orderedRequests.Length);
        Assert.IsTrue(orderedRequests.All(route => route.Destination == destination));
        CollectionAssert.AreEqual(orderedStorages.Where(storage => storage == leftSource || storage == sharedSource),
            orderedRequests.Where(route => route.Worker == leftWorker).Select(route => route.Source));
        CollectionAssert.AreEqual(orderedStorages.Where(storage => storage == rightSource || storage == sharedSource),
            orderedRequests.Where(route => route.Worker == rightWorker).Select(route => route.Source));
    }

    [Test]
    public void SharedTransportReads_KeepPerTaskQuantitiesAndRefreshOnTheNextDecision()
    {
        Entity source = Storage(new int2(-2, 0), 3);
        Entity singleDestination = Storage(new int2(3, 0), 0);
        Entity batchDestination = Storage(new int2(5, 0), 0);
        Worker(float3.zero);
        Worker(new float3(1, 0, 0));
        DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport,
            singleDestination, ItemIndex.Iron, 1);
        DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport,
            batchDestination, ItemIndex.Iron, 3);
        Tick();
        Tick();
        EvaluateRoutes();

        Simulation.UpdateAndComplete(_decision);
        var plans = Plans();
        Assert.AreEqual(4, plans.Length);
        foreach (var entry in plans)
        {
            Assert.AreEqual(source, entry.Candidate.Source);
            Assert.AreEqual(entry.Candidate.Destination == singleDestination ? 1 : 3, entry.Candidate.Quantity);
        }

        InventoryTestUtility.Take(_entityManager, source, 0, 2);
        Simulation.UpdateAndComplete(_decision);
        plans = Plans();
        Assert.AreEqual(4, plans.Length);
        foreach (var entry in plans)
        {
            Assert.AreEqual(source, entry.Candidate.Source);
            Assert.AreEqual(1, entry.Candidate.Quantity);
        }
    }

    [Test]
    public void FullyReservedTransport_SkipsNewRoutesUntilTheCurrentAssignmentWillReleaseItsClaim()
    {
        Entity source = Storage(new int2(-2, 0), 3);
        Entity destination = Storage(new int2(2, 0), 0);
        Worker(float3.zero);
        Entity task = PrepareTransport(destination, 3);
        Entity assigned = PublishReservation(task);
        Entity standby = Worker(new float3(0, 1, 0));
        Assert.AreEqual(3, _entityManager.GetComponentData<DroneTransportProgress>(task).ReservedQuantity);

        Tick();
        using var routes = _entityManager.CreateEntityQuery(typeof(DroneRouteEvaluationRequest));
        using (var before = routes.ToComponentDataArray<DroneRouteEvaluationRequest>(Allocator.Temp))
        {
            Assert.IsFalse(before.ToArray().Any(route => route.Worker == standby && route.Destination == destination));
        }

        var assignment = _entityManager.GetComponentData<DroneTaskAssignment>(assigned);
        assignment.State = DroneTaskAssignmentStateEnum.Retargeting;
        assignment.NextAction = DroneActionKindEnum.None;
        _entityManager.SetComponentData(assigned, assignment);

        Tick();
        Assert.AreEqual(0, _entityManager.GetComponentData<DroneTransportProgress>(task).ReservedQuantity);
        using var after = routes.ToComponentDataArray<DroneRouteEvaluationRequest>(Allocator.Temp);
        Assert.IsTrue(after.ToArray().Any(route => route.Worker == standby && route.Source == source && route.Destination == destination));
    }

    [Test]
    public void NetworkTaskCandidates_KeepOriginalTaskOrderForEveryWorker()
    {
        SetBounds(_station, -4, -4, 4, 4);
        PreparedStation(6, -4, 14, 4);
        Storage(new int2(-2, 0), 2);
        Storage(new int2(12, 0), 2);
        Entity leftDestination = Storage(new int2(0, 2), 0);
        Entity rightDestination = Storage(new int2(10, 2), 0);
        Entity sharedDestination = Storage(new int2(4, 2), 0);
        _entityManager.SetComponentData(sharedDestination, new BuildingFootprint(new int2(3, 1)));
        Entity firstLeftWorker = Worker(float3.zero);
        Entity secondLeftWorker = Worker(new float3(1, 0, 0));
        Entity rightWorker = Worker(new float3(10, 0, 0));
        foreach (Entity destination in new[] { leftDestination, rightDestination, sharedDestination })
        {
            DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport,
                destination, ItemIndex.Iron, 1);
        }
        Tick();
        using var taskQuery = _entityManager.CreateEntityQuery(ComponentType.ReadOnly<DroneLogisticsTask>());
        using var tasks = taskQuery.ToComponentDataArray<DroneLogisticsTask>(Allocator.Temp);
        var orderedTargets = tasks.ToArray().Select(task => task.Target).ToArray();
        Tick();

        using var routeQuery = _entityManager.CreateEntityQuery(typeof(DroneRouteEvaluationRequest));
        using var routes = routeQuery.ToComponentDataArray<DroneRouteEvaluationRequest>(Allocator.Temp);
        var orderedRoutes = routes.ToArray().OrderBy(route => route.EvaluationRevision).ToArray();
        Assert.AreEqual(6, orderedRoutes.Length);
        foreach (Entity worker in new[] { firstLeftWorker, secondLeftWorker })
        {
            CollectionAssert.AreEqual(orderedTargets.Where(target => target != rightDestination),
                orderedRoutes.Where(route => route.Worker == worker).Select(route => route.Destination));
        }
        CollectionAssert.AreEqual(orderedTargets.Where(target => target != leftDestination),
            orderedRoutes.Where(route => route.Worker == rightWorker).Select(route => route.Destination));
    }

    [TestCase(DroneLogisticsTaskKindEnum.StorageImport, true)]
    [TestCase(DroneLogisticsTaskKindEnum.StorageImport, false)]
    [TestCase(DroneLogisticsTaskKindEnum.StorageExport, true)]
    [TestCase(DroneLogisticsTaskKindEnum.StorageExport, false)]
    public void ClosedTransportRejectsTargetOrSkipsCounterpart(DroneLogisticsTaskKindEnum kind, bool blockTarget)
    {
        bool import = kind == DroneLogisticsTaskKindEnum.StorageImport;
        var source = Storage(new int2(-1, 0), 2);
        var destination = Storage(new int2(1, 0), 0);
        Worker(float3.zero);
        if (import == blockTarget) _entityManager.AddComponent<DroneInputDisabled>(destination);
        else _entityManager.AddComponent<DroneOutputDisabled>(source);
        var request = DroneTaskRequestUtility.SubmitCreate(_entityManager, kind,
            import ? destination : source, ItemIndex.Iron, 2);
        Tick();
        var result = Result(request);
        Tick();
        EvaluateRoutes();
        Tick();
        Assert.AreEqual(0, Plans().Length);
        Assert.AreEqual(0, _entityManager.GetBuffer<DroneTransportPendingReservationElement>(_candidates).Length);
        if (blockTarget)
        {
            Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, result.Status);
            using var tasks = _entityManager.CreateEntityQuery(typeof(DroneTransportRequirement));
            Assert.IsTrue(tasks.IsEmptyIgnoreFilter);
            return;
        }

        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, result.Status);
        Assert.AreEqual(0, _entityManager.GetComponentData<DroneTransportProgress>(result.Task).ReservedQuantity);
        var far = Storage(new int2(4, 0), import ? 2 : 0);
        Tick();
        EvaluateRoutes();
        Tick();
        Assert.AreEqual(1, Plans().Length);
        Assert.AreEqual(far, import ? Plans()[0].Candidate.Source : Plans()[0].Candidate.Destination);
    }

    [Test]
    public void RequestKeyKeepsDirectionAndItem_AndRejectsInvalidQuantityOrUnsupportedBuilding()
    {
        Entity storage = Storage(int2.zero, 0);
        Entity importIron = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport, storage, ItemIndex.Iron, 2);
        Entity importCopper = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport, storage, ItemIndex.Copper, 3);
        Entity exportIron = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageExport, storage, ItemIndex.Iron, 2);
        Entity zero = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport, storage, ItemIndex.Iron, 0);
        Entity negative = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport, storage, ItemIndex.Iron, -1);
        Entity crafter = Entities.CreateCrafter(new int2(2, 0));
        Entity unsupportedTarget = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport, crafter, ItemIndex.Iron, 2);
        Tick();
        Assert.AreNotEqual(Result(importIron).Task, Result(importCopper).Task);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, Result(exportIron).Status);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(zero).Status);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(negative).Status);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(unsupportedTarget).Status);
        using var tasks = _entityManager.CreateEntityQuery(typeof(DroneTransportRequirement));
        Assert.AreEqual(3, tasks.CalculateEntityCount());
    }

    [Test]
    public void CurrentStationDecision_AdmitsNewBridgeBeforePublicNetworkIsUpdated()
    {
        _entityManager.DestroyEntity(_station);
        Entities.PrepareBuildingConfiguration(TestBuildingIds.DroneStation);
        using var configQuery = _entityManager.CreateEntityQuery(typeof(BuildingConfigElement));
        var configs = _entityManager.GetBuffer<BuildingConfigElement>(configQuery.GetSingletonEntity());
        for (int i = 0; i < configs.Length; i++)
        {
            if (configs[i].BuildingId == TestBuildingIds.DroneStation)
            {
                var config = configs[i];
                config.DroneStation.RangeInChunks = 0;
                configs[i] = config;
            }
        }
        Entity first = ActualStation(int2.zero, 1);
        Entity last = ActualStation(new int2(4, 0), 2);
        Entity source = Storage(new int2(0, 1), 2);
        Entity destination = Storage(new int2(5, 1), 0);
        Worker(new float3(1, 1, 0));
        var networkSystem = _world.GetOrCreateSystem<DroneStationNetworkDecisionSystem>();
        Simulation.UpdateAndComplete(networkSystem);
        DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport, destination, ItemIndex.Iron, 2);
        Tick(); Tick();
        Assert.AreEqual(0, Plans().Length);
        ActualStation(new int2(2, 0), 3);
        Simulation.UpdateAndComplete(networkSystem);
        Assert.AreEqual(first, _entityManager.GetComponentData<DroneStationNetworkDecision>(last).RepresentativeStation);
        Assert.AreEqual(Entity.Null, _entityManager.GetComponentData<DroneStationNetwork>(last).RepresentativeStation);
        Tick(); EvaluateRoutes(); Tick();
        Assert.AreEqual(1, Plans().Length);
        Assert.AreEqual(source, Plans()[0].Candidate.Source);
        _entityManager.AddComponent<Disabled>(first);
        Simulation.UpdateAndComplete(networkSystem);
        Tick();
        Assert.AreEqual(0, Plans().Length);
    }

    [TestCase(DroneLogisticsTaskKindEnum.StorageImport)]
    [TestCase(DroneLogisticsTaskKindEnum.StorageExport)]
    public void MultipleWorkers_ShareOneGoal_AndUnpublishedAmountsAreReturnedBeforeReplanning(DroneLogisticsTaskKindEnum kind)
    {
        Entity source = Storage(new int2(-2, 0), 6);
        Entity destination = Storage(new int2(2, 0), 0);
        Worker(float3.zero);
        Worker(new float3(0, 1, 0));
        Entity target = kind == DroneLogisticsTaskKindEnum.StorageImport ? destination : source;
        Entity request = DroneTaskRequestUtility.SubmitCreate(_entityManager, kind, target, ItemIndex.Iron, 5);
        Tick();
        Entity task = Result(request).Task;
        Tick();
        EvaluateRoutes();
        Tick();
        var pending = _entityManager.GetBuffer<DroneTransportPendingReservationElement>(_candidates);
        Assert.AreEqual(2, pending.Length);
        Assert.AreEqual(3, pending[0].Reservation.RemainingQuantity);
        Assert.AreEqual(2, pending[1].Reservation.RemainingQuantity);
        Assert.AreNotEqual(pending[0].Candidate.Worker, pending[1].Candidate.Worker);
        Assert.AreEqual(5, _entityManager.GetComponentData<DroneTransportProgress>(task).ReservedQuantity);
        Assert.AreEqual(6, DroneSchedulingUtility.CountInventory(_entityManager, source, ItemIndex.Iron));

        // 후속 배차 소비자를 대역으로 호출하고 같은 EndSimulation에 배정/확보 기록/수행자 연결을 게시한다.
        Entity active = PublishReservation(task);
        Tick();
        pending = _entityManager.GetBuffer<DroneTransportPendingReservationElement>(_candidates);
        Assert.AreEqual(1, pending.Length);
        Assert.AreEqual(2, pending[0].Reservation.RemainingQuantity);
        Assert.AreEqual(5, _entityManager.GetComponentData<DroneTransportProgress>(task).ReservedQuantity);

        var progress = _entityManager.GetComponentData<DroneTransportProgress>(task);
        var activeReservation = _entityManager.GetComponentData<DroneTransportReservation>(active);
        Assert.IsTrue(DroneTransportReservationUtility.TryReduce(ref progress, ref activeReservation, 1));
        _entityManager.SetComponentData(task, progress);
        _entityManager.SetComponentData(active, activeReservation);
        Tick();
        pending = _entityManager.GetBuffer<DroneTransportPendingReservationElement>(_candidates, true);
        Assert.AreEqual(3, pending[0].Reservation.RemainingQuantity);
        progress = _entityManager.GetComponentData<DroneTransportProgress>(task);
        Assert.AreEqual(4, progress.ReservedQuantity);
        Assert.AreEqual(0, progress.DeliveredQuantity);
        DroneTransportReservationUtility.Release(ref progress, ref activeReservation);
        DroneTransportReservationUtility.Release(ref progress, ref activeReservation);
        Assert.AreEqual(3, progress.ReservedQuantity);
        _entityManager.SetComponentData(task, progress);
        _entityManager.SetComponentData(active, activeReservation);
        var completed = _entityManager.GetComponentData<DroneTaskAssignment>(active);
        completed.State = DroneTaskAssignmentStateEnum.Completed;
        _entityManager.SetComponentData(active, completed);
        Tick();
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        Assert.IsFalse(_entityManager.Exists(task));
        Assert.AreEqual(0, _entityManager.GetBuffer<DroneTransportPendingReservationElement>(_candidates).Length);
    }

    [Test]
    public void StorageSuccess_CreditsOnlyItsReservationRoot_AndPickupDoesNotCompleteEitherDirection()
    {
        Entity source = Storage(new int2(-2, 0), 6);
        Entity destination = Storage(new int2(2, 0), 0);
        Entity worker = Worker(float3.zero);
        Entity importRequest = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport,
            destination, ItemIndex.Iron, 5);
        Entity exportRequest = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageExport,
            source, ItemIndex.Iron, 5);
        Tick();
        Entity importTask = Result(importRequest).Task;
        Entity exportTask = Result(exportRequest).Task;
        Tick();
        EvaluateRoutes();
        Tick();
        var pending = _entityManager.GetBuffer<DroneTransportPendingReservationElement>(_candidates);
        Assert.AreEqual(1, pending.Length, "동일 수행자는 먼저 생성된 반입만 선택한다.");
        Assert.AreEqual(importTask, pending[0].Candidate.Task);
        int importIndex = 0;
        var approval = pending[importIndex];
        var reservation = DroneTransportReservationUtility.Take(ref approval);
        pending[importIndex] = approval;
        Assert.AreEqual(0, DroneTransportReservationUtility.Take(ref approval).RemainingQuantity);
        var progress = _entityManager.GetComponentData<DroneTransportProgress>(importTask);
        int collected = CollectIronForSettlement(source, worker, 2);
        Assert.AreEqual(2, collected);
        Assert.IsTrue(DroneTransportReservationUtility.TryReduce(ref progress, ref reservation, collected));
        Assert.AreEqual(0, progress.DeliveredQuantity);
        Assert.AreEqual(0, _entityManager.GetComponentData<DroneTransportProgress>(exportTask).DeliveredQuantity);
        Entities.CreateStoredItem(destination, ItemIndex.Iron);
        Entities.CreateStoredItem(destination, ItemIndex.Iron);
        int stored = StoreIronForSettlement(worker, destination, collected);
        Assert.AreEqual(1, stored);
        Assert.IsTrue(DroneTransportReservationUtility.TryRecordDelivery(ref progress, ref reservation, stored));
        Assert.AreEqual(1, progress.DeliveredQuantity);
        Assert.AreEqual(1, progress.ReservedQuantity);
        Assert.AreEqual(1, reservation.RemainingQuantity);
        Assert.IsFalse(DroneTransportReservationUtility.TryRecordDelivery(ref progress, ref reservation, 2));
        Assert.IsFalse(DroneTransportReservationUtility.TryReduce(ref progress, ref reservation, 2));
        DroneTransportReservationUtility.Release(ref progress, ref reservation);
        _entityManager.SetComponentData(importTask, progress);
        var otherProgress = _entityManager.GetComponentData<DroneTransportProgress>(exportTask);
        Assert.AreEqual(0, otherProgress.DeliveredQuantity);
        Assert.AreEqual(0, otherProgress.ReservedQuantity, "미선택 반출은 목표량을 확보하지 않는다.");
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, worker));
        Assert.AreEqual(3, DroneSchedulingUtility.CountInventory(_entityManager, destination, ItemIndex.Iron));
        Assert.AreEqual(5, _entityManager.GetComponentData<DroneTransportRequirement>(importTask).Quantity);
    }

    [Test]
    public void LastDelivery_WaitsForNextDecision_AndClosedRootWaitsForUnconsumedActionResult()
    {
        Entity source = Storage(new int2(-2, 0), 1);
        Entity destination = Storage(new int2(2, 0), 0);
        Entity worker = Worker(float3.zero);
        Entity task = PrepareTransport(destination, 1);
        Entity assignmentEntity = PublishReservation(task);
        Simulation.UpdateAndComplete(_decision);
        Simulation.UpdateAndComplete(_reservation);
        Simulation.UpdateAndComplete(_execution);

        // 후속 납품 소유자를 대역으로 호출해 실물 보관 성공량을 정산한다. 자동 도착 신호는 만들지 않는다.
        Assert.AreEqual(1, CollectIronForSettlement(source, worker, 1));
        int stored = StoreIronForSettlement(worker, destination, 1);
        Assert.AreEqual(1, stored);
        var reservation = _entityManager.GetComponentData<DroneTransportReservation>(assignmentEntity);
        var progress = _entityManager.GetComponentData<DroneTransportProgress>(task);
        Assert.IsTrue(DroneTransportReservationUtility.TryRecordDelivery(ref progress, ref reservation, stored));
        _entityManager.SetComponentData(task, progress);
        _entityManager.SetComponentData(assignmentEntity, reservation);
        var assignment = _entityManager.GetComponentData<DroneTaskAssignment>(assignmentEntity);
        assignment.State = DroneTaskAssignmentStateEnum.Completed;
        assignment.NextAction = DroneActionKindEnum.None;
        _entityManager.SetComponentData(assignmentEntity, assignment);
        Entity resultEntity = _entityManager.CreateEntity(typeof(DroneItemTransferResult));
        _entityManager.SetComponentData(resultEntity, new DroneItemTransferResult
        {
            Action = new DroneActionIdentity { Assignment = assignmentEntity, AssignmentRevision = 1, Sequence = 1, Worker = worker },
            Status = DroneItemTransferStatusEnum.Completed,
            MovedQuantity = stored
        });
        Simulation.UpdateAndComplete(_lifecycle);
        Simulation.UpdateAndComplete(_publish);
        _end.Update();
        Assert.AreEqual(DroneLogisticsTaskStateEnum.Open, _entityManager.GetComponentData<DroneLogisticsTask>(task).State);
        Tick();
        Assert.AreEqual(DroneLogisticsTaskStateEnum.Closed, _entityManager.GetComponentData<DroneLogisticsTask>(task).State);
        Assert.IsTrue(_entityManager.Exists(assignmentEntity));
        Tick();
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneTransportProgress>(task).DeliveredQuantity);
        Assert.AreEqual(0, _entityManager.GetComponentData<DroneTransportProgress>(task).ReservedQuantity);
        Assert.IsTrue(DroneActionRequestUtility.TryConsumeResult(_entityManager, resultEntity, out _));
        Tick();
        Assert.IsFalse(_entityManager.Exists(assignmentEntity));
        Tick();
        Assert.IsFalse(_entityManager.Exists(task));
    }

    [Test]
    public void WaitingKeepsClaim_AndRetargetingReturnsOnlyUndeliveredQuantityWithoutLosingCargo()
    {
        Entity source = Storage(new int2(-2, 0), 3);
        Entity destination = Storage(new int2(2, 0), 0);
        Entity worker = Worker(float3.zero);
        Entity task = PrepareTransport(destination, 3);
        Entity assignmentEntity = PublishReservation(task);
        Assert.AreEqual(3, CollectIronForSettlement(source, worker, 3));
        Assert.AreEqual(1, StoreIronForSettlement(worker, destination, 1));
        var reservation = _entityManager.GetComponentData<DroneTransportReservation>(assignmentEntity);
        var progress = _entityManager.GetComponentData<DroneTransportProgress>(task);
        Assert.IsTrue(DroneTransportReservationUtility.TryRecordDelivery(ref progress, ref reservation, 1));
        _entityManager.SetComponentData(task, progress);
        _entityManager.SetComponentData(assignmentEntity, reservation);
        var assignment = _entityManager.GetComponentData<DroneTaskAssignment>(assignmentEntity);
        assignment.State = DroneTaskAssignmentStateEnum.MovingToDestination;
        assignment.NextAction = DroneActionKindEnum.StoreCargo;
        _entityManager.SetComponentData(assignmentEntity, assignment);
        SetCargoOrigin(worker, DroneCargoOriginEnum.Recovery);
        var observation = _entityManager.GetComponentData<DroneWorkerObservation>(worker);
        observation.CanAcceptTask = false;
        _entityManager.SetComponentData(worker, observation);
        Tick();
        Assert.AreEqual(2, _entityManager.GetComponentData<DroneTransportProgress>(task).ReservedQuantity);
        assignment.State = DroneTaskAssignmentStateEnum.Retargeting;
        assignment.NextAction = DroneActionKindEnum.None;
        _entityManager.SetComponentData(assignmentEntity, assignment);
        Tick();
        Tick();
        progress = _entityManager.GetComponentData<DroneTransportProgress>(task);
        Assert.AreEqual(1, progress.DeliveredQuantity);
        Assert.AreEqual(0, progress.ReservedQuantity);
        Assert.AreEqual(0, _entityManager.GetComponentData<DroneTransportReservation>(assignmentEntity).RemainingQuantity);
        Assert.AreEqual(2, InventoryTestUtility.Count(_entityManager, worker));
        Assert.AreEqual(assignmentEntity, _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Retargeting, _entityManager.GetComponentData<DroneTaskAssignment>(assignmentEntity).State);
    }

    [Test]
    public void DetachedClaimIsReturnedBeforeApprovedCancellationWithoutRetry()
    {
        Entity source = Storage(new int2(-2, 0), 3);
        Entity destination = Storage(new int2(2, 0), 0);
        Worker(float3.zero);
        Entity task = PrepareTransport(destination, 3);
        var pending = _entityManager.GetBuffer<DroneTransportPendingReservationElement>(_candidates);
        var approval = pending[0];
        var detached = DroneTransportReservationUtility.Take(ref approval);
        pending[0] = approval;
        Entity orphan = _entityManager.CreateEntity(typeof(DroneTransportReservation));
        _entityManager.SetComponentData(orphan, detached);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        Assert.AreEqual(0, _entityManager.GetComponentData<DroneTransportReservation>(orphan).RemainingQuantity);
        Assert.IsFalse(_entityManager.Exists(task));
        Assert.AreEqual(3, DroneSchedulingUtility.CountInventory(_entityManager, source, ItemIndex.Iron));
        Entity retry = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(retry).Status);
        Assert.IsFalse(_entityManager.Exists(task));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RemovedFixedTarget_ReleasesClaim_AndKeepsOnlyLoadedWorkerConnected(bool loaded) =>
        CheckInvalidTarget(loaded, false);

    [TestCase(false)]
    [TestCase(true)]
    public void ClosedEndpointBeforePublicationReturnsTheWholeClaim(bool blockSource)
    {
        var source = Storage(new int2(-2, 0), 2);
        var destination = Storage(new int2(2, 0), 0);
        var worker = Worker(float3.zero);
        var task = PrepareTransport(destination, 2);
        Assert.AreEqual(2, _entityManager.GetComponentData<DroneTransportProgress>(task).ReservedQuantity);
        if (blockSource) _entityManager.AddComponent<DroneOutputDisabled>(source);
        else _entityManager.AddComponent<DroneInputDisabled>(destination);

        Simulation.UpdateAndComplete(_publish);
        _end.Update();
        Assert.AreEqual(0, _entityManager.GetComponentData<DroneTransportProgress>(task).ReservedQuantity);
        Assert.AreEqual(Entity.Null, _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment);
        Assert.AreEqual(2, InventoryTestUtility.Count(_entityManager, source));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, destination));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void BlockedImportReleasesReservationAndPreservesCargo(bool loaded) =>
        CheckInvalidTarget(loaded, true);

    private void CheckInvalidTarget(bool loaded, bool blocked)
    {
        Entity source = Storage(new int2(-2, 0), 2);
        Entity destination = Storage(new int2(2, 0), 0);
        Entity worker = Worker(float3.zero);
        Entity task = PrepareTransport(destination, 2);
        Entity assignmentEntity = PublishReservation(task);
        if (loaded)
        {
            Assert.AreEqual(2, CollectIronForSettlement(source, worker, 2));
            var assignment = _entityManager.GetComponentData<DroneTaskAssignment>(assignmentEntity);
            assignment.State = DroneTaskAssignmentStateEnum.MovingToDestination;
            assignment.NextAction = DroneActionKindEnum.StoreCargo;
            _entityManager.SetComponentData(assignmentEntity, assignment);
            SetCargoOrigin(worker, DroneCargoOriginEnum.Recovery);
        }
        if (blocked)
        {
            _entityManager.AddComponent<DroneInputDisabled>(destination);
            _entityManager.AddComponent<DroneInputDisabled>(source);
            if (loaded) Entities.CreateStoredItem(destination, ItemIndex.Copper);
            Assert.AreEqual(0, DroneItemTransferUtility.CollectionLimit(_entityManager, assignmentEntity,
                _entityManager.GetComponentData<DroneTaskAssignment>(assignmentEntity)));
            Assert.AreEqual(loaded ? 0 : 2, InventoryTestUtility.Count(_entityManager, source));
        }
        else
        {
            _entityManager.DestroyEntity(destination);
        }
        Tick();
        Assert.AreEqual(DroneLogisticsTaskStateEnum.Closed, _entityManager.GetComponentData<DroneLogisticsTask>(task).State);
        Assert.AreEqual(0, _entityManager.GetComponentData<DroneTransportProgress>(task).ReservedQuantity);
        Assert.AreEqual(0, _entityManager.GetComponentData<DroneTransportProgress>(task).DeliveredQuantity);
        Assert.AreEqual(loaded ? assignmentEntity : Entity.Null,
            _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment);
        if (loaded)
        {
            Assert.AreEqual(2, InventoryTestUtility.Count(_entityManager, worker));
            Assert.AreEqual(DroneTaskAssignmentStateEnum.Retargeting, _entityManager.GetComponentData<DroneTaskAssignment>(assignmentEntity).State);
            Tick(publishAssignments: true);
            Assert.AreEqual(0, _entityManager.GetComponentData<DroneTransportProgress>(task).ReservedQuantity);
            EvaluateRoutes();
            Tick(publishAssignments: true);
            var retargeted = _entityManager.GetComponentData<DroneTaskAssignment>(assignmentEntity);
            Assert.AreEqual(DroneTaskAssignmentStateEnum.MovingToDestination, retargeted.State);
            Assert.AreEqual(DroneActionKindEnum.StoreCargo, retargeted.NextAction);
            Assert.AreEqual(source, retargeted.Destination);
            Assert.Greater(retargeted.Revision, 1u);
            Tick(publishAssignments: true);
            var nextTick = _entityManager.GetComponentData<DroneTaskAssignment>(assignmentEntity);
            Assert.AreEqual(DroneTaskAssignmentStateEnum.MovingToDestination, nextTick.State);
            Assert.AreEqual(retargeted.Revision, nextTick.Revision);
            Assert.IsFalse(_entityManager.HasComponent<DroneTransportReservation>(assignmentEntity));
            Assert.AreEqual(2, InventoryTestUtility.Count(_entityManager, worker));
            Assert.AreEqual(0, _entityManager.GetComponentData<DroneTransportProgress>(task).ReservedQuantity);
        }
        else
        {
            Assert.IsFalse(_entityManager.Exists(assignmentEntity));
            Tick(publishAssignments: true);
            Assert.IsFalse(_entityManager.Exists(task));
        }
    }

    private Entity PrepareTransport(Entity destination, int quantity)
    {
        Entity request = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport,
            destination, ItemIndex.Iron, quantity);
        Tick();
        Entity task = Result(request).Task;
        Tick();
        EvaluateRoutes();
        Tick();
        return task;
    }

    private Entity PublishReservation(Entity task)
    {
        var pending = _entityManager.GetBuffer<DroneTransportPendingReservationElement>(_candidates);
        int index = 0;
        while (pending[index].Candidate.Task != task)
        {
            index++;
        }
        var approval = pending[index];
        var reservation = DroneTransportReservationUtility.Take(ref approval);
        pending[index] = approval;
        var ecb = _end.CreateCommandBuffer();
        Entity assignment = ecb.CreateEntity();
        ecb.AddComponent(assignment, reservation);
        ecb.AddComponent(assignment, new DroneTaskAssignment
        {
            Task = task, Worker = approval.Candidate.Worker, Source = approval.Candidate.Source,
            Destination = approval.Candidate.Destination, ItemType = approval.Candidate.ItemType,
            OriginalTaskCreationSequence = _entityManager.GetComponentData<DroneLogisticsTask>(task).CreationSequence,
            AssignedQuantity = reservation.RemainingQuantity, Revision = 1,
            State = DroneTaskAssignmentStateEnum.MovingToSource, NextAction = DroneActionKindEnum.CollectFromStorage
        });
        ecb.SetComponent(approval.Candidate.Worker, new DroneWorkerAssignment { Assignment = assignment });
        _end.Update();
        return _entityManager.GetComponentData<DroneWorkerAssignment>(approval.Candidate.Worker).Assignment;
    }

    // 이 fixture는 이동·행동 시스템을 실행하지 않는다. 확보량 정산의 입력에는 실제 옮긴 수량만 전달한다.
    private int CollectIronForSettlement(Entity source, Entity worker, int requested)
    {
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, worker));
        var slots = _entityManager.GetBuffer<StorageSlotElement>(source);
        int moved = 0;
        for (int index = 0; index < slots.Length && moved < requested; index++)
        {
            if (slots[index].ItemType != ItemIndex.Iron)
            {
                continue;
            }
            int quantity = math.min(slots[index].Quantity, requested - moved);
            InventoryTestUtility.Take(_entityManager, source, index, quantity);
            moved += quantity;
        }
        if (moved > 0)
        {
            InventoryTestUtility.Add(_entityManager, worker, ItemIndex.Iron, quantity: moved);
        }
        return moved;
    }

    private int StoreIronForSettlement(Entity worker, Entity destination, int requested)
    {
        var cargo = _entityManager.GetComponentData<DroneCargoState>(worker);
        Assert.AreEqual(ItemIndex.Iron, cargo.ItemType);
        int planned = math.min(requested, cargo.Quantity);
        using var registry = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        Entity registryEntity = registry.GetSingletonEntity();
        int moved = 0;
        while (moved < planned)
        {
            int slot = DroneSchedulingUtility.FindStorageSlot(_entityManager, destination, cargo.ItemType, registryEntity);
            if (slot < 0)
            {
                break;
            }
            InventoryTestUtility.Add(_entityManager, destination, cargo.ItemType, slot);
            moved++;
        }
        cargo.Quantity -= moved;
        _entityManager.SetComponentData(worker, cargo.Quantity == 0 ? default : cargo);
        return moved;
    }

    private Entity PreparedStation(long minX, long minY, long maxX, long maxY)
    {
        Entity station = _entityManager.CreateEntity(typeof(DroneStation), typeof(DroneStationNetworkDecision));
        SetBounds(station, minX, minY, maxX, maxY);
        return station;
    }

    private void SetBounds(Entity station, long minX, long minY, long maxX, long maxY)
    {
        _entityManager.SetComponentData(station, new DroneStationNetworkDecision
        {
            RepresentativeStation = station,
            ActivityBounds = new DroneStationActivityBounds { MinX = minX, MinY = minY, MaxX = maxX, MaxY = maxY }
        });
    }

    private Entity ActualStation(int2 position, ulong stamp)
    {
        Entity station = Entities.CreateBuilding(TestBuildingIds.DroneStation, position, new int2(3, 3));
        _entityManager.AddComponent<DroneStation>(station);
        _entityManager.AddComponent<DroneStationNetworkDecision>(station);
        _entityManager.AddComponent<DroneStationNetwork>(station);
        _entityManager.AddComponentData(station, new PlacementStamp(stamp, 0));
        return station;
    }

    [Test]
    public void ExplicitInputAndProductExports_KeepSeparateGoalsAndPublishTheirAreas()
    {
        Entity target = BuildingWithIronInput(TestBuildingIds.Crafter);
        _entityManager.AddBuffer<ProductSlotElement>(target).Add(new ProductSlotElement(0, ItemIndex.Iron, 1));
        Storage(new int2(4, 0), 0);
        Entity worker = Worker(new float3(-1, 0, 0));
        Entity inputRequest = DroneTaskRequestUtility.SubmitTransport(_entityManager, DroneLogisticsTaskKindEnum.StorageExport,
            target, ItemIndex.Iron, 2, DroneTransportAreaEnum.Input);
        Entity productRequest = DroneTaskRequestUtility.SubmitTransport(_entityManager, DroneLogisticsTaskKindEnum.StorageExport,
            target, ItemIndex.Iron, 1, DroneTransportAreaEnum.Product);
        Entity duplicate = DroneTaskRequestUtility.SubmitTransport(_entityManager, DroneLogisticsTaskKindEnum.StorageExport,
            target, ItemIndex.Iron, 9, DroneTransportAreaEnum.Input);
        Tick();
        Entity inputTask = Result(inputRequest).Task;
        Entity productTask = Result(productRequest).Task;
        Assert.AreNotEqual(inputTask, productTask);
        Assert.AreEqual(inputTask, Result(duplicate).Task);
        Assert.AreEqual(2, _entityManager.GetComponentData<DroneTransportRequirement>(inputTask).Quantity);
        Tick();
        EvaluateRoutes();
        Tick(publishAssignments: true);
        Entity assignment = _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
        Assert.AreNotEqual(Entity.Null, assignment);
        Assert.AreEqual(DroneTransportAreaEnum.Input, _entityManager.GetComponentData<DroneTaskAssignment>(assignment).SourceArea);
        Assert.AreEqual(DroneTransportAreaEnum.GeneralStorage, _entityManager.GetComponentData<DroneTaskAssignment>(assignment).DestinationArea);
        Assert.AreEqual(2, InventoryTestUtility.Count(_entityManager, target));
        Assert.AreEqual(1, _entityManager.GetBuffer<ProductSlotElement>(target).Length);
    }

    [Test]
    public void InvalidatedDroneTransport_RetargetsAndStoresCargoUsingExistingRecoverySlots()
    {
        Entity source = Storage(new int2(-4, 0), 0);
        Entities.CreateStoredItem(source, ItemIndex.Drone, 0);
        Entity target = Storage(new int2(4, 0), 0);
        Entity worker = Worker(float3.zero);
        _entityManager.AddComponentData(worker, Unity.Transforms.LocalTransform.Identity);
        _entityManager.AddComponentData(worker, new DroneBatteryState { CurrentCharge = 100f });
        Entity request = DroneTaskRequestUtility.SubmitTransport(_entityManager, DroneLogisticsTaskKindEnum.StorageImport,
            target, ItemIndex.Drone, 1, DroneTransportAreaEnum.GeneralStorage);
        Tick();
        Entity root = Result(request).Task;
        Tick();
        EvaluateRoutes();
        Tick(publishAssignments: true);
        Entity assignmentEntity = _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
        Assert.AreNotEqual(Entity.Null, assignmentEntity);
        InventoryTestUtility.Take(_entityManager, source, 0);
        InventoryTestUtility.Add(_entityManager, worker, ItemIndex.Drone);
        var assignment = _entityManager.GetComponentData<DroneTaskAssignment>(assignmentEntity);
        assignment.State = DroneTaskAssignmentStateEnum.MovingToDestination;
        assignment.NextAction = DroneActionKindEnum.StoreCargo;
        _entityManager.SetComponentData(assignmentEntity, assignment);
        var observation = _entityManager.GetComponentData<DroneWorkerObservation>(worker);
        observation.CanAcceptTask = false;
        _entityManager.SetComponentData(worker, observation);
        Entity near = Storage(new int2(1, 0), 0);
        TestEntityFactory.SetBuildingIdentity(_entityManager, near, TestBuildingIds.DroneStation);
        _entityManager.AddComponentData(near, new DroneStationStorage { DedicatedSlotCount = 1 });
        Storage(new int2(9, 0), 0);
        _entityManager.DestroyEntity(target);
        Tick();
        Tick();
        EvaluateRoutes();
        using (var routes = _entityManager.CreateEntityQuery(typeof(DroneRouteEvaluationRequest)))
        using (var values = routes.ToEntityArray(Allocator.Temp))
        {
            foreach (Entity route in values)
            {
                if (_entityManager.GetComponentData<DroneRouteEvaluationRequest>(route).Destination != near) continue;
                var result = _entityManager.GetComponentData<DroneRouteEvaluationResult>(route);
                result.TotalDistance = 1;
                _entityManager.SetComponentData(route, result);
            }
        }
        Tick(publishAssignments: true);
        assignment = _entityManager.GetComponentData<DroneTaskAssignment>(assignmentEntity);
        Assert.AreEqual(near, assignment.Destination);
        Assert.IsFalse(_entityManager.HasComponent<DroneTransportReservation>(assignmentEntity));
        Assert.IsTrue(DroneTargetPointUtility.TryGetTargetPoint(_entityManager, near, out float2 point));
        observation.Position = new float3(point, 0f);
        observation.Revision++;
        _entityManager.SetComponentData(worker, observation);
        _entityManager.SetComponentData(worker, Unity.Transforms.LocalTransform.FromPosition(observation.Position));
        assignment.State = DroneTaskAssignmentStateEnum.AwaitingDelivery;
        _entityManager.SetComponentData(assignmentEntity, assignment);
        Entity delivery = DroneActionRequestUtility.Submit(_entityManager, new DroneActionReadyRequest
        {
            Action = new DroneActionIdentity
            {
                Assignment = assignmentEntity, AssignmentRevision = assignment.Revision, Sequence = 1,
                Worker = worker, Kind = DroneActionKindEnum.StoreCargo, Target = near
            },
            WorkerObservationRevision = observation.Revision
        });
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneItemTransferDecisionSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneItemTransferExecutionSystem>());
        Simulation.UpdateAndComplete(_lifecycle);
        _end.Update();
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneItemTransferResult>(delivery).MovedQuantity);
        Assert.Greater(InventoryTestUtility.Count(_entityManager, near), 0);
        Assert.AreEqual(0, _entityManager.GetComponentData<DroneTransportProgress>(root).DeliveredQuantity);
    }

    [TestCase(DroneLogisticsTaskKindEnum.StorageImport)]
    [TestCase(DroneLogisticsTaskKindEnum.StorageExport)]
    public void DroneTransport_SkipsNearIneligibleStationAndPublishesFarGeneralStorage(DroneLogisticsTaskKindEnum kind)
    {
        bool import = kind == DroneLogisticsTaskKindEnum.StorageImport;
        Entity target = Storage(int2.zero, 0);
        if (!import)
        {
            Entities.CreateStoredItem(target, ItemIndex.Drone, 0);
        }
        Entity near = Storage(new int2(2, 0), import ? 0 : 1);
        TestEntityFactory.SetBuildingIdentity(_entityManager, near, TestBuildingIds.DroneStation);
        _entityManager.SetComponentData(near, new Storage(2));
        _entityManager.AddComponentData(near, new DroneStationStorage { DedicatedSlotCount = 1 });
        Entity far = Storage(new int2(8, 0), 0);
        if (import)
        {
            Entities.CreateStoredItem(near, ItemIndex.Drone, 1);
            Entities.CreateStoredItem(far, ItemIndex.Drone, 0);
        }
        Entity worker = Worker(new float3(-2, 0, 0));
        Entity request = DroneTaskRequestUtility.SubmitTransport(_entityManager, kind, target,
            ItemIndex.Drone, 1, DroneTransportAreaEnum.GeneralStorage);
        Tick();
        Entity root = Result(request).Task;
        Tick();
        EvaluateRoutes();
        using (var query = _entityManager.CreateEntityQuery(typeof(DroneRouteEvaluationRequest)))
        using (var routes = query.ToEntityArray(Allocator.Temp))
        {
            foreach (Entity route in routes)
            {
                var evaluated = _entityManager.GetComponentData<DroneRouteEvaluationRequest>(route);
                if (evaluated.Source != near && evaluated.Destination != near)
                {
                    continue;
                }
                var result = _entityManager.GetComponentData<DroneRouteEvaluationResult>(route);
                result.TotalDistance = 1;
                _entityManager.SetComponentData(route, result);
            }
        }
        Tick(publishAssignments: true);
        Entity assignmentEntity = _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
        Assert.AreNotEqual(Entity.Null, assignmentEntity, "가까운 부적격 정거장 대신 유효한 먼 창고로 배정해야 한다.");
        var assignment = _entityManager.GetComponentData<DroneTaskAssignment>(assignmentEntity);
        Assert.AreEqual(root, assignment.Task);
        Assert.AreEqual(import ? far : target, assignment.Source);
        Assert.AreEqual(import ? target : far, assignment.Destination);
        Assert.AreEqual(1, assignment.AssignedQuantity);
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneTransportProgress>(root).ReservedQuantity);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, worker));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, near));
        Tick(publishAssignments: true);
        var next = _entityManager.GetComponentData<DroneTaskAssignment>(assignmentEntity);
        Assert.AreEqual(assignment.Source, next.Source);
        Assert.AreEqual(assignment.Destination, next.Destination);
        Assert.AreEqual(assignment.Revision, next.Revision);
    }

    [Test]
    public void DroneItemTransport_ExportsFromGeneralSlotsAndRequiresFreeDedicatedSpaceAtDestination()
    {
        Entity source = Entities.CreateBuilding(TestBuildingIds.DroneStation, int2.zero, new int2(1));
        Entity destination = Entities.CreateBuilding(TestBuildingIds.DroneStation, new int2(4, 0), new int2(1));
        foreach (Entity station in new[] { source, destination })
        {
            _entityManager.AddComponentData(station, new Storage(2));
            _entityManager.AddComponentData(station, new DroneStationStorage { DedicatedSlotCount = 1 });
            InventoryTestUtility.Initialize(_entityManager, station);
        }
        using var registry = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        int maxStack = ItemRegistry.GetMaxStack(_entityManager.GetBuffer<ItemConfigElement>(registry.GetSingletonEntity(), true), ItemIndex.Drone);
        Entities.CreateStoredItem(source, ItemIndex.Drone, 1);
        Entity worker = Worker(new float3(-1, 0, 0));
        Entity request = DroneTaskRequestUtility.SubmitTransport(_entityManager, DroneLogisticsTaskKindEnum.StorageImport,
            destination, ItemIndex.Drone, 1, DroneTransportAreaEnum.GeneralStorage);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, Result(request).Status);
        Tick();
        EvaluateRoutes();
        Tick(publishAssignments: true);
        Assert.AreEqual(Entity.Null, _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment,
            "출발 정거장의 전용 칸에 보관된 드론은 일반 반출 대상에서 제외한다.");
        var stored = _entityManager.GetBuffer<StorageSlotElement>(source);
        stored[0] = stored[1];
        stored[1] = default;
        InventoryTestUtility.Add(_entityManager, destination, ItemIndex.Drone, 1, maxStack);
        Tick();
        EvaluateRoutes();
        Tick(publishAssignments: true);
        Assert.AreEqual(Entity.Null, _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment,
            "목적지의 일반 칸이 비어 있어도 전용 칸이 만석이면 드론 반입을 배정하지 않는다.");
        InventoryTestUtility.Take(_entityManager, destination, 1, 1);
        Tick();
        EvaluateRoutes();
        Tick(publishAssignments: true);
        Assert.AreNotEqual(Entity.Null, _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment);
    }

    [Test]
    public void ClosedResearchExportStillReservesOnlySurplusForRecovery()
    {
        var lab = BuildingWithIronInput(TestBuildingIds.ResearchBuilding);
        _entityManager.AddComponent<DroneOutputDisabled>(lab);
        _entityManager.AddComponent<ResearchCycleState>(lab);
        _entityManager.AddBuffer<ResearchRecoveryElement>(lab).Add(
            new ResearchRecoveryElement { SlotIndex = 0, ItemType = ItemIndex.Iron, Quantity = 1 });
        var storage = Storage(new int2(4, 0), 0);
        Worker(new float3(-1, 0, 0));
        var manual = DroneTaskRequestUtility.SubmitTransport(_entityManager, DroneLogisticsTaskKindEnum.StorageExport,
            lab, ItemIndex.Iron, 2, DroneTransportAreaEnum.Input);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(manual).Status);
        Tick();
        EvaluateRoutes();
        Tick();
        Assert.AreEqual(1, Plans().Length);
        var plan = Plans()[0].Candidate;
        Assert.AreEqual(lab, plan.Source);
        Assert.AreEqual(storage, plan.Destination);
        Assert.AreEqual(DroneTransportPurposeEnum.ResearchRecovery,
            _entityManager.GetComponentData<DroneLogisticsTask>(plan.Task).Purpose);
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneTransportProgress>(plan.Task).ReservedQuantity);
    }

    [Test]
    public void ResearchExplicitExport_DoesNotMergeWithAutomaticRecoveryOrLoseRequiredMaterials()
    {
        Entity target = BuildingWithIronInput(TestBuildingIds.ResearchBuilding);
        _entityManager.AddComponentData(target, new ResearchCycleState());
        var recovery = _entityManager.AddBuffer<ResearchRecoveryElement>(target);
        recovery.Add(new ResearchRecoveryElement { SlotIndex = 0, ItemType = ItemIndex.Iron, Quantity = 1 });
        Storage(new int2(4, 0), 0);
        Worker(new float3(-1, 0, 0));
        Entity manual = DroneTaskRequestUtility.SubmitTransport(_entityManager, DroneLogisticsTaskKindEnum.StorageExport,
            target, ItemIndex.Iron, 2, DroneTransportAreaEnum.Input);
        Tick();
        Entity manualTask = Result(manual).Task;
        using (var query = _entityManager.CreateEntityQuery(typeof(DroneLogisticsTask)))
        using (var tasks = query.ToEntityArray(Allocator.Temp))
        {
            Assert.AreEqual(2, tasks.Length);
            Assert.AreEqual(DroneTransportPurposeEnum.Explicit, _entityManager.GetComponentData<DroneLogisticsTask>(manualTask).Purpose);
        }
        Tick();
        EvaluateRoutes();
        Tick();
        Assert.AreEqual(2, DroneTransportEndpointUtility.CountSource(_entityManager, target, ItemIndex.Iron, DroneTransportAreaEnum.Input));
        Assert.AreEqual(1, ResearchRecoveryUtility.Count(_entityManager, target, ItemIndex.Iron));
        Assert.IsTrue(Plans().Length > 0);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, manualTask);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        using var remaining = _entityManager.CreateEntityQuery(typeof(DroneLogisticsTask));
        using var values = remaining.ToComponentDataArray<DroneLogisticsTask>(Allocator.Temp);
        Assert.AreEqual(1, values.Length);
        Assert.AreEqual(DroneTransportPurposeEnum.ResearchRecovery, values[0].Purpose);
    }

    private Entity BuildingWithIronInput(int buildingId)
    {
        Entity building = Entities.CreateBuilding(buildingId, int2.zero, new int2(1));
        _entityManager.AddComponentData(building, new Storage(1));
        _entityManager.AddBuffer<BuildingInputSlotElement>(building).Add(new BuildingInputSlotElement(ItemIndex.Iron));
        InventoryTestUtility.Add(_entityManager, building, ItemIndex.Iron, quantity: 2);
        return building;
    }

    private Entity Storage(int2 position, int count)
    {
        Entity storage = Entities.CreateStorage(position, new int2(1, 1), slotCount: count > 3 ? 2 : 1);
        _entityManager.AddComponentData(storage, new PlacementStamp(1, 0));
        for (int i = 0; i < count; i++)
        {
            Entities.CreateStoredItem(storage, ItemIndex.Iron, i / 3);
        }
        return storage;
    }

    private Entity Worker(float3 position)
    {
        Entity worker = _entityManager.CreateEntity(typeof(DroneWorker), typeof(DroneWorkerObservation),
            typeof(DroneWorkerAssignment), typeof(DroneCargoState));
        _entityManager.SetComponentData(worker, new DroneWorkerObservation { Position = position, Revision = 1, CanAcceptTask = true });
        return worker;
    }

    private void Tick(bool publishAssignments = false)
    {
        Simulation.UpdateAndComplete(_decision);
        Simulation.UpdateAndComplete(_reservation);
        Simulation.UpdateAndComplete(_execution);
        Simulation.UpdateAndComplete(_lifecycle);
        if (publishAssignments)
        {
            Simulation.UpdateAndComplete(_publish);
        }
        _end.Update();
    }

    private void EvaluateRoutes()
    {
        using var query = _entityManager.CreateEntityQuery(typeof(DroneRouteEvaluationRequest));
        using var routes = query.ToEntityArray(Allocator.Temp);
        foreach (Entity route in routes)
        {
            var request = _entityManager.GetComponentData<DroneRouteEvaluationRequest>(route);
            var result = new DroneRouteEvaluationResult
            {
                EvaluationRevision = request.EvaluationRevision,
                Status = DroneRouteEvaluationStatusEnum.Reachable,
                TotalDistance = 10
            };
            if (_entityManager.HasComponent<DroneRouteEvaluationResult>(route))
            {
                _entityManager.SetComponentData(route, result);
            }
            else
            {
                _entityManager.AddComponentData(route, result);
            }
        }
    }

    private DynamicBuffer<DroneTransportPlanDecisionElement> Plans() =>
        _entityManager.GetBuffer<DroneTransportPlanDecisionElement>(_candidates, true);

    private DroneTaskRequestResult Result(Entity request)
    {
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, request, out var result));
        return result;
    }
    private void SetCargoOrigin(Entity worker, DroneCargoOriginEnum origin)
    {
        var cargo = _entityManager.GetComponentData<DroneCargoState>(worker);
        cargo.Origin = origin;
        _entityManager.SetComponentData(worker, cargo);
    }

}
