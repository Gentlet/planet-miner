using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>승인 중단/실제 드론 도착/확인 공개/다음 건물 결과와 취소를 실제 소유 단계로 연결한다.</summary>
public class DroneDemolitionTests : EcsWorldTestFixture
{
    private SystemHandle _command;
    private SystemHandle _building;
    private EndCommandEntityCommandBufferSystem _endCommand;
    private EndBuildingEntityCommandBufferSystem _endBuilding;
    private EndSimulationEntityCommandBufferSystem _end;
    private SimulationPreparationGroup _preparation;
    private DroneDecisionGroup _decision;
    private DroneReservationGroup _reservation;
    private DroneExecutionGroup _execution;
    private DroneStateApplyGroup _apply;
    private Entity _station;
    private double _time;

    public override void SetUp()
    {
        base.SetUp();
        Entities.PrepareSimulationConfiguration();
        CreateGameplayPrefabDatabases();
        TestPrefabDatabaseFactory.CreateDrones(_entityManager);
        Assert.IsTrue(DroneConfigInitializationSystem.Initialize(_entityManager));
        _command = _world.GetOrCreateSystem<BuildingDemolitionCommandSystem>();
        _building = _world.GetOrCreateSystem<BuildingLifecycleApplySystem>();
        _endCommand = _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
        _endBuilding = _world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
        _end = _world.GetOrCreateSystemManaged<EndSimulationEntityCommandBufferSystem>();
        _preparation = _world.GetOrCreateSystemManaged<SimulationPreparationGroup>();
        _decision = _world.GetOrCreateSystemManaged<DroneDecisionGroup>();
        _reservation = _world.GetOrCreateSystemManaged<DroneReservationGroup>();
        _execution = _world.GetOrCreateSystemManaged<DroneExecutionGroup>();
        _apply = _world.GetOrCreateSystemManaged<DroneStateApplyGroup>();
        _preparation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneWorkerObservationPreparationSystem>());
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneFlightDecisionSystem>());
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskDecisionSystem>());
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneActionRequestDecisionSystem>());
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneItemTransferDecisionSystem>());
        _reservation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskReservationSystem>());
        _reservation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneReturnReservationSystem>());
        _execution.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneItemTransferExecutionSystem>());
        _execution.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskExecutionSystem>());
        _execution.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneMovementExecutionSystem>());
        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskLifecycleApplySystem>());
        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneMovementApplySystem>());
        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskAssignmentPublishSystem>());
        _preparation.SortSystems(); _decision.SortSystems(); _reservation.SortSystems();
        _execution.SortSystems(); _apply.SortSystems();
        _station = Entities.CreateStorage(new int2(-10, 0), new int2(1, 1), slotCount: 4);
        TestEntityFactory.SetBuildingIdentity(_entityManager, _station, TestBuildingIds.DroneStation);
        _entityManager.AddComponent<DroneStation>(_station);
        _entityManager.AddBuffer<DockedDroneElement>(_station);
        _entityManager.AddComponentData(_station, new DroneStationStorage { DedicatedSlotCount = 2 });
        _entityManager.AddComponentData(_station, new DroneStationNetworkDecision
        {
            RepresentativeStation = _station,
            ActivityBounds = new DroneStationActivityBounds { MinX = -100, MinY = -100, MaxX = 100, MaxY = 100 }
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ActualArrival_ConfirmsAtEndSimulation_AndOnlyTheFollowingEndBuildingRemoves(bool exhaustBattery)
    {
        Entity target = Building(new int2(4, 0));
        Entity worker = Worker(exhaustBattery ? 4f : 100f);
        Entity task = Create(target);
        Entity assignment = Reach(worker);
        if (exhaustBattery) Assert.AreEqual(0f, _entityManager.GetComponentData<DroneBatteryState>(worker).CurrentCharge);
        Tick(endSimulation: false);
        Assert.IsTrue(_entityManager.Exists(target));
        Assert.IsFalse(_entityManager.HasComponent<BuildingDemolitionExecutionRequest>(task));
        Assert.AreEqual(DroneLogisticsTaskStateEnum.Open, _entityManager.GetComponentData<DroneLogisticsTask>(task).State);
        _end.Update();
        Assert.IsTrue(_entityManager.HasComponent<BuildingDemolitionExecutionRequest>(task));
        Assert.AreEqual(DroneLogisticsTaskStateEnum.ExecutionConfirmed, _entityManager.GetComponentData<DroneLogisticsTask>(task).State);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.AwaitingDelivery, _entityManager.GetComponentData<DroneTaskAssignment>(assignment).State);
        Assert.IsTrue(_entityManager.Exists(target));
        Tick();
        Assert.IsFalse(_entityManager.Exists(target));
        Assert.AreEqual(BuildingDemolitionResultStatus.Completed, _entityManager.GetComponentData<BuildingDemolitionResult>(task).Status);
        Assert.AreEqual(DroneLogisticsTaskStateEnum.Closed, _entityManager.GetComponentData<DroneLogisticsTask>(task).State);
    }

    [Test]
    public void CancelBeforeConfirmation_StopsActionAndResumesBuildingOnNextCommand()
    {
        Entity target = Building(new int2(4, 0));
        Entity worker = Worker(100f);
        Entity task = Create(target);
        Reach(worker);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        Assert.IsFalse(_entityManager.HasComponent<BuildingDemolitionExecutionRequest>(task));
        Assert.IsTrue(_entityManager.HasComponent<PendingBuildingDemolition>(target));
        Tick();
        Assert.IsTrue(_entityManager.Exists(target));
        Assert.IsFalse(_entityManager.HasComponent<PendingBuildingDemolition>(target));
        Assert.AreEqual(Entity.Null, _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment);
    }

    [Test]
    public void CancelAfterPublishedConfirmation_IsRejectedAndDoesNotUndoBuildingRemoval()
    {
        Entity target = Building(new int2(4, 0));
        Entity worker = Worker(100f);
        Entity task = Create(target);
        Reach(worker); Tick();
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(cancel).Status);
        Assert.IsFalse(_entityManager.Exists(target));
        Assert.AreEqual(BuildingDemolitionResultStatus.Completed, _entityManager.GetComponentData<BuildingDemolitionResult>(task).Status);
    }

    [Test]
    public void DuplicateRequestsAndWorkers_PublishOneRootAndOneAssignment()
    {
        Entity target = Building(new int2(4, 0));
        Worker(100f); Worker(100f);
        Entity first = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.BuildingDemolition, target, ItemIndex.None);
        Entity second = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.BuildingDemolition, target, ItemIndex.None);
        Tick();
        var created = Result(first); var existing = Result(second);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, created.Status);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Existing, existing.Status);
        Assert.AreEqual(created.Task, existing.Task);
        for (int i = 0; i < 8; i++) Tick();
        using var query = _entityManager.CreateEntityQuery(typeof(DroneTaskAssignment));
        using var assignments = query.ToComponentDataArray<DroneTaskAssignment>(Allocator.Temp);
        int count = 0;
        foreach (var assignment in assignments) if (assignment.Task == created.Task && !DroneSchedulingUtility.IsTerminal(assignment.State)) count++;
        Assert.AreEqual(1, count);
    }

    [TestCase(TestBuildingIds.MainFacility)]
    [TestCase(TestBuildingIds.DroneStation)]
    [TestCase(0)]
    [TestCase(0)]
    public void ProtectedOrDeferredBuildingTypes_AreRejectedWithoutStopping(int type)
    {
        Entity target = Building(new int2(4, 0));
        TestEntityFactory.SetBuildingIdentity(_entityManager, target, type);
        Entity request = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.BuildingDemolition, target, ItemIndex.None);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(request).Status);
        Assert.IsFalse(_entityManager.HasComponent<PendingBuildingDemolition>(target));
    }

    [Test]
    public void CancelThenRecreate_RelinksTheNewRootAndDoesNotResumeItsPendingBuilding()
    {
        Entity target = Building(new int2(4, 0));
        Entity old = Create(target);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, old);
        Entity create = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.BuildingDemolition, target, ItemIndex.None);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        Entity next = Result(create).Task;
        Assert.AreNotEqual(old, next);
        Tick();
        Assert.AreEqual(next, _entityManager.GetComponentData<PendingBuildingDemolition>(target).Task);
        Assert.IsTrue(_entityManager.Exists(target));
    }

    [Test]
    public void SameTickDuplicateBeforeCancelAndAfterRecreate_UsesTheRootForItsRequestOrder()
    {
        Entity target = Building(new int2(4, 0));
        Entity oldRoot = Create(target);
        Entity Request() => DroneTaskRequestUtility.SubmitCreate(_entityManager,
            DroneLogisticsTaskKindEnum.BuildingDemolition, target, ItemIndex.None);

        Entity earlier = Request();
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, oldRoot);
        Entity replacement = Request();
        Entity duplicate = Request();
        Tick();

        var earlierResult = Result(earlier);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Existing, earlierResult.Status);
        Assert.AreEqual(oldRoot, earlierResult.Task);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        var replacementResult = Result(replacement);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, replacementResult.Status);
        Assert.AreNotEqual(oldRoot, replacementResult.Task);
        var duplicateResult = Result(duplicate);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Existing, duplicateResult.Status);
        Assert.AreEqual(replacementResult.Task, duplicateResult.Task);

        Tick();
        Assert.AreEqual(replacementResult.Task, _entityManager.GetComponentData<PendingBuildingDemolition>(target).Task);
    }

    [Test]
    public void TargetLostAfterConfirmation_ReportsFailureInsteadOfWaitingOrClaimingSuccess()
    {
        Entity target = Building(new int2(4, 0));
        Entity worker = Worker(100f);
        Entity task = Create(target);
        Reach(worker); Tick();
        _entityManager.DestroyEntity(target);
        Tick();
        Assert.AreEqual(BuildingDemolitionResultStatus.Failed, _entityManager.GetComponentData<BuildingDemolitionResult>(task).Status);
        Assert.AreEqual(DroneLogisticsTaskStateEnum.Closed, _entityManager.GetComponentData<DroneLogisticsTask>(task).State);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ExplicitAndDemolitionExportsDoNotShareDestinationPermission(bool explicitFirst)
    {
        var ordinary = Building(new int2(3, 0));
        var demolition = Building(new int2(5, 0));
        SetSlot(ordinary, 0, ItemIndex.Copper, 1);
        SetSlot(demolition, 0, ItemIndex.Copper, 1);
        _entityManager.AddComponent<DroneInputDisabled>(_station);
        _entityManager.AddComponent<DroneInputDisabled>(ordinary);
        SetStorageRefund((ItemIndex.Iron, 1));

        Entity CreateExport()
        {
            var request = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageExport,
                ordinary, ItemIndex.Copper, 1);
            Tick();
            var result = Result(request);
            Assert.AreEqual(DroneTaskRequestStatusEnum.Created, result.Status);
            return result.Task;
        }

        var export = explicitFirst ? CreateExport() : Entity.Null;
        var root = Create(demolition);
        Tick();
        Tick();
        if (!explicitFirst) export = CreateExport();
        Worker(100f);
        using var owners = _entityManager.CreateEntityQuery(typeof(DroneTransportPlanDecisionElement));
        var owner = owners.GetSingletonEntity();
        bool recovery = false;
        for (int i = 0; i < 12; i++)
        {
            Tick(reserve: false);
            foreach (var row in _entityManager.GetBuffer<DroneTransportPlanDecisionElement>(owner, true))
            {
                Assert.AreNotEqual(export, row.Candidate.Task);
                if (row.Candidate.Destination == _station &&
                    _entityManager.GetComponentData<DroneLogisticsTask>(row.Candidate.Task).DemolitionRoot == root)
                    recovery = true;
            }
        }
        Assert.IsTrue(recovery);
        Assert.AreEqual(DroneLogisticsTaskStateEnum.Open, _entityManager.GetComponentData<DroneLogisticsTask>(export).State);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void EvacuatesStockAndWaitsForBothRefundDronesBeforeDeleting(bool closed)
    {
        Entity target = Building(new int2(4, 0));
        if (closed)
        {
            _entityManager.AddComponent<DroneOutputDisabled>(target);
            _entityManager.AddComponent<DroneInputDisabled>(_station);
        }
        Entities.CreateStoredItem(target, ItemIndex.Copper);
        SetStorageRefund((ItemIndex.Iron, 2), (ItemIndex.Copper, 2));
        Entity first = Worker(100f);
        Entity task = Create(target);

        RunUntil(() => InventoryTestUtility.Count(_entityManager, target) == 0);
        Assert.IsTrue(_entityManager.Exists(target));
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneCargoState>(first).Quantity);
        RunUntil(() => InventoryTestUtility.Count(_entityManager, _station) == 1);
        Assert.IsFalse(_entityManager.HasComponent<BuildingDemolitionExecutionRequest>(task));
        Assert.AreEqual(Entity.Null, _entityManager.GetComponentData<DroneWorkerAssignment>(first).Assignment);

        Entity second = Worker(100f, -50.5f);
        RunUntil(() => Assignment(first) != Entity.Null && Assignment(second) != Entity.Null, 0f);
        Tick(5f);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.AwaitingDelivery, _entityManager.GetComponentData<DroneTaskAssignment>(Assignment(first)).State);
        Assert.AreNotEqual(DroneTaskAssignmentStateEnum.AwaitingDelivery, _entityManager.GetComponentData<DroneTaskAssignment>(Assignment(second)).State);
        Tick();
        Assert.IsFalse(_entityManager.HasComponent<BuildingDemolitionExecutionRequest>(task));
        Assert.IsTrue(_entityManager.Exists(target));

        Tick(100f);
        Tick();
        Assert.IsTrue(_entityManager.HasComponent<BuildingDemolitionExecutionRequest>(task));
        Tick();
        Assert.IsFalse(_entityManager.Exists(target));
        Assert.AreEqual(BuildingDemolitionResultStatus.Completed, _entityManager.GetComponentData<BuildingDemolitionResult>(task).Status);
        var a = _entityManager.GetComponentData<DroneCargoState>(first);
        var b = _entityManager.GetComponentData<DroneCargoState>(second);
        CollectionAssert.AreEquivalent(new[] { ItemIndex.Iron, ItemIndex.Copper }, new[] { a.ItemType, b.ItemType });
        Assert.AreEqual(2, a.Quantity);
        Assert.AreEqual(2, b.Quantity);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(cancel).Status);
        AssertNoWorldItems();
        RunUntil(() => InventoryTestUtility.Count(_entityManager, _station) == 5);
        Assert.AreEqual(3, InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Copper));
        Assert.AreEqual(2, InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Iron));
        AssertNoWorldItems();
    }

    [Test]
    public void DirectlyEvacuatesCrafterInputAndProduct()
    {
        Entity target = Entities.CreateCrafter(new int2(4, 0), 1);
        Entities.CreateStoredItem(target, ItemIndex.Iron_Ore, 0);
        _entityManager.GetBuffer<ProductSlotElement>(target).Add(new ProductSlotElement(0, ItemIndex.Iron, 1));
        Worker(100f);
        Create(target);

        RunUntil(() => !_entityManager.Exists(target));
        RunUntil(() => InventoryTestUtility.Count(_entityManager, _station) == 2);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Iron_Ore));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Iron));
        AssertNoWorldItems();
    }

    [Test]
    public void OneWarehouseSlotCanReserveSameItemRefundForTwoDrones()
    {
        Entity target = Building(new int2(4, 0));
        var inventory = _entityManager.GetBuffer<StorageSlotElement>(_station);
        inventory[1] = new StorageSlotElement { ItemType = ItemIndex.Copper, Quantity = 1 };
        SetStorageRefund((ItemIndex.Iron, 4));
        Entity first = Worker(100f);
        Entity second = Worker(100f);
        Create(target);

        RunUntil(() => Assignment(first) != Entity.Null && Assignment(second) != Entity.Null, 0f);
        var claims = _entityManager.GetBuffer<DroneStationReservedSlotElement>(_station, true);
        Assert.AreEqual(2, claims.Length);
        Assert.AreEqual(claims[0].SlotIndex, claims[1].SlotIndex);
        Assert.AreEqual(4, claims[0].Quantity + claims[1].Quantity);
        var invariants = _world.GetOrCreateSystemManaged<WorldInvariantValidationSystem>();
        invariants.Update();
        RunUntil(() => !_entityManager.Exists(target));
        invariants.Update();
        RunUntil(() => InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Iron) == 4);
        invariants.Update();
        Assert.AreEqual(0, invariants.TotalViolationCount);
        Assert.IsFalse(_entityManager.Exists(target));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(_station, true).IsEmpty);
        AssertNoWorldItems();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RefundCrew_ReservesEarliestFeasibleDemolitionWhenLaterWorkerIsVisitedFirst(bool earlierCrewCanForm)
    {
        Entity earlierTarget = Building(new int2(-5, 0));
        Entity laterTarget = Building(new int2(4, 0));
        Entity warehouse = Building(new int2(6, 0));
        SetSlot(_station, 0, ItemIndex.Coal, 1);
        SetSlot(_station, 1, ItemIndex.Coal, 1);
        SetStorageRefund((ItemIndex.Iron, 4));
        Entity earlier = Create(earlierTarget);
        Entity later = Create(laterTarget);
        Entity nearby = Worker(5f, 5.5f);
        Entity shared = Worker(100f, .5f);
        Entity extra = earlierCrewCanForm ? Worker(100f, -4.5f) : Entity.Null;

        using var query = _entityManager.CreateEntityQuery(typeof(DroneTaskCandidateDecisionElement));
        Entity owner = query.GetSingletonEntity();
        int expectedCandidates = earlierCrewCanForm ? 5 : 3;
        for (int i = 0; i < 12; i++)
        {
            Tick(reserve: false);
            if (_entityManager.GetBuffer<DroneTaskCandidateDecisionElement>(owner, true).Length == expectedCandidates)
                break;
        }
        var candidates = _entityManager.GetBuffer<DroneTaskCandidateDecisionElement>(owner);
        using var generated = candidates.ToNativeArray(Allocator.Temp);
        Assert.AreEqual(expectedCandidates, generated.Length);
        candidates.Clear();
        // Decision의 실제 경로 후보를 사용하고 수행자 순서만 고정한다.
        foreach (var candidate in generated)
        {
            Assert.AreEqual(warehouse, candidate.Destination);
            if (candidate.Worker != nearby) continue;
            Assert.AreEqual(later, candidate.Task);
            candidates.Add(candidate);
        }
        Assert.AreEqual(1, candidates.Length);
        foreach (var candidate in generated)
            if (candidate.Worker != nearby) candidates.Add(candidate);

        _reservation.Update();
        _apply.Update();
        Assert.AreEqual(Entity.Null, Assignment(shared));
        _end.Update();

        Entity chosen = earlierCrewCanForm ? earlier : later;
        Entity partner = earlierCrewCanForm ? extra : nearby;
        Assert.AreNotEqual(Entity.Null, Assignment(shared));
        Assert.AreNotEqual(Entity.Null, Assignment(partner));
        Assert.AreEqual(chosen, _entityManager.GetComponentData<DroneTaskAssignment>(Assignment(shared)).Task);
        Assert.AreEqual(chosen, _entityManager.GetComponentData<DroneTaskAssignment>(Assignment(partner)).Task);
        var claims = _entityManager.GetBuffer<DroneStationReservedSlotElement>(warehouse, true);
        Assert.AreEqual(2, claims.Length);
        Assert.AreEqual(chosen, claims[0].Task);
        Assert.AreEqual(chosen, claims[1].Task);
        Assert.AreEqual(4, claims[0].Quantity + claims[1].Quantity);
    }

    [Test]
    public void RefundCrewCanReserveChargerStorageAndStillUseItAsAChargingStop()
    {
        Entity source = Building(new int2(65, 0));
        Entity charger = TransportStation(new int2(20, 0));
        Entity warehouse = Building(new int2(10, 0));
        SetSlot(charger, 1, ItemIndex.Drone, 1);
        SetSlot(_station, 0, ItemIndex.Coal, 1);
        SetSlot(_station, 1, ItemIndex.Coal, 1);
        SetStorageRefund((ItemIndex.Iron, 3), (ItemIndex.Copper, 3));
        Entity ironWorker = Worker(100f, -9.5f);
        Entity copperWorker = Worker(100f, -9.5f);
        Entity root = Create(source);

        using var owners = _entityManager.CreateEntityQuery(typeof(DroneTaskCandidateDecisionElement));
        Entity owner = owners.GetSingletonEntity();
        DroneTaskCandidateDecisionElement ironAtCharger = default;
        DroneTaskCandidateDecisionElement ironAtWarehouse = default;
        DroneTaskCandidateDecisionElement copperAtWarehouse = default;
        for (int i = 0; i < 12 && (ironAtCharger.RouteRequest == Entity.Null ||
            ironAtWarehouse.RouteRequest == Entity.Null || copperAtWarehouse.RouteRequest == Entity.Null); i++)
        {
            Tick(reserve: false);
            foreach (var candidate in _entityManager.GetBuffer<DroneTaskCandidateDecisionElement>(owner, true))
            {
                if (candidate.Task != root) continue;
                if (candidate.Worker == ironWorker && candidate.ItemType == ItemIndex.Iron)
                {
                    if (candidate.Destination == charger) ironAtCharger = candidate;
                    if (candidate.Destination == warehouse) ironAtWarehouse = candidate;
                }
                if (candidate.Worker == copperWorker && candidate.ItemType == ItemIndex.Copper &&
                    candidate.Destination == warehouse) copperAtWarehouse = candidate;
            }
        }

        Assert.AreNotEqual(Entity.Null, ironAtCharger.RouteRequest);
        Assert.AreNotEqual(Entity.Null, ironAtWarehouse.RouteRequest);
        Assert.AreNotEqual(Entity.Null, copperAtWarehouse.RouteRequest);
        var candidates = _entityManager.GetBuffer<DroneTaskCandidateDecisionElement>(owner);
        candidates.Clear();
        // 철을 충전기에 맡겨도 다음 수행자는 같은 정거장에서 경유 충전할 수 있다.
        candidates.Add(ironAtCharger);
        candidates.Add(ironAtWarehouse);
        candidates.Add(copperAtWarehouse);

        _reservation.Update();
        _apply.Update();
        _end.Update();

        Entity ironAssignment = Assignment(ironWorker);
        Entity copperAssignment = Assignment(copperWorker);
        Assert.AreNotEqual(Entity.Null, ironAssignment);
        Assert.AreNotEqual(Entity.Null, copperAssignment);
        Assert.AreEqual(charger, _entityManager.GetComponentData<DroneTaskAssignment>(ironAssignment).Destination);
        Assert.AreEqual(warehouse, _entityManager.GetComponentData<DroneTaskAssignment>(copperAssignment).Destination);
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneStationReservedSlotElement>(charger, true).Length);
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneStationReservedSlotElement>(warehouse, true).Length);
    }

    [Test]
    public void RecoversAnExistingBeltItemBeforeRemovingItsBelt()
    {
        int2 position = new int2(4, 0);
        Entity belt = Entities.CreateBelt(position, DirectionEnum.Right);
        TestEntityFactory.SetBuildingIdentity(_entityManager, belt, TestBuildingIds.Belt);
        _entityManager.AddComponentData(belt, new BuildingFootprint(new int2(1, 1)));
        Entity item = Entities.CreateBeltItem(position, DirectionEnum.Right, .5f, itemType: ItemIndex.Iron);
        Entity worker = Worker(100f);
        Entity task = Create(belt);
        RunUntil(() => !_entityManager.Exists(item));
        Assert.IsTrue(_entityManager.Exists(belt));
        Assert.IsFalse(_entityManager.HasComponent<BuildingDemolitionExecutionRequest>(task));
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        RunUntil(() => !_entityManager.Exists(belt));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Iron));
        AssertNoWorldItems();
    }

    [Test]
    public void CancellationAfterPickupRestoresBuildingAndDeliversCargo()
    {
        Entity target = Building(new int2(4, 0));
        var inventory = _entityManager.GetBuffer<StorageSlotElement>(target);
        inventory[0] = new StorageSlotElement { ItemType = ItemIndex.Iron, Quantity = 4 };
        Entity worker = Worker(100f);
        Entity root = Create(target);
        RunUntil(() => _entityManager.GetComponentData<DroneCargoState>(worker).Quantity > 0);
        int pickedUp = _entityManager.GetComponentData<DroneCargoState>(worker).Quantity;
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, root);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        Tick();
        Assert.IsFalse(_entityManager.HasComponent<PendingBuildingDemolition>(target));
        Assert.AreEqual(4 - pickedUp, InventoryTestUtility.Count(_entityManager, target));
        RunUntil(() => InventoryTestUtility.Count(_entityManager, _station) == pickedUp);
        AssertNoWorldItems();
    }

    [Test]
    public void NoWarehouseSpacePreservesTheBuildingUntilRoomExists()
    {
        Entity target = Building(new int2(4, 0));
        SetStorageRefund((ItemIndex.Iron, 1));
        var inventory = _entityManager.GetBuffer<StorageSlotElement>(_station);
        inventory[0] = new StorageSlotElement { ItemType = ItemIndex.Copper, Quantity = 1 };
        inventory[1] = new StorageSlotElement { ItemType = ItemIndex.Copper, Quantity = 1 };
        Entity worker = Worker(100f);
        Entity task = Create(target);
        for (int i = 0; i < 8; i++) Tick();
        Assert.IsTrue(_entityManager.Exists(target));
        Assert.AreEqual(Entity.Null, Assignment(worker));
        Assert.IsTrue(_entityManager.GetComponentData<DroneDemolitionProgress>(task).AwaitingSpace);
        var reopened = _entityManager.GetBuffer<StorageSlotElement>(_station);
        reopened[1] = default;
        RunUntil(() => !_entityManager.Exists(target));
        RunUntil(() => InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Iron) == 1);
        AssertNoWorldItems();
    }

    [Test]
    public void LostWarehouseAfterConfirmationRetriesWithoutDeletingOrMintingRefund()
    {
        Entity target = Building(new int2(4, 0));
        Entity warehouse = Building(new int2(7, 0));
        var stationInventory = _entityManager.GetBuffer<StorageSlotElement>(_station);
        stationInventory[0] = new StorageSlotElement { ItemType = ItemIndex.Copper, Quantity = 1 };
        stationInventory[1] = new StorageSlotElement { ItemType = ItemIndex.Copper, Quantity = 1 };
        SetStorageRefund((ItemIndex.Iron, 1));
        Entity worker = Worker(100f);
        Entity task = Create(target);
        RunUntil(() => _entityManager.HasComponent<BuildingDemolitionExecutionRequest>(task));
        Assert.AreEqual(warehouse, _entityManager.GetComponentData<DroneTaskAssignment>(Assignment(worker)).Destination);
        _entityManager.DestroyEntity(warehouse);

        Tick();
        Assert.IsTrue(_entityManager.Exists(target));
        Assert.AreEqual(DroneLogisticsTaskStateEnum.Open, _entityManager.GetComponentData<DroneLogisticsTask>(task).State);
        Assert.AreEqual(0, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        AssertNoWorldItems();
        var reopened = _entityManager.GetBuffer<StorageSlotElement>(_station);
        reopened[1] = default;
        RunUntil(() => !_entityManager.Exists(target));
        RunUntil(() => InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Iron) == 1);
    }

    [Test]
    public void LosingADroneDuringHandoffLeavesRefundAvailableAtTheDemolishedSite()
    {
        Entity target = Building(new int2(4, 0));
        SetStorageRefund((ItemIndex.Iron, 1));
        Entity originalWorker = Worker(100f);
        Entity task = Create(target);
        RunUntil(() => _entityManager.HasComponent<BuildingDemolitionExecutionRequest>(task));

        Simulation.UpdateAndComplete(_building);
        _endBuilding.Update();
        Assert.IsFalse(_entityManager.Exists(target));
        _entityManager.DestroyEntity(originalWorker);
        Tick();
        AssertNoWorldItems();
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneDemolitionRefundElement>(task)[0].Quantity);

        Worker(100f);
        RunUntil(() => InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Iron) == 1);
        AssertNoWorldItems();
    }

    [Test]
    public void InventoryPickupReservesGeneralSpaceAtItsChargerWithFullDroneStorage()
    {
        Entity target = Building(new int2(4, 0));
        Entities.CreateStoredItem(target, ItemIndex.Iron);
        var slots = _entityManager.GetBuffer<StorageSlotElement>(_station);
        slots[0] = new StorageSlotElement { ItemType = ItemIndex.Copper, Quantity = 1 };
        slots[2] = new StorageSlotElement { ItemType = ItemIndex.Drone, Quantity = 1 };
        slots[3] = new StorageSlotElement { ItemType = ItemIndex.Drone, Quantity = 1 };
        Entity worker = Worker(11f);
        Create(target);
        for (int i = 0; i < 12; i++) Tick();

        Assert.IsTrue(_entityManager.Exists(target));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, target));
        Assert.AreNotEqual(Entity.Null, Assignment(worker));
        Assert.AreEqual(_station, _entityManager.GetComponentData<DroneTaskAssignment>(Assignment(worker)).Destination);
        var claims = _entityManager.GetBuffer<DroneStationReservedSlotElement>(_station, true);
        Assert.AreEqual(1, claims.Length);
        Assert.AreEqual(1, claims[0].SlotIndex);
        Assert.AreEqual(ItemIndex.Iron, claims[0].ItemType);
        AssertNoWorldItems();
    }

    [Test]
    public void LoadedRefundWaitsWithoutDroppingAndRetargetsWhenSpaceReturns()
    {
        Entity target = Building(new int2(4, 0));
        Entity warehouse = Building(new int2(7, 0));
        var inventory = _entityManager.GetBuffer<StorageSlotElement>(_station);
        inventory[0] = new StorageSlotElement { ItemType = ItemIndex.Copper, Quantity = 1 };
        inventory[1] = new StorageSlotElement { ItemType = ItemIndex.Copper, Quantity = 1 };
        SetStorageRefund((ItemIndex.Iron, 1));
        Entity worker = Worker(100f);
        Create(target);
        RunUntil(() => !_entityManager.Exists(target));
        Assert.AreEqual(warehouse, _entityManager.GetComponentData<DroneTaskAssignment>(Assignment(worker)).Destination);
        _entityManager.DestroyEntity(warehouse);
        for (int i = 0; i < 5; i++) Tick();
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        AssertNoWorldItems();

        var reopened = _entityManager.GetBuffer<StorageSlotElement>(_station);
        reopened[1] = default;
        RunUntil(() => InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Iron) == 1);
        AssertNoWorldItems();
    }

    [Test]
    public void NewRequestAfterCancellation_ReapprovesWithoutLosingItsNewRoot()
    {
        Entity target = Building(new int2(4, 0));
        Entity old = Create(target);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, old);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        Entity request = DroneTaskRequestUtility.SubmitBuildingDemolition(_entityManager, target);
        Tick();
        Entity next = _entityManager.GetComponentData<PendingBuildingDemolition>(target).Task;
        Assert.AreNotEqual(old, next);
        Assert.AreNotEqual(Entity.Null, next);
        Tick();
        Assert.AreEqual(next, _entityManager.GetComponentData<PendingBuildingDemolition>(target).Task);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void IndestructibleOrPrefab_IsRejectedWithoutPendingState(bool prefab)
    {
        Entity target = Building(new int2(4, 0));
        if (prefab) _entityManager.AddComponent<Prefab>(target);
        else _entityManager.AddComponent<IndestructibleBuilding>(target);
        Entity request = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.BuildingDemolition, target, ItemIndex.None);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(request).Status);
        Assert.IsFalse(_entityManager.HasComponent<PendingBuildingDemolition>(target));
    }

    [Test]
    public void LostTargetBeforeArrival_DoesNotConfirmOrReportSuccessfulDemolition()
    {
        Entity target = Building(new int2(4, 0));
        Entity worker = Worker(100f);
        Entity task = Create(target);
        for (int i = 0; i < 12 && _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment == Entity.Null; i++) Tick();
        Assert.AreNotEqual(Entity.Null, _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment);
        _entityManager.DestroyEntity(target);
        Tick();
        Assert.AreEqual(Entity.Null, _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment);
        Assert.IsFalse(_entityManager.HasComponent<BuildingDemolitionExecutionRequest>(task));
        Assert.IsFalse(_entityManager.HasComponent<BuildingDemolitionResult>(task));
    }

    [Test]
    public void InvalidDemolitionPayload_DoesNotStopAnOtherwiseValidBuilding()
    {
        Entity target = Building(new int2(4, 0));
        Entity request = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.BuildingDemolition, target, ItemIndex.Iron, 1);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(request).Status);
        Assert.IsFalse(_entityManager.HasComponent<PendingBuildingDemolition>(target));
    }

    [TestCase(1)]
    [TestCase(2)]
    public void StoredDronesActivateForTheWholeDemolitionCrew(int required)
    {
        EnableStationAutomation();
        int firstDroneSlot = _entityManager.GetComponentData<Storage>(_station).SlotCount -
            _entityManager.GetComponentData<DroneStationStorage>(_station).DedicatedSlotCount;
        for (int i = 0; i < required; i++)
            Entities.CreateStoredItem(_station, ItemIndex.Drone, firstDroneSlot + i);
        if (required == 2) SetStorageRefund((ItemIndex.Iron, 4));
        Entity target = Building(new int2(4, 0));
        Entity task = Create(target);
        using var workers = _entityManager.CreateEntityQuery(typeof(DroneWorker));
        RunUntil(() => workers.CalculateEntityCount() == required, 0f);
        using var activated = workers.ToEntityArray(Allocator.Temp);
        RunUntil(() => Assignment(activated[0]) != Entity.Null &&
            (required == 1 || Assignment(activated[1]) != Entity.Null), 0f);
        foreach (Entity drone in activated)
            Assert.AreEqual(task, _entityManager.GetComponentData<DroneTaskAssignment>(Assignment(drone)).Task);
        RunUntil(() => !_entityManager.Exists(target));
        foreach (Entity drone in activated)
            Assert.IsTrue(_entityManager.Exists(drone));
    }

    [TestCase(0)]
    [TestCase(1)]
    public void DemolitionCommitRegression_RefundFitsInEitherSlotOrder(int existingIronSlot)
    {
        Entity target = Building(new int2(4, 0));
        SetSlot(_station, existingIronSlot, ItemIndex.Iron, 1);
        SetStorageRefund((ItemIndex.Iron, 3), (ItemIndex.Copper, 3));
        Worker(100f);
        Worker(100f);
        Create(target);

        RunUntil(() => !_entityManager.Exists(target), 1f);
        RunUntil(() => InventoryTestUtility.Count(_entityManager, _station) == 7, 1f);
        Assert.AreEqual(4, InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Iron));
        Assert.AreEqual(3, InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Copper));
        AssertNoWorldItems();
    }

    [Test]
    public void DemolitionCommitRegression_UsesFilteredWarehouseToKeepFlexibleSlotForCopper()
    {
        Entity target = Building(new int2(4, 0));
        var filter = new StorageFilter(StorageFilterMode.Whitelist);
        filter.Mask.Set((int)ItemIndex.Iron, true);
        Entity ironWarehouse = Entities.CreateStorage(new int2(8, 0), new int2(1, 1), slotCount: 1, filter: filter);
        SetSlot(_station, 1, ItemIndex.Coal, 1);
        SetStorageRefund((ItemIndex.Iron, 3), (ItemIndex.Copper, 3));
        Worker(100f);
        Worker(100f);
        Create(target);

        RunUntil(() => !_entityManager.Exists(target), 1f);
        RunUntil(() => InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Copper) == 3 &&
            InventoryTestUtility.Count(_entityManager, ironWarehouse, ItemIndex.Iron) == 3, 1f);
        AssertNoWorldItems();
    }

    [Test]
    public void DemolitionCommitRegression_SplitsIronAcrossNetworksToPreserveTheOnlyCopperSlot()
    {
        Entity target = Building(new int2(4, 0));
        _entityManager.SetComponentData(target, new BuildingFootprint(new int2(2, 1)));
        var left = _entityManager.GetComponentData<DroneStationNetworkDecision>(_station);
        left.ActivityBounds.MaxX = 4;
        _entityManager.SetComponentData(_station, left);

        Entity right = TransportStation(new int2(11, 0));
        _entityManager.SetComponentData(right, new DroneStationNetworkDecision
        {
            RepresentativeStation = right,
            ActivityBounds = new DroneStationActivityBounds { MinX = 5, MaxX = 25, MinY = -5, MaxY = 5 }
        });
        using var registry = _entityManager.CreateEntityQuery(typeof(ItemRegistry), typeof(ItemConfigElement));
        int stack = ItemRegistry.GetMaxStack(_entityManager.GetBuffer<ItemConfigElement>(registry.GetSingletonEntity(), true),
            ItemIndex.Iron);
        SetSlot(_station, 0, ItemIndex.Iron, stack - 1);
        SetSlot(right, 0, ItemIndex.Iron, stack - 2);
        SetStorageRefund((ItemIndex.Iron, 3), (ItemIndex.Copper, 3));
        Worker(100f, -8.5f);
        Worker(100f, -7.5f);
        Worker(100f, 10.5f);
        Create(target);

        RunUntil(() => !_entityManager.Exists(target), 1f);
        RunUntil(() => InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Copper) == 3 &&
            InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Iron) == stack &&
            InventoryTestUtility.Count(_entityManager, right, ItemIndex.Iron) == stack, 1f);
        AssertNoWorldItems();
    }

    [Test]
    public void DemolitionCommitRegression_KnownSpaceShortageSkipsCrewCandidatesAndResumes()
    {
        Entity target = Building(new int2(4, 0));
        SetStorageRefund((ItemIndex.Iron, 3), (ItemIndex.Copper, 3));
        SetSlot(_station, 0, ItemIndex.Coal, 1);
        SetSlot(_station, 1, ItemIndex.Coal, 1);
        using var registry = _entityManager.CreateEntityQuery(typeof(ItemRegistry), typeof(ItemConfigElement));
        Entity lastStorage = Entity.Null;
        int maxStack = 0;
        for (int i = 0; i < 5; i++)
        {
            lastStorage = Building(new int2(6 + i, 0));
            var type = i < 3 ? ItemIndex.Iron : ItemIndex.Copper;
            maxStack = ItemRegistry.GetMaxStack(_entityManager.GetBuffer<ItemConfigElement>(registry.GetSingletonEntity(), true), type);
            SetSlot(lastStorage, 0, type, maxStack - 1);
            SetSlot(lastStorage, 1, ItemIndex.Coal, 1);
        }
        for (int i = 0; i < 6; i++)
        {
            Worker(100f);
        }
        Entity root = Create(target);
        for (int i = 0; i < 6; i++)
        {
            Tick();
        }

        Assert.IsTrue(_entityManager.GetComponentData<DroneDemolitionProgress>(root).AwaitingSpace);
        using var query = _entityManager.CreateEntityQuery(typeof(DroneTaskCandidateDecisionElement));
        foreach (var candidate in _entityManager.GetBuffer<DroneTaskCandidateDecisionElement>(query.GetSingletonEntity(), true))
        {
            Assert.AreNotEqual(root, candidate.Task, "전량 수납이 불가능한 작업은 집결 후보에서 제외되어야 한다.");
        }
        SetSlot(lastStorage, 0, ItemIndex.Copper, maxStack - 2);
        RunUntil(() => !_entityManager.Exists(target), 1f);
        AssertNoWorldItems();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DemolitionCommitRegression_ChangedDestinationFilterReleasesCrewAndUsesAnotherWarehouse(bool alreadyArrived)
    {
        Entity target = Building(new int2(4, 0));
        Entity firstWarehouse = Entities.CreateStorage(new int2(6, 0), new int2(1, 1), slotCount: 2,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        SetSlot(_station, 0, ItemIndex.Coal, 1);
        SetSlot(_station, 1, ItemIndex.Coal, 1);
        SetStorageRefund((ItemIndex.Iron, 2));
        Entity worker = Worker(100f);
        Create(target);
        RunUntil(() => Assignment(worker) != Entity.Null, 0f);
        Entity firstAssignment = Assignment(worker);
        Assert.AreEqual(firstWarehouse, _entityManager.GetComponentData<DroneTaskAssignment>(firstAssignment).Destination);
        if (alreadyArrived)
        {
            Tick(100f);
            Assert.AreEqual(DroneTaskAssignmentStateEnum.AwaitingDelivery,
                _entityManager.GetComponentData<DroneTaskAssignment>(firstAssignment).State);
        }

        Entity alternative = Building(new int2(8, 0));
        BuildingSettingsUtility.Submit(_entityManager, firstWarehouse, new PlannedBuildingSettings
        {
            HasStorageFilter = true, Filter = new StorageFilter(StorageFilterMode.Whitelist)
        });
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<StorageFilterCommandSystem>());
        _endCommand.Update();
        Assert.IsFalse(_entityManager.GetComponentData<StorageFilter>(firstWarehouse).IsItemAllowed(ItemIndex.Iron));
        Tick();
        Assert.IsTrue(_entityManager.Exists(target));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(firstWarehouse, true).IsEmpty,
            "필터로 거부된 창고의 예약은 재배정 전에 해제되어야 한다.");
        RunUntil(() => InventoryTestUtility.Count(_entityManager, alternative, ItemIndex.Iron) == 2, 1f);
        Assert.IsFalse(_entityManager.Exists(target));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, firstWarehouse));
        AssertNoWorldItems();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DemolitionEvacuationCanUseTheCloserChargerWithFullDroneStorage(bool belt)
    {
        int2 sourcePosition = new int2(65, 0);
        Entity source;
        if (belt)
        {
            source = Entities.CreateBelt(sourcePosition, DirectionEnum.Right);
            TestEntityFactory.SetBuildingIdentity(_entityManager, source, TestBuildingIds.Belt);
            _entityManager.AddComponentData(source, new BuildingFootprint(new int2(1, 1)));
            Entities.CreateBeltItem(sourcePosition, DirectionEnum.Right, .5f, itemType: ItemIndex.Iron);
        }
        else
        {
            source = Building(sourcePosition);
            SetSlot(source, 0, ItemIndex.Iron, 1);
        }
        Entity alternative = Building(new int2(10, 0));
        Entity charger = TransportStation(new int2(20, 0));
        SetSlot(charger, 1, ItemIndex.Drone, 1);
        SetSlot(_station, 0, ItemIndex.Coal, 1);
        SetSlot(_station, 1, ItemIndex.Coal, 1);
        Entity worker = Worker(100f, -9.5f);
        Create(source);

        RunUntil(() => Assignment(worker) != Entity.Null, 0f);
        Assert.AreEqual(charger, _entityManager.GetComponentData<DroneTaskAssignment>(Assignment(worker)).Destination);
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneStationReservedSlotElement>(charger, true).Length);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(alternative, true).IsEmpty);
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void PrecollectionPublish_OnlyUsesTheSlotHeldBeforeLifecycle(bool belt, bool loseClaimedSpace)
    {
        var position = new int2(4, 0);
        Entity target;
        if (belt)
        {
            target = Entities.CreateBelt(position, DirectionEnum.Right);
            TestEntityFactory.SetBuildingIdentity(_entityManager, target, TestBuildingIds.Belt);
            _entityManager.AddComponentData(target, new BuildingFootprint(new int2(1, 1)));
            _entityManager.AddComponentData(target, new PlacementStamp(1, 0));
            Entities.CreateBeltItem(position, DirectionEnum.Right, .5f, itemType: ItemIndex.Copper);
        }
        else
        {
            target = Building(position);
            SetSlot(target, 0, ItemIndex.Copper, 1);
        }
        SetSlot(_station, 0, ItemIndex.Iron, 1);
        Entity worker = Worker(100f);
        Entity root = Create(target);
        Entity owner = DroneSchedulingUtility.GetOrCreateCandidates(_entityManager);
        for (int tick = 0; tick < 12; tick++)
        {
            Tick(reserve: false);
            if (belt ? !_entityManager.GetBuffer<DroneTaskCandidateDecisionElement>(owner).IsEmpty
                     : !_entityManager.GetBuffer<DroneTransportPlanDecisionElement>(owner).IsEmpty) break;
        }
        _reservation.Update();
        var claims = _entityManager.GetBuffer<DroneStationReservedSlotElement>(_station, true);
        Assert.AreEqual(1, claims.Length);
        Entity child = claims[0].Task;
        Assert.AreEqual(root, _entityManager.GetComponentData<DroneLogisticsTask>(child).DemolitionRoot);
        Assert.AreEqual(worker, claims[0].TransportWorker);
        Assert.AreEqual(1, claims[0].SlotIndex);
        Assert.AreEqual(1, claims[0].Quantity);

        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneTaskLifecycleApplySystem>());
        // 기존 배정의 픽업으로 앞 칸이 비고, 다른 납품이 승인된 칸을 채운 상황을 재현한다.
        SetSlot(_station, 0, ItemIndex.None, 0);
        if (loseClaimedSpace) SetSlot(_station, 1, ItemIndex.Coal, 1);
        Assert.AreEqual(1, claims[0].SlotIndex);
        var publish = _world.GetOrCreateSystem<DroneTaskAssignmentPublishSystem>();
        Simulation.UpdateAndComplete(publish);
        Simulation.UpdateAndComplete(publish);
        Assert.AreEqual(Entity.Null, Assignment(worker));
        Assert.AreEqual(loseClaimedSpace ? 0 : 1, claims.Length);
        if (!loseClaimedSpace) Assert.AreEqual(1, claims[0].SlotIndex);
        if (!belt)
            Assert.AreEqual(loseClaimedSpace ? 0 : 1, _entityManager.GetComponentData<DroneTransportProgress>(child).ReservedQuantity);
        _end.Update();
        Assert.AreEqual(loseClaimedSpace, Assignment(worker) == Entity.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PrecollectionReservation_TwoWorkersCompeteForTheLastGeneralSlot(bool reverse)
    {
        Entity iron = Building(new int2(4, 0));
        Entity copper = Building(new int2(6, 0));
        SetSlot(iron, 0, ItemIndex.Iron, 1);
        SetSlot(copper, 0, ItemIndex.Copper, 1);
        SetSlot(_station, 1, ItemIndex.Coal, 1);
        Create(iron);
        Create(copper);
        Entity first = Worker(100f);
        Entity second = Worker(100f, 1.5f);
        Entity owner = DroneSchedulingUtility.GetOrCreateCandidates(_entityManager);
        DroneTransportPlanDecisionElement a = default, b = default;
        for (int tick = 0; tick < 12; tick++)
        {
            Tick(reserve: false);
            foreach (var plan in _entityManager.GetBuffer<DroneTransportPlanDecisionElement>(owner, true))
            {
                var candidate = plan.Candidate;
                if (candidate.Destination != _station) continue;
                if (candidate.Worker == first && candidate.Source == iron) a = plan;
                if (candidate.Worker == second && candidate.Source == copper) b = plan;
            }
            if (a.Candidate.RouteRequest != Entity.Null && b.Candidate.RouteRequest != Entity.Null) break;
        }
        Assert.AreNotEqual(Entity.Null, a.Candidate.RouteRequest);
        Assert.AreNotEqual(Entity.Null, b.Candidate.RouteRequest);
        // 두 기체에 서로 다른 작업 하나씩만 남겨 목적지 한 칸의 경합을 분리한다.
        if (reverse) (a, b) = (b, a);
        var plans = _entityManager.GetBuffer<DroneTransportPlanDecisionElement>(owner);
        plans.Clear();
        plans.Add(a);
        plans.Add(b);
        _reservation.Update();
        var claims = _entityManager.GetBuffer<DroneStationReservedSlotElement>(_station, true);
        Assert.AreEqual(1, claims.Length);
        Assert.AreEqual(0, claims[0].SlotIndex);
        Assert.AreEqual(a.Candidate.Worker, claims[0].TransportWorker);
        Assert.AreEqual(a.Candidate.ItemType, claims[0].ItemType);
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneTransportProgress>(a.Candidate.Task).ReservedQuantity);
        Assert.AreEqual(0, _entityManager.GetComponentData<DroneTransportProgress>(b.Candidate.Task).ReservedQuantity);
        _apply.Update();
        Assert.AreEqual(Entity.Null, Assignment(a.Candidate.Worker));
        _end.Update();
        Assert.AreNotEqual(Entity.Null, Assignment(a.Candidate.Worker));
        Assert.AreEqual(Entity.Null, Assignment(b.Candidate.Worker));
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneStationReservedSlotElement>(_station, true).Length);
    }

    [Test]
    public void PrecollectionPublish_TrimsOnlyTheInvalidRowAndReturnsItsTransportQuantity()
    {
        using var registry = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        int stack = ItemRegistry.GetMaxStack(_entityManager.GetBuffer<ItemConfigElement>(registry.GetSingletonEntity(), true),
            ItemIndex.Copper);
        Entity target = Building(new int2(4, 0));
        SetSlot(target, 0, ItemIndex.Copper, 2);
        SetSlot(_station, 0, ItemIndex.Copper, stack - 1);
        Entity worker = Worker(100f);
        Create(target);
        Entity owner = DroneSchedulingUtility.GetOrCreateCandidates(_entityManager);
        for (int tick = 0; tick < 12; tick++)
        {
            Tick(reserve: false);
            if (!_entityManager.GetBuffer<DroneTransportPlanDecisionElement>(owner, true).IsEmpty) break;
        }
        _reservation.Update();
        var claims = _entityManager.GetBuffer<DroneStationReservedSlotElement>(_station, true);
        Assert.AreEqual(2, claims.Length);
        Entity child = claims[0].Task;
        Assert.AreEqual(2, _entityManager.GetComponentData<DroneTransportProgress>(child).ReservedQuantity);
        SetSlot(_station, 0, ItemIndex.Copper, stack);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneTaskAssignmentPublishSystem>());
        Assert.AreEqual(1, claims.Length);
        Assert.AreEqual(1, claims[0].SlotIndex);
        Assert.AreEqual(1, claims[0].Quantity);
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneTransportProgress>(child).ReservedQuantity);
        _end.Update();
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneTaskAssignment>(Assignment(worker)).AssignedQuantity);
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneTransportReservation>(Assignment(worker)).RemainingQuantity);
    }

    [Test]
    public void DemolitionPickupUsesAlternativeWhenChargerStorageFillsAfterPlanning()
    {
        Entity source = Building(new int2(65, 0));
        SetSlot(source, 0, ItemIndex.Iron, 1);
        Entity charger = TransportStation(new int2(20, 0));
        Entity alternative = TransportStation(new int2(10, 0));
        SetSlot(alternative, 0, ItemIndex.Iron, 1);
        SetSlot(charger, 1, ItemIndex.Drone, 1);
        SetSlot(alternative, 1, ItemIndex.Drone, 1);
        SetSlot(_station, 0, ItemIndex.Coal, 1);
        SetSlot(_station, 1, ItemIndex.Coal, 1);

        Entity worker = Worker(100f, -9.5f);
        Create(source);
        using var planOwners = _entityManager.CreateEntityQuery(typeof(DroneTransportPlanDecisionElement));
        Entity planOwner = planOwners.GetSingletonEntity();
        DroneTransportPlanDecisionElement first = default;
        DroneTransportPlanDecisionElement second = default;
        for (int i = 0; i < 12 && (first.Candidate.RouteRequest == Entity.Null || second.Candidate.RouteRequest == Entity.Null); i++)
        {
            Tick(reserve: false);
            foreach (var plan in _entityManager.GetBuffer<DroneTransportPlanDecisionElement>(planOwner, true))
            {
                if (plan.Candidate.Worker != worker || plan.Candidate.Source != source) continue;
                if (plan.Candidate.Destination == charger) first = plan;
                if (plan.Candidate.Destination == alternative) second = plan;
            }
        }

        Assert.AreNotEqual(Entity.Null, first.Candidate.RouteRequest);
        Assert.AreNotEqual(Entity.Null, second.Candidate.RouteRequest);
        Assert.AreEqual(Entity.Null, Assignment(worker));
        var candidates = _entityManager.GetBuffer<DroneTransportPlanDecisionElement>(planOwner);
        candidates.Clear();
        // 입고 공간을 잃은 첫 후보를 거부하고, 같은 충전기를 경유하는 두 번째 후보는 유지한다.
        candidates.Add(first);
        candidates.Add(second);
        SetSlot(charger, 0, ItemIndex.Copper, 1);

        _reservation.Update();
        _apply.Update();
        _end.Update();

        Entity assignment = Assignment(worker);
        Assert.AreNotEqual(Entity.Null, assignment);
        Assert.AreEqual(alternative, _entityManager.GetComponentData<DroneTaskAssignment>(assignment).Destination);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(charger, true).IsEmpty);
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneStationReservedSlotElement>(alternative, true).Length);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void DemolitionPickupPublishKeepsChargingAvailableAcrossStorageApprovals(bool chargerHasStorageSpace)
    {
        Entity charger = TransportStation(new int2(20, 0));
        Entity receiver = TransportStation(new int2(10, 0));
        SetSlot(charger, 1, ItemIndex.Drone, 1);
        SetSlot(receiver, 0, ItemIndex.Iron, 1);
        SetSlot(receiver, 1, ItemIndex.Drone, 1);
        SetSlot(_station, 0, ItemIndex.Coal, 1);
        SetSlot(_station, 1, ItemIndex.Coal, 1);

        Entity nearbySource = Building(new int2(12, 0));
        Entity chargerSource = Building(new int2(66, 0));
        Entity distantSource = Building(new int2(65, 0));
        SetSlot(nearbySource, 0, ItemIndex.Iron, 1);
        SetSlot(chargerSource, 0, ItemIndex.Copper, 1);
        SetSlot(distantSource, 0, ItemIndex.Iron, 1);
        Entity nearbyWorker = Worker(100f, 11.5f);
        Entity chargerWorker = Worker(100f, -9.5f);
        Entity distantWorker = Worker(100f, -9.5f);
        foreach (Entity source in new[] { nearbySource, chargerSource, distantSource })
            DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.BuildingDemolition, source, ItemIndex.None);

        using var owners = _entityManager.CreateEntityQuery(typeof(DroneTransportPlanDecisionElement));
        Entity owner = owners.GetSingletonEntity();
        DroneTaskCandidateDecisionElement nearby = default;
        DroneTaskCandidateDecisionElement closesCharger = default;
        DroneTaskCandidateDecisionElement needsCharger = default;
        for (int tick = 0; tick < 12 && (nearby.RouteRequest == Entity.Null ||
            closesCharger.RouteRequest == Entity.Null || needsCharger.RouteRequest == Entity.Null); tick++)
        {
            Tick(reserve: false);
            foreach (var plan in _entityManager.GetBuffer<DroneTransportPlanDecisionElement>(owner, true))
            {
                var candidate = plan.Candidate;
                if (candidate.Worker == nearbyWorker && candidate.Source == nearbySource && candidate.Destination == receiver)
                    nearby = candidate;
                if (candidate.Worker == chargerWorker && candidate.Source == chargerSource && candidate.Destination == charger)
                    closesCharger = candidate;
                if (candidate.Worker == distantWorker && candidate.Source == distantSource && candidate.Destination == receiver)
                    needsCharger = candidate;
            }
        }

        Assert.AreNotEqual(Entity.Null, nearby.RouteRequest);
        Assert.AreNotEqual(Entity.Null, closesCharger.RouteRequest);
        Assert.AreNotEqual(Entity.Null, needsCharger.RouteRequest);
        var approvals = _entityManager.GetBuffer<DroneTransportPendingReservationElement>(owner);
        // 예약 단계에서 확보한 일반 슬롯은 후속 수행자의 경유 충전을 막지 않는다.
        using var registry = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        foreach (var candidate in new[] { nearby, closesCharger, needsCharger })
        {
            Assert.IsTrue(DroneDemolitionStorageUtility.TryReserveTransport(_entityManager, registry.GetSingletonEntity(), candidate, 1));
            var progress = _entityManager.GetComponentData<DroneTransportProgress>(candidate.Task);
            Assert.IsTrue(DroneTransportReservationUtility.TryReserve(candidate.Task,
                _entityManager.GetComponentData<DroneTransportRequirement>(candidate.Task), ref progress, 1, out var reservation));
            _entityManager.SetComponentData(candidate.Task, progress);
            approvals.Add(new DroneTransportPendingReservationElement { Candidate = candidate, Reservation = reservation });
        }
        if (!chargerHasStorageSpace) SetSlot(charger, 0, ItemIndex.Coal, 1);

        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneTaskAssignmentPublishSystem>());
        Assert.AreEqual(Entity.Null, Assignment(nearbyWorker));
        _end.Update();

        Assert.AreNotEqual(Entity.Null, Assignment(nearbyWorker));
        Assert.AreEqual(chargerHasStorageSpace, Assignment(chargerWorker) != Entity.Null);
        Assert.AreNotEqual(Entity.Null, Assignment(distantWorker));
        Assert.AreEqual(chargerHasStorageSpace ? 1 : 0, _entityManager.GetBuffer<DroneStationReservedSlotElement>(charger, true).Length);
        Assert.AreEqual(2, _entityManager.GetBuffer<DroneStationReservedSlotElement>(receiver, true).Length);
        Assert.AreEqual(chargerHasStorageSpace ? 1 : 0, _entityManager.GetComponentData<DroneTransportProgress>(closesCharger.Task).ReservedQuantity);
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneTransportProgress>(needsCharger.Task).ReservedQuantity);
    }

    [Test]
    public void DemolitionCommitRegression_OneEmptySlotForTwoTypesWaitsForSpaceWithoutActivatingMoreDrones()
    {
        EnableStationAutomation();
        Entity target = Building(new int2(4, 0));
        Building(new int2(150, 0)); // 현재 철거 대상의 망 밖에 있는 창고 공간은 사용할 수 없다.
        SetStorageRefund((ItemIndex.Iron, 3), (ItemIndex.Copper, 3));
        Worker(100f, .5f);
        Worker(100f, 1.5f);
        SetSlot(_station, 1, ItemIndex.Coal, 1);
        SetSlot(_station, 2, ItemIndex.Drone, 4);
        Entity root = Create(target);
        using var workers = _entityManager.CreateEntityQuery(typeof(DroneWorker));
        int peak = workers.CalculateEntityCount();
        for (int i = 0; i < 20; i++)
        {
            Tick();
            peak = math.max(peak, workers.CalculateEntityCount());
        }
        var progress = _entityManager.GetComponentData<DroneDemolitionProgress>(root);
        Assert.IsTrue(progress.AwaitingSpace);
        Assert.AreEqual(2, peak, "창고 공간을 기다리는 동안에는 보관 드론을 추가로 출고하지 않는다.");
        Assert.AreEqual(0, progress.AssignedWorkers);
        SetSlot(_station, 1, ItemIndex.None, 0);
        RunUntil(() => !_entityManager.Exists(target), 1f);
        RunUntil(() => InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Copper) == 3, 1f);
        Assert.AreEqual(3, InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Iron));
    }

    [Test]
    public void DemolitionCommitContention_CompetingItemTypesNeedDistinctReachableWorkers()
    {
        Entity target = Building(new int2(4, 0));
        _entityManager.SetComponentData(target, new BuildingFootprint(new int2(2, 1)));
        var network = _entityManager.GetComponentData<DroneStationNetworkDecision>(_station);
        network.ActivityBounds.MaxX = 4;
        _entityManager.SetComponentData(_station, network);
        Entity right = TransportStation(new int2(11, 0));
        _entityManager.SetComponentData(right, new DroneStationNetworkDecision
        {
            RepresentativeStation = right,
            ActivityBounds = new DroneStationActivityBounds { MinX = 5, MaxX = 25, MinY = -5, MaxY = 5 }
        });
        SetSlot(_station, 0, ItemIndex.Iron, 1);
        SetSlot(_station, 1, ItemIndex.Copper, 1);
        SetSlot(right, 0, ItemIndex.Coal, 1);
        SetStorageRefund((ItemIndex.Iron, 3), (ItemIndex.Copper, 3), (ItemIndex.Coal, 3));
        Worker(100f, -8.5f);
        Worker(100f, 10.5f);
        Worker(100f, 11.5f);
        Entity root = Create(target);
        for (int i = 0; i < 8; i++)
        {
            Tick();
        }
        var progress = _entityManager.GetComponentData<DroneDemolitionProgress>(root);
        Assert.IsFalse(progress.AwaitingSpace);
        Assert.AreEqual(0, progress.AssignedWorkers);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(right, true).IsEmpty);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(_station, true).IsEmpty);

        Worker(100f, -7.5f);
        RunUntil(() => !_entityManager.Exists(target), 1f);
        RunUntil(() => InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Iron) == 4 &&
            InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Copper) == 4 &&
            InventoryTestUtility.Count(_entityManager, right, ItemIndex.Coal) == 4, 1f);
        AssertNoWorldItems();
    }

    [Test]
    public void DemolitionCommitContention_ActivationChecksOtherCrewsNewSlotClaim()
    {
        EnableStationAutomation();
        Entity first = Building(new int2(4, 0));
        Entity second = Building(new int2(6, 0));
        SetStorageRefund((ItemIndex.Iron, 1));
        using var registry = _entityManager.CreateEntityQuery(typeof(ItemRegistry), typeof(ItemConfigElement));
        int max = ItemRegistry.GetMaxStack(_entityManager.GetBuffer<ItemConfigElement>(registry.GetSingletonEntity(), true), ItemIndex.Iron);
        SetSlot(_station, 0, ItemIndex.Iron, max - 1);
        SetSlot(_station, 1, ItemIndex.Coal, 1);
        SetSlot(_station, 2, ItemIndex.Drone, 4);
        Worker(100f, .5f);
        Worker(100f, 1.5f);
        DroneTaskRequestUtility.SubmitBuildingDemolition(_entityManager, first);
        DroneTaskRequestUtility.SubmitBuildingDemolition(_entityManager, second);
        using var workers = _entityManager.CreateEntityQuery(typeof(DroneWorker));
        int peak = workers.CalculateEntityCount();
        for (int i = 0; i < 12; i++)
        {
            Tick();
            peak = math.max(peak, workers.CalculateEntityCount());
        }
        Assert.AreEqual(2, peak);
        SetSlot(_station, 1, ItemIndex.None, 0);
        RunUntil(() => !_entityManager.Exists(first) && !_entityManager.Exists(second), 1f);
        RunUntil(() => InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Iron) == max + 1, 1f);
    }

    [Test]
    public void RefundActivation_RechecksTheLastSlotClaimedByPublishedPrecollection()
    {
        Entity drainTarget = Building(new int2(4, 0));
        Entity refundTarget = Building(new int2(6, 0));
        SetStorageRefund((ItemIndex.Iron, 4));
        SetSlot(_station, 1, ItemIndex.Coal, 1);
        SetSlot(drainTarget, 0, ItemIndex.Copper, 1);
        Entity drainRoot = Create(drainTarget);
        // 선회수 작업이 먼저 공개된 후 환급 집결을 접수한다.
        Tick();
        Entity refundRoot = Create(refundTarget);
        Entity worker = Worker(100f);
        using var ownerQuery = _entityManager.CreateEntityQuery(typeof(DroneTransportPlanDecisionElement));
        Entity owner = ownerQuery.GetSingletonEntity();
        for (int i = 0; i < 12; i++)
        {
            Tick(reserve: false);
            if (_entityManager.GetBuffer<DroneTransportPlanDecisionElement>(owner, true).Length > 0 &&
                _entityManager.GetBuffer<DroneTaskCandidateDecisionElement>(owner, true).Length > 0)
                break;
        }
        Assert.AreEqual(2, _entityManager.GetComponentData<DroneDemolitionProgress>(refundRoot).RequiredWorkers);
        Assert.IsFalse(_entityManager.GetComponentData<DroneDemolitionProgress>(refundRoot).AwaitingSpace);
        EnableStationAutomation();
        SetSlot(_station, 2, ItemIndex.Drone, 4);

        Tick();

        Entity assignment = Assignment(worker);
        Assert.AreNotEqual(Entity.Null, assignment);
        Entity child = _entityManager.GetComponentData<DroneTaskAssignment>(assignment).Task;
        Assert.AreEqual(drainRoot, _entityManager.GetComponentData<DroneLogisticsTask>(child).DemolitionRoot);
        var claims = _entityManager.GetBuffer<DroneStationReservedSlotElement>(_station);
        Assert.AreEqual(1, claims.Length);
        Assert.AreEqual(ItemIndex.Copper, claims[0].ItemType);
        using var resultsQuery = _entityManager.CreateEntityQuery(typeof(DroneAutomaticStationRequest), typeof(DroneStationResult));
        using var records = resultsQuery.ToEntityArray(Allocator.Temp);
        int denied = 0;
        foreach (Entity record in records)
        {
            if (_entityManager.GetComponentData<DroneAutomaticStationRequest>(record).DemandTask != refundRoot)
                continue;
            var result = _entityManager.GetComponentData<DroneStationResult>(record);
            Assert.AreEqual(DroneStationOperation.ActivateStored, result.Operation);
            Assert.AreEqual(DroneStationRequestStatus.Busy, result.Status);
            denied++;
        }
        Assert.Greater(denied, 0);
        Assert.AreEqual(4, InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Drone));
    }

    [Test]
    public void DemolitionCommitContention_LoadedCargoSkipsPreparingStation()
    {
        Entity target = Building(new int2(4, 0));
        Entity original = Building(new int2(7, 0));
        SetSlot(_station, 0, ItemIndex.Coal, 1);
        SetSlot(_station, 1, ItemIndex.Coal, 1);
        SetStorageRefund((ItemIndex.Iron, 2));
        Entity worker = Worker(100f);
        Create(target);
        RunUntil(() => !_entityManager.Exists(target));
        Assert.AreEqual(2, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);

        _entityManager.DestroyEntity(original);
        Entity preparing = TransportStation(new int2(5, 0));
        Entity alternative = Building(new int2(12, 0));
        Create(preparing);
        Assert.IsTrue(_entityManager.HasComponent<PreparingStationDemolition>(preparing));
        RunUntil(() => InventoryTestUtility.Count(_entityManager, alternative, ItemIndex.Iron) == 2, 1f);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(preparing, true).IsEmpty);
        AssertNoWorldItems();
    }

    [Test]
    public void DemolitionCommitContention_LoadedCargoClaimsTheOnlySlotBeforeANewCrew()
    {
        Entity first = Building(new int2(4, 0));
        Entity original = Building(new int2(7, 0));
        SetSlot(_station, 0, ItemIndex.Coal, 1);
        SetSlot(_station, 1, ItemIndex.Coal, 1);
        SetStorageRefund((ItemIndex.Iron, 1));
        Entity loaded = Worker(100f);
        Create(first);
        RunUntil(() => !_entityManager.Exists(first));
        Entity assignment = Assignment(loaded);
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneCargoState>(loaded).Quantity);

        _entityManager.DestroyEntity(original);
        Entity second = Building(new int2(6, 0));
        SetStorageRefund((ItemIndex.Copper, 1));
        Entity idle = Worker(100f);
        Create(second);
        Entity shared = Building(new int2(8, 0));
        SetSlot(shared, 1, ItemIndex.Coal, 1);
        RunUntil(() => Assignment(idle) != Entity.Null ||
            _entityManager.GetComponentData<DroneTaskAssignment>(assignment).Destination == shared, 0f);
        Assert.AreEqual(shared, _entityManager.GetComponentData<DroneTaskAssignment>(assignment).Destination);
        Assert.AreEqual(Entity.Null, Assignment(idle));
        var claims = _entityManager.GetBuffer<DroneStationReservedSlotElement>(shared, true);
        Assert.AreEqual(1, claims.Length);
        Assert.AreEqual(loaded, claims[0].TransportWorker);
        SetSlot(shared, 1, ItemIndex.None, 0);
        RunUntil(() => !_entityManager.Exists(second), 1f);
        RunUntil(() => InventoryTestUtility.Count(_entityManager, shared, ItemIndex.Iron) == 1 &&
            InventoryTestUtility.Count(_entityManager, shared, ItemIndex.Copper) == 1, 1f);
        AssertNoWorldItems();
    }

    [Test]
    public void RefundInCargoDoesNotRequireAWorldItemPrefab()
    {
        Entity target = Building(new int2(4, 0));
        SetStorageRefund((ItemIndex.Iron, 1));
        Entity worker = Worker(100f);
        Entity task = Create(target);
        RunUntil(() => _entityManager.HasComponent<BuildingDemolitionExecutionRequest>(task));
        using (var query = _entityManager.CreateEntityQuery(typeof(ItemPrefabDatabase)))
        {
            var prefabs = _entityManager.GetBuffer<ItemPrefabElement>(query.GetSingletonEntity());
            for (int i = prefabs.Length - 1; i >= 0; i--)
                if (prefabs[i].Type == ItemIndex.Iron) prefabs.RemoveAt(i);
        }

        Tick();
        Assert.IsFalse(_entityManager.Exists(target));
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        AssertNoWorldItems();
        Assert.AreEqual(BuildingDemolitionResultStatus.Completed, _entityManager.GetComponentData<BuildingDemolitionResult>(task).Status);
    }

    [Test]
    public void BuildingWithoutMovementGeometry_IsRejectedWithoutLeavingAnUnserviceablePendingState()
    {
        Entity target = _entityManager.CreateEntity(typeof(BuildingIdentity));
        TestEntityFactory.SetBuildingIdentity(_entityManager, target, TestBuildingIds.Storage);
        Entity request = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.BuildingDemolition, target, ItemIndex.None);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(request).Status);
        Assert.IsFalse(_entityManager.HasComponent<PendingBuildingDemolition>(target));
    }

    private Entity Create(Entity target)
    {
        Entity request = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.BuildingDemolition, target, ItemIndex.None);
        Tick();
        var result = Result(request);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, result.Status);
        return result.Task;
    }

    private DroneTaskRequestResult Result(Entity request)
    {
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, request, out var result));
        return result;
    }

    private Entity Reach(Entity worker)
    {
        Entity assignment = Entity.Null;
        for (int i = 0; i < 16 && assignment == Entity.Null; i++)
        {
            Tick(); assignment = _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
        }
        Assert.AreNotEqual(Entity.Null, assignment);
        Tick(100f);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.AwaitingDelivery, _entityManager.GetComponentData<DroneTaskAssignment>(assignment).State);
        return assignment;
    }

    private Entity TransportStation(int2 position)
    {
        Entity station = Building(position);
        TestEntityFactory.SetBuildingIdentity(_entityManager, station, TestBuildingIds.DroneStation);
        _entityManager.AddComponent<DroneStation>(station);
        _entityManager.AddComponentData(station, new DroneStationStorage { DedicatedSlotCount = 1 });
        _entityManager.AddBuffer<DockedDroneElement>(station);
        _entityManager.AddBuffer<DroneStationReservedSlotElement>(station);
        _entityManager.AddComponentData(station, _entityManager.GetComponentData<DroneStationNetworkDecision>(_station));
        return station;
    }

    private void EnableStationAutomation()
    {
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationAutomationDecisionSystem>());
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationLifecycleDecisionSystem>());
        _reservation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationActivationReservationSystem>());
        _reservation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationLifecycleReservationSystem>());
        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationLifecycleApplySystem>());
        _decision.SortSystems();
        _reservation.SortSystems();
        _apply.SortSystems();
    }

    private void SetSlot(Entity storage, int slot, ItemIndex type, int quantity)
    {
        var slots = _entityManager.GetBuffer<StorageSlotElement>(storage);
        slots[slot] = new StorageSlotElement { ItemType = type, Quantity = quantity };
    }

    private Entity Building(int2 position) => Entities.CreateStorage(position, new int2(1, 1), slotCount: 2);
    private Entity Assignment(Entity worker) => _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;

    private void RunUntil(System.Func<bool> condition, float dt = 100f)
    {
        for (int i = 0; i < 60 && !condition(); i++) Tick(dt);
        Assert.IsTrue(condition(), "철거 흐름이 기대한 상태에 도달하지 않았다.");
    }

    private void AssertNoWorldItems()
    {
        using var items = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Assert.AreEqual(0, items.CalculateEntityCount());
    }

    private void SetStorageRefund(params (ItemIndex Type, int Quantity)[] refund)
    {
        using var query = _entityManager.CreateEntityQuery(typeof(BuildingConstructionMaterialElement));
        var costs = _entityManager.GetBuffer<BuildingConstructionMaterialElement>(query.GetSingletonEntity());
        for (int i = costs.Length - 1; i >= 0; i--)
            if (costs[i].BuildingId == TestBuildingIds.Storage) costs.RemoveAt(i);
        foreach (var material in refund)
            costs.Add(new BuildingConstructionMaterialElement(TestBuildingIds.Storage, material.Type, material.Quantity));
    }

    private Entity Worker(float charge, float x = 0.5f)
    {
        Entity worker = _entityManager.CreateEntity(typeof(LocalTransform), typeof(LocalToWorld), typeof(DroneBatteryState));
        var position = new float3(x, 0.5f, 0);
        _entityManager.SetComponentData(worker, LocalTransform.FromPosition(position));
        _entityManager.SetComponentData(worker, new DroneBatteryState { CurrentCharge = charge });
        var ecb = _end.CreateCommandBuffer();
        Assert.IsTrue(DroneSpawnUtility.TryInitializeWorkerRole(_entityManager, ref ecb, worker, position, 100, out var error), error);
        _end.Update();
        return worker;
    }

    private void Tick(float dt = 0f, bool endSimulation = true, bool reserve = true)
    {
        _time += dt;
        Simulation.SetDeltaTime(dt, _time);
        Simulation.UpdateAndComplete(_command);
        _endCommand.Update();
        _preparation.Update();
        Simulation.UpdateAndComplete(_building);
        _endBuilding.Update();
        _decision.Update();
        if (reserve) _reservation.Update();
        _execution.Update();
        _apply.Update();
        if (endSimulation) _end.Update();
    }
    [Test]
    public void FirstDemolitionCreatesEndCommandAndIdleCommandClearsApprovals()
    {
        using var world = new World(nameof(FirstDemolitionCreatesEndCommandAndIdleCommandClearsApprovals));
        var manager = world.EntityManager;
        var command = world.GetOrCreateSystem<BuildingDemolitionCommandSystem>();
        var target = manager.CreateEntity(typeof(BuildingIdentity), typeof(GridPosition), typeof(BuildingFootprint));
        var request = DroneTaskRequestUtility.SubmitBuildingDemolition(manager, target);
        Assert.IsNull(world.GetExistingSystemManaged<EndCommandEntityCommandBufferSystem>());

        command.Update(world.Unmanaged);
        var end = world.GetExistingSystemManaged<EndCommandEntityCommandBufferSystem>();
        end.Update();
        Assert.IsTrue(manager.HasComponent<PendingBuildingDemolition>(target));
        using var approvals = manager.CreateEntityQuery(typeof(ApprovedDemolitionTarget));
        Assert.AreEqual(target, approvals.GetSingletonBuffer<ApprovedDemolitionTarget>(true)[0].Target);

        // 철거가 끝나 요청과 표식이 모두 사라진 다음 Command의 조기 반환 경로를 검사한다.
        manager.DestroyEntity(request);
        manager.DestroyEntity(target);
        command.Update(world.Unmanaged);
        Assert.IsTrue(approvals.GetSingletonBuffer<ApprovedDemolitionTarget>(true).IsEmpty);
    }

    [Test]
    public void CancellingDemolitionPreservesPendingCraftersRecipeProgressAndStock()
    {
        Entity target = Entities.CreateCrafter(new int2(4, 0), 1);
        var before = _entityManager.GetComponentData<CrafterState>(target);
        before.IsCraftingActive = true;
        before.Progress = .5f;
        _entityManager.SetComponentData(target, before);
        Entities.CreateStoredItem(target, ItemIndex.Iron_Ore, 0);
        Entity task = Create(target);
        Entity edit = _entityManager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        _entityManager.SetComponentData(edit, new ChangeCrafterRecipeRequest(target, 0));
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<CrafterRecipeCommandSystem>());
        _endCommand.Update();
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        Tick();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        Assert.IsTrue(_entityManager.HasComponent<PendingBuildingDemolition>(target));

        // 취소가 확정되어도 이번 Command가 끝나기 전에는 기존 철거 표식이 유효하다.
        var recipes = _world.GetOrCreateSystem<CrafterRecipeCommandSystem>();
        Entity RequestClear()
        {
            var request = _entityManager.CreateEntity(typeof(ChangeCrafterRecipeRequest), typeof(WorldUiRequestOwner));
            _entityManager.SetComponentData(request, new ChangeCrafterRecipeRequest(target, 0));
            return request;
        }
        var blocked = RequestClear();
        Simulation.Update(_command);
        Simulation.Update(recipes);
        _endCommand.Update();
        Assert.AreEqual(0, _entityManager.GetComponentData<WorldUiBuildingCommandResult>(blocked).AcceptedCount);
        Assert.IsFalse(_entityManager.HasComponent<PendingBuildingDemolition>(target));
        var after = _entityManager.GetComponentData<CrafterState>(target);
        Assert.AreEqual(before.SelectedRecipeId, after.SelectedRecipeId);
        Assert.AreEqual(before.Progress, after.Progress);
        Assert.IsTrue(after.IsCraftingActive);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, target, ItemIndex.Iron_Ore));
        Assert.IsTrue(_entityManager.GetBuffer<ProductSlotElement>(target).IsEmpty);

        var accepted = RequestClear();
        Simulation.Update(_command);
        Simulation.Update(recipes);
        _endCommand.Update();
        Assert.AreEqual(1, _entityManager.GetComponentData<WorldUiBuildingCommandResult>(accepted).AcceptedCount);
        Assert.AreEqual(0, _entityManager.GetComponentData<CrafterState>(target).SelectedRecipeId);
        Assert.AreEqual(1, _entityManager.GetBuffer<ProductSlotElement>(target)[0].Quantity);
    }

}
