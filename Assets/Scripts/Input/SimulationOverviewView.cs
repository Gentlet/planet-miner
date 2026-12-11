using System;
using System.Collections.Generic;
using System.Text;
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

    private sealed class ResearchConnections : VisualElement
    {
        private readonly CustomStyleProperty<Color> _edgeColor = new("--overview-research-edge");
        private readonly List<(Button Source, Button Destination)> _edges = new();
        private Color _strokeColor;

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

        public void ClearGraph()
        {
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
            painter.lineWidth = 2f;
            painter.strokeColor = _strokeColor;
            foreach (var (source, destination) in _edges)
            {
                if (!(source.layout.width > 0f) || !(destination.layout.width > 0f))
                {
                    continue;
                }

                var start = source.ChangeCoordinatesTo(this, new Vector2(source.layout.width, source.layout.height * 0.5f));
                var end = destination.ChangeCoordinatesTo(this, new Vector2(0f, destination.layout.height * 0.5f));
                float middle = (start.x + end.x) * 0.5f;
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
            _state.text = node.Completed ? "✓ 완료" : node.Active ? "▶ 활성 연구" : node.Available ? "＋ 시작 가능" : "— 잠김";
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
            header.Add(_state);
            Add(header);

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
            _title.text = row.Item == ItemTypeEnum.None ? kind : $"{kind} / {BuildingInfoItemCatalog.GetName(row.Item)}";
            _state.text = row.Status;
            _state.EnableInClassList("pm-warning", row.Settling);
            _progress.text = row.Progress;
            PlanetMinerUi.Show(_progress, !string.IsNullOrEmpty(row.Progress));
            _target.text = row.Target;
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
    private VisualElement _dock;
    private VisualElement _panel;
    private OverviewTargetFocus _focus;
    private Label _panelTitle;
    private Button _researchNavigation;
    private Button _taskNavigation;
    private Button _inventoryNavigation;
    private VisualElement _researchPage;
    private VisualElement _taskPage;
    private VisualElement _inventoryPage;
    private FactoryInventoryView _inventory;
    private VisualElement _roots;
    private ScrollView _graphScroll;
    private ResearchConnections _graph;
    private ScrollView _researchDetails;
    private VisualElement _researchBody;
    private Label _active;
    private Label _researchFacilities;
    private Label _selectionHint;
    private Label _researchName;
    private Label _researchProgress;
    private Label _description;
    private Label _prerequisites;
    private VisualElement _materials;
    private ResearchUiNode _renderedMaterials;
    private Label _rewards;
    private Label _feedback;
    private Label _researchActionHint;
    private Button _start;
    private ListView _taskList;
    private Label _noTasks;
    private Label _taskFeedback;
    private VisualElement _taskFilters;
    private int _taskKindIndex;
    private int _taskStateIndex;
    private int _layoutVersion = -1;
    private int _page;
    private readonly Dictionary<int, ResearchNodeView> _nodeViews = new();
    private readonly List<TaskOverviewController.Row> _filteredTasks = new();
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
        _dock = Element("pm-dock-left", "overview-dock");
        _dock.AddToClassList("overview-dock");
        root.Add(_dock);
        PlanetMinerDocking.RegisterSide(_dock);
        _panel = PlanetMinerUi.Panel(name: "simulation-overview");
        _panel.AddToClassList("overview-panel");
        _dock.Add(_panel);
        _dock.RegisterCallback<GeometryChangedEvent>(evt =>
            _researchBody?.EnableInClassList("overview-research-body--stacked", evt.newRect.width < 680f));
        BuildPanelHeader();
        BuildResearch();
        BuildTasks();
        _inventoryPage = Element("overview-page", "inventory-page");
        _focus = new OverviewTargetFocus(root, GetComponent<Camera>(), GetComponent<CameraMovementController>());
        _inventory = new FactoryInventoryView(_inventoryPage, _focus, GetComponent<WorldSelectionController>());
        _panel.Add(_inventoryPage);

        _research.Changed += RenderResearch;
        _tasks.Changed += RenderTasks;
        _layoutVersion = -1;
        ShowPage(NoPage);
    }

    private void BuildNavigation(VisualElement root)
    {
        var navigation = PlanetMinerUi.Panel("pm-dock-top-left", "world-navigation");
        navigation.AddToClassList("pm-row");
        navigation.AddToClassList("overview-navigation");
        _researchNavigation = PlanetMinerUi.Button("연구", () => ShowPage(ResearchPage), name: "open-research");
        _taskNavigation = PlanetMinerUi.Button("전체 작업", () => ShowPage(TaskPage), name: "open-tasks");
        _inventoryNavigation = PlanetMinerUi.Button("공장 재고", () => ShowPage(InventoryPage), name: "open-inventory");
        navigation.Add(_researchNavigation);
        navigation.Add(_taskNavigation);
        navigation.Add(_inventoryNavigation);
        root.Add(navigation);
        PlanetMinerDocking.RegisterTop(navigation);
    }

    private void BuildPanelHeader()
    {
        var header = Element("pm-row", "overview-header");
        _panelTitle = PlanetMinerUi.Text(string.Empty, "pm-title", "overview-title");
        _panelTitle.AddToClassList("overview-grow");
        header.Add(_panelTitle);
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
        summary.Add(_active);
        summary.Add(_researchFacilities);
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
        _start = PlanetMinerUi.Button("연구 시작", () => _research.StartViewed(), "pm-button--accent", "start-research");
        _feedback = PlanetMinerUi.Text(string.Empty, "pm-caption", "research-feedback");
        actionRow.Add(_start);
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
        _researchDetails.Add(_description);

        var prerequisites = PlanetMinerUi.Section(_researchDetails, "선행 연구");
        _prerequisites = PlanetMinerUi.Text(string.Empty, "pm-caption", "research-prerequisites");
        prerequisites.Add(_prerequisites);

        var materials = PlanetMinerUi.Section(_researchDetails, "요구 재료");
        _materials = Element("overview-materials", "research-materials");
        materials.Add(_materials);

        var rewards = PlanetMinerUi.Section(_researchDetails, "완료 보상");
        _rewards = PlanetMinerUi.Text(string.Empty, name: "research-rewards");
        rewards.Add(_rewards);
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
        var states = new List<string> { "진행 / 대기", "종료 / 취소", "모든 상태" };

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
        _taskFeedback = PlanetMinerUi.Text(string.Empty, "pm-caption", "task-feedback");
        _taskPage.Add(_taskFeedback);

        _taskList = new ListView
        {
            name = "task-list",
            itemsSource = _filteredTasks,
            makeItem = () => new TaskRowView(SelectTaskTarget, row => _tasks.Cancel(row.World, row.Task)),
            bindItem = BindTaskRow,
            selectionType = SelectionType.None,
            virtualizationMethod = CollectionVirtualizationMethod.DynamicHeight,
            fixedItemHeight = 96
        };
        _taskList.AddToClassList("overview-task-list");
        _taskPage.Add(_taskList);
        _panel.Add(_taskPage);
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
            _tasks.ReportUnavailable(row.World, row.Task, "대상이 사라져 위치를 볼 수 없습니다.");
            return;
        }
        _focus.Show(row.World, target, () => _tasks.IsTargetCurrent(row.World, row.Task, target),
            message => _tasks.ReportUnavailable(row.World, row.Task, message));
    }

    internal bool TryHandleBack()
    {
        if (!isActiveAndEnabled || _panel == null || _page < ResearchPage || _page > InventoryPage)
        {
            return false;
        }
        var previous = _page == ResearchPage ? _researchNavigation : _page == TaskPage ? _taskNavigation : _inventoryNavigation;
        ShowPage(NoPage);
        previous.Focus();
        return true;
    }

    public void ShowPage(int page)
    {
        if (!isActiveAndEnabled || _panel == null || page < NoPage || page > InventoryPage)
        {
            return;
        }

        if (_page != page)
        {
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
        _researchNavigation.EnableInClassList("overview-selected", research);
        _taskNavigation.EnableInClassList("overview-selected", tasks);
        _inventoryNavigation.EnableInClassList("overview-selected", inventory);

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
    }

    public override void Refresh()
    {
        if (_page == InventoryPage)
        {
            _inventory?.Refresh();
        }
    }

    private void RenderResearch()
    {
        if (_page != ResearchPage)
        {
            return;
        }

        _active.text = _research.Ready ? _research.ActiveText : "연구 설정 준비 중";
        _researchFacilities.text = _research.FacilityText;
        PlanetMinerUi.Show(_researchFacilities, _research.Ready);
        _feedback.text = _research.Feedback;
        PlanetMinerUi.Show(_feedback, !string.IsNullOrEmpty(_research.Feedback));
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
        RenderResearchDetails(_research.Ready ? _research.Find(_research.ViewedId) : null);
    }

    private void RenderResearchDetails(ResearchUiNode selected)
    {
        PlanetMinerUi.Show(_selectionHint, _research.Ready && selected == null);
        PlanetMinerUi.Show(_researchDetails, selected != null);
        PlanetMinerUi.Show(_start, _research.Ready);
        _start.SetEnabled(selected != null && selected.Available && !selected.Active && !_research.HasPendingSelection);
        _start.text = selected != null && selected.Available && !selected.Active && _research.ActiveId != 0
            ? "이 연구로 변경" : "연구 시작";
        _researchActionHint.text = ResearchActionHint(selected);
        PlanetMinerUi.Show(_researchActionHint, !string.IsNullOrEmpty(_researchActionHint.text));
        if (selected == null)
        {
            return;
        }

        _researchName.text = selected.Name;
        _researchProgress.text = $"전역 진척 {selected.Progress:0.##} / {selected.RequiredProgress:0.##}점";
        _description.text = selected.Description;
        RenderMaterials(selected);
        _rewards.text = selected.Rewards;
        var prerequisites = new StringBuilder();
        foreach (int id in selected.Parents)
        {
            var parent = _research.Find(id);
            if (parent != null)
            {
                string scope = _nodeViews.ContainsKey(id) ? string.Empty : " / 다른 분야";
                prerequisites.AppendLine($"{parent.Name} / {(parent.Completed ? "완료" : "미완료")}{scope}");
            }
        }
        _prerequisites.text = prerequisites.Length == 0 ? "선행 연구 없음" : prerequisites.ToString().TrimEnd();
    }

    private string ResearchActionHint(ResearchUiNode selected)
    {
        if (!_research.Ready) return string.Empty;
        if (selected == null) return "시작할 연구를 선택하세요.";
        if (_research.HasPendingSelection) return string.Empty;
        if (selected.Completed) return "이미 완료한 연구입니다.";
        if (selected.Active) return "현재 활성 연구입니다.";
        if (!selected.Available) return "선행 연구를 먼저 완료하세요.";
        return _research.ActiveId != 0 ? "변경하면 전역 진척은 유지되고 시설별 주기는 초기화됩니다. 이미 사용한 재료는 반환되지 않습니다." : string.Empty;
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
        _materials.Add(MaterialRow("품목", "1주기 필요", "처음부터 계획 총량", "research-material-heading"));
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

        _filteredTasks.Clear();
        foreach (var row in _tasks.Rows)
        {
            bool matchesState = _taskStateIndex == 2 || (_taskStateIndex == 0 ? row.IsOngoing : !row.IsOngoing);
            if ((_taskKindIndex == 0 || row.Kind == _taskKinds[_taskKindIndex]) && matchesState)
            {
                _filteredTasks.Add(row);
            }
        }
        bool empty = _filteredTasks.Count == 0;
        bool hasTasks = _tasks.Rows.Count > 0;
        _noTasks.text = !_tasks.HasWorld ? "작업 월드 준비 중" :
            hasTasks ? "현재 필터에 해당하는 작업이 없습니다." : "등록된 작업이 없습니다. 건설로 공사를 시작하면 자재 운반이 여기에 표시됩니다.";
        _taskFeedback.text = _tasks.LastMessage;
        PlanetMinerUi.Show(_taskFeedback, !string.IsNullOrEmpty(_tasks.LastMessage) &&
            !_filteredTasks.Exists(row => row.Feedback == _tasks.LastMessage));
        PlanetMinerUi.Show(_taskFilters, hasTasks);
        PlanetMinerUi.Show(_noTasks, empty);
        _taskList.RefreshItems();
        _taskList.style.height = Mathf.Min(555f, _filteredTasks.Count * 128f);
        PlanetMinerUi.Show(_taskList, !empty);
    }

    private void OnDisable()
    {
        _page = NoPage;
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
            _rootObject.SetActive(false);
            UnityObjectLifecycleUtility.DestroyOwned(_rootObject);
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
        _filteredTasks.Clear();
    }

    private static VisualElement Element(string className, string name)
    {
        var element = new VisualElement { name = name, pickingMode = PickingMode.Ignore };
        element.AddToClassList(className);
        return element;
    }
}
