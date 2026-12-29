using System;
using System.Collections.Generic;
using Unity.Entities;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>전역 메뉴에서 연구, 전체 작업, 공장 재고의 읽기 화면을 전환한다.</summary>
[RequireComponent(typeof(WorldInputController), typeof(ResearchPanelController), typeof(TaskOverviewController))]
public sealed class SimulationOverviewView : PeriodicWorldView
{
    private const int NoPage = 0;
    private const int ResearchPage = 1;
    private const int TaskPage = 2;
    private const int InventoryPage = 3;
    private const int GoalsPage = 4;
    private const int RecipesPage = 5;

    private sealed class ResearchConnections : VisualElement
    {
        private readonly CustomStyleProperty<Color> _edgeColor = new("--overview-research-edge");
        private readonly List<(Button Source, Button Destination)> _edges = new();
        private Color _strokeColor;
        private Button _selected;

        public ResearchConnections()
        {
            name = "research-graph";
            pickingMode = PickingMode.Ignore;
            AddToClassList("overview-research-graph");
            generateVisualContent += Draw;
            RegisterCallback<CustomStyleResolvedEvent>(ReadStyle);
        }

        public void AddEdge(Button source, Button destination)
        {
            _edges.Add((source, destination));
        }

        public void Select(Button selected)
        {
            if (_selected == selected) return;
            _selected = selected;
            MarkDirtyRepaint();
        }

        public void ClearGraph()
        {
            _selected = null;
            _edges.Clear();
            Clear();
            MarkDirtyRepaint();
        }

        private void ReadStyle(CustomStyleResolvedEvent change)
        {
            if (change.customStyle.TryGetValue(_edgeColor, out Color color))
            {
                _strokeColor = color;
                MarkDirtyRepaint();
            }
        }

        private void Draw(MeshGenerationContext context)
        {
            var painter = context.painter2D;
            DrawEdges(painter, false);
            DrawEdges(painter, true);
        }

        private void DrawEdges(Painter2D painter, bool highlighted)
        {
            painter.lineWidth = highlighted ? 3f : 1.5f;
            painter.strokeColor = highlighted ? _strokeColor : new Color(_strokeColor.r, _strokeColor.g, _strokeColor.b, 0.3f);
            for (int index = 0; index < _edges.Count; index++)
            {
                var (source, destination) = _edges[index];
                if ((destination == _selected) != highlighted) continue;
                if (!(source.layout.width > 0f) || !(destination.layout.width > 0f))
                {
                    continue;
                }

                var start = source.ChangeCoordinatesTo(this, new Vector2(source.layout.width, source.layout.height * 0.5f));
                var end = destination.ChangeCoordinatesTo(this, new Vector2(0f, destination.layout.height * 0.5f));
                float fraction = Mathf.Lerp(0.2f, 0.8f, (index + 1f) / (_edges.Count + 1f));
                float middle = Mathf.Lerp(start.x, end.x, fraction);
                painter.BeginPath();
                painter.MoveTo(start);
                painter.LineTo(new Vector2(middle, start.y));
                painter.LineTo(new Vector2(middle, end.y));
                painter.LineTo(end);
                painter.Stroke();
            }
        }
    }

    private sealed class ResearchNodeView
    {
        public readonly Button Button;
        private readonly Label _state;
        private readonly Label _outsidePrerequisites;

        public ResearchNodeView(ResearchUiNode node, Action click)
        {
            Button = PlanetMinerUi.Button(string.Empty, click, "overview-research-node", "research-node-" + node.Id);
            Button.Add(PlanetMinerUi.Text(node.Name, "overview-row-title"));
            _state = PlanetMinerUi.Text(string.Empty, "pm-caption");
            _outsidePrerequisites = PlanetMinerUi.Text(string.Empty, "pm-caption");
            Button.Add(_state);
            Button.Add(_outsidePrerequisites);
        }

        public void Bind(ResearchUiNode node, bool selected, int outsidePrerequisites)
        {
            _state.text = node.Completed ? "✓ 완료" : node.Active ? "▶ 연구 중" : node.Available ? "＋ 시작 가능" : "— 잠김";
            _state.EnableInClassList("pm-status", node.Completed || node.Active);
            _outsidePrerequisites.text = outsidePrerequisites > 0 ? $"다른 분야 선행 연구 {outsidePrerequisites}개" : string.Empty;
            PlanetMinerUi.Show(_outsidePrerequisites, outsidePrerequisites > 0);
            Button.EnableInClassList("overview-research-node--active", node.Active);
            Button.EnableInClassList("overview-selected", selected);
        }
    }

    private sealed class TaskRowView : VisualElement
    {
        private readonly Label _title;
        private readonly Label _group;
        private readonly Label _state;
        private readonly Label _target;
        private readonly Label _progress;
        private readonly Button _open;
        private readonly Button _cancel;
        private readonly Label _feedback;
        private TaskOverviewController.Row _row;

        public TaskRowView(Action<TaskOverviewController.Row> select, Action<TaskOverviewController.Row> cancel)
        {
            AddToClassList("overview-task-row");
            pickingMode = PickingMode.Ignore;
            _group = PlanetMinerUi.Text(string.Empty, "overview-task-group", "task-target-group");
            Add(_group);
            var header = Element("pm-row", "task-row-header");
            _title = PlanetMinerUi.Text(string.Empty, "overview-row-title", "task-row-title");
            _title.AddToClassList("overview-grow");
            _state = PlanetMinerUi.Text(string.Empty, "pm-caption", "task-row-state");
            header.Add(_title);
            Add(header);
            Add(_state);

            _progress = PlanetMinerUi.Text(string.Empty, "pm-caption", "task-row-progress");
            Add(_progress);
            var targetRow = Element("pm-row", "task-row-target");
            _target = PlanetMinerUi.Text(string.Empty, name: "task-target");
            _target.AddToClassList("overview-grow");
            _open = PlanetMinerUi.Button("대상 보기", () => select(_row), name: "task-target-open");
            _cancel = PlanetMinerUi.Button("작업 취소", () => cancel(_row), "pm-button--danger", "task-cancel");
            targetRow.Add(_target);
            targetRow.Add(_open);
            targetRow.Add(_cancel);
            Add(targetRow);
            _feedback = PlanetMinerUi.Text(string.Empty, "pm-caption", "task-row-feedback");
            Add(_feedback);
        }

        public void Bind(in TaskOverviewController.Row row, string groupTitle)
        {
            _row = row;
            _group.text = groupTitle;
            PlanetMinerUi.Show(_group, !string.IsNullOrEmpty(groupTitle));
            string kind = TaskOverviewController.KindName(row.Kind);
            _title.text = row.Item == ItemIndex.None ? kind : $"{kind} / {BuildingInfoItemCatalog.GetName(row.Item)}";
            _state.text = row.Status;
            _state.EnableInClassList("pm-warning", row.Settling);
            _progress.text = row.Progress;
            PlanetMinerUi.Show(_progress, !string.IsNullOrEmpty(row.Progress));
            _target.text = row.Target;
            _cancel.text = row.CancelLabel;
            _open.text = row.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery ? "회수 위치 보기" : "대상 보기";
            PlanetMinerUi.Show(_open, row.CanSelectTarget);
            PlanetMinerUi.Show(_cancel, row.CanCancel);
            _feedback.text = row.Feedback;
            PlanetMinerUi.Show(_feedback, !string.IsNullOrEmpty(row.Feedback));
        }
    }

    [SerializeField] private PanelSettings _panelSettings;
    private ResearchPanelController _research;
    private TaskOverviewController _tasks;
    private GameObject _rootObject;
    private VisualElement _documentRoot;
    private VisualElement _navigation;
    private VisualElement _dock;
    private VisualElement _panel;
    private OverviewTargetFocus _focus;
    private Label _panelTitle;
    private Button _researchNavigation;
    private Button _taskNavigation;
    private Button _inventoryNavigation;
    private Button _goalsNavigation;
    private Button _recipesNavigation;
    private VisualElement _researchPage;
    private VisualElement _taskPage;
    private VisualElement _inventoryPage;
    private FactoryInventoryView _inventory;
    private VisualElement _goalsPage;
    private ModGoalsView _goals;
    private VisualElement _recipesPage;
    private RecipeGuideView _guide;
    private VisualElement _roots;
    private ScrollView _graphScroll;
    private ResearchConnections _graph;
    private ScrollView _researchDetails;
    private VisualElement _researchBody;
    private Label _active;
    private Label _researchFacilities;
    private Label _researchAnnouncement;
    private Label _researchAdvice;
    private Label _selectionHint;
    private Label _researchName;
    private Label _researchProgress;
    private Label _description;
    private VisualElement _prerequisites;
    private Foldout _researchDescription;
    private int _renderedPrerequisiteNode;
    private readonly List<(ResearchUiNode Node, Button Button)> _prerequisiteButtons = new();
    private VisualElement _materials;
    private ResearchUiNode _renderedMaterials;
    private Label _rewards;
    private Label _feedback;
    private Label _researchActionHint;
    private Button _start;
    private Button _buildResearchFacility;
    private Button _showSelectionDetails;
    private VisualElement _hiddenSelectionDock;
    private StyleEnum<DisplayStyle> _previousSelectionDisplay;
    private bool _exclusiveResearch;
    private ListView _taskList;
    private Label _noTasks;
    private Label _taskFeedback;
    private Button _acknowledgeTaskFeedback;
    private Button _showBlockedSite;
    private VisualElement _taskFilters;
    private VisualElement _confirmDialog;
    private Label _confirmTitle;
    private Label _confirmDescription;
    private Button _confirmAccept;
    private Button _confirmBack;
    private Action _confirmAction;
    private Button _returnFocus;
    private int _taskKindIndex;
    private int _taskStateIndex;
    private int _layoutVersion = -1;
    private int _page;
    private readonly Dictionary<int, ResearchNodeView> _nodeViews = new();
    private readonly List<TaskOverviewController.Row> _filteredTasks = new();
    private readonly List<TaskOverviewController.Row> _nextTasks = new();
    private readonly DroneLogisticsTaskKindEnum[] _taskKinds =
    {
        DroneLogisticsTaskKindEnum.None,
        DroneLogisticsTaskKindEnum.ConstructionSupply,
        DroneLogisticsTaskKindEnum.WorldItemRecovery,
        DroneLogisticsTaskKindEnum.StorageImport,
        DroneLogisticsTaskKindEnum.StorageExport,
        DroneLogisticsTaskKindEnum.BuildingDemolition
    };
    public int VisiblePage => _page;

    private void OnEnable()
    {
        if (_panelSettings == null)
        {
            Debug.LogError($"{nameof(SimulationOverviewView)}: HUD 패널 설정 참조가 필요합니다.", this);
            return;
        }

        _research = GetComponent<ResearchPanelController>();
        _tasks = GetComponent<TaskOverviewController>();
        var document = PlanetMinerUi.CreateDocument(this, _panelSettings, "Simulation Overview", 15);
        _rootObject = document.gameObject;
        var root = document.rootVisualElement;
        _documentRoot = root;
        var itemStyles = Resources.Load<StyleSheet>("UI/BuildingSelection");
        if (itemStyles != null)
        {
            root.styleSheets.Add(itemStyles);
        }
        var style = Resources.Load<StyleSheet>("UI/SimulationOverview");
        if (style != null)
        {
            root.styleSheets.Add(style);
        }

        BuildNavigation(root);
        PlanetMinerUi.RegisterBackHandler(this, root, PlanetMinerBackStage.Overview, TryHandleBack);
        PlanetMinerUi.RegisterBackHandler(this, root, PlanetMinerBackStage.Modal, TryCloseConfirmation);
        PlanetMinerUi.RegisterBackHandler(this, root, PlanetMinerBackStage.Editor, TryCloseExclusiveResearch);
        _dock = Element("pm-dock-left", "overview-dock");
        _dock.AddToClassList("overview-dock");
        root.Add(_dock);
        PlanetMinerDocking.RegisterSide(_dock);
        _panel = PlanetMinerUi.Panel(name: "simulation-overview");
        _panel.AddToClassList("overview-panel");
        _dock.Add(_panel);
        _dock.RegisterCallback<GeometryChangedEvent>(_ => UpdateResearchLayout());
        root.RegisterCallback<GeometryChangedEvent>(_ => UpdateResearchLayout());
        BuildPanelHeader();
        BuildResearch();
        BuildTasks();
        BuildConfirmation(root);
        _inventoryPage = Element("overview-page", "inventory-page");
        _focus = new OverviewTargetFocus(root, GetComponent<Camera>(), GetComponent<CameraMovementController>());
        _inventory = new FactoryInventoryView(_inventoryPage, _focus, GetComponent<WorldSelectionController>());
        _panel.Add(_inventoryPage);
        _goalsPage = Element("overview-page", "mod-goals-page");
        _goals = new ModGoalsView(_goalsPage);
        _panel.Add(_goalsPage);
        _recipesPage = Element("overview-page", "recipe-guide-page");
        _guide = new RecipeGuideView(_recipesPage, ShowRecipeResearch);
        _panel.Add(_recipesPage);

        _research.Changed += RenderResearch;
        _tasks.Changed += RenderTasks;
        _layoutVersion = -1;
        ShowPage(NoPage);
    }

    private void BuildNavigation(VisualElement root)
    {
        var navigation = PlanetMinerUi.Panel("pm-dock-top-left", "world-navigation");
        _navigation = navigation;
        navigation.AddToClassList("pm-row");
        navigation.AddToClassList("overview-navigation");
        _researchNavigation = PlanetMinerUi.Button("연구", () => ShowPage(ResearchPage), name: "open-research");
        _taskNavigation = PlanetMinerUi.Button("전체 작업", () => ShowPage(TaskPage), name: "open-tasks");
        _inventoryNavigation = PlanetMinerUi.Button("공장 재고", () => ShowPage(InventoryPage), name: "open-inventory");
        navigation.Add(_researchNavigation);
        navigation.Add(_taskNavigation);
        navigation.Add(_inventoryNavigation);
        _recipesNavigation = PlanetMinerUi.Button("공정", () => ShowPage(RecipesPage), name: "open-recipes");
        _goalsNavigation = PlanetMinerUi.Button("목표", () => ShowPage(GoalsPage), name: "open-mod-goals");
        navigation.Add(_recipesNavigation);
        navigation.Add(_goalsNavigation);
        PlanetMinerUi.Show(_goalsNavigation, ModGoalsView.Available);
        root.Add(navigation);
        PlanetMinerDocking.RegisterTop(navigation);
    }

    private void BuildPanelHeader()
    {
        var header = Element("pm-row", "overview-header");
        _panelTitle = PlanetMinerUi.Text(string.Empty, "pm-title", "overview-title");
        _panelTitle.AddToClassList("overview-grow");
        header.Add(_panelTitle);
        _showSelectionDetails = PlanetMinerUi.Button("선택 상세 보기", () => TryCloseExclusiveResearch(), name: "research-show-selection");
        PlanetMinerUi.Show(_showSelectionDetails, false);
        header.Add(_showSelectionDetails);
        header.Add(PlanetMinerUi.Button("닫기", () => TryHandleBack(), name: "close-overview"));
        _panel.Add(header);
    }

    private void BuildResearch()
    {
        _researchPage = Element("overview-page", "research-page");
        _panel.Add(_researchPage);
        var summary = Element("overview-summary", "research-summary");
        _active = PlanetMinerUi.Text(string.Empty, "pm-status", "research-active");
        _researchFacilities = PlanetMinerUi.Text(string.Empty, "pm-caption", "research-facilities");
        _researchAnnouncement = PlanetMinerUi.Text(string.Empty, "pm-status", "research-announcement");
        summary.Add(_active);
        summary.Add(_researchFacilities);
        summary.Add(_researchAnnouncement);
        _researchPage.Add(summary);

        _roots = Element("pm-wrap", "research-roots");
        _roots.AddToClassList("overview-roots");
        _researchPage.Add(_roots);
        _researchBody = Element("overview-research-body", "research-body");
        _researchBody.AddToClassList("overview-research-body--stacked");
        _researchPage.Add(_researchBody);
        _graphScroll = new ScrollView(ScrollViewMode.VerticalAndHorizontal) { name = "research-graph-scroll" };
        _graphScroll.AddToClassList("overview-graph-scroll");
        _graph = new ResearchConnections();
        _graphScroll.Add(_graph);
        _researchBody.Add(_graphScroll);

        var detail = Element("overview-research-detail", "research-detail-region");
        _researchBody.Add(detail);
        _selectionHint = PlanetMinerUi.Text("상세를 볼 연구를 선택하세요.", "pm-caption", "research-selection-hint");
        detail.Add(_selectionHint);
        BuildResearchDetails();
        detail.Add(_researchDetails);
        var actions = Element("overview-research-actions", "research-actions");
        _researchActionHint = PlanetMinerUi.Text(string.Empty, "pm-caption", "research-start-hint");
        actions.Add(_researchActionHint);
        var actionRow = Element("pm-wrap", "research-start-row");
        _start = PlanetMinerUi.Button("연구 시작", RequestResearchStart, "pm-button--accent", "start-research");
        _buildResearchFacility = PlanetMinerUi.Button("연구 시설 건설", SelectResearchFacility, name: "build-research-facility");
        _feedback = PlanetMinerUi.Text(string.Empty, "pm-caption", "research-feedback");
        actionRow.Add(_start);
        actionRow.Add(_buildResearchFacility);
        actionRow.Add(_feedback);
        actions.Add(actionRow);
        detail.Add(actions);
    }

    private void BuildResearchDetails()
    {
        _researchDetails = new ScrollView { name = "research-detail" };
        _researchDetails.AddToClassList("overview-grow");
        _researchName = PlanetMinerUi.Text(string.Empty, "pm-section__title", "research-selection-name");
        _researchProgress = PlanetMinerUi.Text(string.Empty, "pm-status", "research-selection-progress");
        _description = PlanetMinerUi.Text(string.Empty, name: "research-description");
        _researchDetails.Add(_researchName);
        _researchDetails.Add(_researchProgress);
        var materials = PlanetMinerUi.Section(_researchDetails, "요구 재료");
        materials.name = "research-material-section";
        _materials = Element("overview-materials", "research-materials");
        materials.Add(_materials);

        var rewards = PlanetMinerUi.Section(_researchDetails, "완료 효과");
        _rewards = PlanetMinerUi.Text(string.Empty, name: "research-rewards");
        rewards.Add(_rewards);
        _researchAdvice = PlanetMinerUi.Text(string.Empty, "pm-caption", "research-facility-advice");
        _researchDetails.Add(_researchAdvice);
        _prerequisites = Element("pm-section", "research-prerequisites");
        _researchDetails.Add(_prerequisites);
        _researchDescription = new Foldout { name = "research-description-foldout", text = "연구 설명", value = true };
        _researchDescription.Add(_description);
        _researchDetails.Add(_researchDescription);
    }

    private void BuildTasks()
    {
        _taskPage = Element("overview-page", "task-page");
        _taskFilters = Element("pm-wrap", "task-filters");
        var kinds = new List<string> { "모든 종류" };
        for (int i = 1; i < _taskKinds.Length; i++)
        {
            kinds.Add(TaskOverviewController.KindName(_taskKinds[i]));
        }
        var states = new List<string> { "진행 / 대기 / 정산", "종료 / 취소", "모든 상태" };

        var kindFilter = TaskFilter("종류", "task-kind", kinds);
        kindFilter.RegisterValueChangedCallback(_ =>
        {
            _taskKindIndex = kindFilter.index;
            RenderTasks();
        });
        var stateFilter = TaskFilter("상태", "task-state", states);
        stateFilter.RegisterValueChangedCallback(_ =>
        {
            _taskStateIndex = stateFilter.index;
            RenderTasks();
        });
        _taskKindIndex = 0;
        _taskStateIndex = 0;
        _taskFilters.Add(kindFilter);
        _taskFilters.Add(stateFilter);
        _taskPage.Add(_taskFilters);

        _noTasks = PlanetMinerUi.Text(string.Empty, "pm-caption", "task-list-empty");
        _noTasks.AddToClassList("overview-empty-card");
        _taskPage.Add(_noTasks);
        _showBlockedSite = PlanetMinerUi.Button("중단된 현장 보기", ShowBlockedSite, name: "task-blocked-site-open");
        _taskPage.Add(_showBlockedSite);
        _taskFeedback = PlanetMinerUi.Text(string.Empty, "pm-caption", "task-feedback");
        _taskPage.Add(_taskFeedback);
        _acknowledgeTaskFeedback = PlanetMinerUi.Button("결과 확인", _tasks.AcknowledgeNotices, name: "acknowledge-task-feedback");
        _taskPage.Add(_acknowledgeTaskFeedback);

        _taskList = new ListView
        {
            name = "task-list",
            itemsSource = _filteredTasks,
            makeItem = () => new TaskRowView(SelectTaskTarget, RequestTaskCancellation),
            bindItem = BindTaskRow,
            selectionType = SelectionType.None,
            virtualizationMethod = CollectionVirtualizationMethod.DynamicHeight,
            fixedItemHeight = 96
        };
        _taskList.AddToClassList("overview-task-list");
        _taskPage.Add(_taskList);
        _panel.Add(_taskPage);
    }

    private void BuildConfirmation(VisualElement root)
    {
        _confirmDialog = Element("pm-modal-backdrop", "overview-confirmation");
        _confirmDialog.pickingMode = PickingMode.Position;
        _confirmDialog.AddToClassList(WorldInputUiBlocker.ModalUiClass);
        var panel = PlanetMinerUi.Panel("pm-modal", "overview-confirmation-panel");
        panel.AddToClassList("overview-confirmation-panel");
        _confirmTitle = PlanetMinerUi.Text(string.Empty, "pm-title", "overview-confirmation-title");
        _confirmDescription = PlanetMinerUi.Text(string.Empty, name: "overview-confirmation-description");
        var buttons = Element("pm-wrap", "overview-confirmation-actions");
        _confirmBack = PlanetMinerUi.Button("돌아가기", () => TryCloseConfirmation(), name: "overview-confirmation-back");
        _confirmAccept = PlanetMinerUi.Button(string.Empty, AcceptConfirmation, "pm-button--danger", "overview-confirmation-accept");
        buttons.Add(_confirmBack);
        buttons.Add(_confirmAccept);
        panel.Add(_confirmTitle);
        panel.Add(_confirmDescription);
        panel.Add(buttons);
        _confirmDialog.Add(panel);
        root.Add(_confirmDialog);
        PlanetMinerUi.Show(_confirmDialog, false);
    }

    private void OpenConfirmation(string title, string summary, string acceptText, Action action)
    {
        _returnFocus = _documentRoot.focusController?.focusedElement as Button;
        _confirmTitle.text = title;
        _confirmDescription.text = summary;
        _confirmAccept.text = acceptText;
        _confirmAction = action;
        _dock.SetEnabled(false);
        _navigation.SetEnabled(false);
        _confirmDialog.BringToFront();
        PlanetMinerUi.Show(_confirmDialog, true);
        _confirmBack.schedule.Execute(() => { if (_confirmAction != null) _confirmBack.Focus(); });
    }

    private void AcceptConfirmation()
    {
        Action action = _confirmAction;
        if (TryCloseConfirmation()) action?.Invoke();
    }

    private bool TryCloseConfirmation()
    {
        if (_confirmAction == null) return false;
        _confirmAction = null;
        PlanetMinerUi.Show(_confirmDialog, false);
        _dock.SetEnabled(true);
        _navigation.SetEnabled(true);
        _returnFocus?.Focus();
        _returnFocus = null;
        return true;
    }

    private void RequestTaskCancellation(TaskOverviewController.Row row)
    {
        if (row.Kind != DroneLogisticsTaskKindEnum.ConstructionSupply)
        {
            _tasks.Cancel(row.World, row.Task, row.Target);
            return;
        }
        OpenConfirmation($"{row.Target} / {row.CancelLabel}",
            "공사 현장과 이미 도착한 자재는 유지됩니다. 이 품목만 공급을 중단하며, 현장 상세에서 다시 시작할 수 있습니다.",
            row.CancelLabel, () => _tasks.Cancel(row.World, row.Task, row.Target));
    }

    private void ShowBlockedSite()
    {
        World world = _tasks.ObservedWorld;
        Entity site = _tasks.BlockedSite;
        if (!_tasks.TrySelectBlockedSite(world, site))
        {
            _tasks.Refresh();
            return;
        }
        _focus.Show(world, site, () => _tasks.IsBlockedSiteCurrent(world, site),
            message => _tasks.ReportUnavailable(world, Entity.Null, message));
    }

    private static DropdownField TaskFilter(string label, string name, List<string> choices)
    {
        var filter = new DropdownField(label, choices, 0) { name = name };
        filter.AddToClassList("overview-task-filter");
        return filter;
    }

    private void BindTaskRow(VisualElement element, int index)
    {
        var row = _filteredTasks[index];
        bool followsGroup = index > 0 && _filteredTasks[index - 1].Group == row.Group;
        bool precedesGroup = index + 1 < _filteredTasks.Count && _filteredTasks[index + 1].Group == row.Group;
        element.EnableInClassList("overview-task-row--related", followsGroup || precedesGroup);
        ((TaskRowView)element).Bind(row, !followsGroup && precedesGroup ? "같은 대상의 작업" : null);
    }

    private void SelectTaskTarget(TaskOverviewController.Row row)
    {
        if (!_tasks.TrySelectTarget(row.World, row.Task, row.TargetEntity, out Entity target))
        {
            if (target == Entity.Null)
            {
                _tasks.ReportUnavailable(row.World, row.Task, "대상이 사라져 위치를 볼 수 없습니다.");
            }
            return;
        }
        _focus.Show(row.World, target, () => _tasks.IsTargetCurrent(row.World, row.Task, target),
            message => _tasks.ReportUnavailable(row.World, row.Task, message));
    }

    internal bool TryHandleBack()
    {
        if (!isActiveAndEnabled || _panel == null || _page < ResearchPage || _page > RecipesPage)
        {
            return false;
        }
        var previous = _page switch
        {
            ResearchPage => _researchNavigation,
            TaskPage => _taskNavigation,
            GoalsPage => _goalsNavigation,
            RecipesPage => _recipesNavigation,
            _ => _inventoryNavigation
        };
        ShowPage(NoPage);
        previous.Focus();
        return true;
    }

    public void ShowPage(int page)
    {
        if (!isActiveAndEnabled || _panel == null || page < NoPage || page > RecipesPage ||
            page == GoalsPage && !ModGoalsView.Available)
        {
            return;
        }

        if (_page != page)
        {
            if (_page == GoalsPage) _goals.Clear();
            if (_page == RecipesPage) _guide.Clear();
            TryCloseConfirmation();
            _focus?.Clear();
            _page = page;
        }
        bool research = page == ResearchPage;
        bool tasks = page == TaskPage;
        bool inventory = page == InventoryPage;
        _research.RefreshPeriodically = research;
        _tasks.RefreshPeriodically = tasks;
        _dock.EnableInClassList("overview-dock--research", research);
        _panel.EnableInClassList("overview-panel--research", research);
        PlanetMinerUi.Show(_dock, page != NoPage);
        PlanetMinerUi.Show(_researchPage, research);
        PlanetMinerUi.Show(_taskPage, tasks);
        PlanetMinerUi.Show(_inventoryPage, inventory);
        PlanetMinerUi.Show(_goalsPage, page == GoalsPage);
        PlanetMinerUi.Show(_recipesPage, page == RecipesPage);
        UpdateResearchLayout();
        _researchNavigation.EnableInClassList("overview-selected", research);
        _taskNavigation.EnableInClassList("overview-selected", tasks);
        _inventoryNavigation.EnableInClassList("overview-selected", inventory);
        _goalsNavigation.EnableInClassList("overview-selected", page == GoalsPage);
        _recipesNavigation.EnableInClassList("overview-selected", page == RecipesPage);

        if (research)
        {
            _panelTitle.text = _researchNavigation.text;
            _research.Refresh();
        }
        else if (tasks)
        {
            _panelTitle.text = _taskNavigation.text;
            _tasks.Refresh();
        }
        else if (inventory)
        {
            _panelTitle.text = _inventoryNavigation.text;
            Refresh();
        }
        else if (page == GoalsPage || page == RecipesPage)
        {
            _panelTitle.text = page == GoalsPage ? "확장팩 목표" : "공정 검색";
            Refresh();
        }
    }

    private void UpdateResearchLayout()
    {
        if (_documentRoot == null || _researchBody == null)
        {
            return;
        }
        bool research = _page == ResearchPage;
        float rootWidth = _documentRoot.contentRect.width;
        _exclusiveResearch = research && rootWidth > 0f && rootWidth < 1600f;
        _dock.EnableInClassList("overview-dock--exclusive", _exclusiveResearch);
        float dockWidth = _dock.layout.width;
        bool stacked = dockWidth > 0f && dockWidth < 580f;
        _researchBody.EnableInClassList("overview-research-body--stacked", stacked);
        bool compact = _dock.layout.height > 0f && _dock.layout.height < 590f;
        if (_researchPage.ClassListContains("overview-research-compact") != compact)
        {
            _researchPage.EnableInClassList("overview-research-compact", compact);
            _researchDescription.SetValueWithoutNotify(!compact);
        }
        var selectionDock = _exclusiveResearch ? _documentRoot.panel?.visualTree.Q("selection-dock") : null;
        if (_hiddenSelectionDock != selectionDock)
        {
            RestoreSelectionDock();
            if (selectionDock != null)
            {
                _hiddenSelectionDock = selectionDock;
                _previousSelectionDisplay = selectionDock.style.display;
                selectionDock.style.display = DisplayStyle.None;
            }
        }
        bool hasSelection = TryGetComponent(out WorldSelectionController selection) && selection.Selected != Entity.Null;
        PlanetMinerUi.Show(_showSelectionDetails, _exclusiveResearch && hasSelection);
    }

    private void RestoreSelectionDock()
    {
        if (_hiddenSelectionDock == null) return;
        _hiddenSelectionDock.style.display = _previousSelectionDisplay;
        _hiddenSelectionDock = null;
    }

    internal bool TryCloseExclusiveResearch() => _exclusiveResearch && TryHandleBack();

    public override void Refresh()
    {
        if (_goalsNavigation != null)
        {
            bool available = ModGoalsView.Available;
            PlanetMinerUi.Show(_goalsNavigation, available);
            if (_page == GoalsPage && !available) ShowPage(NoPage);
        }
        if (_page == GoalsPage) _goals.Refresh();
        if (_page == RecipesPage) _guide.Refresh();
        if (_page == InventoryPage)
        {
            _inventory?.Refresh();
        }
    }

    public void ShowBuildingResearch(int buildingId)
    {
        if (!isActiveAndEnabled || _panel == null) return;
        ShowPage(ResearchPage);
        int id = _research.FindBuildingResearch(buildingId);
        if (id != 0) NavigateResearchNode(id);
    }

    private void ShowRecipeResearch(int id)
    {
        ShowPage(ResearchPage);
        NavigateResearchNode(id);
    }

    private void NavigateResearchNode(int id)
    {
        if (!_nodeViews.ContainsKey(id)) _research.SelectRoot(0);
        _research.ViewNode(id);
        if (_nodeViews.TryGetValue(id, out var view))
        {
            _graphScroll.schedule.Execute(() =>
            {
                if (_page == ResearchPage && _research.ViewedId == id && view.Button.panel != null)
                {
                    _graphScroll.ScrollTo(view.Button);
                    view.Button.Focus();
                }
            });
        }
    }

    private void SelectResearchFacility()
    {
        int building = _research.FindResearchFacilityToBuild();
        if (building == 0 || !TryGetComponent(out WorldConstructionController tools)) return;
        if (tools.Mode != BuildingToolModeEnum.Building || tools.SelectedBuildingId != building)
        {
            tools.SelectBuilding(building);
        }
        if (tools.Mode == BuildingToolModeEnum.Building && tools.SelectedBuildingId == building) ShowPage(NoPage);
    }

    private void RequestResearchStart()
    {
        if (!_research.TryReadChangeImpact(out var impact)) return;
        if (impact.FacilityCount == 0)
        {
            _research.StartViewed();
            return;
        }
        ConfirmResearchChange(impact);
    }

    private void ConfirmResearchChange(ResearchPanelController.ChangeImpact impact, int? previousFacilityCount = null)
    {
        string name = _research.Find(impact.ToId).Name;
        string description = _research.DescribeChangeImpact(impact);
        if (previousFacilityCount.HasValue)
        {
            description = $"확인하는 동안 재료를 사용한 연구 시설이 {previousFacilityCount.Value:N0}곳에서 {impact.FacilityCount:N0}곳으로 바뀌었습니다. 변경 내용을 다시 확인하세요.\n\n{description}";
        }
        OpenConfirmation($"{name} 연구로 변경", description, "연구 변경", () =>
        {
            if (!_research.TryReadChangeImpact(out var current) || current.ToId != impact.ToId ||
                current.FromId != impact.FromId || !ReferenceEquals(current.World, impact.World) || current.Registry != impact.Registry)
            {
                return;
            }
            if (impact.Matches(current)) _research.StartViewed(impact);
            else ConfirmResearchChange(current, impact.FacilityCount);
        });
    }

    private void RenderResearch()
    {
        if (_page != ResearchPage)
        {
            return;
        }

        _active.text = _research.Ready ? _research.ActiveText : "연구 설정 준비 중";
        UpdateResearchLayout();
        _researchFacilities.text = _research.FacilityText;
        _researchAnnouncement.text = _research.Announcement;
        PlanetMinerUi.Show(_researchAnnouncement, !string.IsNullOrEmpty(_researchAnnouncement.text));
        PlanetMinerUi.Show(_researchFacilities, _research.Ready);
        _feedback.text = _research.Feedback;
        PlanetMinerUi.Show(_feedback, _research.ViewedId == _research.FeedbackResearchId &&
            (_research.HasPendingSelection || _research.FeedbackDisposition == WorldUiRequestDispositionEnum.Rejected) &&
            !string.IsNullOrEmpty(_research.Feedback));
        PlanetMinerUi.Show(_roots, _research.Ready);
        PlanetMinerUi.Show(_graphScroll, _research.Ready);
        if (_layoutVersion != _research.LayoutVersion)
        {
            RebuildGraph();
        }

        foreach (var pair in _nodeViews)
        {
            var node = _research.Find(pair.Key);
            int outsidePrerequisites = 0;
            foreach (int parent in node.Parents)
            {
                if (!_nodeViews.ContainsKey(parent))
                {
                    outsidePrerequisites++;
                }
            }
            pair.Value.Bind(node, pair.Key == _research.ViewedId, outsidePrerequisites);
        }
        _graph.Select(_nodeViews.TryGetValue(_research.ViewedId, out var viewedNode) ? viewedNode.Button : null);
        PlanetMinerUi.Show(_active, viewedNode == null || _research.ViewedId != _research.ActiveId);
        RenderResearchDetails(_research.Ready ? _research.Find(_research.ViewedId) : null);
    }

    private void RenderResearchDetails(ResearchUiNode selected)
    {
        PlanetMinerUi.Show(_selectionHint, _research.Ready && selected == null);
        PlanetMinerUi.Show(_researchDetails, selected != null);
        bool canStart = selected != null && selected.Available && !selected.Active;
        PlanetMinerUi.Show(_start, canStart);
        _start.SetEnabled(canStart && !_research.HasPendingSelection);
        _start.text = canStart && _research.ActiveId != 0 ? "이 연구로 변경" : "연구 시작";
        PlanetMinerUi.Show(_buildResearchFacility, _research.Ready && _research.FacilityCount == 0 &&
            _research.FindResearchFacilityToBuild() != 0 && GetComponent<WorldConstructionController>() != null);
        _researchActionHint.text = ResearchActionHint(selected);
        PlanetMinerUi.Show(_researchActionHint, !string.IsNullOrEmpty(_researchActionHint.text));
        if (selected == null)
        {
            return;
        }

        bool compact = _researchPage.ClassListContains("overview-research-compact");
        string progress = $"연구 진행도 {selected.Progress:0.##} / {selected.RequiredProgress:0.##}점";
        _researchName.text = compact ? $"{selected.Name}    {progress}" : selected.Name;
        _researchProgress.text = compact ? selected.Rewards.Replace("\r", string.Empty).Replace("\n", "  /  ") : progress;
        PlanetMinerUi.Show(_rewards.parent, !compact);
        _description.text = selected.Description;
        RenderMaterials(selected);
        _rewards.text = selected.Rewards;
        _researchAdvice.text = _research.FacilityAdvice;
        PlanetMinerUi.Show(_researchAdvice, selected.Active && !string.IsNullOrEmpty(_researchAdvice.text));
        RenderPrerequisites(selected);
    }

    private void RenderPrerequisites(ResearchUiNode selected)
    {
        if (_renderedPrerequisiteNode != selected.Id)
        {
            _renderedPrerequisiteNode = selected.Id;
            _prerequisites.Clear();
            _prerequisiteButtons.Clear();
            _prerequisites.Add(PlanetMinerUi.Text("선행 연구", "pm-section__title"));
            foreach (int id in selected.Parents)
            {
                var parent = _research.Find(id);
                if (parent == null) continue;
                var button = PlanetMinerUi.Button(string.Empty, () => NavigateResearchNode(id),
                    name: $"research-prerequisite-{id}");
                _prerequisiteButtons.Add((parent, button));
                _prerequisites.Add(button);
            }
            _researchDetails.scrollOffset = Vector2.zero;
        }
        bool compact = _researchPage.ClassListContains("overview-research-compact");
        bool visible = false;
        foreach (var (parent, button) in _prerequisiteButtons)
        {
            string scope = _nodeViews.ContainsKey(parent.Id) ? string.Empty : " / 다른 분야";
            button.text = $"{parent.Name} / {(parent.Completed ? "완료" : "미완료")}{scope}";
            bool show = !compact || !parent.Completed;
            PlanetMinerUi.Show(button, show);
            visible |= show;
        }
        PlanetMinerUi.Show(_prerequisites, visible);
    }

    private string ResearchActionHint(ResearchUiNode selected)
    {
        if (!_research.Ready) return string.Empty;
        if (selected == null) return "시작할 연구를 선택하세요.";
        if (selected.Completed) return "이미 완료한 연구입니다.";
        if (_research.FacilityCount == 0 && (selected.Available || selected.Active))
        {
            return "연구 시설을 지으면 진행됩니다.";
        }
        if (selected.Active || _research.HasPendingSelection) return string.Empty;
        if (!selected.Available) return "선행 연구를 먼저 완료하세요.";
        return string.Empty;
    }

    private void RenderMaterials(ResearchUiNode selected)
    {
        if (ReferenceEquals(_renderedMaterials, selected))
        {
            return;
        }
        _renderedMaterials = selected;
        _materials.Clear();
        if (selected.Materials.Count == 0)
        {
            _materials.Add(PlanetMinerUi.Text("요구 재료 없음", "pm-caption"));
            return;
        }
        _materials.Add(MaterialRow("품목", "주기당 필요", "처음부터 완료까지 총량", "research-material-heading"));
        foreach (var material in selected.Materials)
        {
            _materials.Add(MaterialRow(BuildingInfoItemCatalog.GetName(material.Type), $"{material.PerCycle:N0}개",
                $"{material.PlannedTotal:N0}개", "research-material-row"));
        }
    }

    private static VisualElement MaterialRow(string item, string cycle, string total, string name)
    {
        var row = Element("overview-material-row", name);
        row.Add(PlanetMinerUi.Text(item, "overview-material-item"));
        row.Add(PlanetMinerUi.Text(cycle, "overview-material-count"));
        row.Add(PlanetMinerUi.Text(total, "overview-material-total"));
        return row;
    }

    private void RebuildGraph()
    {
        _layoutVersion = _research.LayoutVersion;
        _renderedPrerequisiteNode = 0;
        bool restoreTabFocus = _roots.focusController?.focusedElement is VisualElement focused && _roots.Contains(focused);
        _roots.Clear();
        _graph.ClearGraph();
        _nodeViews.Clear();
        var selectedTab = ResearchTab("전체 분야", 0);
        _roots.Add(selectedTab);
        foreach (var node in _research.Nodes)
        {
            if (node.Parents.Count == 0)
            {
                var tab = ResearchTab(node.Name + " 계열", node.Id);
                _roots.Add(tab);
                if (node.Id == _research.RootId)
                {
                    selectedTab = tab;
                }
            }
        }
        if (restoreTabFocus)
        {
            selectedTab.Focus();
        }

        var columns = new List<VisualElement>();
        foreach (var node in _research.VisibleNodes)
        {
            while (columns.Count <= node.Depth)
            {
                var column = Element("overview-research-column", "research-depth-" + columns.Count);
                columns.Add(column);
                _graph.Add(column);
            }
            int id = node.Id;
            var nodeView = new ResearchNodeView(node, () => _research.ViewNode(id));
            nodeView.Button.RegisterCallback<GeometryChangedEvent>(_ => _graph?.MarkDirtyRepaint());
            columns[node.Depth].Add(nodeView.Button);
            _nodeViews.Add(id, nodeView);
        }
        if (columns.Count > 0)
        {
            columns[columns.Count - 1].AddToClassList("overview-research-column--last");
        }

        foreach (var node in _research.VisibleNodes)
        {
            foreach (int parent in node.Parents)
            {
                if (_nodeViews.TryGetValue(parent, out var parentView))
                {
                    _graph.AddEdge(parentView.Button, _nodeViews[node.Id].Button);
                }
            }
        }
        _graphScroll.scrollOffset = Vector2.zero;
    }

    private Button ResearchTab(string title, int id)
    {
        bool selected = id == _research.RootId;
        var tab = PlanetMinerUi.Button(selected ? $"✓ {title}" : title, () => _research.SelectRoot(id),
            name: "research-root-" + id);
        tab.EnableInClassList("overview-selected", selected);
        return tab;
    }

    private void RenderTasks()
    {
        if (_page != TaskPage)
        {
            return;
        }

        _nextTasks.Clear();
        foreach (var row in _tasks.Rows)
        {
            bool matchesState = _taskStateIndex == 2 || (_taskStateIndex == 0 ? row.IsOngoing : !row.IsOngoing);
            if ((_taskKindIndex == 0 || row.Kind == _taskKinds[_taskKindIndex]) && matchesState)
            {
                _nextTasks.Add(row);
            }
        }
        bool changed = _nextTasks.Count != _filteredTasks.Count;
        for (int i = 0; !changed && i < _nextTasks.Count; i++)
        {
            changed = !_nextTasks[i].HasSamePresentation(_filteredTasks[i]);
        }
        if (changed)
        {
            _filteredTasks.Clear();
            _filteredTasks.AddRange(_nextTasks);
            _taskList.RefreshItems();
        }
        bool empty = _filteredTasks.Count == 0;
        bool hasTasks = _tasks.Rows.Count > 0;
        bool blocked = _tasks.BlockedSite != Entity.Null;
        _noTasks.text = !_tasks.HasWorld ? "작업 월드 준비 중"
            : blocked ? "자재 공급이 중단된 공사 현장이 있습니다."
            : hasTasks ? "현재 필터에 해당하는 작업이 없습니다."
            : _tasks.HasHadWork ? "현재 등록된 작업이 없습니다."
            : "건설을 시작하면 공사 자재 운반이 여기에 표시됩니다.";
        _taskFeedback.text = _tasks.LastMessage;
        PlanetMinerUi.Show(_taskFeedback, !string.IsNullOrEmpty(_tasks.LastMessage));
        PlanetMinerUi.Show(_acknowledgeTaskFeedback, _tasks.HasUnacknowledgedNotice);
        PlanetMinerUi.Show(_showBlockedSite, blocked);
        PlanetMinerUi.Show(_taskFilters, hasTasks);
        PlanetMinerUi.Show(_noTasks, blocked || empty);
        _taskList.style.height = Mathf.Min(555f, _filteredTasks.Count * 145f);
        PlanetMinerUi.Show(_taskList, !empty);
    }

    private void OnDisable()
    {
        _page = NoPage;
        _goals?.Clear();
        _guide?.Clear();
        _goals = null;
        _guide = null;
        _goalsPage = null;
        _recipesPage = null;
        _goalsNavigation = null;
        _recipesNavigation = null;
        TryCloseConfirmation();
        RestoreSelectionDock();
        _documentRoot = null;
        if (_research != null)
        {
            _research.Changed -= RenderResearch;
            _research.RefreshPeriodically = false;
        }
        if (_tasks != null)
        {
            _tasks.Changed -= RenderTasks;
            _tasks.RefreshPeriodically = false;
        }
        if (_rootObject != null)
        {
            PlanetMinerUi.ReleaseDocument(_rootObject);
        }
        _rootObject = null;
        _focus?.Clear();
        _focus = null;
        _panel = null;
        _dock = null;
        _graph?.ClearGraph();
        _graph = null;
        _graphScroll = null;
        _researchPage = null;
        _researchBody = null;
        _renderedMaterials = null;
        _taskPage = null;
        _inventoryPage = null;
        _inventory = null;
        _nodeViews.Clear();
        _prerequisiteButtons.Clear();
        _filteredTasks.Clear();
        _nextTasks.Clear();
    }

    private static VisualElement Element(string className, string name)
    {
        var element = new VisualElement { name = name, pickingMode = PickingMode.Ignore };
        element.AddToClassList(className);
        return element;
    }
}
