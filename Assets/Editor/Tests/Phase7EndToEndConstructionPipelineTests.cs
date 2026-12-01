using NUnit.Framework;
using Newtonsoft.Json.Linq;
using UnityEngine;
using PlanetMiner.Config;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using Unity.Transforms;

/// <summary>
/// 역할·목적: 배치→현장→완공→물류→철거·취소 통합에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: 정렬된 Command→건물→Synchronization과 Command·건물 ECB를 실행하되 도착 실물/수량은 fixture로 준비한다. 자재 운송/실제 장면은 실행하지 않고 같은 틱 철거 뒤 인덱스 갱신 전 재배치 거부를 검사한다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase7EndToEndConstructionPipelineTests : EcsWorldTestFixture
{
    private GameSimulationGroup _simulationGroup;
    private WorldInvariantValidationSystem _invariantValidationSystem;
    private float _elapsedTime;

    [SetUp]
    public override void SetUp()
    {
        base.SetUp();
        CreateGameplayPrefabDatabases();
        _elapsedTime = 0.0f;

        // 1. 아이템 및 레시피 레지스트리 초기화
        ItemConfigInitSystem.InitializeItemRegistry(_entityManager);
        PrepareProductFluidDefinitions();
        RecipeInitSystem.InitializeRecipeRegistry(_entityManager);

        // 2. BuildingConfig 기본 설정 게시 (Belt, Miner, Crafter, Storage)
        SetupBuildingConfigs();

        // 3. 최상위 시뮬레이션 그룹과 건물의 네 phase 구성
        _simulationGroup = _world.GetOrCreateSystemManaged<GameSimulationGroup>();
        var commandGroup = _world.GetOrCreateSystemManaged<CommandGroup>();
        var preparationGroup = _world.GetOrCreateSystemManaged<SimulationPreparationGroup>();
        var powerGroup = _world.GetOrCreateSystemManaged<PowerSimulationGroup>();
        var buildingGroup = _world.GetOrCreateSystemManaged<BuildingSimulationGroup>();
        var decisionGroup = _world.GetOrCreateSystemManaged<BuildingDecisionGroup>();
        var reservationGroup = _world.GetOrCreateSystemManaged<BuildingReservationGroup>();
        var executionGroup = _world.GetOrCreateSystemManaged<BuildingExecutionGroup>();
        var stateApplyGroup = _world.GetOrCreateSystemManaged<BuildingStateApplyGroup>();
        stateApplyGroup.AddSystemToUpdateList(_world.GetOrCreateSystemManaged<ConfirmedBuildingDemolitionTestSystem>());
        var synchronizationGroup = _world.GetOrCreateSystemManaged<SynchronizationGroup>();

        _simulationGroup.AddSystemToUpdateList(commandGroup);
        _simulationGroup.AddSystemToUpdateList(preparationGroup);
        _simulationGroup.AddSystemToUpdateList(powerGroup);
        _simulationGroup.AddSystemToUpdateList(buildingGroup);
        _simulationGroup.AddSystemToUpdateList(synchronizationGroup);
        buildingGroup.AddSystemToUpdateList(decisionGroup);
        buildingGroup.AddSystemToUpdateList(reservationGroup);
        buildingGroup.AddSystemToUpdateList(executionGroup);
        buildingGroup.AddSystemToUpdateList(stateApplyGroup);

        // 건설 격리 fixture도 Command → Preparation → Power → Building의 현재 순서를 따른다.
        // 실제 전력 배분은 이 사례의 범위가 아니며, 생산 확인 시 공급을 명시적인 입력으로 준비한다.
        preparationGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<MinerWorkPreparationSystem>());

        // 4. Phase 1: CommandGroup
        commandGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingPlacementCommandSystem>());
        commandGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<CrafterRecipeCommandSystem>());
        commandGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingDemolitionCommandSystem>());
        commandGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<ConstructionCancelCommandSystem>());
        commandGroup.AddSystemToUpdateList(_world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>());

        // 5. Phase 2: BuildingDecisionGroup
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<MinerDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<StorageItemOutputDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<ProductItemOutputDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<CrafterDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<SplitterDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<MergerDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BeltMovementDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingItemInputDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<ItemSpawnAdmissionDecisionSystem>());

        // 6. Phase 3: BuildingReservationGroup
        reservationGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BeltDestinationReservationSystem>());
        reservationGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingStorageInputReservationSystem>());

        // 7. Phase 4: BuildingExecutionGroup
        executionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<MinerExecutionSystem>());
        executionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<CrafterExecutionSystem>());
        executionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BeltMovementExecutionSystem>());

        // 8. Phase 5: BuildingStateApplyGroup
        stateApplyGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingItemStorageApplySystem>());
        stateApplyGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<CrafterStateApplySystem>());
        stateApplyGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<RoutingApplySystem>());
        stateApplyGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<ConstructionLifecycleApplySystem>());
        stateApplyGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingLifecycleApplySystem>());
        stateApplyGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<ItemLifecycleApplySystem>());

        buildingGroup.AddSystemToUpdateList(_world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>());

        // 9. Phase 6: SynchronizationGroup
        synchronizationGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<ResourceSpatialSyncSystem>());
        synchronizationGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BeltSpatialSyncSystem>());
        synchronizationGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingSpatialSyncSystem>());
        synchronizationGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<ItemSpatialSyncSystem>());

        _invariantValidationSystem = _world.GetOrCreateSystemManaged<WorldInvariantValidationSystem>();
        synchronizationGroup.AddSystemToUpdateList(_invariantValidationSystem);
        _invariantValidationSystem.ResetViolationCount();

        // 10. 전체 의존성 순서 정렬
        _simulationGroup.SortSystems();
        commandGroup.SortSystems();
        preparationGroup.SortSystems();
        decisionGroup.SortSystems();
        reservationGroup.SortSystems();
        executionGroup.SortSystems();
        stateApplyGroup.SortSystems();
        buildingGroup.SortSystems();
        synchronizationGroup.SortSystems();
    }

    private void SetupBuildingConfigs()
    {
        var entity = _entityManager.CreateEntity(
            typeof(BuildingConfig),
            typeof(BuildingRuntimeConfig),
            typeof(BuildingConfigElement),
            typeof(BuildingRuntimeConfigElement),
            typeof(BuildingConstructionMaterialElement));

        var configBuffer = _entityManager.GetBuffer<BuildingConfigElement>(entity);
        var runtimeBuffer = _entityManager.GetBuffer<BuildingRuntimeConfigElement>(entity);
        var matBuffer = _entityManager.GetBuffer<BuildingConstructionMaterialElement>(entity);

        // Belt: 1x1, 속도 2.0, 자재 Iron 1개
        configBuffer.Add(TestEntityFactory.BuildingDefinition(TestBuildingIds.Belt, "Belt", 2.0f, 0, true, default, new int2(1, 1)));
        runtimeBuffer.Add(new BuildingRuntimeConfigElement(TestBuildingIds.Belt, 2.0f, 0));
        matBuffer.Add(new BuildingConstructionMaterialElement(TestBuildingIds.Belt, ItemTypeEnum.Iron, 1));

        // Miner: 2x2, 채굴속도 2.0, 자재 Iron 2개
        configBuffer.Add(TestEntityFactory.BuildingDefinition(TestBuildingIds.Miner, "Miner", 2.0f, 0, true, default, new int2(2, 2)));
        runtimeBuffer.Add(new BuildingRuntimeConfigElement(TestBuildingIds.Miner, 2.0f, 0));
        matBuffer.Add(new BuildingConstructionMaterialElement(TestBuildingIds.Miner, ItemTypeEnum.Iron, 2));

        // Storage: 1x1, 슬롯 4, 자재 Iron 3개
        configBuffer.Add(TestEntityFactory.BuildingDefinition(TestBuildingIds.Storage, "Storage", 0.0f, 4, true, default, new int2(1, 1)));
        runtimeBuffer.Add(new BuildingRuntimeConfigElement(TestBuildingIds.Storage, 0.0f, 4));
        matBuffer.Add(new BuildingConstructionMaterialElement(TestBuildingIds.Storage, ItemTypeEnum.Iron, 3));

        // Crafter: 2x2, 속도 2.0, 자재 Iron 4개
        configBuffer.Add(TestEntityFactory.BuildingDefinition(TestBuildingIds.Crafter, "Crafter", 2.0f, 0, true, default, new int2(2, 2)));
        runtimeBuffer.Add(new BuildingRuntimeConfigElement(TestBuildingIds.Crafter, 2.0f, 0));
        matBuffer.Add(new BuildingConstructionMaterialElement(TestBuildingIds.Crafter, ItemTypeEnum.Iron, 4));
    }

    private void RunSimulationTicks(int tickCount, float deltaTime = 0.05f)
    {
        for (int i = 0; i < tickCount; i++)
        {
            _elapsedTime += deltaTime;
            _world.SetTime(new Unity.Core.TimeData(_elapsedTime, deltaTime));
            Entities.PrepareSimulationConfiguration();
            _simulationGroup.Update();
        }
    }

    private Entity RequestPlacement(int type, int2 pos, DirectionEnum dir = DirectionEnum.Up, int2 size = default)
    {
        if (size.x <= 0 || size.y <= 0) size = new int2(1, 1);
        return BuildingPlacementRequestUtility.Submit(
            _entityManager, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), new[]
            {
                new PlacementRequestCandidateElement(type, size, pos, dir)
            });
    }

    private void PrepareDeliveredMaterial(Entity site, ItemTypeEnum type)
    {
        var requirements = _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(site);
        int requirementIndex = -1;
        for (int i = 0; i < requirements.Length; i++)
        {
            if (requirements[i].ItemType == type)
            {
                requirementIndex = i;
                break;
            }
        }
        Assert.GreaterOrEqual(requirementIndex, 0, "준비할 자재는 현장 요구 품목이어야 한다.");
        var requirement = requirements[requirementIndex];
        requirement.DeliveredQuantity++;
        requirements[requirementIndex] = requirement;

    }

    private Entity RequestCancel(Entity site)
    {
        var request = _entityManager.CreateEntity();
        _entityManager.AddComponentData(request, new CancelConstructionRequest(site));
        return request;
    }

    private Entity RequestDemolish(Entity building)
    {
        var request = _entityManager.CreateEntity();
        _entityManager.AddComponentData(request, new DemolishBuildingRequest(building));
        return request;
    }

    private Entity CreateCompletedBelt(int2 pos, DirectionEnum dir, float speed = 2.0f)
    {
        var entity = Entities.CreateBelt(pos, dir, speed);
        TestEntityFactory.SetBuildingIdentity(_entityManager, entity, TestBuildingIds.Belt);
        _entityManager.AddComponentData(entity, new BuildingFootprint(new int2(1, 1)));
        return entity;
    }

    [Test]
    public void Test01_HappyPath_FullConstructionLifecycle_ToOperationalLogisticsAndDemolitionApproval()
    {
        // 1. Arrange: (10, 10)에 철광석 노드 생성 및 공간 인덱스 선행 동기화
        int2 minerPos = new int2(10, 10);
        Entities.CreateResourceNode(minerPos, ItemTypeEnum.Iron_Ore, 100);
        RunSimulationTicks(1);

        // 2. Act: Miner 배치 요청 (2x2 크기)
        var placeReq = RequestPlacement(TestBuildingIds.Miner, minerPos, DirectionEnum.Up, new int2(2, 2));

        // 1틱 실행 -> Phase 1에서 요청 소비 및 EndCommandECB로 현장 실체화 -> Phase 6 공간 인덱스 동기화
        RunSimulationTicks(1);

        // Assert 1: 요청 엔티티 소비 및 ConstructionSite 생성 확인
        Assert.IsFalse(_entityManager.Exists(placeReq), "배치 요청은 소비되어야 함");
        var siteQuery = _entityManager.CreateEntityQuery(typeof(ConstructionSite), typeof(GridPosition));
        Assert.AreEqual(1, siteQuery.CalculateEntityCount(), "ConstructionSite가 1개 생성되어야 함");
        var siteEntity = siteQuery.GetSingletonEntity();
        Assert.AreEqual(minerPos, _entityManager.GetComponentData<GridPosition>(siteEntity).Value);

        // 공간 인덱스 점유 확인 (2x2이므로 4개 타일 점유)
        var buildingMap = _entityManager.CreateEntityQuery(typeof(BuildingSpatialIndex)).GetSingleton<BuildingSpatialIndex>().Map;
        for (int x = 0; x < 2; x++)
        {
            for (int y = 0; y < 2; y++)
            {
                int2 tile = minerPos + new int2(x, y);
                Assert.IsTrue(buildingMap.ContainsKey(tile), $"타일 {tile}은 공간 인덱스에 등록되어야 함");
                Assert.AreEqual(0, buildingMap[tile].BuildingId);
            }
        }

        // 3. Arrange: Miner 자재 Iron 2개가 도착한 현장 상태를 준비한다.
        PrepareDeliveredMaterial(siteEntity, ItemTypeEnum.Iron);
        PrepareDeliveredMaterial(siteEntity, ItemTypeEnum.Iron);

        // 1틱 실행 -> 완공 전환 (점유 공백 없이 Miner 스폰)
        RunSimulationTicks(1);

        // Assert 2: 현장 소멸 및 완공 Miner 스폰 확인
        Assert.IsFalse(_entityManager.Exists(siteEntity), "완공 시 ConstructionSite 엔티티는 파괴되어야 함");
        var minerQuery = _entityManager.CreateEntityQuery(typeof(MinerState), typeof(GridPosition));
        Assert.AreEqual(1, minerQuery.CalculateEntityCount(), "완공된 Miner 엔티티가 존재해야 함");
        var minerEntity = minerQuery.GetSingletonEntity();
        Assert.AreEqual(minerPos, _entityManager.GetComponentData<GridPosition>(minerEntity).Value);

        // 공간 인덱스가 점유 공백 없이 즉시 Miner로 갱신되었는지 확인
        buildingMap = _entityManager.CreateEntityQuery(typeof(BuildingSpatialIndex)).GetSingleton<BuildingSpatialIndex>().Map;
        for (int x = 0; x < 2; x++)
        {
            for (int y = 0; y < 2; y++)
            {
                int2 tile = minerPos + new int2(x, y);
                Assert.IsTrue(buildingMap.ContainsKey(tile), $"타일 {tile}은 완공 건물로 점유되어야 함");
                Assert.AreEqual(TestBuildingIds.Miner, buildingMap[tile].BuildingId);
            }
        }

        // 4. Act: 30틱 동안 시뮬레이션 가동 -> 실제 채굴 발생
        Entities.PrepareIsolatedPowerSupply(minerEntity);
        RunSimulationTicks(30);

        var productBuffer = _entityManager.GetBuffer<ProductSlotElement>(minerEntity);
        Assert.Greater(productBuffer.Length, 0, "Miner가 정상 가동되어 제품 버퍼에 철광석이 생산되어야 함");

        int productCount = productBuffer[0].Quantity;
        RequestDemolish(minerEntity);
        RunSimulationTicks(1);

        Assert.IsTrue(_entityManager.HasComponent<PendingBuildingDemolition>(minerEntity));
        Assert.AreEqual(productCount, _entityManager.GetBuffer<ProductSlotElement>(minerEntity)[0].Quantity);
        buildingMap = _entityManager.CreateEntityQuery(typeof(BuildingSpatialIndex)).GetSingleton<BuildingSpatialIndex>().Map;
        for (int x = 0; x < 2; x++)
        {
            for (int y = 0; y < 2; y++)
            {
                int2 tile = minerPos + new int2(x, y);
                Assert.AreEqual(minerEntity, buildingMap[tile].Entity);
            }
        }

        // 불변식 위반 0건 확인
        Assert.AreEqual(0, _invariantValidationSystem.TotalViolationCount, "전체 라이프사이클 동안 Invariant 위반이 없어야 함");

        siteQuery.Dispose();
        minerQuery.Dispose();
    }

    [Test]
    public void MiningWithGeneralStorage_OutputsProductBeforeStoredInventory()
    {
        using var configQuery = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        var configs = _entityManager.GetBuffer<BuildingConfigElement>(configQuery.GetSingletonEntity());
        for (int i = 0; i < configs.Length; i++)
        {
            if (configs[i].BuildingId == TestBuildingIds.Miner)
            {
                var config = configs[i];
                config.ItemStorage = new BuildingItemStorageConfig { IsPresent = true, Slots = 2 };
                configs[i] = config;
                break;
            }
        }

        int2 outlet = new int2(2, 0);
        CreateCompletedBelt(outlet, DirectionEnum.Right);
        BuildingPlacementRequestUtility.SubmitSpawn(_entityManager, new SpawnBuildingRequest(TestBuildingIds.Miner, int2.zero));
        RunSimulationTicks(1);
        using var miners = _entityManager.CreateEntityQuery(typeof(MinerState));
        Entity miner = miners.GetSingletonEntity();
        Assert.IsTrue(InventorySlotUtility.TryAddProduct(_entityManager.GetBuffer<ProductSlotElement>(miner), 0, ItemTypeEnum.Iron_Ore, 1, 50));
        Entities.CreateStoredItem(miner, ItemTypeEnum.Copper, 0);

        RunSimulationTicks(1);
        using var worldItems = _entityManager.CreateEntityQuery(typeof(ItemIdentity), typeof(GridPosition));
        Entity product = worldItems.GetSingletonEntity();
        Assert.IsTrue(_entityManager.IsComponentEnabled<BeltMovementState>(product));
        Assert.AreEqual(ItemTypeEnum.Iron_Ore, _entityManager.GetComponentData<ItemIdentity>(product).Type);
        Assert.AreEqual(outlet, _entityManager.GetComponentData<GridPosition>(product).Value);
        Assert.AreEqual(0, _entityManager.GetBuffer<ProductSlotElement>(miner).Length);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, miner, ItemTypeEnum.Copper));

        _entityManager.SetComponentEnabled<DestroyItemRequest>(product, true);
        RunSimulationTicks(1);
        Entity storedItem = worldItems.GetSingletonEntity();
        Assert.IsTrue(_entityManager.IsComponentEnabled<BeltMovementState>(storedItem));
        Assert.AreEqual(ItemTypeEnum.Copper, _entityManager.GetComponentData<ItemIdentity>(storedItem).Type);
        Assert.AreEqual(outlet, _entityManager.GetComponentData<GridPosition>(storedItem).Value);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, miner, ItemTypeEnum.Copper));
        Assert.AreEqual(0, _invariantValidationSystem.TotalViolationCount);
    }

    [Test]
    public void Test02_CancelConstruction_WithPartialMaterials_ReturnsWorldItemsAndReleasesSpatial()
    {
        // 1. Arrange: Storage 배치 요청 (자재 요구량: Iron 3개)
        int2 storagePos = new int2(20, 20);
        RequestPlacement(TestBuildingIds.Storage, storagePos, DirectionEnum.Up, new int2(1, 1));
        RunSimulationTicks(1);

        var siteQuery = _entityManager.CreateEntityQuery(typeof(ConstructionSite), typeof(GridPosition));
        var siteEntity = siteQuery.GetSingletonEntity();

        // 2. Arrange: 자재 1개만 도착한 현장 상태를 준비한다.
        PrepareDeliveredMaterial(siteEntity, ItemTypeEnum.Iron);
        RunSimulationTicks(1);

        // 요구량 미충족 상태에서는 현장과 보관 자재가 유지된다.
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, siteEntity, ItemTypeEnum.Iron));

        // 3. 취소와 같은 위치의 재배치를 함께 요청한다. 배치 검증은 이전 점유를 읽는다.
        Entity cancelRequest = RequestCancel(siteEntity);
        Entity sameTickPlacement = RequestPlacement(TestBuildingIds.Storage, storagePos);

        // 1틱 실행 -> 현장 취소 및 자재 반환
        RunSimulationTicks(1);

        // Assert: 현장 엔티티 파괴, 기납입 자재는 WorldItem으로 방출
        Assert.IsFalse(_entityManager.Exists(siteEntity), "취소된 현장은 파괴되어야 함");
        Assert.IsFalse(_entityManager.Exists(cancelRequest));
        Assert.IsFalse(_entityManager.Exists(sameTickPlacement));
        Assert.AreEqual(0, siteQuery.CalculateEntityCount(), "같은 틱의 재배치는 기존 공간 점유로 거부되어야 함");
        using var returned = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Entity mat1 = returned.GetSingletonEntity();
        Assert.IsTrue(_entityManager.HasComponent<ItemIdentity>(mat1), "기납입 자재는 WorldItem으로 바닥에 방출되어야 함");

        // 공간 인덱스 점유 해제 확인
        var buildingMap = _entityManager.CreateEntityQuery(typeof(BuildingSpatialIndex)).GetSingleton<BuildingSpatialIndex>().Map;
        Assert.IsFalse(buildingMap.ContainsKey(storagePos), "취소 후 공간 인덱스 점유는 즉시 해제되어야 함");

        Assert.AreEqual(0, _invariantValidationSystem.TotalViolationCount, "취소 과정에서 Invariant 위반이 없어야 함");
        // Synchronization 이후 새 요청은 비워진 점유를 사용하고, 반환품 때문에 완공 정리 대기한다.
        Entity nextTickPlacement = RequestPlacement(TestBuildingIds.Storage, storagePos);
        RunSimulationTicks(1);
        Assert.IsFalse(_entityManager.Exists(nextTickPlacement));
        Assert.AreEqual(1, siteQuery.CalculateEntityCount());
        Entity replacementSite = siteQuery.GetSingletonEntity();
        Assert.AreNotEqual(siteEntity, replacementSite);
        Assert.AreEqual(ConstructionSiteFlags.AwaitingItemClearance,
            _entityManager.GetComponentData<ConstructionSite>(replacementSite).Flags);
        Assert.IsTrue(_entityManager.HasComponent<ItemIdentity>(mat1));
        Assert.AreEqual(0, _invariantValidationSystem.TotalViolationCount);
        siteQuery.Dispose();
    }

    [Test]
    public void Test03_BeltOverwrite_UpgradeLifecycle_SameBeltRedirectAndDifferentBeltUpgrade()
    {
        // 1. Arrange: (30, 30)에 방향 Up인 완공 벨트 사전 생성 (BuildingSpatialIndex 등록 포함)
        int2 beltPos = new int2(30, 30);
        var beltEntity = CreateCompletedBelt(beltPos, DirectionEnum.Up, speed: 2.0f);
        RunSimulationTicks(1);

        var buildingMap = _entityManager.CreateEntityQuery(typeof(BuildingSpatialIndex)).GetSingleton<BuildingSpatialIndex>().Map;
        Assert.IsTrue(buildingMap.ContainsKey(beltPos));
        Assert.AreEqual(DirectionEnum.Up, _entityManager.GetComponentData<Direction>(beltEntity).dir);

        // 2. Act: 동일 타일에 방향 Right인 Belt 배치 요청 발행
        RequestPlacement(TestBuildingIds.Belt, beltPos, DirectionEnum.Right, new int2(1, 1));
        RunSimulationTicks(1);

        // Assert 1: ConstructionSite 생성 없이 기존 벨트의 Direction만 즉시 Right로 갱신
        var siteQuery = _entityManager.CreateEntityQuery(typeof(ConstructionSite));
        Assert.AreEqual(0, siteQuery.CalculateEntityCount(), "동일 벨트 재배치 시 공사 현장은 생성되지 않아야 함");
        Assert.AreEqual(DirectionEnum.Right, _entityManager.GetComponentData<Direction>(beltEntity).dir, "기존 벨트 방향이 즉시 갱신되어야 함");

        // 3. Act: 동일 타일에 덮어쓰기 불가능한 Storage 배치 요청 발행 (충돌)
        RequestPlacement(TestBuildingIds.Storage, beltPos, DirectionEnum.Up, new int2(1, 1));
        RunSimulationTicks(1);

        // Assert 2: 충돌로 인해 배치가 거부되고 기존 벨트 유지
        Assert.AreEqual(0, siteQuery.CalculateEntityCount(), "충돌 배치 시 공사 현장이 생성되지 않아야 함");
        Assert.IsTrue(_entityManager.Exists(beltEntity), "기존 벨트는 안전하게 유지되어야 함");

        // 기존 벨트와 요청의 건물 ID가 같을 때만 방향을 변경한다.
        using (var configQuery = _entityManager.CreateEntityQuery(typeof(BuildingConfig)))
            _entityManager.GetBuffer<BuildingConfigElement>(configQuery.GetSingletonEntity()).Add(
                TestEntityFactory.BuildingDefinition(TestBuildingIds.Belt, "Belt", 2f, 0, true, footprint: new int2(1, 1), buildingId: TestBuildingIds.AlternateBelt));
        BuildingPlacementRequestUtility.Submit(_entityManager, new BuildingPlacementRequest(), new[]
        {
            new PlacementRequestCandidateElement(TestBuildingIds.AlternateBelt, new int2(1, 1), beltPos, DirectionEnum.Down)
        });
        RunSimulationTicks(1);
        Assert.AreEqual(0, siteQuery.CalculateEntityCount());
        Assert.AreEqual(TestBuildingIds.Belt, _entityManager.GetComponentData<BuildingIdentity>(beltEntity).BuildingId);
        Assert.AreEqual(DirectionEnum.Right, _entityManager.GetComponentData<Direction>(beltEntity).dir);
        Assert.AreEqual(0, _invariantValidationSystem.TotalViolationCount);
        siteQuery.Dispose();
    }

    [Test]
    public void Test04_ImmediateRepositioning_DemolishAndReconstructOnSameTile()
    {
        // 1. Arrange: (40, 40)에 Storage 완공 건물 생성
        int2 tilePos = new int2(40, 40);
        var storage = Entities.CreateStorage(tilePos, new int2(1, 1), DirectionEnum.Up, slotCount: 4);
        RunSimulationTicks(1);

        var buildingMap = _entityManager.CreateEntityQuery(typeof(BuildingSpatialIndex)).GetSingleton<BuildingSpatialIndex>().Map;
        Assert.IsTrue(buildingMap.ContainsKey(tilePos));

        _world.GetExistingSystemManaged<ConfirmedBuildingDemolitionTestSystem>().PrepareRefundCrew = true;
        RequestDemolish(storage);
        RunSimulationTicks(1);

        Assert.IsFalse(_entityManager.Exists(storage), "건물이 철거되어야 함");
        buildingMap = _entityManager.CreateEntityQuery(typeof(BuildingSpatialIndex)).GetSingleton<BuildingSpatialIndex>().Map;
        Assert.IsFalse(buildingMap.ContainsKey(tilePos), "공간 인덱스에서 점유가 해제되어야 함");

        using var groundItems = _entityManager.CreateEntityQuery(typeof(ItemIdentity), typeof(GridPosition));
        Assert.AreEqual(0, groundItems.CalculateEntityCount());

        RequestPlacement(TestBuildingIds.Belt, tilePos, DirectionEnum.Up, new int2(1, 1));
        RunSimulationTicks(1);

        // Assert: 이전 건물의 잔여 데이터 누수(Spatial Leak) 없이 신규 ConstructionSite가 정상 생성됨
        var siteQuery = _entityManager.CreateEntityQuery(typeof(ConstructionSite), typeof(GridPosition));
        Assert.AreEqual(1, siteQuery.CalculateEntityCount(), "철거된 자리에 신규 공사 현장이 정상 생성되어야 함");
        var siteEntity = siteQuery.GetSingletonEntity();
        Assert.AreEqual(tilePos, _entityManager.GetComponentData<GridPosition>(siteEntity).Value);
        Assert.AreEqual(ConstructionSiteFlags.None, _entityManager.GetComponentData<ConstructionSite>(siteEntity).Flags, "바닥이 정리되었으므로 AwaitingItemClearance 플래그가 없어야 함");

        // 4. Arrange / Act: 신규 Belt 자재의 도착 상태를 준비한 뒤 완공한다.
        PrepareDeliveredMaterial(siteEntity, ItemTypeEnum.Iron);
        RunSimulationTicks(1);

        // Assert: 완공된 Belt가 타일을 정상 점유
        buildingMap = _entityManager.CreateEntityQuery(typeof(BuildingSpatialIndex)).GetSingleton<BuildingSpatialIndex>().Map;
        Assert.IsTrue(buildingMap.ContainsKey(tilePos));
        Assert.AreEqual(TestBuildingIds.Belt, buildingMap[tilePos].BuildingId);

        Assert.AreEqual(0, _invariantValidationSystem.TotalViolationCount);
        siteQuery.Dispose();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void StorageByBuildingId_UsesSelectedUnlockCostSizePrefabCapacityAndRefund(bool separateMaterials)
    {
        // 표시 이름이 같은 창고 두 개의 해금, 크기, 비용과 용량을 건물 ID로 구분한다.
        const int alternateStorageId = 11000517;
        var json = JObject.Parse(Resources.Load<TextAsset>(BuildingConfigLoader.DefaultResourcePath).text);
        var rows = (JArray)json["buildingDefinitions"];
        var materialTable = JObject.Parse(Resources.Load<TextAsset>(BuildingConfigLoader.DefaultMaterialsResourcePath).text);
        var materials = (JArray)materialTable["buildingConstructionMaterials"];
        if (!separateMaterials)
        {
            foreach (JObject row in rows)
            {
                var nestedMaterials = new JArray();
                foreach (JObject material in materials)
                {
                    if (row.Value<int>("buildingId") == material.Value<int>("buildingId"))
                    {
                        nestedMaterials.Add(new JObject { ["itemId"] = material["itemId"], ["quantity"] = material["quantity"] });
                    }
                }
                row["materials"] = nestedMaterials;
            }
        }
        JObject storageDefinition = null;
        foreach (JObject row in rows)
            if (row["buildingId"].Value<int>() == TestBuildingIds.Storage) storageDefinition = (JObject)row.DeepClone();
        storageDefinition["displayName"] = "Storage";
        storageDefinition["features"]["itemStorage"]["slots"] = 7;
        storageDefinition["footprint"] = new JArray(2, 3);
        storageDefinition["isUnlockedByDefault"] = false;
        storageDefinition["requiredResearchId"] = 14000005;
        storageDefinition["buildingId"] = alternateStorageId;
        var storageMaterial = new JObject { ["itemId"] = 12000006, ["quantity"] = 3 };
        rows.Add(storageDefinition);
        if (separateMaterials)
        {
            storageMaterial["buildingId"] = alternateStorageId;
            materials.Add(storageMaterial);
        }
        else
        {
            storageDefinition["materials"] = new JArray(storageMaterial);
        }
        string buildingJson = json.ToString();
        bool parsed = separateMaterials
            ? BuildingConfigLoader.TryParseJson(buildingJson, materialTable.ToString(), out var configs, out var costs, itemIds: RegisteredItemIds())
            : BuildingConfigLoader.TryParseJson(buildingJson, out configs, out costs, itemIds: RegisteredItemIds());
        Assert.IsTrue(parsed);
        using (var oldConfig = _entityManager.CreateEntityQuery(typeof(BuildingConfig)))
            _entityManager.DestroyEntity(oldConfig.GetSingletonEntity());
        Entity configEntity = BuildingConfigLoader.PublishConfig(_entityManager, configs, costs);
        Assert.AreNotEqual(Entity.Null, configEntity);
        using (var dbQuery = _entityManager.CreateEntityQuery(typeof(BuildingPrefabDatabase)))
        {
            Entity storagePrefab = _entityManager.CreateEntity(typeof(Prefab), typeof(LocalTransform), typeof(PostTransformMatrix));
            _entityManager.SetComponentData(storagePrefab, LocalTransform.Identity);
            _entityManager.SetComponentData(storagePrefab, new PostTransformMatrix { Value = float4x4.Scale(1.25f) });
            var prefabs = _entityManager.GetBuffer<BuildingPrefabElement>(dbQuery.GetSingletonEntity());
            prefabs.Add(new BuildingPrefabElement(prefabs[0].Prefab, alternateStorageId + 1));
            prefabs.Add(new BuildingPrefabElement(storagePrefab, alternateStorageId));
        }
        int2 position = new int2(50, 50);
        var candidate = new PlacementRequestCandidateElement(alternateStorageId, new int2(2, 3), position, DirectionEnum.Right);
        BuildingPlacementRequestUtility.Submit(_entityManager, new BuildingPlacementRequest(), new[] { candidate });
        RunSimulationTicks(1);
        using var sites = _entityManager.CreateEntityQuery(typeof(ConstructionSite));
        Assert.AreEqual(0, sites.CalculateEntityCount(), "잠긴 창고는 같은 이름의 창고가 해금되어 있어도 배치할 수 없다.");
        var configBuffer = _entityManager.GetBuffer<BuildingConfigElement>(configEntity);
        Assert.IsTrue(BuildingConfigLookupUtility.SetBuildingUnlocked(ref configBuffer, alternateStorageId, true));
        var preview = new System.Collections.Generic.List<BuildingToolPreviewItem>();
        foreach (int id in new[] { 0, alternateStorageId + 1 })
        {
            var wrongId = new PlacementRequestCandidateElement(id, new int2(2, 3),
                position, DirectionEnum.Right);
            Assert.IsFalse(BuildingToolWorld.Preview(_entityManager, new[] { wrongId }, preview));
            Assert.AreEqual(PlacementValidationCode.UnknownBuildingId, preview[0].Validation.Code);
            BuildingPlacementRequestUtility.Submit(_entityManager, new BuildingPlacementRequest(), new[] { wrongId });
        }
        Assert.IsFalse(BuildingToolWorld.Preview(_entityManager, new[] { candidate }, preview));
        Assert.AreEqual(PlacementValidationCode.InvalidBuildingDirection, preview[0].Validation.Code);
        BuildingPlacementRequestUtility.Submit(_entityManager, new BuildingPlacementRequest(), new[] { candidate });
        RunSimulationTicks(1);
        Assert.AreEqual(0, sites.CalculateEntityCount());
        candidate.Direction = DirectionEnum.Up;
        Assert.IsTrue(BuildingToolWorld.Preview(_entityManager, new[] { candidate }, preview));
        BuildingPlacementRequestUtility.Submit(_entityManager, new BuildingPlacementRequest(), new[] { candidate });
        RunSimulationTicks(1);
        Entity site = sites.GetSingletonEntity();
        Assert.AreEqual(alternateStorageId, _entityManager.GetComponentData<ConstructionSite>(site).TargetBuildingId);
        PlacementStamp stamp = _entityManager.GetComponentData<PlacementStamp>(site);
        var requirements = _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(site);
        Assert.AreEqual(1, requirements.Length);
        Assert.AreEqual(ItemTypeEnum.Copper, requirements[0].ItemType);
        Assert.AreEqual(3, requirements[0].RequiredQuantity);
        PrepareDeliveredMaterial(site, ItemTypeEnum.Copper);
        PrepareDeliveredMaterial(site, ItemTypeEnum.Copper);
        RunSimulationTicks(1);
        Assert.IsTrue(_entityManager.Exists(site), "해당 건물의 모든 자재가 도착해야 완공한다.");
        PrepareDeliveredMaterial(site, ItemTypeEnum.Copper);
        RunSimulationTicks(1);
        Assert.IsFalse(_entityManager.Exists(site));
        var map = _entityManager.CreateEntityQuery(typeof(BuildingSpatialIndex)).GetSingleton<BuildingSpatialIndex>().Map;
        Entity building = map[position].Entity;
        Assert.AreEqual(alternateStorageId, _entityManager.GetComponentData<BuildingIdentity>(building).BuildingId);
        Assert.AreEqual(7, _entityManager.GetComponentData<Storage>(building).SlotCount);
        Assert.AreEqual(float4x4.Scale(1.25f), _entityManager.GetComponentData<PostTransformMatrix>(building).Value,
            "선택한 창고 프리팹의 고유 표시 변환을 보존한다.");
        Assert.AreEqual(new int2(2, 3), _entityManager.GetComponentData<BuildingFootprint>(building).Size);
        Assert.AreEqual(stamp, _entityManager.GetComponentData<PlacementStamp>(building));
        Assert.AreEqual(DirectionEnum.Up, _entityManager.GetComponentData<Direction>(building).dir);
        for (int y = 0; y < 3; y++)
            for (int x = 0; x < 2; x++)
                Assert.AreEqual(alternateStorageId, map[position + new int2(x, y)].BuildingId);
        int2 directPosition = new int2(70, 70);
        BuildingPlacementRequestUtility.SubmitSpawn(_entityManager,
            new SpawnBuildingRequest(alternateStorageId, directPosition, DirectionEnum.Left));
        RunSimulationTicks(1);
        map = _entityManager.CreateEntityQuery(typeof(BuildingSpatialIndex)).GetSingleton<BuildingSpatialIndex>().Map;
        Entity direct = map[directPosition].Entity;
        Assert.AreEqual(alternateStorageId, _entityManager.GetComponentData<BuildingIdentity>(direct).BuildingId);
        Assert.AreEqual(new int2(2, 3), _entityManager.GetComponentData<BuildingFootprint>(direct).Size);
        Assert.AreEqual(7, _entityManager.GetComponentData<Storage>(direct).SlotCount);
        Assert.AreEqual(float4x4.Scale(1.25f), _entityManager.GetComponentData<PostTransformMatrix>(direct).Value);
        _world.GetExistingSystemManaged<ConfirmedBuildingDemolitionTestSystem>().PrepareRefundCrew = true;
        RequestDemolish(building);
        RunSimulationTicks(1);
        Assert.IsFalse(_entityManager.Exists(building));
        using var refunds = _entityManager.CreateEntityQuery(typeof(BuildingDemolitionResult), typeof(DroneDemolitionRefundElement));
        Entity root = refunds.GetSingletonEntity();
        var refund = _entityManager.GetBuffer<DroneDemolitionRefundElement>(root, true);
        Assert.AreEqual(1, refund.Length);
        Assert.AreEqual(ItemTypeEnum.Copper, refund[0].ItemType);
        Assert.AreEqual(3, refund[0].Quantity, "선택한 창고의 건설비 전량만 환급한다.");
        using var items = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Assert.AreEqual(0, items.CalculateEntityCount());
        Assert.AreEqual(0, _invariantValidationSystem.TotalViolationCount);
    }

}
