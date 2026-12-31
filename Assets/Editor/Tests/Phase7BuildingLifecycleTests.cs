using System.Text.RegularExpressions;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// 역할·목적: 직접 건물 스폰 요청 소비와 런타임 초기화에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: 테스트가 만든 ECS 프리팹/설정/요청으로 컴포넌트·버퍼·기본 footprint·실패 소비를 검사한다. 런타임 UI/자재 운송 Producer는 실행하지 않는다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase7BuildingLifecycleTests : EcsWorldTestFixture
{
    private SystemHandle _lifecycleSystem;
    private EndBuildingEntityCommandBufferSystem _ecbSystem;

    [SetUp]
    public override void SetUp()
    {
        base.SetUp();
        CreateGameplayPrefabDatabases();
        _lifecycleSystem = _world.GetOrCreateSystem<BuildingLifecycleApplySystem>();
        _ecbSystem = _world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
    }

    private void RunLifecyclePhase()
    {
        Entities.PrepareBuildingConfiguration(TestBuildingIds.Belt, TestBuildingIds.Miner, TestBuildingIds.Crafter,
            TestBuildingIds.Storage, TestBuildingIds.MainFacility, TestBuildingIds.Splitter, TestBuildingIds.Merger);
        // 요청 소비/인스턴스화의 같은 ECB를 재생한 뒤 공통/종류별 초기 상태를 검사한다.
        Simulation.UpdateAndComplete(_lifecycleSystem);
        Simulation.Playback(_ecbSystem);
    }

    [TestCase(11000002, false, true, true, true)]
    [TestCase(11000002, true, true, true, true)]
    [TestCase(11000003, false, true, true, true)]
    [TestCase(11000004, false, false, true, true)]
    [TestCase(11000006, false, false, false, true)]
    [TestCase(11000007, false, false, false, false)]
    [TestCase(11000008, false, false, true, true)]
    [TestCase(11000009, false, false, true, true)]
    [TestCase(11000010, false, false, false, false)]
    public void EmptyBuildingKeepsItsOutletAcrossAttachmentAndSave(int id, bool addStorage,
        bool hasProducts, bool hasDecision, bool hasOutlet)
    {
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(BuildingConfigLoader.DefaultResourcePath,
            out var configs, out _, itemIds: RegisteredItemIds()));
        var config = configs.Find(row => row.BuildingId == id);
        Assert.AreEqual(id, config.BuildingId);
        if (addStorage)
        {
            config.ItemStorage = new BuildingItemStorageConfig { IsPresent = true, Slots = 2 };
        }
        config.Power.Generation.FuelStorage.BeltOutput = false;
        var owner = _entityManager.CreateEntity(typeof(BuildingConfig), typeof(BuildingConfigElement));
        _entityManager.GetBuffer<BuildingConfigElement>(owner).Add(config);
        var building = _entityManager.CreateEntity();
        var ecb = new EntityCommandBuffer(Unity.Collections.Allocator.Temp);
        try
        {
            BuildingLifecycleUtility.AttachConfiguredFeatures(ref ecb, building, config, DirectionEnum.Up);
            ecb.Playback(_entityManager);
        }
        finally
        {
            ecb.Dispose();
        }

        Assert.AreEqual(hasProducts, _entityManager.HasBuffer<ProductSlotElement>(building));
        Assert.AreEqual(hasProducts, _entityManager.HasBuffer<ProductResult>(building));
        Assert.AreEqual(config.Crafting.IsPresent && hasDecision, _entityManager.HasComponent<ProductOutputCursor>(building));
        Assert.AreEqual(hasDecision, _entityManager.HasComponent<BuildingItemOutputDecision>(building));
        if (hasDecision)
        {
            Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemOutputDecision>(building));
        }
        Assert.AreEqual(hasOutlet, hasDecision || _entityManager.HasComponent<SplitterRoutingState>(building));
        if (config.Crafting.IsPresent || config.Research.IsPresent)
        {
            Assert.IsTrue(_entityManager.HasBuffer<BuildingInputSlotElement>(building));
            Assert.AreEqual(0, _entityManager.GetBuffer<StorageSlotElement>(building).Length);
            Assert.IsFalse(_entityManager.HasComponent<GeneralItemStorage>(building));
        }

        var snapshot = new GameWorldSnapshot();
        snapshot.Buildings.Add(new SavedBuilding
        {
            Id = "source", BuildingTypeId = id, Origin = GameWorldSnapshot.WriteCell(int2.zero), Direction = DirectionEnum.Up
        });
        var cells = SavedBeltPathCells.FromSnapshot(_entityManager, snapshot);
        Assert.AreEqual(hasOutlet, cells.HasBuildingOutput(int2.zero, new int2(0, -1)));
    }

    [TestCase(DirectionEnum.Up, 0f, 1f)]
    [TestCase(DirectionEnum.Right, 1f, 0f)]
    [TestCase(DirectionEnum.Down, 0f, -1f)]
    [TestCase(DirectionEnum.Left, -1f, 0f)]
    public void Test01_SpawnBuilding_Belt_Prefab_InitializesAllComponents(DirectionEnum direction, float forwardX, float forwardY)
    {
        // 1. 명시적인 테스트 프리팹 DB 환경: Belt 스폰 요청 발행
        var reqEntity = _entityManager.CreateEntity();
        _entityManager.AddComponentData(reqEntity, new SpawnBuildingRequest(
            TestBuildingIds.Belt,
            new int2(5, 7),
            direction,
            default,
            new PlacementStamp(10, 1, 17)
        ));

        // 2. 시스템 실행 및 ECB Playback
        RunLifecyclePhase();

        // 3. 요청 엔티티 파괴 확인 (Consume-on-Apply)
        Assert.IsFalse(_entityManager.Exists(reqEntity), "스폰 요청 엔티티는 단일 프레임 내에 파괴되어야 함");

        // 4. 생성된 건물 엔티티 검증
        var query = _entityManager.CreateEntityQuery(typeof(BuildingIdentity), typeof(GridPosition), typeof(BeltComponent));
        Assert.AreEqual(1, query.CalculateEntityCount(), "Belt 건물 엔티티가 1개 생성되어야 함");

        var building = query.GetSingletonEntity();
        Assert.AreEqual(TestBuildingIds.Belt, _entityManager.GetComponentData<BuildingIdentity>(building).BuildingId);
        Assert.AreEqual(new int2(1, 1), _entityManager.GetComponentData<BuildingFootprint>(building).Size);
        Assert.AreEqual(new int2(5, 7), _entityManager.GetComponentData<GridPosition>(building).Value);
        Assert.AreEqual(direction, _entityManager.GetComponentData<Direction>(building).dir);
        Assert.AreEqual(new PlacementStamp(10, 1, 17), _entityManager.GetComponentData<PlacementStamp>(building));
        Assert.AreEqual(2.0f, _entityManager.GetComponentData<BeltComponent>(building).Speed);
        var visual = _entityManager.GetComponentData<LocalTransform>(building);
        Assert.AreEqual(new float3(5, 7, 0), visual.Position);
        Assert.AreEqual(1f, visual.Scale);
        Assert.IsFalse(_entityManager.HasComponent<PostTransformMatrix>(building));
        Assert.Less(math.distance(new float3(forwardX, forwardY, 0f), math.rotate(visual.Rotation, new float3(0f, 1f, 0f))), 0.0001f,
            "벨트 이미지의 화살표는 출력 방향과 일치해야 한다.");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Test11_UnstampedSpawn_IsNewInstallation_AndExplicitZeroIsPreserved(bool rawRequests)
    {
        var firstRequest = new SpawnBuildingRequest(TestBuildingIds.Storage, new int2(5, 0));
        var laterRequest = new SpawnBuildingRequest(TestBuildingIds.Storage, new int2(-5, 0));
        if (rawRequests)
        {
            _entityManager.AddComponentData(_entityManager.CreateEntity(), firstRequest);
            _entityManager.AddComponentData(_entityManager.CreateEntity(), laterRequest);
        }
        else
        {
            BuildingPlacementRequestUtility.SubmitSpawn(_entityManager, firstRequest);
            BuildingPlacementRequestUtility.SubmitSpawn(_entityManager, laterRequest);
        }
        BuildingPlacementRequestUtility.SubmitSpawn(_entityManager,
            new SpawnBuildingRequest(TestBuildingIds.Belt, new int2(0, 5), stamp: new PlacementStamp(0, 0)));
        RunLifecyclePhase();

        Entity first = Entity.Null;
        Entity later = Entity.Null;
        using var query = _entityManager.CreateEntityQuery(typeof(BuildingIdentity), typeof(GridPosition));
        using var buildings = query.ToEntityArray(Unity.Collections.Allocator.Temp);
        foreach (Entity building in buildings)
        {
            int2 position = _entityManager.GetComponentData<GridPosition>(building).Value;
            if (position.Equals(new int2(5, 0))) first = building;
            if (position.Equals(new int2(-5, 0))) later = building;
            if (position.Equals(new int2(0, 5)))
                Assert.AreEqual(new PlacementStamp(0, 0), _entityManager.GetComponentData<PlacementStamp>(building));
        }
        Assert.AreNotEqual(Entity.Null, first);
        Assert.AreNotEqual(Entity.Null, later);
        var firstStamp = _entityManager.GetComponentData<PlacementStamp>(first);
        var laterStamp = _entityManager.GetComponentData<PlacementStamp>(later);
        Assert.Greater(firstStamp.Tick, 0UL);
        Assert.Greater(firstStamp.ReceiptSequence, 0UL);
        Assert.AreEqual(rawRequests ? firstStamp.ReceiptSequence : firstStamp.ReceiptSequence + 1, laterStamp.ReceiptSequence);
        using var sequence = _entityManager.CreateEntityQuery(typeof(BuildingPlacementReceiptSequence));
        Assert.AreEqual(laterStamp.ReceiptSequence + 1, sequence.GetSingleton<BuildingPlacementReceiptSequence>().NextValue,
            "명시한 0/0 표식은 새 접수 순번을 소모하지 않는다.");
        Assert.AreEqual(!rawRequests, DroneSchedulingUtility.ComparePlacement(_entityManager, first, later) < 0,
            "SubmitSpawn은 실제 접수 순서, 원시 생략 요청의 동일 준비 묶음은 좌표 순서로 비교한다.");
    }

    [Test]
    public void DirectSpawnRejectsUnpairedUndergroundButKeepsNextRequest()
    {
        Entities.PrepareBuildingConfiguration(TestBuildingIds.Belt, TestBuildingIds.Storage);
        using var configs = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        var definitions = _entityManager.GetBuffer<BuildingConfigElement>(configs.GetSingletonEntity());
        for (int i = 0; i < definitions.Length; i++)
        {
            var config = definitions[i];
            if (config.BuildingId != TestBuildingIds.Belt) continue;
            config.Underground = new UndergroundTransportConfig { Kind = UndergroundTransportKind.Belt, MaximumGap = 3, Speed = 1f };
            definitions[i] = config;
        }

        Entity skipped = BuildingPlacementRequestUtility.SubmitSpawn(_entityManager,
            new SpawnBuildingRequest(TestBuildingIds.Belt, int2.zero, DirectionEnum.Right));
        Entity accepted = BuildingPlacementRequestUtility.SubmitSpawn(_entityManager,
            new SpawnBuildingRequest(TestBuildingIds.Storage, new int2(3, 0)));
        RunLifecyclePhase();

        Assert.IsFalse(_entityManager.Exists(skipped));
        Assert.IsFalse(_entityManager.Exists(accepted));
        using var buildings = _entityManager.CreateEntityQuery(typeof(BuildingIdentity));
        Assert.AreEqual(TestBuildingIds.Storage, buildings.GetSingleton<BuildingIdentity>().BuildingId);
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager));
    }

    [Test]
    public void SpawnAttachesTheMiningFilterOnlyToRestrictedMiners()
    {
        Entities.PrepareBuildingConfiguration(TestBuildingIds.Miner);
        using var config = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        var definitions = _entityManager.GetBuffer<BuildingConfigElement>(config.GetSingletonEntity());
        for (int i = 0; i < definitions.Length; i++)
        {
            var row = definitions[i];
            if (row.BuildingId != TestBuildingIds.Miner) continue;
            row.MiningTargets.Items.Set(ItemIndex.Coal.Value, true);
            definitions[i] = row;
        }
        BuildingPlacementRequestUtility.SubmitSpawn(_entityManager, new SpawnBuildingRequest(TestBuildingIds.Miner, new int2(2, 4)));
        Simulation.UpdateAndComplete(_lifecycleSystem);
        Simulation.Playback(_ecbSystem);
        using var miners = _entityManager.CreateEntityQuery(typeof(MinerState));
        var filter = _entityManager.GetComponentData<MiningResourceFilter>(miners.GetSingletonEntity());
        Assert.IsTrue(filter.Allows(ItemIndex.Coal));
        Assert.IsFalse(filter.Allows(ItemIndex.Iron_Ore));
    }

    [Test]
    public void Test02_SpawnBuilding_Miner_InitializesStateDecisionAndBuffers()
    {
        // 1. Miner 스폰 요청 발행
        var reqEntity = _entityManager.CreateEntity();
        _entityManager.AddComponentData(reqEntity, new SpawnBuildingRequest(
            TestBuildingIds.Miner,
            new int2(2, 4),
            DirectionEnum.Up,
            default,
            new PlacementStamp(5, 0)
        ));

        RunLifecyclePhase();

        // 2. Miner 엔티티 검증
        var query = _entityManager.CreateEntityQuery(typeof(BuildingIdentity), typeof(MinerState));
        Assert.AreEqual(1, query.CalculateEntityCount(), "Miner 건물 엔티티가 1개 생성되어야 함");

        var miner = query.GetSingletonEntity();
        Assert.AreEqual(TestBuildingIds.Miner, _entityManager.GetComponentData<BuildingIdentity>(miner).BuildingId);
        Assert.AreEqual(new int2(2, 2), _entityManager.GetComponentData<BuildingFootprint>(miner).Size);
        Assert.IsFalse(_entityManager.HasComponent<MiningResourceFilter>(miner));
        Assert.AreEqual(1.0f, _entityManager.GetComponentData<MinerState>(miner).MiningSpeed);
        Assert.AreEqual(0.0f, _entityManager.GetComponentData<MinerState>(miner).Progress);

        // 의사결정 컴포넌트 존재 및 기본 비활성화 확인
        Assert.IsTrue(_entityManager.HasComponent<MinerDecision>(miner));
        Assert.IsFalse(_entityManager.IsComponentEnabled<MinerDecision>(miner), "MinerDecision은 기본 비활성화 상태여야 함");

        Assert.IsTrue(_entityManager.HasComponent<BuildingItemOutputDecision>(miner));
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemOutputDecision>(miner), "BuildingItemOutputDecision은 기본 비활성화 상태여야 함");

        // 생산 관련 버퍼 확인
        Assert.IsTrue(_entityManager.HasBuffer<ProductSlotElement>(miner), "ProductSlotElement 버퍼가 있어야 함");
        Assert.IsTrue(_entityManager.HasBuffer<ProductResult>(miner), "ProductResult 버퍼가 있어야 함");
    }

    [Test]
    public void Test03_SpawnBuilding_Crafter_InitializesStateDecisionAndBuffers()
    {
        // 1. Crafter 스폰 요청 발행
        var reqEntity = _entityManager.CreateEntity();
        _entityManager.AddComponentData(reqEntity, new SpawnBuildingRequest(
            TestBuildingIds.Crafter,
            new int2(10, 10),
            DirectionEnum.Left
        ));

        RunLifecyclePhase();

        var query = _entityManager.CreateEntityQuery(typeof(BuildingIdentity), typeof(CrafterState));
        Assert.AreEqual(1, query.CalculateEntityCount(), "Crafter 건물 엔티티가 1개 생성되어야 함");

        var crafter = query.GetSingletonEntity();
        Assert.AreEqual(TestBuildingIds.Crafter, _entityManager.GetComponentData<BuildingIdentity>(crafter).BuildingId);
        Assert.AreEqual(new int2(2, 2), _entityManager.GetComponentData<BuildingFootprint>(crafter).Size);
        Assert.AreEqual(0, _entityManager.GetComponentData<CrafterState>(crafter).SelectedRecipeId);
        Assert.AreEqual(CrafterStatusEnum.NoRecipe, _entityManager.GetComponentData<CrafterState>(crafter).Status);

        Assert.IsTrue(_entityManager.HasComponent<CrafterDecision>(crafter));
        Assert.IsFalse(_entityManager.IsComponentEnabled<CrafterDecision>(crafter));

        Assert.IsTrue(_entityManager.HasComponent<CrafterStateDecision>(crafter));
        Assert.IsFalse(_entityManager.IsComponentEnabled<CrafterStateDecision>(crafter));
        Assert.AreEqual(0, _entityManager.GetComponentData<Storage>(crafter).SlotCount);
        Assert.AreEqual(0, _entityManager.GetBuffer<BuildingInputSlotElement>(crafter).Length);
        var filter = _entityManager.GetComponentData<StorageFilter>(crafter);
        Assert.AreEqual(StorageFilterMode.Whitelist, filter.Mode);
        Assert.IsFalse(filter.IsItemAllowed(ItemIndex.Iron_Ore));

        // 입력 보관 버퍼 및 출력 버퍼 모두 확인
        Assert.IsTrue(_entityManager.HasBuffer<StorageSlotElement>(crafter), "재료 보관용 StorageSlotElement 버퍼가 있어야 함");
        Assert.IsTrue(_entityManager.HasBuffer<ProductSlotElement>(crafter), "완성품용 ProductSlotElement 버퍼가 있어야 함");
        Assert.IsTrue(_entityManager.HasBuffer<ProductResult>(crafter), "생산 결과용 ProductResult 버퍼가 있어야 함");
        Assert.IsTrue(_entityManager.HasComponent<BuildingItemOutputDecision>(crafter));
    }

    [Test]
    public void Test04_SpawnBuilding_Storage_InitializesStorageAndFilter()
    {
        // 1. Storage 스폰 요청 발행
        var reqEntity = _entityManager.CreateEntity();
        _entityManager.AddComponentData(reqEntity, new SpawnBuildingRequest(
            TestBuildingIds.Storage,
            new int2(0, 0)
        ));

        RunLifecyclePhase();

        var query = _entityManager.CreateEntityQuery(typeof(BuildingIdentity), typeof(Storage));
        Assert.AreEqual(1, query.CalculateEntityCount(), "Storage 건물 엔티티가 1개 생성되어야 함");

        var storage = query.GetSingletonEntity();
        Assert.AreEqual(TestBuildingIds.Storage, _entityManager.GetComponentData<BuildingIdentity>(storage).BuildingId);
        Assert.AreEqual(new int2(1, 1), _entityManager.GetComponentData<BuildingFootprint>(storage).Size);
        Assert.AreEqual(20, _entityManager.GetComponentData<Storage>(storage).SlotCount, "기본 슬롯 수는 20이어야 함");
        Assert.IsTrue(_entityManager.HasBuffer<StorageSlotElement>(storage));
        Assert.IsTrue(_entityManager.HasComponent<StorageFilter>(storage));
        Assert.IsTrue(_entityManager.HasComponent<BuildingItemOutputDecision>(storage));
    }

    [Test]
    public void Test05_SpawnBuilding_SplitterAndMerger_InitializesRoutingStates()
    {
        // 1. Splitter 및 Merger 스폰 요청 발행
        var reqSplitter = _entityManager.CreateEntity();
        _entityManager.AddComponentData(reqSplitter, new SpawnBuildingRequest(
            TestBuildingIds.Splitter,
            new int2(1, 1),
            DirectionEnum.Down
        ));

        var reqMerger = _entityManager.CreateEntity();
        _entityManager.AddComponentData(reqMerger, new SpawnBuildingRequest(
            TestBuildingIds.Merger,
            new int2(3, 3),
            DirectionEnum.Left
        ));

        RunLifecyclePhase();

        // 2. Splitter 검증
        var querySplitter = _entityManager.CreateEntityQuery(typeof(SplitterRoutingState));
        Assert.AreEqual(1, querySplitter.CalculateEntityCount());
        var splitter = querySplitter.GetSingletonEntity();
        Assert.IsFalse(_entityManager.HasComponent<Direction>(splitter));
        Assert.AreEqual(DirectionEnum.Up, _entityManager.GetComponentData<SplitterRoutingState>(splitter).ForwardDirection);
        Assert.IsTrue(_entityManager.HasComponent<RoutingTransferDecision>(splitter));
        Assert.IsFalse(_entityManager.IsComponentEnabled<RoutingTransferDecision>(splitter));

        // 3. Merger 검증
        var queryMerger = _entityManager.CreateEntityQuery(typeof(MergerRoutingState));
        Assert.AreEqual(1, queryMerger.CalculateEntityCount());
        var merger = queryMerger.GetSingletonEntity();
        Assert.IsFalse(_entityManager.HasComponent<Direction>(merger));
        Assert.AreEqual(DirectionEnum.Up, _entityManager.GetComponentData<MergerRoutingState>(merger).ForwardDirection);
        Assert.IsTrue(_entityManager.HasComponent<RoutingTransferDecision>(merger));
        Assert.IsFalse(_entityManager.IsComponentEnabled<RoutingTransferDecision>(merger));
    }

    [Test]
    public void Test06_SpawnBuilding_WithBuildingConfig_ReflectsConfigValues()
    {
        // 1. BuildingConfig 싱글톤 엔티티 및 버퍼 설정
        var configEntity = _entityManager.CreateEntity(typeof(BuildingConfig));
        var configBuffer = _entityManager.AddBuffer<BuildingConfigElement>(configEntity);
        configBuffer.Add(TestEntityFactory.BuildingDefinition(TestBuildingIds.Miner, "Miner", speed: 3.5f, storageCapacity: 0, footprint: new int2(2, 2), isUnlocked: true));
        configBuffer.Add(TestEntityFactory.BuildingDefinition(TestBuildingIds.Storage, "Storage", speed: 1.0f, storageCapacity: 64, footprint: new int2(1, 1), isUnlocked: true));

        // 2. Miner 및 Storage 스폰 요청
        // 요청 크기가 설정을 덮어쓰면 같은 위치에 추가 Miner가 생겨 기존 singleton 검사가 실패한다.
        var mismatchedRequest = _entityManager.CreateEntity();
        _entityManager.AddComponentData(mismatchedRequest, new SpawnBuildingRequest(
            TestBuildingIds.Miner, new int2(0, 0), footprintSize: new int2(2, 3)));
        LogAssert.Expect(LogType.Error, "[BuildingLifecycleUtility] Requested footprint differs from BuildingConfig. Spawn rejected.");
        var reqMiner = _entityManager.CreateEntity();
        _entityManager.AddComponentData(reqMiner, new SpawnBuildingRequest(TestBuildingIds.Miner, new int2(0, 0)));

        var reqStorage = _entityManager.CreateEntity();
        _entityManager.AddComponentData(reqStorage, new SpawnBuildingRequest(TestBuildingIds.Storage, new int2(10, 10)));

        RunLifecyclePhase();

        // 3. 검증: Config의 속도와 용량이 정확히 주입되었는지 확인
        var queryMiner = _entityManager.CreateEntityQuery(typeof(MinerState));
        var miner = queryMiner.GetSingletonEntity();
        Assert.AreEqual(3.5f, _entityManager.GetComponentData<MinerState>(miner).MiningSpeed, 0.001f);

        var queryStorage = _entityManager.CreateEntityQuery(typeof(Storage));
        var storage = queryStorage.GetSingletonEntity();
        Assert.AreEqual(64, _entityManager.GetComponentData<Storage>(storage).SlotCount);
    }

    [Test]
    public void Test08_SpawnBuilding_WithPrefabDb_MissingPrefab_StrictFail_RejectsSpawning()
    {
        // 1. 프리팹 DB 엔티티가 활성화되어 있으나 Miner 프리팹은 등록되지 않은 상태
        var mockBeltPrefab = _entityManager.CreateEntity(typeof(Prefab), typeof(LocalTransform));
        TestPrefabDatabaseFactory.RemoveDatabase<BuildingPrefabDatabase>(_entityManager);
        var dbEntity = _entityManager.CreateEntity(typeof(BuildingPrefabDatabase));
        var dbBuffer = _entityManager.AddBuffer<BuildingPrefabElement>(dbEntity);
        dbBuffer.Add(new BuildingPrefabElement(mockBeltPrefab, TestBuildingIds.Belt));

        // 2. 등록되지 않은 Miner 스폰 요청
        var reqEntity = _entityManager.CreateEntity();
        _entityManager.AddComponentData(reqEntity, new SpawnBuildingRequest(
            TestBuildingIds.Miner,
            new int2(5, 5)
        ));

        // 3. Strict Fail 에러 로그 기대
        LogAssert.Expect(LogType.Error, new Regex(".*Missing prefab for building ID.*"));

        RunLifecyclePhase();

        // 4. 검증: 스폰이 엄격히 거부되어 건물이 생성되지 않음
        var query = _entityManager.CreateEntityQuery(typeof(BuildingIdentity));
        Assert.AreEqual(0, query.CalculateEntityCount(), "미등록 프리팹 요청 시 건물이 생성되지 않아야 함 (Strict Fail)");
        Assert.IsFalse(_entityManager.Exists(reqEntity), "요청 엔티티는 소비되어 파괴되어야 함");
    }

    [TestCase(2, 3, DirectionEnum.Right, 0f, 2f, 3f, -0.5f)]
    [TestCase(2, 3, DirectionEnum.Right, 0.75f, 2f, 1.5f, 0.25f)]
    [TestCase(1, 1, DirectionEnum.Up, 1f, 1f, 1f, -0.5f)]
    [TestCase(1, 1, DirectionEnum.Right, 2f, 1f, 2f, -0.5f)]
    [TestCase(3, 3, DirectionEnum.Up, 1.2f, 3f, 3.6f, -0.5f)]
    [TestCase(3, 3, DirectionEnum.Down, 1.2f, 3f, 3.6f, -0.5f)]
    public void Test09_SpawnBuilding_FixedVisualExpandsByConfiguredOverlapOnEachEdge(
        int width, int height, DirectionEnum direction, float textureHeightToWidth,
        float expectedVisualWidth, float expectedVisualHeight, float expectedBottom)
    {
        var footprint = new int2(width, height);
        Entities.SetBuildingFootprint(TestBuildingIds.Crafter, footprint);
        using var prefabQuery = _entityManager.CreateEntityQuery(typeof(BuildingPrefabElement));
        var prefabs = _entityManager.GetBuffer<BuildingPrefabElement>(prefabQuery.GetSingletonEntity());
        for (int i = 0; i < prefabs.Length; i++)
        {
            var entry = prefabs[i];
            if (entry.BuildingId == TestBuildingIds.Crafter)
            {
                entry.TextureHeightToWidth = textureHeightToWidth;
                prefabs[i] = entry;
                break;
            }
        }

        BuildingPlacementRequestUtility.SubmitSpawn(_entityManager,
            new SpawnBuildingRequest(TestBuildingIds.Crafter, int2.zero, direction, footprint));

        RunLifecyclePhase();

        using var query = _entityManager.CreateEntityQuery(typeof(BuildingFootprint));
        var building = query.GetSingletonEntity();
        Assert.AreEqual(footprint, _entityManager.GetComponentData<BuildingFootprint>(building).Size);
        Assert.IsFalse(_entityManager.HasComponent<Direction>(building));
        var localTransform = _entityManager.GetComponentData<LocalTransform>(building);
        Assert.AreEqual(quaternion.identity, localTransform.Rotation);
        var visualTransform = localTransform.ToMatrix();
        if (_entityManager.HasComponent<PostTransformMatrix>(building))
        {
            visualTransform = math.mul(visualTransform, _entityManager.GetComponentData<PostTransformMatrix>(building).Value);
        }
        float3 firstCorner = math.transform(visualTransform, new float3(-0.5f, -0.5f, 0f));
        float3 oppositeCorner = math.transform(visualTransform, new float3(0.5f, 0.5f, 0f));
        float expectedLeft = (width - 1f - expectedVisualWidth) * 0.5f;
        float3 expectedMin = new float3(expectedLeft, expectedBottom, 0f);
        float3 expectedMax = expectedMin + new float3(expectedVisualWidth, expectedVisualHeight, 0f);
        float overlapPerSide = math.max(0f, BuildingFootprintUtility.VisualOverlapPerSide);
        float3 overlap = new float3(overlapPerSide, overlapPerSide, 0f);
        Assert.Less(math.distance(expectedMin - overlap, math.min(firstCorner, oppositeCorner)), 0.0001f);
        Assert.Less(math.distance(expectedMax + overlap, math.max(firstCorner, oppositeCorner)), 0.0001f);
    }

    [Test]
    public void Test10_SpawnBuilding_MissingAndUnknownIds_AreConsumed()
    {
        // 1. ID가 생략되거나 미등록인 스폰 요청
        var reqNone = _entityManager.CreateEntity();
        _entityManager.AddComponentData(reqNone, new SpawnBuildingRequest(0, int2.zero));

        const int unknownId = 11000502;
        var reqUnknown = _entityManager.CreateEntity();
        _entityManager.AddComponentData(reqUnknown, new SpawnBuildingRequest(unknownId, int2.zero));
        LogAssert.Expect(LogType.Error, $"[BuildingLifecycleUtility] Missing configuration for building ID {unknownId}. Spawn rejected.");

        RunLifecyclePhase();

        // 2. 검증: 건물 생성 없이 요청만 소비
        var query = _entityManager.CreateEntityQuery(typeof(BuildingIdentity));
        Assert.AreEqual(0, query.CalculateEntityCount());
        Assert.IsFalse(_entityManager.Exists(reqNone));
        Assert.IsFalse(_entityManager.Exists(reqUnknown));
    }
}
