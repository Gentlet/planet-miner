using System.Collections.Generic;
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
        PrepareTransportStorage(target);
        var controller = _object.AddComponent<BuildingInfoController>();
        if (typeof(BuildingInfoController).GetField("_selection", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller) == null)
            Invoke(controller, "OnEnable");
        _selection.SelectAt(Vector3.zero, int2.zero);
        controller.RequestTransport(DroneLogisticsTaskKindEnum.StorageImport, DroneTransportAreaEnum.GeneralStorage, ItemIndex.Iron, 1);
        Entity request;
        using (var query = _entityManager.CreateEntityQuery(typeof(WorldUiRequestOwner))) request = query.GetSingletonEntity();
        var end = _world.GetOrCreateSystemManaged<EndSimulationEntityCommandBufferSystem>();
        RecordRejected(end.CreateCommandBuffer(), request);
        end.Update();
        var consumer = _world.GetOrCreateSystem<WorldUiRequestResultConsumptionSystem>();
        Simulation.UpdateAndComplete(consumer);
        Assert.IsFalse(_entityManager.Exists(request));
        Assert.AreEqual("작업 요청을 처리할 수 없습니다.", controller.Feedback);
        controller.RequestTransport(DroneLogisticsTaskKindEnum.StorageImport, DroneTransportAreaEnum.GeneralStorage, ItemIndex.Iron, 1);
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

    [TestCase(true, false, "반입")]
    [TestCase(false, true, "반출")]
    [TestCase(false, false, null)]
    public void InformationViewOffersOnlyAllowedTransportDirections(bool input, bool output, string expected)
    {
        Entity storage = Entities.CreateStorage(int2.zero, new int2(1, 1));
        if (!input) _entityManager.AddComponent<DroneInputDisabled>(storage);
        if (!output) _entityManager.AddComponent<DroneOutputDisabled>(storage);
        var (controller, _, panel) = PrepareDetailView(storage);
        Assert.AreEqual(input, controller.CanImportItems);
        Assert.AreEqual(output, controller.CanExportItems);
        var direction = panel.Q<DropdownField>("transport-direction");
        Assert.AreEqual(expected == null ? 0 : 1, direction.choices.Count);
        if (expected != null) Assert.AreEqual(expected, direction.value);
        Assert.AreEqual(expected == null, panel.Q<Button>("selection-tab-transport").ClassListContains("pm-hidden"));
    }

    [TestCase(false, "불가")]
    [TestCase(true, "허용")]
    public void FuelSlotRestrictionDoesNotHideGeneralOutput(bool generalStorage, string output)
    {
        var owner = _entityManager.CreateEntity(typeof(BuildingConfig), typeof(BuildingConfigElement));
        var config = new BuildingConfigElement { BuildingId = TestBuildingIds.CoalGenerator };
        config.Power.Generation.IsPresent = true;
        config.Power.Generation.FuelStorage.IsPresent = true;
        config.Power.Generation.FuelStorage.BeltOutput = false;
        config.ItemStorage.IsPresent = generalStorage;
        _entityManager.GetBuffer<BuildingConfigElement>(owner).Add(config);
        var (controller, _, _) = PrepareDetailView(Building(config.BuildingId));
        var section = controller.Sections.Find(row => row.Name == "item-io");
        StringAssert.Contains($"벨트  입고 허용 / 출고 {output}", section.Text);
        StringAssert.Contains("연료 칸은 벨트로 출고할 수 없습니다", section.Text);
    }

    [Test]
    public void MinerShowsAllowedMineralsSeparatelyFromItsCurrentSelection()
    {
        EnsureItemConfig();
        var miner = Building(TestBuildingIds.Miner);
        _entityManager.AddComponentData(miner, new MinerState(1f));
        var filter = new MiningResourceFilter();
        filter.Items.Set(ItemIndex.Iron_Ore.Value, true);
        filter.Items.Set(ItemIndex.Coal.Value, true);
        _entityManager.AddComponentData(miner, filter);
        var ore = Entities.CreateResourceNode(int2.zero, ItemIndex.Coal, 25);
        _entityManager.AddComponentData(miner, new MinerWorkPreparation { TargetResource = ore, CanMine = true });
        var (controller, _, _) = PrepareDetailView(miner);
        string targets = controller.Sections.Find(row => row.Name == "mining-targets").Text;
        StringAssert.Contains("철광석", targets);
        StringAssert.Contains("석탄", targets);
        StringAssert.DoesNotContain("구리 광석", targets);
        string current = controller.Sections.Find(row => row.Name == "mining").Text;
        StringAssert.Contains("석탄", current);
        StringAssert.DoesNotContain("철광석", current);
    }

    [Test]
    public void InformationViewWarnsWhenBothProductRoutesAreClosed()
    {
        var owner = _entityManager.CreateEntity(typeof(BuildingConfig), typeof(BuildingConfigElement));
        var config = new BuildingConfigElement { BuildingId = TestBuildingIds.Crafter };
        config.Crafting.IsPresent = true;
        config.ItemIO = new BuildingItemIOConfig { IsPresent = true, BeltInput = true };
        _entityManager.GetBuffer<BuildingConfigElement>(owner).Add(config);
        var crafter = Building(config.BuildingId);
        _entityManager.AddBuffer<ProductSlotElement>(crafter);
        _entityManager.AddComponent<DroneOutputDisabled>(crafter);
        var (controller, _, _) = PrepareDetailView(crafter);
        var section = controller.Sections.Find(row => row.Name == "item-io");
        StringAssert.Contains("벨트  입고 허용 / 출고 불가", section.Text);
        StringAssert.Contains("일반 드론 운반  입고 불가 / 출고 불가", section.Text);
        StringAssert.Contains("고체 재료나 고체 생산품", section.Text);
        StringAssert.Contains("잔량을 내보낼 수 없어 다음 제작이 시작되지 않습니다", section.Text);
        StringAssert.Contains("산출 칸이 차면 멈춥니다", section.Text);
    }

    [Test]
    public void InformationView_UsesDirectionAreaAndStockToValidateTransportWithoutLosingSelection()
    {
        Entity crafter = Building(TestBuildingIds.Crafter);
        _entityManager.AddComponentData(crafter, new Storage(1));
        _entityManager.AddComponentData(crafter, new StorageFilter());
        _entityManager.AddComponentData(crafter, new CrafterState());
        InventoryTestUtility.Initialize(_entityManager, crafter);
        _entityManager.AddBuffer<BuildingInputSlotElement>(crafter).Add(new BuildingInputSlotElement(ItemIndex.Iron_Ore));
        _entityManager.AddBuffer<ProductSlotElement>(crafter).Add(new ProductSlotElement(0, ItemIndex.Iron, 2));
        SetItemStackLimits(2);
        var (controller, view, panel) = PrepareDetailView(crafter);
        var direction = panel.Q<DropdownField>("transport-direction");
        var area = panel.Q<DropdownField>("transport-area");
        var item = panel.Q<DropdownField>("transport-item");
        var quantity = panel.Q<IntegerField>("transport-quantity");
        var submit = panel.Q<Button>("submit-transport");
        CollectionAssert.AreEqual(new[] { "투입 재고" }, area.choices);
        CollectionAssert.AreEqual(new[] { "철광석" }, item.choices);
        Assert.IsTrue(submit.enabledSelf);

        direction.index = 1;
        CollectionAssert.AreEqual(new[] { "투입 재고", "생산품 보관" }, area.choices);
        Assert.IsFalse(submit.enabledSelf);
        CollectionAssert.IsEmpty(item.choices);
        Assert.IsTrue(string.IsNullOrEmpty(item.value));
        Assert.AreEqual("품목 없음", item.formatSelectedValueCallback(item.value));
        area.index = 1;
        CollectionAssert.AreEqual(new[] { "철" }, item.choices);
        Assert.AreEqual("반출 요청", submit.text);
        Assert.IsTrue(submit.enabledSelf);
        quantity.value = 3;

        // 같은 재고의 갱신은 선택한 반출 품목과 아직 수정 중인 수량을 보존한다.
        int itemCount = controller.ItemTypes.Count;
        Assert.Greater(itemCount, 0);
        var notifications = new List<(string Event, bool Selected, int Items)>();
        controller.Changed += RecordRefresh;
        controller.SelectionChanged += RecordSelection;
        controller.Refresh();
        CollectionAssert.AreEqual(new[] { (nameof(controller.Changed), true, itemCount) }, notifications);
        Assert.AreEqual(1, area.index);
        Assert.AreEqual(0, item.index);
        Assert.AreEqual(3, quantity.value);
        Assert.IsFalse(submit.enabledSelf);
        Assert.IsTrue(quantity.ClassListContains("pm-selection__quantity--invalid"));
        Assert.AreEqual("현재 반출 재고 2개", panel.Q<Label>("transport-available-amount").text);
        StringAssert.Contains("1~2개", panel.Q<Label>("transport-hint").text);
        Assert.IsFalse(panel.Q<ScrollView>("selection-content").Contains(submit));
        Invoke(view, "SubmitTransport");
        using var requests = _entityManager.CreateEntityQuery(typeof(DroneTaskRequest));
        Assert.IsTrue(requests.IsEmptyIgnoreFilter);
        quantity.value = 2;
        Assert.IsTrue(submit.enabledSelf);
        var products = _entityManager.GetBuffer<ProductSlotElement>(crafter);
        products[0] = new ProductSlotElement(0, ItemIndex.Copper, 2);
        controller.Refresh();
        CollectionAssert.AreEqual(new[] { "구리" }, item.choices);
        Assert.AreEqual(-1, item.index);
        Assert.AreEqual(1, quantity.value);
        Assert.IsFalse(submit.enabledSelf);
        StringAssert.Contains("품목을 선택", panel.Q<Label>("transport-hint").text);
        item.index = 0;
        quantity.value = 2;
        Assert.IsTrue(submit.enabledSelf);
        Invoke(view, "SubmitTransport");
        Assert.AreEqual(2, requests.GetSingleton<DroneTaskRequest>().Quantity);
        Assert.AreEqual(ItemIndex.Copper, requests.GetSingleton<DroneTaskRequest>().ItemType);
        Entity task = _entityManager.CreateEntity(typeof(DroneLogisticsTask), typeof(DroneTransportRequirement), typeof(DroneTransportProgress));
        _entityManager.SetComponentData(task, new DroneLogisticsTask
        {
            Target = crafter, Kind = DroneLogisticsTaskKindEnum.StorageExport, Area = DroneTransportAreaEnum.Product,
            ItemType = ItemIndex.Copper, State = DroneLogisticsTaskStateEnum.Open
        });
        var end = _world.GetOrCreateSystemManaged<EndSimulationEntityCommandBufferSystem>();
        DroneTaskRequestUtility.RecordResult(end.CreateCommandBuffer(), requests.GetSingletonEntity(),
            DroneTaskRequestOperationEnum.Create, DroneTaskRequestStatusEnum.Created, task);
        end.Update();
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<WorldUiRequestResultConsumptionSystem>());
        Assert.AreEqual(task, controller.TransportTask);
        Invoke(view, "OpenTransportTask");
        Assert.IsFalse(panel.Q<VisualElement>("selection-tasks").ClassListContains("pm-hidden"));
        Assert.AreEqual(crafter, _selection.Selected);

        // 선택 해제와 재선택에서는 새 표시 자료가 공개된 뒤에만 초안 초기화를 알린다.
        notifications.Clear();
        Assert.IsTrue(view.TryHandleBack());
        Assert.IsFalse(view.TryHandleBack());
        CollectionAssert.AreEqual(new[]
        {
            (nameof(controller.Changed), false, 0),
            (nameof(controller.SelectionChanged), false, 0)
        }, notifications);
        Assert.IsEmpty(controller.ItemTypes);
        Assert.IsEmpty(controller.Details);
        Assert.IsFalse(controller.HasProductOutput);
        Assert.IsTrue(panel.ClassListContains("pm-hidden"));

        notifications.Clear();
        Assert.IsTrue(_selection.SelectEntity(_world, crafter));
        CollectionAssert.AreEqual(new[]
        {
            (nameof(controller.Changed), true, itemCount),
            (nameof(controller.SelectionChanged), true, itemCount)
        }, notifications);
        Assert.AreEqual(0, area.index);
        Assert.AreEqual(0, direction.index);
        Assert.AreEqual(1, quantity.value);
        Assert.IsTrue(submit.enabledSelf);
        controller.Changed -= RecordRefresh;
        controller.SelectionChanged -= RecordSelection;
        Invoke(view, "OnDisable");
        Invoke(controller, "OnDisable");

        void RecordRefresh() => notifications.Add((nameof(controller.Changed), controller.HasSelection, controller.ItemTypes.Count));
        void RecordSelection() => notifications.Add((nameof(controller.SelectionChanged), controller.HasSelection, controller.ItemTypes.Count));
    }

    [Test]
    public void InformationView_DirtyFilterKeepsOriginSelectionUntilItsCommandResultPublishes()
    {
        Entity first = Building(TestBuildingIds.Storage);
        Entity second = Building(TestBuildingIds.Storage);
        PrepareTransportStorage(first);
        _entityManager.AddComponent<EditableStorageFilter>(first);
        _entityManager.AddComponentData(first, new StorageFilter(StorageFilterMode.AllowAll));
        var (controller, view, panel) = PrepareDetailView(first);
        Assert.IsFalse(panel.Q<ScrollView>("selection-content").Contains(panel.Q<Button>("storage-slots-show-empty")));
        var settings = (BuildingInfoSettingsView)typeof(BuildingInfoView).GetField("_settings", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
        settings.OpenFilter(panel.Q<Button>("open-filter"));
        panel.Q<DropdownField>("filter-mode").index = (int)StorageFilterMode.Whitelist;
        StringAssert.Contains("모든 입고 차단", panel.Q<Label>("filter-draft-summary").text);
        Assert.IsFalse(_selection.SelectEntity(_world, second));
        Assert.AreEqual(first, _selection.Selected);
        Assert.IsFalse(panel.Q<VisualElement>("selection-draft-confirmation").ClassListContains("pm-hidden"));
        Invoke(view, "ContinueEditing");
        Assert.AreEqual(StorageFilterMode.Whitelist, (StorageFilterMode)panel.Q<DropdownField>("filter-mode").index);
        _selection.RequestClear();
        Assert.AreEqual(first, _selection.Selected);
        Assert.IsFalse(panel.Q("selection-draft-confirmation").ClassListContains("pm-hidden"));
        Invoke(view, "ContinueEditing");
        Assert.IsFalse(_selection.SelectEntity(_world, second));
        Invoke(view, "ApplyAndLeave");
        Assert.AreEqual(first, _selection.Selected);
        Assert.AreEqual(StorageFilterMode.AllowAll, _entityManager.GetComponentData<StorageFilter>(first).Mode);

        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<StorageFilterCommandSystem>());
        _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>().Update();
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<WorldUiRequestResultConsumptionSystem>());

        Assert.AreEqual(second, _selection.Selected);
        Assert.AreEqual(StorageFilterMode.Whitelist, _entityManager.GetComponentData<StorageFilter>(first).Mode);
        Assert.IsEmpty(controller.Feedback);
        Assert.IsTrue(panel.Q<VisualElement>("selection-draft-confirmation").ClassListContains("pm-hidden"));
        Invoke(view, "OnDisable");
        Invoke(controller, "OnDisable");
    }

    [Test]
    public void InformationView_ResearchMaterialShortcutOnlyPrefillsEligibleImport()
    {
        Entity lab = Building(TestBuildingIds.ResearchBuilding);
        _entityManager.AddComponentData(lab, new Storage(2));
        _entityManager.AddComponentData(lab, new ResearchCycleState());
        InventoryTestUtility.Initialize(_entityManager, lab);
        var slots = _entityManager.AddBuffer<BuildingInputSlotElement>(lab);
        slots.Add(new BuildingInputSlotElement(ItemIndex.Iron));
        slots.Add(new BuildingInputSlotElement(ItemIndex.Copper));
        const int researchId = 14000001;
        Entity registry = _entityManager.CreateEntity(typeof(ResearchRegistry), typeof(ResearchState));
        _entityManager.SetComponentData(registry, new ResearchState { ActiveResearchId = researchId });
        _entityManager.AddBuffer<ResearchDefinitionElement>(registry).Add(new ResearchDefinitionElement
        {
            StableId = researchId, DisplayName = "연구", CycleDuration = 2f, IngredientCount = 2
        });
        var ingredients = _entityManager.AddBuffer<ResearchIngredientElement>(registry);
        ingredients.Add(new ResearchIngredientElement { ItemType = ItemIndex.Iron, Amount = 1 });
        ingredients.Add(new ResearchIngredientElement { ItemType = ItemIndex.Copper, Amount = 2 });
        _entityManager.AddBuffer<ResearchProgressElement>(registry).Add(new ResearchProgressElement { ResearchId = researchId });
        SetItemStackLimits(5);
        var (controller, view, panel) = PrepareDetailView(lab);

        StringAssert.Contains("구리 2개 부족", controller.Details);
        Assert.IsNotNull(panel.Q<Button>("research-import-Iron"));
        Assert.IsNotNull(panel.Q<Button>("research-import-Copper"));
        typeof(BuildingInfoView).GetMethod("OpenResearchImport", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(view, new object[] { 1 });
        Assert.AreEqual("반입", panel.Q<DropdownField>("transport-direction").value);
        Assert.AreEqual("투입 재고", panel.Q<DropdownField>("transport-area").value);
        var item = panel.Q<DropdownField>("transport-item");
        var quantity = panel.Q<IntegerField>("transport-quantity");
        Assert.AreEqual("구리", item.value);
        Assert.AreEqual(2, quantity.value);

        // 동일한 후보를 다시 읽어도 미리 선택한 구리가 첫 품목으로 바뀌지 않는다.
        Assert.Greater(item.index, 0);
        controller.Refresh();
        Assert.AreEqual("구리", item.value);
        Assert.AreEqual(2, quantity.value);
        using var requests = _entityManager.CreateEntityQuery(typeof(DroneTaskRequest));
        Assert.IsTrue(requests.IsEmptyIgnoreFilter);
        Invoke(view, "OnDisable");
        Invoke(controller, "OnDisable");
    }

    [Test]
    public void InformationSite_UsesDeliveredProgressAndSubmitsOneTrackedCancellation()
    {
        Entity site = Building(0);
        _entityManager.AddComponentData(site, new ConstructionSite(TestBuildingIds.Storage));
        _entityManager.AddBuffer<ConstructionMaterialRequirementElement>(site)
            .Add(new ConstructionMaterialRequirementElement(ItemIndex.Iron, 3, deliveredQuantity: 1, reservedQuantity: 2));
        var controller = _object.AddComponent<BuildingInfoController>();
        if (typeof(BuildingInfoController).GetField("_selection", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller) == null)
        {
            Invoke(controller, "OnEnable");
        }
        Assert.IsTrue(_selection.SelectEntity(_world, site));
        Assert.AreEqual(1f / 3f, controller.ConstructionProgress.Value, 0.00001f);
        Assert.AreEqual(2, controller.ConstructionMaterials[0].ReservedQuantity);
        StringAssert.Contains("철 공급 예약 2개", controller.Details);
        Assert.IsTrue(controller.CanCancelConstruction);

        controller.CancelConstruction();
        controller.CancelConstruction();

        using var requests = _entityManager.CreateEntityQuery(typeof(CancelConstructionRequest), typeof(WorldUiRequestOwner));
        Assert.AreEqual(1, requests.CalculateEntityCount());
        Assert.AreEqual(site, requests.GetSingleton<CancelConstructionRequest>().TargetSite);
        Assert.IsFalse(controller.CanCancelConstruction);
        Assert.AreEqual(ConstructionSiteFlags.None, _entityManager.GetComponentData<ConstructionSite>(site).Flags);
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

    private void PrepareTransportStorage(Entity storage)
    {
        _entityManager.AddComponentData(storage, new Storage(1));
        _entityManager.AddComponent<GeneralItemStorage>(storage);
        InventoryTestUtility.Initialize(_entityManager, storage);
        SetItemStackLimits(2);
    }

    private (BuildingInfoController Controller, BuildingInfoView View, VisualElement Panel) PrepareDetailView(Entity selected)
    {
        var input = PrepareInput();
        var controller = _object.AddComponent<BuildingInfoController>();
        var view = _object.AddComponent<BuildingInfoView>();
        var settings = UnityEditor.AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/UI Toolkit/V2HudPanelSettings.asset");
        Assert.IsNotNull(settings);
        var serializedView = new UnityEditor.SerializedObject(view);
        serializedView.FindProperty("_panelSettings").objectReferenceValue = settings;
        serializedView.ApplyModifiedPropertiesWithoutUndo();
        _object.SetActive(true);
        if (!input.IsReady) Invoke(input, "OnEnable");
        if (typeof(BuildingInfoController).GetField("_selection", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller) == null)
        {
            Invoke(controller, "OnEnable");
        }
        Assert.IsTrue(_selection.SelectEntity(_world, selected));
        var panelField = typeof(BuildingInfoView).GetField("_panel", BindingFlags.Instance | BindingFlags.NonPublic);
        if (panelField.GetValue(view) == null)
        {
            Invoke(view, "OnEnable");
        }
        return (controller, view, (VisualElement)panelField.GetValue(view));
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
        PrepareTransportStorage(first);
        Entity second = Building(TestBuildingIds.Storage);
        _entityManager.AddComponentData(second, new Storage(1));
        InventoryTestUtility.Initialize(_entityManager, second);
        var controller = _object.AddComponent<BuildingInfoController>();
        if (typeof(BuildingInfoController).GetField("_selection", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller) == null)
        {
            Invoke(controller, "OnEnable");
        }
        Assert.IsTrue(_selection.SelectEntity(_world, first));
        controller.RequestTransport(DroneLogisticsTaskKindEnum.StorageImport, DroneTransportAreaEnum.GeneralStorage, ItemIndex.Iron, 1);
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
        PrepareTransportStorage(target);
        var controller = _object.AddComponent<BuildingInfoController>();
        if (typeof(BuildingInfoController).GetField("_selection", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(controller) == null)
        {
            Invoke(controller, "OnEnable");
        }
        Assert.IsTrue(_selection.SelectEntity(_world, target));
        controller.RequestTransport(DroneLogisticsTaskKindEnum.StorageImport, DroneTransportAreaEnum.GeneralStorage, ItemIndex.Iron, 1);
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
        StringAssert.EndsWith("증기", settingsView.Entry.Q<Button>("open-recipe").text);
        Invoke(settingsView, "ToggleRecipe");
        Assert.IsNull(settingsView.Root.Q<Button>("recipe-" + other.Id));
        var steam = Resources.Load<Texture2D>("Sprites/Fluid/Steam");
        var water = Resources.Load<Texture2D>("Sprites/Fluid/Water");
        Assert.IsNotNull(steam);
        Assert.IsNotNull(water);
        Assert.AreSame(steam, settingsView.Root.Q<Button>("recipe-" + recipeId).Q<Image>().image);
        Assert.AreSame(water, settingsView.Root.Q<Button>("recipe-ingredients-0").Q<Image>().image);
        Assert.AreSame(steam, settingsView.Root.Q<Button>("recipe-outputs-0").Q<Image>().image);
        Assert.AreEqual("현재 적용 / 증기", settingsView.Root.Q<Label>("recipe-applied").text);
        Assert.AreEqual("현재 레시피 / 증기", settingsView.Root.Q<Label>("recipe-preview-name").text);
        StringAssert.Contains("증기 2 유체 단위", settingsView.Root.Q<Label>("recipe-pinned-summary").text);
        Assert.IsEmpty(settingsView.Root.Q<Button>("recipe-" + recipeId).tooltip);
        Assert.IsFalse(settingsView.Root.Q<ScrollView>("selection-settings-scroll").Contains(settingsView.Root.Q<Label>("recipe-pinned-summary")));
        Assert.IsFalse(settingsView.Root.Q<ScrollView>("selection-settings-scroll").Contains(settingsView.Root.Q<Button>("apply-recipe")));
        var unpictured = new BuildingInfoItemTile(new BuildingInfoItemCatalog());
        unpictured.ShowFluid(16000999, "냉각수");
        Assert.IsNull(unpictured.Q<Image>().image);
        Assert.AreEqual("냉각수", unpictured.text);
        Assert.IsTrue(settingsView.TryCloseEditor());
        Assert.IsFalse(settingsView.TryCloseEditor());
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
