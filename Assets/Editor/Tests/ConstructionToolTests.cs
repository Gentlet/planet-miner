using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using System.Collections.Generic;

/// <summary>입력용 배치 정보와 실제 Command/EndCommand/완공 공개를 검사한다. 실제 화면/물리 입력 검증은 아니다.</summary>
public class ConstructionToolTests : EcsWorldTestFixture
{
    private EndCommandEntityCommandBufferSystem _endCommand;
    private EndBuildingEntityCommandBufferSystem _endBuilding;

    public override void SetUp()
    {
        base.SetUp();
        _world.GetOrCreateSystemManaged<ItemConfigInitSystem>().Update();
        PrepareProductFluidDefinitions();
        _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
        _world.GetOrCreateSystemManaged<RecipeInitSystem>().Update();
        ResearchConfigInitializationSystem.Initialize(_entityManager);
        CreateGameplayPrefabDatabases();
        _world.GetOrCreateSystem<BuildingSpatialSyncSystem>();
        _world.GetOrCreateSystem<ResourceSpatialSyncSystem>();
        _world.GetOrCreateSystem<ItemSpatialSyncSystem>();
        _endCommand = _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
        _endBuilding = _world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MainFacility_IsRejectedByPlayerPlacement_WhileDirectBootstrapPathRemains(bool partial)
    {
        Entity main = Spawn(TestBuildingIds.MainFacility, new int2(50, 50));
        Assert.IsTrue(_entityManager.HasComponent<IndestructibleBuilding>(main));
        Submit(partial ? PlacementFlags.AllowPartialPlacement : PlacementFlags.StrictAllOrNothing,
            Candidate(TestBuildingIds.MainFacility, int2.zero), Candidate(TestBuildingIds.Storage, new int2(10, 0)));
        Place();
        using var sites = Sites();
        Assert.AreEqual(partial ? 1 : 0, sites.Length);
        Assert.AreEqual(0, BuildingToolWorld.Copy(_entityManager, new int2(50), new int2(52)).Count);
    }

    [Test]
    public void InvalidCopiedSettings_RejectStrictBatchWithoutBlockingFollowingValidRequest()
    {
        var invalid = Candidate(TestBuildingIds.Storage, new int2(5, 0));
        invalid.Settings = new PlannedBuildingSettings { HasRecipe = true, RecipeId = 13000001 };
        Submit(PlacementFlags.StrictAllOrNothing, Candidate(TestBuildingIds.Storage, int2.zero), invalid);
        Submit(PlacementFlags.StrictAllOrNothing, Candidate(TestBuildingIds.Storage, int2.zero));
        Place();
        using var sites = Sites();
        Assert.AreEqual(1, sites.Length);
        Assert.AreEqual(int2.zero, _entityManager.GetComponentData<GridPosition>(sites[0]).Value);
    }

    [Test]
    public void CopiedStorageFilter_IsReadyAtEndBuilding_AndFilterChangePreservesExistingStock()
    {
        var filter = new StorageFilter(StorageFilterMode.Whitelist);
        filter.Mask.Set((int)ItemIndex.Copper, true);
        var candidate = Candidate(TestBuildingIds.Storage, int2.zero);
        candidate.Settings = new PlannedBuildingSettings { HasStorageFilter = true, Filter = filter };
        Submit(PlacementFlags.StrictAllOrNothing, candidate);
        Place();
        Entity site;
        using (var sites = Sites()) site = sites[0];
        Assert.IsTrue(_entityManager.HasComponent<PlannedBuildingSettings>(site));
        _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(site).Clear();
        Run<ConstructionLifecycleApplySystem>();
        Assert.IsTrue(_entityManager.Exists(site));
        Simulation.Playback(_endBuilding);
        Assert.IsFalse(_entityManager.Exists(site));
        Entity storage = At(int2.zero);
        Assert.IsFalse(_entityManager.GetComponentData<StorageFilter>(storage).IsItemAllowed(ItemIndex.Iron));
        Assert.IsTrue(_entityManager.GetComponentData<StorageFilter>(storage).IsItemAllowed(ItemIndex.Copper));
        BuildingSettingsUtility.Submit(_entityManager, storage, new PlannedBuildingSettings
        {
            HasStorageFilter = true, Filter = new StorageFilter(StorageFilterMode.AllowAll)
        });
        Run<StorageFilterCommandSystem>();
        Simulation.Playback(_endCommand);
        Entities.CreateStoredItem(storage, ItemIndex.Iron);
        Run<BuildingSpatialSyncSystem>();
        Run<ItemSpatialSyncSystem>();
        var validation = _world.GetOrCreateSystemManaged<WorldInvariantValidationSystem>();
        validation.Update();
        Assert.AreEqual(0, validation.TotalViolationCount, "The stored item must begin in a valid world.");

        BuildingSettingsUtility.Submit(_entityManager, storage, candidate.Settings);
        Run<StorageFilterCommandSystem>();
        Simulation.Playback(_endCommand);
        Assert.IsFalse(_entityManager.GetComponentData<StorageFilter>(storage).IsItemAllowed(ItemIndex.Iron));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, storage));
        Assert.Greater(InventoryTestUtility.Count(_entityManager, storage), 0);
        validation.Update();
        Assert.AreEqual(0, validation.TotalViolationCount, "Changing admission must keep existing stock valid.");
    }

    [Test]
    public void CopiedRecipe_UsesExistingCommandAfterCompletionBeforeNewBuildingProduction()
    {
        var candidate = Candidate(TestBuildingIds.Crafter, int2.zero);
        candidate.Settings = new PlannedBuildingSettings { HasRecipe = true, RecipeId = 13000001 };
        Submit(PlacementFlags.StrictAllOrNothing, candidate);
        Place();
        using (var sites = Sites()) _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(sites[0]).Clear();
        Run<ConstructionLifecycleApplySystem>();
        Simulation.Playback(_endBuilding);
        Entity crafter = At(int2.zero);
        Assert.AreEqual(0, _entityManager.GetComponentData<CrafterState>(crafter).SelectedRecipeId);
        Run<CrafterRecipeCommandSystem>();
        Simulation.Playback(_endCommand);
        Assert.AreEqual(13000001, _entityManager.GetComponentData<CrafterState>(crafter).SelectedRecipeId);
        Assert.Greater(_entityManager.GetComponentData<Storage>(crafter).SlotCount, 0);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));
    }

    [Test]
    public void CopyBeforeFirstCommand_ReadsOnlyTheMatchingCompletionAndPreservesAnExplicitClear()
    {
        var candidate = Candidate(TestBuildingIds.Crafter, int2.zero);
        candidate.Settings = new PlannedBuildingSettings { HasRecipe = true, RecipeId = 13000001 };
        Submit(PlacementFlags.StrictAllOrNothing, candidate);
        Place();
        using (var sites = Sites()) _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(sites[0]).Clear();
        Run<ConstructionLifecycleApplySystem>();
        Simulation.Playback(_endBuilding);
        Entity completed = At(int2.zero);
        Entity adjacent = Spawn(TestBuildingIds.Crafter, new int2(5, 0));
        _entityManager.SetComponentData(_entityManager.CreateEntity(typeof(ChangeCrafterRecipeRequest)),
            new ChangeCrafterRecipeRequest(completed, 0, CrafterRecipeRequestSourceEnum.Direct));
        _entityManager.SetComponentData(_entityManager.CreateEntity(typeof(ChangeCrafterRecipeRequest)),
            new ChangeCrafterRecipeRequest(adjacent, 13000001, CrafterRecipeRequestSourceEnum.Direct));

        Assert.IsTrue(BuildingToolWorld.TryCapture(_entityManager, completed, out var direct));
        Assert.AreEqual(13000001, direct.Settings.RecipeId);
        var range = BuildingToolWorld.Copy(_entityManager, int2.zero, new int2(5, 0));
        Assert.AreEqual(2, range.Count);
        Assert.AreEqual(13000001, range[0].Candidate.Settings.RecipeId);
        Assert.AreEqual(0, range[1].Candidate.Settings.RecipeId);
        Assert.AreEqual(0, _entityManager.GetComponentData<CrafterState>(completed).SelectedRecipeId);

        Run<CrafterRecipeCommandSystem>();
        Simulation.Playback(_endCommand);
        Assert.IsTrue(BuildingToolWorld.TryCapture(_entityManager, completed, out var cleared));
        Assert.IsTrue(cleared.Settings.HasRecipe);
        Assert.AreEqual(0, cleared.Settings.RecipeId);
        Assert.AreEqual(13000001, _entityManager.GetComponentData<CrafterState>(adjacent).SelectedRecipeId);
    }

    [Test]
    public void Copy_UsesPartialFootprint_AndCapturesActiveSiteSettingsWithoutItems()
    {
        Entity crafter = Spawn(TestBuildingIds.Crafter, new int2(5, 5));
        Entity request = _entityManager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        _entityManager.SetComponentData(request, new ChangeCrafterRecipeRequest(crafter, 13000001));
        Run<CrafterRecipeCommandSystem>();
        Simulation.Playback(_endCommand);
        var storage = Candidate(TestBuildingIds.Storage, new int2(20, 20));
        storage.Settings = new PlannedBuildingSettings
        {
            HasStorageFilter = true, Filter = new StorageFilter(StorageFilterMode.Blacklist)
        };
        Submit(PlacementFlags.StrictAllOrNothing, storage);
        Place();
        var clipboard = BuildingToolWorld.Copy(_entityManager, new int2(6, 6), new int2(20, 20));
        Assert.AreEqual(2, clipboard.Count);
        Assert.AreEqual(new int2(-1, -1), clipboard[0].Offset);
        Assert.AreEqual(13000001, clipboard[0].Candidate.Settings.RecipeId);
        Assert.IsTrue(clipboard[1].Candidate.Settings.HasStorageFilter);
        using var items = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Assert.AreEqual(0, items.CalculateEntityCount());
    }

    [Test]
    public void Geometry_UsesFootprintStrideAndStablePivotThroughFourRotations()
    {
        var template = new PlacementRequestCandidateElement(TestBuildingIds.Belt,
            new int2(2, 3), int2.zero, DirectionEnum.Right);
        var line = new List<PlacementRequestCandidateElement>();
        Assert.IsTrue(BuildingToolGeometry.TryLine(template, int2.zero, new int2(-8, 1), 10, line));
        Assert.AreEqual(3, line.Count);
        Assert.AreEqual(new int2(-6, 0), line[2].OriginPosition);
        var blueprint = new List<BuildingBlueprintElement>
        {
            new BuildingBlueprintElement { Offset = new int2(-1, 2), Candidate = template, RotatesDirection = true }
        };
        for (int i = 0; i < 4; i++)
        {
            Assert.IsTrue(BuildingToolGeometry.TryRotate(blueprint));
        }
        Assert.AreEqual(new int2(-1, 2), blueprint[0].Offset);
        Assert.AreEqual(DirectionEnum.Right, blueprint[0].Candidate.Direction);
        Assert.IsFalse(BuildingToolGeometry.TryLine(template, int2.zero, new int2(1000), 5, line));
        Assert.AreEqual(0, line.Count);
    }

    [Test]
    public void RangeRequest_DeduplicatesBuildingsAndSkipsBeltFloorItemsAndMainFacility()
    {
        Entity storage = Spawn(TestBuildingIds.Storage, int2.zero);
        Entity main = Spawn(TestBuildingIds.MainFacility, new int2(10, 10));
        Entity belt = Spawn(TestBuildingIds.Belt, new int2(4, 0));
        Entity beltItem = Entities.CreateBeltItem(new int2(4, 0), DirectionEnum.Right, 0.5f);
        Entity floor = Entities.CreateBeltItem(new int2(5, 0), DirectionEnum.Right, 0.5f);
        _entityManager.SetComponentEnabled<BeltMovementState>(floor, false);
        BuildingToolWorld.RequestRange(_entityManager, new int2(-1), new int2(12));
        using var query = _entityManager.CreateEntityQuery(typeof(DroneTaskRequest));
        using var requests = query.ToComponentDataArray<DroneTaskRequest>(Allocator.Temp);
        int demolition = 0;
        int recovery = 0;
        foreach (var request in requests)
        {
            if (request.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition)
            {
                demolition++;
                Assert.AreNotEqual(main, request.Target);
            }
            if (request.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery)
            {
                recovery++;
                Assert.AreEqual(floor, request.Target);
            }
        }
        Assert.AreEqual(2, demolition);
        Assert.AreEqual(1, recovery);
        using var owners = _entityManager.CreateEntityQuery(typeof(WorldUiRequestOwner));
        Assert.AreEqual(requests.Length, owners.CalculateEntityCount());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Controller_OrdinaryRightDrag_RequestsEachBuildingInThePreviewedRectangleAtRelease(bool reverse)
    {
        Entity crafter = Spawn(TestBuildingIds.Crafter, int2.zero);
        Entity storage = Spawn(TestBuildingIds.Storage, new int2(3, 1));
        Entity interior = Spawn(TestBuildingIds.Storage, new int2(3, 2));
        Spawn(TestBuildingIds.Storage, new int2(3, 4));
        Submit(PlacementFlags.StrictAllOrNothing, Candidate(TestBuildingIds.Storage, new int2(5, 1)));
        Place();
        Entity site = At(new int2(5, 1));
        Entity floor = Entities.CreateBeltItem(new int2(4, 1), DirectionEnum.Right, 0.5f);
        _entityManager.SetComponentEnabled<BeltMovementState>(floor, false);

        World previous = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        var cameraObject = CreateController(out var tools);
        try
        {
            using var tasks = _entityManager.CreateEntityQuery(typeof(DroneTaskRequest), typeof(WorldUiRequestOwner));
            using var cancellations = _entityManager.CreateEntityQuery(typeof(CancelConstructionRequest));
            var lowerCorner = new int2(0, 1);
            var upperCorner = new int2(6, 3);
            int2 start = reverse ? upperCorner : lowerCorner;
            int2 end = reverse ? lowerCorner : upperCorner;
            Frame(tools, start, default, WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Held);
            Assert.AreEqual(0, tasks.CalculateEntityCount());
            Frame(tools, end, default, WorldPointerButtonStateEnum.Held);
            Assert.IsTrue(tools.HasSelectionRectangle);
            Assert.AreEqual(start, tools.SelectionFirst);
            Assert.AreEqual(end, tools.SelectionLast);
            Assert.AreEqual(0, tasks.CalculateEntityCount());
            Assert.AreEqual(0, cancellations.CalculateEntityCount());

            Frame(tools, end, default, WorldPointerButtonStateEnum.Released);
            Assert.IsFalse(tools.HasSelectionRectangle);
            using var requests = tasks.ToComponentDataArray<DroneTaskRequest>(Allocator.Temp);
            var targets = new List<Entity>();
            foreach (var request in requests)
            {
                Assert.AreEqual(DroneLogisticsTaskKindEnum.BuildingDemolition, request.Kind);
                targets.Add(request.Target);
            }
            CollectionAssert.AreEquivalent(new[] { crafter, storage, interior }, targets);
            Assert.AreEqual(site, cancellations.GetSingleton<CancelConstructionRequest>().TargetSite);
        }
        finally
        {
            Invoke(tools, "OnDisable");
            UnityEngine.Object.DestroyImmediate(cameraObject);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    [Test]
    public void Controller_RangeDrag_RequestsOnlyPreviewedTypesAfterConfirmation()
    {
        Entity crafter = Spawn(TestBuildingIds.Crafter, int2.zero);
        Entity storage = Spawn(TestBuildingIds.Storage, new int2(3, 1));
        Spawn(TestBuildingIds.Storage, new int2(3, 2));
        Submit(PlacementFlags.StrictAllOrNothing, Candidate(TestBuildingIds.Storage, new int2(5, 1)));
        Place();
        Entity site = At(new int2(5, 1));
        Entity floor = Entities.CreateBeltItem(new int2(4, 1), DirectionEnum.Right, 0.5f);
        _entityManager.SetComponentEnabled<BeltMovementState>(floor, false);

        World previous = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        var cameraObject = CreateController(out var tools);
        try
        {
            using var tasks = _entityManager.CreateEntityQuery(typeof(DroneTaskRequest), typeof(WorldUiRequestOwner));
            using var cancellations = _entityManager.CreateEntityQuery(typeof(CancelConstructionRequest));
            int2 start = new int2(0, 1);
            int2 end = new int2(6, 1);
            tools.BeginDemolitionRange();
            Frame(tools, start, WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Held);
            Frame(tools, end, WorldPointerButtonStateEnum.Held);
            Assert.IsTrue(tools.HasSelectionRectangle);
            Assert.AreEqual(start, tools.SelectionFirst);
            Assert.AreEqual(end, tools.SelectionLast);
            Assert.IsTrue(tools.WillConfirmRange);
            Assert.AreEqual(0, tasks.CalculateEntityCount());
            Assert.AreEqual(0, cancellations.CalculateEntityCount());

            Frame(tools, end, WorldPointerButtonStateEnum.Released);
            Assert.IsTrue(tools.HasSelectionRectangle, "Multiple removal targets require confirmation.");
            Assert.AreEqual(0, tasks.CalculateEntityCount());
            Assert.AreEqual(0, cancellations.CalculateEntityCount());
            Frame(tools, new int2(30, 30), WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Released);
            Assert.AreEqual(end, tools.SelectionLast, "The active confirmation owns the stored selection.");
            tools.AdjustRange();
            Assert.IsFalse(tools.HasRangeConfirmation);
            Assert.IsTrue(tools.IsAdjustingRange);
            Assert.AreEqual(start, tools.SelectionFirst);
            Assert.AreEqual(end, tools.SelectionLast);
            Frame(tools, end, WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Released);
            Assert.IsTrue(tools.HasRangeConfirmation);
            Assert.AreEqual(0, tasks.CalculateEntityCount());
            Invoke(tools, "ConfirmRange");
            Assert.IsFalse(tools.HasSelectionRectangle);
            using var requests = tasks.ToComponentDataArray<DroneTaskRequest>(Allocator.Temp);
            var targets = new List<Entity>();
            foreach (var request in requests)
            {
                Assert.AreEqual(request.Target == floor ? DroneLogisticsTaskKindEnum.WorldItemRecovery :
                    DroneLogisticsTaskKindEnum.BuildingDemolition, request.Kind);
                targets.Add(request.Target);
            }
            CollectionAssert.AreEquivalent(new[] { crafter, storage, floor }, targets);
            Assert.AreEqual(site, cancellations.GetSingleton<CancelConstructionRequest>().TargetSite);
        }
        finally
        {
            Invoke(tools, "OnDisable");
            UnityEngine.Object.DestroyImmediate(cameraObject);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RangeConfirmationIgnoresExcludedBeltMotionButRechecksRecoverableItems(bool becomesRecoverable)
    {
        int2 first = int2.zero;
        int2 second = new int2(1, 0);
        int2 last = new int2(2, 0);
        Spawn(TestBuildingIds.Belt, first);
        Spawn(TestBuildingIds.Belt, second);
        Entities.CreateBeltItem(first, DirectionEnum.Right, 0.1f);
        Entity moving = Entities.CreateBeltItem(first, DirectionEnum.Right, 0.9f);
        Entities.CreateBeltItem(second, DirectionEnum.Right, 0.5f);
        var previous = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        var camera = CreateController(out var tools);
        try
        {
            tools.BeginDemolitionRange();
            Frame(tools, first, WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Held);
            Frame(tools, last, WorldPointerButtonStateEnum.Released);
            Assert.IsTrue(tools.HasRangeConfirmation);
            _entityManager.SetComponentData(moving, new GridPosition(becomesRecoverable ? last : second));
            if (becomesRecoverable) _entityManager.SetComponentEnabled<BeltMovementState>(moving, false);
            tools.ConfirmRange();
            using var tasks = _entityManager.CreateEntityQuery(typeof(DroneTaskRequest), typeof(WorldUiRequestOwner));
            Assert.AreEqual(becomesRecoverable, tools.HasRangeConfirmation);
            Assert.AreEqual(becomesRecoverable ? 0 : 2, tasks.CalculateEntityCount());
            if (becomesRecoverable)
            {
                tools.ConfirmRange();
                Assert.AreEqual(3, tasks.CalculateEntityCount());
            }
        }
        finally
        {
            Invoke(tools, "OnDisable");
            UnityEngine.Object.DestroyImmediate(camera);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Controller_RangeDragDoesNotResumeAfterRightClickOrPointerCancellation(bool useToolbar)
    {
        Spawn(TestBuildingIds.Storage, int2.zero);
        Entity target = Spawn(TestBuildingIds.Storage, new int2(3, 0));
        World previous = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        var cameraObject = CreateController(out var tools);
        try
        {
            using var tasks = _entityManager.CreateEntityQuery(typeof(DroneTaskRequest), typeof(WorldUiRequestOwner));
            var press = WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Held;
            int2 end = new int2(3, 0);

            tools.SelectBuilding(TestBuildingIds.Storage);
            Frame(tools, int2.zero, default, press);
            Assert.AreEqual(BuildingToolModeEnum.None, tools.Mode);
            Frame(tools, end, default, WorldPointerButtonStateEnum.Held);
            Frame(tools, end, default, WorldPointerButtonStateEnum.Released);
            Assert.AreEqual(0, tasks.CalculateEntityCount());

            tools.BeginDemolitionRange();
            Frame(tools, int2.zero, press);
            Assert.IsTrue(tools.HasSelectionRectangle);
            Frame(tools, end, WorldPointerButtonStateEnum.Cancelled);
            Assert.IsFalse(tools.HasSelectionRectangle);
            Frame(tools, end, WorldPointerButtonStateEnum.Held);
            Frame(tools, end, WorldPointerButtonStateEnum.Released);
            Assert.AreEqual(0, tasks.CalculateEntityCount());

            tools.BeginCopyRange();
            Frame(tools, new int2(-2, 0), press);
            Frame(tools, new int2(-1, 0), press | WorldPointerButtonStateEnum.Released);
            Assert.AreEqual(BuildingToolModeEnum.None, tools.Mode);
            Assert.IsFalse(tools.HasSelectionRectangle);

            Assert.AreEqual(0, tasks.CalculateEntityCount());
            if (useToolbar)
            {
                tools.BeginDemolitionRange();
                Frame(tools, end, WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Held);
                Assert.IsFalse(tools.WillConfirmRange);
                Frame(tools, end, WorldPointerButtonStateEnum.Released);
            }
            else
            {
                Frame(tools, end, default, WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Released);
            }
            Assert.AreEqual(target, tasks.GetSingleton<DroneTaskRequest>().Target);
            Assert.IsFalse(tools.HasSelectionRectangle);
        }
        finally
        {
            Invoke(tools, "OnDisable");
            UnityEngine.Object.DestroyImmediate(cameraObject);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    [Test]
    public void Controller_RangeShowsBothExcludedUndergroundEndsAsOneExcludedJob()
    {
        int2 start = int2.zero;
        int2 end = new int2(3, 0);
        Entity entrance = Spawn(TestBuildingIds.Belt, start);
        Entity exit = Spawn(TestBuildingIds.Belt, end);
        Entity protectedBuilding = Spawn(TestBuildingIds.Belt, new int2(1, 0));
        _entityManager.AddComponent<IndestructibleBuilding>(protectedBuilding);
        _entityManager.AddComponentData(entrance, new UndergroundEndpoint { Partner = exit, IsEntrance = true });
        _entityManager.AddComponentData(exit, new UndergroundEndpoint { Partner = entrance });
        _entityManager.AddComponent<PendingBuildingDemolition>(entrance);
        _entityManager.AddComponent<PendingBuildingDemolition>(exit);
        World previous = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        var cameraObject = CreateController(out var tools);
        try
        {
            tools.BeginDemolitionRange();
            Frame(tools, start, WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Held);
            Frame(tools, end, WorldPointerButtonStateEnum.Held);
            Assert.AreEqual(3, tools.RangeTargets.Count, "Both ends must still have world markers.");
            const System.Reflection.BindingFlags staticMethod = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            var groups = new Dictionary<string, int>();
            typeof(BuildingToolbarView).GetMethod("CountRangeExclusions", staticMethod)
                .Invoke(null, new object[] { tools.RangeTargets, groups });
            Assert.AreEqual(2, groups.Count);
            Assert.AreEqual(1, groups["철거 요청이 진행 중"]);
            Assert.AreEqual(1, groups["보호된 시설"]);
            Frame(tools, end, WorldPointerButtonStateEnum.Released);
            using var requests = _entityManager.CreateEntityQuery(typeof(DroneTaskRequest));
            Assert.AreEqual(0, requests.CalculateEntityCount());
        }
        finally
        {
            Invoke(tools, "OnDisable");
            UnityEngine.Object.DestroyImmediate(cameraObject);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    [Test]
    public void Controller_UsesVisibleSlotsAndSubmitsOneStrictBatchOnlyAfterAcceptedRelease()
    {
        World previousWorld = World.DefaultGameObjectInjectionWorld;
        var cameraObject = new UnityEngine.GameObject("construction test camera");
        cameraObject.SetActive(false);
        try
        {
            World.DefaultGameObjectInjectionWorld = _world;
            cameraObject.AddComponent<UnityEngine.Camera>().orthographic = true;
            cameraObject.AddComponent<CameraMovementController>();
            var input = cameraObject.AddComponent<WorldInputController>();
            var serialized = new UnityEditor.SerializedObject(input);
            serialized.FindProperty("_inputActions").objectReferenceValue =
                UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.InputSystem.InputActionAsset>("Assets/InputSystem_Actions.inputactions");
            serialized.ApplyModifiedPropertiesWithoutUndo();
            var tools = cameraObject.AddComponent<WorldConstructionController>();
            ActivateController(cameraObject, tools);
            tools.SelectBuilding(TestBuildingIds.Storage);
            Frame(tools, int2.zero, WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Held);
            Frame(tools, new int2(3, 0), WorldPointerButtonStateEnum.Held);
            using var requests = _entityManager.CreateEntityQuery(typeof(BuildingPlacementRequest));
            Assert.AreEqual(0, requests.CalculateEntityCount());
            Assert.AreEqual(4, tools.Preview.Count);
            Frame(tools, new int2(3, 0), WorldPointerButtonStateEnum.Held, default,
                new WorldConstructionInput(WorldConstructionCommandEnum.Rotate, false, 0));
            Assert.IsFalse(tools.CanRotate);
            Assert.AreEqual(DirectionEnum.Up, tools.Preview[0].Candidate.Direction);
            Frame(tools, new int2(3, 0), WorldPointerButtonStateEnum.Cancelled);
            Frame(tools, new int2(3, 0), WorldPointerButtonStateEnum.Released);
            Assert.AreEqual(0, requests.CalculateEntityCount());
            Frame(tools, int2.zero, WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Held);
            Frame(tools, new int2(3, 0), WorldPointerButtonStateEnum.Released);
            Assert.AreEqual(1, requests.CalculateEntityCount());
            Entity request = requests.GetSingletonEntity();
            Assert.AreEqual(PlacementFlags.StrictAllOrNothing, _entityManager.GetComponentData<BuildingPlacementRequest>(request).Flags);
            Assert.AreEqual(4, _entityManager.GetBuffer<PlacementRequestCandidateElement>(request).Length);
            tools.CancelTool();
            var catalog = BuildingToolWorld.ReadCatalog(_entityManager);
            Frame(tools, new int2(10, 10), WorldPointerButtonStateEnum.None, default,
                new WorldConstructionInput(default, false, 1));
            Assert.AreEqual(catalog[0].Config.BuildingId, tools.Preview[0].Candidate.BuildingId);
            tools.SelectBuilding(catalog[0].Config.BuildingId);
            Assert.AreEqual(BuildingToolModeEnum.None, tools.Mode);
            tools.SelectBuilding(TestBuildingIds.Belt);
            Frame(tools, new int2(10, 10), default, default,
                new WorldConstructionInput(WorldConstructionCommandEnum.Rotate, false, 0));
            Assert.IsTrue(tools.CanRotate);
            Assert.AreEqual(DirectionEnum.Right, tools.Preview[0].Candidate.Direction);
            tools.SelectBuilding(TestBuildingIds.Belt);
            Assert.AreEqual(BuildingToolModeEnum.None, tools.Mode);
            using (var configs = _entityManager.CreateEntityQuery(typeof(BuildingConfig)))
            {
                var buffer = _entityManager.GetBuffer<BuildingConfigElement>(configs.GetSingletonEntity());
                for (int i = 0; i < buffer.Length; i++)
                {
                    var config = buffer[i];
                    if (config.IsUnlocked || config.Placement.BootstrapOnly)
                    {
                        continue;
                    }
                    config.IsUnlocked = true;
                    buffer[i] = config;
                    var updated = BuildingToolWorld.ReadCatalog(_entityManager);
                    int slot = updated.FindIndex(entry => entry.Config.BuildingId == config.BuildingId) + 1;
                    Assert.Greater(slot, 0);
                    Frame(tools, new int2(30, 30), default, default, new WorldConstructionInput(default, false, slot));
                    Assert.AreEqual(config.BuildingId, tools.Preview[0].Candidate.BuildingId);
                    break;
                }
            }
            tools.CancelTool();
            Entity donor = Spawn(TestBuildingIds.Storage, new int2(20, 20));
            Entity receiver = Spawn(TestBuildingIds.Storage, new int2(22, 20));
            var filter = new StorageFilter(StorageFilterMode.Whitelist);
            filter.Mask.Set((int)ItemIndex.Copper, true);
            _entityManager.SetComponentData(donor, filter);
            var modifier = new WorldConstructionInput(default, true, 0);
            Frame(tools, new int2(20, 20), default, WorldPointerButtonStateEnum.Pressed, modifier);
            Frame(tools, new int2(22, 20), WorldPointerButtonStateEnum.Pressed, default, modifier);
            using var settingsOwners = _entityManager.CreateEntityQuery(typeof(WorldUiRequestOwner), typeof(ChangeStorageFilterRequest));
            Entity settingsRequest = settingsOwners.GetSingletonEntity();
            Assert.IsTrue(_entityManager.GetComponentData<StorageFilter>(receiver).IsItemAllowed(ItemIndex.Iron));
            Run<StorageFilterCommandSystem>();
            Simulation.Playback(_endCommand);
            Assert.IsFalse(_entityManager.GetComponentData<StorageFilter>(receiver).IsItemAllowed(ItemIndex.Iron));
            Assert.IsTrue(_entityManager.HasComponent<WorldUiBuildingCommandResult>(settingsRequest));
            Run<WorldUiRequestResultConsumptionSystem>();
            Assert.IsFalse(_entityManager.Exists(settingsRequest));
            Assert.AreEqual(1, requests.CalculateEntityCount());
            Invoke(tools, "OnDisable");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(cameraObject);
            World.DefaultGameObjectInjectionWorld = previousWorld;
        }
    }

    [Test]
    public void Controller_ReleaseThenPressInSameFrame_CompletesOldDragAndKeepsNewDrag()
    {
        World previous = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        var cameraObject = CreateController(out var tools);
        try
        {
            tools.SelectBuilding(TestBuildingIds.Storage);
            Frame(tools, int2.zero, WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Held);
            Frame(tools, new int2(2, 0), WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Released | WorldPointerButtonStateEnum.Held);
            using var query = _entityManager.CreateEntityQuery(typeof(BuildingPlacementRequest));
            Entity first = query.GetSingletonEntity();
            Assert.AreEqual(3, _entityManager.GetBuffer<PlacementRequestCandidateElement>(first).Length);
            Frame(tools, new int2(4, 0), WorldPointerButtonStateEnum.Held);
            Assert.AreEqual(1, query.CalculateEntityCount());
            Frame(tools, new int2(4, 0), WorldPointerButtonStateEnum.Released);
            using var requests = query.ToEntityArray(Allocator.Temp);
            Assert.AreEqual(2, requests.Length);
            foreach (Entity request in requests)
            {
                var candidates = _entityManager.GetBuffer<PlacementRequestCandidateElement>(request);
                Assert.AreEqual(3, candidates.Length);
                Assert.AreEqual(request == first ? int2.zero : new int2(2, 0), candidates[0].OriginPosition);
            }
        }
        finally
        {
            Invoke(tools, "OnDisable");
            UnityEngine.Object.DestroyImmediate(cameraObject);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    [Test]
    public void Controller_RotatedMixedBlueprintTurnsOnlyBeltAndUsesPressAnchor()
    {
        Entity originalStorage = Spawn(TestBuildingIds.Storage, new int2(20, 20), DirectionEnum.Left);
        Spawn(TestBuildingIds.Belt, new int2(21, 20), DirectionEnum.Right);
        World previous = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        var cameraObject = CreateController(out var tools);
        try
        {
            tools.BeginCopyRange();
            Frame(tools, new int2(20, 20), WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Held);
            Frame(tools, new int2(21, 20), WorldPointerButtonStateEnum.Released);
            Assert.AreEqual(BuildingToolModeEnum.Blueprint, tools.Mode);
            Assert.AreEqual(DirectionEnum.Up, tools.Preview[0].Candidate.Direction);
            Assert.AreEqual(DirectionEnum.Right, tools.Preview[1].Candidate.Direction);
            Frame(tools, new int2(50, 50), default, default,
                new WorldConstructionInput(WorldConstructionCommandEnum.Rotate, false, 0));
            Frame(tools, new int2(50, 50), WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Held);
            Frame(tools, new int2(55, 50), WorldPointerButtonStateEnum.Released);
            using var query = _entityManager.CreateEntityQuery(typeof(BuildingPlacementRequest));
            var candidates = _entityManager.GetBuffer<PlacementRequestCandidateElement>(query.GetSingletonEntity());
            Assert.AreEqual(2, candidates.Length);
            Assert.AreEqual(new int2(50, 50), candidates[0].OriginPosition);
            Assert.AreEqual(DirectionEnum.Up, candidates[0].Direction);
            Assert.AreEqual(new int2(50, 49), candidates[1].OriginPosition);
            Assert.AreEqual(DirectionEnum.Down, candidates[1].Direction);
            Assert.IsFalse(_entityManager.HasComponent<Direction>(originalStorage));
        }
        finally
        {
            Invoke(tools, "OnDisable");
            UnityEngine.Object.DestroyImmediate(cameraObject);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    [Test]
    public void InputResultOwner_WaitsForPublicationAndConsumesOnlyItsOwnResultAfterUiAndDefaultWorldChange()
    {
        Entity target = Spawn(TestBuildingIds.Storage, int2.zero);
        World previous = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        var cameraObject = CreateController(out var tools);
        Entity own;
        try
        {
            BuildingToolWorld.RequestTarget(_entityManager, target);
            using var owners = _entityManager.CreateEntityQuery(typeof(WorldUiRequestOwner));
            own = owners.GetSingletonEntity();
        }
        finally
        {
            Invoke(tools, "OnDisable");
            UnityEngine.Object.DestroyImmediate(cameraObject);
            World.DefaultGameObjectInjectionWorld = previous;
        }
        Entity other = DroneTaskRequestUtility.SubmitCreate(_entityManager,
            DroneLogisticsTaskKindEnum.BuildingDemolition, target, ItemIndex.None);
        Run<WorldUiRequestResultConsumptionSystem>();
        Assert.IsTrue(_entityManager.Exists(own));
        var end = _world.GetOrCreateSystemManaged<EndSimulationEntityCommandBufferSystem>();
        var ecb = end.CreateCommandBuffer();
        RecordRejectedResult(ecb, own);
        RecordRejectedResult(ecb, other);
        Run<WorldUiRequestResultConsumptionSystem>();
        Assert.IsTrue(_entityManager.Exists(own));
        Simulation.Playback(end);
        Assert.IsTrue(_entityManager.HasComponent<DroneTaskRequestResult>(own));
        Run<WorldUiRequestResultConsumptionSystem>();
        Assert.IsFalse(_entityManager.Exists(own));
        Assert.IsTrue(_entityManager.HasComponent<DroneTaskRequestResult>(other));
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, other, out _));
    }

    [Test]
    public void RejectedFootprintAtIntLimit_HidesPreviewWithoutSubmittingPlacement()
    {
        World previous = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        var cameraObject = CreateController(out var tools);
        var preview = cameraObject.AddComponent<BuildingToolPreview>();
        try
        {
            if (typeof(BuildingToolPreview).GetField("_material", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(preview) == null)
            {
                Invoke(preview, "OnEnable");
            }
            tools.SelectBuilding(TestBuildingIds.Crafter);
            int2 boundary = new int2(int.MaxValue, 0);
            Frame(tools, boundary, WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Held);
            Assert.AreEqual(1, tools.Preview.Count);
            Assert.AreEqual(PlacementValidationCode.InvalidFootprint, tools.Preview[0].Validation.Code);
            var outlines = (List<UnityEngine.LineRenderer>)typeof(BuildingToolPreview)
                .GetField("_outlines", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(preview);
            Assert.AreEqual(1, outlines.Count);
            Assert.IsFalse(outlines[0].enabled, "An unrepresentable end cell must not wrap into a visible line.");
            Frame(tools, boundary, WorldPointerButtonStateEnum.Released);
            using var requests = _entityManager.CreateEntityQuery(typeof(BuildingPlacementRequest));
            Assert.AreEqual(0, requests.CalculateEntityCount());
            Frame(tools, int2.zero, default);
            Assert.IsTrue(outlines[0].enabled, "A normal footprint must still be visible after rejection.");
        }
        finally
        {
            Invoke(preview, "OnDisable");
            Invoke(tools, "OnDisable");
            UnityEngine.Object.DestroyImmediate(cameraObject);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    private static void RecordRejectedResult(EntityCommandBuffer ecb, Entity request)
    {
        typeof(DroneTaskRequestUtility).GetMethod("RecordResult",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Invoke(null,
                new object[] { ecb, request, DroneTaskRequestOperationEnum.Create, DroneTaskRequestStatusEnum.Rejected, Entity.Null });
    }

    [TestCase(11000016)]
    [TestCase(11000017)]
    public void UndergroundToolUsesTwoClicksAndRejectsInvalidSecondEnd(int buildingId)
    {
        World previous = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        var camera = CreateController(out var tools);
        try
        {
            tools.SelectBuilding(buildingId);
            int2 start = new(6, 0);
            using var requests = _entityManager.CreateEntityQuery(typeof(BuildingPlacementRequest));
            Frame(tools, start, WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Released, default);
            Assert.IsTrue(requests.IsEmptyIgnoreFilter);
            Frame(tools, start + new int2(3,1), WorldPointerButtonStateEnum.Pressed, default);
            Assert.IsTrue(requests.IsEmptyIgnoreFilter);
            string published = null;
            tools.Changed += () => published = tools.Status;
            Frame(tools, start + new int2(5,0), WorldPointerButtonStateEnum.Pressed, default);
            Assert.AreEqual("건설 요청 접수", published);
            Frame(tools, start + new int2(5,0), WorldPointerButtonStateEnum.Released, default);
            Assert.AreEqual("건설 요청 접수", tools.Status);
            Assert.AreEqual(1, tools.Preview.Count);
            var rows = _entityManager.GetBuffer<PlacementRequestCandidateElement>(requests.GetSingletonEntity());
            Assert.AreEqual(2, rows.Length);
            Assert.AreEqual(buildingId, rows[0].BuildingId);
            Assert.AreEqual(start, rows[0].OriginPosition);
            Assert.IsTrue(rows[0].IsEntrance);
            Assert.AreEqual(2, rows[0].PartnerIndexPlusOne);
            Assert.AreEqual(1, rows[1].PartnerIndexPlusOne);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(camera);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    private static UnityEngine.GameObject CreateController(out WorldConstructionController tools)
    {
        var result = new UnityEngine.GameObject("construction gesture test camera");
        result.SetActive(false);
        result.AddComponent<UnityEngine.Camera>().orthographic = true;
        result.AddComponent<CameraMovementController>();
        var input = result.AddComponent<WorldInputController>();
        var serialized = new UnityEditor.SerializedObject(input);
        serialized.FindProperty("_inputActions").objectReferenceValue =
            UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.InputSystem.InputActionAsset>("Assets/InputSystem_Actions.inputactions");
        serialized.ApplyModifiedPropertiesWithoutUndo();
        tools = result.AddComponent<WorldConstructionController>();
        ActivateController(result, tools);
        return result;
    }

    [Test]
    public void PowerOverlay_PreviewsFootprintAndPoleConnectivity_AndReadsPublishedSelection()
    {
        Entities.SetBuildingFootprint(TestBuildingIds.Crafter, new int2(2, 3));
        Entity pole = Spawn(TestBuildingIds.PowerPole, int2.zero);
        Entity consumer = Spawn(TestBuildingIds.Crafter, new int2(0, 3));
        Run<BuildingSpatialSyncSystem>();
        using (var configs = _entityManager.CreateEntityQuery(typeof(BuildingConfig)))
        {
            var definitions = _entityManager.GetBuffer<BuildingConfigElement>(configs.GetSingletonEntity());
            BuildingConfigLookupUtility.SetBuildingUnlocked(ref definitions, TestBuildingIds.CoalGenerator, true);
        }
        World previous = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        var cameraObject = CreateController(out var tools);
        cameraObject.transform.position = new UnityEngine.Vector3(0, 0, -10);
        var overlay = cameraObject.AddComponent<WorldPowerOverlayView>();
        if (typeof(WorldPowerOverlayView).GetField("_mesh", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(overlay) == null)
        {
            Invoke(overlay, "OnEnable");
        }
        try
        {
            tools.SelectBuilding(TestBuildingIds.Crafter);
            Frame(tools, new int2(-7, -6), default);
            Assert.AreEqual("전력 공급 범위 밖", overlay.Status);
            Frame(tools, new int2(-6, -6), default);
            Assert.AreEqual("현재 전신주에 연결 가능", overlay.Status);

            tools.SelectBuilding(TestBuildingIds.CoalGenerator);
            Frame(tools, new int2(5, 2), default);
            Assert.AreEqual("현재 전신주에 연결 가능", overlay.Status);

            tools.SelectBuilding(TestBuildingIds.PowerPole);
            Frame(tools, new int2(8, 0), default);
            Assert.AreEqual("현재 전신주에 연결 가능", overlay.Status);
            Frame(tools, new int2(9, 0), default);
            StringAssert.Contains("새 전력망 예상", overlay.Status);

            tools.CancelTool();
            Assert.IsEmpty(overlay.Status);
            var selection = cameraObject.GetComponent<WorldSelectionController>();
            Assert.IsTrue(selection.SelectEntity(_world, consumer));
            Assert.AreEqual("전력망 미연결", overlay.Status);
            Entity grid = _entityManager.CreateEntity(typeof(PowerGrid));
            _entityManager.SetComponentData(pole, new PowerGridConnection { PowerPole = pole, Grid = grid });
            _entityManager.SetComponentData(consumer, new PowerGridConnection { PowerPole = pole, Grid = grid });
            _entityManager.SetComponentData(consumer, new PowerSupplyResult { SupplyRatio = 0.6f });
            overlay.Refresh();
            Assert.AreEqual("전력망 연결", overlay.Status);
            selection.Clear();
            Assert.IsEmpty(overlay.Status);
        }
        finally
        {
            Invoke(overlay, "OnDisable");
            Invoke(tools, "OnDisable");
            UnityEngine.Object.DestroyImmediate(cameraObject);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    [Test]
    public void DroneCoverageOverlay_PreviewsPublishedStationUnion_FootprintAndBatch()
    {
        Entities.SetBuildingFootprint(TestBuildingIds.Crafter, new int2(2, 3));
        using (var configs = _entityManager.CreateEntityQuery(typeof(BuildingConfig)))
        {
            var definitions = _entityManager.GetBuffer<BuildingConfigElement>(configs.GetSingletonEntity());
            BuildingConfigLookupUtility.SetBuildingUnlocked(ref definitions, TestBuildingIds.DroneStation, true);
        }
        Spawn(TestBuildingIds.MainFacility, int2.zero);
        Entity station = Spawn(TestBuildingIds.DroneStation, new int2(25, 14));
        Run<BuildingSpatialSyncSystem>();
        PublishDroneStationCoverage();

        World previous = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        var cameraObject = CreateController(out var tools);
        cameraObject.transform.position = new UnityEngine.Vector3(0, 0, -10);
        var overlay = cameraObject.AddComponent<WorldDroneCoverageView>();
        if (typeof(WorldDroneCoverageView).GetField("_mesh", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(overlay) == null)
        {
            Invoke(overlay, "OnEnable");
        }
        try
        {
            tools.SelectBuilding(TestBuildingIds.DroneStation);
            Frame(tools, new int2(59, 14), default);
            Assert.AreEqual("드론 활동 범위 35×35칸 / 기존 드론망과 연결 예상", overlay.Status);
            Frame(tools, new int2(60, 14), default);
            Assert.AreEqual("드론 활동 범위 35×35칸 / 독립 드론망 예상", overlay.Status);

            tools.SelectBuilding(TestBuildingIds.Crafter);
            Frame(tools, new int2(22, -12), default);
            Assert.AreEqual("드론 범위 밖", overlay.Status, "연결망 외곽의 빈 구역은 활동 범위가 아니다.");
            Frame(tools, new int2(-18, -17), default);
            Assert.AreEqual("드론 범위 밖", overlay.Status);
            Frame(tools, new int2(-17, -17), default);
            Assert.AreEqual("드론 범위 안", overlay.Status, "한 모서리 셀이 겹치면 범위 안이다.");

            foreach (int id in new[] { 11000016, 11000017 })
            {
                tools.SelectBuilding(id);
                Frame(tools, new int2(43, 25), default);
                Assert.AreEqual("드론 범위 안", overlay.Status);
                Frame(tools, new int2(45, 25), default);
                Assert.AreEqual("드론 범위 밖", overlay.Status);
                Frame(tools, new int2(45, 25), WorldPointerButtonStateEnum.Pressed);
                Assert.AreEqual("드론 범위 밖", overlay.Status);
                Frame(tools, new int2(42, 25), default);
                Assert.AreEqual("드론 범위 안 1/2", overlay.Status);
            }

            tools.SelectBuilding(TestBuildingIds.Storage);
            Frame(tools, new int2(43, 25), WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Held);
            Frame(tools, new int2(45, 25), WorldPointerButtonStateEnum.Held);
            Assert.AreEqual("드론 범위 안 1/3", overlay.Status);
            _entityManager.AddComponent<Disabled>(station);
            PublishDroneStationCoverage();
            overlay.Refresh();
            Assert.AreEqual("드론 범위 안 0/3", overlay.Status);

            tools.CancelTool();
            Assert.IsEmpty(overlay.Status);
        }
        finally
        {
            Invoke(overlay, "OnDisable");
            Invoke(tools, "OnDisable");
            UnityEngine.Object.DestroyImmediate(cameraObject);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    private void PublishDroneStationCoverage()
    {
        var endSimulation = _world.GetOrCreateSystemManaged<EndSimulationEntityCommandBufferSystem>();
        Run<DroneStationNetworkDecisionSystem>();
        Run<DroneStationNetworkApplySystem>();
        Simulation.Playback(endSimulation);
        Run<DroneStationSpatialSyncSystem>();
    }

    private static void ActivateController(UnityEngine.GameObject gameObject, WorldConstructionController tools)
    {
        gameObject.SetActive(true);
        if (typeof(WorldConstructionController).GetField("_input", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(tools) == null)
        {
            Invoke(tools, "OnEnable");
        }
    }

    private static void Frame(WorldConstructionController controller, int2 position,
        WorldPointerButtonStateEnum primary, WorldPointerButtonStateEnum secondary = default,
        WorldConstructionInput construction = default)
    {
        Invoke(controller, "OnFrame", new WorldInputFrame(1, true, UnityEngine.Vector2.zero,
            new UnityEngine.Vector3(position.x, position.y, 0), position, primary, secondary, construction));
    }

    private static void Invoke(object target, string method, params object[] args)
    {
        target.GetType().GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Invoke(target, args);
    }

    private PlacementRequestCandidateElement Candidate(int buildingId, int2 position)
    {
        using var query = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(
            _entityManager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity()), buildingId, out var config));
        return new PlacementRequestCandidateElement(buildingId, config.Footprint, position);
    }

    private void Submit(PlacementFlags flags, params PlacementRequestCandidateElement[] candidates)
    {
        BuildingPlacementRequestUtility.Submit(_entityManager, new BuildingPlacementRequest(flags), candidates);
    }

    private void Place()
    {
        Run<BuildingPlacementCommandSystem>();
        Simulation.Playback(_endCommand);
    }

    private void Run<T>() where T : unmanaged, ISystem => Simulation.UpdateAndComplete(_world.GetOrCreateSystem<T>());

    private NativeArray<Entity> Sites()
    {
        using var query = _entityManager.CreateEntityQuery(typeof(ConstructionSite));
        return query.ToEntityArray(Allocator.Temp);
    }

    private Entity Spawn(int type, int2 position, DirectionEnum direction = DirectionEnum.Up)
    {
        BuildingPlacementRequestUtility.SubmitSpawn(_entityManager, new SpawnBuildingRequest(type, position, direction));
        Run<BuildingLifecycleApplySystem>();
        Simulation.Playback(_endBuilding);
        return At(position);
    }

    private Entity At(int2 position)
    {
        using var query = _entityManager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<GridPosition>() },
            Any = new[] { ComponentType.ReadOnly<BuildingIdentity>(), ComponentType.ReadOnly<ConstructionSite>() }
        });
        using var entities = query.ToEntityArray(Allocator.Temp);
        foreach (Entity entity in entities)
        {
            if (_entityManager.GetComponentData<GridPosition>(entity).Value.Equals(position))
            {
                return entity;
            }
        }
        Assert.Fail("Expected building at " + position);
        return Entity.Null;
    }
}
