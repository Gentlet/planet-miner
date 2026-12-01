using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using Unity.Transforms;

/// <summary>
/// 역할·목적: 철거 승인/동작 중단과 반환/환급/삭제에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: 완공 건물/실물/설정/요청으로 보호·무효·중복·DB 누락·물류 차단·두 ECB 가시화를 검사한다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase7BuildingDemolishTests : EcsWorldTestFixture
{
    private SystemHandle _demolitionCommandSystem;
    private EndCommandEntityCommandBufferSystem _endCommand;
    private SystemHandle _lifecycleApplySystem;
    private SystemHandle _spatialSyncSystem;
    private EndBuildingEntityCommandBufferSystem _ecbSystem;

    [SetUp]
    public override void SetUp()
    {
        base.SetUp();
        CreateGameplayPrefabDatabases();
        _demolitionCommandSystem = _world.GetOrCreateSystem<BuildingDemolitionCommandSystem>();
        _endCommand = _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
        _lifecycleApplySystem = _world.GetOrCreateSystem<BuildingLifecycleApplySystem>();
        _spatialSyncSystem = _world.GetOrCreateSystem<BuildingSpatialSyncSystem>();
        _ecbSystem = _world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
    }

    private void RunDemolishPhase()
    {
        // Command/EndCommand 승인과 동작 중단 뒤 Lifecycle/EndStateApply가 반환·환급·삭제를 반영한다.
        RunDemolitionCommandPhase();
        ConfirmedBuildingDemolitionTestSystem.ConfirmApproved(_entityManager);
        Simulation.UpdateAndComplete(_lifecycleApplySystem);
        Simulation.Playback(_ecbSystem);
    }

    private void RunDemolitionCommandPhase()
    {
        Simulation.UpdateAndComplete(_demolitionCommandSystem);
        Simulation.Playback(_endCommand);
    }

    private Entity CreateBuilding(
        int type,
        int2 pos,
        DirectionEnum dir = DirectionEnum.Up,
        int2 size = default,
        PlacementStamp stamp = default)
    {
        if (size.x <= 0 || size.y <= 0)
        {
            size = new int2(1, 1);
        }

        var building = _entityManager.CreateEntity();
        TestEntityFactory.SetBuildingIdentity(_entityManager, building, type);
        _entityManager.AddComponentData(building, new BuildingFootprint(size));
        _entityManager.AddComponentData(building, new GridPosition(pos));
        _entityManager.AddComponentData(building, new Direction(dir));
        _entityManager.AddComponentData(building, stamp);
        _entityManager.AddComponentData(building, LocalTransform.FromPosition(new float3(pos.x, pos.y, 0f)));

        return building;
    }

    private Entity RequestDemolish(Entity targetBuilding)
    {
        var req = _entityManager.CreateEntity();
        _entityManager.AddComponentData(req, new DemolishBuildingRequest(targetBuilding));
        return req;
    }

    private Entity CreateOperatingBelt(int2 position, DirectionEnum direction)
    {
        Entity belt = CreateBuilding(TestBuildingIds.Belt, position, direction);
        _entityManager.AddComponentData(belt, new BeltComponent(2f));
        return belt;
    }

    private void CreateStoredItem(Entity owner, ItemTypeEnum type)
    {
        if (!_entityManager.HasComponent<Storage>(owner))
            _entityManager.AddComponentData(owner, new Storage(1));
        InventoryTestUtility.Add(_entityManager, owner, type);
    }

    private void CreateProductItem(Entity owner, ItemTypeEnum type)
    {
        if (!_entityManager.HasBuffer<ProductSlotElement>(owner)) _entityManager.AddBuffer<ProductSlotElement>(owner);
        InventoryTestUtility.AddProduct(_entityManager, owner, 0, type);
    }

    private Entity SetupBuildingConfigWithMaterials(int type, ItemTypeEnum materialType, int quantity)
    {
        var configEntity = _entityManager.CreateEntity();
        _entityManager.AddComponentData(configEntity, new BuildingConfig());
        _entityManager.AddBuffer<BuildingConfigElement>(configEntity);

        var materialBuffer = _entityManager.AddBuffer<BuildingConstructionMaterialElement>(configEntity);
        materialBuffer.Add(new BuildingConstructionMaterialElement(type, materialType, quantity));

        return configEntity;
    }

    [Test]
    public void Test02_DemolitionWithStoredAndProductItemsWaitsWithoutDropping()
    {
        int2 pos = new int2(10, 10);
        Entity building = CreateBuilding(TestBuildingIds.Crafter, pos, size: new int2(2, 2));
        CreateStoredItem(building, ItemTypeEnum.Iron);
        CreateProductItem(building, ItemTypeEnum.Copper);

        Entity request = RequestDemolish(building);
        RunDemolishPhase();

        Assert.IsTrue(_entityManager.Exists(building));
        Assert.IsFalse(_entityManager.Exists(request));
        Assert.IsTrue(_entityManager.HasComponent<PendingBuildingDemolition>(building));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, building, ItemTypeEnum.Iron));
        Assert.AreEqual(1, _entityManager.GetBuffer<ProductSlotElement>(building)[0].Quantity);
        using var world = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Assert.AreEqual(0, world.CalculateEntityCount());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ApprovedDemolition_BlocksStorageInput_FromPendingSourceOrDestination(bool demolishSourceBelt)
    {
        int2 buildingPosition = new int2(10, 10);
        int2 incomingPosition = new int2(9, 10);
        Entity storage = Entities.CreateStorage(buildingPosition, new int2(1, 1), slotCount: 1);
        Entity sourceBelt = CreateOperatingBelt(incomingPosition, DirectionEnum.Right);
        Entity item = Entities.CreateBeltItem(incomingPosition, DirectionEnum.Right, 1.0f, itemType: ItemTypeEnum.Iron);
        _entityManager.AddComponent<DestroyItemRequest>(item);
        _entityManager.SetComponentEnabled<DestroyItemRequest>(item, false);
        _entityManager.SetComponentData(item, new BuildingItemInputDecision(storage, true, 0));
        _entityManager.SetComponentEnabled<BuildingItemInputDecision>(item, true);

        var beltSpatialSync = _world.GetOrCreateSystem<BeltSpatialSyncSystem>();
        var storageApply = _world.GetOrCreateSystem<BuildingItemStorageApplySystem>();
        var inputDecision = _world.GetOrCreateSystem<BuildingItemInputDecisionSystem>();
        var inputReservation = _world.GetOrCreateSystem<BuildingStorageInputReservationSystem>();
        Simulation.UpdateAndComplete(beltSpatialSync);
        Simulation.UpdateAndComplete(_spatialSyncSystem);

        Entity target = demolishSourceBelt ? sourceBelt : storage;
        Entity demolitionRequest = RequestDemolish(target);
        RunDemolitionCommandPhase();
        Assert.IsFalse(_entityManager.Exists(demolitionRequest), "승인된 철거 요청도 EndCommand에서 소비한다.");
        Assert.IsTrue(_entityManager.HasComponent<PendingBuildingDemolition>(target));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, storage));

        // 이전 프레임의 활성 입고 결정이 있어도 실제 Decision이 지운다. 예약과 인계 요청은 생성하지 않는다.
        Simulation.UpdateAndComplete(inputDecision);
        Simulation.UpdateAndComplete(inputReservation);
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(item));
        Assert.IsFalse(_entityManager.GetComponentData<BuildingItemInputDecision>(item).CanDeposit);
        Simulation.UpdateAndComplete(storageApply);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, storage));
        Assert.IsTrue(_entityManager.HasComponent<ItemIdentity>(item));

        ConfirmedBuildingDemolitionTestSystem.ConfirmApproved(_entityManager);
        Simulation.UpdateAndComplete(_lifecycleApplySystem);

        Simulation.Playback(_ecbSystem);

        Assert.AreEqual(demolishSourceBelt, _entityManager.Exists(target));
        Assert.AreEqual(demolishSourceBelt, _entityManager.Exists(storage));
        Assert.IsFalse(_entityManager.Exists(demolitionRequest));
        Assert.IsTrue(_entityManager.Exists(item), "차단된 입고 아이템은 원래 위치에 보존되어야 한다.");
        Assert.IsTrue(_entityManager.HasComponent<ItemIdentity>(item));
        Assert.AreEqual(incomingPosition, _entityManager.GetComponentData<GridPosition>(item).Value);
        Assert.AreEqual(new float3(incomingPosition.x, incomingPosition.y, 0f),
            _entityManager.GetComponentData<LocalTransform>(item).Position);
        Assert.IsFalse(_entityManager.HasComponent<DisableRendering>(item));
        Assert.IsTrue(_entityManager.IsComponentEnabled<BeltMovementState>(item));
    }

    [Test]
    public void Test03_ConstructionCostIsNotPublishedBeforeTheCrewArrives()
    {
        SetupBuildingConfigWithMaterials(TestBuildingIds.Belt, ItemTypeEnum.Iron, 3);
        Entity belt = CreateOperatingBelt(new int2(3, 4), DirectionEnum.Right);

        Entity request = RequestDemolish(belt);
        RunDemolishPhase();

        Assert.IsTrue(_entityManager.Exists(belt));
        Assert.IsFalse(_entityManager.Exists(request));
        using var items = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Assert.AreEqual(0, items.CalculateEntityCount());
    }

    [Test]
    public void Test04_DemolishBuilding_Indestructible_StrictRejection()
    {
        // 1. IndestructibleBuilding 태그 보유 건물 생성
        var building = CreateBuilding(TestBuildingIds.MainFacility, new int2(0, 0), size: new int2(3, 3));
        _entityManager.AddComponentData(building, new IndestructibleBuilding());

        // 2. 철거 요청 및 실행
        var req = RequestDemolish(building);
        RunDemolishPhase();

        // 3. 철거 거부 확인 (건물 온전히 보존, 요청만 소비)
        Assert.IsTrue(_entityManager.Exists(building), "Indestructible 건물은 철거되지 않고 보존되어야 함");
        Assert.IsFalse(_entityManager.Exists(req), "거부된 철거 요청은 안전하게 소비되어야 함");
    }

    [Test]
    public void Test05_DemolishBuilding_InvalidOrConstructionSite_StrictRejection()
    {
        // 1. 공사 현장 생성 (공사 현장은 철거 대상이 아님 -> Cancel로만 취소 가능)
        var site = _entityManager.CreateEntity();

        _entityManager.AddComponentData(site, new GridPosition(new int2(1, 1)));

        // 2. 공사 현장에 철거 요청 발행
        var req = RequestDemolish(site);
        RunDemolishPhase();

        // 3. 거부 확인 (현장 보존, 요청 소비)
        Assert.IsTrue(_entityManager.Exists(site), "공사 현장은 철거 대상이 아니므로 보존되어야 함");
        Assert.IsFalse(_entityManager.Exists(req), "무효한 요청은 소비되어야 함");
    }

    [Test]
    public void Test06_DemolishBuilding_DuplicateRequests_SameFrame_SafeAndIdempotent()
    {
        // 1. 건물 및 동일 건물 대상 복수 철거 요청 발행
        var building = CreateBuilding(TestBuildingIds.PowerPole, new int2(8, 8));
        var req1 = RequestDemolish(building);
        var req2 = RequestDemolish(building);

        // 2. 철거 Phase 실행
        RunDemolishPhase();

        // 3. 건물 파괴 및 두 요청 모두 안전하게 소비 확인
        Assert.IsFalse(_entityManager.Exists(building));
        Assert.IsFalse(_entityManager.Exists(req1));
        Assert.IsFalse(_entityManager.Exists(req2));
    }

    [Test]
    public void DemolitionOfEmptyBeltPreservesLooseItemOnItsCell()
    {
        int2 position = new int2(20, 20);
        Entity belt = CreateOperatingBelt(position, DirectionEnum.Right);
        using var database = _entityManager.CreateEntityQuery(typeof(ItemPrefabDatabase), typeof(ItemPrefabElement));
        var prefabs = _entityManager.GetBuffer<ItemPrefabElement>(database.GetSingletonEntity(), true);
        Assert.IsTrue(PrefabLookupUtility.TryGetItemPrefab(prefabs, ItemTypeEnum.Iron, out var prefab));
        var spawn = _endCommand.CreateCommandBuffer();
        ItemLifecycleUtility.SpawnPrefabItem(ref spawn, prefab, ItemTypeEnum.Iron, position);
        Simulation.Playback(_endCommand);
        using var items = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Entity looseItem = items.GetSingletonEntity();
        Assert.IsFalse(_entityManager.IsComponentEnabled<BeltMovementState>(looseItem));

        RequestDemolish(belt);
        RunDemolishPhase();

        Assert.IsFalse(_entityManager.Exists(belt));
        Assert.IsTrue(_entityManager.Exists(looseItem));
        Assert.AreEqual(position, _entityManager.GetComponentData<GridPosition>(looseItem).Value);
    }

    [Test]
    public void Test08_DemolitionPreservesBeltAndItemUntilPickup()
    {
        int2 position = new int2(20, 20);
        Entity belt = CreateOperatingBelt(position, DirectionEnum.Right);
        Entity item = Entities.CreateBeltItem(position, DirectionEnum.Right, .5f);
        RequestDemolish(belt);

        RunDemolishPhase();

        Assert.IsTrue(_entityManager.Exists(belt));
        Assert.IsTrue(_entityManager.HasComponent<PendingBuildingDemolition>(belt));
        Assert.IsTrue(_entityManager.Exists(item));
        Assert.AreEqual(position, _entityManager.GetComponentData<GridPosition>(item).Value);
        Assert.AreEqual(.5f, _entityManager.GetComponentData<BeltMovementState>(item).Progress);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Test11_DemolishBelt_BlocksMovementOnPendingSourceOrEntryIntoPendingDestination(bool demolishSource)
    {
        // 이동 시스템이 요구하는 연구 보너스와 설정 입력을 먼저 준비한다.
        Entities.PrepareSimulationConfiguration();
        int2 posA = new int2(10, 10);
        int2 posB = new int2(11, 10);
        Entity beltA = CreateOperatingBelt(posA, DirectionEnum.Right);
        Entity beltB = CreateOperatingBelt(posB, DirectionEnum.Right);
        Entity item = Entities.CreateBeltItem(posA, DirectionEnum.Right, 0.95f, plannedProgress: 0.2f);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BeltSpatialSyncSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ItemSpatialSyncSystem>());

        Entity target = demolishSource ? beltA : beltB;
        RequestDemolish(target);
        RunDemolitionCommandPhase();
        Simulation.SetDeltaTime(0.1f);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BeltMovementDecisionSystem>());
        var movement = _entityManager.GetComponentData<BeltMovementDecision>(item);
        Assert.IsTrue(movement.IsBlocked);
        if (demolishSource)
        {
            Assert.AreEqual(0f, movement.PlannedProgress, "철거 승인된 현재 벨트는 이동을 계획하지 않는다.");
        }

        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BeltMovementExecutionSystem>());
        Assert.AreEqual(posA, _entityManager.GetComponentData<GridPosition>(item).Value,
            "철거 승인된 벨트에서 이동하거나 철거 목적지로 진입하면 안 된다.");
        float progress = _entityManager.GetComponentData<BeltMovementState>(item).Progress;
        if (demolishSource)
        {
            Assert.AreEqual(0.95f, progress);
        }
        else
        {
            Assert.Less(progress, 1f, "철거 목적지의 경계 이전에서 대기한다.");
        }

        ConfirmedBuildingDemolitionTestSystem.ConfirmApproved(_entityManager);
        Simulation.UpdateAndComplete(_lifecycleApplySystem);
        Simulation.Playback(_ecbSystem);
        Assert.AreEqual(demolishSource, _entityManager.Exists(target));
        Assert.IsTrue(_entityManager.Exists(item));
        Assert.AreEqual(posA, _entityManager.GetComponentData<GridPosition>(item).Value);
        Assert.IsTrue(_entityManager.IsComponentEnabled<BeltMovementState>(item));
    }

    [TestCase(TestBuildingIds.Splitter, false)]
    [TestCase(TestBuildingIds.Splitter, true)]
    [TestCase(TestBuildingIds.Merger, false)]
    [TestCase(TestBuildingIds.Merger, true)]
    public void Test12_ApprovedDemolition_StopsRoutingAndStoredProductOutput(
        int routerType, bool demolishOwners)
    {
        int2 routerPosition = new int2(20, 20);
        int2 sourcePosition = new int2(19, 20);
        Entity inputBelt = CreateOperatingBelt(sourcePosition, DirectionEnum.Right);
        Entity targetBelt = CreateOperatingBelt(new int2(21, 20), DirectionEnum.Right);
        Entity routedItem = Entities.CreateBeltItem(sourcePosition, DirectionEnum.Right, 1f);
        Entity router = CreateBuilding(routerType, routerPosition);
        _entityManager.AddComponentData(router, new RoutingTransferDecision(routedItem, inputBelt, targetBelt));
        if (routerType == TestBuildingIds.Splitter)
        {
            _entityManager.AddComponentData(router, new SplitterRoutingState(inputBelt, DirectionEnum.Right));
        }
        else
        {
            _entityManager.AddComponentData(router, new MergerRoutingState(targetBelt, DirectionEnum.Right));
        }

        int2 storagePosition = new int2(30, 30);
        Entity storage = Entities.CreateStorage(storagePosition, new int2(1, 1));
        Entity storageOutputBelt = CreateOperatingBelt(new int2(31, 30), DirectionEnum.Right);
        CreateStoredItem(storage, ItemTypeEnum.Iron);
        _entityManager.SetComponentData(storage,
            new BuildingItemOutputDecision(true, ItemTypeEnum.Iron_Ore, new int2(31, 30)));
        _entityManager.SetComponentEnabled<BuildingItemOutputDecision>(storage, true);

        int2 productPosition = new int2(40, 40);
        Entity producer = CreateBuilding(TestBuildingIds.Crafter, productPosition);
        Entity productOutputBelt = CreateOperatingBelt(new int2(41, 40), DirectionEnum.Right);
        CreateProductItem(producer, ItemTypeEnum.Copper);
        _entityManager.AddComponentData(producer,
            new BuildingItemOutputDecision(true, ItemTypeEnum.Iron_Ore, new int2(41, 40)));


        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BeltSpatialSyncSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ItemSpatialSyncSystem>());
        RequestDemolish(demolishOwners ? router : targetBelt);
        RequestDemolish(demolishOwners ? storage : storageOutputBelt);
        RequestDemolish(demolishOwners ? producer : productOutputBelt);
        RunDemolitionCommandPhase();

        var decisionGroup = _world.GetOrCreateSystemManaged<BuildingDecisionGroup>();
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<SplitterDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<MergerDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<StorageItemOutputDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<ProductItemOutputDecisionSystem>());
        decisionGroup.SortSystems();
        decisionGroup.Update();
        _entityManager.CompleteAllTrackedJobs();
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BeltDestinationReservationSystem>());

        Assert.IsFalse(_entityManager.IsComponentEnabled<RoutingTransferDecision>(router));
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemOutputDecision>(storage));
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemOutputDecision>(producer));
        Assert.IsFalse(_entityManager.GetComponentData<BuildingItemOutputDecision>(storage).CanOutput);
        Assert.IsFalse(_entityManager.GetComponentData<BuildingItemOutputDecision>(producer).CanOutput);

        var stateApplyGroup = _world.GetOrCreateSystemManaged<BuildingStateApplyGroup>();
        stateApplyGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<RoutingApplySystem>());
        stateApplyGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingItemStorageApplySystem>());

        stateApplyGroup.AddSystemToUpdateList(_lifecycleApplySystem);
        stateApplyGroup.SortSystems();
        ConfirmedBuildingDemolitionTestSystem.ConfirmApproved(_entityManager);
        stateApplyGroup.Update();
        Simulation.Playback(_ecbSystem);
        Assert.AreEqual(sourcePosition, _entityManager.GetComponentData<GridPosition>(routedItem).Value);
        Assert.IsTrue(_entityManager.IsComponentEnabled<BeltMovementState>(routedItem));
        Assert.AreEqual(!demolishOwners, _entityManager.Exists(router));
        Assert.AreEqual(demolishOwners, _entityManager.Exists(targetBelt));
        if (!demolishOwners)
        {
            Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, storage, ItemTypeEnum.Iron));
            Assert.AreEqual(1, _entityManager.GetBuffer<ProductSlotElement>(producer)[0].Quantity);
        }
        else
        {
            Assert.IsTrue(_entityManager.HasComponent<PendingBuildingDemolition>(storage));
            Assert.IsTrue(_entityManager.HasComponent<PendingBuildingDemolition>(producer));
            Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, storage, ItemTypeEnum.Iron));
            Assert.AreEqual(1, _entityManager.GetBuffer<ProductSlotElement>(producer)[0].Quantity);
        }
    }

    [Test]
    public void Test13_EndCommandECB_Playback_ImmediateAvailabilityForDownstreamPhases()
    {
        Entities.PrepareBuildingConfiguration(TestBuildingIds.Storage);
        // 시나리오: Phase 1 CommandGroup에서 배치 요청을 수행하면,
        // EndCommandEntityCommandBufferSystem에 의해 동일 프레임 Phase 2 진입 전에 물리적 ConstructionSite가 즉시 실체화됨.
        var commandGroup = _world.GetOrCreateSystemManaged<CommandGroup>();
        var placementCommand = _world.GetOrCreateSystem<BuildingPlacementCommandSystem>();
        var endCommandEcb = _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
        commandGroup.AddSystemToUpdateList(placementCommand);
        commandGroup.AddSystemToUpdateList(endCommandEcb);
        commandGroup.SortSystems();

        // 공간 인덱스 준비
        _world.GetOrCreateSystem<BuildingSpatialSyncSystem>();
        _world.GetOrCreateSystem<ResourceSpatialSyncSystem>();
        _world.GetOrCreateSystem<ItemSpatialSyncSystem>();

        int2 sitePos = new int2(30, 30);
        var reqEntity = BuildingPlacementRequestUtility.Submit(
            _entityManager, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), new[]
            {
                new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), sitePos, DirectionEnum.Up)
            });

        // CommandGroup 1회 실행 (BuildingPlacementCommandSystem -> EndCommandEntityCommandBufferSystem)
        commandGroup.Update();

        // 검증:
        // 1. 요청 엔티티는 Phase 1 끝에서 이미 파괴됨
        Assert.IsFalse(_entityManager.Exists(reqEntity), "배치 요청 엔티티는 CommandGroup 끝에서 파괴되어야 함");

        // 2. ConstructionSite 엔티티가 월드에 물리적으로 이미 실체화되어 존재함 (동일 프레임 Phase 2~4에서 즉시 접근 가능)
        var siteQuery = _entityManager.CreateEntityQuery(typeof(ConstructionSite), typeof(GridPosition));
        Assert.AreEqual(1, siteQuery.CalculateEntityCount(), "CommandGroup 종료 직후 동일 프레임에 ConstructionSite가 실체화되어야 함");
        var siteEntity = siteQuery.GetSingletonEntity();
        Assert.AreEqual(sitePos, _entityManager.GetComponentData<GridPosition>(siteEntity).Value);
        siteQuery.Dispose();
    }
}
