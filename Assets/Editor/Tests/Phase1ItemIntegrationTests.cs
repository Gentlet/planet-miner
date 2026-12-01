using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;

/// <summary>
/// 역할·목적: 아이템 생성·이동·수납·방출·삭제의 상태 연결에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: 프리팹 DB/요청/소유자를 준비해 Lifecycle/Ownership→ECB→SpatialSync의 실물·버퍼·인덱스와 Destroy 경합을 검사한다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase1ItemIntegrationTests : EcsWorldTestFixture
{
    private SystemHandle _lifecycleHandle;
    private SystemHandle _spatialSyncHandle;
    private EndBuildingEntityCommandBufferSystem _endStateApplyEcb;
    private WorldInvariantValidationSystem _invariantValidationSystem;

    [SetUp]
    public override void SetUp()
    {
        base.SetUp();
        CreateGameplayPrefabDatabases();
        ItemConfigInitSystem.InitializeItemRegistry(_entityManager);

        _lifecycleHandle = _world.GetOrCreateSystem(typeof(ItemLifecycleApplySystem));
        _spatialSyncHandle = _world.GetOrCreateSystem(typeof(ItemSpatialSyncSystem));
        _endStateApplyEcb = _world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
        _invariantValidationSystem = _world.GetOrCreateSystemManaged<WorldInvariantValidationSystem>();
    }

    private void UpdateStateApplyPhase()
    {
        // 생성/소유권 기록 뒤 ECB를 재생하고 공간 등록은 후속 Synchronization에서 검사한다.
        _lifecycleHandle.Update(_world.Unmanaged);
        _endStateApplyEcb.Update();
    }

    private void UpdateSynchronizationPhase()
    {
        _spatialSyncHandle.Update(_world.Unmanaged);
        _invariantValidationSystem.Update();
    }

    [Test]
    public void Test01_SpawnItem_CreatesEntityAndInitializesComponents()
    {
        // Arrange
        var reqEntity = _entityManager.CreateEntity(typeof(SpawnItemRequest));
        _entityManager.SetComponentData(reqEntity, new SpawnItemRequest
        {
            ItemType = ItemTypeEnum.Iron_Ore,
            Position = new int2(10, 20),
            TargetOwner = Entity.Null
        });

        // Act
        UpdateStateApplyPhase();
        UpdateSynchronizationPhase();

        // Assert: 요청 엔티티 소멸 및 아이템 엔티티 생성 확인
        Assert.IsFalse(_entityManager.Exists(reqEntity), "SpawnItemRequest entity should be consumed and destroyed.");

        var query = _entityManager.CreateEntityQuery(typeof(ItemIdentity), typeof(GridPosition));
        Assert.AreEqual(1, query.CalculateEntityCount(), "Exactly 1 item entity should be created.");

        var item = query.GetSingletonEntity();
        Assert.AreEqual(ItemTypeEnum.Iron_Ore, _entityManager.GetComponentData<ItemIdentity>(item).Type);
        Assert.AreEqual(new int2(10, 20), _entityManager.GetComponentData<GridPosition>(item).Value);
        Assert.IsTrue(_entityManager.HasComponent<ItemIdentity>(item));
        Assert.IsFalse(_entityManager.IsComponentEnabled<DestroyItemRequest>(item));
        Assert.IsFalse(_entityManager.HasComponent<DisableRendering>(item));

        var spatialIndex = _entityManager.CreateEntityQuery(typeof(ItemSpatialIndex)).GetSingleton<ItemSpatialIndex>();
        Assert.AreEqual(1, spatialIndex.CountItemsAt(new int2(10, 20)));
        Assert.IsTrue(spatialIndex.TryGetFirstItem(new int2(10, 20), out var indexedItem, out _));
        Assert.AreEqual(item, indexedItem);
    }

    [Test]
    public void Test03_ItemMovement_UpdatesSpatialIndex()
    {
        // Arrange
        var reqEntity = _entityManager.CreateEntity(typeof(SpawnItemRequest));
        _entityManager.SetComponentData(reqEntity, new SpawnItemRequest
        {
            ItemType = ItemTypeEnum.Coal,
            Position = new int2(1, 1),
            TargetOwner = Entity.Null
        });
        UpdateStateApplyPhase();
        UpdateSynchronizationPhase();

        var item = _entityManager.CreateEntityQuery(typeof(ItemIdentity)).GetSingletonEntity();

        // Act: 이동 (GridPosition 변경 후 SynchronizationPhase 재실행)
        _entityManager.SetComponentData(item, new GridPosition(new int2(2, 3)));
        UpdateSynchronizationPhase();

        // Assert: 이전 위치에서 제거되고 새 위치로 인덱싱 확인
        var spatialIndex = _entityManager.CreateEntityQuery(typeof(ItemSpatialIndex)).GetSingleton<ItemSpatialIndex>();
        Assert.IsFalse(spatialIndex.HasItemAt(new int2(1, 1)), "Old position should be cleared.");
        Assert.IsTrue(spatialIndex.HasItemAt(new int2(2, 3)), "New position should be indexed.");
        Assert.AreEqual(1, spatialIndex.CountItemsAt(new int2(2, 3)));
    }

    [Test]
    public void Test06_DestroyItem_RemovesEntityAndCleansSpatialIndex()
    {
        // Arrange
        var reqEntity = _entityManager.CreateEntity(typeof(SpawnItemRequest));
        _entityManager.SetComponentData(reqEntity, new SpawnItemRequest
        {
            ItemType = ItemTypeEnum.Copper,
            Position = new int2(30, 30),
            TargetOwner = Entity.Null
        });
        UpdateStateApplyPhase();
        UpdateSynchronizationPhase();

        var item = _entityManager.CreateEntityQuery(typeof(ItemIdentity)).GetSingletonEntity();

        // Act: 파괴 요청 발행 및 파이프라인 실행
        _entityManager.SetComponentEnabled<DestroyItemRequest>(item, true);
        UpdateStateApplyPhase();
        UpdateSynchronizationPhase();

        // Assert: 아이템 엔티티 파괴 및 공간 인덱스 정리 확인
        Assert.IsFalse(_entityManager.Exists(item), "Item entity must be destroyed.");
        var spatialIndex = _entityManager.CreateEntityQuery(typeof(ItemSpatialIndex)).GetSingleton<ItemSpatialIndex>();
        Assert.IsFalse(spatialIndex.HasItemAt(new int2(30, 30)), "Destroyed item must be removed from spatial index.");
    }

    [Test]
    public void Test08_SpawnItem_ToStorage_FillsOnlyTheRequestedSlot()
    {
        // Arrange: StorageSlotElement와 ProductSlotElement를 둘 다 가진 모의 건물 생성 (Crafter 모델)
        var building = _entityManager.CreateEntity(typeof(Storage));
        _entityManager.SetComponentData(building, new Storage(4));
        InventoryTestUtility.Initialize(_entityManager, building);
        _entityManager.AddBuffer<ProductSlotElement>(building);

        // Act: Storage 목적지로 스폰 요청
        var reqEntity = _entityManager.CreateEntity(typeof(SpawnItemRequest));
        _entityManager.SetComponentData(reqEntity, new SpawnItemRequest(
            ItemTypeEnum.Iron_Ore,
            building,
            ItemSpawnDestination.Storage,
            targetSlotIndex: 2
        ));

        UpdateStateApplyPhase();

        // Assert: 요청 소멸 및 StorageSlotElement에만 적재되었는지 확인 (Product에는 안 들어감)
        Assert.IsFalse(_entityManager.Exists(reqEntity));

        var storedBuffer = _entityManager.GetBuffer<StorageSlotElement>(building);
        var productBuffer = _entityManager.GetBuffer<ProductSlotElement>(building);

        Assert.AreEqual(4, storedBuffer.Length);
        Assert.AreEqual(ItemTypeEnum.Iron_Ore, storedBuffer[2].ItemType);
        Assert.AreEqual(1, storedBuffer[2].Quantity);
        Assert.IsTrue(productBuffer.IsEmpty);
        using var worldItems = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Assert.AreEqual(0, worldItems.CalculateEntityCount());
    }

    [Test]
    public void Test09_SpawnItem_ToProduct_AppendsToProductBuffer()
    {
        // Arrange: StorageSlotElement와 ProductSlotElement를 둘 다 가진 모의 건물 생성
        var building = _entityManager.CreateEntity(typeof(Storage));
        _entityManager.SetComponentData(building, new Storage(4));
        InventoryTestUtility.Initialize(_entityManager, building);
        _entityManager.AddBuffer<ProductSlotElement>(building);

        // Act: Product 목적지로 스폰 요청
        var reqEntity = _entityManager.CreateEntity(typeof(SpawnItemRequest));
        _entityManager.SetComponentData(reqEntity, new SpawnItemRequest(
            ItemTypeEnum.Iron,
            building,
            ItemSpawnDestination.Product,
            targetSlotIndex: 0
        ));

        UpdateStateApplyPhase();

        // Assert: 요청 소멸 및 ProductSlotElement에만 적재되었는지 확인
        Assert.IsFalse(_entityManager.Exists(reqEntity));

        var storedBuffer = _entityManager.GetBuffer<StorageSlotElement>(building);
        var productBuffer = _entityManager.GetBuffer<ProductSlotElement>(building);

        Assert.AreEqual(1, productBuffer.Length, "Item must be appended to ProductSlotElement.");
        Assert.AreEqual(ItemTypeEnum.Iron, productBuffer[0].ItemType);
        Assert.AreEqual(0, productBuffer[0].SlotIndex);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, building), "StorageSlotElement must remain empty.");
    }

    [Test]
    public void Test10_SpawnItem_InvalidDestinationBuffer_DropsWithoutLeaking()
    {
        // Arrange: 버퍼가 전혀 없는 빈 엔티티 생성
        var emptyBuilding = _entityManager.CreateEntity();

        // Act: Storage 버퍼가 없는 엔티티에 Storage 스폰 요청
        var reqEntity = _entityManager.CreateEntity(typeof(SpawnItemRequest));
        _entityManager.SetComponentData(reqEntity, new SpawnItemRequest(
            ItemTypeEnum.Copper_Ore,
            emptyBuilding,
            ItemSpawnDestination.Storage,
            targetSlotIndex: 0
        ));

        UpdateStateApplyPhase();

        // Assert: 요청 엔티티는 파괴되었고, 아이템 엔티티는 생성되지 않고 Drop되었는지 확인
        Assert.IsFalse(_entityManager.Exists(reqEntity), "Request entity must be consumed.");
        var itemQuery = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Assert.AreEqual(0, itemQuery.CalculateEntityCount(), "Item must be dropped when target buffer does not exist.");
    }

    [Test]
    public void StorageRequests_RespectStackLimitAndDoNotCreateWorldItems()
    {
        var storage = Entities.CreateStorage(int2.zero, new int2(1), slotCount: 1);
        for (int count = 0; count < 60; count++)
        {
            var request = _entityManager.CreateEntity();
            _entityManager.AddComponentData(request, new SpawnItemRequest(ItemTypeEnum.Iron_Ore, storage, ItemSpawnDestination.Storage));
        }
        UpdateStateApplyPhase();
        UpdateSynchronizationPhase();

        Assert.AreEqual(50, InventoryTestUtility.Count(_entityManager, storage, ItemTypeEnum.Iron_Ore));
        using var worldItems = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Assert.AreEqual(0, worldItems.CalculateEntityCount());
        Assert.AreEqual(0, _invariantValidationSystem.TotalViolationCount);
    }

    [Test]
    public void StorageWithExcessQuantity_ViolatesStorageInvariant()
    {
        var storage = Entities.CreateStorage(int2.zero, new int2(1), slotCount: 1);
        var slots = _entityManager.GetBuffer<StorageSlotElement>(storage);
        slots[0] = new StorageSlotElement(ItemTypeEnum.Iron_Ore, 51);
        UpdateSynchronizationPhase();
        Assert.Greater(_invariantValidationSystem.TotalViolationCount, 0);
    }
}
