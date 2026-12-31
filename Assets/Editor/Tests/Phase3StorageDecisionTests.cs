using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: 벨트 이동과 건물 입출고 판단의 연결에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: 동기화된 창고/벨트/아이템 맵으로 후보·다중 타일 필터·정체 재개를 검사한다. 후보와 실제 StateApply 인계는 구분한다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase3StorageDecisionTests : EcsWorldTestFixture
{
    private SystemHandle _beltSpatialSyncHandle;
    private SystemHandle _itemSpatialSyncHandle;
    private SystemHandle _buildingSpatialSyncHandle;
    private SystemHandle _beltMovementDecisionHandle;
    private SystemHandle _buildingInputDecisionHandle;
    private SystemHandle _buildingOutputDecisionHandle;

    [SetUp]
    public override void SetUp()
    {
        base.SetUp();

        _beltSpatialSyncHandle = _world.GetOrCreateSystem(typeof(BeltSpatialSyncSystem));
        _itemSpatialSyncHandle = _world.GetOrCreateSystem(typeof(ItemSpatialSyncSystem));
        _buildingSpatialSyncHandle = _world.GetOrCreateSystem(typeof(BuildingSpatialSyncSystem));

        _beltMovementDecisionHandle = _world.GetOrCreateSystem(typeof(BeltMovementDecisionSystem));
        _buildingInputDecisionHandle = _world.GetOrCreateSystem(typeof(BuildingItemInputDecisionSystem));
        _buildingOutputDecisionHandle = _world.GetOrCreateSystem(typeof(StorageItemOutputDecisionSystem));
    }

    private Entity CreateStorage(int2 position, int2 size, DirectionEnum direction = DirectionEnum.Up, StorageFilter? filter = null)
        => Entities.CreateStorage(position, size, direction, slotCount: 8, filter: filter);

    private void CreateStoredItem(Entity storageEntity, ItemIndex itemType, int slotIndex)
        => Entities.CreateStoredItem(storageEntity, itemType, slotIndex);

    private Entity CreateBelt(int2 position, DirectionEnum direction, float speed = 2.0f)
        => Entities.CreateBelt(position, direction, speed);

    private Entity CreateBeltItem(int2 position, DirectionEnum direction, float progress, ItemIndex? itemType = null)
        => Entities.CreateBeltItem(position, direction, progress, 0.0f, itemType ?? ItemIndex.Iron_Ore);

    private void SyncAllSpatialIndices()
    {
        // 각 맵 Writer fence를 완료해 메인 스레드와 다음 판단이 같은 동기화 입력을 읽게 한다.
        _beltSpatialSyncHandle.Update(_world.Unmanaged);
        var beltFence = _world.EntityManager.CreateEntityQuery(typeof(BeltSpatialIndexFence)).GetSingletonRW<BeltSpatialIndexFence>();
        beltFence.ValueRW.State.Complete();

        _itemSpatialSyncHandle.Update(_world.Unmanaged);
        var itemFence = _world.EntityManager.CreateEntityQuery(typeof(ItemSpatialIndexFence)).GetSingletonRW<ItemSpatialIndexFence>();
        itemFence.ValueRW.State.Complete();

        _buildingSpatialSyncHandle.Update(_world.Unmanaged);
        var buildingFence = _world.EntityManager.CreateEntityQuery(typeof(BuildingSpatialIndexFence)).GetSingletonRW<BuildingSpatialIndexFence>();
        buildingFence.ValueRW.State.Complete();
    }

    private void RunDecisionPhase(float deltaTime = 0.05f)
    {
        _world.SetTime(new Unity.Core.TimeData(0.1, deltaTime));
        SyncAllSpatialIndices();

        _beltMovementDecisionHandle.Update(_world.Unmanaged);
        ref var beltState = ref _world.Unmanaged.ResolveSystemStateRef(_beltMovementDecisionHandle);
        beltState.Dependency.Complete();

        _buildingInputDecisionHandle.Update(_world.Unmanaged);
        ref var inputState = ref _world.Unmanaged.ResolveSystemStateRef(_buildingInputDecisionHandle);
        inputState.Dependency.Complete();

        _buildingOutputDecisionHandle.Update(_world.Unmanaged);
        ref var outputState = ref _world.Unmanaged.ResolveSystemStateRef(_buildingOutputDecisionHandle);
        outputState.Dependency.Complete();
    }

    [TestCase(false, false, false)]
    [TestCase(true, false, true)]
    [TestCase(true, true, false)]
    public void FuelOutputRequiresSlotPermissionAndNoStationDemolition(bool beltOutput, bool preparing, bool expected)
    {
        var building = CreateStorage(int2.zero, new int2(1, 1));
        _entityManager.AddComponentData(building, new FuelStorageSlots { Start = 7, Count = 1, BeltOutput = beltOutput });
        CreateStoredItem(building, ItemIndex.Coal, 7);
        CreateBelt(new int2(0, -1), DirectionEnum.Down);
        if (preparing)
        {
            _entityManager.AddComponent<PreparingStationDemolition>(building);
        }

        _entityManager.SetComponentEnabled<BuildingItemOutputDecision>(building, true);
        _entityManager.SetComponentData(building, new BuildingItemOutputDecision(true, ItemIndex.Iron, int2.zero));
        RunDecisionPhase();
        Assert.AreEqual(expected, _entityManager.IsComponentEnabled<BuildingItemOutputDecision>(building));
        var decision = _entityManager.GetComponentData<BuildingItemOutputDecision>(building);
        Assert.AreEqual(expected, decision.CanOutput);
        if (expected)
        {
            Assert.AreEqual(ItemIndex.Coal, decision.ItemType);
            Assert.AreEqual(7, decision.SourceSlotIndex);
            Assert.IsFalse(decision.FromProduct);
        }
    }

    [Test]
    public void MinerUsesActualProductSlotBeforeStoredInventory()
    {
        var miner = CreateStorage(int2.zero, new int2(1, 1));
        _entityManager.AddComponentData(miner, new MinerState(1f));
        CreateStoredItem(miner, ItemIndex.Coal, 3);
        _entityManager.AddBuffer<ProductSlotElement>(miner).Add(new ProductSlotElement(0, ItemIndex.Iron_Ore, 1));
        CreateBelt(new int2(0, -1), DirectionEnum.Down);
        var products = _world.GetOrCreateSystem<ProductItemOutputDecisionSystem>();
        RunDecisionPhase();
        Simulation.UpdateAndComplete(products);
        var decision = _entityManager.GetComponentData<BuildingItemOutputDecision>(miner);
        Assert.IsTrue(decision.CanOutput && decision.FromProduct);
        Assert.AreEqual(0, decision.SourceSlotIndex);
        Assert.AreEqual(ItemIndex.Iron_Ore, decision.ItemType);

        _entityManager.GetBuffer<ProductSlotElement>(miner).Clear();
        Simulation.UpdateAndComplete(products);
        decision = _entityManager.GetComponentData<BuildingItemOutputDecision>(miner);
        Assert.IsTrue(decision.CanOutput);
        Assert.IsFalse(decision.FromProduct);
        Assert.AreEqual(3, decision.SourceSlotIndex);
        Assert.AreEqual(ItemIndex.Coal, decision.ItemType);
    }

    [TestCase(49, true)]
    [TestCase(50, false)]
    public void Station_DroneBeltIntakeUsesDedicatedRoom_AndOutputSkipsDrone(int storedDrones, bool admitted)
    {
        ItemConfigInitSystem.InitializeItemRegistry(_entityManager);
        Entity station = CreateStorage(new int2(1, 0), new int2(1, 1));
        _entityManager.SetComponentData(station, new Storage(2));
        _entityManager.GetBuffer<StorageSlotElement>(station).Resize(2, Unity.Collections.NativeArrayOptions.ClearMemory);
        _entityManager.AddComponentData(station, new DroneStationStorage { DedicatedSlotCount = 1 });
        _entityManager.AddBuffer<DockedDroneElement>(station);
        for (int i = 0; i < storedDrones; i++) CreateStoredItem(station, ItemIndex.Drone, 1);
        CreateStoredItem(station, ItemIndex.Iron, 0);
        CreateStoredItem(station, ItemIndex.Iron, 0);
        CreateBelt(int2.zero, DirectionEnum.Right);
        CreateBelt(new int2(1, -1), DirectionEnum.Down);
        Entity incoming = CreateBeltItem(int2.zero, DirectionEnum.Right, 1f, ItemIndex.Drone);
        RunDecisionPhase();
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BuildingStorageInputReservationSystem>());
        Assert.AreEqual(admitted, _entityManager.IsComponentEnabled<BuildingItemInputDecision>(incoming));
        if (admitted) Assert.AreEqual(1, _entityManager.GetComponentData<BuildingItemInputDecision>(incoming).TargetSlotIndex);
        Assert.AreEqual(ItemIndex.Iron, _entityManager.GetComponentData<BuildingItemOutputDecision>(station).ItemType);
    }

    [Test]
    public void Station_OrdinaryIntakeCannotUseEmptyDroneDedicatedSlot()
    {
        ItemConfigInitSystem.InitializeItemRegistry(_entityManager);
        Entity station = CreateStorage(new int2(1, 0), new int2(1, 1));
        _entityManager.SetComponentData(station, new Storage(2));
        _entityManager.GetBuffer<StorageSlotElement>(station).Resize(2, Unity.Collections.NativeArrayOptions.ClearMemory);
        _entityManager.AddComponentData(station, new DroneStationStorage { DedicatedSlotCount = 1 });
        _entityManager.AddBuffer<DockedDroneElement>(station);
        for (int i = 0; i < 100; i++) CreateStoredItem(station, ItemIndex.Iron, 0);
        CreateBelt(int2.zero, DirectionEnum.Right);
        Entity incoming = CreateBeltItem(int2.zero, DirectionEnum.Right, 1f, ItemIndex.Copper);
        RunDecisionPhase();
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BuildingStorageInputReservationSystem>());
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(incoming));
    }

    [Test]
    public void StorageTransportDirectionsAreIndependent([Range(-1, 15)] int mask)
    {
        var config = new BuildingConfigElement
        {
            BuildingId = TestBuildingIds.Storage,
            ItemStorage = new BuildingItemStorageConfig { IsPresent = true, Slots = 2 }
        };
        // -1은 설정 생략이며 네 경로가 모두 열린 기본 창고와 결과가 같다.
        if (mask >= 0)
        {
            config.ItemIO = new BuildingItemIOConfig
            {
                IsPresent = true, BeltInput = (mask & 1) != 0, DroneInput = (mask & 2) != 0,
                BeltOutput = (mask & 4) != 0, DroneOutput = (mask & 8) != 0
            };
        }
        var storage = _entityManager.CreateEntity(typeof(BuildingIdentity), typeof(BuildingFootprint),
            typeof(GridPosition), typeof(Direction));
        _entityManager.SetComponentData(storage, new BuildingIdentity(config.BuildingId));
        _entityManager.SetComponentData(storage, new BuildingFootprint(new int2(1, 1)));
        _entityManager.SetComponentData(storage, new GridPosition(new int2(1, 0)));
        _entityManager.SetComponentData(storage, new Direction(DirectionEnum.Up));
        var ecb = new EntityCommandBuffer(Unity.Collections.Allocator.Temp);
        try
        {
            BuildingLifecycleUtility.AttachConfiguredFeatures(ref ecb, storage, config, DirectionEnum.Up);
            ecb.Playback(_entityManager);
        }
        finally
        {
            ecb.Dispose();
        }

        CreateBelt(int2.zero, DirectionEnum.Right);
        var item = CreateBeltItem(int2.zero, DirectionEnum.Right, 1f);
        RunDecisionPhase();
        Assert.AreEqual((mask & 1) != 0, _entityManager.IsComponentEnabled<BuildingItemInputDecision>(item));
        Assert.AreEqual((mask & 4) != 0, _entityManager.HasComponent<BuildingItemOutputDecision>(storage));
        var task = new DroneLogisticsTask { Target = storage, Kind = DroneLogisticsTaskKindEnum.StorageImport };
        Assert.AreEqual((mask & 2) != 0, DroneTransportEndpointUtility.IsTarget(_entityManager, task));
        task.Kind = DroneLogisticsTaskKindEnum.StorageExport;
        Assert.AreEqual((mask & 8) != 0, DroneTransportEndpointUtility.IsTarget(_entityManager, task));
    }

    [Test]
    public void Test01_BeltMovement_To_BuildingInput_PipelineIntegration()
    {
        // 1. Arrange: Belt at (0, 0) pointing Right towards Storage at (1, 0).
        CreateBelt(new int2(0, 0), DirectionEnum.Right);
        var storage = CreateStorage(new int2(1, 0), new int2(1, 1));

        // Item moving mid-belt at progress 0.6f
        var item = CreateBeltItem(new int2(0, 0), DirectionEnum.Right, 0.6f, ItemIndex.Iron_Ore);

        // 2. Act: Step 1 - mid-belt movement decision
        RunDecisionPhase();

        // Assert Step 1: Planned progress to reach tile end (1.0 - 0.6 = 0.4), but InputDecision is NOT active yet
        var beltDecision = _entityManager.GetComponentData<BeltMovementDecision>(item);
        Assert.Greater(beltDecision.PlannedProgress, 0.0f);
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(item), "InputDecision should remain disabled while moving mid-belt.");

        // 3. Act: Step 2 - Item reaches end of belt (progress = 1.0f)
        _entityManager.SetComponentData(item, new BeltMovementState(1.0f));
        RunDecisionPhase();

        // Assert Step 2: Belt is blocked at tile end, and BuildingInputDecision activates with CanDeposit = true!
        beltDecision = _entityManager.GetComponentData<BeltMovementDecision>(item);
        Assert.IsTrue(beltDecision.IsBlocked, "Item should be blocked at belt end.");

        Assert.IsTrue(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(item), "InputDecision should activate at belt end.");
        var inputDecision = _entityManager.GetComponentData<BuildingItemInputDecision>(item);
        Assert.AreEqual(storage, inputDecision.TargetBuilding);
        Assert.IsTrue(inputDecision.CanDeposit);
        Assert.AreEqual(-1, inputDecision.TargetSlotIndex);
    }

    [Test]
    public void Test02_MultipleOutwardBelts_AlternatingOutput_Pipeline()
    {
        // 1. Arrange: 2x2 Storage at (0, 0) with 2 stored items.
        // Belt 1: (2, 0) pointing Right (East output)
        // Belt 2: (0, 2) pointing Up (North output)
        var storage = CreateStorage(new int2(0, 0), new int2(2, 2));
        CreateStoredItem(storage, ItemIndex.Iron_Ore, slotIndex: 0);
        CreateStoredItem(storage, ItemIndex.Copper_Ore, slotIndex: 1);

        CreateBelt(new int2(2, 0), DirectionEnum.Right);
        CreateBelt(new int2(0, 2), DirectionEnum.Up);

        // 2. Act: Tick 1 - First output decision
        RunDecisionPhase();

        // Assert Tick 1: Belt 1 (2, 0) is chosen first for FIFO item1
        Assert.IsTrue(_entityManager.IsComponentEnabled<BuildingItemOutputDecision>(storage));
        var outputDecision = _entityManager.GetComponentData<BuildingItemOutputDecision>(storage);
        Assert.IsTrue(outputDecision.CanOutput);
        Assert.AreEqual(ItemIndex.Iron_Ore, outputDecision.ItemType);
        Assert.AreEqual(new int2(2, 0), outputDecision.TargetBeltPosition);

        // 3. Simulate Tick 2: Item 1 has been placed at entrance of Belt 1 (progress = 0.0f)
        // And item 1 is removed from storage buffer (simulating ownership transfer)
        var buffer = _entityManager.GetBuffer<StorageSlotElement>(storage);
        buffer[0] = default;

        var worldItem1 = CreateBeltItem(new int2(2, 0), DirectionEnum.Right, 0.0f, ItemIndex.Iron_Ore);

        // Act: Tick 2 - Output decision for item 2
        RunDecisionPhase();

        // Assert Tick 2: Belt 1 is blocked at entrance (progress 0.0f < 0.25f), so system automatically alternates to Belt 2 (0, 2)!
        Assert.IsTrue(_entityManager.IsComponentEnabled<BuildingItemOutputDecision>(storage));
        outputDecision = _entityManager.GetComponentData<BuildingItemOutputDecision>(storage);
        Assert.IsTrue(outputDecision.CanOutput);
        Assert.AreEqual(ItemIndex.Copper_Ore, outputDecision.ItemType);
        Assert.AreEqual(new int2(0, 2), outputDecision.TargetBeltPosition, "Should naturally alternate to the second available belt.");
    }

    [Test]
    public void Test03_MultiTileBuilding_MultipleArrivals_FilteredDecision()
    {
        // 1. Arrange: 2x2 Storage at (1, 1).
        // Occupied cells: (1, 1), (2, 1), (1, 2), (2, 2).
        // Filter: Whitelist, only Iron_Ore allowed.
        var filter = new StorageFilter(StorageFilterMode.Whitelist);
        filter.Mask.Set((int)ItemIndex.Iron_Ore, true);
        var storage = CreateStorage(new int2(1, 1), new int2(2, 2), filter: filter);

        // Inward belt 1: at (0, 1) pointing Right -> enters storage cell (1, 1) with Iron_Ore (Allowed)
        CreateBelt(new int2(0, 1), DirectionEnum.Right);
        var allowedItem = CreateBeltItem(new int2(0, 1), DirectionEnum.Right, 1.0f, ItemIndex.Iron_Ore);

        // Inward belt 2: at (1, 3) pointing Down -> enters storage cell (1, 2) with Coal (Blocked by filter)
        CreateBelt(new int2(1, 3), DirectionEnum.Down);
        var blockedItem = CreateBeltItem(new int2(1, 3), DirectionEnum.Down, 1.0f, ItemIndex.Coal);

        // 2. Act
        RunDecisionPhase();

        // 3. Assert: Both items detect the same 2x2 storage, but decision branches based on filter!
        Assert.IsTrue(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(allowedItem));
        var decisionAllowed = _entityManager.GetComponentData<BuildingItemInputDecision>(allowedItem);
        Assert.AreEqual(storage, decisionAllowed.TargetBuilding);
        Assert.IsTrue(decisionAllowed.CanDeposit, "Iron_Ore must be allowed by whitelist filter.");

        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(blockedItem));
        var decisionBlocked = _entityManager.GetComponentData<BuildingItemInputDecision>(blockedItem);
        Assert.AreEqual(Entity.Null, decisionBlocked.TargetBuilding, "Rejected candidates clear their previous target.");
        Assert.IsFalse(decisionBlocked.CanDeposit, "Coal must be blocked by whitelist filter.");
    }

    [Test]
    public void Test04_OutwardBeltCongestion_ResolvesAndResumesOutput()
    {
        // 1. Arrange: Storage at (0, 0) with 1 item. Outward belt at (1, 0) pointing Right.
        var storage = CreateStorage(new int2(0, 0), new int2(1, 1));
        CreateStoredItem(storage, ItemIndex.Iron_Ore, slotIndex: 0);
        CreateBelt(new int2(1, 0), DirectionEnum.Right);

        // Another world item on the belt is jamming the entrance (progress = 0.05f < 0.25f ItemSpacing)
        var aheadItem = CreateBeltItem(new int2(1, 0), DirectionEnum.Right, 0.05f);

        // 2. Act: Step 1 - Jammed entrance
        RunDecisionPhase();

        // Assert Step 1: Cannot output due to congestion
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemOutputDecision>(storage), "Output should be disabled when entrance is congested.");

        // 3. Act: Step 2 - Ahead item advances down the belt (progress = 0.4f >= 0.25f ItemSpacing)
        _entityManager.SetComponentData(aheadItem, new BeltMovementState(0.4f));
        RunDecisionPhase();

        // Assert Step 2: Entrance cleared! Output decision automatically activates and targets belt
        Assert.IsTrue(_entityManager.IsComponentEnabled<BuildingItemOutputDecision>(storage), "Output should resume when entrance is cleared.");
        var outputDecision = _entityManager.GetComponentData<BuildingItemOutputDecision>(storage);
        Assert.IsTrue(outputDecision.CanOutput);
        Assert.AreEqual(ItemIndex.Iron_Ore, outputDecision.ItemType);
        Assert.AreEqual(new int2(1, 0), outputDecision.TargetBeltPosition);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void RotatedBeltReversesInputAndOutputBeforeSpatialSync(bool product)
    {
        EnsureItemConfig();
        CreateGameplayPrefabDatabases();
        Entity building = CreateStorage(int2.zero, new int2(1, 1));
        if (product)
            _entityManager.AddBuffer<ProductSlotElement>(building).Add(new ProductSlotElement(0, ItemIndex.Iron, 1));
        else
            CreateStoredItem(building, ItemIndex.Iron, 0);
        int2 cell = new int2(1, 0);
        Entity belt = CreateBelt(cell, DirectionEnum.Up);
        Entity item = CreateBeltItem(cell, DirectionEnum.Right, 1f);
        SyncAllSpatialIndices();
        var output = product ? _world.GetOrCreateSystem<ProductItemOutputDecisionSystem>() : _buildingOutputDecisionHandle;
        _entityManager.SetComponentData(belt, new Direction(DirectionEnum.Left));
        Simulation.UpdateAndComplete(_buildingInputDecisionHandle);
        Assert.AreEqual(building, _entityManager.GetComponentData<BuildingItemInputDecision>(item).TargetBuilding);
        Simulation.UpdateAndComplete(output);
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemOutputDecision>(building));
        _entityManager.SetComponentData(belt, new Direction(DirectionEnum.Right));
        Simulation.UpdateAndComplete(_buildingInputDecisionHandle);
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(item));
        Simulation.UpdateAndComplete(output);
        Assert.AreEqual(cell, _entityManager.GetComponentData<BuildingItemOutputDecision>(building).TargetBeltPosition);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BeltDestinationReservationSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BuildingItemStorageApplySystem>());
        _world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>().Update();
        using var beltItems = _entityManager.CreateEntityQuery(typeof(ItemIdentity), typeof(BeltMovementState), typeof(Direction));
        using var actual = beltItems.ToEntityArray(Unity.Collections.Allocator.Temp);
        Assert.AreEqual(2, actual.Length);
        var spawned = actual[0] == item ? actual[1] : actual[0];
        Assert.AreEqual(cell, _entityManager.GetComponentData<GridPosition>(spawned).Value);
        Assert.AreEqual(DirectionEnum.Right, _entityManager.GetComponentData<Direction>(spawned).dir);
        Assert.AreEqual(new float3(.5f, 0f, 0f), _entityManager.GetComponentData<Unity.Transforms.LocalTransform>(spawned).Position);
    }

}
