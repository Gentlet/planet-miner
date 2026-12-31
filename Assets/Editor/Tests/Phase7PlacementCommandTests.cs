using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>
/// 역할·목적: 배치 묶음 정책·동일 틱 경합·현장 초기화에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: 설정/Sync 소유 공간 맵/후보 버퍼로 Command/EndCommand의 요구량·차단/PlacementStamp를 검사한다. 승인과 자재 운송/완공은 구분한다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase7PlacementCommandTests : EcsWorldTestFixture
{
    private SystemHandle _commandHandle;
    private SystemHandle _spatialSyncHandle;
    private EndCommandEntityCommandBufferSystem _endCommandEcb;

    private NativeParallelHashMap<int2, BuildingInfo> _buildingMap;
    private NativeParallelHashMap<int2, Entity> _resourceMap;
    private NativeParallelMultiHashMap<int2, Entity> _itemMap;

    [SetUp]
    public override void SetUp()
    {
        base.SetUp();

        _commandHandle = _world.GetOrCreateSystem(typeof(BuildingPlacementCommandSystem));
        _spatialSyncHandle = _world.GetOrCreateSystem(typeof(BuildingSpatialSyncSystem));
        _world.GetOrCreateSystem(typeof(ResourceSpatialSyncSystem));
        _world.GetOrCreateSystem(typeof(ItemSpatialSyncSystem));
        _endCommandEcb = _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();

        // 시스템들이 OnCreate에서 생성한 공간 인덱스 맵 참조 가져오기
        _buildingMap = _entityManager.CreateEntityQuery(typeof(BuildingSpatialIndex)).GetSingleton<BuildingSpatialIndex>().Map;
        _resourceMap = _entityManager.CreateEntityQuery(typeof(ResourceSpatialIndex)).GetSingleton<ResourceSpatialIndex>().Map;
        _itemMap = _entityManager.CreateEntityQuery(typeof(ItemSpatialIndex)).GetSingleton<ItemSpatialIndex>().Map;
    }

    [TearDown]
    public override void TearDown()
    {
        base.TearDown();
    }

    private void UpdateCommandPhase()
    {
        using var configQuery = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        if (configQuery.IsEmptyIgnoreFilter)
        {
            Entities.PrepareBuildingConfiguration(TestBuildingIds.Belt, TestBuildingIds.Miner, TestBuildingIds.Storage);
        }
        // EndCommand 실체화 뒤 생성된 현장/요구 버퍼를 검사해 승인 판단과 가시화 시점을 구분한다.
        _commandHandle.Update(_world.Unmanaged);
        _endCommandEcb.Update();
    }

    private Entity CreatePlacementRequest(PlacementFlags flags, params PlacementRequestCandidateElement[] candidates)
    {
        return BuildingPlacementRequestUtility.Submit(_entityManager, new BuildingPlacementRequest(flags), candidates);
    }

    [Test]
    public void InactiveSiteBlocksPreviewAndPublishesRejectionAtEndCommand()
    {
        SetupBuildingConfig((TestBuildingIds.Storage, 1f, 4, true, null));
        Entity site = _entityManager.CreateEntity(typeof(ConstructionSite), typeof(GridPosition),
            typeof(BuildingFootprint), typeof(Direction), typeof(Disabled));
        _entityManager.SetComponentData(site, new BuildingFootprint(3, 1));
        _entityManager.SetComponentData(site, new Direction(DirectionEnum.Right));
        Simulation.UpdateAndComplete(_spatialSyncHandle);
        var candidate = new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1), new int2(0, 2));
        var preview = new System.Collections.Generic.List<BuildingToolPreviewItem>();
        var free = new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1), new int2(1, 2));
        Assert.IsFalse(BuildingToolWorld.Preview(_entityManager, new[] { free, candidate }, preview));
        Assert.AreEqual(2, preview.Count);
        Assert.AreEqual(PlacementValidationCode.BlockedByConstructionSite, preview[1].Validation.Code);
        Entity request = CreatePlacementRequest(PlacementFlags.StrictAllOrNothing, candidate);
        ulong token = WorldUiRequestFeedbackRelay.Register(_world, _ => { });
        try
        {
            WorldUiRequestFeedbackRelay.Track(_entityManager, token, request);
            _commandHandle.Update(_world.Unmanaged);
            Assert.IsFalse(_entityManager.HasComponent<WorldUiBuildingCommandResult>(request));
            _endCommandEcb.Update();
            var result = _entityManager.GetComponentData<WorldUiBuildingCommandResult>(request);
            Assert.AreEqual(0, result.AcceptedCount);
            Assert.AreEqual(PlacementValidationCode.BlockedByConstructionSite, result.Rejection);
        }
        finally
        {
            WorldUiRequestFeedbackRelay.Unregister(token);
        }
    }

    [Test]
    public void UiPlacementsPublishApprovalAndRejectionOnlyAfterEndCommand()
    {
        SetupBuildingConfig((TestBuildingIds.Storage, 1f, 4, true, null));
        var candidate = new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), int2.zero);
        Entity approved = CreatePlacementRequest(PlacementFlags.StrictAllOrNothing, candidate);
        Entity rejected = CreatePlacementRequest(PlacementFlags.StrictAllOrNothing, candidate);
        var messages = new System.Collections.Generic.Dictionary<Entity, WorldUiRequestFeedback>();
        ulong token = WorldUiRequestFeedbackRelay.Register(_world, feedback => messages.Add(feedback.Request, feedback));
        try
        {
            WorldUiRequestFeedbackRelay.Track(_entityManager, token, approved);
            WorldUiRequestFeedbackRelay.Track(_entityManager, token, rejected);
            var consumer = _world.GetOrCreateSystem<WorldUiRequestResultConsumptionSystem>();

            _commandHandle.Update(_world.Unmanaged);
            Simulation.UpdateAndComplete(consumer);
            Assert.IsTrue(_entityManager.HasComponent<BuildingPlacementRequest>(approved));
            Assert.IsEmpty(messages);

            _endCommandEcb.Update();
            Assert.IsFalse(_entityManager.HasBuffer<PlacementRequestCandidateElement>(approved));
            Assert.IsFalse(_entityManager.HasComponent<BuildingPlacementRequest>(rejected));
            Assert.AreEqual(1, _entityManager.GetComponentData<WorldUiBuildingCommandResult>(approved).AcceptedCount);
            Assert.AreEqual(0, _entityManager.GetComponentData<WorldUiBuildingCommandResult>(rejected).AcceptedCount);

            Simulation.UpdateAndComplete(consumer);
            Assert.AreEqual("배치 1개를 승인했습니다.", messages[approved].Message);
            StringAssert.StartsWith("배치 거절", messages[rejected].Message);
            Assert.AreEqual(WorldUiRequestDispositionEnum.Accepted, messages[approved].Disposition);
            Assert.AreEqual(WorldUiRequestDispositionEnum.Rejected, messages[rejected].Disposition);
            Assert.IsFalse(_entityManager.Exists(approved));
            Assert.IsFalse(_entityManager.Exists(rejected));
        }
        finally
        {
            WorldUiRequestFeedbackRelay.Unregister(token);
        }
    }

    [Test]
    public void Test14_FootprintMismatch_RejectsWithoutClaimingLaterPlacement()
    {
        SetupBuildingConfig((TestBuildingIds.Storage, 1f, 4, true, null));
        CreatePlacementRequest(PlacementFlags.StrictAllOrNothing,
            new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(2, 3), int2.zero));
        CreatePlacementRequest(PlacementFlags.StrictAllOrNothing,
            new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), int2.zero));

        UpdateCommandPhase();
        UpdateBuildingSpatialIndex();

        using var sites = _entityManager.CreateEntityQuery(typeof(ConstructionSite));
        Assert.AreEqual(1, sites.CalculateEntityCount());
        Assert.AreEqual(1, _buildingMap.Count());
        Assert.AreEqual(sites.GetSingletonEntity(), _buildingMap[int2.zero].Entity);
    }

    private void SetupBuildingConfig(params (int type, float speed, int storage, bool unlocked, (ItemIndex item, int qty)[] mats)[] configs)
    {
        var entity = _entityManager.CreateEntity(
            typeof(BuildingConfig),
            typeof(BuildingConfigElement),
            typeof(BuildingConstructionMaterialElement));

        var configBuffer = _entityManager.GetBuffer<BuildingConfigElement>(entity);
        var matBuffer = _entityManager.GetBuffer<BuildingConstructionMaterialElement>(entity);

        foreach (var c in configs)
        {
            configBuffer.Add(TestEntityFactory.BuildingDefinition(c.type, c.type.ToString(), c.speed, c.storage, c.unlocked, footprint: PlanetMiner.Tests.TestEntityFactory.GetFixtureBuildingFootprint(c.type), droneStationStorageCapacity: c.type is TestBuildingIds.MainFacility or TestBuildingIds.DroneStation ? 5 : 0));
            if (c.mats != null)
            {
                foreach (var m in c.mats)
                {
                    matBuffer.Add(new BuildingConstructionMaterialElement(c.type, m.item, m.qty));
                }
            }
        }
    }

    [TestCase(BuiltInItemEnum.Iron_Ore, 1, true, true)]
    [TestCase(BuiltInItemEnum.Copper_Ore, 1, true, false)]
    [TestCase(BuiltInItemEnum.Coal, 1, true, false)]
    [TestCase(BuiltInItemEnum.Iron_Ore, 0, true, false)]
    [TestCase(BuiltInItemEnum.Coal, 0, false, false)]
    [TestCase(BuiltInItemEnum.Coal, 1, false, true)]
    public void PreviewAndPlacementRequireAnAvailableMineral(BuiltInItemEnum type, int amount, bool restrict, bool allowed)
    {
        SetupBuildingConfig((TestBuildingIds.Miner, 1f, 0, true, null));
        if (restrict) RestrictMinerToIron();
        _resourceMap.Add(int2.zero, Entities.CreateResourceNode(int2.zero, type, amount));
        var candidate = new PlacementRequestCandidateElement(TestBuildingIds.Miner, new int2(2), int2.zero);
        var preview = new System.Collections.Generic.List<BuildingToolPreviewItem>();
        Assert.AreEqual(allowed, BuildingToolWorld.Preview(_entityManager, new[] { candidate }, preview));
        if (!allowed) Assert.AreEqual(PlacementValidationCode.RequiresResourceNode, preview[0].Validation.Code);
        CreatePlacementRequest(PlacementFlags.StrictAllOrNothing, candidate);
        UpdateCommandPhase();
        using var sites = _entityManager.CreateEntityQuery(typeof(ConstructionSite));
        Assert.AreEqual(allowed ? 1 : 0, sites.CalculateEntityCount());
    }

    private void RestrictMinerToIron()
    {
        using var config = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        var definitions = _entityManager.GetBuffer<BuildingConfigElement>(config.GetSingletonEntity());
        var row = definitions[0];
        Assert.AreEqual(TestBuildingIds.Miner, row.BuildingId);
        row.MiningTargets.Items.Set(ItemIndex.Iron_Ore.Value, true);
        definitions[0] = row;
    }

    [Test]
    public void AValidDepositDoesNotOverrideFluidExclusionInABatch()
    {
        SetupBuildingConfig((TestBuildingIds.Miner, 1f, 0, true, null));
        RestrictMinerToIron();
        var other = new int2(4, 0);
        _resourceMap.Add(int2.zero, Entities.CreateResourceNode(int2.zero, ItemIndex.Coal, 1));
        var iron = new int2(1, 0);
        _resourceMap.Add(iron, Entities.CreateResourceNode(iron, ItemIndex.Iron_Ore, 1));
        _resourceMap.Add(other, Entities.CreateResourceNode(other, ItemIndex.Iron_Ore, 1));
        var sources = _entityManager.CreateEntity(typeof(FluidSourceElement));
        _entityManager.GetBuffer<FluidSourceElement>(sources).Add(new FluidSourceElement { Cell = other + 1, FluidId = 16000001 });
        var candidates = new[]
        {
            new PlacementRequestCandidateElement(TestBuildingIds.Miner, new int2(2), int2.zero),
            new PlacementRequestCandidateElement(TestBuildingIds.Miner, new int2(2), other)
        };
        var preview = new System.Collections.Generic.List<BuildingToolPreviewItem>();
        Assert.IsFalse(BuildingToolWorld.Preview(_entityManager, candidates, preview));
        Assert.AreEqual(PlacementValidationCode.ReservedForFluidIntake, preview[1].Validation.Code);
        CreatePlacementRequest(PlacementFlags.AllowPartialPlacement, candidates);
        UpdateCommandPhase();
        using var sites = _entityManager.CreateEntityQuery(typeof(ConstructionSite), typeof(GridPosition));
        Assert.AreEqual(int2.zero, sites.GetSingleton<GridPosition>().Value);
    }

    [Test]
    public void Test01_SinglePlacementRequest_CreatesConstructionSiteWithMaterialsAndStamp()
    {
        // Arrange
        SetupBuildingConfig((
            TestBuildingIds.Miner,
            0.1f,
            0,
            true,
            new[] { (ItemIndex.Iron, 3) }));

        // 채굴기 배치에 필요한 자원 공간 인덱스 입력을 직접 준비한다.
        Entity ore = Entities.CreateResourceNode(int2.zero, ItemIndex.Iron_Ore, 1);
        _resourceMap.Add(int2.zero, ore);

        var req = CreatePlacementRequest(
            PlacementFlags.StrictAllOrNothing,
            new PlacementRequestCandidateElement(TestBuildingIds.Miner, new int2(2, 2), new int2(0, 0), DirectionEnum.Up));

        // BuildingPlacementCommandSystem을 실행하고 EndCommand를 재생한다.
        UpdateCommandPhase();

        // EndCommand에서 공개된 ConstructionSite를 확인한다.
        var query = _entityManager.CreateEntityQuery(typeof(ConstructionSite), typeof(BuildingFootprint), typeof(GridPosition), typeof(PlacementStamp));
        Assert.AreEqual(1, query.CalculateEntityCount(), "Exactly 1 ConstructionSite must be spawned.");

        var siteEntity = query.GetSingletonEntity();
        var site = _entityManager.GetComponentData<ConstructionSite>(siteEntity);
        var footprint = _entityManager.GetComponentData<BuildingFootprint>(siteEntity);
        var pos = _entityManager.GetComponentData<GridPosition>(siteEntity);
        var stamp = _entityManager.GetComponentData<PlacementStamp>(siteEntity);

        Assert.AreEqual(TestBuildingIds.Miner, site.TargetBuildingId);
        Assert.AreEqual(new int2(2, 2), footprint.Size);
        Assert.AreEqual(new int2(0, 0), pos.Value);
        Assert.GreaterOrEqual(stamp.Tick, 1UL);
        Assert.AreEqual(0U, stamp.Order);

        // 2. 자재 요구량 버퍼 검증 (Iron 3개 요구, 0개 조달)
        var matBuffer = _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(siteEntity);
        Assert.AreEqual(1, matBuffer.Length);
        Assert.AreEqual(ItemIndex.Iron, matBuffer[0].ItemType);
        Assert.AreEqual(3, matBuffer[0].RequiredQuantity);
        Assert.AreEqual(0, matBuffer[0].DeliveredQuantity);
        Assert.IsFalse(matBuffer[0].IsSatisfied);

        // 3. 요청 엔티티 소비(Consume-on-Apply) 검증
        Assert.IsFalse(_entityManager.Exists(req), "Placement request entity must be destroyed after processing.");
    }

    [Test]
    public void Test02_StrictAllOrNothing_Batch_RollsBackAllOnConflict()
    {
        // (1, 0) 타일에 이미 장애물(건물) 존재
        _buildingMap.Add(new int2(1, 0), new BuildingInfo(new Entity { Index = 10 }, DirectionEnum.Up, TestBuildingIds.Storage, new int2(1, 0)));

        // 3개 벨트 배치 요청
        var req = CreatePlacementRequest(
            PlacementFlags.StrictAllOrNothing,
            new PlacementRequestCandidateElement(TestBuildingIds.Belt, new int2(1, 1), new int2(0, 0)),
            new PlacementRequestCandidateElement(TestBuildingIds.Belt, new int2(1, 1), new int2(1, 0)), // 충돌!
            new PlacementRequestCandidateElement(TestBuildingIds.Belt, new int2(1, 1), new int2(2, 0)));

        // Act
        UpdateCommandPhase();

        // Assert: 1개 충돌로 인해 전체 묶음이 롤백되어 공사 현장 엔티티가 0개여야 함
        var query = _entityManager.CreateEntityQuery(typeof(ConstructionSite));
        Assert.AreEqual(0, query.CalculateEntityCount(), "StrictAllOrNothing must rollback entire batch on single conflict.");

        // 요청 엔티티는 정상 소비되어야 함
        Assert.IsFalse(_entityManager.Exists(req));
    }

    [Test]
    public void Test03_AllowPartialPlacement_Batch_CreatesOnlyValidSites()
    {
        // (1, 0) 타일에 이미 장애물(건물) 존재
        _buildingMap.Add(new int2(1, 0), new BuildingInfo(new Entity { Index = 10 }, DirectionEnum.Up, TestBuildingIds.Storage, new int2(1, 0)));

        // 3개 벨트 배치 요청 (AllowPartialPlacement 활성화)
        var req = CreatePlacementRequest(
            PlacementFlags.AllowPartialPlacement,
            new PlacementRequestCandidateElement(TestBuildingIds.Belt, new int2(1, 1), new int2(0, 0)),
            new PlacementRequestCandidateElement(TestBuildingIds.Belt, new int2(1, 1), new int2(1, 0)), // 충돌!
            new PlacementRequestCandidateElement(TestBuildingIds.Belt, new int2(1, 1), new int2(2, 0)));

        // Act
        UpdateCommandPhase();

        // Assert: 충돌한 후보(1)를 제외하고 유효한 2개의 공사 현장이 생성되어야 함
        var query = _entityManager.CreateEntityQuery(typeof(ConstructionSite), typeof(GridPosition));
        Assert.AreEqual(2, query.CalculateEntityCount());

        var positions = query.ToComponentDataArray<GridPosition>(Allocator.Temp);
        Assert.IsTrue((positions[0].Value.Equals(new int2(0, 0)) && positions[1].Value.Equals(new int2(2, 0))) ||
                      (positions[0].Value.Equals(new int2(2, 0)) && positions[1].Value.Equals(new int2(0, 0))));
        positions.Dispose();

        Assert.IsFalse(_entityManager.Exists(req));
    }

    [Test]
    public void Test05_BuildingConfig_ResearchLocked_RejectsPlacement()
    {
        // Arrange: ResearchBuilding이 IsUnlocked = false로 등록됨
        SetupBuildingConfig((
            TestBuildingIds.ResearchBuilding,
            1.0f,
            0,
            false,
            new[] { (ItemIndex.Iron, 3) }));

        var req = CreatePlacementRequest(
            PlacementFlags.StrictAllOrNothing,
            new PlacementRequestCandidateElement(TestBuildingIds.ResearchBuilding, new int2(2, 2), new int2(0, 0)));

        // Act
        UpdateCommandPhase();

        // Assert: 잠긴 건물이므로 공사 현장이 생성되지 않고 거부되어야 함
        var query = _entityManager.CreateEntityQuery(typeof(ConstructionSite));
        Assert.AreEqual(0, query.CalculateEntityCount(), "Research locked building must be rejected.");

        Assert.IsFalse(_entityManager.Exists(req));
    }

    [Test]
    public void Test06_GroundItems_TagsAwaitingItemClearance()
    {
        // Arrange: (2, 2) 타일에 바닥 아이템 등록
        _itemMap.Add(new int2(2, 2), new Entity { Index = 55 });

        var req = CreatePlacementRequest(
            PlacementFlags.StrictAllOrNothing,
            new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), new int2(2, 2)));

        // Act
        UpdateCommandPhase();

        // Assert: 공사 현장은 생성되되, AwaitingItemClearance 플래그가 붙어있어야 함
        var query = _entityManager.CreateEntityQuery(typeof(ConstructionSite));
        Assert.AreEqual(1, query.CalculateEntityCount());

        var siteEntity = query.GetSingletonEntity();
        var site = _entityManager.GetComponentData<ConstructionSite>(siteEntity);
        Assert.IsTrue(site.Flags.HasFlag(ConstructionSiteFlags.AwaitingItemClearance), "Site must have AwaitingItemClearance flag when ground items exist.");

        Assert.IsFalse(_entityManager.Exists(req));
    }

    [Test]
    public void Test07_BatchInternalContention_ArbitratesDeterministically()
    {
        // Arrange: 동일 묶음 내에서 2개의 후보가 동일한 (0, 0)을 동시 요청
        var req = CreatePlacementRequest(
            PlacementFlags.AllowPartialPlacement,
            new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), new int2(0, 0)),
            new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), new int2(0, 0)));

        // Act
        UpdateCommandPhase();

        // Assert: 앞선 후보 0만 승인되어 총 1개 생성, 뒤 후보 1은 선점 충돌로 거부
        var query = _entityManager.CreateEntityQuery(typeof(ConstructionSite), typeof(PlacementStamp));
        Assert.AreEqual(1, query.CalculateEntityCount(), "Only first candidate must be approved in internal contention.");

        var stamp = query.GetSingleton<PlacementStamp>();
        Assert.AreEqual(0U, stamp.Order);

        Assert.IsFalse(_entityManager.Exists(req));
    }

    [TestCase(PlacementFlags.StrictAllOrNothing, PlacementFlags.StrictAllOrNothing, true)]
    [TestCase(PlacementFlags.StrictAllOrNothing, PlacementFlags.AllowPartialPlacement, true)]
    [TestCase(PlacementFlags.AllowPartialPlacement, PlacementFlags.StrictAllOrNothing, true)]
    [TestCase(PlacementFlags.AllowPartialPlacement, PlacementFlags.AllowPartialPlacement, true)]
    [TestCase(PlacementFlags.StrictAllOrNothing, PlacementFlags.StrictAllOrNothing, false)]
    [TestCase(PlacementFlags.StrictAllOrNothing, PlacementFlags.AllowPartialPlacement, false)]
    [TestCase(PlacementFlags.AllowPartialPlacement, PlacementFlags.StrictAllOrNothing, false)]
    [TestCase(PlacementFlags.AllowPartialPlacement, PlacementFlags.AllowPartialPlacement, false)]
    public void Test10_SeparateRequests_ReceiptOrderPreventsDuplicateFootprints(
        PlacementFlags firstFlags, PlacementFlags laterFlags, bool sameOrigin)
    {
        SetupBuildingConfig((TestBuildingIds.Belt, 1f, 0, true, null), (TestBuildingIds.Storage, 1f, 4, true, null));
        Entities.SetBuildingFootprint(TestBuildingIds.Belt, new int2(2, 3));
        Entities.SetBuildingFootprint(TestBuildingIds.Storage, new int2(2, 3));
        Entity first = CreatePlacementRequest(firstFlags,
            new PlacementRequestCandidateElement(TestBuildingIds.Belt, new int2(2, 3), int2.zero, DirectionEnum.Right, 500UL));
        int2 overlappingOrigin = sameOrigin ? int2.zero : new int2(2, 1);
        Entity later = CreatePlacementRequest(laterFlags,
            new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(2, 3), overlappingOrigin, DirectionEnum.Up, 1UL),
            new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(2, 3), new int2(8, 8)));
        // 먼저 접수한 요청을 다른 archetype으로 옮겨 Query 배열 순서를 접수 순서의 근거로 삼지 않는다.
        _entityManager.AddComponentData(first, new Direction(DirectionEnum.Right));

        UpdateCommandPhase();

        bool allowPartial = laterFlags == PlacementFlags.AllowPartialPlacement;
        using var sites = _entityManager.CreateEntityQuery(typeof(ConstructionSite));
        Assert.AreEqual(allowPartial ? 2 : 1, sites.CalculateEntityCount());
        Assert.IsFalse(_entityManager.Exists(first));
        Assert.IsFalse(_entityManager.Exists(later));
        UpdateBuildingSpatialIndex();

        Entity winner = _buildingMap[int2.zero].Entity;
        Assert.AreEqual(500UL, _entityManager.GetComponentData<PlacementStamp>(winner).Tick);
        Assert.AreEqual(allowPartial ? 12 : 6, _buildingMap.Count());
        for (int y = 0; y < 2; y++)
        {
            for (int x = 0; x < 3; x++)
            {
                Assert.AreEqual(winner, _buildingMap[new int2(x, y)].Entity);
            }
        }

        Assert.IsFalse(_buildingMap.ContainsKey(new int2(3, 1)));
        Assert.AreEqual(allowPartial, _buildingMap.ContainsKey(new int2(8, 8)));
    }

    [Test]
    public void Test11_StrictFailure_DoesNotKeepTentativeCellsOrReleaseEarlierApproval()
    {
        CreatePlacementRequest(PlacementFlags.StrictAllOrNothing,
            new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), int2.zero));
        CreatePlacementRequest(PlacementFlags.StrictAllOrNothing,
            new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), new int2(2, 0)),
            new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), int2.zero));
        CreatePlacementRequest(PlacementFlags.StrictAllOrNothing,
            new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), new int2(2, 0)),
            new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), int2.zero));
        // 세 번째도 앞 승인과 충돌해 전체 거부한다. 실패 묶음의 빈 셀은 네 번째가 사용할 수 있다.
        CreatePlacementRequest(PlacementFlags.StrictAllOrNothing,
            new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), new int2(2, 0)));

        UpdateCommandPhase();

        using var sites = _entityManager.CreateEntityQuery(typeof(ConstructionSite));
        Assert.AreEqual(2, sites.CalculateEntityCount());
        UpdateBuildingSpatialIndex();
        Assert.AreEqual(2, _buildingMap.Count());
        Assert.AreEqual(0U, _entityManager.GetComponentData<PlacementStamp>(_buildingMap[int2.zero].Entity).Order);
        Assert.IsTrue(_buildingMap.ContainsKey(new int2(2, 0)));
        Assert.AreNotEqual(_buildingMap[int2.zero].Entity, _buildingMap[new int2(2, 0)].Entity);
    }

    [TestCase(DirectionEnum.Up, DirectionEnum.Up, 0.95f, 0.05f, true)]
    [TestCase(DirectionEnum.Up, DirectionEnum.Right, 0.95f, 0.05f, false)]
    [TestCase(DirectionEnum.Up, DirectionEnum.Count, 0.95f, 0.05f, false)]
    [TestCase(DirectionEnum.Left, DirectionEnum.Up, 0.95f, 0.95f, false)]
    [TestCase(DirectionEnum.Left, DirectionEnum.Left, 0.875f, 0.875f, true)]
    [TestCase(DirectionEnum.Left, DirectionEnum.Left, 14680065f / 16777216f, 14696841f / 16777216f, false)]
    public void BeltRedirectUsesSpacingOnTheSharedBoundary(DirectionEnum nextExit, DirectionEnum itemEntry,
        float sourceProgress, float destinationProgress, bool allowed)
    {
        int2 source = int2.zero;
        int2 destination = new int2(1, 0);
        Entity turningBelt = Entities.CreateBelt(source, DirectionEnum.Up);
        Entity nextBelt = Entities.CreateBelt(destination, nextExit);
        _buildingMap.Add(source, new BuildingInfo(turningBelt, DirectionEnum.Up, TestBuildingIds.Belt, source));
        _buildingMap.Add(destination, new BuildingInfo(nextBelt, nextExit, TestBuildingIds.Belt, destination));

        Entity sourceItem = Entities.CreateBeltItem(source, DirectionEnum.Up, sourceProgress);
        Entity nextItem = Entities.CreateBeltItem(destination, itemEntry, destinationProgress);
        _entityManager.SetComponentData(nextItem, new BeltMovementState(destinationProgress, itemEntry));
        _itemMap.Add(source, sourceItem);
        _itemMap.Add(destination, nextItem);

        var redirect = new PlacementRequestCandidateElement(TestBuildingIds.Belt, new int2(1, 1), source, DirectionEnum.Right);
        var preview = new System.Collections.Generic.List<BuildingToolPreviewItem>();
        Assert.AreEqual(allowed, BuildingToolWorld.Preview(_entityManager, new[] { redirect }, preview));
        Assert.AreEqual(allowed ? PlacementValidationCode.BeltUpgradeAllowed : PlacementValidationCode.InsufficientBeltSpacing,
            preview[0].Validation.Code);

        CreatePlacementRequest(PlacementFlags.StrictAllOrNothing, redirect);
        UpdateCommandPhase();
        Assert.AreEqual(allowed ? DirectionEnum.Right : DirectionEnum.Up, _entityManager.GetComponentData<Direction>(turningBelt).dir);
        Assert.AreEqual(sourceProgress, _entityManager.GetComponentData<BeltMovementState>(sourceItem).Progress);
        Assert.AreEqual(destinationProgress, _entityManager.GetComponentData<BeltMovementState>(nextItem).Progress);
    }

    [TestCase(PlacementFlags.StrictAllOrNothing)]
    [TestCase(PlacementFlags.AllowPartialPlacement)]
    public void Test12_SeparateBeltDirectionRequests_FirstApprovalWins(PlacementFlags laterFlags)
    {
        Entity belt = _entityManager.CreateEntity(typeof(BuildingIdentity), typeof(BuildingFootprint), typeof(GridPosition), typeof(Direction));
        _entityManager.AddComponentData(belt, LocalTransform.Identity);
        TestEntityFactory.SetBuildingIdentity(_entityManager, belt, TestBuildingIds.Belt);
        if (!_entityManager.HasComponent<BeltComponent>(belt))
        {
            _entityManager.AddComponentData(belt, new BeltComponent(2f));
        }
        _entityManager.SetComponentData(belt, new BuildingFootprint(new int2(1, 1)));
        _entityManager.SetComponentData(belt, new GridPosition(int2.zero));
        _entityManager.SetComponentData(belt, new Direction(DirectionEnum.Up));
        _buildingMap.Add(int2.zero, new BuildingInfo(belt, DirectionEnum.Up, TestBuildingIds.Belt, int2.zero));
        CreatePlacementRequest(PlacementFlags.StrictAllOrNothing,
            new PlacementRequestCandidateElement(TestBuildingIds.Belt, new int2(1, 1), int2.zero, DirectionEnum.Right));
        CreatePlacementRequest(laterFlags,
            new PlacementRequestCandidateElement(TestBuildingIds.Belt, new int2(1, 1), int2.zero, DirectionEnum.Down),
            new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), new int2(8, 8)));

        UpdateCommandPhase();

        bool allowPartial = laterFlags == PlacementFlags.AllowPartialPlacement;
        Assert.AreEqual(DirectionEnum.Right, _entityManager.GetComponentData<Direction>(belt).dir);
        var visual = _entityManager.GetComponentData<LocalTransform>(belt);
        Assert.Less(math.distance(new float3(1f, 0f, 0f), math.rotate(visual.Rotation, new float3(0f, 1f, 0f))), 0.0001f,
            "첫 승인으로 바뀐 방향과 벨트 이미지의 방향이 같아야 한다.");
        using var sites = _entityManager.CreateEntityQuery(typeof(ConstructionSite));
        Assert.AreEqual(allowPartial ? 1 : 0, sites.CalculateEntityCount());
        UpdateBuildingSpatialIndex();
        Assert.AreEqual(belt, _buildingMap[int2.zero].Entity);
        Assert.AreEqual(DirectionEnum.Right, _buildingMap[int2.zero].Direction);
        Assert.AreEqual(allowPartial ? 2 : 1, _buildingMap.Count());
    }

    [Test]
    public void ExistingBeltWithDifferentBuildingId_RejectsDirectionChange()
    {
        const int existingBuildingId = 11000502;
        Entity belt = _entityManager.CreateEntity(typeof(BuildingIdentity), typeof(BuildingFootprint), typeof(GridPosition), typeof(Direction));
        TestEntityFactory.SetBuildingIdentity(_entityManager, belt, existingBuildingId);
        if (!_entityManager.HasComponent<BeltComponent>(belt))
        {
            _entityManager.AddComponentData(belt, new BeltComponent(2f));
        }
        _entityManager.SetComponentData(belt, new BuildingFootprint(new int2(1, 1)));
        _entityManager.SetComponentData(belt, new GridPosition(int2.zero));
        _entityManager.SetComponentData(belt, new Direction(DirectionEnum.Up));
        UpdateBuildingSpatialIndex();
        Assert.AreEqual(existingBuildingId, _buildingMap[int2.zero].BuildingId);

        CreatePlacementRequest(PlacementFlags.StrictAllOrNothing,
            new PlacementRequestCandidateElement(TestBuildingIds.Belt, new int2(1, 1), int2.zero, DirectionEnum.Right));
        UpdateCommandPhase();

        Assert.AreEqual(DirectionEnum.Up, _entityManager.GetComponentData<Direction>(belt).dir);
        using var sites = _entityManager.CreateEntityQuery(typeof(ConstructionSite));
        Assert.AreEqual(0, sites.CalculateEntityCount());
    }

    [Test]
    public void ExistingBeltWithMatchingBuildingId_CanTurnOnlyAtItsOrigin()
    {
        var origin = new int2(10, 12);
        var footprint = new int2(2, 1);
        Entities.SetBuildingFootprint(TestBuildingIds.Belt, footprint);
        Entity prefab = _entityManager.CreateEntity(typeof(Prefab), typeof(LocalTransform));
        _entityManager.SetComponentData(prefab, LocalTransform.Identity);
        Entity database = _entityManager.CreateEntity(typeof(BuildingPrefabDatabase));
        _entityManager.AddBuffer<BuildingPrefabElement>(database).Add(new BuildingPrefabElement(prefab, TestBuildingIds.Belt));
        Entity belt = _entityManager.CreateEntity(typeof(BuildingIdentity), typeof(BuildingFootprint), typeof(GridPosition), typeof(Direction));
        _entityManager.AddComponentData(belt, LocalTransform.FromPosition(origin.x, origin.y, 0f));
        _entityManager.AddComponentData(belt, new PostTransformMatrix
        {
            Value = float4x4.TRS(new float3(0.5f, 0f, 0f), quaternion.identity, new float3(2f, 1f, 1f))
        });
        TestEntityFactory.SetBuildingIdentity(_entityManager, belt, TestBuildingIds.Belt);
        if (!_entityManager.HasComponent<BeltComponent>(belt))
        {
            _entityManager.AddComponentData(belt, new BeltComponent(2f));
        }
        _entityManager.SetComponentData(belt, new BuildingFootprint(footprint));
        _entityManager.SetComponentData(belt, new GridPosition(origin));
        _entityManager.SetComponentData(belt, new Direction(DirectionEnum.Up));
        UpdateBuildingSpatialIndex();

        CreatePlacementRequest(PlacementFlags.StrictAllOrNothing,
            new PlacementRequestCandidateElement(TestBuildingIds.Belt, footprint, origin + new int2(1, 0), DirectionEnum.Right));
        UpdateCommandPhase();
        Assert.AreEqual(DirectionEnum.Up, _entityManager.GetComponentData<Direction>(belt).dir);
        Assert.AreEqual(quaternion.identity, _entityManager.GetComponentData<LocalTransform>(belt).Rotation);

        CreatePlacementRequest(PlacementFlags.StrictAllOrNothing,
            new PlacementRequestCandidateElement(TestBuildingIds.Belt, footprint, origin, DirectionEnum.Right));
        UpdateCommandPhase();
        Assert.AreEqual(DirectionEnum.Right, _entityManager.GetComponentData<Direction>(belt).dir);
        Assert.AreEqual(origin, _entityManager.GetComponentData<GridPosition>(belt).Value);
        var localTransform = _entityManager.GetComponentData<LocalTransform>(belt);
        Assert.AreEqual(new float3(origin.x, origin.y, 0f), localTransform.Position);
        var visualTransform = math.mul(localTransform.ToMatrix(), _entityManager.GetComponentData<PostTransformMatrix>(belt).Value);
        float3 firstCorner = math.transform(visualTransform, new float3(-0.5f, -0.5f, 0f));
        float3 oppositeCorner = math.transform(visualTransform, new float3(0.5f, 0.5f, 0f));
        Assert.Less(math.distance(new float3(9.5f, 11.5f, 0f), math.min(firstCorner, oppositeCorner)), 0.0001f);
        Assert.Less(math.distance(new float3(10.5f, 13.5f, 0f), math.max(firstCorner, oppositeCorner)), 0.0001f);
        using var sites = _entityManager.CreateEntityQuery(typeof(ConstructionSite));
        Assert.AreEqual(0, sites.CalculateEntityCount());
    }

    private void UpdateBuildingSpatialIndex()
    {
        _spatialSyncHandle.Update(_world.Unmanaged);
        using var fenceQuery = _entityManager.CreateEntityQuery(typeof(BuildingSpatialIndexFence));
        fenceQuery.GetSingletonRW<BuildingSpatialIndexFence>().ValueRW.State.Complete();
    }

    // 별도 비중첩 묶음의 마지막 후보가 뒤 묶음의 첫 후보보다 우선하고 완공 뒤에도 출고 중재에 전달되는 회귀.
    [TestCase(1, 0UL, 0UL)]
    [TestCase(4, 0UL, 0UL)]
    [TestCase(4, 100UL, 100UL)]
    [TestCase(4, 100UL, 50UL)]
    [TestCase(4, 100UL, 200UL)]
    public void Test13_SeparateRequests_PreserveInstallationOrderThroughCompletionAndOutput(
        int firstCount, ulong firstTick, ulong laterTick)
    {
        SetupBuildingConfig((TestBuildingIds.Storage, 1f, 4, true, null));
        CreateGameplayPrefabDatabases();
        var candidates = new PlacementRequestCandidateElement[firstCount];
        for (int i = 0; i < firstCount; i++)
        {
            int2 position = i == firstCount - 1 ? new int2(1, 0) : new int2(5 + i, 5);
            candidates[i] = new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), position);
        }
        Entity first = BuildingPlacementRequestUtility.Submit(_entityManager,
            new BuildingPlacementRequest(requestTick: firstTick), candidates);
        ulong receipt = _entityManager.GetComponentData<BuildingPlacementRequest>(first).ReceiptSequence;
        Entity later = BuildingPlacementRequestUtility.Submit(_entityManager,
            new BuildingPlacementRequest(requestTick: laterTick), new[]
            {
                new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), new int2(-1, 0))
            });
        _entityManager.AddComponentData(first, new Direction(DirectionEnum.Right));
        // 요청과 완공 엔티티의 할당 이력이 설치 순서의 근거가 되지 않도록 재사용 가능한 슬롯을 만든다.
        Entity recycled = _entityManager.CreateEntity();
        _entityManager.DestroyEntity(recycled);
        Entities.CreateBelt(int2.zero, DirectionEnum.Up);

        UpdateCommandPhase();
        UpdateBuildingSpatialIndex();
        Entity firstSite = _buildingMap[new int2(1, 0)].Entity;
        Entity laterSite = _buildingMap[new int2(-1, 0)].Entity;
        var firstStamp = _entityManager.GetComponentData<PlacementStamp>(firstSite);
        var laterStamp = _entityManager.GetComponentData<PlacementStamp>(laterSite);
        Assert.AreEqual(receipt, firstStamp.ReceiptSequence);
        Assert.AreEqual((uint)(firstCount - 1), firstStamp.Order);

        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ConstructionLifecycleApplySystem>());
        Simulation.Playback(_world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>());
        UpdateBuildingSpatialIndex();
        Entity firstBuilding = _buildingMap[new int2(1, 0)].Entity;
        Entity laterBuilding = _buildingMap[new int2(-1, 0)].Entity;
        Assert.IsFalse(_entityManager.Exists(firstSite));
        Assert.IsFalse(_entityManager.Exists(laterSite));
        Assert.AreEqual(firstStamp, _entityManager.GetComponentData<PlacementStamp>(firstBuilding));
        Assert.AreEqual(laterStamp, _entityManager.GetComponentData<PlacementStamp>(laterBuilding));

        Entity firstItem = Entities.CreateBeltItem(new int2(1, 0), DirectionEnum.Left, 0f);
        Entity laterItem = Entities.CreateBeltItem(new int2(-1, 0), DirectionEnum.Right, 0f);
        _entityManager.SetComponentData(firstBuilding, new BuildingItemOutputDecision(true, ItemIndex.Iron_Ore, int2.zero));
        _entityManager.SetComponentData(laterBuilding, new BuildingItemOutputDecision(true, ItemIndex.Iron_Ore, int2.zero));
        _entityManager.SetComponentEnabled<BuildingItemOutputDecision>(firstBuilding, true);
        _entityManager.SetComponentEnabled<BuildingItemOutputDecision>(laterBuilding, true);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BeltSpatialSyncSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ItemSpatialSyncSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BeltDestinationReservationSystem>());
        bool firstWins = laterTick == 0 || laterTick >= firstTick;
        Assert.AreEqual(firstWins, _entityManager.IsComponentEnabled<BuildingItemOutputDecision>(firstBuilding));
        Assert.AreEqual(!firstWins, _entityManager.IsComponentEnabled<BuildingItemOutputDecision>(laterBuilding));
        Assert.AreEqual(firstWins, DroneSchedulingUtility.ComparePlacement(_entityManager, firstBuilding, laterBuilding) < 0);
    }

    [Test]
    public void Test09_CandidateSpecificRequestTick_AssignsIndividualTicks()
    {
        // 동일 묶음 내에서 2개의 후보가 각각 다른 RequestTick(100UL, 200UL)을 지정
        var req = CreatePlacementRequest(
            PlacementFlags.StrictAllOrNothing,
            new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), new int2(0, 0), DirectionEnum.Up, 100UL),
            new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), new int2(2, 0), DirectionEnum.Up, 200UL));

        UpdateCommandPhase();

        var query = _entityManager.CreateEntityQuery(typeof(ConstructionSite), typeof(GridPosition), typeof(PlacementStamp));
        Assert.AreEqual(2, query.CalculateEntityCount());

        using var entities = query.ToEntityArray(Allocator.Temp);
        var stamp0 = _entityManager.GetComponentData<PlacementStamp>(entities[0]);
        var stamp1 = _entityManager.GetComponentData<PlacementStamp>(entities[1]);
        var pos0 = _entityManager.GetComponentData<GridPosition>(entities[0]);

        if (pos0.Value.x == 0)
        {
            Assert.AreEqual(100UL, stamp0.Tick);
            Assert.AreEqual(200UL, stamp1.Tick);
        }
        else
        {
            Assert.AreEqual(200UL, stamp0.Tick);
            Assert.AreEqual(100UL, stamp1.Tick);
        }
    }
}
