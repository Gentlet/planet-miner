using NUnit.Framework;
using PlanetMiner.Config;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: 복합 생산/물류/라우팅망의 경합·정체 복구에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: 수동 채굴/제작/벨트/라우터/창고를 정렬 그룹으로 실행해 생산/소유권/중재/불변식을 검사한다. 실제 장면/렌더/성능 검증은 아니다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase6EndToEndPipelineTests : EcsWorldTestFixture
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

        // 아이템 및 레시피 레지스트리 초기화
        ItemConfigInitSystem.InitializeItemRegistry(_entityManager);
        PrepareProductFluidDefinitions();
        Entities.PrepareBuildingConfiguration(TestBuildingIds.Crafter);
        RecipeInitSystem.InitializeRecipeRegistry(_entityManager);
        Entities.AllowAllConfiguredRecipes();

        // 테스트에 사용하는 시뮬레이션 그룹 구성
        _simulationGroup = _world.GetOrCreateSystemManaged<GameSimulationGroup>();
        var commandGroup = _world.GetOrCreateSystemManaged<CommandGroup>();
        var preparationGroup = _world.GetOrCreateSystemManaged<SimulationPreparationGroup>();
        var buildingGroup = _world.GetOrCreateSystemManaged<BuildingSimulationGroup>();
        var decisionGroup = _world.GetOrCreateSystemManaged<BuildingDecisionGroup>();
        var reservationGroup = _world.GetOrCreateSystemManaged<BuildingReservationGroup>();
        var executionGroup = _world.GetOrCreateSystemManaged<BuildingExecutionGroup>();
        var stateApplyGroup = _world.GetOrCreateSystemManaged<BuildingStateApplyGroup>();
        var synchronizationGroup = _world.GetOrCreateSystemManaged<SynchronizationGroup>();

        _simulationGroup.AddSystemToUpdateList(commandGroup);
        _simulationGroup.AddSystemToUpdateList(preparationGroup);
        _simulationGroup.AddSystemToUpdateList(buildingGroup);
        _simulationGroup.AddSystemToUpdateList(synchronizationGroup);
        buildingGroup.AddSystemToUpdateList(decisionGroup);
        buildingGroup.AddSystemToUpdateList(reservationGroup);
        buildingGroup.AddSystemToUpdateList(executionGroup);
        buildingGroup.AddSystemToUpdateList(stateApplyGroup);

        // 생산/물류 검증에 필요한 작업 자격을 준비한다. 전력은 아래 생성 helper의 격리 공급 입력을 사용한다.
        preparationGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<MinerWorkPreparationSystem>());
        preparationGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<CrafterWorkPreparationSystem>());

        // CommandGroup 시스템 등록
        commandGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<CrafterRecipeCommandSystem>());
        commandGroup.AddSystemToUpdateList(_world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>());

        // BuildingDecisionGroup 시스템 등록
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<MinerDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<StorageItemOutputDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<ProductItemOutputDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<CrafterDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<SplitterDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<MergerDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BeltMovementDecisionSystem>());
        decisionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingItemInputDecisionSystem>());

        // BuildingReservationGroup 시스템 등록
        reservationGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BeltDestinationReservationSystem>());
        reservationGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingStorageInputReservationSystem>());

        // BuildingExecutionGroup 시스템 등록
        executionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<MinerExecutionSystem>());
        executionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<CrafterExecutionSystem>());
        executionGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BeltMovementExecutionSystem>());

        // BuildingStateApplyGroup 시스템 등록
        stateApplyGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingItemStorageApplySystem>());
        stateApplyGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<CrafterStateApplySystem>());
        stateApplyGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<RoutingApplySystem>());
        stateApplyGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<ItemLifecycleApplySystem>());

        buildingGroup.AddSystemToUpdateList(_world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>());

        // SynchronizationGroup 시스템 등록
        synchronizationGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<ResourceSpatialSyncSystem>());
        synchronizationGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BeltSpatialSyncSystem>());
        synchronizationGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingSpatialSyncSystem>());
        synchronizationGroup.AddSystemToUpdateList(_world.GetOrCreateSystem<ItemSpatialSyncSystem>());
        _invariantValidationSystem = _world.GetOrCreateSystemManaged<WorldInvariantValidationSystem>();
        synchronizationGroup.AddSystemToUpdateList(_invariantValidationSystem);
        _invariantValidationSystem.ResetViolationCount();

        // 의존성 순서 정렬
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

    private Entity CreateResourceNode(int2 position, ItemTypeEnum resourceType, int amount)
        => Entities.CreateResourceNode(position, resourceType, amount);

    private Entity CreateMiner(int2 position, int2 size, DirectionEnum direction, float miningSpeed = 1.0f)
    {
        Entity miner = Entities.CreateMiner(position, size, direction, miningSpeed);
        Entities.PrepareIsolatedPowerSupply(miner);
        return miner;
    }

    private Entity CreateBelt(int2 position, DirectionEnum direction, float speed = 2.0f)
        => Entities.CreateBelt(position, direction, speed);

    private Entity CreateStorage(int2 position, int2 size, DirectionEnum direction = DirectionEnum.Up, int slotCount = 4)
        => Entities.CreateStorage(position, size, direction, slotCount);

    private Entity CreateCrafter(int2 position, int recipeId = 13000001, float speed = 2.0f)
    {
        var filter = new StorageFilter(StorageFilterMode.Whitelist);
        filter.Mask.Set((byte)ItemTypeEnum.Iron_Ore, true);
        Entity crafter = Entities.CreateCrafter(position, recipeId, speed: speed, filter: filter);
        Entities.PrepareIsolatedPowerSupply(crafter);
        return crafter;
    }

    private Entity CreateSplitter(
        int2 position,
        DirectionEnum forward = DirectionEnum.Right,
        Entity inputBelt = default,
        byte outputCursor = 0,
        ulong tick = 0,
        uint order = 0)
    {
        var entity = Entities.CreateBuilding(TestBuildingIds.Splitter, position, new int2(1, 1), forward);
        _entityManager.AddComponentData(entity, new SplitterRoutingState(inputBelt, forward, outputCursor));
        _entityManager.AddComponentData(entity, new RoutingTransferDecision(Entity.Null, Entity.Null, Entity.Null));
        _entityManager.SetComponentEnabled<RoutingTransferDecision>(entity, false);
        _entityManager.AddComponentData(entity, new PlacementStamp(tick, order));
        return entity;
    }

    private Entity CreateMerger(
        int2 position,
        DirectionEnum forward = DirectionEnum.Right,
        Entity outputBelt = default,
        byte inputCursor = 0,
        ulong tick = 0,
        uint order = 0)
    {
        var entity = Entities.CreateBuilding(TestBuildingIds.Merger, position, new int2(1, 1), forward);
        _entityManager.AddComponentData(entity, new MergerRoutingState(outputBelt, forward, inputCursor));
        _entityManager.AddComponentData(entity, new RoutingTransferDecision(Entity.Null, Entity.Null, Entity.Null));
        _entityManager.SetComponentEnabled<RoutingTransferDecision>(entity, false);
        _entityManager.AddComponentData(entity, new PlacementStamp(tick, order));
        return entity;
    }

    private void RunSimulationTicks(int tickCount, float deltaTime = 0.05f)
    {
        // 전체 그룹으로 반복하여 상류 생산과 하류 정체가 phase 경계를 통해 전달되게 한다.
        for (int i = 0; i < tickCount; i++)
        {
            _elapsedTime += deltaTime;
            _world.SetTime(new Unity.Core.TimeData(_elapsedTime, deltaTime));
            Entities.PrepareSimulationConfiguration();
            _simulationGroup.Update();
        }
    }

    [Test]
    public void Test01_EndToEnd_ContinuousProductionLogisticsAndRouting()
    {
        // 1. 배치:
        // Miner: (10, 10) Up, 철광석 노드 2개
        CreateResourceNode(new int2(10, 10), ItemTypeEnum.Iron_Ore, 2);
        CreateMiner(new int2(10, 10), new int2(1, 1), DirectionEnum.Up, miningSpeed: 2.0f);

        // 벨트: (10, 11) Up
        CreateBelt(new int2(10, 11), DirectionEnum.Up);

        // Splitter: (10, 12), Forward = Up
        // 포트 0 (Forward = Up): (10, 13) Up -> Crafter at (10, 14)
        // 포트 1 (Right = Right): (11, 12) Right -> Storage A at (12, 12)
        var splitter = CreateSplitter(new int2(10, 12), DirectionEnum.Up, outputCursor: 0);

        CreateBelt(new int2(10, 13), DirectionEnum.Up);
        var crafter = CreateCrafter(new int2(10, 14), recipeId: 13000001, speed: 2.0f);

        CreateBelt(new int2(11, 12), DirectionEnum.Right);
        var storageA = CreateStorage(new int2(12, 12), new int2(1, 1), DirectionEnum.Right);

        // 2. 초기 1틱 실행 (공간 인덱스 동기화)
        RunSimulationTicks(1);

        // 3. 50틱 시뮬레이션 실행 (채굴 -> 벨트 -> Splitter 분배)
        RunSimulationTicks(50);

        // 4. 검증:
        // 첫 번째 철광석은 Crafter로 분배되어 가공(또는 재료 버퍼 보관)
        var crafterStorage = _entityManager.GetBuffer<StorageSlotElement>(crafter);
        var crafterProducts = _entityManager.GetBuffer<ProductSlotElement>(crafter);
        bool crafterHasItem = (crafterStorage.Length > 0 || crafterProducts.Length > 0);

        // 두 번째 철광석은 Storage A로 분배되어 보관
        var storageABuffer = _entityManager.GetBuffer<StorageSlotElement>(storageA);
        bool storageAHasItem = (storageABuffer.Length > 0);

        Assert.IsTrue(crafterHasItem || storageAHasItem, "아이템이 분배기를 거쳐 Crafter 또는 Storage A로 정상 전달되어야 함.");
        Assert.AreEqual(0, _invariantValidationSystem.TotalViolationCount, "시뮬레이션 전 과정에서 불변식 위반이 없어야 함.");
    }

    [Test]
    public void Test02_DestinationContention_ArbitratedByPlacementStamp()
    {
        // 1. 배치: 단일 공유 벨트 (10, 10) Right를 두고 라우터(Splitter, Tick 20)와 건물(Storage, Tick 10)의 동시 출고 경합
        var targetBelt = CreateBelt(new int2(10, 10), DirectionEnum.Right);

        // 라우팅 엔티티: (9, 10) Splitter (Tick = 20, 후순위)
        var inputBelt = CreateBelt(new int2(8, 10), DirectionEnum.Right);
        var splitter = CreateSplitter(new int2(9, 10), DirectionEnum.Right, inputBelt: inputBelt, outputCursor: 0, tick: 20UL, order: 0U);
        var splitterItem = Entities.CreateBeltItem(new int2(8, 10), DirectionEnum.Right, progress: 1.0f);
        _entityManager.SetComponentData(splitter, new RoutingTransferDecision(splitterItem, inputBelt, targetBelt));
        _entityManager.SetComponentEnabled<RoutingTransferDecision>(splitter, true);

        // 건물 엔티티: Storage (Tick = 10, 선순위)
        var storage = CreateStorage(new int2(10, 9), new int2(1, 1), DirectionEnum.Up);
        _entityManager.AddComponentData(storage, new PlacementStamp(tick: 10UL, order: 0U));
        Entities.CreateStoredItem(storage, ItemTypeEnum.Iron_Ore);
        _entityManager.SetComponentData(storage, new BuildingItemOutputDecision(true, ItemTypeEnum.Iron_Ore, new int2(10, 10)));
        _entityManager.SetComponentEnabled<BuildingItemOutputDecision>(storage, true);

        // 2. 공간 동기화 및 1틱 시뮬레이션 (Reservation -> StateApply -> Synchronization 실행)
        _world.GetOrCreateSystem<BeltSpatialSyncSystem>().Update(_world.Unmanaged);
        _world.GetOrCreateSystem<ItemSpatialSyncSystem>().Update(_world.Unmanaged);

        var reservationGroup = _world.GetOrCreateSystemManaged<BuildingReservationGroup>();
        var stateApplyGroup = _world.GetOrCreateSystemManaged<BuildingStateApplyGroup>();
        var syncGroup = _world.GetOrCreateSystemManaged<SynchronizationGroup>();

        reservationGroup.Update();
        stateApplyGroup.Update();
        Simulation.Playback(_world.GetExistingSystemManaged<EndBuildingEntityCommandBufferSystem>());
        syncGroup.Update();

        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, storage));
        using var worldItems = _entityManager.CreateEntityQuery(typeof(ItemIdentity), typeof(BeltMovementState), typeof(GridPosition));
        using var liveItems = worldItems.ToEntityArray(Allocator.Temp);
        Assert.AreEqual(2, liveItems.Length);
        Entity output = liveItems[0] == splitterItem ? liveItems[1] : liveItems[0];
        Assert.AreEqual(ItemTypeEnum.Iron_Ore, _entityManager.GetComponentData<ItemIdentity>(output).Type);
        Assert.AreEqual(new int2(10, 10), _entityManager.GetComponentData<GridPosition>(output).Value);
        Assert.AreEqual(0f, _entityManager.GetComponentData<BeltMovementState>(output).Progress);

        // Splitter(Tick 20)는 경합 탈락하여 입력 벨트 (8, 10)에 대기 상태 유지
        Assert.AreEqual(new int2(8, 10), _entityManager.GetComponentData<GridPosition>(splitterItem).Value);
        Assert.AreEqual(1.0f, _entityManager.GetComponentData<BeltMovementState>(splitterItem).Progress);

        Assert.AreEqual(0, _invariantValidationSystem.TotalViolationCount, "경합 해결 시 불변식 위반이 없어야 함.");
    }

    [Test]
    public void Test03_Backpressure_PropagatesToMergerSplitterAndRecovers()
    {
        // 1. 배치: (10, 10) 입력 벨트 -> (11, 10) Merger -> (12, 10) 출력 벨트
        var inputBelt = CreateBelt(new int2(10, 10), DirectionEnum.Right);
        var outputBelt = CreateBelt(new int2(12, 10), DirectionEnum.Right);
        var merger = CreateMerger(new int2(11, 10), DirectionEnum.Right, outputBelt: outputBelt, inputCursor: 0);

        // 출력 벨트에 아이템 4개(최대 정원)를 배치하여 완전 정체 유발
        var item1 = Entities.CreateBeltItem(new int2(12, 10), DirectionEnum.Right, progress: 0.1f);
        var item2 = Entities.CreateBeltItem(new int2(12, 10), DirectionEnum.Right, progress: 0.35f);
        var item3 = Entities.CreateBeltItem(new int2(12, 10), DirectionEnum.Right, progress: 0.6f);
        var item4 = Entities.CreateBeltItem(new int2(12, 10), DirectionEnum.Right, progress: 0.85f);

        // 입력 벨트에 아이템 도착
        var inputItem = Entities.CreateBeltItem(new int2(10, 10), DirectionEnum.Right, progress: 1.0f);

        // 2. 5틱 시뮬레이션 실행 (정체 상태)
        RunSimulationTicks(5);

        // 3. 검증: 출력 벨트 정원 포화로 인해 Merger 커서 동결 및 입력 아이템 보존
        Assert.AreEqual(new int2(10, 10), _entityManager.GetComponentData<GridPosition>(inputItem).Value);
        Assert.AreEqual(0, _entityManager.GetComponentData<MergerRoutingState>(merger).InputCursor);

        // 4. 장애물 아이템 4개 제거(공간 확보) 및 시뮬레이션 재개
        _entityManager.DestroyEntity(item1);
        _entityManager.DestroyEntity(item2);
        _entityManager.DestroyEntity(item3);
        _entityManager.DestroyEntity(item4);
        RunSimulationTicks(5);

        // 5. 검증: 정체 해제 후 즉시 합류되어 출력 벨트로 진입
        Assert.AreEqual(new int2(12, 10), _entityManager.GetComponentData<GridPosition>(inputItem).Value);
        Assert.AreEqual(0, _invariantValidationSystem.TotalViolationCount, "정체 및 복구 전 과정에서 불변식 위반이 없어야 함.");
    }

}
