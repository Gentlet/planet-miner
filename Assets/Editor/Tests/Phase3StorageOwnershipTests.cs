using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>
/// 역할·목적: 저장 입출고의 예약·버퍼·Ownership/공간 등록에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: 제한 슬롯과 실물을 준비해 입고 경합·스택 배정·Owner/이동 상태/공간 인덱스의 결과를 검사한다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase3StorageOwnershipTests : EcsWorldTestFixture
{
    private SystemHandle _beltSpatialSyncHandle;
    private SystemHandle _itemSpatialSyncHandle;
    private SystemHandle _buildingSpatialSyncHandle;

    private SystemHandle _buildingInputDecisionHandle;
    private SystemHandle _buildingOutputDecisionHandle;
    private SystemHandle _storageReservationHandle;
    private SystemHandle _storageApplyHandle;
    private SystemHandle _lifecycleHandle;

    [SetUp]
    public override void SetUp()
    {
        base.SetUp();
        ItemConfigInitSystem.InitializeItemRegistry(_entityManager);
        CreateGameplayPrefabDatabases();

        _beltSpatialSyncHandle = _world.GetOrCreateSystem(typeof(BeltSpatialSyncSystem));
        _itemSpatialSyncHandle = _world.GetOrCreateSystem(typeof(ItemSpatialSyncSystem));
        _buildingSpatialSyncHandle = _world.GetOrCreateSystem(typeof(BuildingSpatialSyncSystem));

        _buildingInputDecisionHandle = _world.GetOrCreateSystem(typeof(BuildingItemInputDecisionSystem));
        _buildingOutputDecisionHandle = _world.GetOrCreateSystem(typeof(StorageItemOutputDecisionSystem));
        _storageReservationHandle = _world.GetOrCreateSystem(typeof(BuildingStorageInputReservationSystem));
        _storageApplyHandle = _world.GetOrCreateSystem(typeof(BuildingItemStorageApplySystem));
        _lifecycleHandle = _world.GetOrCreateSystem(typeof(ItemLifecycleApplySystem));
    }

    private Entity CreateStorage(int2 position, int2 size, int slotCount = 8, StorageFilter? filter = null)
        => Entities.CreateStorage(position, size, DirectionEnum.Up, slotCount, filter);

    private Entity CreateBelt(int2 position, DirectionEnum direction, float speed = 2.0f)
        => Entities.CreateBelt(position, direction, speed);

    private Entity CreateBeltItem(int2 position, DirectionEnum direction, float progress, ItemTypeEnum itemType = ItemTypeEnum.Iron_Ore)
        => Entities.CreateBeltItem(position, direction, progress, 0.0f, itemType);

    private void SyncAllSpatialIndices()
    {
        // 월드 아이템의 생성/삭제와 공간 인덱스 갱신 경계를 구분한다. 각 맵의 Fence 완료 뒤 조회한다.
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

    [Test]
    public void Test01_BeltItem_DepositToStorage_SuccessfulOwnershipTransfer()
    {
        // [시나리오]
        // (0,0)에 우향 벨트, (1,0)에 1x1 창고(SlotCount=4) 배치.
        // 벨트 끝(Progress = 0.999f)에 있는 아이템의 입고를 검사한다.
        // InputDecision과 Reservation 뒤에 StorageApply와 ItemLifecycleApply를 실행한다.
        // EndBuilding에서 아이템 삭제를 공개한 뒤 공간 인덱스를 갱신한다.
        var belt = CreateBelt(new int2(0, 0), DirectionEnum.Right);
        var storage = CreateStorage(new int2(1, 0), new int2(1, 1), slotCount: 4);
        var item = CreateBeltItem(new int2(0, 0), DirectionEnum.Right, 0.999f, ItemTypeEnum.Iron_Ore);

        SyncAllSpatialIndices();

        // 1. BuildingDecisionGroup: BuildingItemInputDecisionSystem 실행
        _buildingInputDecisionHandle.Update(_world.Unmanaged);

        var decision = _entityManager.GetComponentData<BuildingItemInputDecision>(item);
        Assert.IsTrue(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(item), "입고 판정 컴포넌트 활성화 필요");
        Assert.IsTrue(decision.CanDeposit, "입고 적합 판정이어야 함");
        Assert.AreEqual(storage, decision.TargetBuilding, "대상 창고 일치");
        Assert.AreEqual(-1, decision.TargetSlotIndex, "Reservation 전에는 -1이어야 함");

        // 2. BuildingReservationGroup: BuildingStorageInputReservationSystem 실행
        _storageReservationHandle.Update(_world.Unmanaged);

        decision = _entityManager.GetComponentData<BuildingItemInputDecision>(item);
        Assert.AreEqual(0, decision.TargetSlotIndex, "빈 창고이므로 0번 슬롯 배정 성공");

        // 3. BuildingStateApplyGroup: BuildingItemStorageApplySystem 실행
        _storageApplyHandle.Update(_world.Unmanaged);

        var slots = _entityManager.GetBuffer<StorageSlotElement>(storage);
        Assert.AreEqual(ItemTypeEnum.Iron_Ore, slots[0].ItemType);
        Assert.AreEqual(1, slots[0].Quantity);
        Assert.IsTrue(_entityManager.IsComponentEnabled<DestroyItemRequest>(item));
        CommitInventory();
        Assert.IsFalse(_entityManager.Exists(item));

        SyncAllSpatialIndices();
        var index = _entityManager.CreateEntityQuery(typeof(ItemSpatialIndex)).GetSingleton<ItemSpatialIndex>();
        Assert.AreEqual(0, index.CountItemsAt(int2.zero));
    }

    [Test]
    public void Output_UsesLowestSlotAndMaterializesAtBeltEntrance()
    {
        var storage = CreateStorage(new int2(1, 0), new int2(1), slotCount: 2);
        CreateBelt(new int2(2, 0), DirectionEnum.Right);
        Entities.CreateStoredItem(storage, ItemTypeEnum.Copper_Ore, 0);
        Entities.CreateStoredItem(storage, ItemTypeEnum.Iron_Ore, 1);
        Entities.CreateStoredItem(storage, ItemTypeEnum.Copper_Ore, 0);
        SyncAllSpatialIndices();

        _buildingOutputDecisionHandle.Update(_world.Unmanaged);
        var decision = _entityManager.GetComponentData<BuildingItemOutputDecision>(storage);
        Assert.IsTrue(decision.CanOutput);
        Assert.AreEqual(0, decision.SourceSlotIndex);
        Assert.AreEqual(ItemTypeEnum.Copper_Ore, decision.ItemType);
        _storageApplyHandle.Update(_world.Unmanaged);
        CommitInventory();

        using var worldItems = _entityManager.CreateEntityQuery(typeof(ItemIdentity), typeof(GridPosition));
        var item = worldItems.GetSingletonEntity();
        Assert.AreEqual(ItemTypeEnum.Copper_Ore, _entityManager.GetComponentData<ItemIdentity>(item).Type);
        Assert.AreEqual(new int2(2, 0), _entityManager.GetComponentData<GridPosition>(item).Value);
        Assert.AreEqual(0f, _entityManager.GetComponentData<BeltMovementState>(item).Progress);
        Assert.IsTrue(_entityManager.IsComponentEnabled<BeltMovementState>(item));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, storage, ItemTypeEnum.Copper_Ore));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, storage, ItemTypeEnum.Iron_Ore));
    }

    private void CommitInventory()
    {
        Simulation.UpdateAndComplete(_lifecycleHandle);
        Simulation.Playback(_world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>());
    }

    [Test]
    public void Test03_MultipleBeltItems_ContentionOnSingleRemainingSlot_OnlyOneReserved()
    {
        // [시나리오]
        // 잔여 슬롯이 1개(SlotCount = 1)뿐인 창고에 2개의 벨트 아이템(좌/우 벨트 끝)이 동시에 입고를 시도.
        // Reservation 시스템이 슬롯 경합을 직렬화하여 1개만 슬롯 0을 선점하고, 나머지 1개는 만석으로 거부(대기)되어야 함.
        var storage = CreateStorage(new int2(1, 1), new int2(1, 1), slotCount: 1);

        // 왼쪽 벨트(0,1 -> 우향)와 아래쪽 벨트(1,0 -> 상향)
        CreateBelt(new int2(0, 1), DirectionEnum.Right);
        CreateBelt(new int2(1, 0), DirectionEnum.Up);

        var item1 = CreateBeltItem(new int2(0, 1), DirectionEnum.Right, 0.999f, ItemTypeEnum.Iron_Ore);
        var item2 = CreateBeltItem(new int2(1, 0), DirectionEnum.Up, 0.999f, ItemTypeEnum.Copper_Ore);

        SyncAllSpatialIndices();

        // 1. BuildingDecisionGroup 실행: 둘 다 입고 가능 판정 (TargetSlotIndex = -1)
        _buildingInputDecisionHandle.Update(_world.Unmanaged);

        Assert.IsTrue(_entityManager.GetComponentData<BuildingItemInputDecision>(item1).CanDeposit);
        Assert.IsTrue(_entityManager.GetComponentData<BuildingItemInputDecision>(item2).CanDeposit);

        // 2. BuildingReservationGroup 실행: 슬롯 경합 해결
        _storageReservationHandle.Update(_world.Unmanaged);

        var d1 = _entityManager.GetComponentData<BuildingItemInputDecision>(item1);
        var d2 = _entityManager.GetComponentData<BuildingItemInputDecision>(item2);
        bool e1 = _entityManager.IsComponentEnabled<BuildingItemInputDecision>(item1);
        bool e2 = _entityManager.IsComponentEnabled<BuildingItemInputDecision>(item2);

        // 정확히 하나만 배정 성공(Slot 0)하고, 다른 하나는 실패(CanDeposit=false, Enabled=false)해야 함
        int successCount = 0;
        int failCount = 0;

        if (e1 && d1.CanDeposit && d1.TargetSlotIndex == 0) successCount++;
        else failCount++;

        if (e2 && d2.CanDeposit && d2.TargetSlotIndex == 0) successCount++;
        else failCount++;

        Assert.AreEqual(1, successCount, "정확히 1개의 아이템만 슬롯 0을 선점해야 함");
        Assert.AreEqual(1, failCount, "경합에서 밀린 1개의 아이템은 배정 실패 처리되어야 함");

        // 3. BuildingStateApplyGroup 실행
        _storageApplyHandle.Update(_world.Unmanaged);
        CommitInventory();

        var buffer = _entityManager.GetBuffer<StorageSlotElement>(storage);
        Assert.AreEqual(1, buffer.Length, "창고 버퍼에는 선점된 1개의 아이템만 수납되어야 함");
    }

    [Test]
    public void Test04_StackMerging_And_NewSlotAllocation()
    {
        // [시나리오]
        // 창고 SlotCount = 2, 품목별 스택 한도는 준비한 ItemConfigElement를 따른다.
        // Slot 0에 이미 Iron_Ore 1개가 있는 상태.
        // 추가로 Iron_Ore 1개(item1)와 Copper_Ore 1개(item2)가 동시에 입고를 시도:
        // - item1(Iron_Ore)은 Slot 0의 기존 스택(여유 있음)에 합쳐져 Slot 0 배정.
        // - item2(Copper_Ore)는 타입이 다르므로 비어 있는 Slot 1에 신규 배정.
        var storage = CreateStorage(new int2(1, 0), new int2(1, 1), slotCount: 2);
        var belt = CreateBelt(new int2(0, 0), DirectionEnum.Right);

        Entities.CreateStoredItem(storage, ItemTypeEnum.Iron_Ore);

        // 유입 아이템 2개 (item1: Iron_Ore, item2: Copper_Ore)
        var item1 = CreateBeltItem(new int2(0, 0), DirectionEnum.Right, 0.999f, ItemTypeEnum.Iron_Ore);
        var item2 = CreateBeltItem(new int2(0, 0), DirectionEnum.Right, 0.999f, ItemTypeEnum.Copper_Ore);

        // 직접 Decision을 CanDeposit = true, TargetBuilding = storage로 세팅
        _entityManager.SetComponentData(item1, new BuildingItemInputDecision(storage, true, -1));
        _entityManager.SetComponentEnabled<BuildingItemInputDecision>(item1, true);

        _entityManager.SetComponentData(item2, new BuildingItemInputDecision(storage, true, -1));
        _entityManager.SetComponentEnabled<BuildingItemInputDecision>(item2, true);

        // Reservation 실행
        _storageReservationHandle.Update(_world.Unmanaged);

        var d1 = _entityManager.GetComponentData<BuildingItemInputDecision>(item1);
        var d2 = _entityManager.GetComponentData<BuildingItemInputDecision>(item2);

        Assert.AreEqual(0, d1.TargetSlotIndex, "Iron_Ore는 기존 Iron_Ore가 있는 Slot 0에 스택 병합 배정");
        Assert.AreEqual(1, d2.TargetSlotIndex, "Copper_Ore는 새로운 빈 슬롯인 Slot 1에 신규 배정");

        // Apply 실행
        _storageApplyHandle.Update(_world.Unmanaged);
        CommitInventory();

        var inventory = _entityManager.GetBuffer<StorageSlotElement>(storage);
        Assert.AreEqual(new StorageSlotElement(ItemTypeEnum.Iron_Ore, 2), inventory[0]);
        Assert.AreEqual(new StorageSlotElement(ItemTypeEnum.Copper_Ore, 1), inventory[1]);
    }
}
