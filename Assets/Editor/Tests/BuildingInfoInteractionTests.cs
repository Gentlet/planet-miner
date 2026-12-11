using System.Reflection;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;
using UnityEngine.UIElements;

public class BuildingInfoInteractionTests : EcsWorldTestFixture
{
    private World _previous;
    private GameObject _object;
    private WorldSelectionController _selection;

    public override void SetUp()
    {
        base.SetUp();
        _previous = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        _object = new GameObject("selection test");
        _selection = _object.AddComponent<WorldSelectionController>();
    }

    public override void TearDown()
    {
        try
        {
            // EditMode에서 직접 시작한 입력 수명을 테스트 성공 여부와 관계없이 닫는다.
            if (_object.TryGetComponent<WorldInputController>(out var input))
            {
                Invoke(input, "OnDisable");
            }
        }
        finally
        {
            Object.DestroyImmediate(_object);
            World.DefaultGameObjectInjectionWorld = _previous;
            base.TearDown();
        }
    }

    [Test]
    public void Selection_PrefersActiveDroneThenSiteAndIncludesMainFacility()
    {
        Entity main = Building(TestBuildingIds.MainFacility);
        Entity site = Building(0);
        _entityManager.AddComponentData(site, new ConstructionSite(targetBuildingId: TestBuildingIds.Storage));
        Entity worker = _entityManager.CreateEntity(typeof(DroneWorker), typeof(LocalTransform));
        _entityManager.SetComponentData(worker, LocalTransform.Identity);
        _selection.SelectAt(Vector3.zero, int2.zero);
        Assert.AreEqual(worker, _selection.Selected);
        _entityManager.DestroyEntity(worker);
        _selection.SelectAt(Vector3.zero, int2.zero);
        Assert.AreEqual(site, _selection.Selected);
        _entityManager.DestroyEntity(site);
        _selection.SelectAt(Vector3.zero, int2.zero);
        Assert.AreEqual(main, _selection.Selected);
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void CompletedSite_TransfersSelectionOnlyToMatchingBuildingIdAndPlacement(bool sameStamp, bool sameBuildingId)
    {
        Entity site = Building(0);
        _entityManager.AddComponentData(site, new ConstructionSite(targetBuildingId: TestBuildingIds.Storage));
        _selection.SelectAt(Vector3.zero, int2.zero);
        _entityManager.DestroyEntity(site);
        Entity completed = Building(TestBuildingIds.Storage);
        if (!sameBuildingId)
        {
            TestEntityFactory.SetBuildingIdentity(_entityManager, completed, TestBuildingIds.AlternateStorage);
        }
        if (!sameStamp) _entityManager.SetComponentData(completed, new PlacementStamp(2, 0));
        Invoke(_selection, "LateUpdate");
        Assert.AreEqual(sameStamp && sameBuildingId ? completed : Entity.Null, _selection.Selected);
    }

    [TestCase(true, "Warehouse")]
    [TestCase(false, "건물")]
    public void InformationTitle_LooksUpTheExactBuildingId(bool knownBuildingId, string expectedTitle)
    {
        Entity target = Building(TestBuildingIds.Storage);
        if (!knownBuildingId)
        {
            TestEntityFactory.SetBuildingIdentity(_entityManager, target, TestBuildingIds.AlternateStorage);
        }
        Entity config = _entityManager.CreateEntity(typeof(BuildingConfig));
        _entityManager.AddBuffer<BuildingConfigElement>(config).Add(TestEntityFactory.BuildingDefinition(TestBuildingIds.Storage, "Warehouse", 0f, 1, true, footprint: new int2(1)));

        var controller = _object.AddComponent<BuildingInfoController>();
        if (typeof(BuildingInfoController).GetField("_selection", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller) == null)
            Invoke(controller, "OnEnable");
        _selection.SelectAt(Vector3.zero, int2.zero);

        Assert.AreEqual(expectedTitle, controller.Title);
    }

    [Test]
    public void OwnedResults_DeliverOnceToMatchingSessionAndIgnoreOldWorldOrDisabledUi()
    {
        Entity target = Building(TestBuildingIds.Storage);
        _entityManager.AddComponentData(target, new Storage(1));
        InventoryTestUtility.Initialize(_entityManager, target);
        var controller = _object.AddComponent<BuildingInfoController>();
        if (typeof(BuildingInfoController).GetField("_selection", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller) == null)
            Invoke(controller, "OnEnable");
        _selection.SelectAt(Vector3.zero, int2.zero);
        controller.RequestTransport(DroneLogisticsTaskKindEnum.StorageImport, DroneTransportAreaEnum.GeneralStorage, ItemTypeEnum.Iron, 1);
        Entity request;
        using (var query = _entityManager.CreateEntityQuery(typeof(WorldUiRequestOwner))) request = query.GetSingletonEntity();
        var end = _world.GetOrCreateSystemManaged<EndSimulationEntityCommandBufferSystem>();
        RecordRejected(end.CreateCommandBuffer(), request);
        end.Update();
        var consumer = _world.GetOrCreateSystem<WorldUiRequestResultConsumptionSystem>();
        Simulation.UpdateAndComplete(consumer);
        Assert.IsFalse(_entityManager.Exists(request));
        Assert.AreEqual("작업 요청을 처리할 수 없습니다.", controller.Feedback);
        controller.RequestTransport(DroneLogisticsTaskKindEnum.StorageImport, DroneTransportAreaEnum.GeneralStorage, ItemTypeEnum.Iron, 1);
        using (var query = _entityManager.CreateEntityQuery(typeof(WorldUiRequestOwner))) request = query.GetSingletonEntity();
        controller.enabled = false;
        if ((ulong)typeof(BuildingInfoController).GetField("_feedbackToken", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller) != 0)
            Invoke(controller, "OnDisable");
        controller.enabled = true;
        if ((ulong)typeof(BuildingInfoController).GetField("_feedbackToken", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller) == 0)
            Invoke(controller, "OnEnable");
        RecordRejected(end.CreateCommandBuffer(), request);
        end.Update();
        Simulation.UpdateAndComplete(consumer);
        Assert.IsFalse(_entityManager.Exists(request));
        Assert.IsEmpty(controller.Feedback);
    }

    [Test]
    public void InformationView_RestrictsAreasAndDisablesProductImportWithoutLosingSelection()
    {
        Entity crafter = Building(TestBuildingIds.Crafter);
        _entityManager.AddComponentData(crafter, new Storage(1));
        _entityManager.AddComponentData(crafter, new StorageFilter());
        _entityManager.AddComponentData(crafter, new CrafterState());
        InventoryTestUtility.Initialize(_entityManager, crafter);
        _entityManager.AddBuffer<BuildingInputSlotElement>(crafter);
        _entityManager.AddBuffer<ProductSlotElement>(crafter);
        SetItemStackLimits(2);
        var input = PrepareInput();
        var controller = _object.AddComponent<BuildingInfoController>();
        var view = _object.AddComponent<BuildingInfoView>();
        var hudSettings = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.UIElements.PanelSettings>(
            "Assets/UI Toolkit/V2HudPanelSettings.asset");
        Assert.IsNotNull(hudSettings);
        var serializedView = new UnityEditor.SerializedObject(view);
        serializedView.FindProperty("_panelSettings").objectReferenceValue = hudSettings;
        serializedView.ApplyModifiedPropertiesWithoutUndo();
        _object.SetActive(true);
        if (!input.IsReady) Invoke(input, "OnEnable");
        if (typeof(BuildingInfoController).GetField("_selection", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller) == null)
            Invoke(controller, "OnEnable");
        _selection.SelectAt(Vector3.zero, int2.zero);
        if (typeof(BuildingInfoView).GetField("_panel", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view) == null)
            Invoke(view, "OnEnable");
        var area = (UnityEngine.UIElements.DropdownField)typeof(BuildingInfoView).GetField("_area", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
        CollectionAssert.AreEqual(new[] { "투입 재고", "생산품 보관" }, area.choices);
        area.index = 1;
        var panel = (UnityEngine.UIElements.VisualElement)typeof(BuildingInfoView).GetField("_panel", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
        Assert.IsFalse(UnityEngine.UIElements.UQueryExtensions.Q<UnityEngine.UIElements.Button>(panel, "import-items").enabledSelf);
        Assert.AreEqual(crafter, _selection.Selected);
        _selection.Clear();
        Assert.IsTrue(panel.ClassListContains("pm-hidden"));
        Invoke(view, "OnDisable");
        Invoke(controller, "OnDisable");
    }

    [TestCase(false, "입고 필터를 적용했습니다.")]
    [TestCase(true, "입고 필터를 적용할 수 없습니다.")]
    public void InformationSettings_ReportsOnlyThePublishedCommandResult(bool demolitionBeforeCommand, string expectedFeedback)
    {
        Entity storage = Building(TestBuildingIds.Storage);
        _entityManager.AddComponent<EditableStorageFilter>(storage);
        _entityManager.AddComponentData(storage, new StorageFilter(StorageFilterMode.AllowAll));
        SetItemStackLimits(2);
        var controller = _object.AddComponent<BuildingInfoController>();
        if (typeof(BuildingInfoController).GetField("_selection", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller) == null)
        {
            Invoke(controller, "OnEnable");
        }
        _selection.SelectEntity(_world, storage);

        controller.SubmitSettings(new PlannedBuildingSettings
        {
            HasStorageFilter = true,
            Filter = new StorageFilter(StorageFilterMode.Whitelist)
        });

        Assert.AreEqual("입고 필터 변경 요청 처리 대기", controller.Feedback);
        Assert.AreEqual(StorageFilterMode.AllowAll, controller.Filter.Mode);
        if (demolitionBeforeCommand)
        {
            _entityManager.AddComponent<PendingBuildingDemolition>(storage);
        }
        var consumer = _world.GetOrCreateSystem<WorldUiRequestResultConsumptionSystem>();
        var endCommand = _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<StorageFilterCommandSystem>());
        Simulation.UpdateAndComplete(consumer);
        Assert.AreEqual("입고 필터 변경 요청 처리 대기", controller.Feedback);

        endCommand.Update();
        Simulation.UpdateAndComplete(consumer);
        Assert.AreEqual(expectedFeedback, controller.Feedback);
        Assert.AreEqual(demolitionBeforeCommand ? StorageFilterMode.AllowAll : StorageFilterMode.Whitelist, controller.Filter.Mode);
    }

    [Test]
    public void Router_ConsumesToolClicksAndCancelsGestureBeforeReconnection()
    {
        Entity main = Building(TestBuildingIds.MainFacility);
        var input = PrepareInput();
        var tools = _object.AddComponent<WorldConstructionController>();
        var router = _object.AddComponent<WorldInteractionController>();
        _object.SetActive(true);
        if (!input.IsReady) Invoke(input, "OnEnable");
        if (typeof(WorldConstructionController).GetField("_input", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tools) == null)
            Invoke(tools, "OnEnable");
        if (typeof(WorldInteractionController).GetField("_input", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(router) == null)
            Invoke(router, "OnEnable");
        Route(router, WorldPointerButtonStateEnum.Pressed);
        Assert.AreEqual(main, _selection.Selected);
        _selection.Clear();
        typeof(WorldConstructionController).GetProperty("Mode").SetValue(tools, BuildingToolModeEnum.Building);
        Route(router, WorldPointerButtonStateEnum.Pressed);
        Assert.AreEqual(Entity.Null, _selection.Selected);
        typeof(WorldConstructionController).GetField("_dragging", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tools, true);
        Invoke(router, "OnDisable");
        Assert.IsFalse((bool)typeof(WorldConstructionController).GetField("_dragging", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tools));
        tools.CancelTool();
        var held = new WorldInputFrame(1, true, default, default, int2.zero, WorldPointerButtonStateEnum.Held, default);
        typeof(WorldInputController).GetProperty("CurrentFrame").SetValue(input, held);
        Invoke(router, "OnEnable");
        Route(router, WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Held);
        Assert.AreEqual(Entity.Null, _selection.Selected);
        Route(router, WorldPointerButtonStateEnum.Released);
        Route(router, WorldPointerButtonStateEnum.Pressed);
        Assert.AreEqual(main, _selection.Selected);
        Invoke(router, "OnDisable");
        Invoke(tools, "OnDisable");
    }

    private WorldInputController PrepareInput()
    {
        _object.SetActive(false);
        _object.AddComponent<Camera>().orthographic = true;
        _object.AddComponent<CameraMovementController>();
        var input = _object.AddComponent<WorldInputController>();
        var serialized = new UnityEditor.SerializedObject(input);
        serialized.FindProperty("_inputActions").objectReferenceValue =
            UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.InputSystem.InputActionAsset>("Assets/InputSystem_Actions.inputactions");
        serialized.ApplyModifiedPropertiesWithoutUndo();
        return input;
    }

    private static void Route(WorldInteractionController router, WorldPointerButtonStateEnum primary)
    {
        typeof(WorldInteractionController).GetMethod("OnFrame", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(router, new object[] { new WorldInputFrame(1, true, default, Vector3.zero, int2.zero, primary, default) });
    }

    private Entity Building(int type)
    {
        Entity entity = _entityManager.CreateEntity(typeof(BuildingIdentity), typeof(GridPosition), typeof(BuildingFootprint), typeof(Direction), typeof(PlacementStamp));
        TestEntityFactory.SetBuildingIdentity(_entityManager, entity, type);
        _entityManager.SetComponentData(entity, new BuildingFootprint(new int2(1)));
        _entityManager.SetComponentData(entity, new PlacementStamp(1, 0));
        return entity;
    }

    private static void Invoke(object target, string method)
    {
        target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, null);
    }

    private static void RecordRejected(EntityCommandBuffer ecb, Entity request)
    {
        typeof(DroneTaskRequestUtility).GetMethod("RecordResult", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, new object[] { ecb, request, DroneTaskRequestOperationEnum.Create, DroneTaskRequestStatusEnum.Rejected, Entity.Null });
    }

    [Test]
    public void SelectionChange_DiscardsLateFeedbackWithinTheSameToken()
    {
        Entity first = Building(TestBuildingIds.Storage);
        _entityManager.AddComponentData(first, new Storage(1));
        InventoryTestUtility.Initialize(_entityManager, first);
        Entity second = Building(TestBuildingIds.Storage);
        _entityManager.AddComponentData(second, new Storage(1));
        InventoryTestUtility.Initialize(_entityManager, second);
        var controller = _object.AddComponent<BuildingInfoController>();
        if (typeof(BuildingInfoController).GetField("_selection", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller) == null)
        {
            Invoke(controller, "OnEnable");
        }
        Assert.IsTrue(_selection.SelectEntity(_world, first));
        controller.RequestTransport(DroneLogisticsTaskKindEnum.StorageImport, DroneTransportAreaEnum.GeneralStorage, ItemTypeEnum.Iron, 1);
        Entity request;
        using (var query = _entityManager.CreateEntityQuery(typeof(WorldUiRequestOwner)))
        {
            request = query.GetSingletonEntity();
        }
        ulong token = _entityManager.GetComponentData<WorldUiRequestOwner>(request).FeedbackToken;
        Assert.IsTrue(_selection.SelectEntity(_world, second));
        Assert.AreEqual(token, (ulong)typeof(BuildingInfoController).GetField("_feedbackToken", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller));
        var end = _world.GetOrCreateSystemManaged<EndSimulationEntityCommandBufferSystem>();
        RecordRejected(end.CreateCommandBuffer(), request);
        end.Update();
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<WorldUiRequestResultConsumptionSystem>());
        Assert.IsFalse(_entityManager.Exists(request));
        Assert.AreEqual(second, _selection.Selected);
        Assert.IsEmpty(controller.Feedback);
    }

    [Test]
    public void WorldReplacement_DiscardsOldResultBeforeSelectionRefresh()
    {
        Entity target = Building(TestBuildingIds.Storage);
        _entityManager.AddComponentData(target, new Storage(1));
        InventoryTestUtility.Initialize(_entityManager, target);
        var controller = _object.AddComponent<BuildingInfoController>();
        if (typeof(BuildingInfoController).GetField("_selection", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller) == null)
        {
            Invoke(controller, "OnEnable");
        }
        Assert.IsTrue(_selection.SelectEntity(_world, target));
        controller.RequestTransport(DroneLogisticsTaskKindEnum.StorageImport, DroneTransportAreaEnum.GeneralStorage, ItemTypeEnum.Iron, 1);
        Entity request;
        using (var query = _entityManager.CreateEntityQuery(typeof(WorldUiRequestOwner)))
        {
            request = query.GetSingletonEntity();
        }
        var end = _world.GetOrCreateSystemManaged<EndSimulationEntityCommandBufferSystem>();
        RecordRejected(end.CreateCommandBuffer(), request);
        end.Update();
        string before = controller.Feedback;
        int changed = 0;
        controller.Changed += () => changed++;
        using var replacement = new World("replacement before selection refresh");
        World.DefaultGameObjectInjectionWorld = replacement;
        try
        {
            Simulation.UpdateAndComplete(_world.GetOrCreateSystem<WorldUiRequestResultConsumptionSystem>());
            Assert.IsFalse(_entityManager.Exists(request));
            Assert.AreEqual(before, controller.Feedback);
            Assert.AreEqual(0, changed);
        }
        finally
        {
            World.DefaultGameObjectInjectionWorld = _world;
        }
    }

    [Test]
    public void FeedbackRelay_UsesFullIdentityAndConsumesBeforeReentrantDelivery()
    {
        int delivered = 0;
        Assert.AreEqual(0ul, WorldUiRequestFeedbackRelay.Register(null, _ => delivered++));
        var disposed = new World("disposed feedback registration");
        disposed.Dispose();
        Assert.AreEqual(0ul, WorldUiRequestFeedbackRelay.Register(disposed, _ => delivered++));
        ulong token = 0;
        token = WorldUiRequestFeedbackRelay.Register(_world, feedback =>
        {
            delivered++;
            if (delivered == 1)
            {
                WorldUiRequestFeedbackRelay.Deliver(_entityManager, token, feedback);
            }
        });
        try
        {
            Entity request = _entityManager.CreateEntity();
            WorldUiRequestFeedbackRelay.Track(_entityManager, token, request);
            var wrongVersion = new Entity { Index = request.Index, Version = request.Version + 1 };
            WorldUiRequestFeedbackRelay.Deliver(_entityManager, token, new WorldUiRequestFeedback(wrongVersion, "wrong version"));
            using (var other = new World("unrelated UI feedback World"))
            {
                WorldUiRequestFeedbackRelay.Deliver(other.EntityManager, token, new WorldUiRequestFeedback(request, "wrong World"));
            }
            WorldUiRequestFeedbackRelay.Deliver(_entityManager, 0, new WorldUiRequestFeedback(request, "no token"));
            Assert.AreEqual(0, delivered);

            // Presentation이 먼저 Entity를 소비한 실제 전달 순서를 재현한다.
            _entityManager.DestroyEntity(request);
            var result = new WorldUiRequestFeedback(request, "completed");
            WorldUiRequestFeedbackRelay.Deliver(_entityManager, token, result);
            WorldUiRequestFeedbackRelay.Deliver(_entityManager, token, result);
            Assert.AreEqual(1, delivered);
        }
        finally
        {
            WorldUiRequestFeedbackRelay.Unregister(token);
        }
    }
    [Test]
    public void SelectedCrafterSettingsAvailabilityFollowsPublishedDemolitionState()
    {
        var target = Building(TestBuildingIds.Crafter);
        const int recipeId = 13000006;
        const int steamId = 16000002;
        const int waterId = 16000001;
        _entityManager.AddComponentData(target, new CrafterState(selectedRecipeId: recipeId));
        Entity fluids = _entityManager.CreateEntity(typeof(FluidConfig));
        _entityManager.AddBuffer<FluidDefinitionElement>(fluids).Add(new FluidDefinitionElement
        {
            FluidId = steamId, DisplayName = "증기", MaxStack = 100, Phase = FluidPhase.Gas
        });
        _entityManager.GetBuffer<FluidDefinitionElement>(fluids).Add(new FluidDefinitionElement
        {
            FluidId = waterId, DisplayName = "물", MaxStack = 100, Phase = FluidPhase.Liquid
        });
        Entity recipes = _entityManager.CreateEntity(typeof(RecipeRegistry));
        _entityManager.AddBuffer<RecipeOutputElement>(recipes);
        _entityManager.AddBuffer<RecipeIngredientElement>(recipes);
        var recipe = new RecipeConfigElement { Id = recipeId, BuildingId = TestBuildingIds.Crafter, IsUnlocked = true, CraftTime = 1 };
        recipe.FluidOutputs.Add(new FluidRecipeAmount { FluidId = steamId, Amount = 2 });
        recipe.FluidIngredients.Add(new FluidRecipeAmount { FluidId = waterId, Amount = 1.5 });
        _entityManager.AddBuffer<RecipeConfigElement>(recipes).Add(recipe);
        var other = recipe;
        other.Id++;
        other.BuildingId = 11000999;
        _entityManager.GetBuffer<RecipeConfigElement>(recipes).Add(other);
        var controller = _object.AddComponent<BuildingInfoController>();
        if (typeof(BuildingInfoController).GetField("_selection", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller) == null)
            Invoke(controller, "OnEnable");
        _selection.SelectAt(Vector3.zero, int2.zero);
        Assert.IsTrue(controller.CanEditRecipe);
        var settingsView = new BuildingInfoSettingsView(controller, new BuildingInfoItemCatalog());
        settingsView.Render();
        StringAssert.EndsWith("증기", settingsView.Root.Q<Button>("open-recipe").text);
        Invoke(settingsView, "ToggleRecipe");
        Assert.IsNull(settingsView.Root.Q<Button>("recipe-" + other.Id));
        var steam = Resources.Load<Texture2D>("Sprites/Fluid/Steam");
        var water = Resources.Load<Texture2D>("Sprites/Fluid/Water");
        Assert.IsNotNull(steam);
        Assert.IsNotNull(water);
        Assert.AreSame(steam, settingsView.Root.Q<Button>("recipe-" + recipeId).Q<Image>().image);
        Assert.AreSame(water, settingsView.Root.Q<Button>("recipe-ingredients-0").Q<Image>().image);
        Assert.AreSame(steam, settingsView.Root.Q<Button>("recipe-outputs-0").Q<Image>().image);
        var unpictured = new BuildingInfoItemTile(new BuildingInfoItemCatalog());
        unpictured.ShowFluid(16000999, "냉각수");
        Assert.IsNull(unpictured.Q<Image>().image);
        Assert.AreEqual("냉각수", unpictured.text);
        _entityManager.AddComponent<PendingBuildingDemolition>(target);
        controller.Refresh();
        Assert.IsFalse(controller.CanEditRecipe);
        controller.SubmitSettings(new PlannedBuildingSettings { HasRecipe = true, RecipeId = 0 });
        using var requests = _entityManager.CreateEntityQuery(typeof(ChangeCrafterRecipeRequest));
        Assert.IsTrue(requests.IsEmptyIgnoreFilter);
        _entityManager.RemoveComponent<PendingBuildingDemolition>(target);
        controller.Refresh();
        Assert.IsTrue(controller.CanEditRecipe);
    }

    [Test]
    public void PendingPipeFluidCanBeCopiedThroughBlueprint()
    {
        const int pipeId = 11000012;
        Entity config = _entityManager.CreateEntity(typeof(BuildingConfig));
        _entityManager.AddBuffer<BuildingConfigElement>(config).Add(new BuildingConfigElement
        {
            BuildingId = pipeId, Footprint = new int2(1), IsUnlocked = true,
            Fluid = new BuildingFluidConfig { Role = FluidBuildingRole.Pipe }
        });
        Entity pipe = Building(pipeId);
        _entityManager.AddComponentData(pipe, new FluidPipeState { PendingFluidId = 16000002 });
        var input = PrepareInput();
        var tools = _object.AddComponent<WorldConstructionController>();
        _object.SetActive(true);
        if (!input.IsReady) Invoke(input, "OnEnable");

        var settings = new WorldConstructionInput(WorldConstructionCommandEnum.None, settingsModifier: true, selectedSlot: 0);
        tools.HandleFrame(new WorldInputFrame(1, true, default, default, int2.zero,
            WorldPointerButtonStateEnum.None, WorldPointerButtonStateEnum.Pressed, settings));
        StringAssert.Contains("범위 복사", tools.Status);

        var blueprint = BuildingToolWorld.Copy(_entityManager, int2.zero, int2.zero);
        Assert.AreEqual(1, blueprint.Count);
        Assert.AreEqual(16000002, blueprint[0].Candidate.Settings.InitialPipeFluidId);
    }

}
