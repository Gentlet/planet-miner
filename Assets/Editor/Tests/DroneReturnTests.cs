using System;
using NUnit.Framework;
using Unity.Collections;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>실제 귀환 이동과 정거장 요청/공개를 연결해 수납과 수요 기반 재출고를 검사한다.</summary>
public class DroneReturnTests : EcsWorldTestFixture
{
    private SimulationPreparationGroup _preparation;
    private DroneDecisionGroup _decision;
    private DroneReservationGroup _reservation;
    private DroneExecutionGroup _execution;
    private DroneStateApplyGroup _apply;
    private EndSimulationEntityCommandBufferSystem _end;
    private double _time;

    public override void SetUp()
    {
        base.SetUp();
        _time = 0;
        Entities.PrepareSimulationConfiguration();
        using (var registry = _entityManager.CreateEntityQuery(typeof(ItemRegistry)))
        {
            var items = _entityManager.GetBuffer<ItemConfigElement>(registry.GetSingletonEntity());
            for (int i = 0; i < items.Length; i++)
            {
                if (items[i].ItemType == ItemIndex.Drone)
                    items[i] = new ItemConfigElement(ItemIndex.Drone, 50, items[i].ItemId);
            }
        }
        CreateGameplayPrefabDatabases();
        TestPrefabDatabaseFactory.CreateDrones(_entityManager);
        Assert.IsTrue(DroneConfigInitializationSystem.Initialize(_entityManager));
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
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationAutomationDecisionSystem>());
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationLifecycleDecisionSystem>());
        _reservation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskReservationSystem>());
        _reservation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationActivationReservationSystem>());
        _reservation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneReturnReservationSystem>());
        _reservation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationLifecycleReservationSystem>());
        _execution.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneItemTransferExecutionSystem>());
        _execution.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskExecutionSystem>());
        _execution.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneMovementExecutionSystem>());
        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskLifecycleApplySystem>());
        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneMovementApplySystem>());
        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskAssignmentPublishSystem>());
        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationLifecycleApplySystem>());
        _preparation.SortSystems();
        _decision.SortSystems();
        _reservation.SortSystems();
        _execution.SortSystems();
        _apply.SortSystems();
    }

    [Test]
    public void NormalReturn_UsesActualMovementAndConsumption_ThenDocksWithoutInventingCharge()
    {
        Entity station = Station(int2.zero);
        Entity worker = Worker(new float3(4.5f, 0.5f, 0), 40);
        Tick(0.25f);
        Assert.AreEqual(3.5f, Position(worker).x, 0.0001f);
        Assert.AreEqual(39f, Charge(worker), 0.0001f);
        Assert.IsFalse(_entityManager.HasComponent<DroneDocked>(worker));
        Until(() => _entityManager.HasComponent<DroneDocked>(worker), 1f);
        Assert.AreEqual(new float3(0.5f, 0.5f, 0), Position(worker));
        Assert.AreEqual(36f, Charge(worker), 0.0001f);
        Assert.AreEqual(station, _entityManager.GetComponentData<DroneDocked>(worker).Station);
        Assert.IsTrue(_entityManager.HasComponent<DroneWorker>(worker));
        Assert.IsFalse(_entityManager.HasComponent<ItemIdentity>(worker));
        for (int i = 0; i < 4; i++) Tick(1f);
        Assert.AreEqual(36f, Charge(worker), 0.0001f);
        Assert.AreEqual(1, _entityManager.GetBuffer<DockedDroneElement>(station).Length);
    }

    [TestCase(4.08f, false)]
    [TestCase(4.08f, true)]
    [TestCase(0.0000001f, false)]
    public void InsufficientCharge_ContinuesToStationAtEmergencySpeedAfterDepletion(float remaining, bool carrying)
    {
        Entity station = Station(new int2(19, 1), slots: 2);
        _entityManager.SetComponentData(station, new DroneStationStorage { DedicatedSlotCount = 1 });
        const float startX = 31.7311f;
        Entity worker = Worker(new float3(startX, 1.5f, 0f), remaining);
        Entity assignment = Entity.Null;
        if (carrying)
        {
            var task = _entityManager.CreateEntity(typeof(DroneLogisticsTask));
            _entityManager.SetComponentData(task, new DroneLogisticsTask
            {
                Kind = DroneLogisticsTaskKindEnum.ConstructionSupply, State = DroneLogisticsTaskStateEnum.Closed,
                CreationSequence = 1, ItemType = ItemIndex.Iron
            });
            assignment = _entityManager.CreateEntity(typeof(DroneTaskAssignment));
            _entityManager.SetComponentData(assignment, new DroneTaskAssignment
            {
                Worker = worker, Task = task, OriginalTaskCreationSequence = 1, Revision = 1,
                AssignedQuantity = 1, ItemType = ItemIndex.Iron, State = DroneTaskAssignmentStateEnum.Retargeting
            });
            _entityManager.SetComponentData(worker, new DroneWorkerAssignment { Assignment = assignment });
            _entityManager.SetComponentData(worker, new DroneCargoState
            {
                Origin = DroneCargoOriginEnum.Supply, ItemType = ItemIndex.Iron, Quantity = 1
            });
        }

        Until(() => _entityManager.GetComponentData<DroneMovementState>(worker).ReturnStation == station, 0.25f);
        Assert.AreEqual(startX - math.min(remaining, 1f), Position(worker).x, 0.0001f);
        Assert.AreEqual(remaining - (startX - Position(worker).x), Charge(worker));

        float lastPoweredX = startX - remaining;
        float unspentCharge = remaining - (startX - lastPoweredX);
        Until(() => _entityManager.GetComponentData<DroneMovementDecision>(worker).Purpose ==
            DroneFlightPurposeEnum.EmergencyReturn, 0.25f);
        Assert.AreEqual(station, _entityManager.GetComponentData<DroneMovementState>(worker).ReturnStation);
        Assert.AreEqual(lastPoweredX - 0.125f, Position(worker).x, 0.0001f);
        Assert.AreEqual(unspentCharge, Charge(worker));
        Until(() => _entityManager.HasComponent<DroneDocked>(worker), 2f);
        Assert.AreEqual(station, _entityManager.GetComponentData<DroneDocked>(worker).Station);
        Assert.AreEqual(19.5f, Position(worker).x, 0.0001f);
        Assert.AreEqual(unspentCharge, Charge(worker));
        Assert.AreEqual(assignment, Assignment(worker));
        Assert.AreEqual(carrying ? 1 : 0, InventoryTestUtility.Count(_entityManager, worker, ItemIndex.Iron));
    }

    [TestCase(0)]
    [TestCase(49)]
    public void FullChargeAtStation_StoresQuantityOnlyAtCommit_AndStaysStoredWithoutDemand(int stackedDrones)
    {
        Entity station = Station(int2.zero, 1);
        for (int i = 0; i < stackedDrones; i++) Entities.CreateStoredItem(station, ItemIndex.Drone);
        Entity worker = Worker(new float3(0.5f, 0.5f, 0), 100);
        // 실제 도착 위치만 준비하고 정거장 요청과 역할 전환은 시스템이 처리한다.
        for (int i = 0; i < 6 && _entityManager.HasComponent<DroneWorker>(worker); i++)
        {
            TickWithoutCommit();
            Assert.IsTrue(_entityManager.HasComponent<DroneWorker>(worker));
            Assert.IsFalse(_entityManager.HasComponent<ItemIdentity>(worker));
            _end.Update();
        }
        Assert.IsFalse(_entityManager.Exists(worker));
        Assert.Greater(InventoryTestUtility.Count(_entityManager, station), 0);
        Assert.AreEqual(stackedDrones + 1, InventoryTestUtility.Count(_entityManager, station));
        Assert.IsFalse(_entityManager.HasComponent<DroneWorker>(worker));
        for (int i = 0; i < 6; i++) Tick();
        Assert.IsFalse(_entityManager.Exists(worker));
        Assert.AreEqual(stackedDrones + 1, InventoryTestUtility.Count(_entityManager, station));
        using var automatic = _entityManager.CreateEntityQuery(typeof(DroneAutomaticStationRequest));
        Assert.AreEqual(0, automatic.CalculateEntityCount());
    }

    [Test]
    public void ReturnSelection_PrefersCurrentNetworkBeforeCloserOtherNetwork_ThenFallsBackWhenFull()
    {
        Entity same = Station(new int2(10, 0), 1);
        Entity other = Station(new int2(1, 0), 1, bounds: new DroneStationActivityBounds
        {
            MinX = 1, MinY = 0, MaxX = 1, MaxY = 0
        });
        Entity worker = Worker(new float3(0.5f, 0.5f, 0), 40);
        Tick();
        Assert.AreEqual(same, _entityManager.GetComponentData<DroneMovementState>(worker).ReturnStation);
        FillDroneStorage(same);
        Tick();
        Assert.AreEqual(other, _entityManager.GetComponentData<DroneMovementState>(worker).ReturnStation);
        Assert.AreEqual(40, Charge(worker));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void NearFullWorker_NewReachableChargingDock_ReplacesUnreachableReturnTarget(bool exactAt144Hz)
    {
        var farAnchor = new int2(120, 0);
        Entity far = Station(farAnchor, 1, bounds: DroneStationRangeUtility.GetActivityBounds(
            farAnchor, new int2(1, 1), DirectionEnum.Up, 1));
        FillDroneStorage(far);
        float charge = math.asfloat(math.asuint(100f) - 1u);
        float originX = exactAt144Hz ? 100.5f - charge : 0.45f;
        Entity worker = Worker(new float3(originX, 0.5f, 0f), charge);
        Tick(0f);
        Assert.AreEqual(far, _entityManager.GetComponentData<DroneMovementState>(worker).ReturnStation);

        var nearAnchor = new int2(exactAt144Hz ? 100 : -100, 0);
        Entity near = Station(nearAnchor, 1, bounds: DroneStationRangeUtility.GetActivityBounds(
            nearAnchor, new int2(1, 1), DirectionEnum.Up, 1));
        FillDroneStorage(near);
        float deltaTime = exactAt144Hz ? 1f / 144f : 0.25f;
        Tick(exactAt144Hz ? deltaTime : 1f / 60f);
        var decision = _entityManager.GetComponentData<DroneMovementDecision>(worker);
        Assert.AreEqual(DroneFlightPurposeEnum.NormalReturn, decision.Purpose);
        Assert.AreEqual(near, decision.Station);
        for (int i = 0; i < (exactAt144Hz ? 3602 : 110) && !_entityManager.HasComponent<DroneDocked>(worker); i++)
        {
            Tick(deltaTime);
            Assert.AreNotEqual(DroneFlightPurposeEnum.EmergencyReturn,
                _entityManager.GetComponentData<DroneMovementDecision>(worker).Purpose);
        }
        Assert.IsTrue(_entityManager.HasComponent<DroneDocked>(worker));
        Assert.AreEqual(near, _entityManager.GetComponentData<DroneDocked>(worker).Station);
        Assert.AreEqual(exactAt144Hz ? 0f : charge - 99.95f, Charge(worker), exactAt144Hz ? 0f : 0.0001f);
    }

    [Test]
    public void EqualDistanceStations_UsePlacementStamp_AndReplaceDisappearedDestination()
    {
        Entity left = Station(new int2(-4, 0), 1, stamp: 2);
        Entity right = Station(new int2(4, 0), 1, network: left, stamp: 1);
        Entity worker = Worker(new float3(0.5f, 0.5f, 0), 40);
        Tick();
        Assert.AreEqual(right, _entityManager.GetComponentData<DroneMovementState>(worker).ReturnStation);
        _entityManager.DestroyEntity(right);
        Tick();
        Assert.AreEqual(left, _entityManager.GetComponentData<DroneMovementState>(worker).ReturnStation);
        Until(() => _entityManager.HasComponent<DroneDocked>(worker), 1f);
        Assert.AreEqual(left, _entityManager.GetComponentData<DroneDocked>(worker).Station);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void NoAvailableStation_PreservesActiveWorkerPositionAndBattery(bool fullStation)
    {
        if (fullStation)
        {
            Entity station = Station(int2.zero, 1);
            FillDroneStorage(station);
        }
        Entity worker = Worker(new float3(4.5f, 0.5f, 0), 100);
        for (int i = 0; i < 5; i++) Tick(1f);
        Assert.AreEqual(new float3(4.5f, 0.5f, 0), Position(worker));
        Assert.AreEqual(100, Charge(worker));
        Assert.IsTrue(_entityManager.HasComponent<DroneWorker>(worker));
        Assert.IsFalse(_entityManager.HasComponent<DroneDocked>(worker));
        Assert.IsFalse(_entityManager.HasComponent<ItemIdentity>(worker));
    }

    [Test]
    public void ReturningWorkers_DockTogetherWithOnlyOneStorageSlot()
    {
        Entity station = Station(int2.zero, 1);
        Entity first = Worker(new float3(1.5f, 0.5f, 0), 40);
        Entity second = Worker(new float3(-0.5f, 0.5f, 0), 40);
        for (int i = 0; i < 8; i++) Tick(1f);
        Assert.AreEqual(2, _entityManager.GetBuffer<DockedDroneElement>(station).Length);
        Assert.AreEqual(2, (_entityManager.HasComponent<DroneDocked>(first) ? 1 : 0) +
            (_entityManager.HasComponent<DroneDocked>(second) ? 1 : 0));
        Assert.IsTrue(_entityManager.HasComponent<DroneWorker>(first));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, station));
    }

    [Test]
    public void FullDockedWorker_LeavesAFullStationForAnotherStorageDestination()
    {
        Entity source = Station(int2.zero, 1);
        FillDroneStorage(source);
        Entity worker = Worker(new float3(0.5f, 0.5f, 0), 99f);
        Until(() => _entityManager.HasComponent<DroneDocked>(worker));
        _entityManager.SetComponentData(worker, new DroneBatteryState { CurrentCharge = 100f });
        Tick();
        Assert.AreEqual(source, _entityManager.GetComponentData<DroneDocked>(worker).Station);
        Assert.AreEqual(50, InventoryTestUtility.Count(_entityManager, source));
        Entity destination = Station(new int2(4, 0), 1, network: source);
        Until(() => _entityManager.HasComponent<DroneDocked>(worker) &&
            _entityManager.GetComponentData<DroneDocked>(worker).Station == destination, 0.5f);
        Assert.AreEqual(new float3(4.5f, 0.5f, 0), Position(worker));
        Assert.Less(Charge(worker), 100f);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, destination));
        _entityManager.SetComponentData(worker, new DroneBatteryState { CurrentCharge = 100f });
        Until(() => !_entityManager.Exists(worker));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, destination));
        Assert.AreEqual(50, InventoryTestUtility.Count(_entityManager, source));
    }

    [Test]
    public void EmergencyArrival_DocksEvenWhenTheOnlyStorageSlotFills()
    {
        Entity first = Station(int2.zero, 1);
        Station(new int2(4, 0), 1, network: first, stamp: 2);
        Entity worker = Worker(new float3(2.5f, 0.5f, 0), 0);
        Tick(4f);
        Assert.AreEqual(first, _entityManager.GetComponentData<DroneMovementState>(worker).ChargingStation);
        Assert.AreEqual(new float3(0.5f, 0.5f, 0), Position(worker));
        Assert.IsFalse(_entityManager.HasComponent<DroneDocked>(worker));
        // 도착 공개와 정박 요청 사이에 재고가 들어와도 충전 관계는 성립한다.
        Entities.CreateStoredItem(first, ItemIndex.Drone);
        Tick();
        Until(() => _entityManager.HasComponent<DroneDocked>(worker), 2f);
        Assert.AreEqual(first, _entityManager.GetComponentData<DroneDocked>(worker).Station);
        Assert.AreEqual(0f, Charge(worker));
        Assert.Greater(InventoryTestUtility.Count(_entityManager, first), 0);
        Assert.IsTrue(_entityManager.HasComponent<DroneWorker>(worker));
    }

    [Test]
    public void TaskAppearingDuringNormalReturn_IsAssignedBeforeDocking_AtTheCurrentPosition()
    {
        Station(new int2(-10, 0));
        Entity worker = Worker(new float3(0.5f, 0.5f, 0), 80);
        Tick(0.25f);
        float3 returningPosition = Position(worker);
        Assert.AreEqual(-0.5f, returningPosition.x, 0.0001f);
        Storage(new int2(3, 0), 3);
        Entity destination = Storage(new int2(7, 0));
        DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport,
            destination, ItemIndex.Iron, 3);
        Until(() => Assignment(worker) != Entity.Null, 0.25f);
        Entity assignment = Assignment(worker);
        float3 assignedPosition = Position(worker);
        float assignedCharge = Charge(worker);
        Assert.Greater(assignedPosition.x, -9.5f, "Return must yield before reaching the station.");
        Assert.IsFalse(_entityManager.HasComponent<DroneDocked>(worker));
        Tick(0.25f);
        Assert.Greater(Position(worker).x, assignedPosition.x);
        Assert.AreEqual(assignment, Assignment(worker));
        Assert.AreEqual(Entity.Null, _entityManager.GetComponentData<DroneMovementState>(worker).ReturnStation);
        Assert.AreEqual(assignedCharge - 1f, Charge(worker), 0.0001f);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void StoredDroneDemand_ActivatesOnlyRequiredCount_ThenPublishesAnAssignmentOnALaterTick(bool multipleStations)
    {
        Entity station = Station(int2.zero, 2);
        Entities.CreateStoredItem(station, ItemIndex.Drone);
        Entities.CreateStoredItem(station, ItemIndex.Drone);
        Entities.CreateStoredItem(station, ItemIndex.Drone);
        Entity alternate = multipleStations ? Station(new int2(10, 0), 2, network: station) : Entity.Null;
        if (multipleStations) Entities.CreateStoredItem(alternate, ItemIndex.Drone);
        if (multipleStations) Entities.CreateStoredItem(alternate, ItemIndex.Drone);
        int totalStored = multipleStations ? 5 : 3;
        for (int i = 0; i < 4; i++) Tick();
        Assert.AreEqual(3, InventoryTestUtility.Count(_entityManager, station));
        Assert.AreEqual(0, WorkerCount());
        Storage(new int2(3, 0), 3);
        Entity destination = Storage(new int2(7, 0));
        DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport,
            destination, ItemIndex.Iron, 3);
        Until(() => WorkerCount() == 1);
        Entity activated = OnlyWorker();
        Assert.AreEqual(Entity.Null, Assignment(activated));
        Assert.IsFalse(_entityManager.GetComponentData<DroneWorkerObservation>(activated).CanAcceptTask);
        Assert.IsFalse(_entityManager.HasComponent<ItemIdentity>(activated));
        Assert.AreEqual(totalStored - 1, StoredDroneCount(station, alternate));
        Until(() => Assignment(activated) != Entity.Null);
        for (int i = 0; i < 5; i++) Tick();
        Assert.AreEqual(1, WorkerCount());
        Assert.AreEqual(totalStored - 1, StoredDroneCount(station, alternate));
        Entity assignment = Assignment(activated);
        Assert.AreEqual(3, _entityManager.GetComponentData<DroneTransportReservation>(assignment).RemainingQuantity);
    }

    [Test]
    public void ReturningCargo_RetargetsToAnAvailableReceiver_WithoutLosingIdentityOrRestartingItsRevision()
    {
        Entity station = Station(new int2(-10, 0));
        Entity worker = Worker(new float3(0.5f, 0.5f, 0), 80);
        Entities.CreateStoredItem(worker, ItemIndex.Iron);
        SetCargoOrigin(worker, DroneCargoOriginEnum.Recovery);
        Entity task = _entityManager.CreateEntity(typeof(DroneLogisticsTask));
        _entityManager.SetComponentData(task, new DroneLogisticsTask
        {
            Kind = DroneLogisticsTaskKindEnum.WorldItemRecovery,
            State = DroneLogisticsTaskStateEnum.Closed,
            CreationSequence = 1,
            ItemType = ItemIndex.Iron,
            Target = Entity.Null
        });
        Entity assignment = _entityManager.CreateEntity(typeof(DroneTaskAssignment));
        _entityManager.SetComponentData(assignment, new DroneTaskAssignment
        {
            Worker = worker, Task = task, OriginalTaskCreationSequence = 1, Revision = 1,
            ItemType = ItemIndex.Iron, State = DroneTaskAssignmentStateEnum.Retargeting
        });
        _entityManager.SetComponentData(worker, new DroneWorkerAssignment { Assignment = assignment });
        // 이전 작업 정산으로 보존된 화물과 진행 중 정상 귀환을 입력으로 준비한다.
        _entityManager.SetComponentData(worker, new DroneMovementState { ReturnStation = station, IsNormalReturn = true });
        Entity receiver = Storage(new int2(4, 0));
        Until(() => _entityManager.GetComponentData<DroneTaskAssignment>(assignment).State ==
            DroneTaskAssignmentStateEnum.MovingToDestination, 0.25f);
        var retargeted = _entityManager.GetComponentData<DroneTaskAssignment>(assignment);
        Assert.AreEqual(receiver, retargeted.Destination);
        Assert.AreEqual(DroneActionKindEnum.StoreCargo, retargeted.NextAction);
        Assert.Greater(retargeted.Revision, 1);
        Assert.Greater(InventoryTestUtility.Count(_entityManager, worker), 0);
        Assert.AreEqual(ItemIndex.Iron, _entityManager.GetComponentData<DroneCargoState>(worker).ItemType);
        Tick(0.25f);
        Assert.AreEqual(retargeted.Revision, _entityManager.GetComponentData<DroneTaskAssignment>(assignment).Revision);
        Assert.AreEqual(assignment, Assignment(worker));
        Assert.AreEqual(Entity.Null, _entityManager.GetComponentData<DroneMovementState>(worker).ReturnStation);
        Assert.Greater(InventoryTestUtility.Count(_entityManager, worker), 0);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DockedCargo_InvalidatedDestination_ReactivatesAndRetargetsWithoutCharging(bool disabled)
    {
        var bounds = new DroneStationActivityBounds { MinX = -100, MinY = -100, MaxX = 250, MaxY = 100 };
        Entity station = Station(new int2(60, 0), bounds: bounds);
        Station(new int2(120, 0), network: station, stamp: 2, bounds: bounds);
        Storage(int2.zero, 3);
        Entity destination = Storage(new int2(180, 0));
        Entity worker = Worker(new float3(0.5f, 0.5f, 0), 100f);
        DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport,
            destination, ItemIndex.Iron, 3);
        Until(() => Assignment(worker) != Entity.Null);
        Entity assignment = Assignment(worker);
        Until(() => _entityManager.HasComponent<DroneDocked>(worker), 100f);
        Assert.AreEqual(station, _entityManager.GetComponentData<DroneDocked>(worker).Station);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.MovingToDestination,
            _entityManager.GetComponentData<DroneTaskAssignment>(assignment).State);
        Assert.AreEqual(40f, Charge(worker), 0.0001f);
        var cargo = InventoryTestUtility.Types(_entityManager, worker);
        Assert.AreEqual(3, cargo.Length);

        if (disabled)
        {
            _entityManager.AddComponent<Disabled>(destination);
        }
        else
        {
            _entityManager.AddComponent<PendingBuildingDemolition>(destination);
        }
        Entity receiver = Storage(new int2(61, 0));
        Tick();
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Retargeting,
            _entityManager.GetComponentData<DroneTaskAssignment>(assignment).State);
        Assert.IsTrue(_entityManager.HasComponent<DroneDocked>(worker));
        Until(() => !_entityManager.HasComponent<DroneDocked>(worker));
        Assert.AreEqual(new float3(60.5f, 0.5f, 0), Position(worker));
        Assert.AreEqual(40f, Charge(worker), 0.0001f);
        Assert.AreEqual(assignment, Assignment(worker));
        Until(() => _entityManager.GetComponentData<DroneTaskAssignment>(assignment).State ==
            DroneTaskAssignmentStateEnum.MovingToDestination);
        var retargeted = _entityManager.GetComponentData<DroneTaskAssignment>(assignment);
        Assert.AreEqual(receiver, retargeted.Destination);
        Assert.AreEqual(DroneActionKindEnum.StoreCargo, retargeted.NextAction);
        foreach (var item in cargo)
        {
            Assert.Greater(InventoryTestUtility.Count(_entityManager, worker), 0);
            Assert.AreEqual(ItemIndex.Iron, item);
        }
        Tick(0.1f);
        Assert.AreEqual(retargeted.Revision, _entityManager.GetComponentData<DroneTaskAssignment>(assignment).Revision);
        Assert.AreEqual(assignment, Assignment(worker));
        Tick(1f);
        Until(() => (InventoryTestUtility.Count(_entityManager, worker) == 0));
        Assert.AreEqual(3, DroneSchedulingUtility.CountInventory(_entityManager, receiver, ItemIndex.Iron));
        Assert.AreEqual(39f, Charge(worker), 0.0001f);
        foreach (var item in cargo)
        {
            Assert.Greater(InventoryTestUtility.Count(_entityManager, receiver), 0);
        }
    }

    [Test]
    public void AutomaticDockResult_IsConsumedWithoutTakingExternalStoreResultOrRepeatingTransitions()
    {
        Entity station = Station(int2.zero, 2);
        Entity returningWorker = Worker(new float3(1.5f, 0.5f, 0), 40f);
        Tick(0.25f);
        Assert.AreEqual(new float3(0.5f, 0.5f, 0), Position(returningWorker));
        Assert.IsFalse(_entityManager.HasComponent<DroneDocked>(returningWorker));
        Assert.AreEqual(39f, Charge(returningWorker), 0.0001f);

        Entity storedWorker = Worker(new float3(0.5f, 0.5f, 0), 100f);
        Entity externalRequest = DroneStationRequestUtility.Submit(
            _entityManager, storedWorker, station, DroneStationOperation.Store);
        TickWithoutCommit();

        using var automaticRequests = _entityManager.CreateEntityQuery(typeof(DroneAutomaticStationRequest));
        Assert.AreEqual(1, automaticRequests.CalculateEntityCount());
        Entity automaticRequest = automaticRequests.GetSingletonEntity();
        var automaticInput = _entityManager.GetComponentData<DroneStationRequest>(automaticRequest);
        Assert.AreEqual(returningWorker, automaticInput.Drone);
        Assert.AreEqual(DroneStationOperation.Dock, automaticInput.Operation);
        Assert.IsFalse(_entityManager.HasComponent<DroneStationResult>(automaticRequest));
        Assert.IsFalse(DroneStationRequestUtility.TryConsumeResult(_entityManager, externalRequest, out _));
        Assert.IsTrue(_entityManager.Exists(externalRequest));
        Assert.IsTrue(_entityManager.HasComponent<DroneWorker>(storedWorker));
        Assert.IsFalse(_entityManager.HasComponent<DroneDocked>(returningWorker));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, station));
        Assert.AreEqual(0, _entityManager.GetBuffer<DockedDroneElement>(station).Length);

        _end.Update();

        Assert.AreEqual(DroneStationRequestStatus.Applied,
            _entityManager.GetComponentData<DroneStationResult>(automaticRequest).Status);
        Assert.AreEqual(DroneStationRequestStatus.Applied,
            _entityManager.GetComponentData<DroneStationResult>(externalRequest).Status);
        Assert.Greater(InventoryTestUtility.Count(_entityManager, station), 0);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, station, ItemIndex.Drone));
        Assert.IsFalse(_entityManager.HasComponent<DroneWorker>(storedWorker));
        Assert.AreEqual(station, _entityManager.GetComponentData<DroneDocked>(returningWorker).Station);
        Assert.AreEqual(returningWorker, _entityManager.GetBuffer<DockedDroneElement>(station)[0].Drone);

        // 다음 Decision은 자기 결과만 회수하며 이미 공개한 수납/정박을 다시 적용하지 않는다.
        for (int tick = 0; tick < 3; tick++)
        {
            Tick();
            Assert.IsFalse(_entityManager.Exists(automaticRequest));
            Assert.IsTrue(_entityManager.Exists(externalRequest));
            Assert.AreEqual(0, automaticRequests.CalculateEntityCount());
            Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, station));
            Assert.AreEqual(1, _entityManager.GetBuffer<DockedDroneElement>(station).Length);
            Assert.AreEqual(39f, Charge(returningWorker), 0.0001f);
            Assert.IsFalse(_entityManager.Exists(storedWorker));
        }

        Assert.IsTrue(DroneStationRequestUtility.TryConsumeResult(_entityManager, externalRequest, out var result));
        Assert.AreEqual(storedWorker, result.Drone);
        Assert.AreEqual(DroneStationOperation.Store, result.Operation);
        Assert.AreEqual(DroneStationRequestStatus.Applied, result.Status);
        Assert.IsFalse(DroneStationRequestUtility.TryConsumeResult(_entityManager, externalRequest, out _));
        Tick();
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, station));
        Assert.AreEqual(1, _entityManager.GetBuffer<DockedDroneElement>(station).Length);
        Assert.Greater(InventoryTestUtility.Count(_entityManager, station), 0);
        Assert.AreEqual(station, _entityManager.GetComponentData<DroneDocked>(returningWorker).Station);
    }

    [TestCase(false, -0.5f, -3.5f)]
    [TestCase(true, -2.5f, -1.5f)]
    public void AutomaticDock_UsesOccupiedFootprintAndFirstValidStationInQueryOrder(bool hasBelt, float workerX, float workerY)
    {
        var anchor = new int2(-3, -4);
        Entity first = Station(anchor, stamp: 2);
        Entity second = Station(anchor, stamp: 1);
        foreach (Entity station in new[] { first, second })
        {
            _entityManager.SetComponentData(station, new BuildingFootprint(3, 1));
            if (hasBelt)
            {
                _entityManager.AddComponentData(station, new BeltComponent(1f));
                _entityManager.AddComponentData(station, new Direction(DirectionEnum.Left));
            }
        }
        Entity worker = Worker(new float3(workerX, workerY, 0), 40f);
        using var stations = _entityManager.CreateEntityQuery(typeof(DroneStation), typeof(DroneStationNetworkDecision));
        using var stationOrder = stations.ToEntityArray(Allocator.Temp);

        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationAutomationDecisionSystem>());

        using var requests = _entityManager.CreateEntityQuery(typeof(DroneAutomaticStationRequest), typeof(DroneStationRequest));
        var request = requests.GetSingleton<DroneStationRequest>();
        Assert.AreEqual(worker, request.Drone);
        Assert.AreEqual(DroneStationOperation.Dock, request.Operation);
        Assert.AreEqual(stationOrder[0], request.Station);
    }

    [TestCase(DroneRouteDecisionKindEnum.Create, false, DroneRouteEvaluationStatusEnum.Unreachable, true)]
    [TestCase(DroneRouteDecisionKindEnum.Retain, true, DroneRouteEvaluationStatusEnum.None, true)]
    [TestCase(DroneRouteDecisionKindEnum.Retain, false, DroneRouteEvaluationStatusEnum.None, false)]
    [TestCase(DroneRouteDecisionKindEnum.Retain, true, DroneRouteEvaluationStatusEnum.Reachable, false)]
    public void AutomaticDock_RespectsCreatedAndCurrentlyUnevaluatedRoutes(DroneRouteDecisionKindEnum kind,
        bool currentObservation, DroneRouteEvaluationStatusEnum status, bool hasTaskPriority)
    {
        Entity station = Station(int2.zero);
        Entity worker = Worker(new float3(0.5f, 0.5f, 0), 40f);
        uint revision = _entityManager.GetComponentData<DroneWorkerObservation>(worker).Revision;
        var request = new DroneRouteEvaluationRequest { Worker = worker, WorkerObservationRevision = currentObservation ? revision : revision + 1 };
        var route = new DroneRouteDecisionElement { Kind = kind, Request = request };
        if (kind == DroneRouteDecisionKindEnum.Retain)
        {
            route.ExistingRequest = _entityManager.CreateEntity(typeof(DroneRouteEvaluationRequest),
                typeof(DroneRouteEvaluationResult), typeof(DroneRouteEvaluationDecision));
            _entityManager.SetComponentData(route.ExistingRequest, request);
            _entityManager.SetComponentData(route.ExistingRequest, new DroneRouteEvaluationDecision
            {
                Ready = true, Result = new DroneRouteEvaluationResult { Status = status }
            });
        }
        Entity candidates = DroneSchedulingUtility.GetOrCreateCandidates(_entityManager);
        _entityManager.GetBuffer<DroneRouteDecisionElement>(candidates).Add(route);

        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationAutomationDecisionSystem>());

        using var requests = _entityManager.CreateEntityQuery(typeof(DroneAutomaticStationRequest), typeof(DroneStationRequest));
        Assert.AreEqual(hasTaskPriority ? 0 : 1, requests.CalculateEntityCount());
        if (!hasTaskPriority) Assert.AreEqual(station, requests.GetSingleton<DroneStationRequest>().Station);
    }

    [TestCase(false, true)]
    [TestCase(true, true)]
    [TestCase(true, false)]
    public void AutomaticDemand_DockedAndStoredDronesUseTheSameOrderedNetworkCandidates(bool stationDemolition,
        bool useDockedDrone)
    {
        Entity station = Station(int2.zero, bounds: new DroneStationActivityBounds
        {
            MinX = -6, MaxX = 4, MinY = -2, MaxY = 2
        });
        bool useStoredDrone = !stationDemolition || !useDockedDrone;
        if (useStoredDrone)
        {
            Entities.CreateStoredItem(station, ItemIndex.Drone);
        }
        Entity docked = Entity.Null;
        if (useDockedDrone)
        {
            docked = Worker(new float3(0.5f, 0.5f, 0), 90);
            _entityManager.AddComponentData(docked, new DroneDocked { Station = station, SlotIndex = 1 });
            _entityManager.GetBuffer<DockedDroneElement>(station).Add(new DockedDroneElement { Drone = docked, SlotIndex = 1 });
        }
        Storage(new int2(-2, 0), quantity: 6);
        CreateImportDemand(Storage(new int2(12, 0)), 1);

        Entity expected;
        if (stationDemolition)
        {
            Entity remoteStation = Station(new int2(15, 0), bounds: new DroneStationActivityBounds
            {
                MinX = 12, MaxX = 18, MinY = -2, MaxY = 2
            });
            expected = _entityManager.CreateEntity(typeof(DroneLogisticsTask), typeof(DroneDemolitionProgress));
            _entityManager.SetComponentData(expected, new DroneDemolitionProgress { RequiredWorkers = 1 });
            _entityManager.SetComponentData(expected, new DroneLogisticsTask
            {
                Kind = DroneLogisticsTaskKindEnum.BuildingDemolition,
                State = DroneLogisticsTaskStateEnum.Open,
                Target = remoteStation,
                CreationSequence = 2
            });
            _entityManager.AddComponentData(remoteStation, new PreparingStationDemolition { Task = expected, Started = true });
        }
        else
        {
            Entity boundaryTarget = Storage(new int2(-7, 0));
            _entityManager.SetComponentData(boundaryTarget, new BuildingFootprint(new int2(2, 1)));
            expected = CreateImportDemand(boundaryTarget, 3);
            Entity laterQueryTask = CreateImportDemand(Storage(new int2(3, 0)), 2);
            using var taskQuery = _entityManager.CreateEntityQuery(ComponentType.ReadOnly<DroneLogisticsTask>());
            using var order = taskQuery.ToEntityArray(Allocator.Temp);
            Assert.AreEqual(expected, order[1]);
            Assert.AreEqual(laterQueryTask, order[2]);
        }

        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationAutomationDecisionSystem>());

        using var requests = _entityManager.CreateEntityQuery(typeof(DroneAutomaticStationRequest), typeof(DroneStationRequest));
        using var emitted = requests.ToEntityArray(Allocator.Temp);
        Assert.AreEqual(stationDemolition ? 1 : 2, emitted.Length);
        bool activatedDocked = false;
        bool activatedStored = false;
        foreach (Entity requestEntity in emitted)
        {
            var request = _entityManager.GetComponentData<DroneStationRequest>(requestEntity);
            var intent = _entityManager.GetComponentData<DroneAutomaticStationRequest>(requestEntity);
            Assert.AreEqual(station, request.Station);
            Assert.AreEqual(expected, intent.DemandTask);
            activatedDocked |= request.Operation == DroneStationOperation.Activate && request.Drone == docked;
            activatedStored |= request.Operation == DroneStationOperation.ActivateStored;
        }
        Assert.AreEqual(useDockedDrone, activatedDocked);
        Assert.AreEqual(useStoredDrone, activatedStored);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void AutomaticDemand_UsesRemainingTaskInEitherQueryOrder(bool reverse)
    {
        Entity station = Station(int2.zero);
        Entity idle = Worker(new float3(-3.5f, .5f, 0), 100);
        Storage(new int2(-2, 0), 2);
        Entity first = CreateImportDemand(Storage(new int2(3, 0)), reverse ? 2UL : 1UL);
        Entity second = CreateImportDemand(Storage(new int2(4, 0)), reverse ? 1UL : 2UL);
        foreach (Entity task in new[] { first, second })
            _entityManager.SetComponentData(task, new DroneTransportRequirement { Quantity = 1 });

        // 쿼리의 첫 작업과 실제 배정 우선순위가 일치하는 경우와 뒤집힌 경우를 비교한다.
        Entity owner = DroneSchedulingUtility.GetOrCreateCandidates(_entityManager);
        for (int tick = 0; tick < 10; tick++)
        {
            _preparation.Update();
            _decision.Update();
            if (_entityManager.GetBuffer<DroneTransportPlanDecisionElement>(owner, true).Length >= 2) break;
            _reservation.Update();
            _execution.Update();
            _apply.Update();
            _end.Update();
        }
        Assert.AreEqual(2, _entityManager.GetBuffer<DroneTransportPlanDecisionElement>(owner, true).Length);
        Entities.CreateStoredItem(station, ItemIndex.Drone);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationAutomationDecisionSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationLifecycleDecisionSystem>());
        using var requests = _entityManager.CreateEntityQuery(typeof(DroneAutomaticStationRequest), typeof(DroneStationRequest));
        Entity request = requests.GetSingletonEntity();
        Assert.AreEqual(first, _entityManager.GetComponentData<DroneAutomaticStationRequest>(request).DemandTask);

        _reservation.Update();
        Entity assigned = reverse ? second : first;
        Entity remaining = reverse ? first : second;
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneTransportProgress>(assigned).ReservedQuantity);
        Assert.IsTrue(_entityManager.GetComponentData<DroneStationDecision>(request).Approved);
        Assert.AreEqual(remaining, _entityManager.GetComponentData<DroneAutomaticStationRequest>(request).DemandTask);
        _execution.Update();
        _apply.Update();
        Assert.AreEqual(1, WorkerCount());
        _end.Update();
        Assert.AreEqual(assigned, _entityManager.GetComponentData<DroneTaskAssignment>(Assignment(idle)).Task);
        Assert.AreEqual(2, WorkerCount());
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, station));
        Assert.AreEqual(0, _entityManager.GetComponentData<DroneTransportProgress>(remaining).ReservedQuantity);
        Entity launched = _entityManager.GetComponentData<DroneStationResult>(request).Drone;
        Assert.AreEqual(Entity.Null, Assignment(launched));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void AutomaticDemand_OnlyTheApprovedTransitionConsumesDemand(bool busy)
    {
        Entity station = Station(int2.zero);
        Entities.CreateStoredItem(station, ItemIndex.Drone);
        Entity docked = Worker(new float3(.5f, .5f, 0), 90);
        _entityManager.AddComponentData(docked, new DroneDocked { Station = station, SlotIndex = 1 });
        _entityManager.GetBuffer<DockedDroneElement>(station).Add(new DockedDroneElement { Drone = docked, SlotIndex = 1 });
        Storage(new int2(-2, 0), 1);
        Entity task = CreateImportDemand(Storage(new int2(3, 0)), 1);
        _entityManager.SetComponentData(task, new DroneTransportRequirement { Quantity = 1 });
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationAutomationDecisionSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationLifecycleDecisionSystem>());
        if (busy)
        {
            var action = new DroneActionReadyRequest();
            action.Action.Worker = docked;
            _entityManager.AddComponentData(_entityManager.CreateEntity(), action);
        }

        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationActivationReservationSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationLifecycleReservationSystem>());
        using var requests = _entityManager.CreateEntityQuery(typeof(DroneAutomaticStationRequest), typeof(DroneStationRequest));
        using var records = requests.ToEntityArray(Allocator.Temp);
        Assert.AreEqual(2, records.Length);
        foreach (Entity request in records)
        {
            var decision = _entityManager.GetComponentData<DroneStationDecision>(request);
            bool stored = _entityManager.GetComponentData<DroneStationRequest>(request).Operation == DroneStationOperation.ActivateStored;
            Assert.AreEqual(stored == busy, decision.Approved);
            if (!decision.Approved) Assert.AreEqual(DroneStationRequestStatus.Busy, decision.Status);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void AutomaticDemand_DockedLoserUsesOnlyItsPreparedIdlePlan(bool full)
    {
        Entity station = Station(int2.zero, 1);
        if (full)
        {
            FillDroneStorage(station);
            Station(new int2(6, 0), 1, network: station);
        }
        for (int i = 0; i < 2; i++)
        {
            Entity worker = Worker(new float3(.5f, .5f, 0), 100);
            _entityManager.AddComponentData(worker, new DroneDocked { Station = station, SlotIndex = -1 });
            _entityManager.GetBuffer<DockedDroneElement>(station).Add(new DockedDroneElement { Drone = worker, SlotIndex = -1 });
        }
        Storage(new int2(-2, 0), 1);
        Entity task = CreateImportDemand(Storage(new int2(3, 0)), 1);
        _entityManager.SetComponentData(task, new DroneTransportRequirement { Quantity = 1 });

        TickWithoutCommit();
        using var query = _entityManager.CreateEntityQuery(typeof(DroneAutomaticStationRequest), typeof(DroneStationRequest));
        using var records = query.ToEntityArray(Allocator.Temp);
        int assignedDemand = 0, idle = 0;
        foreach (Entity entity in records)
        {
            var request = _entityManager.GetComponentData<DroneStationRequest>(entity);
            if (request.Drone == Entity.Null) continue;
            var decision = _entityManager.GetComponentData<DroneStationDecision>(entity);
            Assert.IsTrue(decision.Approved);
            if (decision.UseIdlePlan)
            {
                Assert.AreEqual(full ? DroneStationIdlePlanEnum.Divert : DroneStationIdlePlanEnum.Store, decision.IdlePlan);
                Assert.AreEqual(Entity.Null, _entityManager.GetComponentData<DroneAutomaticStationRequest>(entity).DemandTask);
                idle++;
            }
            else if (_entityManager.GetComponentData<DroneAutomaticStationRequest>(entity).DemandTask == task) assignedDemand++;
        }
        Assert.AreEqual(1, assignedDemand);
        Assert.AreEqual(1, idle);
        _end.Update();
        Assert.AreEqual(0, _entityManager.GetBuffer<DockedDroneElement>(station).Length);
        Assert.AreEqual(full ? 2 : 1, WorkerCount());
        Assert.AreEqual(full ? 50 : 1, InventoryTestUtility.Count(_entityManager, station));
    }

    [Test]
    public void AutomaticDemand_StockLossLeavesDemandForAnotherEvaluatedStationOnly()
    {
        Entity first = Station(int2.zero);
        Entity second = Station(new int2(5, 0), network: first);
        Entity empty = Station(new int2(8, 0), network: first);
        Entities.CreateStoredItem(first, ItemIndex.Drone);
        Entities.CreateStoredItem(second, ItemIndex.Drone);
        Storage(new int2(-2, 0), 1);
        Entity task = CreateImportDemand(Storage(new int2(3, 0)), 1);
        _entityManager.SetComponentData(task, new DroneTransportRequirement { Quantity = 1 });
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationAutomationDecisionSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationLifecycleDecisionSystem>());
        using var query = _entityManager.CreateEntityQuery(typeof(DroneAutomaticStationRequest), typeof(DroneStationRequest));
        using var records = query.ToEntityArray(Allocator.Temp);
        Assert.AreEqual(2, records.Length);
        Entity earlier = records[0], later = records[1];
        if (_entityManager.GetComponentData<DroneStationRequest>(earlier).Sequence >
            _entityManager.GetComponentData<DroneStationRequest>(later).Sequence)
            (earlier, later) = (later, earlier);
        var request = _entityManager.GetComponentData<DroneStationRequest>(earlier);
        var slots = _entityManager.GetBuffer<StorageSlotElement>(request.Station);
        slots[request.SourceSlotIndex] = default;
        Entities.CreateStoredItem(empty, ItemIndex.Drone);

        _reservation.Update();
        Assert.AreEqual(DroneStationRequestStatus.NoSpace, _entityManager.GetComponentData<DroneStationDecision>(earlier).Status);
        Assert.IsTrue(_entityManager.GetComponentData<DroneStationDecision>(later).Approved);
        _execution.Update();
        _apply.Update();
        _end.Update();
        Assert.AreEqual(1, WorkerCount());
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, empty));
        Assert.AreEqual(0, StoredDroneCount(first, second));
        Assert.IsFalse(_entityManager.HasBuffer<DroneStationActivationOption>(later));
    }

    [Test]
    public void AutomaticDemand_BothDroneTypesUseStorageQueryOrderWithPartlyOverlappingSources()
    {
        Entity station = Station(int2.zero, bounds: new DroneStationActivityBounds
        {
            MinX = -6, MaxX = 4, MinY = -2, MaxY = 2
        });
        Entities.CreateStoredItem(station, ItemIndex.Drone);
        Entity docked = Worker(new float3(0.5f, 0.5f, 0), 90);
        _entityManager.AddComponentData(docked, new DroneDocked { Station = station, SlotIndex = 1 });
        _entityManager.GetBuffer<DockedDroneElement>(station).Add(new DockedDroneElement { Drone = docked, SlotIndex = 1 });

        Storage(new int2(-10, 0), quantity: 3);
        Entity firstSource = Storage(new int2(-7, 0), quantity: 1);
        _entityManager.SetComponentData(firstSource, new BuildingFootprint(new int2(2, 1)));
        Entity secondSource = Storage(new int2(-9, 0), quantity: 3);
        _entityManager.SetComponentData(secondSource, new BuildingFootprint(new int2(4, 1)));
        Entity task = CreateImportDemand(Storage(new int2(3, 0)), 1);
        _entityManager.SetComponentData(task, new DroneTransportRequirement { Quantity = 2 });

        using var storageQuery = _entityManager.CreateEntityQuery(typeof(BuildingIdentity), typeof(Storage),
            typeof(StorageSlotElement), typeof(GridPosition));
        using var storages = storageQuery.ToEntityArray(Allocator.Temp);
        var queryOrder = storages.ToArray();
        Assert.Less(Array.IndexOf(queryOrder, firstSource), Array.IndexOf(queryOrder, secondSource));

        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationAutomationDecisionSystem>());

        using var requests = _entityManager.CreateEntityQuery(typeof(DroneAutomaticStationRequest), typeof(DroneStationRequest));
        using var emitted = requests.ToEntityArray(Allocator.Temp);
        Assert.AreEqual(2, emitted.Length);
        bool activatedDocked = false;
        bool activatedStored = false;
        foreach (Entity entity in emitted)
        {
            var request = _entityManager.GetComponentData<DroneStationRequest>(entity);
            var intent = _entityManager.GetComponentData<DroneAutomaticStationRequest>(entity);
            Assert.AreEqual(task, intent.DemandTask);
            Assert.AreEqual(1, intent.Quantity);
            activatedDocked |= request.Operation == DroneStationOperation.Activate && request.Drone == docked;
            activatedStored |= request.Operation == DroneStationOperation.ActivateStored;
        }
        Assert.IsTrue(activatedDocked);
        Assert.IsTrue(activatedStored);
    }

    [TestCase(DroneRouteDecisionKindEnum.Create, true, true)]
    [TestCase(DroneRouteDecisionKindEnum.Create, false, true)]
    [TestCase(DroneRouteDecisionKindEnum.Create, true, false)]
    [TestCase(DroneRouteDecisionKindEnum.Retain, true, true)]
    [TestCase(DroneRouteDecisionKindEnum.Remove, false, true)]
    public void AutomaticDemand_BothDroneTypesWaitOnlyForMatchingCreateEndpoints(DroneRouteDecisionKindEnum kind,
        bool matchSource, bool endpointMatches)
    {
        Entity station = Station(int2.zero);
        Entities.CreateStoredItem(station, ItemIndex.Drone);
        Entity docked = Worker(new float3(0.5f, 0.5f, 0), 90);
        _entityManager.AddComponentData(docked, new DroneDocked { Station = station, SlotIndex = 1 });
        _entityManager.GetBuffer<DockedDroneElement>(station).Add(new DockedDroneElement { Drone = docked, SlotIndex = 1 });
        Entity evaluatingWorker = Worker(new float3(10, 0, 0), 90);
        Entity source = Storage(new int2(-2, 0), quantity: 6);
        Entity target = Storage(new int2(3, 0));
        Entity unrelated = Storage(new int2(5, 0));
        Entity task = CreateImportDemand(target, 1);
        Entity endpoint = endpointMatches ? target : unrelated;
        var routeRequest = new DroneRouteEvaluationRequest
        {
            Worker = evaluatingWorker,
            WorkerObservationRevision = _entityManager.GetComponentData<DroneWorkerObservation>(evaluatingWorker).Revision,
            Source = matchSource ? endpoint : source,
            Destination = matchSource ? unrelated : endpoint
        };
        var route = new DroneRouteDecisionElement { Kind = kind, Request = routeRequest };
        if (kind == DroneRouteDecisionKindEnum.Retain)
        {
            route.ExistingRequest = _entityManager.CreateEntity(typeof(DroneRouteEvaluationRequest), typeof(DroneRouteEvaluationResult));
            _entityManager.SetComponentData(route.ExistingRequest, routeRequest);
        }
        Entity candidates = DroneSchedulingUtility.GetOrCreateCandidates(_entityManager);
        _entityManager.GetBuffer<DroneRouteDecisionElement>(candidates).Add(route);

        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationAutomationDecisionSystem>());

        using var requests = _entityManager.CreateEntityQuery(typeof(DroneAutomaticStationRequest), typeof(DroneStationRequest));
        using var emitted = requests.ToEntityArray(Allocator.Temp);
        bool activatedDocked = false;
        bool activatedStored = false;
        foreach (Entity entity in emitted)
        {
            var request = _entityManager.GetComponentData<DroneStationRequest>(entity);
            var intent = _entityManager.GetComponentData<DroneAutomaticStationRequest>(entity);
            if (intent.DemandTask == task)
            {
                activatedDocked |= request.Operation == DroneStationOperation.Activate && request.Drone == docked;
                activatedStored |= request.Operation == DroneStationOperation.ActivateStored;
            }
        }
        bool canActivate = kind != DroneRouteDecisionKindEnum.Create || !endpointMatches;
        Assert.AreEqual(canActivate, activatedDocked);
        Assert.AreEqual(canActivate, activatedStored);
    }

    [Test]
    public void AutomaticRecoveryDemand_UsesItemSpecificSpaceAndRefreshesOnTheNextDecision()
    {
        Entity station = Station(int2.zero);
        Entities.CreateStoredItem(station, ItemIndex.Drone);
        var ironOnly = new StorageFilter(StorageFilterMode.Whitelist);
        ironOnly.Mask.Set((int)ItemIndex.Iron, true);
        Entity receiver = Entities.CreateStorage(new int2(3, 0), new int2(1, 1), filter: ironOnly);
        Entity copper = CreateRecoveryDemand(new int2(4, 0), ItemIndex.Copper, 1);
        Entity iron = CreateRecoveryDemand(new int2(5, 0), ItemIndex.Iron, 2);
        var automation = _world.GetOrCreateSystem<DroneStationAutomationDecisionSystem>();
        using var requests = _entityManager.CreateEntityQuery(typeof(DroneAutomaticStationRequest), typeof(DroneStationRequest));

        Simulation.UpdateAndComplete(automation);
        Entity firstRequest = requests.GetSingletonEntity();
        Assert.AreEqual(iron, _entityManager.GetComponentData<DroneAutomaticStationRequest>(firstRequest).DemandTask);
        _entityManager.DestroyEntity(firstRequest);

        var copperOnly = new StorageFilter(StorageFilterMode.Whitelist);
        copperOnly.Mask.Set((int)ItemIndex.Copper, true);
        _entityManager.SetComponentData(receiver, copperOnly);
        Simulation.UpdateAndComplete(automation);
        Assert.AreEqual(copper, requests.GetSingleton<DroneAutomaticStationRequest>().DemandTask);
    }

    private Entity CreateRecoveryDemand(int2 position, ItemIndex itemType, ulong sequence)
    {
        Entity item = _entityManager.CreateEntity(typeof(ItemIdentity), typeof(GridPosition));
        _entityManager.SetComponentData(item, new ItemIdentity(itemType));
        _entityManager.SetComponentData(item, new GridPosition(position));
        Entity task = _entityManager.CreateEntity(typeof(DroneLogisticsTask));
        _entityManager.SetComponentData(task, new DroneLogisticsTask
        {
            Kind = DroneLogisticsTaskKindEnum.WorldItemRecovery,
            State = DroneLogisticsTaskStateEnum.Open,
            Target = item,
            ItemType = itemType,
            CreationSequence = sequence,
            RecoveryReason = DroneRecoveryReasonEnum.BuildingDemolition
        });
        return task;
    }

    private Entity CreateImportDemand(Entity target, ulong sequence)
    {
        Entity task = _entityManager.CreateEntity(typeof(DroneLogisticsTask), typeof(DroneTransportRequirement),
            typeof(DroneTransportProgress));
        _entityManager.SetComponentData(task, new DroneLogisticsTask
        {
            Kind = DroneLogisticsTaskKindEnum.StorageImport,
            State = DroneLogisticsTaskStateEnum.Open,
            Target = target,
            ItemType = ItemIndex.Iron,
            CreationSequence = sequence
        });
        _entityManager.SetComponentData(task, new DroneTransportRequirement { Quantity = 6 });
        return task;
    }

    [TestCase(true)]
    [TestCase(false)]
    public void StoredDroneDemand_UnavailableEndpointPreservesInventory_UntilCapacityRecovers(bool sourceEmpty)
    {
        Entity station = Station(int2.zero, 2);
        Entities.CreateStoredItem(station, ItemIndex.Drone);
        Entities.CreateStoredItem(station, ItemIndex.Drone);
        Entity source = Storage(new int2(3, 0), sourceEmpty ? 0 : 3);
        // 격리 fixture의 Iron MaxStack은 100이다. 한 슬롯을 정확히 채워 공간 0을 만든다.
        Entity destination = Storage(new int2(7, 0), sourceEmpty ? 0 : 100);
        Entity createRequest = DroneTaskRequestUtility.SubmitCreate(_entityManager,
            DroneLogisticsTaskKindEnum.StorageImport, destination, ItemIndex.Iron, 3);
        Until(() => _entityManager.HasComponent<DroneTaskRequestResult>(createRequest));
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, createRequest, out var createResult));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, createResult.Status);
        Entity task = createResult.Task;

        for (int tick = 0; tick < 4; tick++)
        {
            Tick();
            Assert.AreEqual(0, WorkerCount());
            Assert.AreEqual(2, StoredDroneCount(station, Entity.Null));
            Assert.Greater(InventoryTestUtility.Count(_entityManager, station), 0);
            Assert.Greater(InventoryTestUtility.Count(_entityManager, station), 0);
            Assert.AreEqual(sourceEmpty ? 0 : 3, InventoryTestUtility.Count(_entityManager, source));
            Assert.AreEqual(sourceEmpty ? 0 : 100, InventoryTestUtility.Count(_entityManager, destination));
            Assert.AreEqual(3, _entityManager.GetComponentData<DroneTransportRequirement>(task).Quantity);
            var waitingProgress = _entityManager.GetComponentData<DroneTransportProgress>(task);
            Assert.AreEqual(0, waitingProgress.DeliveredQuantity);
            Assert.AreEqual(0, waitingProgress.ReservedQuantity);
        }

        Entity overflowStorage = Entity.Null;
        if (sourceEmpty)
        {
            for (int itemIndex = 0; itemIndex < 3; itemIndex++)
            {
                Entities.CreateStoredItem(source, ItemIndex.Iron);
            }
        }
        else
        {
            // 틱 사이의 실제 소유권 인계로 아이템 세 개 분량을 비운다. 목적망 밖 보관처는 새 공급 후보가 아니다.
            overflowStorage = Storage(new int2(200, 0));
            InventoryTestUtility.Take(_entityManager, destination, 0, 3);
            InventoryTestUtility.Add(_entityManager, overflowStorage, ItemIndex.Iron, quantity: 3);
        }

        Until(() => WorkerCount() == 1);
        Entity activated = OnlyWorker();
        Assert.AreEqual(Entity.Null, Assignment(activated));
        Assert.IsFalse(_entityManager.HasComponent<ItemIdentity>(activated));
        Assert.IsFalse(_entityManager.GetComponentData<DroneWorkerObservation>(activated).CanAcceptTask);
        Assert.AreEqual(1, StoredDroneCount(station, Entity.Null));
        Until(() => Assignment(activated) != Entity.Null);
        Entity assignment = Assignment(activated);
        Assert.AreEqual(task, _entityManager.GetComponentData<DroneTransportReservation>(assignment).Task);
        Assert.AreEqual(3, _entityManager.GetComponentData<DroneTransportReservation>(assignment).RemainingQuantity);

        // 0 deltaTime으로 출고/배정만 검증하고 픽업/납품 성공량을 가정하지 않는다.
        for (int tick = 0; tick < 3; tick++)
        {
            Tick();
            Assert.AreEqual(1, WorkerCount());
            Assert.AreEqual(1, StoredDroneCount(station, Entity.Null));
            Assert.AreEqual(assignment, Assignment(activated));
            Assert.AreEqual(3, InventoryTestUtility.Count(_entityManager, source));
            Assert.AreEqual(sourceEmpty ? 0 : 97, InventoryTestUtility.Count(_entityManager, destination));
            var activeProgress = _entityManager.GetComponentData<DroneTransportProgress>(task);
            Assert.AreEqual(0, activeProgress.DeliveredQuantity);
            Assert.AreEqual(3, activeProgress.ReservedQuantity);
        }

        if (!sourceEmpty)
        {
            Assert.AreEqual(3, InventoryTestUtility.Count(_entityManager, overflowStorage));
            Assert.AreEqual(3, InventoryTestUtility.Count(_entityManager, overflowStorage));
        }
    }

    private Entity Station(int2 position, int slots = 2, Entity network = default,
        ulong stamp = 1, DroneStationActivityBounds? bounds = null)
    {
        Entity station = Entities.CreateStorage(position, new int2(1, 1), slotCount: slots);
        _entityManager.RemoveComponent<Direction>(station);
        TestEntityFactory.SetBuildingIdentity(_entityManager, station, TestBuildingIds.DroneStation);
        _entityManager.AddComponent<DroneStation>(station);
        _entityManager.AddComponentData(station, new DroneStationStorage { DedicatedSlotCount = slots });
        _entityManager.AddBuffer<DockedDroneElement>(station);
        _entityManager.AddComponentData(station, new PlacementStamp(stamp, 0));
        _entityManager.AddComponentData(station, new DroneStationNetworkDecision
        {
            RepresentativeStation = network == Entity.Null ? station : network,
            ActivityBounds = bounds ?? new DroneStationActivityBounds { MinX = -100, MinY = -100, MaxX = 100, MaxY = 100 }
        });
        return station;
    }

    private Entity Storage(int2 position, int quantity = 0)
    {
        Entity storage = Entities.CreateStorage(position, new int2(1, 1), slotCount: 1);
        _entityManager.RemoveComponent<Direction>(storage);
        for (int i = 0; i < quantity; i++) Entities.CreateStoredItem(storage, ItemIndex.Iron);
        return storage;
    }

    private Entity Worker(float3 position, float charge)
    {
        Entity worker = _entityManager.CreateEntity(typeof(LocalTransform), typeof(LocalToWorld), typeof(DroneBatteryState));
        _entityManager.SetComponentData(worker, LocalTransform.FromPosition(position));
        _entityManager.SetComponentData(worker, new DroneBatteryState { CurrentCharge = charge });
        var ecb = _end.CreateCommandBuffer();
        Assert.IsTrue(DroneSpawnUtility.TryInitializeWorkerRole(_entityManager, ref ecb, worker, position, 100, out string error), error);
        _end.Update();
        return worker;
    }

    private Entity Assignment(Entity worker) => _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;

    private void FillDroneStorage(Entity station)
    {
        var slots = _entityManager.GetBuffer<StorageSlotElement>(station);
        slots[0] = new StorageSlotElement(ItemIndex.Drone, 50);
    }
    private float3 Position(Entity worker) => _entityManager.GetComponentData<LocalTransform>(worker).Position;
    private float Charge(Entity worker) => _entityManager.GetComponentData<DroneBatteryState>(worker).CurrentCharge;

    private string DescribeMovement(Entity worker)
    {
        var decision = _entityManager.GetComponentData<DroneMovementDecision>(worker);
        var movement = _entityManager.GetComponentData<DroneMovementState>(worker);
        var activity = _entityManager.GetComponentData<DroneActivityState>(worker);
        string dock = _entityManager.HasComponent<DroneDocked>(worker)
            ? _entityManager.GetComponentData<DroneDocked>(worker).Station.ToString() : "none";
        return $"Decision={decision.Purpose}, Station={decision.Station}, Ready={decision.Ready}; " +
            $"ChargingStation={movement.ChargingStation}, ReturnStation={movement.ReturnStation}, " +
            $"IsNormalReturn={movement.IsNormalReturn}, Activity={activity.Activity}, Dock={dock}";
    }

    private Entity OnlyWorker()
    {
        using var query = _entityManager.CreateEntityQuery(typeof(DroneWorker));
        return query.GetSingletonEntity();
    }

    private int WorkerCount()
    {
        using var query = _entityManager.CreateEntityQuery(typeof(DroneWorker));
        return query.CalculateEntityCount();
    }

    private Entity ActiveOf(params Entity[] drones)
    {
        foreach (Entity drone in drones)
            if (drone != Entity.Null && _entityManager.HasComponent<DroneWorker>(drone)) return drone;
        Assert.Fail("Expected an activated original drone Entity.");
        return Entity.Null;
    }


    private int StoredDroneCount(Entity first, Entity second)
    {
        return InventoryTestUtility.Count(_entityManager, first) +
            (second == Entity.Null ? 0 : InventoryTestUtility.Count(_entityManager, second));
    }

    private void Until(Func<bool> condition, float dt = 0f)
    {
        for (int i = 0; i < 20 && !condition(); i++) Tick(dt);
        Assert.IsTrue(condition(), "The actual simulation pipeline did not reach the expected state.");
    }

    private void Tick(float dt = 0f)
    {
        TickWithoutCommit(dt);
        _end.Update();
    }

    private void TickWithoutCommit(float dt = 0f)
    {
        _time += dt;
        Simulation.SetDeltaTime(dt, _time);
        _preparation.Update();
        _decision.Update();
        _reservation.Update();
        _execution.Update();
        _apply.Update();
    }
    private void SetCargoOrigin(Entity worker, DroneCargoOriginEnum origin)
    {
        var cargo = _entityManager.GetComponentData<DroneCargoState>(worker);
        cargo.Origin = origin;
        _entityManager.SetComponentData(worker, cargo);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DockedRetargetingCargoUsesSafeDropWhenNoReceiverRemains(bool depleted)
    {
        var bounds = new DroneStationActivityBounds { MinX = -100, MinY = -100, MaxX = 250, MaxY = 100 };
        Entity station = Station(new int2(60, 0), bounds: bounds);
        Station(new int2(120, 0), network: station, stamp: 2, bounds: bounds);
        Entity stock = Storage(int2.zero, 3);
        Entity destination = Storage(new int2(180, 0));
        Entity worker = Worker(new float3(.5f, .5f, 0), 100f);
        DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport,
            destination, ItemIndex.Iron, 3);
        Until(() => Assignment(worker) != Entity.Null);
        Until(() => _entityManager.HasComponent<DroneDocked>(worker), 100f);
        Entity assignment = Assignment(worker);
        Assert.AreEqual(3, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        Assert.AreEqual(40f, Charge(worker), 0.0001f);
        _entityManager.AddComponent<Disabled>(stock);
        _entityManager.AddComponent<Disabled>(destination);
        Tick();
        if (depleted)
        {
            var battery = _entityManager.GetComponentData<DroneBatteryState>(worker);
            battery.CurrentCharge = 0;
            _entityManager.SetComponentData(worker, battery);
            for (int i = 0; i < 4; i++) Tick(1f);
            Assert.IsTrue(_entityManager.HasComponent<DroneDocked>(worker));
            Assert.AreEqual(3, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
            Assert.AreEqual(DroneTaskAssignmentStateEnum.Retargeting,
                _entityManager.GetComponentData<DroneTaskAssignment>(assignment).State);
            return;
        }
        Until(() => !_entityManager.HasComponent<DroneDocked>(worker), 1f);
        Assert.AreEqual(3, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Retargeting,
            _entityManager.GetComponentData<DroneTaskAssignment>(assignment).State);
        Until(() => _entityManager.GetComponentData<DroneCargoState>(worker).Quantity == 0, 1f);
        using var dropped = _entityManager.CreateEntityQuery(typeof(DroneRecoveryPending), typeof(ItemIdentity), typeof(GridPosition));
        Assert.AreEqual(3, dropped.CalculateEntityCount());
        using var positions = dropped.ToComponentDataArray<GridPosition>(Unity.Collections.Allocator.Temp);
        foreach (var position in positions) Assert.AreEqual(new int2(60, 0), position.Value);
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void DockedRetargeting_SelectsReceiverWithDepartingFirstLeg(bool includeCloserReceiver, bool keepGeneralSlotFull)
    {
        var bounds = new DroneStationActivityBounds { MinX = -100, MinY = -100, MaxX = 250, MaxY = 250 };
        int dedicatedSlots = keepGeneralSlotFull ? 2 : 1;
        Entity dock = Station(new int2(60, 0), slots: 1 + dedicatedSlots, bounds: bounds);
        _entityManager.SetComponentData(dock, new DroneStationStorage { DedicatedSlotCount = dedicatedSlots });
        if (keepGeneralSlotFull)
        {
            InventoryTestUtility.Add(_entityManager, dock, ItemIndex.Stone);
        }
        Entity parked = Worker(new float3(60.5f, 0.5f, 0f), 0f);
        _entityManager.AddComponentData(parked, new DroneDocked { Station = dock, SlotIndex = dedicatedSlots });
        _entityManager.GetBuffer<DockedDroneElement>(dock).Add(new DockedDroneElement { Drone = parked, SlotIndex = dedicatedSlots });

        Entity originalCharger = Station(new int2(120, 0), network: dock, stamp: 2, bounds: bounds);
        Entity source = Storage(int2.zero, 3);
        Entity originalReceiver = Storage(new int2(180, 0));
        Entity worker = Worker(new float3(0.5f, 0.5f, 0f), 100f);
        DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport,
            originalReceiver, ItemIndex.Iron, 3);
        Until(() => Assignment(worker) != Entity.Null);
        Until(() => _entityManager.HasComponent<DroneDocked>(worker), 100f);
        var docked = _entityManager.GetComponentData<DroneDocked>(worker);
        Assert.AreEqual(dock, docked.Station);
        Assert.AreEqual(-1, docked.SlotIndex);
        Assert.AreEqual(40f, Charge(worker));
        Assert.AreEqual(3, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        Entity assignment = Assignment(worker);

        _entityManager.AddComponent<Disabled>(source);
        _entityManager.AddComponent<Disabled>(originalReceiver);
        _entityManager.AddComponent<Disabled>(originalCharger);
        var occupants = _entityManager.GetBuffer<DockedDroneElement>(dock);
        for (int i = occupants.Length - 1; i >= 0; i--)
        {
            if (occupants[i].Drone == parked)
            {
                occupants.RemoveAt(i);
                break;
            }
        }
        _entityManager.DestroyEntity(parked);

        // 일반 공간이 비어 있으면 현재 정거장에 화물을 납품할 수 있다. 정박은 보관 칸을 막지 않는다.
        if (!keepGeneralSlotFull)
        {
            Until(() => InventoryTestUtility.Count(_entityManager, dock, ItemIndex.Iron) == 3, 1f);
            Assert.AreEqual(0, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
            Assert.AreEqual(40f, Charge(worker));
            return;
        }
        Entity nextCharger = Station(new int2(60, 30), network: dock, stamp: 3, bounds: bounds);
        _entityManager.SetComponentData(nextCharger, new DroneStationStorage { DedicatedSlotCount = 1 });
        InventoryTestUtility.Add(_entityManager, nextCharger, ItemIndex.Stone);
        if (includeCloserReceiver)
        {
            Storage(new int2(60, 60));
            // 이 후보의 첫 구간은 현재 정거장 충전이다. 대안이 없으면 화물과 정박을 보존한다.
            for (int tick = 0; tick < 8; tick++)
            {
                Tick(1f);
            }
            Assert.IsTrue(_entityManager.HasComponent<DroneDocked>(worker));
            Assert.AreEqual(3, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        }
        Entity fartherReceiver = Storage(new int2(60, 120));
        Until(() => !_entityManager.HasComponent<DroneDocked>(worker), 1f);

        // 이번 후보는 정박 해제에만 사용한다. 실제 배정은 EndSimulation 이후 다음 판단에서 결정한다.
        Entity owner = DroneSchedulingUtility.GetOrCreateCandidates(_entityManager);
        var candidates = _entityManager.GetBuffer<DroneTaskCandidateDecisionElement>(owner, true);
        int matchingCandidates = 0;
        foreach (var candidate in candidates)
        {
            if (candidate.Worker != worker)
            {
                continue;
            }
            Assert.AreEqual(fartherReceiver, candidate.Destination);
            Assert.AreEqual(DroneActionKindEnum.StoreCargo, candidate.NextAction);
            matchingCandidates++;
        }
        Assert.AreEqual(1, matchingCandidates);
        Assert.AreEqual(assignment, Assignment(worker));
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Retargeting,
            _entityManager.GetComponentData<DroneTaskAssignment>(assignment).State);
        Assert.AreEqual(3, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        if (keepGeneralSlotFull)
        {
            // 출고 후에도 원래 정거장에 수납할 수 없으면 실제로 다음 충전소까지 이동해야 한다.
            Until(() => _entityManager.HasComponent<DroneDocked>(worker), 10f);
            Assert.AreEqual(nextCharger, _entityManager.GetComponentData<DroneDocked>(worker).Station);
            Assert.AreEqual(10f, Charge(worker), 0.0001f);
            Assert.AreEqual(3, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
            Assert.AreEqual(fartherReceiver, _entityManager.GetComponentData<DroneTaskAssignment>(assignment).Destination);
            // B에만 전력 배정을 공급하고 실제 충전 Execution과 후속 출고·납품을 진행한다.
            _entityManager.AddBuffer<DroneChargingPreparationElement>(nextCharger);
            _entityManager.AddComponentData(nextCharger, new PowerSupplyResult { SupplyRatio = 1f, AllocatedEnergy = 100f });
            using var charging = _entityManager.CreateEntityQuery(typeof(DroneChargingConfig));
            _entityManager.SetComponentData(charging.GetSingletonEntity(), new DroneChargingConfig { ChargePerSecond = 1000f, PowerPerDrone = 1f });
            _preparation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneChargingPreparationSystem>());
            _execution.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneChargingExecutionSystem>());
            _preparation.SortSystems();
            _execution.SortSystems();
            Until(() => InventoryTestUtility.Count(_entityManager, fartherReceiver, ItemIndex.Iron) == 3, 100f);
            Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, dock, ItemIndex.Iron));
        }
        else
        {
            Until(() => _entityManager.GetComponentData<DroneCargoState>(worker).Quantity == 0, 1f);
            Assert.AreEqual(3, InventoryTestUtility.Count(_entityManager, dock, ItemIndex.Iron));
            Assert.AreEqual(40f, Charge(worker));
        }
    }

    [TestCase(90f, 2)]
    [TestCase(0.1f, 1)]
    public void SameOriginDockedWorkers_DispatchUsesEachBatteryAndIndependentDemand(float secondCharge, int expectedActive)
    {
        var bounds = new DroneStationActivityBounds { MinX = -100, MinY = -100, MaxX = 100, MaxY = 100 };
        var station = Station(int2.zero, 2, bounds: bounds);
        var workers = new Entity[2];
        for (int i = 0; i < 2; ++i)
        {
            workers[i] = Worker(new float3(.5f, .5f, 0f), i == 0 ? 90f : secondCharge);
            _entityManager.AddComponentData(workers[i], new DroneDocked { Station = station, SlotIndex = i });
            _entityManager.GetBuffer<DockedDroneElement>(station).Add(new DockedDroneElement { Drone = workers[i], SlotIndex = i });
        }
        Storage( new int2(-2, 0), 6);
        for (int i = 0; i < 2; ++i)
        {
            var receiver = Storage(new int2(2 + i, 0), 0);
            var task = CreateImportDemand( receiver, (ulong)(1 + i));
            var demand = _entityManager.GetComponentData<DroneTransportRequirement>(task);
            demand.Quantity = 1;
            _entityManager.SetComponentData(task, demand);
        }
        Tick();
        int active = (_entityManager.HasComponent<DroneDocked>(workers[0]) ? 0 : 1) + (_entityManager.HasComponent<DroneDocked>(workers[1]) ? 0 : 1);
        Assert.AreEqual(expectedActive, active);
        Assert.IsFalse(_entityManager.HasComponent<DroneDocked>(workers[0]));
    }

}
