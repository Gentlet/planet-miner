using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>
/// 역할·목적: 자원 프리팹 생성·준비 대기·완료 알림·채굴 고갈에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: ECS 설정/프리팹/청크 요청으로 참조 누락/수정 재시도와 두 ECB 전후를 검사한다. 실제 자산 Baker/장면 표시는 실행하지 않는다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase4ResourceAuthoringAndSpawnTests : EcsWorldTestFixture
{
    [SetUp]
    public override void SetUp()
    {
        base.SetUp();
        CreateGameplayPrefabDatabases();
    }

    private (Entity ConfigEntity, Entity PrefabDbEntity) SetupWorldWithPrefabs(
        uint worldSeed = 12345u,
        bool includeIron = true,
        bool includeCopper = true,
        bool includeCoal = true,
        bool includeStone = true)
    {
        Entity settingsEntity = _entityManager.CreateEntity(typeof(ResourceGenerationSettings));
        _entityManager.SetComponentData(settingsEntity, new ResourceGenerationSettings(worldSeed, 3));

        var buffer = _entityManager.AddBuffer<ResourceGenerationConfigElement>(settingsEntity);
        // 격리 입력도 제품의 지원 반경 상한을 따른다.
        buffer.Add(new ResourceGenerationConfigElement(ItemTypeEnum.Iron_Ore, 0.8f, 2, GameConstants.MaxResourcePatchRadius, 0.7f, 50, 200));
        buffer.Add(new ResourceGenerationConfigElement(ItemTypeEnum.Copper_Ore, 0.6f, 2, GameConstants.MaxResourcePatchRadius, 0.6f, 40, 150));
        buffer.Add(new ResourceGenerationConfigElement(ItemTypeEnum.Coal, 0.5f, 1, GameConstants.MaxResourcePatchRadius, 0.65f, 30, 120));
        buffer.Add(new ResourceGenerationConfigElement(ItemTypeEnum.Stone, 0.7f, 2, GameConstants.MaxResourcePatchRadius, 0.75f, 60, 250));

        Entity prefabDbEntity = _entityManager.CreateEntity(typeof(ResourcePrefabDatabase));
        var prefabBuffer = _entityManager.AddBuffer<ResourcePrefabElement>(prefabDbEntity);

        if (includeIron)
        {
            var ironPrefab = _entityManager.CreateEntity(typeof(LocalTransform), typeof(ResourceNode));
            _entityManager.SetComponentData(ironPrefab, LocalTransform.FromPosition(float3.zero));
            prefabBuffer.Add(new ResourcePrefabElement(ItemTypeEnum.Iron_Ore, ironPrefab));
        }

        if (includeCopper)
        {
            var copperPrefab = _entityManager.CreateEntity(typeof(LocalTransform), typeof(ResourceNode));
            _entityManager.SetComponentData(copperPrefab, LocalTransform.FromPosition(float3.zero));
            prefabBuffer.Add(new ResourcePrefabElement(ItemTypeEnum.Copper_Ore, copperPrefab));
        }

        if (includeCoal)
        {
            var coalPrefab = _entityManager.CreateEntity(typeof(LocalTransform), typeof(ResourceNode));
            _entityManager.SetComponentData(coalPrefab, LocalTransform.FromPosition(float3.zero));
            prefabBuffer.Add(new ResourcePrefabElement(ItemTypeEnum.Coal, coalPrefab));
        }

        if (includeStone)
        {
            var stonePrefab = _entityManager.CreateEntity(typeof(LocalTransform), typeof(ResourceNode));
            _entityManager.SetComponentData(stonePrefab, LocalTransform.FromPosition(float3.zero));
            prefabBuffer.Add(new ResourcePrefabElement(ItemTypeEnum.Stone, stonePrefab));
        }

        return (settingsEntity, prefabDbEntity);
    }

    [Test]
    public void Test02_ResourceGeneration_InstantiatesPrefabWithTransformAndComponents()
    {
        var (configEntity, prefabDbEntity) = SetupWorldWithPrefabs(worldSeed: 55555u);
        var configs = _entityManager.GetBuffer<ResourceGenerationConfigElement>(configEntity);
        var prefabs = _entityManager.GetBuffer<ResourcePrefabElement>(prefabDbEntity);

        int2 targetChunk = new int2(0, 0);
        var ecb = new EntityCommandBuffer(Allocator.Temp);
        ResourceGenerationUtility.GenerateChunkResources(ref ecb, targetChunk, 55555u, configs, prefabs);
        ecb.Playback(_entityManager);
        ecb.Dispose();

        var query = _entityManager.CreateEntityQuery(typeof(GridPosition), typeof(ResourceNode), typeof(LocalTransform));
        var entities = query.ToEntityArray(Allocator.Temp);
        Assert.Greater(entities.Length, 0, "자원 엔티티가 최소 1개 이상 인스턴스화되어야 합니다.");

        for (int i = 0; i < entities.Length; i++)
        {
            Entity resEntity = entities[i];
            var gridPos = _entityManager.GetComponentData<GridPosition>(resEntity).Value;
            var transform = _entityManager.GetComponentData<LocalTransform>(resEntity);
            var resNode = _entityManager.GetComponentData<ResourceNode>(resEntity);

            // LocalTransform의 X, Y 좌표가 GridPosition과 일치하고 Z는 0.0f인지 검증
            Assert.AreEqual((float)gridPos.x, transform.Position.x, 0.001f);
            Assert.AreEqual((float)gridPos.y, transform.Position.y, 0.001f);
            Assert.AreEqual(0.0f, transform.Position.z, 0.001f);

            // 유효한 광석 타입 및 매장량 검증
            Assert.IsTrue(resNode.ResourceType >= ItemTypeEnum.Iron_Ore && resNode.ResourceType <= ItemTypeEnum.Stone);
            Assert.Greater(resNode.Amount, 0);
        }

        entities.Dispose();
    }

    [Test]
    public void Test03_ResourceGeneration_MissingPrefab_BlocksEntireChunk()
    {
        // Stone 프리팹만 제외하고 DB 구성 (includeStone: false)
        var (configEntity, prefabDbEntity) = SetupWorldWithPrefabs(worldSeed: 77777u, includeStone: false);
        var configs = _entityManager.GetBuffer<ResourceGenerationConfigElement>(configEntity);
        var prefabs = _entityManager.GetBuffer<ResourcePrefabElement>(prefabDbEntity);

        int2 targetChunk = new int2(0, 0);
        var ecb = new EntityCommandBuffer(Allocator.Temp);
        Assert.IsFalse(ResourceGenerationUtility.GenerateChunkResources(ref ecb, targetChunk, 77777u, configs, prefabs));
        ecb.Playback(_entityManager);
        ecb.Dispose();

        var query = _entityManager.CreateEntityQuery(typeof(GridPosition), typeof(ResourceNode));
        var entities = query.ToEntityArray(Allocator.Temp);
        Assert.AreEqual(0, entities.Length, "일부 광석을 먼저 생성하면 재시도 시 중복될 수 있으므로 전체를 대기한다.");

        entities.Dispose();
    }

    [Test]
    public void Test06_EndToEnd_ResourceSpawnToMiningAndDepletionPipeline()
    {
        // 1. 전체 월드 및 프리팹 셋업
        SetupWorldWithPrefabs(worldSeed: 12345u);

        var bootstrapSystem = _world.GetOrCreateSystem(typeof(InitialChunkLoadBootstrapSystem));
        var simulation = Simulation.CreateResourceGenerationPipeline(includeMining: true);

        // 2. 청크 로드 및 자원 스폰 실행
        bootstrapSystem.Update(_world.Unmanaged);
        simulation.Update();

        var fence = _world.EntityManager.CreateEntityQuery(typeof(ResourceSpatialIndexFence)).GetSingletonRW<ResourceSpatialIndexFence>();
        fence.ValueRW.State.Complete();

        // 3. 스폰된 자원 노드 하나를 선택
        var resQuery = _entityManager.CreateEntityQuery(typeof(GridPosition), typeof(ResourceNode));
        var resEntities = resQuery.ToEntityArray(Allocator.Temp);
        Assert.Greater(resEntities.Length, 0, "자원이 최소 1개 이상 스폰되어야 합니다.");

        Entity targetResource = resEntities[0];
        int2 targetPos = _entityManager.GetComponentData<GridPosition>(targetResource).Value;
        resEntities.Dispose();

        // 매장량을 1로 강제 설정하여 1회 채굴 후 즉시 고갈되도록 구성
        _entityManager.SetComponentData(targetResource, new ResourceNode(ItemTypeEnum.Iron_Ore, 1));

        // 전역 ResourceConfig (유한 매장량 모드)
        var resConfigEntity = _entityManager.CreateEntity(typeof(ResourceConfig));
        _entityManager.SetComponentData(resConfigEntity, new ResourceConfig(isResourceInfinite: false));

        // 4. 채굴기 설치 (자원 노드 위치 위에 1x1 마이너 설치)
        Entity minerEntity = Entities.CreateMiner(targetPos, new int2(1, 1), DirectionEnum.Up, miningSpeed: 100.0f);
        Entities.PrepareIsolatedPowerSupply(minerEntity);

        // 5. 다음 실제 시뮬레이션 프레임에서 결정 -> 채굴 -> 생산물 생성 -> 고갈 반영.
        Simulation.SetDeltaTime(0.1f);
        simulation.Update();
        var decision = _entityManager.GetComponentData<MinerDecision>(minerEntity);
        Assert.IsTrue(decision.CanMine, "채굴기가 자원 노드를 정상 인식해야 합니다.");
        Assert.AreEqual(targetResource, decision.TargetResource, "채굴 대상이 스폰된 자원 엔티티여야 합니다.");

        // 6. 고갈 검증: 자원 엔티티가 월드에서 제거되었는지 확인
        Assert.IsFalse(_entityManager.Exists(targetResource), "매장량이 고갈된 자원 엔티티는 파괴되어야 합니다.");
        Assert.AreEqual(1, _entityManager.GetBuffer<ProductSlotElement>(minerEntity).Length);
    }
    [Test]
    public void LastResourceDepletion_ClearsSpatialIndex_AndCannotProduceAgainOnLaterTicks()
    {
        var simulation = Simulation.CreateResourceGenerationPipeline(includeMining: true);
        int2 position = new int2(-17, 16);
        Entity resource = Entities.CreateResourceNode(position, ItemTypeEnum.Iron_Ore, 1);
        Entity resourceConfig = _entityManager.CreateEntity(typeof(ResourceConfig));
        _entityManager.SetComponentData(resourceConfig, new ResourceConfig(isResourceInfinite: false));

        // 최초 Synchronization에서 유일한 원본을 등록하고 다음 Preparation부터 읽는다.
        simulation.Update();
        var beforeMining = CompleteFenceAndReadResourceIndex();
        Assert.AreEqual(1, beforeMining.Map.Count());
        Assert.IsTrue(beforeMining.TryGetResource(position, out Entity indexedResource));
        Assert.AreEqual(resource, indexedResource);

        Entity miner = Entities.CreateMiner(position, new int2(2, 2), DirectionEnum.Up, miningSpeed: 10f);
        Entities.PrepareIsolatedPowerSupply(miner);
        Simulation.SetDeltaTime(0.1f);
        simulation.Update();

        Assert.IsFalse(_entityManager.Exists(resource));
        Assert.AreEqual(0, ResourceCount());
        Assert.AreEqual(0, CompleteFenceAndReadResourceIndex().Map.Count());
        Assert.AreEqual(1, _entityManager.GetBuffer<ProductSlotElement>(miner).Length);
        var product = _entityManager.GetBuffer<ProductSlotElement>(miner)[0];
        Assert.AreEqual(new ProductSlotElement(0, ItemTypeEnum.Iron_Ore, 1), product);
        Assert.AreEqual(0, _entityManager.GetBuffer<ProductResult>(miner).Length);
        Assert.That(_entityManager.GetComponentData<MinerState>(miner).Progress, Is.EqualTo(0f).Within(0.0001f));

        for (int tick = 0; tick < 2; tick++)
        {
            simulation.Update();
            Assert.IsFalse(_entityManager.IsComponentEnabled<MinerDecision>(miner));
            Assert.IsFalse(_entityManager.GetComponentData<MinerWorkPreparation>(miner).CanMine);
            Assert.AreEqual(0, ResourceCount());
            Assert.AreEqual(0, CompleteFenceAndReadResourceIndex().Map.Count());
            Assert.AreEqual(1, _entityManager.GetBuffer<ProductSlotElement>(miner).Length);
            Assert.AreEqual(product, _entityManager.GetBuffer<ProductSlotElement>(miner)[0]);
            Assert.AreEqual(0, _entityManager.GetBuffer<ProductResult>(miner).Length);
            Assert.That(_entityManager.GetComponentData<MinerState>(miner).Progress, Is.EqualTo(0f).Within(0.0001f));
        }
    }

    [Test]
    public void ResourceSpatialIndex_RegisteredReaderFinishesBeforeCapacityGrowth()
    {
        var sync = _world.GetOrCreateSystem<ResourceSpatialSyncSystem>();
        Entity firstResource = Entities.CreateResourceNode(int2.zero, ItemTypeEnum.Iron_Ore, 1);
        Simulation.UpdateAndComplete(sync);
        var initialIndex = CompleteFenceAndReadResourceIndex();
        Assert.AreEqual(1024, initialIndex.Map.Capacity);
        Assert.AreEqual(1, initialIndex.Map.Count());

        using var observed = new NativeArray<ResourceIndexObservation>(1, Allocator.TempJob);
        using var indexQuery = _entityManager.CreateEntityQuery(typeof(ResourceSpatialIndexFence));
        Entity indexEntity = indexQuery.GetSingletonEntity();
        var fence = _entityManager.GetComponentData<ResourceSpatialIndexFence>(indexEntity);
        JobHandle reader = new ReadResourceIndexJob
        {
            Map = initialIndex.AsReadOnly(),
            Position = int2.zero,
            Observed = observed
        }.Schedule(fence.State.GetReaderDependency());
        fence.State.AddReader(reader);
        _entityManager.SetComponentData(indexEntity, fence);

        try
        {
            var expected = new Entity[1025];
            expected[0] = firstResource;
            for (int i = 1; i < expected.Length; i++)
            {
                expected[i] = Entities.CreateResourceNode(new int2(i, 0), ItemTypeEnum.Iron_Ore, 1);
            }

            Simulation.UpdateAndComplete(sync);
            Assert.IsTrue(reader.IsCompleted);
            Assert.AreEqual(1, observed[0].Count, "등록된 Reader는 재구축 전의 자원 한 개를 읽어야 한다.");
            Assert.AreEqual(firstResource, observed[0].Resource);
            var expanded = CompleteFenceAndReadResourceIndex();
            Assert.GreaterOrEqual(expanded.Map.Capacity, expected.Length);
            Assert.AreEqual(1025, expanded.Map.Count());
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.IsTrue(expanded.TryGetResource(new int2(i, 0), out Entity actual), i.ToString());
                Assert.AreEqual(expected[i], actual, i.ToString());
            }
        }
        finally
        {
            // 실패한 assertion도 빌린 Native 맵의 Reader 수명을 남기지 않는다.
            reader.Complete();
        }
    }

    [Test]
    public void ResourceSpatialIndex_WorldDisposalCompletesReader_AndNextWorldStartsEmpty()
    {
        using var observed = new NativeArray<ResourceIndexObservation>(1, Allocator.TempJob);
        JobHandle reader = default;
        Entity originalResource = Entity.Null;
        try
        {
            using (var resourceWorld = new World("Resource index reader disposal"))
            {
                var entityManager = resourceWorld.EntityManager;
                var factory = new TestEntityFactory(entityManager);
                var driver = new TestSimulationDriver(resourceWorld);
                var sync = resourceWorld.GetOrCreateSystem<ResourceSpatialSyncSystem>();
                originalResource = factory.CreateResourceNode(new int2(-1, -1), ItemTypeEnum.Coal, 1);
                driver.UpdateAndComplete(sync);
                using var indexQuery = entityManager.CreateEntityQuery(typeof(ResourceSpatialIndex), typeof(ResourceSpatialIndexFence));
                Entity indexEntity = indexQuery.GetSingletonEntity();
                var index = entityManager.GetComponentData<ResourceSpatialIndex>(indexEntity);
                var fence = entityManager.GetComponentData<ResourceSpatialIndexFence>(indexEntity);
                reader = new ReadResourceIndexJob
                {
                    Map = index.AsReadOnly(),
                    Position = new int2(-1, -1),
                    Observed = observed
                }.Schedule(fence.State.GetReaderDependency());
                fence.State.AddReader(reader);
                entityManager.SetComponentData(indexEntity, fence);
            }

            // 테스트가 직접 Complete하기 전에 World 소유자가 완료한 Reader 결과를 확인한다.
            Assert.IsTrue(reader.IsCompleted);
            Assert.AreEqual(1, observed[0].Count);
            Assert.AreEqual(originalResource, observed[0].Resource);

            using (var nextWorld = new World("Resource index after disposal"))
            {
                var sync = nextWorld.GetOrCreateSystem<ResourceSpatialSyncSystem>();
                new TestSimulationDriver(nextWorld).UpdateAndComplete(sync);
                using var indexQuery = nextWorld.EntityManager.CreateEntityQuery(typeof(ResourceSpatialIndex), typeof(ResourceSpatialIndexFence));
                Assert.AreEqual(1, indexQuery.CalculateEntityCount());
                var index = indexQuery.GetSingleton<ResourceSpatialIndex>();
                Assert.AreEqual(0, index.Map.Count());
                Assert.IsFalse(index.Map.ContainsKey(new int2(-1, -1)));
            }
        }
        finally
        {
            reader.Complete();
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DelayedDatabase_RetainsRequestsAndSpawnsExactlyOnce(bool createEmptyDatabase)
    {
        CreateSingleChunkSettings();
        Entity database = Entity.Null;
        if (createEmptyDatabase)
        {
            database = _entityManager.CreateEntity(typeof(ResourcePrefabDatabase));
            _entityManager.AddBuffer<ResourcePrefabElement>(database);
        }
        var simulation = Simulation.CreateResourceGenerationPipeline();
        _world.GetOrCreateSystem<InitialChunkLoadBootstrapSystem>().Update(_world.Unmanaged);

        for (int frame = 0; frame < 3; frame++)
        {
            EnqueueOrigin();
            simulation.Update();
            AssertWaitingForOrigin();
        }

        if (database == Entity.Null)
        {
            database = _entityManager.CreateEntity(typeof(ResourcePrefabDatabase));
            _entityManager.AddBuffer<ResourcePrefabElement>(database);
        }
        AddPrefab(database, ItemTypeEnum.Iron_Ore);
        AssertCompletesOnce(simulation);
    }

    [Test]
    public void MissingResourcePrefab_RetainsWholeChunkUntilAllTypesAreReady()
    {
        Entity settings = CreateSingleChunkSettings();
        _entityManager.GetBuffer<ResourceGenerationConfigElement>(settings).Add(
            new ResourceGenerationConfigElement(ItemTypeEnum.Copper_Ore, 1f, 2, 2, 1f, 100, 100));
        Entity database = _entityManager.CreateEntity(typeof(ResourcePrefabDatabase));
        _entityManager.AddBuffer<ResourcePrefabElement>(database);
        AddPrefab(database, ItemTypeEnum.Iron_Ore);
        var simulation = Simulation.CreateResourceGenerationPipeline();
        _world.GetOrCreateSystem<InitialChunkLoadBootstrapSystem>().Update(_world.Unmanaged);
        simulation.Update();
        simulation.Update();
        AssertWaitingForOrigin();

        AddPrefab(database, ItemTypeEnum.Copper_Ore);
        AssertCompletesOnce(simulation);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void InvalidPrefab_RetainsRequestUntilReferenceIsRepaired(bool destroyed)
    {
        CreateSingleChunkSettings();
        Entity invalidPrefab = _entityManager.CreateEntity();
        if (destroyed)
        {
            _entityManager.DestroyEntity(invalidPrefab);
        }
        Entity database = _entityManager.CreateEntity(typeof(ResourcePrefabDatabase));
        _entityManager.AddBuffer<ResourcePrefabElement>(database).Add(
            new ResourcePrefabElement(ItemTypeEnum.Iron_Ore, invalidPrefab));
        var simulation = Simulation.CreateResourceGenerationPipeline();
        _world.GetOrCreateSystem<InitialChunkLoadBootstrapSystem>().Update(_world.Unmanaged);
        simulation.Update();
        AssertWaitingForOrigin();
        _entityManager.GetBuffer<ResourcePrefabElement>(database).Clear();
        AddPrefab(database, ItemTypeEnum.Iron_Ore);
        AssertCompletesOnce(simulation);
    }

    [Test]
    public void EmptyChunk_IsCompletedOnlyAfterStateApplyPlayback()
    {
        CreateSingleChunkSettings(weight: 0f);
        Entity database = _entityManager.CreateEntity(typeof(ResourcePrefabDatabase));
        _entityManager.AddBuffer<ResourcePrefabElement>(database);
        var simulation = Simulation.CreateResourceGenerationPipeline();
        var probe = _world.GetOrCreateSystemManaged<ResourceGenerationBeforePlaybackProbe>();
        var command = _world.GetOrCreateSystemManaged<CommandGroup>();
        command.AddSystemToUpdateList(probe);
        command.SortSystems();
        _world.GetOrCreateSystem<InitialChunkLoadBootstrapSystem>().Update(_world.Unmanaged);
        simulation.Update();

        Assert.AreEqual(0, probe.CompletionCount, "EndCommand 전에는 완료 알림이 없어야 한다.");
        Assert.AreEqual(0, probe.ResourceCount);
        Entity trackerEntity = GetTrackerEntity();
        Assert.AreEqual(1, _entityManager.GetBuffer<GeneratedChunkCompletedElement>(trackerEntity).Length);
        Assert.AreEqual(0, _entityManager.GetComponentData<GeneratedChunkTracker>(trackerEntity).Map.Count());
        simulation.Update();
        var tracker = _entityManager.GetComponentData<GeneratedChunkTracker>(trackerEntity);
        Assert.AreEqual(1, tracker.Map.Count());
        Assert.AreEqual(0, tracker.Pending.Count());
        Assert.AreEqual(0, ResourceCount());
        Assert.AreEqual(0, _entityManager.GetBuffer<GeneratedChunkCompletedElement>(trackerEntity).Length);
    }

    [Test]
    public void MissingPlaybackSystem_DoesNotSpawnImmediatelyOrConsumeRequest()
    {
        SetupWorldWithPrefabs();
        _world.GetOrCreateSystem<InitialChunkLoadBootstrapSystem>().Update(_world.Unmanaged);
        _world.GetOrCreateSystem<ChunkLoadCommandSystem>().Update(_world.Unmanaged);
        _world.GetOrCreateSystem<ResourceGenerationCommandSystem>().Update(_world.Unmanaged);
        Assert.AreEqual(0, ResourceCount());
        Assert.AreEqual(9, _entityManager.GetBuffer<GeneratedChunkReadyElement>(GetTrackerEntity()).Length);
        Assert.AreEqual(0, _entityManager.GetBuffer<GeneratedChunkCompletedElement>(GetTrackerEntity()).Length);
    }

    private ResourceSpatialIndex CompleteFenceAndReadResourceIndex()
    {
        using var query = _entityManager.CreateEntityQuery(typeof(ResourceSpatialIndex), typeof(ResourceSpatialIndexFence));
        Entity entity = query.GetSingletonEntity();
        var fence = _entityManager.GetComponentData<ResourceSpatialIndexFence>(entity);
        fence.State.Complete();
        _entityManager.SetComponentData(entity, fence);
        return _entityManager.GetComponentData<ResourceSpatialIndex>(entity);
    }

    private struct ResourceIndexObservation
    {
        public int Count;
        public Entity Resource;
    }

    private struct ReadResourceIndexJob : IJob
    {
        [ReadOnly] public NativeParallelHashMap<int2, Entity>.ReadOnly Map;
        public int2 Position;
        public NativeArray<ResourceIndexObservation> Observed;

        public void Execute()
        {
            Map.TryGetValue(Position, out Entity resource);
            Observed[0] = new ResourceIndexObservation { Count = Map.Count(), Resource = resource };
        }
    }

    private Entity CreateSingleChunkSettings(float weight = 1f)
    {
        Entity settings = _entityManager.CreateEntity(typeof(ResourceGenerationSettings));
        _entityManager.SetComponentData(settings, new ResourceGenerationSettings(12345u, 1));
        _entityManager.AddBuffer<ResourceGenerationConfigElement>(settings).Add(
            new ResourceGenerationConfigElement(ItemTypeEnum.Iron_Ore, weight, 2, 2, 1f, 100, 100));
        return settings;
    }

    private void AddPrefab(Entity database, ItemTypeEnum type)
    {
        Entity prefab = _entityManager.CreateEntity(typeof(Prefab), typeof(LocalTransform));
        _entityManager.SetComponentData(prefab, LocalTransform.Identity);
        _entityManager.GetBuffer<ResourcePrefabElement>(database).Add(new ResourcePrefabElement(type, prefab));
    }

    private Entity GetTrackerEntity()
        => _entityManager.CreateEntityQuery(typeof(GeneratedChunkTracker)).GetSingletonEntity();

    private int ResourceCount()
        => _entityManager.CreateEntityQuery(typeof(GridPosition), typeof(ResourceNode)).CalculateEntityCount();

    private void EnqueueOrigin()
    {
        Entity queue = _entityManager.CreateEntityQuery(typeof(ChunkLoadRequestQueue)).GetSingletonEntity();
        _entityManager.GetBuffer<ChunkLoadRequestElement>(queue).Add(new ChunkLoadRequestElement(int2.zero));
    }

    private void AssertWaitingForOrigin()
    {
        Entity entity = GetTrackerEntity();
        var tracker = _entityManager.GetComponentData<GeneratedChunkTracker>(entity);
        Assert.IsTrue(tracker.Pending.Contains(int2.zero));
        Assert.AreEqual(0, tracker.Map.Count());
        Assert.AreEqual(1, _entityManager.GetBuffer<GeneratedChunkReadyElement>(entity).Length);
        Assert.AreEqual(0, _entityManager.GetBuffer<GeneratedChunkCompletedElement>(entity).Length);
        Assert.AreEqual(0, ResourceCount());
    }

    private void AssertCompletesOnce(GameSimulationGroup simulation)
    {
        // 청크 재요청으로 완료 알림/Tracker 반영 사이에도 스폰이 중복 기록되지 않는지 확인한다.
        var probe = _world.GetOrCreateSystemManaged<ResourceGenerationBeforePlaybackProbe>();
        var command = _world.GetOrCreateSystemManaged<CommandGroup>();
        command.AddSystemToUpdateList(probe);
        command.SortSystems();
        EnqueueOrigin();
        simulation.Update();
        Assert.AreEqual(0, probe.ResourceCount, "실제 스폰은 Command 직후가 아니라 EndCommand Playback에서 반영되어야 한다.");
        Assert.AreEqual(0, probe.CompletionCount);
        int spawned = ResourceCount();
        Assert.Greater(spawned, 0);
        Entity trackerEntity = GetTrackerEntity();
        Assert.AreEqual(1, _entityManager.GetBuffer<GeneratedChunkCompletedElement>(trackerEntity).Length);
        Assert.AreEqual(0, _entityManager.GetBuffer<GeneratedChunkReadyElement>(trackerEntity).Length);
        Assert.AreEqual(0, _entityManager.GetComponentData<GeneratedChunkTracker>(trackerEntity).Map.Count());

        // 완료 알림 반영 전후에 재요청해도 이미 기록한 스폰을 반복하지 않는다.
        for (int frame = 0; frame < 2; frame++)
        {
            EnqueueOrigin();
            simulation.Update();
        }
        var tracker = _entityManager.GetComponentData<GeneratedChunkTracker>(trackerEntity);
        Assert.AreEqual(1, tracker.Map.Count());
        Assert.AreEqual(0, tracker.Pending.Count());
        Assert.AreEqual(spawned, ResourceCount());
        var fence = _entityManager.CreateEntityQuery(typeof(ResourceSpatialIndexFence)).GetSingletonRW<ResourceSpatialIndexFence>();
        fence.ValueRW.State.Complete();
        var index = _entityManager.CreateEntityQuery(typeof(ResourceSpatialIndex)).GetSingleton<ResourceSpatialIndex>();
        Assert.AreEqual(spawned, index.Map.Count(), "셀 중복이나 공간 등록 누락이 없어야 한다.");
    }
}

/// <summary>
/// 역할·목적: 자원 생성 기록 후·EndCommand 재생 전의 자원 실물/완료 알림 개수를 관측한다.
/// fixture가 수동 등록하는 SystemBase로 제품 상태를 쓰지 않고 재생 전/후 검사에 로컬 관측 값을 제공한다.
/// 시스템/관측 필드는 테스트 World 수명에 한정하며 World Dispose 때 해제된다.
/// </summary>
[DisableAutoCreation]
[UpdateInGroup(typeof(CommandGroup))]
[UpdateAfter(typeof(ResourceGenerationCommandSystem))]
[UpdateBefore(typeof(EndCommandEntityCommandBufferSystem))]
public partial class ResourceGenerationBeforePlaybackProbe : SystemBase
{
    public int ResourceCount { get; private set; }
    public int CompletionCount { get; private set; }

    protected override void OnUpdate()
    {
        ResourceCount = GetEntityQuery(typeof(GridPosition), typeof(ResourceNode)).CalculateEntityCount();
        Entity tracker = GetEntityQuery(typeof(GeneratedChunkTracker)).GetSingletonEntity();
        CompletionCount = EntityManager.GetBuffer<GeneratedChunkCompletedElement>(tracker).Length;
    }
}
