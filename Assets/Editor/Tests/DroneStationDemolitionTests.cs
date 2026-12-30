using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>실제 소유 단계로 전원분 공간 확보와 같은 드론의 이동/충전/수납, 마지막 철거 확인을 검증한다.</summary>
public partial class DroneStationDemolitionTests : EcsWorldTestFixture
{
    private SystemHandle _command, _building;
    private EndCommandEntityCommandBufferSystem _endCommand;
    private EndBuildingEntityCommandBufferSystem _endBuilding;
    private EndSimulationEntityCommandBufferSystem _end;
    private SimulationPreparationGroup _preparation;
    private DroneDecisionGroup _decision;
    private DroneReservationGroup _reservation;
    private DroneExecutionGroup _execution;
    private DroneStateApplyGroup _apply;
    private double _time;

    public override void SetUp()
    {
        base.SetUp();
        Entities.PrepareSimulationConfiguration();
        CreateGameplayPrefabDatabases();
        TestPrefabDatabaseFactory.CreateDrones(_entityManager);
        Assert.IsTrue(DroneConfigInitializationSystem.Initialize(_entityManager));
        using (var charging = _entityManager.CreateEntityQuery(typeof(DroneChargingConfig)))
            _entityManager.SetComponentData(charging.GetSingletonEntity(), new DroneChargingConfig { ChargePerSecond = 2000f, PowerPerDrone = 1f });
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
        _preparation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneChargingPreparationSystem>());
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneFlightDecisionSystem>());
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskDecisionSystem>());
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationRelocationDecisionSystem>());
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneActionRequestDecisionSystem>());
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneItemTransferDecisionSystem>());
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationAutomationDecisionSystem>());
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationLifecycleDecisionSystem>());
        _reservation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationRelocationReservationSystem>());
        _reservation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskReservationSystem>());
        _reservation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationActivationReservationSystem>());
        _reservation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneReturnReservationSystem>());
        _reservation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationLifecycleReservationSystem>());
        _execution.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneItemTransferExecutionSystem>());
        _execution.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskExecutionSystem>());
        _execution.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneMovementExecutionSystem>());
        _execution.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationRelocationExecutionSystem>());
        _execution.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneChargingExecutionSystem>());
        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskLifecycleApplySystem>());
        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneMovementApplySystem>());
        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskAssignmentPublishSystem>());
        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationLifecycleApplySystem>());
        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationRelocationApplySystem>());
        _preparation.SortSystems();
        _decision.SortSystems();
        _reservation.SortSystems();
        _execution.SortSystems();
        _apply.SortSystems();
    }

    [Test]
    public void StationRelocationAt144HzPaysForRecordedDistanceAndArrivesOnTickNine()
    {
        const float deltaTime = 1f / 144f;
        Entity source = Station(new int2(262100, 0), 1);
        Entity task = Demolish(source);
        Entity destination = Station(new int2(262144, 0), 1);
        var start = new float3(262144.25f, 0.5f, 0f);
        var target = new float3(262144.5f, 0.5f, 0f);
        Entity drone = Worker(start, 100f);
        var preparation = _entityManager.GetComponentData<PreparingStationDemolition>(source);
        preparation.Started = true;
        preparation.TotalCount = 1;
        _entityManager.SetComponentData(source, preparation);
        RegisterDeparted(task, source, destination, drone);
        _entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).Add(new DroneStationReservedSlotElement
        {
            Task = task, MemberIndex = 0, SlotIndex = 0
        });

        float3 previous = start;
        float previousCharge = 100f;
        for (int tick = 1; tick <= 9; tick++)
        {
            Tick(deltaTime);
            var decision = _entityManager.GetComponentData<DroneMovementDecision>(drone);
            Assert.AreEqual(DroneFlightPurposeEnum.StationRelocation, decision.Purpose);
            Assert.AreEqual(target.xy, decision.Target);
            Assert.AreEqual(destination, Member(task).Destination);
            float3 position = _entityManager.GetComponentData<LocalTransform>(drone).Position;
            float charge = _entityManager.GetComponentData<DroneBatteryState>(drone).CurrentCharge;
            Assert.GreaterOrEqual(position.x, previous.x);
            Assert.LessOrEqual(math.distance(start, position), tick * (double)deltaTime * 4d);
            Assert.AreEqual(previousCharge - math.distance(previous, position), charge);
            Assert.AreEqual(tick == 9, math.all(position == target));
            Assert.AreEqual(tick == 9 ? destination : Entity.Null,
                _entityManager.GetComponentData<DroneMovementState>(drone).ChargingStation);
            previous = position;
            previousCharge = charge;
        }
    }

    [Test]
    public void MixedReservations_CheckOwnerSlotCapacityAndWorkerTotals()
    {
        SetDroneMaximumStack(2);
        Entity source = Station(int2.zero, 1);
        Entity destination = Station(new int2(10, 0), 3);
        AddStationDrone(source);
        Entity root = Demolish(source);
        Tick();
        Entity worker = Worker(new float3(1, 0, 0), 80f);
        var link = _entityManager.CreateEntity(typeof(DroneTaskAssignment), typeof(DroneTransportReservation));
        _entityManager.SetComponentData(link, new DroneTransportReservation { Task = root, RemainingQuantity = 5 });
        _entityManager.SetComponentData(worker, new DroneWorkerAssignment { Assignment = link });
        _entityManager.SetComponentData(link, new DroneTaskAssignment
        {
            Worker = worker, Task = root, Destination = destination, ItemType = ItemIndex.Iron, AssignedQuantity = 5,
            State = DroneTaskAssignmentStateEnum.MovingToDestination
        });
        using var registry = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        var items = _entityManager.GetBuffer<ItemConfigElement>(registry.GetSingletonEntity(), true);
        var rows = _entityManager.GetBuffer<DroneStationReservedSlotElement>(destination);
        var slots = _entityManager.GetBuffer<StorageSlotElement>(destination);
        bool Valid() => DroneDemolitionStorageUtility.HasValidReservations(_entityManager, destination, items);
        Assert.IsTrue(Valid());
        Assert.AreEqual(1, rows.Length);
        var relocation = rows[0];
        rows.Add(relocation);
        Assert.IsFalse(Valid());
        rows.RemoveAt(1);
        var mismatch = relocation;
        mismatch.MemberIndex++;
        rows[0] = mismatch;
        Assert.IsFalse(Valid());
        rows[0] = relocation;
        slots[2] = new StorageSlotElement(ItemIndex.Drone, 2);
        Assert.IsFalse(Valid());
        slots[2] = default;

        var cargo = new DroneStationReservedSlotElement
        {
            Task = root, TransportWorker = worker, ItemType = ItemIndex.Iron, MemberIndex = -1, SlotIndex = 0, Quantity = 3
        };
        rows.Add(cargo);
        Assert.IsTrue(Valid());
        cargo.Quantity = 2;
        rows.Add(cargo);
        Assert.IsFalse(Valid(), "한 수행자의 같은 슬롯 중복 예약");
        cargo.SlotIndex = 1;
        rows[2] = cargo;
        Assert.IsTrue(Valid());
        slots[1] = new StorageSlotElement(ItemIndex.Iron, ItemRegistry.GetMaxStack(items, ItemIndex.Iron) - 1);
        Assert.IsFalse(Valid());
        slots[1] = default;
        cargo.Quantity = int.MaxValue;
        rows[2] = cargo;
        Assert.IsFalse(Valid());
        cargo.Quantity = 1;
        rows[2] = cargo;
        Assert.IsTrue(Valid(), "부분 납품 후 배정 수량보다 적은 잔여 예약");
        _entityManager.SetComponentData(link, new DroneTransportReservation { Task = root, RemainingQuantity = 3 });
        Assert.IsFalse(Valid(), "부분 납품 뒤 운송 잔량을 초과한 슬롯 예약");
        _entityManager.SetComponentData(link, new DroneTransportReservation { Task = root, RemainingQuantity = 4 });
        Assert.IsTrue(Valid());
        var assignment = _entityManager.GetComponentData<DroneTaskAssignment>(link);
        assignment.ItemType = ItemIndex.Drone;
        _entityManager.SetComponentData(link, assignment);
        rows.RemoveAt(1);
        cargo.ItemType = ItemIndex.Drone;
        rows[1] = cargo;
        Assert.IsFalse(Valid(), "정거장 일반 슬롯에 드론 품목 운송 예약");
        rows.RemoveAt(1);
        Assert.IsTrue(Valid());
        var members = _entityManager.GetBuffer<DroneStationRelocationMemberElement>(root);
        var member = members[0];
        member.Finished = true;
        members[0] = member;
        Assert.IsFalse(Valid());
    }

    [Test]
    public void StoredDrones_ShareOccupiedDestinationSlot_AndDemolishOnlyAfterStorage()
    {
        SetDroneMaximumStack(3);
        Entity source = Station(int2.zero, 2);
        Entity destination = Station(new int2(10, 0), 2);
        AddStationDrone(source);
        AddStationDrone(source);
        AddStationDrone(destination);
        Entity root = Demolish(source);
        Tick();
        Assert.IsTrue(_entityManager.GetComponentData<PreparingStationDemolition>(source).Started);
        var reservations = _entityManager.GetBuffer<DroneStationReservedSlotElement>(destination, true);
        Assert.AreEqual(2, reservations.Length);
        Assert.AreEqual(1, reservations[0].SlotIndex);
        Assert.AreEqual(1, reservations[1].SlotIndex);
        Assert.IsFalse(_entityManager.HasComponent<PendingBuildingDemolition>(source));
        for (int i = 0; i < 60 && _entityManager.GetBuffer<StorageSlotElement>(destination, true)[1].Quantity < 3; i++) Tick(10f);
        Assert.AreEqual(3, _entityManager.GetBuffer<StorageSlotElement>(destination, true)[1].Quantity);
        Assert.AreEqual(0, _entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).Length);
        Assert.IsTrue(_entityManager.Exists(source));
        for (int i = 0; i < 60 && _entityManager.Exists(source); i++) Tick(10f);
        Assert.IsFalse(_entityManager.Exists(source));
        Assert.AreEqual(3, TotalDroneUnits());
        using var actors = _entityManager.CreateEntityQuery(typeof(DroneStationRelocation));
        Assert.AreEqual(0, actors.CalculateEntityCount());
        if (_entityManager.Exists(root))
            Assert.AreEqual(BuildingDemolitionResultStatus.Completed, _entityManager.GetComponentData<BuildingDemolitionResult>(root).Status);
    }

    [Test]
    public void DisabledStation_AcceptsDemolition_AndResumesTheSameDroneAfterActivation()
    {
        Entity source = Station(int2.zero, 1);
        Entity destination = Station(new int2(10, 0), 2);
        AddStationDrone(source);
        _entityManager.AddComponent<Disabled>(source);
        Entity root = Demolish(source);
        Assert.IsTrue(_entityManager.HasComponent<DroneLogisticsTask>(root));
        Tick(10f);
        Assert.IsFalse(_entityManager.GetComponentData<PreparingStationDemolition>(source).Started);
        Assert.Greater(InventoryTestUtility.Count(_entityManager, source), 0);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).IsEmpty);

        _entityManager.RemoveComponent<Disabled>(source);
        for (int i = 0; i < 60 && _entityManager.Exists(source); i++) Tick(10f);
        Assert.IsFalse(_entityManager.Exists(source));
        Assert.AreEqual(1, TotalDroneUnits());
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).IsEmpty);
    }

    [Test]
    public void DisabledStation_CancellationReleasesPreparationWithoutActivatingItsDrone()
    {
        Entity source = Station(int2.zero, 1);
        Entity destination = Station(new int2(10, 0), 2);
        AddStationDrone(source);
        _entityManager.AddComponent<Disabled>(source);
        Entity root = Demolish(source);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, root);
        Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, cancel, out var result));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
        Tick();
        Assert.IsTrue(_entityManager.Exists(source));
        Assert.IsTrue(_entityManager.HasComponent<Disabled>(source));
        Assert.IsFalse(_entityManager.HasComponent<PreparingStationDemolition>(source));
        Assert.Greater(InventoryTestUtility.Count(_entityManager, source), 0);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).IsEmpty);
    }

    [Test]
    public void InsufficientDedicatedQuantity_PreservesEveryStoredDrone_AndRetriesWhenAnotherStationAppears()
    {
        SetDroneMaximumStack(2);
        Entity source = Station(int2.zero, 2);
        Entity destination = Station(new int2(10, 0), 1);
        AddStationDrone(source);
        AddStationDrone(source);
        AddStationDrone(destination);
        Demolish(source);
        for (int i = 0; i < 4; i++) Tick(10f);
        Assert.IsFalse(_entityManager.GetComponentData<PreparingStationDemolition>(source).Started);
        Assert.AreEqual(2, InventoryTestUtility.Count(_entityManager, source));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).IsEmpty);
        Station(new int2(12, 0), 2);
        for (int i = 0; i < 60 && _entityManager.Exists(source); i++) Tick(10f);
        Assert.IsFalse(_entityManager.Exists(source));
    }

    [Test]
    public void ExistingDockedDrone_ChargesWhilePreparing_BeforeTheWholeBatchLeaves()
    {
        Entity source = Station(int2.zero, 2);
        Station(new int2(10, 0), 3);
        Entity worker = Worker(new float3(0.5f, 0.5f, 0), 0f);
        _entityManager.AddComponentData(worker, new DroneDocked { Station = source, SlotIndex = 1 });
        _entityManager.GetBuffer<DockedDroneElement>(source).Add(new DockedDroneElement { Drone = worker, SlotIndex = 1 });
        Demolish(source);
        Assert.IsFalse(_entityManager.GetComponentData<PreparingStationDemolition>(source).Started);
        Tick(0.1f);
        Assert.AreEqual(100f, _entityManager.GetComponentData<DroneBatteryState>(worker).CurrentCharge);
        Assert.IsFalse(_entityManager.HasComponent<PendingBuildingDemolition>(source));
        for (int i = 0; i < 60 && _entityManager.Exists(source); i++) Tick(10f);
        Assert.IsFalse(_entityManager.Exists(source));
        Assert.IsFalse(_entityManager.Exists(worker));
        Assert.AreEqual(1, TotalDroneUnits());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CancelBeforeConfirmation_KeepsTheSource_AndSettlesAnyStartedRelocation(bool depart)
    {
        Entity source = Station(int2.zero, 2);
        Entity destination = Station(new int2(10, 0), 3);
        AddStationDrone(source);
        Entity root = Demolish(source);
        Tick();
        if (depart)
        {
            for (int i = 0; i < 12 && (!_entityManager.HasComponent<DroneStationRelocation>(RelocatingDrone(root)) ||
                !Member(root).HasDeparted); i++) Tick(0.1f);
            Assert.IsTrue(Member(root).HasDeparted);
        }
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, root);
        Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, cancel, out var result));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
        for (int i = 0; i < 30; i++) Tick(10f);
        Assert.IsTrue(_entityManager.Exists(source));
        Assert.IsFalse(_entityManager.HasComponent<PreparingStationDemolition>(source));
        Assert.IsFalse(_entityManager.HasComponent<DroneStationRelocation>(RelocatingDrone(root)));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).IsEmpty);
        if (depart) Assert.Greater(InventoryTestUtility.Count(_entityManager, destination), 0);
    }

    [Test]
    public void BusyDockedDrone_HoldsTheWholeBatch_WithoutClearingCargoOrAssignment()
    {
        Entity source = Station(int2.zero, 2);
        Station(new int2(10, 0), 3);
        Entity worker = Worker(new float3(0.5f, 0.5f, 0), 100f);
        _entityManager.AddComponentData(worker, new DroneDocked { Station = source, SlotIndex = 1 });
        _entityManager.GetBuffer<DockedDroneElement>(source).Add(new DockedDroneElement { Drone = worker, SlotIndex = 1 });
        Entities.CreateStoredItem(worker, ItemIndex.Iron);
        _entityManager.SetComponentData(worker, new DroneCargoState { Origin = DroneCargoOriginEnum.Recovery, ItemType = ItemIndex.Iron, Quantity = 1 });
        AddStationDrone(source);
        Demolish(source);
        Tick();
        Assert.IsFalse(_entityManager.GetComponentData<PreparingStationDemolition>(source).Started);
        Assert.Greater(InventoryTestUtility.Count(_entityManager, worker), 0);
        Assert.Greater(InventoryTestUtility.Count(_entityManager, source), 0);
    }

    [TestCase(1)]
    [TestCase(2)]
    public void RelocationRegression_InitialSourceRechargeIsIndependentOfInventory(int droneCount)
    {
        Entity source = Station(int2.zero, 1);
        Entity destination = Station(new int2(100, 0), droneCount, dedicatedSlots: droneCount);
        var launched = new Entity[droneCount];
        var hasDockedAtSource = new bool[droneCount];
        var wasDockedAtSource = new bool[droneCount];
        var chargeIncreasedWhileDockedAtSource = new bool[droneCount];
        var previousChargeAtSource = new float[droneCount];
        for (int i = 0; i < droneCount; i++) AddStationDrone(source);
        Entity root = Demolish(source);
        Tick();
        Assert.IsTrue(_entityManager.GetComponentData<PreparingStationDemolition>(source).Started);
        Assert.AreEqual(droneCount, _entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).Length);
        Assert.AreEqual(droneCount, InventoryTestUtility.Count(_entityManager, source));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(source).IsEmpty);
        for (int tick = 0; tick < 120 && _entityManager.Exists(source); tick++)
        {
            Tick(10f);
            for (int i = 0; i < droneCount; i++)
            {
                Entity current = RelocatingDrone(root, i);
                if (current != Entity.Null) launched[i] = current;
                bool dockedNow = _entityManager.HasComponent<DroneDocked>(current) &&
                    _entityManager.GetComponentData<DroneDocked>(RelocatingDrone(root, i)).Station == source;
                if (dockedNow)
                {
                    float charge = _entityManager.GetComponentData<DroneBatteryState>(RelocatingDrone(root, i)).CurrentCharge;
                    chargeIncreasedWhileDockedAtSource[i] |= wasDockedAtSource[i] && charge > previousChargeAtSource[i];
                    previousChargeAtSource[i] = charge;
                    hasDockedAtSource[i] = true;
                }
                wasDockedAtSource[i] = dockedNow;
            }
        }
        Assert.IsFalse(_entityManager.Exists(source));
        Assert.AreEqual(droneCount, TotalDroneUnits());
        for (int i = 0; i < droneCount; i++)
        {
            Assert.IsTrue(hasDockedAtSource[i]);
            Assert.IsTrue(chargeIncreasedWhileDockedAtSource[i]);
            Assert.IsFalse(_entityManager.Exists(launched[i]));
            Assert.IsFalse(_entityManager.HasComponent<DroneStationRelocation>(RelocatingDrone(root, i)));
        }
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).IsEmpty);
    }

    [Test]
    public void RelocationRegression_ReservedStorageDoesNotBlockTheOnlyChargingStop()
    {
        SetDroneMaximumStack(2);
        Entity source = Station(int2.zero, 2);
        Entity charger = Station(new int2(60, 0), 1);
        Entity destination = Station(new int2(120, 0), 2);
        AddStationDrone(source);
        AddStationDrone(source);
        AddStationDrone(charger);
        Demolish(source);
        Tick();
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneStationReservedSlotElement>(charger, true).Length);
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneStationReservedSlotElement>(destination, true).Length);
        for (int i = 0; i < 80 && InventoryTestUtility.Count(_entityManager, destination, ItemIndex.Drone) == 0; i++) Tick(10f);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, destination, ItemIndex.Drone));
        for (int i = 0; i < 80 && _entityManager.Exists(source); i++)
        {
            Tick(10f);
        }
        Assert.IsFalse(_entityManager.Exists(source));
        Assert.AreEqual(3, TotalDroneUnits());
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(charger).IsEmpty);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).IsEmpty);
    }

    [Test]
    public void RelocationRegression_DockedDestinationLossReleasesTheDockWithoutChangingPositionOrCharge()
    {
        Entity source = Station(int2.zero, 1);
        Entity destination = Station(new int2(10, 0), 2);
        Entity backup = Station(new int2(20, 0), 2);
        AddStationDrone(source);
        Entity root = Demolish(source);
        bool docked = false;
        for (int i = 0; i < 40 && !docked; i++)
        {
            Tick(0.5f);
            docked = _entityManager.HasComponent<DroneDocked>(RelocatingDrone(root)) &&
                _entityManager.GetComponentData<DroneDocked>(RelocatingDrone(root)).Station == destination;
        }
        Assert.IsTrue(docked);
        float charge = _entityManager.GetComponentData<DroneBatteryState>(RelocatingDrone(root)).CurrentCharge;
        float3 position = _entityManager.GetComponentData<LocalTransform>(RelocatingDrone(root)).Position;
        _entityManager.DestroyEntity(destination);
        Tick();
        Tick();
        Assert.IsFalse(_entityManager.HasComponent<DroneDocked>(RelocatingDrone(root)));
        Assert.AreEqual(charge, _entityManager.GetComponentData<DroneBatteryState>(RelocatingDrone(root)).CurrentCharge);
        Assert.AreEqual(position, _entityManager.GetComponentData<LocalTransform>(RelocatingDrone(root)).Position);
        bool stored = false;
        for (int i = 0; i < 80 && _entityManager.Exists(source); i++)
        {
            Tick(10f);
            stored |= InventoryTestUtility.Count(_entityManager, backup, ItemIndex.Drone) > 0;
        }
        Assert.IsTrue(stored);
        Assert.IsFalse(_entityManager.Exists(source));
        Assert.IsFalse(_entityManager.HasComponent<DroneStationRelocation>(RelocatingDrone(root)));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(backup).IsEmpty);
    }

    [Test]
    public void RelocationRegression_LostDestinationCanRechargeAtItsPreparingSource()
    {
        Entity source = Station(int2.zero, 1);
        Entity destination = Station(new int2(60, 0), 2);
        Entity backup = Station(new int2(-80, 0), 2);
        AddStationDrone(source);
        Entity root = Demolish(source);
        float position = 0f;
        for (int i = 0; i < 30 && position < 30f; i++)
        {
            Tick(0.5f);
            if (_entityManager.HasComponent<LocalTransform>(RelocatingDrone(root)))
                position = _entityManager.GetComponentData<LocalTransform>(RelocatingDrone(root)).Position.x;
        }
        Assert.GreaterOrEqual(position, 30f);
        Assert.IsFalse(_entityManager.HasComponent<DroneDocked>(RelocatingDrone(root)));
        _entityManager.DestroyEntity(destination);
        bool chargedAtSource = false;
        bool stored = false;
        for (int i = 0; i < 80 && _entityManager.Exists(source); i++)
        {
            Tick(10f);
            chargedAtSource |= _entityManager.HasComponent<DroneDocked>(RelocatingDrone(root)) &&
                _entityManager.GetComponentData<DroneDocked>(RelocatingDrone(root)).Station == source;
            stored |= InventoryTestUtility.Count(_entityManager, backup, ItemIndex.Drone) > 0;
        }
        Assert.IsTrue(chargedAtSource);
        Assert.IsTrue(stored);
        Assert.IsFalse(_entityManager.Exists(source));
        Assert.IsFalse(_entityManager.HasComponent<DroneStationRelocation>(RelocatingDrone(root)));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(backup).IsEmpty);
    }

    [Test]
    public void DestinationLostBeforeDeparture_ReplansTheStoredMember()
    {
        Entity source = Station(int2.zero, 2);
        Entity destination = Station(new int2(10, 0), 2);
        Entity backup = Station(new int2(20, 0), 2);
        AddStationDrone(source);
        Entity root = Demolish(source);
        Tick();
        Assert.AreEqual(destination, Member(root).Destination);
        _entityManager.DestroyEntity(destination);
        for (int i = 0; i < 60 && _entityManager.Exists(source); i++) Tick(10f);
        Assert.IsFalse(_entityManager.Exists(source));
        Assert.AreEqual(1, TotalDroneUnits());
    }

    [Test]
    public void ReservedArrivalQuantity_AllowsOnlyUnreservedStockAndDoesNotBlockDock()
    {
        SetDroneMaximumStack(3);
        Entity source = Station(int2.zero, 1);
        Entity destination = Station(new int2(10, 0), 1);
        AddStationDrone(source);
        AddStationDrone(source);
        Demolish(source);
        Tick();
        Assert.AreEqual(2, _entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).Length);
        Entity item = Entities.CreateBeltItem(new int2(3, 0), DirectionEnum.Right, 0f, itemType: ItemIndex.Drone);
        _entityManager.SetComponentData(item, new BuildingItemInputDecision(destination, true, -1));
        _entityManager.SetComponentEnabled<BuildingItemInputDecision>(item, true);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BuildingStorageInputReservationSystem>());
        Assert.IsTrue(_entityManager.GetComponentData<BuildingItemInputDecision>(item).CanDeposit);
        Assert.AreEqual(0, _entityManager.GetComponentData<BuildingItemInputDecision>(item).TargetSlotIndex);
        Entity direct = _entityManager.CreateEntity();
        _entityManager.AddComponentData(direct, new SpawnItemRequest(ItemIndex.Drone, destination, ItemSpawnDestination.Storage));
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ItemLifecycleApplySystem>());
        _endBuilding.Update();
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, destination, ItemIndex.Drone));
        direct = _entityManager.CreateEntity();
        _entityManager.AddComponentData(direct, new SpawnItemRequest(ItemIndex.Drone, destination, ItemSpawnDestination.Storage));
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ItemLifecycleApplySystem>());
        _endBuilding.Update();
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, destination, ItemIndex.Drone));
        Entity outsider = Worker(new float3(10.5f, 0.5f, 0), 100f);
        Entity request = DroneStationRequestUtility.Submit(_entityManager, outsider, destination, DroneStationOperation.Dock);
        Tick();
        Assert.IsTrue(DroneStationRequestUtility.TryConsumeResult(_entityManager, request, out var result));
        Assert.AreEqual(DroneStationRequestStatus.Applied, result.Status);
        Assert.AreEqual(-1, _entityManager.GetComponentData<DroneDocked>(outsider).SlotIndex);
    }

    [Test]
    public void SameNetworkDestination_IsPreferredOverACloserOtherNetwork()
    {
        Entity source = Station(int2.zero, 1);
        Entity nearby = Station(new int2(5, 0), 1);
        Entity sameNetwork = Station(new int2(15, 0), 1);
        var network = _entityManager.GetComponentData<DroneStationNetworkDecision>(sameNetwork);
        network.RepresentativeStation = source;
        _entityManager.SetComponentData(sameNetwork, network);
        AddStationDrone(source);
        Entity root = Demolish(source);
        Tick();
        Assert.AreEqual(sameNetwork, Member(root).Destination);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(nearby).IsEmpty);
    }

    [TestCase(1)]
    [TestCase(2)]
    public void ReplanMatching_ReassignsAnEarlierFlexibleDroneInsteadOfRejectingAFeasibleBatch(int capacity)
    {
        SetDroneMaximumStack(capacity);
        Entity source = Station(new int2(-200, 0), 2);
        Entity root = Demolish(source);
        var preparation = _entityManager.GetComponentData<PreparingStationDemolition>(source);
        preparation.Started = true;
        preparation.TotalCount = capacity + 1;
        _entityManager.SetComponentData(source, preparation);
        Entity flexible = Worker(new float3(0.9f, 0.5f, 0), 100f);
        Entity lostDestination = Station(new int2(10, 0), 2);
        _entityManager.DestroyEntity(lostDestination);
        RegisterDeparted(root, source, lostDestination, flexible);
        for (int i = 0; i < capacity; i++)
        {
            Entity limited = Worker(new float3(0, 0.5f, 0), 100f);
            RegisterDeparted(root, source, lostDestination, limited);
        }
        Entity far = Station(new int2(100, 0), 1);
        Entity near = Station(new int2(-90, 0), 1);
        Tick();
        Assert.IsTrue(_entityManager.GetComponentData<PreparingStationDemolition>(source).Started);
        Assert.AreEqual(far, Member(root, 0).Destination);
        for (int i = 1; i <= capacity; i++)
        {
            Assert.AreEqual(near, Member(root, i).Destination);
            Assert.AreEqual(0, Member(root, i).SlotIndex);
        }
        Assert.AreEqual(capacity, _entityManager.GetBuffer<DroneStationReservedSlotElement>(near, true).Length);
    }

    [Test]
    public void RepeatedDemolitionRequest_ReusesTheRootWithoutResettingItsBatch()
    {
        Entity source = Station(int2.zero, 1);
        Entity destination = Station(new int2(10, 0), 2);
        AddStationDrone(source);
        Entity root = Demolish(source);
        Tick();
        Entity duplicate = DroneTaskRequestUtility.SubmitCreate(_entityManager,
            DroneLogisticsTaskKindEnum.BuildingDemolition, source, ItemIndex.None);
        Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, duplicate, out var result));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Existing, result.Status);
        Assert.AreEqual(root, result.Task);
        Assert.AreEqual(1, _entityManager.GetComponentData<PreparingStationDemolition>(source).TotalCount);
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).Length);
    }

    [Test]
    public void CommittedDroneCargo_CompletesBeforeTheEvacuationCohortIsSealed()
    {
        Entity sender = Station(int2.zero, 3);
        Entity senderStorage = Entities.CreateStorage(new int2(1, 0), new int2(1, 1), slotCount: 1,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        Entity source = Station(new int2(10, 0), 2);
        var network = _entityManager.GetComponentData<DroneStationNetworkDecision>(source);
        network.RepresentativeStation = sender;
        _entityManager.SetComponentData(source, network);
        Entities.CreateStoredItem(senderStorage, ItemIndex.Drone);
        Entity worker = Worker(new float3(1.5f, 0.5f, 0), 100f);
        Entity transport = DroneTaskRequestUtility.SubmitCreate(_entityManager,
            DroneLogisticsTaskKindEnum.StorageImport, source, ItemIndex.Drone, 1);
        for (int i = 0; i < 20 && InventoryTestUtility.Count(_entityManager, worker, ItemIndex.Drone) == 0; i++) Tick();
        Assert.Greater(InventoryTestUtility.Count(_entityManager, worker), 0);
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, transport, out _));
        Demolish(source);
        Tick();
        Assert.IsFalse(_entityManager.GetComponentData<PreparingStationDemolition>(source).Started,
            "이미 수집한 기존 운송의 입고가 끝나기 전에 이관 대상을 확정하면 안 된다.");
        for (int i = 0; i < 80 && _entityManager.Exists(source); i++) Tick(10f);
        Assert.IsFalse(_entityManager.Exists(source));
        Assert.Greater(InventoryTestUtility.Count(_entityManager, sender), 0);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(sender).IsEmpty);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void PreparingStationCapacity_RejectsNewDemand_AndRejectsCommittedCargoAfterClosure(bool startEvacuation)
    {
        Entity sender = Station(int2.zero, 3);
        Entity storage = Entities.CreateStorage(new int2(1, 0), new int2(1, 1), slotCount: 1,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        Entity target = Station(new int2(10, 0), 2);
        var network = _entityManager.GetComponentData<DroneStationNetworkDecision>(target);
        network.RepresentativeStation = sender;
        _entityManager.SetComponentData(target, network);
        Entities.CreateStoredItem(storage, ItemIndex.Drone);
        Entity worker = Worker(new float3(1.5f, 0.5f, 0), 100f);
        DroneTaskRequestUtility.SubmitCreate(_entityManager,
            DroneLogisticsTaskKindEnum.StorageImport, target, ItemIndex.Drone, 1);
        for (int i = 0; i < 20 && InventoryTestUtility.Count(_entityManager, worker, ItemIndex.Drone) == 0; i++)
        {
            Tick();
        }
        Assert.Greater(InventoryTestUtility.Count(_entityManager, worker), 0);
        Demolish(target);
        Tick();

        Entity assignmentEntity = _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
        var assignment = _entityManager.GetComponentData<DroneTaskAssignment>(assignmentEntity);
        var task = _entityManager.GetComponentData<DroneLogisticsTask>(assignment.Task);
        using var registryQuery = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        Entity registry = registryQuery.GetSingletonEntity();
        Assert.IsFalse(_entityManager.GetComponentData<PreparingStationDemolition>(target).Started);
        Assert.AreEqual(0, DroneTransportEndpointUtility.DestinationSpace(_entityManager, task, target, registry, 1));
        Entity unrelated = _entityManager.CreateEntity();
        Assert.AreEqual(0, DroneTransportEndpointUtility.DestinationSpace(_entityManager, task, target, registry, 1, unrelated));
        Assert.AreEqual(1, DroneTransportEndpointUtility.DestinationSpace(_entityManager, task, target, registry, 1, assignmentEntity));

        if (startEvacuation)
        {
            var preparation = _entityManager.GetComponentData<PreparingStationDemolition>(target);
            preparation.Started = true;
            _entityManager.SetComponentData(target, preparation);
        }
        else
        {
            task.State = DroneLogisticsTaskStateEnum.Cancelled;
            _entityManager.SetComponentData(assignment.Task, task);
        }
        Assert.AreEqual(0, DroneTransportEndpointUtility.DestinationSpace(_entityManager, task, target, registry, 1, assignmentEntity));
        Assert.Greater(InventoryTestUtility.Count(_entityManager, worker), 0);
    }

    [Test]
    public void UncollectedDroneTransport_IsReleasedInsteadOfAddingNewArrivalsDuringPreparation()
    {
        Entity sender = Station(int2.zero, 3);
        Entity storage = Entities.CreateStorage(new int2(1, 0), new int2(1, 1), slotCount: 1,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        Entity source = Station(new int2(10, 0), 2);
        var network = _entityManager.GetComponentData<DroneStationNetworkDecision>(source);
        network.RepresentativeStation = sender;
        _entityManager.SetComponentData(source, network);
        Entities.CreateStoredItem(storage, ItemIndex.Drone);
        Entity worker = Worker(new float3(1.5f, 0.5f, 0), 100f);
        DroneTaskRequestUtility.SubmitCreate(_entityManager,
            DroneLogisticsTaskKindEnum.StorageImport, source, ItemIndex.Drone, 1);
        bool arrived = false;
        for (int i = 0; i < 20 && !arrived; i++)
        {
            Tick();
            Entity assignment = _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
            arrived = assignment != Entity.Null && _entityManager.GetComponentData<DroneTaskAssignment>(assignment).State ==
                DroneTaskAssignmentStateEnum.AwaitingCollection;
        }
        Assert.IsTrue(arrived);
        Demolish(source);
        Assert.Greater(InventoryTestUtility.Count(_entityManager, storage), 0);
        for (int i = 0; i < 60 && _entityManager.Exists(source); i++) Tick(10f);
        Assert.IsFalse(_entityManager.Exists(source));
        Assert.Greater(InventoryTestUtility.Count(_entityManager, storage), 0);
        Assert.IsTrue((InventoryTestUtility.Count(_entityManager, worker) == 0));
    }

    [Test]
    public void CancelledFlight_LostDestination_SettlesBackAtTheRestoredSource()
    {
        Entity source = Station(int2.zero, 2);
        Entity destination = Station(new int2(10, 0), 2);
        AddStationDrone(source);
        Entity root = Demolish(source);
        for (int i = 0; i < 16 && (!_entityManager.HasComponent<DroneStationRelocation>(RelocatingDrone(root)) ||
            !Member(root).HasDeparted); i++) Tick(0.1f);
        Assert.IsTrue(Member(root).HasDeparted);
        _entityManager.DestroyEntity(destination);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, root);
        Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, cancel, out var result));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
        for (int i = 0; i < 40 && (!Member(root).Finished && _entityManager.Exists(root)); i++) Tick(10f);
        Assert.IsTrue(_entityManager.Exists(source));
        Assert.IsFalse(_entityManager.HasComponent<DroneStationRelocation>(RelocatingDrone(root)));
        Assert.Greater(InventoryTestUtility.Count(_entityManager, source), 0);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(source).IsEmpty);
    }

    [Test]
    public void CancelUnstartedDisabledMember_ReleasesItsUnusedArrivalReservation()
    {
        Entity source = Station(int2.zero, 1);
        Entity destination = Station(new int2(10, 0), 1);
        AddStationDrone(source);
        Entity root = Demolish(source);
        Tick();
        _entityManager.AddComponent<Disabled>(source);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, root);
        Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, cancel, out var result));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
        Tick();
        Assert.IsTrue(_entityManager.Exists(source));
        Assert.IsFalse(_entityManager.HasComponent<DroneStationRelocation>(RelocatingDrone(root)));
        Assert.Greater(InventoryTestUtility.Count(_entityManager, source), 0);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).IsEmpty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void StationRecoveryWithoutLocalSpace_UsesTheSourceNetworkOnlyAfterTheFilterOpens(bool activeWorker)
    {
        Entity source = Station(int2.zero, 2);
        Entity receiver = Station(new int2(20, 0), 1);
        Entity warehouse = Entities.CreateStorage(new int2(2, 0), new int2(1), slotCount: 4,
            filter: new StorageFilter(StorageFilterMode.Whitelist));
        Entity outside = Entities.CreateStorage(new int2(8, 0), new int2(1), slotCount: 4,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        AddStationDrone(source);
        Entities.CreateStoredItem(source, ItemIndex.Iron, 0);
        if (activeWorker) Worker(new float3(21.5f, 0.5f, 0), 100f);
        Entity root = Demolish(source);
        for (int i = 0; i < 80; i++) Tick(10f);
        Assert.IsTrue(_entityManager.Exists(source));
        Assert.IsTrue(_entityManager.GetComponentData<DroneDemolitionProgress>(root).AwaitingSpace);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Iron));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, outside));
        _entityManager.SetComponentData(warehouse, new StorageFilter(StorageFilterMode.AllowAll));
        for (int i = 0; i < 150 && _entityManager.Exists(source); i++)
        {
            Tick(10f);
            Assert.AreEqual(activeWorker ? 2 : 1, TotalDroneUnits());
        }
        Assert.IsFalse(_entityManager.Exists(source));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, warehouse, ItemIndex.Iron));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, outside));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(receiver).IsEmpty);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(warehouse).IsEmpty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void StationRecoveryAfterRelocation_UsesOnlyStorageInTheRespondingNetwork(bool activeWorker)
    {
        Entity source = Station(int2.zero, 2);
        Entity destination = Station(new int2(20, 0), 1);
        Entity warehouse = Entities.CreateStorage(new int2(21, 0), new int2(1), slotCount: 4,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        Entity outside = Entities.CreateStorage(new int2(8, 0), new int2(1), slotCount: 4,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        AddStationDrone(source);
        Entities.CreateStoredItem(source, ItemIndex.Iron, 0);
        if (activeWorker)
        {
            Worker(new float3(21.5f, 0.5f, 0), 100f);
        }
        Entity root = Demolish(source);
        bool sawRecovery = false;
        for (int tick = 0; tick < 150 && _entityManager.Exists(source); tick++)
        {
            Tick(10f);
            Assert.AreEqual(activeWorker ? 2 : 1, TotalDroneUnits());
            if (!_entityManager.HasComponent<DroneDemolitionProgress>(root)) continue;
            var progress = _entityManager.GetComponentData<DroneDemolitionProgress>(root);
            if (progress.AwaitingRelocation || progress.RemainingStock == 0) continue;
            sawRecovery = true;
            Assert.IsFalse(progress.AwaitingSpace);
        }
        Assert.IsTrue(sawRecovery);
        Assert.IsFalse(_entityManager.Exists(source));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, warehouse, ItemIndex.Iron));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, outside));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).IsEmpty);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(warehouse).IsEmpty);
    }

    [TestCase(false, false, false)]
    [TestCase(true, false, false)]
    [TestCase(true, true, false)]
    [TestCase(true, true, true)]
    public void StationRecoveryWithOnlyLocalCharging_RetargetsLostWarehouseInTheRespondingNetwork(
        bool forceLocalReturn, bool cancel, bool sourceRejectsIron)
    {
        SetDroneMaximumStack(1);
        Entity source = Station(int2.zero, 2);
        Entity remote = Station(new int2(20, 0), 1);
        if (forceLocalReturn)
        {
            _entityManager.RemoveComponent<DroneChargingPreparationElement>(remote);
            // 이 fixture는 망 범위와 설비 자격을 직접 제공한다.
            var network = _entityManager.GetComponentData<DroneStationNetworkDecision>(remote);
            network.ChargingUnavailable = true;
            _entityManager.SetComponentData(remote, network);
        }
        Entity first = Entities.CreateStorage(new int2(21, 0), new int2(1), slotCount: 3,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        Entities.CreateStoredItem(source, ItemIndex.Iron, 0);
        if (sourceRejectsIron) _entityManager.SetComponentData(source, new StorageFilter(StorageFilterMode.Whitelist));
        Entity worker = Worker(new float3(21.5f, 0.5f, 0), 100f);
        Entity root = Demolish(source);
        for (int tick = 0; tick < 100 && _entityManager.GetComponentData<DroneCargoState>(worker).Quantity == 0; tick++)
            Tick(0.5f);
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        var link = _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
        Assert.AreEqual(first, _entityManager.GetComponentData<DroneTaskAssignment>(link).Destination);
        Entity alternate = Entities.CreateStorage(new int2(22, 0), new int2(1), slotCount: 3,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        // 출발지의 충전소로 귀환해도 철은 수납할 수 없다.
        Entity local = Station(new int2(-3, 0), 1);
        if (!forceLocalReturn)
        {
            AddStationDrone(local);
            AddStationDrone(remote);
        }
        _entityManager.AddComponent<Disabled>(first);
        var cancellation = cancel ? DroneTaskRequestUtility.SubmitCancel(_entityManager, root) : Entity.Null;
        Tick();
        if (cancel)
        {
            Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(
                _entityManager, cancellation, out var result));
            Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
        }
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Retargeting, _entityManager.GetComponentData<DroneTaskAssignment>(link).State);
        for (int tick = 0; tick < 160; tick++)
        {
            Tick(0.5f);
            int sourceIron = _entityManager.Exists(source) ? InventoryTestUtility.Count(_entityManager, source, ItemIndex.Iron) : 0;
            int alternativeIron = InventoryTestUtility.Count(_entityManager, alternate, ItemIndex.Iron);
            var cargo = _entityManager.Exists(worker) ? _entityManager.GetComponentData<DroneCargoState>(worker) : default;
            Assert.AreEqual(1, sourceIron + alternativeIron + (cargo.ItemType == ItemIndex.Iron ? cargo.Quantity : 0));
        }
        // 취소하면 원점의 입고가 다시 열릴 수 있다. 필터가 거부하면 다른 망의 대체 창고까지 운반한다.
        bool returned = cancel && !sourceRejectsIron;
        Assert.AreEqual(returned ? 0 : 1, InventoryTestUtility.Count(_entityManager, alternate, ItemIndex.Iron));
        if (cancel)
        {
            Assert.AreEqual(returned ? 1 : 0, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Iron));
            Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(source).IsEmpty);
        }
        Assert.IsFalse(_entityManager.Exists(link));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, first, ItemIndex.Iron));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(first).IsEmpty);
        if (!returned || _entityManager.HasBuffer<DroneStationReservedSlotElement>(alternate))
        {
            Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(alternate).IsEmpty);
        }
        Assert.AreEqual(cancel, _entityManager.Exists(source));
        Assert.AreEqual(forceLocalReturn ? 1 : 3, TotalDroneUnits());
    }

    [Test]
    public void CancelWhileArrivingInRemoteNetworkCanReturnIronToReopenedStation()
    {
        Entity source = Station(int2.zero, 2);
        Station(new int2(20, 0), 1);
        var first = Entities.CreateStorage(new int2(21, 0), new int2(1), slotCount: 2,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        Entities.CreateStoredItem(source, ItemIndex.Iron, 0);
        var worker = Worker(new float3(21.5f, .5f, 0), 100f);
        var root = Demolish(source);
        for (int tick = 0; tick < 200; tick++)
        {
            Tick(0.1f);
            if (_entityManager.GetComponentData<DroneCargoState>(worker).Quantity == 1 &&
                _entityManager.GetComponentData<LocalTransform>(worker).Position.x >= 18.5f) break;
        }
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        Assert.That(_entityManager.GetComponentData<LocalTransform>(worker).Position.x, Is.InRange(18.5f, 20f));
        var link = _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
        Assert.AreEqual(first, _entityManager.GetComponentData<DroneTaskAssignment>(link).Destination);
        _entityManager.AddComponent<Disabled>(first);
        var cancellation = DroneTaskRequestUtility.SubmitCancel(_entityManager, root);
        Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(
            _entityManager, cancellation, out var result));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
        for (int tick = 0; tick < 160; tick++)
        {
            Tick(.5f);
            var cargo = _entityManager.Exists(worker) ? _entityManager.GetComponentData<DroneCargoState>(worker) : default;
            Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Iron) +
                (cargo.ItemType == ItemIndex.Iron ? cargo.Quantity : 0));
        }
        Assert.IsFalse(_entityManager.HasComponent<PreparingStationDemolition>(source));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Iron));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, first, ItemIndex.Iron));
        Assert.IsFalse(_entityManager.Exists(link));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(first).IsEmpty);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(source).IsEmpty);
        Assert.AreEqual(1, TotalDroneUnits());
    }

    [Test]
    public void TwoStationExportsRetargetTogetherAndKeepTheirOwnFiltersAndClaims()
    {
        Entity source = Station(int2.zero, 3);
        Entity remote = Station(new int2(20, 0), 1);
        _entityManager.RemoveComponent<DroneChargingPreparationElement>(remote);
        var network = _entityManager.GetComponentData<DroneStationNetworkDecision>(remote);
        network.ChargingUnavailable = true;
        _entityManager.SetComponentData(remote, network);
        var first = Entities.CreateStorage(new int2(21, 0), new int2(1), slotCount: 2,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        Entities.CreateStoredItem(source, ItemIndex.Iron, 0);
        Entities.CreateStoredItem(source, ItemIndex.Copper, 1);
        var workers = new[] { Worker(new float3(21.5f, .5f, 0), 100f), Worker(new float3(21.5f, .5f, 0), 100f) };
        Demolish(source);
        for (int tick = 0; tick < 200; tick++)
        {
            Tick(0.1f);
            if (_entityManager.GetComponentData<DroneCargoState>(workers[0]).Quantity == 1 &&
                _entityManager.GetComponentData<DroneCargoState>(workers[1]).Quantity == 1) break;
        }
        var links = new Entity[2];
        for (int i = 0; i < 2; i++)
        {
            Assert.AreEqual(1, _entityManager.GetComponentData<DroneCargoState>(workers[i]).Quantity);
            links[i] = _entityManager.GetComponentData<DroneWorkerAssignment>(workers[i]).Assignment;
            Assert.AreEqual(first, _entityManager.GetComponentData<DroneTaskAssignment>(links[i]).Destination);
        }
        var ironFilter = new StorageFilter(StorageFilterMode.Whitelist);
        ironFilter.Mask.Set((int)ItemIndex.Iron, true);
        var copperFilter = new StorageFilter(StorageFilterMode.Whitelist);
        copperFilter.Mask.Set((int)ItemIndex.Copper, true);
        var iron = Entities.CreateStorage(new int2(19, 0), new int2(1), slotCount: 1, filter: ironFilter);
        var copper = Entities.CreateStorage(new int2(22, 0), new int2(1), slotCount: 1, filter: copperFilter);
        var outside = Entities.CreateStorage(new int2(9, 0), new int2(1), slotCount: 2,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        Station(new int2(-2, 0), 1);
        _entityManager.AddComponent<Disabled>(first);
        Tick();
        foreach (var link in links)
            Assert.AreEqual(DroneTaskAssignmentStateEnum.Retargeting, _entityManager.GetComponentData<DroneTaskAssignment>(link).State);
        for (int i = 0; i < 160; i++) Tick(0.5f);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, iron, ItemIndex.Iron));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, copper, ItemIndex.Copper));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, outside) + InventoryTestUtility.Count(_entityManager, first));
        foreach (var link in links) Assert.IsFalse(_entityManager.Exists(link));
        foreach (var store in new[] { first, iron, copper })
            Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(store).IsEmpty);
        Assert.AreEqual(2, TotalDroneUnits());
    }

    [Test]
    public void StationExportUsesReachableRemoteStoreWhenLocalRouteHasNoChargingStop()
    {
        Entity source = Station(int2.zero, 2);
        Entity remote = Station(new int2(6, 0), 1);
        foreach (var station in new[] { source, remote })
        {
            _entityManager.RemoveComponent<DroneChargingPreparationElement>(station);
            var network = _entityManager.GetComponentData<DroneStationNetworkDecision>(station);
            network.ChargingUnavailable = true;
            if (station == source) network.ActivityBounds.MinX = -20;
            _entityManager.SetComponentData(station, network);
        }
        Entity first = Entities.CreateStorage(new int2(7, 0), new int2(1), slotCount: 2,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        Entities.CreateStoredItem(source, ItemIndex.Iron, 0);
        var worker = Worker(new float3(7.5f, .5f, 0), 15f);
        Demolish(source);
        for (int i = 0; i < 120 && _entityManager.GetComponentData<DroneCargoState>(worker).Quantity == 0; i++)
            Tick(0.1f);
        var link = _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
        Assert.AreEqual(first, _entityManager.GetComponentData<DroneTaskAssignment>(link).Destination);
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        Assert.AreEqual(8, _entityManager.GetComponentData<DroneBatteryState>(worker).CurrentCharge, .01f);
        var far = Entities.CreateStorage(new int2(-18, 0), new int2(1), slotCount: 2,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        var near = Entities.CreateStorage(new int2(5, 0), new int2(1), slotCount: 2,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        _entityManager.AddComponent<Disabled>(first);
        Tick();
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Retargeting, _entityManager.GetComponentData<DroneTaskAssignment>(link).State);
        for (int i = 0; i < 160; i++) Tick(0.2f);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, near, ItemIndex.Iron));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, first) + InventoryTestUtility.Count(_entityManager, far));
        Assert.IsFalse(_entityManager.Exists(link));
        Assert.AreEqual(1, TotalDroneUnits());
    }

    [Test]
    public void StationRefundRetargetsWhenTheReservedWarehouseIsLostAfterDemolition()
    {
        using var registry = _entityManager.CreateEntityQuery(typeof(BuildingConstructionMaterialElement));
        var costs = _entityManager.GetBuffer<BuildingConstructionMaterialElement>(registry.GetSingletonEntity());
        costs.Add(new BuildingConstructionMaterialElement(TestBuildingIds.DroneStation, ItemIndex.Iron, 1));
        Entity source = Station(int2.zero, 1);
        Entity remote = Station(new int2(35, 0), 1);
        _entityManager.RemoveComponent<DroneChargingPreparationElement>(remote);
        var network = _entityManager.GetComponentData<DroneStationNetworkDecision>(remote);
        network.ChargingUnavailable = true;
        _entityManager.SetComponentData(remote, network);
        Entity first = Entities.CreateStorage(new int2(36, 0), new int2(1), slotCount: 3,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        var worker = Worker(new float3(36.5f, .5f, 0), 100f);
        var root = Demolish(source);
        for (int i = 0; i < 150 && _entityManager.Exists(source); i++) Tick(0.5f);
        Assert.IsFalse(_entityManager.Exists(source));
        var link = _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
        Assert.AreEqual(root, _entityManager.GetComponentData<DroneTaskAssignment>(link).Task);
        Assert.AreEqual(first, _entityManager.GetComponentData<DroneTaskAssignment>(link).Destination);
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        Station(new int2(-2, 0), 1);
        Entity alternate = Entities.CreateStorage(new int2(37, 0), new int2(1), slotCount: 3,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        _entityManager.AddComponent<Disabled>(first);
        Tick();
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Retargeting, _entityManager.GetComponentData<DroneTaskAssignment>(link).State);
        for (int i = 0; i < 160; i++) Tick(0.5f);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, alternate, ItemIndex.Iron));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, first, ItemIndex.Iron));
        Assert.IsFalse(_entityManager.Exists(root));
        Assert.IsFalse(_entityManager.Exists(link));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(first).IsEmpty);
        Assert.AreEqual(1, TotalDroneUnits());
    }

    [Test]
    public void StationRecoveryOutlivesTheBuildingWhenAnotherWorkerFinishesDemolition()
    {
        Entity source = Station(int2.zero, 2);
        Entity remote = Station(new int2(35, 0), 1);
        _entityManager.RemoveComponent<DroneChargingPreparationElement>(remote);
        var network = _entityManager.GetComponentData<DroneStationNetworkDecision>(remote);
        network.ChargingUnavailable = true;
        _entityManager.SetComponentData(remote, network);
        var first = Entities.CreateStorage(new int2(36, 0), new int2(1), slotCount: 3,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        Entities.CreateStoredItem(source, ItemIndex.Iron, 0);
        Entity worker = Worker(new float3(36.5f, .5f, 0), 100f);
        var root = Demolish(source);
        for (int i = 0; i < 150 && _entityManager.GetComponentData<DroneCargoState>(worker).Quantity == 0; i++)
            Tick(0.5f);
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        var link = _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
        var recovery = _entityManager.GetComponentData<DroneTaskAssignment>(link).Task;
        Assert.AreEqual(root, _entityManager.GetComponentData<DroneLogisticsTask>(recovery).DemolitionRoot);
        Assert.AreEqual(first, _entityManager.GetComponentData<DroneTaskAssignment>(link).Destination);
        Station(new int2(-3, 0), 1);
        Worker(new float3(.5f, .5f, 0), 100f);
        for (int i = 0; i < 100 && _entityManager.Exists(source); i++) Tick(0.02f);
        Assert.IsFalse(_entityManager.Exists(source));
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        var alternate = Entities.CreateStorage(new int2(37, 0), new int2(1), slotCount: 3,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        _entityManager.AddComponent<Disabled>(first);
        Tick();
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Retargeting, _entityManager.GetComponentData<DroneTaskAssignment>(link).State);
        for (int i = 0; i < 160; i++) Tick(0.5f);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, alternate, ItemIndex.Iron));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, first, ItemIndex.Iron));
        Assert.IsFalse(_entityManager.Exists(recovery));
        Assert.IsFalse(_entityManager.Exists(link));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(first).IsEmpty);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(alternate).IsEmpty);
        Assert.AreEqual(2, TotalDroneUnits());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CancelStationRecoveryAcrossNetworks_SettlesOnlyCollectedCargo(bool collected)
    {
        Entity source = Station(int2.zero, 2);
        Entity destination = Station(new int2(20, 0), 1);
        Entity warehouse = Entities.CreateStorage(new int2(21, 0), new int2(1), slotCount: 4,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        Entities.CreateStoredItem(source, ItemIndex.Iron, 0);
        Entity worker = Worker(new float3(21.5f, 0.5f, 0), 100f);
        Entity root = Demolish(source);
        bool reached = false;
        for (int tick = 0; tick < 150 && !reached; tick++)
        {
            Tick(1f);
            var link = _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
            if (link == Entity.Null) continue;
            var assignment = _entityManager.GetComponentData<DroneTaskAssignment>(link);
            var task = _entityManager.GetComponentData<DroneLogisticsTask>(assignment.Task);
            if (task.DemolitionRoot != root) continue;
            Assert.AreEqual(DroneTransportPurposeEnum.DemolitionRecovery, task.Purpose);
            Assert.AreEqual(warehouse, assignment.Destination);
            reached = (_entityManager.GetComponentData<DroneCargoState>(worker).Quantity > 0) == collected;
        }
        Assert.IsTrue(reached);
        var cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, root);
        Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, cancel, out var result));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
        for (int tick = 0; tick < 60; tick++) Tick(1f);
        Assert.IsTrue(_entityManager.Exists(source));
        Assert.IsFalse(_entityManager.HasComponent<PreparingStationDemolition>(source));
        Assert.AreEqual(collected ? 0 : 1, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Iron));
        Assert.AreEqual(collected ? 1 : 0, InventoryTestUtility.Count(_entityManager, warehouse, ItemIndex.Iron));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(warehouse).IsEmpty);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).IsEmpty);
        Assert.AreEqual(1, TotalDroneUnits());
    }

    [Test]
    public void StationDemolitionCrossNetworkAccess_DoesNotExpandOrdinaryTransportEligibility()
    {
        Entity source = Station(int2.zero, 2);
        Station(new int2(20, 0), 2, dedicatedSlots: 2);
        Entities.CreateStoredItem(source, ItemIndex.Drone, 1);
        Entities.CreateStoredItem(source, ItemIndex.Drone, 1);
        Entity storage = Entities.CreateStorage(new int2(21, 0), new int2(1, 1), slotCount: 1,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        Entities.CreateStoredItem(storage, ItemIndex.Iron);
        Entity worker = Worker(new float3(21.5f, 0.5f, 0), 100f);
        Entity request = DroneTaskRequestUtility.SubmitCreate(_entityManager,
            DroneLogisticsTaskKindEnum.StorageImport, source, ItemIndex.Iron, 1);
        Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, request, out var result));
        Entity demolition = Demolish(source);
        for (int i = 0; i < 12; i++) Tick();
        Assert.AreEqual(Entity.Null, _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment,
            "정거장 이관 전에는 환급 배정을 선점하지 않는다.");
        for (int i = 0; i < 60 && !DroneStationRelocationUtility.IsComplete(_entityManager, source); i++) Tick(10f);
        Assert.IsTrue(DroneStationRelocationUtility.IsComplete(_entityManager, source));
        for (int i = 0; i < 12; i++) Tick();
        Assert.AreEqual(0, _entityManager.GetComponentData<DroneTransportProgress>(result.Task).ReservedQuantity);
        Entity assignment = _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
        Assert.AreNotEqual(Entity.Null, assignment);
        Assert.AreEqual(demolition, _entityManager.GetComponentData<DroneTaskAssignment>(assignment).Task);
        Assert.IsTrue((InventoryTestUtility.Count(_entityManager, worker) == 0));
    }

    [Test]
    public void PreparingAnIntermediateCharger_AllowsItsExistingRelocationWorkerToLeave()
    {
        Entity source = Station(int2.zero, 1);
        Entity charger = Station(new int2(60, 0), 2);
        Entity destination = Station(new int2(120, 0), 2);
        var network = _entityManager.GetComponentData<DroneStationNetworkDecision>(destination);
        network.RepresentativeStation = source;
        _entityManager.SetComponentData(destination, network);
        AddStationDrone(source);
        Entity root = Demolish(source);
        bool docked = false;
        for (int i = 0; i < 30 && !docked; i++)
        {
            Tick(10f);
            docked = _entityManager.HasComponent<DroneDocked>(RelocatingDrone(root)) &&
                _entityManager.GetComponentData<DroneDocked>(RelocatingDrone(root)).Station == charger;
        }
        Assert.IsTrue(docked);
        Demolish(charger);
        bool stored = false;
        for (int i = 0; i < 40 && !stored; i++)
        {
            Tick(10f);
            stored = InventoryTestUtility.Count(_entityManager, destination, ItemIndex.Drone) > 0;
        }
        Assert.IsTrue(stored, "경유 정거장의 철거 준비가 기존 재배치 작업의 이탈을 막으면 안 된다.");
        Tick();
        Assert.IsFalse(_entityManager.HasComponent<DroneStationRelocation>(RelocatingDrone(root)));
        Assert.AreEqual(1, TotalDroneUnits());
    }

    private int TotalDroneUnits()
    {
        using var workers = _entityManager.CreateEntityQuery(typeof(DroneWorker));
        using var storages = _entityManager.CreateEntityQuery(typeof(DroneStation), typeof(StorageSlotElement));
        using var stations = storages.ToEntityArray(Allocator.Temp);
        int total = workers.CalculateEntityCount();
        foreach (var station in stations)
            total += InventoryTestUtility.Count(_entityManager, station, ItemIndex.Drone);
        return total;
    }

    private DroneStationRelocationMemberElement Member(Entity task, int index = 0)
    {
        if (!_entityManager.HasBuffer<DroneStationRelocationMemberElement>(task)) return default;
        var members = _entityManager.GetBuffer<DroneStationRelocationMemberElement>(task, true);
        return index < members.Length ? members[index] : default;
    }

    private Entity RelocatingDrone(Entity task, int index = 0) => Member(task, index).Drone;

    private void RegisterDeparted(Entity task, Entity source, Entity destination, Entity drone)
    {
        var members = _entityManager.HasBuffer<DroneStationRelocationMemberElement>(task)
            ? _entityManager.GetBuffer<DroneStationRelocationMemberElement>(task)
            : _entityManager.AddBuffer<DroneStationRelocationMemberElement>(task);
        int index = members.Length;
        members.Add(new DroneStationRelocationMemberElement
        {
            Task = task, Source = source, Destination = destination, Drone = drone, SourceSlotIndex = -1,
            Stage = DroneStationRelocationStageEnum.Travelling, HasDeparted = true
        });
        _entityManager.AddComponentData(drone, new DroneStationRelocation { Task = task, MemberIndex = index });
    }

    private void AddStationDrone(Entity station)
    {
        var slots = _entityManager.GetBuffer<StorageSlotElement>(station);
        int dedicated = _entityManager.GetComponentData<DroneStationStorage>(station).DedicatedSlotCount;
        Entities.CreateStoredItem(station, ItemIndex.Drone, slots.Length - dedicated);
    }

    private void SetDroneMaximumStack(int maximum)
    {
        using var registry = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        var configs = _entityManager.GetBuffer<ItemConfigElement>(registry.GetSingletonEntity());
        int index = (int)ItemIndex.Drone;
        var config = configs[index];
        config.MaxStack = maximum;
        configs[index] = config;
    }

    [Test]
    public void EditableStationRejectsFilterOnApprovalAndWhilePreparing()
    {
        var station = Station(int2.zero, 2);
        var filters = _world.GetOrCreateSystem<StorageFilterCommandSystem>();
        var demolition = DroneTaskRequestUtility.SubmitBuildingDemolition(_entityManager, station);
        var settings = new PlannedBuildingSettings
        {
            HasStorageFilter = true, Filter = new StorageFilter(StorageFilterMode.Whitelist)
        };
        for (int tick = 0; tick < 2; tick++)
        {
            var request = BuildingSettingsUtility.Submit(_entityManager, station, settings);
            _entityManager.AddComponent<WorldUiRequestOwner>(request);
            Simulation.Update(_command);
            Simulation.Update(filters);
            _endCommand.Update();
            Assert.IsTrue(_entityManager.HasComponent<PreparingStationDemolition>(station));
            Assert.AreEqual(0, _entityManager.GetComponentData<WorldUiBuildingCommandResult>(request).AcceptedCount);
            Assert.AreEqual(StorageFilterMode.AllowAll, _entityManager.GetComponentData<StorageFilter>(station).Mode);
            if (tick == 0) _entityManager.DestroyEntity(demolition);
        }
    }

    private Entity Station(int2 position, int slots, int dedicatedSlots = 1)
    {
        Entity station = Entities.CreateStorage(position, new int2(1, 1), slotCount: slots, filter: new StorageFilter(StorageFilterMode.AllowAll));
        TestEntityFactory.SetBuildingIdentity(_entityManager, station, TestBuildingIds.DroneStation);
        _entityManager.AddComponent<DroneStation>(station);
        _entityManager.AddComponentData(station, new DroneStationStorage { DedicatedSlotCount = dedicatedSlots });
        _entityManager.AddComponentData(station, new PlacementStamp(1, 0));
        _entityManager.AddBuffer<DockedDroneElement>(station);
        _entityManager.AddBuffer<DroneChargingPreparationElement>(station);
        _entityManager.AddBuffer<DroneStationReservedSlotElement>(station);
        _entityManager.AddComponentData(station, new PowerSupplyResult { SupplyRatio = 1f, AllocatedEnergy = 1000f });
        _entityManager.AddComponentData(station, new DroneStationNetworkDecision
        {
            RepresentativeStation = station,
            ActivityBounds = new DroneStationActivityBounds { MinX = position.x - 2, MinY = -2, MaxX = position.x + 2, MaxY = 2 }
        });
        return station;
    }

    private Entity Worker(float3 position, float charge)
    {
        Entity worker = _entityManager.CreateEntity(typeof(LocalTransform), typeof(LocalToWorld), typeof(DroneBatteryState));
        _entityManager.SetComponentData(worker, LocalTransform.FromPosition(position));
        _entityManager.SetComponentData(worker, new DroneBatteryState { CurrentCharge = charge });
        var ecb = _end.CreateCommandBuffer();
        Assert.IsTrue(DroneSpawnUtility.TryInitializeWorkerRole(_entityManager, ref ecb, worker, position, 100f, out var error), error);
        _end.Update();
        return worker;
    }

    private Entity Demolish(Entity station)
    {
        Entity request = DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.BuildingDemolition, station, ItemIndex.None);
        Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, request, out var result));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, result.Status);
        return result.Task;
    }

    private void Tick(float dt = 0f)
    {
        _time += dt;
        Simulation.SetDeltaTime(dt, _time);
        Simulation.UpdateAndComplete(_command);
        _endCommand.Update();
        _preparation.Update();
        Simulation.UpdateAndComplete(_building);
        _endBuilding.Update();
        _decision.Update();
        _reservation.Update();
        _execution.Update();
        _apply.Update();
        _end.Update();
    }
    [Test]
    public void ReplanUsesRemainingChargeBeforeReservingBackup()
    {
        Entity source = Station(new int2(-200, 0), 2);
        Entity task = Demolish(source);
        var preparation = _entityManager.GetComponentData<PreparingStationDemolition>(source);
        preparation.Started = true;
        preparation.TotalCount = 1;
        _entityManager.SetComponentData(source, preparation);
        Entity drone = Worker(new float3(.5f, .5f, 0), 5f);
        Entity lost = Station(new int2(10, 0), 1);
        _entityManager.DestroyEntity(lost);
        RegisterDeparted(task, source, lost, drone);
        Entity backup = Station(new int2(20, 0), 1);
        var network = _entityManager.GetComponentData<DroneStationNetworkDecision>(backup);
        network.RepresentativeStation = source;
        _entityManager.SetComponentData(backup, network);
        Tick();
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(backup).IsEmpty);
        Assert.AreEqual(5f, _entityManager.GetComponentData<DroneBatteryState>(drone).CurrentCharge);
        Entity charger = Station(new int2(3, 0), 2);
        bool charged = false;
        for (int i = 0; i < 120 && !Member(task).Finished; i++)
        {
            Tick(10f);
            charged |= _entityManager.HasComponent<DroneDocked>(drone) &&
                _entityManager.GetComponentData<DroneDocked>(drone).Station == charger;
        }
        var member = Member(task);
        Assert.IsTrue(charged, $"stage={member.Stage}, destination={member.Destination}, backup={backup}");
        Assert.IsTrue(member.Finished);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, backup, ItemIndex.Drone));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(backup).IsEmpty);
    }

    [Test]
    public void LostDestinationWithoutChargeCanReturnWhileWaitingForANewReservation()
    {
        Entity source = Station(new int2(-200, 0), 1);
        Entity task = Demolish(source);
        var preparation = _entityManager.GetComponentData<PreparingStationDemolition>(source);
        preparation.Started = true;
        preparation.TotalCount = 1;
        _entityManager.SetComponentData(source, preparation);
        Entity worker = Worker(new float3(.5f, .5f, 0), 0f);
        Entity destination = Station(new int2(3, 0), 2);
        RegisterDeparted(task, source, Entity.Null, worker);
        Tick(.5f);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).IsEmpty);
        Assert.AreEqual(0, _entityManager.GetComponentData<DroneBatteryState>(worker).CurrentCharge);
        Assert.Greater(_entityManager.GetComponentData<LocalTransform>(worker).Position.x, .5f);
        for (int i = 0; i < 120 && !Member(task).Finished; i++) Tick(10f);
        Assert.IsTrue(Member(task).Finished);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, destination, ItemIndex.Drone));
    }

}
