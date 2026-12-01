using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;
using UnityEngine.TestTools;

public class GameBootstrapTests : EcsWorldTestFixture
{
    private FullGameSimulationTestRig _rig;
    private GameBootstrapInitializationSystem _initialization;

    public override void SetUp()
    {
        base.SetUp();
        EnsureItemConfig();
        PrepareProductFluidDefinitions();
        _rig = CreateFullGameSimulation();
        using (var existing = _entityManager.CreateEntityQuery(typeof(BuildingConfig)))
        {
            _entityManager.DestroyEntity(existing.GetSingletonEntity());
        }
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(BuildingConfigLoader.DefaultResourcePath,
            out var configs, out var materials, itemIds: RegisteredItemIds()));
        Assert.AreNotEqual(Entity.Null, BuildingConfigLoader.PublishConfig(_entityManager, configs, materials));
        Assert.AreNotEqual(Entity.Null, StartingItemConfigInitializationSystem.Initialize(_entityManager));
        _initialization = _world.GetOrCreateSystemManaged<GameBootstrapInitializationSystem>();
    }

    [Test]
    public void StartMenuGate_DefersBothBootstrapsAndTheGameTickUntilNewGame()
    {
        using var resources = _entityManager.CreateEntityQuery(typeof(ResourceGenerationSettings));
        _entityManager.SetComponentData(resources.GetSingletonEntity(), new ResourceGenerationSettings(worldSeed: 1, initialChunkSize: 1));
        Entity startGate = _entityManager.CreateEntity(typeof(GameSessionStartPending));
        var chunkInitialization = _world.GetOrCreateSystem<InitialChunkLoadBootstrapSystem>();
        using var sequence = _entityManager.CreateEntityQuery(typeof(BuildingPlacementReceiptSequence));
        ulong tickBeforeStart = _entityManager.GetComponentData<BuildingPlacementReceiptSequence>(sequence.GetSingletonEntity()).CurrentTick;
        chunkInitialization.Update(_world.Unmanaged);
        _initialization.Update();
        _rig.Tick();

        Assert.AreEqual(0, Count<GameBootstrapRequest>());
        Assert.AreEqual(0, Count<GameBootstrapState>());
        Assert.AreEqual(0, Count<ChunkLoadRequestQueue>());
        Assert.AreEqual(tickBeforeStart, _entityManager.GetComponentData<BuildingPlacementReceiptSequence>(sequence.GetSingletonEntity()).CurrentTick);

        _entityManager.DestroyEntity(startGate);
        chunkInitialization.Update(_world.Unmanaged);
        _initialization.Update();
        Assert.AreEqual(1, Count<ChunkLoadRequestQueue>());
        Assert.AreEqual(1, Count<GameBootstrapRequest>());

        _rig.Tick();
        Assert.AreEqual(1, Count<GameBootstrapState>());
    }

    [Test]
    public void DefaultStartup_PublishesMainAnd130StoredItems_AndNeverRepeatsTheGrant()
    {
        _initialization.Update();
        Assert.IsFalse(_initialization.Enabled);
        Assert.AreEqual(1, Count<GameBootstrapRequest>());
        Assert.AreEqual(0, Count<GameBootstrapState>());
        Assert.AreEqual(0, Count<ItemIdentity>());
        _rig.Tick();
        Entity main = MainFacility();
        Assert.IsTrue(_entityManager.HasComponent<IndestructibleBuilding>(main));
        Assert.IsTrue(_entityManager.HasComponent<DroneStation>(main));
        Assert.IsTrue(_entityManager.HasComponent<PowerPole>(main));
        Assert.IsTrue(_entityManager.HasComponent<PowerGenerator>(main));
        Assert.IsTrue(_entityManager.HasComponent<PowerConsumer>(main));
        Assert.AreEqual(int2.zero, _entityManager.GetComponentData<GridPosition>(main).Value);
        Assert.AreEqual(new int2(3, 3), _entityManager.GetComponentData<BuildingFootprint>(main).Size);
        float expectedVisualWidth = 3f + 2f * math.max(0f, BuildingFootprintUtility.VisualOverlapPerSide);
        Assert.AreEqual(expectedVisualWidth, _entityManager.GetComponentData<PostTransformMatrix>(main).Value.c0.x, 0.0001f);
        Assert.AreEqual(DirectionEnum.Up, _entityManager.GetComponentData<Direction>(main).dir);
        Assert.AreEqual(55, _entityManager.GetComponentData<Storage>(main).SlotCount);
        Assert.AreEqual(5, _entityManager.GetComponentData<DroneStationStorage>(main).DedicatedSlotCount);
        Assert.IsFalse(_entityManager.GetComponentData<PlacementStamp>(main).IsDefault);
        Assert.AreEqual(main, GetRecord().MainFacility);
        Assert.AreEqual(0, Count<GameBootstrapRequest>());
        Assert.AreEqual(0, Count<ItemIdentity>());
        Assert.AreEqual(0, Count<DroneWorker>());
        Assert.AreEqual(30, StoredCount(main, ItemTypeEnum.Iron));
        Assert.AreEqual(30, StoredCount(main, ItemTypeEnum.Copper));
        Assert.AreEqual(30, StoredCount(main, ItemTypeEnum.Iron_Stick));
        Assert.AreEqual(30, StoredCount(main, ItemTypeEnum.Copper_Stick));
        Assert.AreEqual(10, StoredCount(main, ItemTypeEnum.Drone));
        var droneSlots = new System.Collections.Generic.HashSet<int>();
        int dedicatedDrones = 0;
        var inventory = _entityManager.GetBuffer<StorageSlotElement>(main, true);
        for (int index = 0; index < inventory.Length; index++)
        {
            var item = inventory[index];
            if (item.Quantity == 0) continue;
            Assert.IsTrue(StationStorageUtility.IsItemSlotAllowed(index, 55, 5, item.ItemType));
            if (item.ItemType == ItemTypeEnum.Drone)
            {
                Assert.IsTrue(droneSlots.Add(index));
                if (index >= 50) dedicatedDrones += item.Quantity;
            }
        }
        int droneStack = ItemMaxStack(ItemTypeEnum.Drone);
        Assert.AreEqual(1 + 9 / droneStack, droneSlots.Count);
        Assert.AreEqual(math.min(10, 5 * droneStack), dedicatedDrones);
        _initialization.Enabled = true;
        _initialization.Update();
        for (int tick = 0; tick < 5; tick++)
        {
            _rig.Tick();
        }
        Assert.AreEqual(main, MainFacility());
        Assert.AreEqual(1, Count<GameBootstrapState>());
        Assert.AreEqual(0, Count<ItemIdentity>());
        Assert.AreNotEqual(Entity.Null, _entityManager.GetComponentData<PowerGridConnection>(main).Grid);
        Assert.AreEqual(main, _entityManager.GetComponentData<PowerGridConnection>(main).PowerPole);
    }

    [Test]
    public void CreationAndGrant_AreInvisibleUntilTheirSingleEndBuildingPlayback()
    {
        _initialization.Update();
        RunApplyOnly();
        Assert.AreEqual(0, Count<GameBootstrapState>());
        Assert.AreEqual(0, Count<ItemIdentity>());
        Assert.AreEqual(Entity.Null, _rig.BuildingAt(int2.zero, TestBuildingIds.MainFacility));
        _world.GetExistingSystemManaged<EndBuildingEntityCommandBufferSystem>().Update();
        Assert.AreEqual(MainFacility(), GetRecord().MainFacility);
        Assert.AreEqual(0, Count<ItemIdentity>());
        _rig.Tick();
    }

    [TestCase("prefabs")]
    [TestCase("definitions")]
    [TestCase("battery")]
    public void DelayedPrerequisite_WaitsAndThenSubmitsExactlyOnce(string missing)
    {
        using var query = missing == "prefabs"
            ? _entityManager.CreateEntityQuery(typeof(PrefabDatabaseReady))
            : missing == "definitions" ? _entityManager.CreateEntityQuery(typeof(StartingItemConfig))
            : _entityManager.CreateEntityQuery(typeof(DroneBatteryConfig));
        _entityManager.DestroyEntity(query.GetSingletonEntity());
        _initialization.Update();
        _initialization.Update();
        Assert.IsTrue(_initialization.Enabled);
        Assert.AreEqual(0, Count<GameBootstrapRequest>());
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager));
        if (missing == "prefabs")
        {
            _entityManager.CreateEntity(typeof(PrefabDatabaseReady));
        }
        else if (missing == "definitions")
        {
            StartingItemConfigInitializationSystem.Initialize(_entityManager);
        }
        else
        {
            DroneConfigInitializationSystem.Initialize(_entityManager);
        }
        _initialization.Update();
        Assert.IsFalse(_initialization.Enabled);
        _rig.Tick();
        Assert.AreEqual(0, Count<ItemIdentity>());
        Assert.AreEqual(1, Count<GameBootstrapState>());
    }

    [Test]
    public void EmptyDefinition_CreatesOnlyMain_AndResourcesUnderTheFootprintArePreserved()
    {
        SetDefinitions("{\"items\":[]}");
        Entity resource = Entities.CreateResourceNode(int2.zero, ItemTypeEnum.Iron_Ore, 200);
        _initialization.Update();
        _rig.Tick();
        Assert.AreEqual(MainFacility(), GetRecord().MainFacility);
        Assert.AreEqual(0, Count<ItemIdentity>());
        Assert.IsTrue(_entityManager.Exists(resource));
        Assert.AreEqual(200, _entityManager.GetComponentData<ResourceNode>(resource).Amount);
    }

    [TestCase(0)]
    [TestCase(20)]
    public void UnrecordedExistingMain_IsPreservedAndStopsBootstrap(int x)
    {
        Entity existing = _rig.Spawn(TestBuildingIds.MainFacility, new int2(x, 0));
        ExpectApplyFailure();
        _initialization.Update();
        RunApplyAndCommit();
        AssertFailedWithoutGrant();
        Assert.IsTrue(_entityManager.Exists(existing));
        Assert.AreEqual(new int2(x, 0), _entityManager.GetComponentData<GridPosition>(existing).Value);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, existing));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void OccupiedStart_RejectsWithoutRemovingTheBuildingOrSite(bool constructionSite)
    {
        Entity blocker = constructionSite ? _rig.PlaceSite(int2.zero)
            : _rig.Spawn(TestBuildingIds.Storage, int2.zero);
        ExpectApplyFailure();
        _initialization.Update();
        RunApplyAndCommit();
        AssertFailedWithoutGrant();
        Assert.IsTrue(_entityManager.Exists(blocker));
    }

    [Test]
    public void PendingCompleteSpawn_AtTheStartIsNotMissedByTheBootstrapPreflight()
    {
        _initialization.Update();
        BuildingPlacementRequestUtility.SubmitSpawn(_entityManager,
            new SpawnBuildingRequest(TestBuildingIds.Storage, int2.zero));
        ExpectApplyFailure();
        _world.GetExistingSystemManaged<GameSimulationGroup>().Update();
        _entityManager.CompleteAllTrackedJobs();
        AssertFailedWithoutGrant();
        Assert.AreNotEqual(Entity.Null, _rig.BuildingAt(int2.zero, TestBuildingIds.Storage));
    }

    [TestCase(0, false)]
    [TestCase(0, false)]
    [TestCase(TestBuildingIds.Storage, true)]
    [TestCase(TestBuildingIds.MainFacility, true)]
    public void RejectedPendingSpawn_DoesNotBecomeBootstrapOccupancy(int type, bool wrongFootprint)
    {
        _initialization.Update();
        Entity request = BuildingPlacementRequestUtility.SubmitSpawn(_entityManager,
            new SpawnBuildingRequest(type, int2.zero,
                footprintSize: wrongFootprint ? new int2(2, 2) : int2.zero));
        if (wrongFootprint)
        {
            LogAssert.Expect(LogType.Error, "[BuildingLifecycleUtility] Requested footprint differs from BuildingConfig. Spawn rejected.");
        }
        _world.GetExistingSystemManaged<GameSimulationGroup>().Update();
        _entityManager.CompleteAllTrackedJobs();
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager),
            "A spawn rejected by its existing owner must not block startup");
        Assert.AreEqual(MainFacility(), GetRecord().MainFacility);
        Assert.AreEqual(0, Count<ItemIdentity>());
        Assert.IsFalse(_entityManager.Exists(request));
    }

    [Test]
    public void MainCompletingAtTheSameEndBuilding_RejectsBootstrapWithoutDuplicatingOrGranting()
    {
        SetMainConstructionFree();
        _initialization.Update();
        PrepareExistingMainSite(new int2(20, 0));
        ExpectApplyFailure();
        _world.GetExistingSystemManaged<GameSimulationGroup>().Update();
        _entityManager.CompleteAllTrackedJobs();
        Assert.AreEqual(1, MainFacilityCount(), "The same publication boundary must not create two main facilities");
        Assert.AreEqual(Entity.Null, _rig.BuildingAt(int2.zero, TestBuildingIds.MainFacility));
        Assert.AreNotEqual(Entity.Null, _rig.BuildingAt(new int2(20, 0), TestBuildingIds.MainFacility));
        AssertFailedWithoutGrant();
    }

    [Test]
    public void UnfundedMainSite_DoesNotBlockBootstrapAsACompletionCandidate()
    {
        _initialization.Update();
        PrepareExistingMainSite(new int2(20, 0));
        _rig.Tick();
        Assert.AreEqual(1, MainFacilityCount());
        Assert.AreEqual(MainFacility(), GetRecord().MainFacility);
        Assert.AreNotEqual(Entity.Null, _rig.SiteAt(new int2(20, 0)));
        Assert.AreEqual(0, Count<ItemIdentity>());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MainCompletion_UsesTheExistingWorldItemAndActiveDestroyClearance(bool pendingDestroy)
    {
        SetMainConstructionFree();
        Entity spawn = _entityManager.CreateEntity();
        _entityManager.AddComponentData(spawn, new SpawnItemRequest(ItemTypeEnum.Iron, new int2(20, 0)));
        _rig.Tick();
        using var worldItems = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Entity item = worldItems.GetSingletonEntity();
        if (pendingDestroy)
        {
            _entityManager.SetComponentEnabled<DestroyItemRequest>(item, true);
        }
        _initialization.Update();
        PrepareExistingMainSite(new int2(20, 0));
        if (pendingDestroy)
        {
            ExpectApplyFailure();
            _world.GetExistingSystemManaged<GameSimulationGroup>().Update();
            _entityManager.CompleteAllTrackedJobs();
            AssertFailedWithoutGrant();
            Assert.AreEqual(Entity.Null, _rig.BuildingAt(int2.zero, TestBuildingIds.MainFacility));
            Assert.AreNotEqual(Entity.Null, _rig.BuildingAt(new int2(20, 0), TestBuildingIds.MainFacility));
            Assert.IsFalse(_entityManager.Exists(item));
        }
        else
        {
            _rig.Tick();
            Assert.AreEqual(MainFacility(), GetRecord().MainFacility);
            Assert.AreNotEqual(Entity.Null, _rig.SiteAt(new int2(20, 0)));
            Assert.IsTrue(_entityManager.Exists(item));
            Assert.IsTrue(_entityManager.HasComponent<ItemIdentity>(item));
            Assert.AreEqual(1, Count<ItemIdentity>());
        }
        Assert.AreEqual(1, MainFacilityCount());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void InsufficientSpace_FailsBeforeAnyMainOrItemIsRecorded(bool exceedsDroneCapacity)
    {
        int generalIronCapacity = 50 * ItemMaxStack(ItemTypeEnum.Iron);
        if (exceedsDroneCapacity)
        {
            int drones = 5 * ItemMaxStack(ItemTypeEnum.Drone) + 1;
            SetDefinitions(
                $"{{\"items\":[{{\"itemType\":\"Drone\",\"quantity\":{drones}}}," +
                "{\"itemType\":\"Iron\",\"quantity\":1}]}");
        }
        else
        {
            SetDefinitions($"{{\"items\":[{{\"itemType\":\"Iron\",\"quantity\":{generalIronCapacity + 1}}}]}}");
        }
        _initialization.Update();
        ExpectApplyFailure();
        RunApplyAndCommit();
        AssertFailedWithoutGrant();
        Assert.AreEqual(Entity.Null, _rig.BuildingAt(int2.zero, TestBuildingIds.MainFacility));
        _initialization.Enabled = true;
        _initialization.Update();
        Assert.IsFalse(_initialization.Enabled);
        Assert.AreEqual(0, Count<GameBootstrapRequest>());
    }

    [Test]
    public void DroneStorage_FillsDedicatedSlotsAndLeavesGeneralSpaceForOtherItems()
    {
        int drones = 5 * ItemMaxStack(ItemTypeEnum.Drone);
        SetDefinitions($"{{\"items\":[{{\"itemType\":\"Drone\",\"quantity\":{drones}}},{{\"itemType\":\"Iron\",\"quantity\":1}}]}}");
        _initialization.Update();
        _rig.Tick();
        Entity main = MainFacility();
        Assert.AreEqual(drones, StoredCount(main, ItemTypeEnum.Drone));
        var rows = _entityManager.GetBuffer<StorageSlotElement>(main, true);
        int dedicated = 0;
        int general = 0;
        for (int index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            if (row.ItemType != ItemTypeEnum.Drone)
            {
                continue;
            }
            if (index >= 50)
            {
                dedicated++;
            }
            else
            {
                general++;
            }
        }
        Assert.AreEqual(5, dedicated);
        Assert.AreEqual(0, general);
        Assert.AreEqual(1, StoredCount(main, ItemTypeEnum.Iron));
    }

    private int ItemMaxStack(ItemTypeEnum itemType)
    {
        using var query = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        var items = _entityManager.GetBuffer<ItemConfigElement>(query.GetSingletonEntity(), true);
        return ItemRegistry.GetMaxStack(items, itemType);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void InvalidCompletionRecord_StopsInsteadOfRecreatingOrGranting(bool wrongBuildingId)
    {
        SetDefinitions("{\"items\":[]}");
        _initialization.Update();
        _rig.Tick();
        Entity main = MainFacility();
        if (wrongBuildingId)
        {
            var building = _entityManager.GetComponentData<BuildingIdentity>(main);
            building.BuildingId = TestBuildingIds.Storage;
            _entityManager.SetComponentData(main, building);
        }
        else
        {
            _entityManager.DestroyEntity(main);
        }
        _initialization.Enabled = true;
        _initialization.Update();
        ExpectApplyFailure();
        RunApplyAndCommit();
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual(1, Count<GameBootstrapState>());
        Assert.AreEqual(0, Count<ItemIdentity>());
        Assert.AreEqual(main, GetRecord().MainFacility);
        Assert.AreEqual(wrongBuildingId, _entityManager.Exists(main));
        Assert.AreEqual(Entity.Null, _rig.BuildingAt(int2.zero, TestBuildingIds.MainFacility));
        if (wrongBuildingId)
            Assert.AreEqual(main, _rig.BuildingAt(int2.zero, TestBuildingIds.Storage));
    }

    [Test]
    public void DuplicateBootstrapRequests_AreRejectedBeforeCreation()
    {
        _initialization.Update();
        _entityManager.CreateEntity(typeof(GameBootstrapRequest));
        ExpectApplyFailure();
        RunApplyAndCommit();
        AssertFailedWithoutGrant();
    }

    [Test]
    public void ReenteredBeforePublication_PreservesThePendingRequestAndItsSingleReceipt()
    {
        _initialization.Update();
        using var requests = _entityManager.CreateEntityQuery(typeof(GameBootstrapRequest));
        Entity request = requests.GetSingletonEntity();
        var stamp = _entityManager.GetComponentData<GameBootstrapRequest>(request).Stamp;
        Entity sequence = WorldSequenceUtility.GetOrCreate(_entityManager, new BuildingPlacementReceiptSequence { NextValue = 1, CurrentTick = 1 });
        ulong next = _entityManager.GetComponentData<BuildingPlacementReceiptSequence>(sequence).NextValue;
        _initialization.Enabled = true;
        _initialization.Update();
        Assert.AreEqual(request, requests.GetSingletonEntity());
        Assert.AreEqual(stamp.ReceiptSequence, _entityManager.GetComponentData<GameBootstrapRequest>(request).Stamp.ReceiptSequence);
        Assert.AreEqual(next, _entityManager.GetComponentData<BuildingPlacementReceiptSequence>(sequence).NextValue);
        _rig.Tick();
        Assert.AreEqual(0, Count<ItemIdentity>());
    }

    [Test]
    public void ExhaustedReceiptSequence_FailsBeforeSubmittingOrCreatingAnything()
    {
        Entity sequence = WorldSequenceUtility.GetOrCreate(_entityManager, new BuildingPlacementReceiptSequence { NextValue = 1, CurrentTick = 1 });
        var state = _entityManager.GetComponentData<BuildingPlacementReceiptSequence>(sequence);
        state.NextValue = ulong.MaxValue;
        _entityManager.SetComponentData(sequence, state);
        LogAssert.Expect(LogType.Error, new Regex("^\\[GameBootstrapInitializationSystem\\]"));
        _initialization.Update();
        Assert.IsFalse(_initialization.Enabled);
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual(0, Count<GameBootstrapRequest>());
        Assert.AreEqual(0, Count<GameBootstrapState>());
        Assert.AreEqual(0, Count<ItemIdentity>());
        Assert.AreEqual(ulong.MaxValue, _entityManager.GetComponentData<BuildingPlacementReceiptSequence>(sequence).NextValue);
    }

    [Test]
    public void ActualDemand_ActivatesStock_ThenReturnsChargesAndStoresIt()
    {
        _initialization.Update();
        _rig.Tick();
        Entity main = MainFacility();
        Entity destination = _rig.Spawn(TestBuildingIds.Storage, new int2(6, 0));
        Entity request = DroneTaskRequestUtility.SubmitCreate(_entityManager,
            DroneLogisticsTaskKindEnum.StorageImport, destination, ItemTypeEnum.Iron, 3);
        bool sawActivation = false;
        bool sawCharging = false;
        bool finished = false;
        for (int tick = 0; tick < 2000; tick++)
        {
            _rig.Tick();
            if (request != Entity.Null)
            {
                if (RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, request, out var result))
                {
                    Assert.AreEqual(DroneTaskRequestStatusEnum.Created, result.Status);
                    request = Entity.Null;
                }
            }
            using var workers = _entityManager.CreateEntityQuery(typeof(DroneWorker));
            using var drones = workers.ToEntityArray(Allocator.Temp);
            foreach (Entity drone in drones)
            {
                if (_entityManager.HasComponent<DroneWorker>(drone) && !sawActivation)
                {
                    Assert.AreEqual(100f, _entityManager.GetComponentData<DroneBatteryState>(drone).CurrentCharge);
                    sawActivation = true;
                }
                sawCharging |= _entityManager.HasComponent<DroneDocked>(drone) &&
                    _entityManager.GetComponentData<PowerSupplyResult>(main).AllocatedEnergy > 0f;
            }
            if (sawActivation && StoredCount(destination, ItemTypeEnum.Iron) == 3 && Count<DroneWorker>() == 0)
            {
                finished = true;
                break;
            }
        }
        Assert.IsTrue(finished);
        Assert.IsTrue(sawCharging);
        Assert.AreEqual(27, StoredCount(main, ItemTypeEnum.Iron));
        Assert.AreEqual(0, Count<ItemIdentity>());
        Assert.AreEqual(10, StoredCount(main, ItemTypeEnum.Drone));
    }

    private void SetDefinitions(string json)
    {
        using var query = _entityManager.CreateEntityQuery(typeof(StartingItemConfig));
        _entityManager.DestroyEntity(query.GetSingletonEntity());
        Assert.AreNotEqual(Entity.Null, StartingItemConfigInitializationSystem.Initialize(_entityManager, json));
    }

    private void SetMainConstructionFree()
    {
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(BuildingConfigLoader.DefaultResourcePath,
            out var configs, out var materials, itemIds: RegisteredItemIds()));
        materials.RemoveAll(row => row.BuildingId == TestBuildingIds.MainFacility);
        using var existing = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        _entityManager.DestroyEntity(existing.GetSingletonEntity());
        Assert.AreNotEqual(Entity.Null, BuildingConfigLoader.PublishConfig(_entityManager, configs, materials));
    }

    // 플레이어의 주 시설 배치 자격 대신 기존 현장의 완공/부트스트랩 경합을 검사하는 명시적 입력이다.
    private void PrepareExistingMainSite(int2 position)
    {
        Entity site = _entityManager.CreateEntity(typeof(BuildingFootprint),
            typeof(GridPosition), typeof(Direction), typeof(ConstructionSite), typeof(PlacementStamp), typeof(LocalTransform));

        _entityManager.SetComponentData(site, new BuildingFootprint(new int2(3, 3)));
        _entityManager.SetComponentData(site, new GridPosition(position));
        _entityManager.SetComponentData(site, new Direction(DirectionEnum.Up));
        _entityManager.SetComponentData(site, new ConstructionSite(targetBuildingId: TestBuildingIds.MainFacility));
        _entityManager.SetComponentData(site, new PlacementStamp(0, 1));
        _entityManager.SetComponentData(site, LocalTransform.FromPosition(position.x, position.y, 0));
        InventoryTestUtility.Initialize(_entityManager, site);
        var requirements = _entityManager.AddBuffer<ConstructionMaterialRequirementElement>(site);
        using var config = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        var materials = _entityManager.GetBuffer<BuildingConstructionMaterialElement>(config.GetSingletonEntity());
        BuildingConfigLookupUtility.PopulateRequirements(materials, TestBuildingIds.MainFacility, ref requirements);
    }

    private int MainFacilityCount()
    {
        using var query = _entityManager.CreateEntityQuery(typeof(BuildingIdentity));
        using var buildings = query.ToComponentDataArray<BuildingIdentity>(Allocator.Temp);
        int count = 0;
        foreach (var building in buildings)
        {
            if (building.BuildingId == TestBuildingIds.MainFacility)
            {
                count++;
            }
        }
        return count;
    }

    private void RunApplyOnly()
    {
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<GameBootstrapApplySystem>());
    }

    private void RunApplyAndCommit()
    {
        RunApplyOnly();
        _world.GetExistingSystemManaged<EndBuildingEntityCommandBufferSystem>().Update();
    }

    private void AssertFailedWithoutGrant()
    {
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual(0, Count<GameBootstrapState>());
        Assert.AreEqual(0, Count<ItemIdentity>());
    }

    private Entity MainFacility()
    {
        Entity main = _rig.BuildingAt(int2.zero, TestBuildingIds.MainFacility);
        Assert.AreNotEqual(Entity.Null, main);
        return main;
    }

    private GameBootstrapState GetRecord()
    {
        using var query = _entityManager.CreateEntityQuery(typeof(GameBootstrapState));
        Assert.AreEqual(1, query.CalculateEntityCount());
        return query.GetSingleton<GameBootstrapState>();
    }

    private int Count<T>() where T : unmanaged, IComponentData
    {
        using var query = _entityManager.CreateEntityQuery(typeof(T));
        return query.CalculateEntityCount();
    }

    private int StoredCount(Entity owner, ItemTypeEnum type) => InventoryTestUtility.Count(_entityManager, owner, type);

    private static void ExpectApplyFailure()
    {
        LogAssert.Expect(LogType.Error, new Regex("^\\[GameBootstrapApplySystem\\]"));
    }
}
