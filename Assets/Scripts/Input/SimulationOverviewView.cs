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

        public ResearchNodeView(ResearchUiNode node, Action click)
        {
            Button = PlanetMinerUi.Button(string.Empty, click, "overview-research-node", "research-node-" + node.Id);
            Button.Add(PlanetMinerUi.Text(node.Name, "overview-row-title"));
            _state = PlanetMinerUi.Text(string.Empty, "pm-caption");
            Button.Add(_state);
        }

        public void Bind(ResearchUiNode node, bool selected)
        {
            _state.text = node.Completed ? "완료" : node.Active ? "진행 중" : node.Available ? "시작 가능" : "잠김";
            _state.EnableInClassList("pm-status", node.Completed || node.Active);
            Button.EnableInClassList("overview-research-node--active", node.Active);
            Button.EnableInClassList("overview-selected", selected);
        }
    }

    private sealed class TaskRowView : VisualElement
    {
        private readonly Label _title;
        private readonly Label _state;
        private readonly Label _target;
        private readonly Label _progress;
        private readonly Button _open;
        private Entity _task;

        public TaskRowView(Action<Entity> select)
        {
            AddToClassList("overview-task-row");
            pickingMode = PickingMode.Ignore;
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
            _open = PlanetMinerUi.Button("대상 보기", () => select(_task), name: "task-target-open");
            targetRow.Add(_target);
            targetRow.Add(_open);
            Add(targetRow);
        }

        public void Bind(in TaskOverviewController.Row row)
        {
            _task = row.Task;
            string kind = TaskOverviewController.KindName(row.Kind);
            _title.text = row.Item == ItemTypeEnum.None ? kind : $"{kind} / {BuildingInfoItemCatalog.GetName(row.Item)}";
            _state.text = row.Settling ? $"{TaskOverviewController.StateName(row.State)} / 화물 복구 또는 정산 중"
                : TaskOverviewController.StateName(row.State);
            _state.EnableInClassList("pm-warning", row.Settling);
            string workers = $"수행 드론 {row.WorkerCount:N0}기";
            _progress.text = string.IsNullOrEmpty(row.Progress) ? workers : $"{row.Progress} / {workers}";
            _target.text = row.Target;
            _open.text = row.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery ? "지점 선택" : "대상 보기";
            PlanetMinerUi.Show(_open, row.CanSelectTarget);
        }
    }

    [SerializeField] private PanelSettings _panelSettings;
    private ResearchPanelController _research;
    private TaskOverviewController _tasks;
    private GameObject _rootObject;
    private VisualElement _panel;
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
    private Label _active;
    private Label _selectionHint;
    private Label _researchName;
    private Label _description;
    private Label _prerequisites;
    private Label _materials;
    private Label _rewards;
    private Label _feedback;
    private Button _start;
    private ListView _taskList;
    private Label _noTasks;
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
    private readonly DroneLogisticsTaskStateEnum[] _taskStates =
    {
        DroneLogisticsTaskStateEnum.None,
        DroneLogisticsTaskStateEnum.Open,
        DroneLogisticsTaskStateEnum.ExecutionConfirmed,
        DroneLogisticsTaskStateEnum.Closed,
        DroneLogisticsTaskStateEnum.Cancelled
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
        var style = Resources.Load<StyleSheet>("UI/SimulationOverview");
        if (style != null)
        {
            root.styleSheets.Add(style);
        }

        BuildNavigation(root);
        _panel = PlanetMinerUi.Panel("pm-dock-left", "simulation-overview");
        _panel.AddToClassList("overview-panel");
        root.Add(_panel);
        PlanetMinerDocking.RegisterSide(_panel);
        BuildPanelHeader();
        BuildResearch();
        BuildTasks();
        _inventoryPage = Element("overview-page", "inventory-page");
        _inventory = new FactoryInventoryView(_inventoryPage);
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
    }

    private void BuildPanelHeader()
    {
        var header = Element("pm-row", "overview-header");
        _panelTitle = PlanetMinerUi.Text(string.Empty, "pm-title", "overview-title");
        _panelTitle.AddToClassList("overview-grow");
        header.Add(_panelTitle);
        header.Add(PlanetMinerUi.Button("닫기", () => ShowPage(NoPage), name: "close-overview"));
        _panel.Add(header);
    }

    private void BuildResearch()
    {
        _researchPage = Element("overview-page", "research-page");
        _panel.Add(_researchPage);
        _active = PlanetMinerUi.Text(string.Empty, "pm-status", "research-active");
        _active.AddToClassList("overview-summary");
        _researchPage.Add(_active);

        _roots = Element("pm-wrap", "research-roots");
        _roots.AddToClassList("overview-roots");
        _researchPage.Add(_roots);
        _graphScroll = new ScrollView(ScrollViewMode.VerticalAndHorizontal) { name = "research-graph-scroll" };
        _graphScroll.AddToClassList("overview-graph-scroll");
        _graph = new ResearchConnections();
        _graphScroll.Add(_graph);
        _researchPage.Add(_graphScroll);

        _selectionHint = PlanetMinerUi.Text("연구 노드를 선택하세요.", "pm-caption", "research-selection-hint");
        _researchPage.Add(_selectionHint);
        BuildResearchDetails();
        var actions = Element("pm-wrap", "research-actions");
        _start = PlanetMinerUi.Button("연구 시작", () => _research.StartViewed(), "pm-button--accent", "start-research");
        _feedback = PlanetMinerUi.Text(string.Empty, "pm-caption", "research-feedback");
        actions.Add(_start);
        actions.Add(_feedback);
        _researchPage.Add(actions);
    }

    private void BuildResearchDetails()
    {
        _researchDetails = new ScrollView { name = "research-detail" };
        _researchDetails.AddToClassList("overview-grow");
        _researchName = PlanetMinerUi.Text(string.Empty, "pm-section__title", "research-selection-name");
        _description = PlanetMinerUi.Text(string.Empty, name: "research-description");
        _researchDetails.Add(_researchName);
        _researchDetails.Add(_description);

        var prerequisites = PlanetMinerUi.Section(_researchDetails, "선행 연구");
        _prerequisites = PlanetMinerUi.Text(string.Empty, "pm-caption", "research-prerequisites");
        prerequisites.Add(_prerequisites);

        var materials = PlanetMinerUi.Section(_researchDetails, "요구 재료");
        _materials = PlanetMinerUi.Text(string.Empty, name: "research-materials");
        materials.Add(_materials);

        var rewards = PlanetMinerUi.Section(_researchDetails, "완료 보상");
        _rewards = PlanetMinerUi.Text(string.Empty, name: "research-rewards");
        rewards.Add(_rewards);
        _researchPage.Add(_researchDetails);
    }

    private void BuildTasks()
    {
        _taskPage = Element("overview-page", "task-page");
        var filters = Element("pm-wrap", "task-filters");
        var kinds = new List<string> { "모든 종류" };
        for (int i = 1; i < _taskKinds.Length; i++)
        {
            kinds.Add(TaskOverviewController.KindName(_taskKinds[i]));
        }
        var states = new List<string> { "모든 상태" };
        for (int i = 1; i < _taskStates.Length; i++)
        {
            states.Add(TaskOverviewController.StateName(_taskStates[i]));
        }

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
        filters.Add(kindFilter);
        filters.Add(stateFilter);
        _taskPage.Add(filters);

        _noTasks = PlanetMinerUi.Text(string.Empty, "pm-caption", "task-list-empty");
        _taskPage.Add(_noTasks);

        _taskList = new ListView
        {
            name = "task-list",
            itemsSource = _filteredTasks,
            makeItem = () => new TaskRowView(SelectTaskTarget),
            bindItem = (element, index) => ((TaskRowView)element).Bind(_filteredTasks[index]),
            selectionType = SelectionType.None,
            virtualizationMethod = CollectionVirtualizationMethod.DynamicHeight,
            fixedItemHeight = 80
        };
        _taskList.AddToClassList("overview-grow");
        _taskPage.Add(_taskList);
        _panel.Add(_taskPage);
    }

    private static DropdownField TaskFilter(string label, string name, List<string> choices)
    {
        var filter = new DropdownField(label, choices, 0) { name = name };
        filter.AddToClassList("overview-task-filter");
        return filter;
    }

    private void SelectTaskTarget(Entity task)
    {
        if (!_tasks.SelectTarget(task))
        {
            _tasks.Refresh();
        }
    }

    public void ShowPage(int page)
    {
        if (!isActiveAndEnabled || _panel == null || page < NoPage || page > InventoryPage)
        {
            return;
        }

        _page = page;
        bool research = page == ResearchPage;
        bool tasks = page == TaskPage;
        bool inventory = page == InventoryPage;
        _research.RefreshPeriodically = research;
        _tasks.RefreshPeriodically = tasks;
        PlanetMinerUi.Show(_panel, page != NoPage);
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
            pair.Value.Bind(_research.Find(pair.Key), pair.Key == _research.ViewedId);
        }
        RenderResearchDetails(_research.Ready ? _research.Find(_research.ViewedId) : null);
    }

    private void RenderResearchDetails(ResearchUiNode selected)
    {
        PlanetMinerUi.Show(_selectionHint, _research.Ready && selected == null);
        PlanetMinerUi.Show(_researchDetails, selected != null);
        PlanetMinerUi.Show(_start, selected != null);
        _start.SetEnabled(selected != null && selected.Available && !selected.Active);
        if (selected == null)
        {
            return;
        }

        _researchName.text = selected.Name;
        _description.text = selected.Description;
        _materials.text = selected.Materials;
        _rewards.text = selected.Rewards;
        var prerequisites = new StringBuilder();
        foreach (int id in selected.Parents)
        {
            var parent = _research.Find(id);
            if (parent != null)
            {
                prerequisites.AppendLine($"{parent.Name} / {(parent.Completed ? "완료" : "미완료")}");
            }
        }
        _prerequisites.text = prerequisites.Length == 0 ? "선행 연구 없음" : prerequisites.ToString().TrimEnd();
    }

    private void RebuildGraph()
    {
        _layoutVersion = _research.LayoutVersion;
        _roots.Clear();
        _graph.ClearGraph();
        _nodeViews.Clear();
        _roots.Add(PlanetMinerUi.Text("표시 루트", "pm-caption", "research-root-label"));
        foreach (var node in _research.Nodes)
        {
            int id = node.Id;
            var root = PlanetMinerUi.Button(node.Name, () => _research.SelectRoot(id), name: "research-root-" + id);
            root.EnableInClassList("overview-selected", id == _research.RootId);
            _roots.Add(root);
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

    private void RenderTasks()
    {
        if (_page != TaskPage)
        {
            return;
        }

        _filteredTasks.Clear();
        foreach (var row in _tasks.Rows)
        {
            if ((_taskKindIndex <= 0 || row.Kind == _taskKinds[_taskKindIndex]) &&
                (_taskStateIndex <= 0 || row.State == _taskStates[_taskStateIndex]))
            {
                _filteredTasks.Add(row);
            }
        }
        bool empty = _filteredTasks.Count == 0;
        _noTasks.text = !_tasks.HasWorld ? "작업 월드 준비 중" : "표시할 작업이 없습니다.";
        PlanetMinerUi.Show(_noTasks, empty);
        _taskList.RefreshItems();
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
        _panel = null;
        _graph?.ClearGraph();
        _graph = null;
        _graphScroll = null;
        _researchPage = null;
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
