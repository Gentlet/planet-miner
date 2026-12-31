using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

public class SimulationOverviewTests : EcsWorldTestFixture
{
    private World _previous;
    private GameObject _object;
    private Entity _registry;
    private Material _sourceMaterial;
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    public override void SetUp()
    {
        base.SetUp();
        _previous = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        _world.GetOrCreateSystemManaged<ItemConfigInitSystem>().Update();
        PrepareProductFluidDefinitions();
        _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
        _world.GetOrCreateSystemManaged<RecipeInitSystem>().Update();
        _registry = ResearchConfigInitializationSystem.Initialize(_entityManager);
        _object = new GameObject("simulation overview test");
        _object.SetActive(false);
    }

    public override void TearDown()
    {
        var visuals = _object.GetComponent<WorldTaskVisualView>();
        if (visuals != null)
        {
            Invoke(visuals, "OnDisable");
        }
        UnityEngine.Object.DestroyImmediate(_object);
        World.DefaultGameObjectInjectionWorld = _previous;
        base.TearDown();
        if (_sourceMaterial != null)
        {
            UnityEngine.Object.DestroyImmediate(_sourceMaterial);
        }
    }

    [Test]
    public void SharedChildLayout_UsesMaximumParentDepthAndDefinitionOrderWithoutDuplicates()
    {
        var a = new ResearchUiNode { Id = 14000001 };
        var d = new ResearchUiNode { Id = 14000004 };
        d.Parents.AddRange(new[] { 14000002, 14000003 });
        var b = new ResearchUiNode { Id = 14000002 };
        b.Parents.Add(14000001);
        var c = new ResearchUiNode { Id = 14000003 };
        c.Parents.Add(14000001);
        var nodes = new List<ResearchUiNode> { a, d, b, c };
        var visible = new List<ResearchUiNode>();
        Assert.IsTrue(ResearchTreeLayoutUtility.TryArrange(nodes, 14000001, visible));
        Assert.AreEqual(4, visible.Count);
        Assert.AreEqual(2, d.Depth);
        Assert.AreEqual(1, b.Depth);
        Assert.AreEqual(0, b.Row);
        Assert.AreEqual(1, c.Row);
        Assert.IsTrue(ResearchTreeLayoutUtility.TryArrange(nodes, 14000003, visible));
        Assert.AreEqual(2, visible.Count);
        Assert.AreEqual(1, d.Depth);
        Assert.IsTrue(ResearchTreeLayoutUtility.TryArrangeAll(nodes, visible));
        Assert.AreEqual(4, visible.Count);
        Assert.AreEqual(2, d.Depth);
    }

    [Test]
    public void BrowsingAndRootChanges_DoNotSelectResearchAndOwnedStartResultIsConsumedOnce()
    {
        var controller = _object.AddComponent<ResearchPanelController>();
        _object.SetActive(true);
        controller.Refresh();
        controller.SelectRoot(14000002);
        controller.ViewNode(14000004);
        Assert.IsFalse(controller.Find(14000004).Available, "그래프 밖 선행 조건도 완료되어야 한다.");
        Assert.AreEqual(Entity.Null, controller.StartViewed());
        Assert.AreEqual(0, _entityManager.GetComponentData<ResearchState>(_registry).ActiveResearchId);
        controller.ViewNode(14000002);
        var materials = controller.Find(controller.ViewedId).Materials;
        Assert.AreEqual(2, materials.Count);
        Assert.AreEqual(ItemIndex.Iron, materials[0].Type);
        Assert.AreEqual(ItemIndex.Copper, materials[1].Type);
        Assert.AreEqual(1, materials[0].PerCycle);
        Assert.AreEqual(10d, materials[0].PlannedTotal);
        Assert.AreEqual(1, materials[1].PerCycle);
        Assert.AreEqual(10d, materials[1].PlannedTotal);
        Entity own = controller.StartViewed();
        Assert.AreNotEqual(Entity.Null, own);
        Assert.AreEqual(Entity.Null, controller.StartViewed());
        controller.SelectRoot(14000001);
        controller.ViewNode(14000004);
        Entity other = ResearchSelectionRequestUtility.Submit(_entityManager, 14000002);
        Assert.AreEqual(0, _entityManager.GetComponentData<ResearchState>(_registry).ActiveResearchId);
        RunSelection();
        Assert.AreEqual(14000002, _entityManager.GetComponentData<ResearchState>(_registry).ActiveResearchId);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<WorldUiRequestResultConsumptionSystem>());
        Assert.IsFalse(_entityManager.Exists(own));
        Assert.IsTrue(_entityManager.Exists(other));
        Assert.AreEqual("연구를 시작했습니다.", controller.Feedback);
        Assert.AreEqual(14000002, controller.FeedbackResearchId);
        Assert.AreNotEqual(controller.ViewedId, controller.FeedbackResearchId);
        StringAssert.Contains(controller.Find(14000002).Name, controller.Announcement);
        controller.ViewNode(14000001);
        Assert.IsEmpty(controller.Feedback);
        Assert.AreEqual(0, controller.FeedbackResearchId);
        StringAssert.Contains(controller.Find(14000002).Name, controller.Announcement);
        Assert.AreEqual(14000002, controller.ActiveId);
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<ResearchSelectionRequest, ResearchSelectionResult>(_entityManager, other, out _));
        Assert.IsFalse(RequestResultUtility.TryConsumeResult<ResearchSelectionRequest, ResearchSelectionResult>(_entityManager, own, out _));
    }

    [Test]
    public void NodeDetails_KeepGraphAndScrollWhileRootChangeRebuildsWithoutStartingResearch()
    {
        _object.AddComponent<Camera>().orthographic = true;
        _object.AddComponent<CameraMovementController>();
        var input = _object.AddComponent<WorldInputController>();
        var serialized = new UnityEditor.SerializedObject(input);
        serialized.FindProperty("_inputActions").objectReferenceValue =
            UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.InputSystem.InputActionAsset>("Assets/InputSystem_Actions.inputactions");
        serialized.ApplyModifiedPropertiesWithoutUndo();
        var controller = _object.AddComponent<ResearchPanelController>();
        var view = _object.AddComponent<SimulationOverviewView>();
        var hudSettings = UnityEditor.AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/UI Toolkit/V2HudPanelSettings.asset");
        Assert.IsNotNull(hudSettings);
        var serializedView = new UnityEditor.SerializedObject(view);
        serializedView.FindProperty("_panelSettings").objectReferenceValue = hudSettings;
        serializedView.ApplyModifiedPropertiesWithoutUndo();
        _object.SetActive(true);
        if (!input.IsReady)
        {
            Invoke(input, "OnEnable");
        }
        controller.Refresh();
        if (typeof(SimulationOverviewView).GetField("_panel", PrivateInstance).GetValue(view) == null)
        {
            Invoke(view, "OnEnable");
        }
        view.ShowPage(1);
        var scroll = (ScrollView)typeof(SimulationOverviewView).GetField("_graphScroll", PrivateInstance).GetValue(view);
        scroll.horizontalScroller.highValue = 1000f;
        scroll.verticalScroller.highValue = 1000f;
        scroll.scrollOffset = new Vector2(40f, 20f);
        var before = scroll.scrollOffset;
        object graph = typeof(SimulationOverviewView).GetField("_graph", PrivateInstance).GetValue(view);
        int layout = controller.LayoutVersion;
        controller.ViewNode(14000004);
        Assert.AreEqual(layout, controller.LayoutVersion);
        Assert.AreSame(graph, typeof(SimulationOverviewView).GetField("_graph", PrivateInstance).GetValue(view));
        Assert.AreEqual(before, scroll.scrollOffset);
        var panel = (VisualElement)typeof(SimulationOverviewView).GetField("_panel", PrivateInstance).GetValue(view);
        Assert.AreEqual(controller.Find(14000004).Description, panel.Q<Label>("research-description").text);
        Assert.IsFalse(panel.Q<Button>("start-research").enabledSelf);
        Assert.AreEqual(2, panel.Query<VisualElement>("research-material-row").ToList().Count);
        Assert.IsFalse(panel.Q<ScrollView>("research-detail").Contains(panel.Q<Button>("start-research")));
        Assert.AreEqual(0, _entityManager.GetComponentData<ResearchState>(_registry).ActiveResearchId);
        controller.SelectRoot(14000002);
        Assert.Greater(controller.LayoutVersion, layout);
        Assert.AreEqual(Vector2.zero, scroll.scrollOffset);
        view.ShowBuildingResearch(TestBuildingIds.Splitter);
        Assert.AreEqual(0, controller.RootId);
        Assert.AreEqual(14000001, controller.ViewedId);
        Assert.AreEqual(0, _entityManager.GetComponentData<ResearchState>(_registry).ActiveResearchId);
        _entityManager.SetComponentData(_registry, new ResearchState { ActiveResearchId = 14000001 });
        controller.ViewNode(14000002);
        controller.Refresh();
        Assert.AreEqual("이 연구로 변경", panel.Q<Button>("start-research").text);
        StringAssert.Contains("연구 시설을 지으면 진행됩니다", panel.Q<Label>("research-start-hint").text);
        Assert.IsTrue(controller.TryReadChangeImpact(out var impact));
        Assert.Zero(impact.FacilityCount);
        Entity facility = ResearchFacility(int2.zero);
        _entityManager.SetComponentData(facility, new ResearchCycleState { ResearchId = 14000001 });
        Invoke(view, "RequestResearchStart");
        _entityManager.SetComponentData(facility, default(ResearchCycleState));
        Invoke(view, "AcceptConfirmation");
        var root = (VisualElement)typeof(SimulationOverviewView).GetField("_documentRoot", PrivateInstance).GetValue(view);
        var confirmation = root.Q<Label>("overview-confirmation-description");
        StringAssert.Contains("1곳에서 0곳으로 바뀌었습니다", confirmation.text);
        StringAssert.Contains("초기화로 잃을 재료가 없습니다", confirmation.text);
        using var requests = _entityManager.CreateEntityQuery(typeof(ResearchSelectionRequest));
        Assert.IsTrue(requests.IsEmpty);
        Invoke(view, "AcceptConfirmation");
        Assert.AreEqual(14000002, requests.GetSingleton<ResearchSelectionRequest>().ResearchId);
        Assert.IsTrue(view.TryHandleBack());
        Assert.AreEqual(0, view.VisiblePage);
        Assert.IsFalse(view.TryHandleBack());
        Invoke(view, "OnDisable");
        Invoke(controller, "OnDisable");
        Invoke(input, "OnDisable");
    }

    [Test]
    public void ActiveResearch_WaitsOnlyOnPublishedFacilitiesAndNeverUsesZeroGlobalProgressAsAReason()
    {
        _entityManager.SetComponentData(_registry, new ResearchState { ActiveResearchId = 14000001 });
        Entity unconfigured = ResearchFacility(int2.zero);
        Entity waiting = ResearchFacility(new int2(3, 0));
        _entityManager.AddComponent<DroneInputDisabled>(waiting);
        _entityManager.AddComponent<ResearchInputConfigured>(waiting);
        Entity cycling = ResearchFacility(new int2(6, 0));
        _entityManager.SetComponentData(cycling, new ResearchCycleState { ResearchId = 14000001, ElapsedTime = 2f });
        _entityManager.AddComponentData(cycling, new PowerDemand { RequestedEnergy = 1f });
        _entityManager.AddComponentData(cycling, new PowerSupplyResult());
        Entity powered = ResearchFacility(new int2(12, 0));
        _entityManager.SetComponentData(powered, new ResearchCycleState { ResearchId = 14000001, ElapsedTime = 1f });
        _entityManager.AddComponentData(powered, new PowerDemand { RequestedEnergy = 1f });
        _entityManager.AddComponentData(powered, new PowerSupplyResult { AllocatedEnergy = 1f, SupplyRatio = 1f });
        Entity recovering = ResearchFacility(new int2(9, 0));
        var storage = _entityManager.GetBuffer<StorageSlotElement>(recovering);
        storage[0] = new StorageSlotElement(ItemIndex.Coal, 4);
        _entityManager.AddBuffer<ResearchRecoveryElement>(recovering).Add(new ResearchRecoveryElement
        {
            SlotIndex = 0,
            ItemType = ItemIndex.Coal,
            Quantity = 4
        });

        var controller = _object.AddComponent<ResearchPanelController>();
        _object.SetActive(true);
        controller.Refresh();
        Assert.AreEqual("연구 중 / 물류 분배", controller.ActiveText);
        Assert.Zero(controller.Find(14000001).Progress);
        Assert.AreEqual("연구 시설 5곳 / 진행 중 1곳 / 재료 대기 1곳 / 전력 대기 1곳 / 회수 대기 1곳", controller.FacilityText);
        StringAssert.Contains("입고 수단을 확인하세요", controller.FacilityAdvice);
        StringAssert.Contains("철 1개, 구리 1개", controller.FacilityAdvice);
        Assert.AreEqual(2f, _entityManager.GetComponentData<ResearchCycleState>(cycling).ElapsedTime);
        Assert.IsFalse(_entityManager.HasComponent<ResearchInputConfigured>(unconfigured));
    }

    [Test]
    public void ChangingResearch_RequiresConfirmationForConsumedCyclesAndRechecksItsImpact()
    {
        _entityManager.SetComponentData(_registry, new ResearchState { ActiveResearchId = 14000001 });
        Entity active = ResearchFacility(int2.zero);
        Entity disabled = ResearchFacility(new int2(3, 0));
        var spentCycle = new ResearchCycleState { ResearchId = 14000001 };
        _entityManager.SetComponentData(active, spentCycle);
        _entityManager.AddComponent<Disabled>(disabled);
        var controller = _object.AddComponent<ResearchPanelController>();
        _object.SetActive(true);
        controller.Refresh();
        controller.ViewNode(14000002);
        Assert.IsTrue(controller.TryReadChangeImpact(out var impact));
        Assert.AreEqual(1, impact.FacilityCount);
        StringAssert.Contains("철 1개, 구리 1개", controller.DescribeChangeImpact(impact));
        Assert.AreEqual(Entity.Null, controller.StartViewed());

        _entityManager.SetComponentData(disabled, spentCycle);
        Assert.AreEqual(Entity.Null, controller.StartViewed(impact));
        Assert.IsTrue(controller.TryReadChangeImpact(out var updated));
        Assert.AreEqual(2, updated.FacilityCount);
        Assert.AreNotEqual(Entity.Null, controller.StartViewed(updated));
        Assert.AreEqual(14000001, _entityManager.GetComponentData<ResearchState>(_registry).ActiveResearchId);
    }

    [Test]
    public void WorkMarkers_FollowPublishedCancellationAndItemOwnershipWithoutChangingGameState()
    {
        Entity site = Entities.CreateStorage(int2.zero, new int2(2, 1), slotCount: 1);
        _entityManager.AddComponentData(site, new ConstructionSite(targetBuildingId: TestBuildingIds.Storage));
        Entity building = Entities.CreateStorage(new int2(5, 0), new int2(2, 3), slotCount: 1);
        Entity item = WorldItem(new int2(8, 0));
        Entity demolish = Root(DroneLogisticsTaskKindEnum.BuildingDemolition, building, ItemIndex.None);
        Root(DroneLogisticsTaskKindEnum.WorldItemRecovery, item, ItemIndex.Iron);
        var records = new List<WorldTaskVisualRecord>();
        using var all = _entityManager.CreateEntityQuery(new EntityQueryDesc());
        int before = all.CalculateEntityCount();
        WorldTaskVisualView.ReadRecords(_entityManager, records);
        Assert.AreEqual(3, records.Count);
        Assert.AreEqual(before, all.CalculateEntityCount());
        using var ecb = new EntityCommandBuffer(Allocator.TempJob);
        ecb.SetComponent(site, new ConstructionSite(targetBuildingId: TestBuildingIds.Storage, flags: ConstructionSiteFlags.Cancelled));
        WorldTaskVisualView.ReadRecords(_entityManager, records);
        Assert.AreEqual(3, records.Count);
        ecb.Playback(_entityManager);
        InventoryTestUtility.Add(_entityManager, building, _entityManager.GetComponentData<ItemIdentity>(item).Type);
        _entityManager.DestroyEntity(item);
        var task = _entityManager.GetComponentData<DroneLogisticsTask>(demolish);
        task.State = DroneLogisticsTaskStateEnum.Cancelled;
        _entityManager.SetComponentData(demolish, task);
        WorldTaskVisualView.ReadRecords(_entityManager, records);
        Assert.AreEqual(0, records.Count);
        Assert.IsTrue(_entityManager.Exists(site));
        Assert.IsFalse(_entityManager.Exists(item));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, building, ItemIndex.Iron));
        Assert.IsTrue(_entityManager.Exists(building));
    }

    [Test]
    public void ReadOnlyTaskList_SelectsActualTargetAndClearsSelectionWhenRecoveryItemIsStored()
    {
        Entity item = WorldItem(int2.zero);
        Entity root = Root(DroneLogisticsTaskKindEnum.WorldItemRecovery, item, ItemIndex.Iron);
        var selector = _object.AddComponent<WorldSelectionController>();
        var controller = _object.AddComponent<TaskOverviewController>();
        _object.SetActive(true);
        if (typeof(TaskOverviewController).GetField("_selection", PrivateInstance).GetValue(controller) == null)
        {
            Invoke(controller, "OnEnable");
        }
        controller.Refresh();
        Assert.AreEqual(1, controller.Rows.Count);
        Assert.AreEqual(DroneLogisticsTaskKindEnum.WorldItemRecovery, controller.Rows[0].Kind);
        Assert.AreEqual("철 회수 지점 (0, 0)", controller.Rows[0].Target);
        Assert.IsTrue(controller.Rows[0].CanSelectTarget);
        Assert.IsTrue(controller.SelectTarget(root));
        Assert.AreEqual(item, selector.Selected);
        using var requests = _entityManager.CreateEntityQuery(typeof(DroneTaskRequest));
        Assert.AreEqual(0, requests.CalculateEntityCount());
        Entity storage = Entities.CreateStorage(new int2(2, 0), new int2(1), slotCount: 1);
        InventoryTestUtility.Add(_entityManager, storage, _entityManager.GetComponentData<ItemIdentity>(item).Type);
        _entityManager.DestroyEntity(item);
        Invoke(selector, "LateUpdate");
        Assert.AreEqual(Entity.Null, selector.Selected);
        controller.Refresh();
        Assert.IsFalse(controller.Rows[0].CanSelectTarget);
        Assert.IsFalse(_entityManager.Exists(item));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, storage, ItemIndex.Iron));
        Assert.AreEqual(DroneLogisticsTaskStateEnum.Open, _entityManager.GetComponentData<DroneLogisticsTask>(root).State);
    }

    [Test]
    public void FactoryInventory_UsesOnlyPhysicalGeneralStorageSlots()
    {
        Entity storage = Entities.CreateStorage(int2.zero, new int2(1), slotCount: 2);
        var storageSlots = _entityManager.GetBuffer<StorageSlotElement>(storage);
        storageSlots[0] = new StorageSlotElement(ItemIndex.Iron, 3);

        Entity station = Entities.CreateStorage(new int2(3, 0), new int2(1), slotCount: 3);
        _entityManager.SetComponentData(station, new BuildingIdentity(TestBuildingIds.DroneStation));
        _entityManager.AddComponent<DroneStation>(station);
        _entityManager.AddComponentData(station, new DroneStationStorage { DedicatedSlotCount = 1 });
        _entityManager.AddComponentData(station, new FuelStorageSlots { Start = 2, Count = 1 });
        var stationSlots = _entityManager.GetBuffer<StorageSlotElement>(station);
        stationSlots[0] = new StorageSlotElement(ItemIndex.Iron, 7);
        stationSlots[1] = new StorageSlotElement(ItemIndex.Drone, 2);
        stationSlots[2] = new StorageSlotElement(ItemIndex.Coal, 4);

        Entity input = Entities.CreateStorage(new int2(6, 0), new int2(1), slotCount: 1);
        _entityManager.RemoveComponent<GeneralItemStorage>(input);
        var inputSlots = _entityManager.GetBuffer<StorageSlotElement>(input);
        inputSlots[0] = new StorageSlotElement(ItemIndex.Iron, 9);
        Entity demolition = Entities.CreateStorage(new int2(9, 0), new int2(1), slotCount: 1);
        _entityManager.AddComponent<PendingBuildingDemolition>(demolition);
        var demolitionSlots = _entityManager.GetBuffer<StorageSlotElement>(demolition);
        demolitionSlots[0] = new StorageSlotElement(ItemIndex.Iron, 11);

        var totals = new Dictionary<ItemIndex, long>();
        var locations = new Dictionary<Entity, long>();
        FactoryInventoryView.ReadStoredItems(_entityManager, totals, out long usedSlots, out long totalSlots, ItemIndex.Iron, locations);
        Assert.AreEqual(2, usedSlots);
        Assert.AreEqual(3, totalSlots);
        Assert.AreEqual(1, totals.Count);
        Assert.AreEqual(10, totals[ItemIndex.Iron]);
        Assert.AreEqual(2, locations.Count);
        Assert.AreEqual(3, locations[storage]);
        Assert.AreEqual(7, locations[station]);
    }

    [Test]
    public void TaskRows_GroupRelatedTasksAndRevalidateCancellationAndTargetAtClick()
    {
        Entity building = Entities.CreateStorage(int2.zero, new int2(2, 1), slotCount: 1);
        Entity demolition = Root(DroneLogisticsTaskKindEnum.BuildingDemolition, building, ItemIndex.None);
        _entityManager.AddComponentData(demolition, new DroneDemolitionProgress { AwaitingSpace = true });
        Entity item = WorldItem(new int2(3, 0));
        Entity recovery = Root(DroneLogisticsTaskKindEnum.WorldItemRecovery, item, ItemIndex.Iron);
        Entity export = Root(DroneLogisticsTaskKindEnum.StorageExport, building, ItemIndex.Iron);
        var transport = _entityManager.GetComponentData<DroneLogisticsTask>(export);
        transport.DemolitionRoot = demolition;
        _entityManager.SetComponentData(export, transport);
        _entityManager.AddComponentData(export, new DroneTransportRequirement { Quantity = 4 });
        _entityManager.AddComponentData(export, new DroneTransportProgress { DeliveredQuantity = 1 });
        DroneSchedulingUtility.GetOrCreateCandidates(_entityManager);

        var controller = _object.AddComponent<TaskOverviewController>();
        _object.SetActive(true);
        controller.Refresh();
        CollectionAssert.AreEqual(new[] { demolition, export, recovery }, controller.Rows.ConvertAll(row => row.Task));
        Assert.AreEqual("창고 공간 대기", controller.Rows[0].Status);
        Assert.AreEqual("철거 전 반출 / 운반 완료 1 / 4개", controller.Rows[1].Progress);
        Assert.IsFalse(controller.Rows[1].CanCancel);
        Assert.AreEqual(Entity.Null, controller.Cancel(_world, export));
        Assert.IsTrue(controller.Rows[0].CanCancel);
        Entity request = controller.Cancel(_world, demolition);
        Assert.AreNotEqual(Entity.Null, request);
        Assert.AreEqual(DroneTaskRequestOperationEnum.Cancel, _entityManager.GetComponentData<DroneTaskRequest>(request).Operation);
        Assert.AreEqual(Entity.Null, controller.Cancel(_world, demolition));
        Assert.AreEqual(DroneLogisticsTaskStateEnum.Open, _entityManager.GetComponentData<DroneLogisticsTask>(demolition).State);

        _entityManager.DestroyEntity(item);
        Assert.IsFalse(controller.TrySelectTarget(_world, recovery, item, out _));
        using var next = new World("overview replacement");
        World.DefaultGameObjectInjectionWorld = next;
        try
        {
            Assert.AreEqual(Entity.Null, controller.Cancel(_world, recovery));
            Assert.IsFalse(controller.TrySelectTarget(_world, demolition, building, out _));
            using var requests = next.EntityManager.CreateEntityQuery(typeof(DroneTaskRequest));
            Assert.IsTrue(requests.IsEmpty);
        }
        finally
        {
            World.DefaultGameObjectInjectionWorld = _world;
        }
    }

    [Test]
    public void TargetFocus_UsesFreeAreaAcrossBothSidePanelsAndDock()
    {
        var areas = new List<Rect> { new(0f, 0f, 1000f, 600f) };
        var left = new Rect(0f, 0f, 430f, 530f);
        var right = new Rect(638f, 0f, 362f, 520f);
        var bottom = new Rect(0f, 530f, 1000f, 70f);
        OverviewTargetFocus.ExcludeArea(areas, left);
        OverviewTargetFocus.ExcludeArea(areas, right);
        OverviewTargetFocus.ExcludeArea(areas, bottom);
        Rect area = OverviewTargetFocus.FindBestArea(areas, new Vector2(500f, 300f), new Vector2(150f, 150f));
        Assert.GreaterOrEqual(area.width, 150f);
        Assert.GreaterOrEqual(area.height, 150f);
        Assert.IsFalse(area.Overlaps(left));
        Assert.IsFalse(area.Overlaps(right));
        Assert.IsFalse(area.Overlaps(bottom));
    }

    [Test]
    public void CompletedDemolition_UsesTheObservedBuildingAndCoordinatesDuringSettlement()
    {
        Entity building = Entities.CreateStorage(new int2(4, 2), new int2(1), slotCount: 1);
        Entity root = Root(DroneLogisticsTaskKindEnum.BuildingDemolition, building, ItemIndex.None);
        var controller = _object.AddComponent<TaskOverviewController>();
        _object.SetActive(true);
        controller.Refresh();
        string target = controller.Rows[0].Target;
        StringAssert.Contains("(4, 2)", target);

        _entityManager.DestroyEntity(building);
        controller.Refresh();
        StringAssert.Contains("대상 확인 중", controller.Rows[0].Target);
        _entityManager.AddComponentData(root, new BuildingDemolitionResult { Status = BuildingDemolitionResultStatus.Completed });
        var task = _entityManager.GetComponentData<DroneLogisticsTask>(root);
        task.State = DroneLogisticsTaskStateEnum.Closed;
        _entityManager.SetComponentData(root, task);
        Entity assignment = _entityManager.CreateEntity();
        _entityManager.AddComponentData(assignment, new DroneTaskAssignment { Task = root, State = DroneTaskAssignmentStateEnum.Retargeting });
        controller.Refresh();
        Assert.AreEqual(target, controller.Rows[0].Target);
        Assert.AreEqual("정산 중", controller.Rows[0].Status);
        StringAssert.Contains("철거 완료", controller.Rows[0].Progress);
    }

    [Test]
    public void SupplyOverview_PreservesTheCancellationTargetAfterTheRootSettles()
    {
        Entity site = Entities.CreateStorage(new int2(4, 4), new int2(1), slotCount: 1);
        _entityManager.AddComponentData(site, new ConstructionSite(TestBuildingIds.Storage));
        _entityManager.AddComponentData(site, new PlacementStamp(1, 0, 1));
        _entityManager.AddBuffer<ConstructionMaterialRequirementElement>(site)
            .Add(new ConstructionMaterialRequirementElement(ItemIndex.Iron, 2, deliveredQuantity: 1, reservedQuantity: 1));
        var candidates = DroneSchedulingUtility.GetOrCreateCandidates(_entityManager);
        Entity supply = Root(DroneLogisticsTaskKindEnum.ConstructionSupply, site, ItemIndex.Iron);
        var controller = _object.AddComponent<TaskOverviewController>();
        _object.SetActive(true);
        controller.Refresh();
        Assert.AreEqual("공급 예약 1개", controller.Rows[0].Status);
        Assert.AreEqual("철 공급 중단", controller.Rows[0].CancelLabel);
        string target = controller.Rows[0].Target;
        Entity request = controller.Cancel(_world, supply, target);
        Assert.AreNotEqual(Entity.Null, request);

        _entityManager.DestroyEntity(supply);
        _entityManager.GetBuffer<DroneTaskGenerationBlockElement>(candidates).Add(new DroneTaskGenerationBlockElement
        {
            Key = DroneTaskGenerationKey.From(DroneLogisticsTaskKindEnum.ConstructionSupply, site, ItemIndex.Iron)
        });
        _entityManager.RemoveComponent<DroneTaskRequest>(request);
        _entityManager.AddComponentData(request, new DroneTaskRequestResult
        {
            Operation = DroneTaskRequestOperationEnum.Cancel,
            Status = DroneTaskRequestStatusEnum.Cancelled
        });
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<WorldUiRequestResultConsumptionSystem>());
        Assert.IsEmpty(controller.Rows);
        Assert.AreEqual(site, controller.BlockedSite);
        Assert.AreEqual($"{target} / 철 공급 중단", controller.LastMessage);
        Assert.IsFalse(controller.HasUnacknowledgedNotice);
    }

    [TestCase(TestBuildingIds.Miner, DirectionEnum.Up, 0f, 3.5f, 5.5f)]
    [TestCase(TestBuildingIds.Miner, DirectionEnum.Right, 0f, 3.5f, 5.5f)]
    [TestCase(TestBuildingIds.Miner, DirectionEnum.Up, 1.25f, 3.5f, 6f)]
    [TestCase(TestBuildingIds.Miner, DirectionEnum.Right, 1.25f, 3.5f, 6f)]
    [TestCase(TestBuildingIds.Belt, DirectionEnum.Up, 0f, 3.5f, 5.5f)]
    [TestCase(TestBuildingIds.Belt, DirectionEnum.Right, 0f, 3.5f, 5.5f)]
    [TestCase(TestBuildingIds.Belt, DirectionEnum.Right, 1.25f, 3.7f, 5.3f)]
    public void Ghost_UsesSpawnedPrefabPoseAndDoesNotFollowItsCameraOwner(
        int buildingId, DirectionEnum direction, float textureHeightToWidth, float expectedBottom, float expectedTop)
    {
        var origin = new int2(3, 4);
        var footprint = new int2(2, 2);
        Entities.SetBuildingFootprint(buildingId, footprint);
        using var configQuery = _entityManager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        var configs = _entityManager.GetBuffer<BuildingConfigElement>(configQuery.GetSingletonEntity(), true);
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(configs, buildingId, out var config));
        var siteCommands = new EntityCommandBuffer(Allocator.TempJob);
        try
        {
            BuildingLifecycleUtility.CreateConstructionSite(ref siteCommands, origin, config, direction,
                new ConstructionSite(targetBuildingId: buildingId), new PlacementStamp(1, 0, 1), default);
            siteCommands.Playback(_entityManager);
        }
        finally
        {
            siteCommands.Dispose();
        }
        using var sites = _entityManager.CreateEntityQuery(typeof(ConstructionSite));
        Entity site = sites.GetSingletonEntity();
        Assert.AreEqual(buildingId == TestBuildingIds.Belt, _entityManager.HasComponent<Direction>(site));

        Entity prefab = _entityManager.CreateEntity(typeof(Prefab), typeof(Unity.Transforms.LocalTransform), typeof(Unity.Rendering.MaterialMeshInfo));
        _entityManager.SetComponentData(prefab, Unity.Transforms.LocalTransform.Identity);
        Mesh mesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        _sourceMaterial = new Material(Shader.Find("Sprites/Default"));
        Color original = _sourceMaterial.color;
        _entityManager.AddSharedComponent(prefab, new Unity.Rendering.RenderMeshArray(new[] { _sourceMaterial }, new[] { mesh }));
        _entityManager.SetComponentData(prefab, Unity.Rendering.MaterialMeshInfo.FromRenderMeshArrayIndices(0, 0));
        Entity db = _entityManager.CreateEntity(typeof(BuildingPrefabDatabase));
        _entityManager.AddBuffer<BuildingPrefabElement>(db)
            .Add(new BuildingPrefabElement(prefab, buildingId, textureHeightToWidth));
        var view = _object.AddComponent<WorldTaskVisualView>();
        _object.SetActive(true);
        if (typeof(WorldTaskVisualView).GetField("_lineMaterial", PrivateInstance).GetValue(view) == null)
        {
            Invoke(view, "OnEnable");
        }
        view.Refresh();
        var pool = (System.Collections.IList)typeof(WorldTaskVisualView).GetField("_pool", PrivateInstance).GetValue(view);
        Assert.AreEqual(1, pool.Count);
        var visual = pool[0];
        var root = (GameObject)visual.GetType().GetField("Root").GetValue(visual);
        var rendered = root.GetComponentsInChildren<MeshRenderer>();
        Assert.AreEqual(1, rendered.Length);
        Assert.AreSame(mesh, root.GetComponentInChildren<MeshFilter>().sharedMesh);
        Assert.AreEqual(0, root.GetComponentsInChildren<Collider>().Length);
        Vector3 position = rendered[0].transform.position;

        BuildingPlacementRequestUtility.SubmitSpawn(_entityManager, new SpawnBuildingRequest(buildingId, origin, direction));
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BuildingLifecycleApplySystem>());
        Simulation.Playback(_world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>());
        using var completed = _entityManager.CreateEntityQuery(typeof(BuildingIdentity), typeof(Unity.Transforms.LocalTransform));
        Assert.AreEqual(1, completed.CalculateEntityCount());
        var building = completed.GetSingletonEntity();
        var pose = _entityManager.GetComponentData<Unity.Transforms.LocalTransform>(building);
        Assert.AreEqual(footprint, _entityManager.GetComponentData<BuildingFootprint>(building).Size);
        var postTransform = _entityManager.GetComponentData<Unity.Transforms.PostTransformMatrix>(building).Value;
        var completedVisual = Matrix4x4.TRS(pose.Position, pose.Rotation, Vector3.one * pose.Scale) * (Matrix4x4)postTransform;
        Assert.AreEqual(completedVisual.GetColumn(3).x, position.x, 0.0001f, "예정 그래픽과 완공 메시의 X 중심이 같아야 한다.");
        Assert.AreEqual(completedVisual.GetColumn(3).y, position.y, 0.0001f, "예정 그래픽과 완공 메시의 Y 중심이 같아야 한다.");
        Assert.Less(Quaternion.Angle(completedVisual.rotation, rendered[0].transform.rotation), 0.001f);
        Assert.Less(Vector3.Distance(completedVisual.lossyScale, rendered[0].transform.lossyScale), 0.0001f);
        var ghostBounds = rendered[0].bounds;
        float overlapPerSide = buildingId == TestBuildingIds.Belt
            ? 0f
            : math.max(0f, BuildingFootprintUtility.VisualOverlapPerSide);
        Assert.AreEqual(2.5f - overlapPerSide, ghostBounds.min.x, 0.0001f);
        Assert.AreEqual(4.5f + overlapPerSide, ghostBounds.max.x, 0.0001f);
        Assert.AreEqual(expectedBottom - overlapPerSide, ghostBounds.min.y, 0.0001f);
        Assert.AreEqual(expectedTop + overlapPerSide, ghostBounds.max.y, 0.0001f);
        var outline = root.GetComponentsInChildren<LineRenderer>()[0];
        Assert.AreEqual(new Vector3(2.5f, 3.5f, -0.3f), outline.GetPosition(0));
        Assert.AreEqual(new Vector3(4.5f, 5.5f, -0.3f), outline.GetPosition(2));

        _object.transform.position += new Vector3(20f, 30f, 0f);
        Assert.AreEqual(position, rendered[0].transform.position);
        Assert.AreEqual(original, _sourceMaterial.color);
        var flags = _entityManager.GetComponentData<ConstructionSite>(site);
        flags.Flags = ConstructionSiteFlags.Cancelled;
        _entityManager.SetComponentData(site, flags);
        view.Refresh();
        Assert.IsFalse(root.activeSelf);
        Assert.IsTrue(_entityManager.Exists(site));
        Invoke(view, "OnDisable");
    }

    private Entity WorldItem(int2 position)
    {
        Entity item = _entityManager.CreateEntity(typeof(ItemIdentity), typeof(GridPosition));
        _entityManager.SetComponentData(item, new ItemIdentity(ItemIndex.Iron));

        _entityManager.SetComponentData(item, new GridPosition(position));
        return item;
    }

    private Entity ResearchFacility(int2 position)
    {
        Entity facility = Entities.CreateStorage(position, new int2(1), slotCount: 1);
        _entityManager.SetComponentData(facility, new BuildingIdentity(TestBuildingIds.ResearchBuilding));
        _entityManager.AddComponent<ResearchCycleState>(facility);
        return facility;
    }

    private Entity Root(DroneLogisticsTaskKindEnum kind, Entity target, ItemIndex type)
    {
        Entity root = _entityManager.CreateEntity(typeof(DroneLogisticsTask));
        _entityManager.SetComponentData(root, new DroneLogisticsTask
        {
            Kind = kind, Target = target, ItemType = type, State = DroneLogisticsTaskStateEnum.Open, CreationSequence = (ulong)root.Index + 1
        });
        return root;
    }

    private void RunSelection()
    {
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ResearchSelectionCommandSystem>());
        Simulation.Playback(_world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>());
    }

    private static void Invoke(object target, string method)
    {
        target.GetType().GetMethod(method, PrivateInstance).Invoke(target, null);
    }
}
