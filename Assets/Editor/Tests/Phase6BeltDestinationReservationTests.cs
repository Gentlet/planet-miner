using System.Collections.Generic;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>
/// 역할·목적: 건물/라우터 벨트 입구 경합과 공통 진입 정책에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: PlacementStamp·점유/간격·후보를 준비해 Decision/Reservation/Apply의 승인과 실물 위치가 일치하는지 검사한다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase6BeltDestinationReservationTests : EcsWorldTestFixture
{
    private SystemHandle _beltSpatialSyncHandle;
    private SystemHandle _itemSpatialSyncHandle;
    private SystemHandle _reservationHandle;

    [SetUp]
    public override void SetUp()
    {
        base.SetUp();
        EnsureItemConfig();
        TestPrefabDatabaseFactory.CreateItems(_entityManager);

        _beltSpatialSyncHandle = _world.GetOrCreateSystem(typeof(BeltSpatialSyncSystem));
        _itemSpatialSyncHandle = _world.GetOrCreateSystem(typeof(ItemSpatialSyncSystem));
        _reservationHandle = _world.GetOrCreateSystem(typeof(BeltDestinationReservationSystem));
    }

    private void SyncSpatialIndices()
    {
        _beltSpatialSyncHandle.Update(_world.Unmanaged);
        _itemSpatialSyncHandle.Update(_world.Unmanaged);
    }

    private void RunReservation()
    {
        _reservationHandle.Update(_world.Unmanaged);
    }

    private Entity CreateProducer(int count, int next = 0)
    {
        var producer = Entities.CreateStorage(int2.zero, new int2(1, 1));
        _entityManager.AddComponentData(producer, new CrafterState(13000001, 1f));
        _entityManager.AddComponentData(producer, new ProductOutputCursor(count) { NextSlot = next });
        _entityManager.AddBuffer<ProductSlotElement>(producer);
        return producer;
    }

    private void DecideProduct()
    {
        SyncSpatialIndices();
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ProductItemOutputDecisionSystem>());
        RunReservation();
    }

    private void ExpectShipment(Entity producer, int slot, ItemIndex type, int next)
    {
        DecideProduct();
        var decision = _entityManager.GetComponentData<BuildingItemOutputDecision>(producer);
        Assert.IsTrue(decision.CanOutput);
        Assert.AreEqual(slot, decision.SourceSlotIndex);
        ApplyEntriesAndSync();
        using var items = _entityManager.CreateEntityQuery(typeof(ItemIdentity), typeof(GridPosition));
        var item = items.GetSingletonEntity();
        Assert.AreEqual(type, _entityManager.GetComponentData<ItemIdentity>(item).Type);
        Assert.AreEqual(next, _entityManager.GetComponentData<ProductOutputCursor>(producer).NextSlot);
        _entityManager.DestroyEntity(item);
    }

    [Test]
    public void SuccessfulShipmentsRotateAcrossOccupiedSlotsAndRememberEmptyBuffers()
    {
        var producer = CreateProducer(2);
        Entities.CreateBelt(new int2(0, -1), DirectionEnum.Down);
        var products = _entityManager.GetBuffer<ProductSlotElement>(producer);
        products.Add(new ProductSlotElement(0, ItemIndex.Iron_Ore, 4));
        products.Add(new ProductSlotElement(1, ItemIndex.Stone, 2));
        for (int pair = 0; pair < 2; pair++)
        {
            ExpectShipment(producer, 0, ItemIndex.Iron_Ore, 1);
            ExpectShipment(producer, 1, ItemIndex.Stone, 0);
        }
        ExpectShipment(producer, 0, ItemIndex.Iron_Ore, 1);
        ExpectShipment(producer, 0, ItemIndex.Iron_Ore, 1);
        products = _entityManager.GetBuffer<ProductSlotElement>(producer);
        Assert.IsTrue(products.IsEmpty);
        products.Add(new ProductSlotElement(0, ItemIndex.Iron_Ore, 1));
        products.Add(new ProductSlotElement(1, ItemIndex.Stone, 1));
        ExpectShipment(producer, 1, ItemIndex.Stone, 0);
    }

    [Test]
    public void SparseSlotsSkipGapsAndWrapEvenWhenThePrimaryIsReplenished()
    {
        var producer = CreateProducer(3);
        Entities.CreateBelt(new int2(0, -1), DirectionEnum.Down);
        var products = _entityManager.GetBuffer<ProductSlotElement>(producer);
        products.Add(new ProductSlotElement(0, ItemIndex.Iron_Ore, 1));
        products.Add(new ProductSlotElement(2, ItemIndex.Stone, 2));
        for (int pair = 0; pair < 2; pair++)
        {
            ExpectShipment(producer, 0, ItemIndex.Iron_Ore, 1);
            _entityManager.GetBuffer<ProductSlotElement>(producer).Insert(0, new ProductSlotElement(0, ItemIndex.Iron_Ore, 1));
            ExpectShipment(producer, 2, ItemIndex.Stone, 0);
        }
    }

    [Test]
    public void ReturnedInputsDrainFromFirstSlotWithoutChangingTheNewRecipeCursor()
    {
        var producer = CreateProducer(2);
        var state = _entityManager.GetComponentData<CrafterState>(producer);
        state.Status = CrafterStatusEnum.WaitingForByproductOutput;
        _entityManager.SetComponentData(producer, state);
        Entities.CreateBelt(new int2(0, -1), DirectionEnum.Down);
        var products = _entityManager.GetBuffer<ProductSlotElement>(producer);
        products.Add(new ProductSlotElement(0, ItemIndex.Iron_Ore, 2));
        products.Add(new ProductSlotElement(3, ItemIndex.Stone, 1));
        ExpectShipment(producer, 0, ItemIndex.Iron_Ore, 0);
        ExpectShipment(producer, 0, ItemIndex.Iron_Ore, 0);
        ExpectShipment(producer, 3, ItemIndex.Stone, 0);
    }

    [Test]
    public void MissingPrefabPreservesApprovedProductAndCursor()
    {
        var producer = CreateProducer(2, 1);
        var target = new int2(0, -1);
        Entities.CreateBelt(target, DirectionEnum.Down);
        _entityManager.GetBuffer<ProductSlotElement>(producer).Add(new ProductSlotElement(1, ItemIndex.Stone, 1));
        DecideProduct();
        Assert.IsTrue(_entityManager.IsComponentEnabled<BuildingItemOutputDecision>(producer));
        using var database = _entityManager.CreateEntityQuery(typeof(ItemPrefabDatabase), typeof(ItemPrefabElement));
        _entityManager.GetBuffer<ItemPrefabElement>(database.GetSingletonEntity()).Clear();
        UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error, "[BuildingItemStorageApplySystem] Missing output item prefab.");
        ApplyEntriesAndSync();
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual(0, CountWorldItemsAt(target));
        Assert.AreEqual(1, _entityManager.GetBuffer<ProductSlotElement>(producer)[0].Quantity);
        Assert.AreEqual(1, _entityManager.GetComponentData<ProductOutputCursor>(producer).NextSlot);
    }

    [Test]
    public void FailedReservationAndLostStockLeaveTheSameSlotNext()
    {
        var producer = CreateProducer(2, 1);
        _entityManager.AddComponentData(producer, new PlacementStamp(20, 0, 0));
        _entityManager.GetBuffer<ProductSlotElement>(producer).Add(new ProductSlotElement(1, ItemIndex.Stone, 1));
        DecideProduct();
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemOutputDecision>(producer));
        var target = new int2(0, -1);
        Entities.CreateBelt(target, DirectionEnum.Down);
        var winner = Entities.CreateStorage(new int2(-1, -1), new int2(1, 1));
        _entityManager.AddComponentData(winner, new PlacementStamp(10, 0, 0));
        _entityManager.SetComponentData(winner, new BuildingItemOutputDecision(true, ItemIndex.Iron_Ore, target));
        _entityManager.SetComponentEnabled<BuildingItemOutputDecision>(winner, true);
        DecideProduct();
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemOutputDecision>(producer));
        Assert.IsTrue(_entityManager.IsComponentEnabled<BuildingItemOutputDecision>(winner));
        ApplyEntriesAndSync();
        Assert.AreEqual(1, _entityManager.GetComponentData<ProductOutputCursor>(producer).NextSlot);
        DecideProduct();
        Assert.IsTrue(_entityManager.IsComponentEnabled<BuildingItemOutputDecision>(producer));
        _entityManager.GetBuffer<ProductSlotElement>(producer).Clear();
        ApplyEntriesAndSync();
        Assert.AreEqual(0, CountWorldItemsAt(target));
        Assert.AreEqual(1, _entityManager.GetComponentData<ProductOutputCursor>(producer).NextSlot);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void Test02_MultipleBuildingOutputs_PlacementStampArbitration(int scenario)
    {
        // Arrange: 대상 벨트 (0,0)로 두 창고가 동시 출고 시도
        var belt = Entities.CreateBelt(new int2(0, 0), DirectionEnum.Right);

        // 창고 1 (Tick=10)
        var storage1 = Entities.CreateStorage(new int2(0, 1), new int2(1, 1));
        if (scenario != 3)
            _entityManager.AddComponentData(storage1, new PlacementStamp(10, scenario == 1 ? 8U : 0U, scenario == 1 ? 1UL : 0UL));
        var item1 = Entities.CreateBeltItem(new int2(0, 1), DirectionEnum.Down, progress: 0.0f);
        _entityManager.SetComponentData(storage1, new BuildingItemOutputDecision(true, ItemIndex.Iron_Ore, new int2(0, 0)));
        _entityManager.SetComponentEnabled<BuildingItemOutputDecision>(storage1, true);

        // 다른 Tick / 같은 Tick의 뒤 접수 / 완전 동률 / 표식 누락을 비교한다.
        var storage2 = Entities.CreateStorage(new int2(0, -1), new int2(1, 1));
        if (scenario != 3)
            _entityManager.AddComponentData(storage2, new PlacementStamp(scenario == 0 ? 20UL : 10UL, 0, scenario == 1 ? 2UL : 0UL));
        var item2 = Entities.CreateBeltItem(new int2(0, -1), DirectionEnum.Up, progress: 0.0f);
        _entityManager.SetComponentData(storage2, new BuildingItemOutputDecision(true, ItemIndex.Iron_Ore, new int2(0, 0)));
        _entityManager.SetComponentEnabled<BuildingItemOutputDecision>(storage2, true);

        SyncSpatialIndices();

        // Act
        RunReservation();

        // 다른 Tick·접수번호는 창고 1, 완전 동률·누락은 아래쪽 창고 2가 승인된다.
        var out1 = _entityManager.GetComponentData<BuildingItemOutputDecision>(storage1);
        bool firstWins = scenario < 2;
        Assert.AreEqual(firstWins, out1.CanOutput);
        Assert.AreEqual(firstWins, _entityManager.IsComponentEnabled<BuildingItemOutputDecision>(storage1));

        var out2 = _entityManager.GetComponentData<BuildingItemOutputDecision>(storage2);
        Assert.AreEqual(!firstWins, out2.CanOutput);
        Assert.AreEqual(!firstWins, _entityManager.IsComponentEnabled<BuildingItemOutputDecision>(storage2));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Test03_BuildingOutput_Vs_RoutingTransfer_PlacementStampArbitration(bool routingWins)
    {
        // Arrange: 대상 벨트 (0,0)로 Splitter와 창고가 동시 진입 시도
        var targetBelt = Entities.CreateBelt(new int2(0, 0), DirectionEnum.Right);
        var sourceBelt = Entities.CreateBelt(new int2(-2, 0), DirectionEnum.Right);

        // 출고와 Routing의 승패를 각각 검증한다.
        var routerEntity = _entityManager.CreateEntity(
            typeof(BuildingIdentity),
            typeof(GridPosition),
            typeof(SplitterRoutingState),
            typeof(RoutingTransferDecision),
            typeof(PlacementStamp));
        TestEntityFactory.SetBuildingIdentity(_entityManager, routerEntity, TestBuildingIds.Splitter);
        _entityManager.SetComponentData(routerEntity, new GridPosition(new int2(-1, 0)));
        _entityManager.SetComponentData(routerEntity, new PlacementStamp(tick: routingWins ? 10UL : 20UL, order: 0));
        _entityManager.SetComponentData(routerEntity, new SplitterRoutingState(sourceBelt, DirectionEnum.Right));

        var routeItem = Entities.CreateBeltItem(new int2(-2, 0), DirectionEnum.Right, progress: 1.0f);
        _entityManager.SetComponentData(routerEntity, new RoutingTransferDecision(routeItem, sourceBelt, targetBelt));
        _entityManager.SetComponentEnabled<RoutingTransferDecision>(routerEntity, true);

        // 실제 소유 버퍼를 구성해 거절 후 원본 보존과 승인 후 소유권 전환을 확인한다.
        var storage = Entities.CreateStorage(new int2(0, 1), new int2(1, 1));
        _entityManager.AddComponentData(storage, new PlacementStamp(tick: routingWins ? 20UL : 10UL, order: 0));
        Entities.CreateStoredItem(storage, ItemIndex.Iron_Ore);
        _entityManager.SetComponentData(storage, new BuildingItemOutputDecision(true, ItemIndex.Iron_Ore, new int2(0, 0)));
        _entityManager.SetComponentEnabled<BuildingItemOutputDecision>(storage, true);

        SyncSpatialIndices();

        // Act
        RunReservation();

        // 후보를 직접 주입하여 예약/반영 계약을 검증한다. 배치·포트 탐색 검증은 Test07에서 수행한다.
        Assert.AreEqual(routingWins, _entityManager.IsComponentEnabled<RoutingTransferDecision>(routerEntity));

        var storageOut = _entityManager.GetComponentData<BuildingItemOutputDecision>(storage);
        Assert.AreEqual(!routingWins, storageOut.CanOutput);
        Assert.AreEqual(!routingWins, _entityManager.IsComponentEnabled<BuildingItemOutputDecision>(storage));

        ApplyEntriesAndSync();

        Assert.AreEqual(routingWins, IsItemAtTarget(routeItem, int2.zero));

        Assert.AreEqual(routingWins ? int2.zero : new int2(-2, 0),
            _entityManager.GetComponentData<GridPosition>(routeItem).Value);
        Assert.AreEqual(routingWins ? 0f : 1f,
            _entityManager.GetComponentData<BeltMovementState>(routeItem).Progress);
        Assert.IsTrue(_entityManager.HasComponent<ItemIdentity>(routeItem));
        Assert.AreEqual(routingWins ? 1 : 0, InventoryTestUtility.Count(_entityManager, storage));
        Assert.AreEqual(1, CountWorldItemsAt(int2.zero), "공유 입구에는 승인된 쪽의 실물 하나만 남는다.");
        Assert.AreEqual(routingWins ? 1 : 0,
            _entityManager.GetComponentData<SplitterRoutingState>(routerEntity).OutputCursor);
        Assert.IsFalse(IsEntryDecisionEnabled(storage));
        Assert.IsFalse(IsEntryDecisionEnabled(routerEntity));
    }

    [Test]
    public void BlockedBeltEntry_RevokesAnExistingOutputDecision()
    {
        Entities.CreateBelt(int2.zero, DirectionEnum.Right);
        Entities.CreateBeltItem(int2.zero, DirectionEnum.Right, progress: 0f);

        var storage = Entities.CreateStorage(new int2(0, 1), new int2(1, 1));
        Entities.CreateStoredItem(storage, ItemIndex.Iron_Ore);
        _entityManager.SetComponentData(storage, new BuildingItemOutputDecision(true, ItemIndex.Iron_Ore, int2.zero));
        _entityManager.SetComponentEnabled<BuildingItemOutputDecision>(storage, true);

        SyncSpatialIndices();
        Simulation.UpdateAndComplete(_reservationHandle);

        var outputDec = _entityManager.GetComponentData<BuildingItemOutputDecision>(storage);
        Assert.IsFalse(outputDec.CanOutput);
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemOutputDecision>(storage));
    }

    /// <summary>
    /// 역할·목적: 벨트 진입 회귀의 목표 셀 점유 fixture를 분류한다.
    /// 테스트 입력을 만드는 분기 값이며 제품 도메인 상태/엔티티로 게시하지 않는다.
    /// </summary>
    public enum TargetOccupancy
    {
        EnabledWorld,
        DisabledWorld,
        WorldWithoutMovement,
        Stored
    }

    private static IEnumerable<TestCaseData> EntryPolicyCases()
    {
        var sourceTypes = new[]
        {
            TestBuildingIds.Storage, TestBuildingIds.Miner,
            TestBuildingIds.Splitter, TestBuildingIds.Merger
        };

        float spacing = GameConstants.ItemSpacing;
        float epsilon = GameConstants.AlignmentEpsilon;
        int capacity = GameConstants.MaxItemsPerBeltTile;

        foreach (var sourceType in sourceTypes)
        {
            yield return new TestCaseData(sourceType, TargetOccupancy.EnabledWorld, 0f, 1, false);
            yield return new TestCaseData(sourceType, TargetOccupancy.EnabledWorld, spacing - 2f * epsilon, 1, false);
            yield return new TestCaseData(sourceType, TargetOccupancy.EnabledWorld, spacing - epsilon, 1, true);
            yield return new TestCaseData(sourceType, TargetOccupancy.EnabledWorld, spacing - 0.5f * epsilon, 1, true);
            yield return new TestCaseData(sourceType, TargetOccupancy.EnabledWorld, spacing, 1, true);
            yield return new TestCaseData(sourceType, TargetOccupancy.EnabledWorld, spacing, capacity - 1, true);
            yield return new TestCaseData(sourceType, TargetOccupancy.EnabledWorld, spacing, capacity, false);
            yield return new TestCaseData(sourceType, TargetOccupancy.DisabledWorld, 0f, capacity, true);
            yield return new TestCaseData(sourceType, TargetOccupancy.WorldWithoutMovement, 0f, capacity, true);
            yield return new TestCaseData(sourceType, TargetOccupancy.Stored, 0f, capacity, true);
        }
    }

    [TestCaseSource(nameof(EntryPolicyCases))]
    public void Test07_EntryPolicy_DecisionReservationAndApplyAgree(
        int sourceType,
        TargetOccupancy occupancy,
        float firstProgress,
        int occupyingItemCount,
        bool shouldEnter)
    {
        int2 targetPosition = new int2(1, 0);
        Entity targetBelt = Entities.CreateBelt(targetPosition, DirectionEnum.Right);
        var source = CreateEntrySource(sourceType, targetBelt);
        CreateTargetOccupants(occupancy, targetPosition, firstProgress, occupyingItemCount);

        int occupantsBefore = CountWorldItemsAt(targetPosition);
        bool routed = source.Item != Entity.Null;
        int2 originalPosition = routed ? _entityManager.GetComponentData<GridPosition>(source.Item).Value : default;
        float originalProgress = routed ? _entityManager.GetComponentData<BeltMovementState>(source.Item).Progress : 0f;
        float3 originalVisualPosition = routed ? _entityManager.GetComponentData<LocalTransform>(source.Item).Position : default;

        SyncSpatialIndices();
        Simulation.UpdateAndComplete(source.DecisionSystem);
        Assert.AreEqual(shouldEnter, IsEntryDecisionEnabled(source.Source), "Decision must use the shared entry policy.");

        Simulation.UpdateAndComplete(_reservationHandle);
        Assert.AreEqual(shouldEnter, IsEntryDecisionEnabled(source.Source), "Reservation must agree with the single candidate's precheck.");

        ApplyEntriesAndSync();

        Assert.IsFalse(IsEntryDecisionEnabled(source.Source), "A rejected or applied frame decision must be disabled.");
        if (!routed)
        {
            int quantity = sourceType == TestBuildingIds.Miner
                ? (_entityManager.GetBuffer<ProductSlotElement>(source.Source).IsEmpty ? 0 : _entityManager.GetBuffer<ProductSlotElement>(source.Source)[0].Quantity)
                : InventoryTestUtility.Count(_entityManager, source.Source);
            Assert.AreEqual(shouldEnter ? 0 : 1, quantity);
            Assert.AreEqual(occupantsBefore + (shouldEnter ? 1 : 0), CountWorldItemsAt(targetPosition));
            return;
        }
        Assert.AreEqual(0f, _entityManager.GetComponentData<BeltMovementDecision>(source.Item).PlannedProgress);
        Assert.AreEqual(shouldEnter ? targetPosition : originalPosition,
            _entityManager.GetComponentData<GridPosition>(source.Item).Value);
        Assert.AreEqual(shouldEnter ? 0f : originalProgress,
            _entityManager.GetComponentData<BeltMovementState>(source.Item).Progress);
        Assert.AreEqual(shouldEnter, IsItemAtTarget(source.Item, targetPosition));

        bool isRouter = sourceType == TestBuildingIds.Splitter || sourceType == TestBuildingIds.Merger;
        Assert.AreEqual(shouldEnter || isRouter, _entityManager.IsComponentEnabled<BeltMovementState>(source.Item));
        if (!shouldEnter)
        {
            Assert.AreEqual(originalVisualPosition, _entityManager.GetComponentData<LocalTransform>(source.Item).Position);
        }

        if (sourceType == TestBuildingIds.Splitter)
        {
            Assert.AreEqual(shouldEnter ? 1 : 0, _entityManager.GetComponentData<SplitterRoutingState>(source.Source).OutputCursor);
        }
        else if (sourceType == TestBuildingIds.Merger)
        {
            Assert.AreEqual(shouldEnter ? 1 : 0, _entityManager.GetComponentData<MergerRoutingState>(source.Source).InputCursor);
        }
    }

    private (Entity Source, Entity Item, SystemHandle DecisionSystem) CreateEntrySource(
        int sourceType, Entity targetBelt)
    {
        if (sourceType == TestBuildingIds.Storage || sourceType == TestBuildingIds.Miner)
        {
            Entity source = Entities.CreateStorage(int2.zero, new int2(1, 1), DirectionEnum.Right);

            if (sourceType == TestBuildingIds.Storage)
            {
                Entities.CreateStoredItem(source, ItemIndex.Iron_Ore);
                return (source, Entity.Null, _world.GetOrCreateSystem<StorageItemOutputDecisionSystem>());
            }

            TestEntityFactory.SetBuildingIdentity(_entityManager, source, sourceType);
            
            _entityManager.AddBuffer<ProductSlotElement>(source)
                .Add(new ProductSlotElement(0, ItemIndex.Iron_Ore, 1));
            return (source, Entity.Null, _world.GetOrCreateSystem<ProductItemOutputDecisionSystem>());
        }

        Entity inputBelt = Entities.CreateBelt(new int2(-1, 0), DirectionEnum.Right);
        Entity router = Entities.CreateBuilding(sourceType, int2.zero, new int2(1, 1), DirectionEnum.Right);
        Entity routedItem = Entities.CreateBeltItem(new int2(-1, 0), DirectionEnum.Right, 1f);
        _entityManager.AddComponentData(router, new RoutingTransferDecision(Entity.Null, Entity.Null, Entity.Null));
        _entityManager.SetComponentEnabled<RoutingTransferDecision>(router, false);

        if (sourceType == TestBuildingIds.Splitter)
        {
            _entityManager.AddComponentData(router, new SplitterRoutingState(inputBelt, DirectionEnum.Right));
            return (router, routedItem, _world.GetOrCreateSystem<SplitterDecisionSystem>());
        }

        _entityManager.AddComponentData(router, new MergerRoutingState(targetBelt, DirectionEnum.Right));
        return (router, routedItem, _world.GetOrCreateSystem<MergerDecisionSystem>());
    }

    private void CreateTargetOccupants(TargetOccupancy occupancy, int2 position, float firstProgress, int count)
    {
        Entity storedOwner = Entity.Null;
        if (occupancy == TargetOccupancy.Stored)
        {
            storedOwner = Entities.CreateStorage(new int2(10, 10), new int2(1, 1));
        }

        for (int i = 0; i < count; i++)
        {
            if (occupancy == TargetOccupancy.Stored)
            {
                Entities.CreateStoredItem(storedOwner, ItemIndex.Iron_Ore);
                continue;
            }

            Entity item = Entities.CreateBeltItem(position, DirectionEnum.Right,
                firstProgress + i * GameConstants.ItemSpacing);
            if (occupancy == TargetOccupancy.DisabledWorld)
            {
                _entityManager.SetComponentEnabled<BeltMovementState>(item, false);
            }
            else if (occupancy == TargetOccupancy.WorldWithoutMovement)
            {
                _entityManager.RemoveComponent<BeltMovementState>(item);
            }
        }
    }

    private bool IsEntryDecisionEnabled(Entity source)
    {
        if (_entityManager.HasComponent<RoutingTransferDecision>(source))
        {
            return _entityManager.IsComponentEnabled<RoutingTransferDecision>(source);
        }

        return _entityManager.IsComponentEnabled<BuildingItemOutputDecision>(source);
    }

    private void ApplyEntriesAndSync()
    {
        // 출고와 라우팅을 적용한 뒤 같은 EndBuilding에 새 출고 실물을 공개한다.
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BuildingItemStorageApplySystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<RoutingApplySystem>());
        Simulation.Playback(_world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>());
        Simulation.UpdateAndComplete(_itemSpatialSyncHandle);
    }

    private int CountWorldItemsAt(int2 position)
    {
        using var query = _entityManager.CreateEntityQuery(typeof(ItemIdentity), typeof(GridPosition));
        using var cells = query.ToComponentDataArray<GridPosition>(Allocator.Temp);
        int count = 0;
        foreach (var cell in cells)
        {
            if (cell.Value.Equals(position))
            {
                count++;
            }
        }
        return count;
    }

    private bool IsItemAtTarget(Entity expectedItem, int2 targetPosition)
    {
        using var query = _entityManager.CreateEntityQuery(typeof(ItemSpatialIndex));
        var index = query.GetSingleton<ItemSpatialIndex>();
        if (!index.TryGetFirstItem(targetPosition, out Entity item, out var iterator))
        {
            return false;
        }

        do
        {
            if (item == expectedItem)
            {
                return true;
            }
        }
        while (index.TryGetNextItem(out item, ref iterator));

        return false;
    }
}
