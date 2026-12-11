using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>선택 상세의 표시와 사용자 초안을 소유한다. 실물과 요청은 Controller를 통해 다룬다.</summary>
[RequireComponent(typeof(BuildingInfoController), typeof(WorldInputController))]
public sealed class BuildingInfoView : MonoBehaviour
{
    [SerializeField] private PanelSettings _panelSettings;
    private BuildingInfoController _controller;
    private WorldSelectionController _selection;
    private UIDocument _document;
    private BuildingSelectionOutline _outline;
    private VisualElement _panel;
    private ScrollView _content;
    private Label _title;
    private Label _selectionState;
    private Label _feedback;
    private VisualElement _facts;
    private VisualElement _progress;
    private ProgressBar _miningProgress;
    private ProgressBar _craftingProgress;
    private ProgressBar _fuelProgress;
    private DropdownField _area;
    private DropdownField _item;
    private IntegerField _quantity;
    private VisualElement _transport;
    private Label _exportQuantity;
    private Button _importItems;
    private Button _exportItems;
    private BuildingInfoSettingsView _settings;
    private BuildingInfoInventoryView _generalSlots;
    private BuildingInfoInventoryView _inputSlots;
    private BuildingInfoInventoryView _productSlots;
    private BuildingInfoInventoryView _droneSlots;
    private Label _stationCharging;
    private VisualElement _droneActions;
    private Button _dockDrone;
    private Button _undockDrone;
    private VisualElement _powerGrid;
    private VisualElement _powerMetrics;
    private Label _powerConnection;
    private Label _maximumGeneration;
    private Label _maximumConsumption;
    private Label _currentGeneration;
    private Label _currentConsumption;
    private Label _gridCoverage;
    private VisualElement _tasks;
    private readonly List<(Label Title, Label Text, VisualElement Root)> _factSections = new();
    private readonly List<(Label Text, Button Cancel)> _taskRows = new();
    private readonly List<DroneTransportAreaEnum> _areas = new();
    private readonly List<ItemTypeEnum> _transportItems = new();

    private void OnEnable()
    {
        if (_panelSettings == null)
        {
            Debug.LogError($"{nameof(BuildingInfoView)}: HUD 패널 설정 참조가 필요합니다.", this);
            return;
        }

        _controller = GetComponent<BuildingInfoController>();
        _selection = GetComponent<WorldSelectionController>();
        _document = PlanetMinerUi.CreateDocument(this, _panelSettings, "Selection details", 10);
        var root = _document.rootVisualElement;
        var styleSheet = Resources.Load<StyleSheet>("UI/BuildingSelection");
        if (styleSheet != null)
        {
            root.styleSheets.Add(styleSheet);
        }

        _panel = PlanetMinerUi.Panel("pm-selection", "selection-details");
        _panel.AddToClassList("pm-dock-right");
        root.Add(_panel);
        PlanetMinerDocking.RegisterSide(_panel);
        BuildHeader();
        var content = new ScrollView { name = "selection-content" };
        _content = content;
        content.AddToClassList("pm-selection__content");
        _panel.Add(content);

        _facts = new VisualElement { name = "selection-facts" };
        content.Add(_facts);
        _progress = AddSection(content, "작업 진행", "selection-progress");
        _miningProgress = AddProgressBar(_progress, "mining-progress");
        _craftingProgress = AddProgressBar(_progress, "crafting-progress");
        _fuelProgress = AddProgressBar(_progress, "fuel-progress");
        _fuelProgress.AddToClassList("pm-selection-progress--fuel");
        BuildPowerGrid(content);

        var catalog = new BuildingInfoItemCatalog();
        _settings = new BuildingInfoSettingsView(_controller, catalog);
        content.Add(_settings.Root);
        BuildInventory(content, catalog);
        BuildDroneActions(content);
        BuildTransport(content);
        _tasks = AddSection(content, "선택 대상의 작업", "selection-tasks");
        _feedback = PlanetMinerUi.Text(string.Empty, "pm-status", "feedback");
        _feedback.AddToClassList("pm-selection__text");
        _panel.Add(_feedback);
        _outline = new BuildingSelectionOutline();
        _controller.Changed += Render;
        _controller.SelectionChanged += ResetDraft;
        Render();
    }

    private void BuildHeader()
    {
        var header = new VisualElement { name = "selection-header" };
        header.AddToClassList("pm-selection__header");
        var heading = new VisualElement { name = "selection-heading" };
        heading.AddToClassList("pm-selection__heading");
        _title = PlanetMinerUi.Text(string.Empty, "pm-title", "title");
        _title.AddToClassList("pm-selection__text");
        _selectionState = PlanetMinerUi.Text(string.Empty, "pm-caption", "selection-state");
        heading.Add(_title);
        heading.Add(_selectionState);
        header.Add(heading);
        header.Add(PlanetMinerUi.Button("닫기", _selection.Clear, "pm-selection__close", "close-selection"));
        _panel.Add(header);
    }

    internal static VisualElement AddSection(VisualElement parent, string title, string name)
    {
        var section = PlanetMinerUi.Section(parent, title);
        section.name = name;
        section.AddToClassList("pm-selection-section");
        return section;
    }

    private static ProgressBar AddProgressBar(VisualElement parent, string name)
    {
        var bar = new ProgressBar { name = name, lowValue = 0f, highValue = 1f };
        bar.AddToClassList("pm-selection-progress");
        parent.Add(bar);
        return bar;
    }

    private static void RenderWorkProgress(ProgressBar bar, float? progress, string title)
    {
        PlanetMinerUi.Show(bar, progress.HasValue);
        if (progress.HasValue)
        {
            bar.value = Mathf.Clamp01(progress.Value);
            bar.title = $"{title}  {Mathf.RoundToInt(bar.value * 100f)}%";
        }
    }

    private void RenderProgress()
    {
        var fuel = _controller.FuelProgress;
        PlanetMinerUi.Show(_progress, _controller.MiningProgress.HasValue || _controller.CraftingProgress.HasValue || fuel.HasValue);
        RenderWorkProgress(_miningProgress, _controller.MiningProgress, "채굴 주기");
        RenderWorkProgress(_craftingProgress, _controller.CraftingProgress, "제작 주기");
        PlanetMinerUi.Show(_fuelProgress, fuel.HasValue);
        if (fuel.HasValue)
        {
            float capacity = fuel.Value.ActiveFuelCapacity;
            float remaining = fuel.Value.RemainingEnergy;
            _fuelProgress.value = capacity > 0f ? Mathf.Clamp01(remaining / capacity) : 0f;
            _fuelProgress.title = capacity > 0f ? $"연료  {remaining:0.##} / {capacity:0.##} 에너지" : "활성 연료 없음";
        }
    }

    private void BuildInventory(VisualElement parent, BuildingInfoItemCatalog catalog)
    {
        _generalSlots = new BuildingInfoInventoryView(catalog, "일반 보관", "storage-slots");
        _inputSlots = new BuildingInfoInventoryView(catalog, "투입 재고", "input-slots");
        _productSlots = new BuildingInfoInventoryView(catalog, "생산품 보관", "product-slots");
        _droneSlots = new BuildingInfoInventoryView(catalog, "드론 전용 보관", "drone-slots", _controller.ActivateStoredDrone);
        parent.Add(_generalSlots.Root);
        parent.Add(_inputSlots.Root);
        parent.Add(_productSlots.Root);
        parent.Add(_droneSlots.Root);
        _stationCharging = PlanetMinerUi.Text(string.Empty, "pm-selection__text", "station-charging");
        parent.Add(_stationCharging);
    }

    private void BuildDroneActions(VisualElement parent)
    {
        _droneActions = new VisualElement { name = "selected-drone-actions" };
        _droneActions.AddToClassList("pm-row");
        _droneActions.AddToClassList("pm-wrap");
        _dockDrone = PlanetMinerUi.Button("정박", () => _controller.RequestDroneStation(DroneStationOperation.Dock));
        _undockDrone = PlanetMinerUi.Button("정박 해제", () => _controller.RequestDroneStation(DroneStationOperation.Activate));
        _droneActions.Add(_dockDrone);
        _droneActions.Add(_undockDrone);
        _droneActions.Add(PlanetMinerUi.Button("수납", () => _controller.RequestDroneStation(DroneStationOperation.Store)));
        parent.Add(_droneActions);
    }

    private void BuildPowerGrid(VisualElement parent)
    {
        _powerGrid = AddSection(parent, "전력망", "power-grid-summary");
        _powerConnection = PlanetMinerUi.Text(string.Empty, "pm-status", "power-grid-status");
        _powerGrid.Add(_powerConnection);
        _powerMetrics = BuildingInfoItemTile.NewGrid("power-grid-metrics");
        _maximumGeneration = AddPowerMetric(_powerMetrics, "최대 생산", "power-max-generation");
        _maximumConsumption = AddPowerMetric(_powerMetrics, "최대 소비", "power-max-consumption");
        _currentGeneration = AddPowerMetric(_powerMetrics, "현재 생산", "power-current-generation");
        _currentConsumption = AddPowerMetric(_powerMetrics, "현재 소비", "power-current-consumption");
        _gridCoverage = AddPowerMetric(_powerMetrics, "수요 충족", "power-grid-coverage");
        _powerGrid.Add(_powerMetrics);
    }

    private static Label AddPowerMetric(VisualElement parent, string caption, string name)
    {
        var box = new VisualElement();
        box.AddToClassList("pm-selection-metric");
        box.Add(PlanetMinerUi.Text(caption, "pm-caption"));
        var value = PlanetMinerUi.Text(string.Empty, "pm-selection-metric__value", name);
        box.Add(value);
        parent.Add(box);
        return value;
    }

    private void RenderPowerGrid()
    {
        PlanetMinerUi.Show(_powerGrid, _controller.HasPowerGridSection);
        if (!_controller.HasPowerGridSection)
        {
            return;
        }

        var grid = _controller.GridDisplay;
        _powerConnection.text = grid.IsConnected ? "전력망 연결됨" : "전력망 미연결";
        PlanetMinerUi.Show(_powerMetrics, grid.IsConnected);
        _maximumGeneration.text = grid.HasConfiguration ? $"{grid.MaximumGeneration:0.##} 에너지/초" : "설정 준비 중";
        PlanetMinerUi.Show(_maximumConsumption.parent, _controller.IsMainFacility);
        _maximumConsumption.text = grid.HasConfiguration ? $"{grid.MaximumConsumption:0.##} 에너지/초" : "설정 준비 중";
        _currentGeneration.text = grid.HasPowerSample ? $"{grid.CurrentGeneration:0.##} 에너지/초" : "측정 대기";
        _currentConsumption.text = grid.HasPowerSample ? $"{grid.CurrentConsumption:0.##} 에너지/초" : "측정 대기";
        _gridCoverage.text = !grid.HasPowerSample ? "측정 대기" :
            grid.RequestedEnergy > 0d ? $"{grid.AllocatedEnergy / grid.RequestedEnergy:P0}" : "현재 수요 없음";
    }

    private void BuildTransport(VisualElement parent)
    {
        _transport = AddSection(parent, "일회성 운반 요청", "selection-transport");
        _area = new DropdownField("영역") { name = "transport-area" };
        _item = new DropdownField("품목") { name = "transport-item" };
        _quantity = new IntegerField("수량") { value = 1, name = "transport-quantity" };
        _area.RegisterValueChangedCallback(OnTransportChanged);
        _item.RegisterValueChangedCallback(OnTransportChanged);
        _quantity.RegisterValueChangedCallback(OnTransportChanged);
        _transport.Add(_area);
        _transport.Add(_item);
        _transport.Add(_quantity);
        _exportQuantity = PlanetMinerUi.Text(string.Empty, "pm-caption", "transport-export-quantity");
        _transport.Add(_exportQuantity);
        var actions = new VisualElement { name = "transport-actions" };
        actions.AddToClassList("pm-row");
        _importItems = PlanetMinerUi.Button("반입 요청", () => SubmitTransport(DroneLogisticsTaskKindEnum.StorageImport), "pm-button--accent", "import-items");
        _exportItems = PlanetMinerUi.Button("반출 요청", () => SubmitTransport(DroneLogisticsTaskKindEnum.StorageExport), "pm-button--accent", "export-items");
        actions.Add(_importItems);
        actions.Add(_exportItems);
        _transport.Add(actions);
    }

    private void SubmitTransport(DroneLogisticsTaskKindEnum kind)
    {
        if (_area.index < 0 || _area.index >= _areas.Count || _item.index < 0 || _item.index >= _transportItems.Count || _quantity.value < 1)
        {
            return;
        }

        _controller.RequestTransport(kind, _areas[_area.index], _transportItems[_item.index], _quantity.value);
    }

    private void OnTransportChanged(EventBase change) => UpdateTransportButtons();

    private void UpdateTransportButtons()
    {
        bool hasChoice = _area.index >= 0 && _area.index < _areas.Count && _item.index >= 0 && _item.index < _transportItems.Count;
        bool valid = hasChoice && _quantity.value > 0;
        _importItems.SetEnabled(valid && _areas[_area.index] != DroneTransportAreaEnum.Product);
        _exportItems.SetEnabled(valid);
        int? available = hasChoice ? _controller.ReadExportAvailable(_areas[_area.index], _transportItems[_item.index]) : null;
        PlanetMinerUi.Show(_exportQuantity, available.HasValue);
        if (available.HasValue)
        {
            _exportQuantity.text = $"반출 대상 현재 재고  {available.Value}개";
        }
    }

    private void ResetDraft()
    {
        _settings.CloseEditors();
        _droneSlots.ResetSelection();
        _content.scrollOffset = Vector2.zero;
        _quantity.SetValueWithoutNotify(1);
        _area.index = _areas.Count > 0 ? 0 : -1;
        _item.index = _transportItems.Count > 0 ? 0 : -1;
        Render();
    }

    private void Render()
    {
        if (_controller.HasSelection)
        {
            _outline.Render(_selection.SelectedWorld, _selection.Selected);
        }
        else
        {
            _outline.Hide();
        }

        bool show = _controller.HasSelection && _controller.ShowSelectionDetails;
        PlanetMinerUi.Show(_panel, show);
        if (!show)
        {
            return;
        }

        _title.text = _controller.Title;
        _selectionState.text = _controller.SelectionState;
        PlanetMinerUi.Show(_selectionState, !string.IsNullOrEmpty(_selectionState.text));
        _feedback.text = _controller.Feedback;
        _feedback.EnableInClassList("pm-warning", _controller.IsFeedbackError);
        PlanetMinerUi.Show(_feedback, !string.IsNullOrEmpty(_feedback.text));
        RenderFacts();
        RenderProgress();
        RenderPowerGrid();
        _settings.Render();
        _generalSlots.Render(_controller.GeneralSlots);
        _inputSlots.Render(_controller.InputSlots, _controller.FuelProgress.HasValue ? "연료 투입 재고" : null);
        _productSlots.Render(_controller.ProductSlots);
        _droneSlots.Render(_controller.DroneSlots);
        _stationCharging.text = _controller.StationChargingSummary;
        PlanetMinerUi.Show(_stationCharging, !string.IsNullOrEmpty(_stationCharging.text));
        PlanetMinerUi.Show(_droneActions, _controller.HasDroneStationTarget);
        PlanetMinerUi.Show(_dockDrone, !_controller.IsSelectedDroneDocked);
        PlanetMinerUi.Show(_undockDrone, _controller.IsSelectedDroneDocked);
        RenderTransport();
        RenderTasks();
    }

    private void LateUpdate()
    {
        if (_panel != null && _controller.HasSelection && _controller.IsDroneSelected)
        {
            _outline.Render(_selection.SelectedWorld, _selection.Selected);
        }
    }

    private void RenderFacts()
    {
        var facts = _controller.Sections;
        while (_factSections.Count < facts.Count)
        {
            var section = new VisualElement();
            section.AddToClassList("pm-selection-section");
            var title = PlanetMinerUi.Text(string.Empty, "pm-selection-section__title");
            var text = PlanetMinerUi.Text(string.Empty, "pm-selection__text");
            section.Add(title);
            section.Add(text);
            _facts.Add(section);
            _factSections.Add((title, text, section));
        }

        for (int i = 0; i < _factSections.Count; i++)
        {
            var section = _factSections[i];
            PlanetMinerUi.Show(section.Root, i < facts.Count);
            if (i < facts.Count)
            {
                section.Root.name = facts[i].Name;
                section.Title.text = facts[i].Title;
                section.Text.name = facts[i].Name + "-details";
                section.Text.text = facts[i].Text;
            }
        }
    }

    private void RenderTransport()
    {
        var previousArea = _area.index >= 0 && _area.index < _areas.Count ? _areas[_area.index] : default;
        _areas.Clear();
        if (_controller.HasGeneralStorage) _areas.Add(DroneTransportAreaEnum.GeneralStorage);
        if (_controller.HasInput) _areas.Add(DroneTransportAreaEnum.Input);
        if (_controller.HasProductOutput) _areas.Add(DroneTransportAreaEnum.Product);

        PlanetMinerUi.Show(_transport, _areas.Count > 0);
        if (_area.choices.Count != _areas.Count || _areas.Exists(area => !_area.choices.Contains(BuildingInfoController.TransportAreaName(area))))
        {
            var labels = _areas.ConvertAll(BuildingInfoController.TransportAreaName);
            _area.choices = labels;
            _area.index = labels.Count > 0 ? Math.Max(0, _areas.IndexOf(previousArea)) : -1;
        }

        var items = _controller.ItemTypes;
        if (!SameChoices(_transportItems, items))
        {
            var selected = _item.index >= 0 && _item.index < _transportItems.Count ? _transportItems[_item.index] : default;
            _transportItems.Clear();
            _transportItems.AddRange(items);
            _item.choices = _transportItems.ConvertAll(BuildingInfoItemCatalog.GetName);
            _item.index = items.Count > 0 ? Math.Max(0, _transportItems.IndexOf(selected)) : -1;
        }
        UpdateTransportButtons();
    }

    private static bool SameChoices<T>(List<T> previous, List<T> current)
    {
        if (previous.Count != current.Count)
        {
            return false;
        }

        for (int i = 0; i < previous.Count; i++)
        {
            if (!EqualityComparer<T>.Default.Equals(previous[i], current[i]))
            {
                return false;
            }
        }
        return true;
    }

    private void RenderTasks()
    {
        var tasks = _controller.Tasks;
        PlanetMinerUi.Show(_tasks, tasks.Count > 0);
        while (_taskRows.Count < tasks.Count)
        {
            int index = _taskRows.Count;
            var row = new VisualElement { name = $"selection-task-{index}" };
            row.AddToClassList("pm-selection-task");
            var text = PlanetMinerUi.Text(string.Empty, "pm-selection-task__text");
            var cancel = PlanetMinerUi.Button("취소", () => CancelTaskAt(index), name: $"cancel-selection-task-{index}");
            row.Add(text);
            row.Add(cancel);
            _tasks.Add(row);
            _taskRows.Add((text, cancel));
        }

        for (int i = 0; i < _taskRows.Count; i++)
        {
            var row = _taskRows[i];
            PlanetMinerUi.Show(row.Text.parent, i < tasks.Count);
            if (i < tasks.Count)
            {
                row.Text.text = tasks[i].Text;
                PlanetMinerUi.Show(row.Cancel, tasks[i].CanCancel);
            }
        }
    }

    private void CancelTaskAt(int index)
    {
        if (index < _controller.Tasks.Count && _controller.Tasks[index].CanCancel)
        {
            _controller.CancelTask(_controller.Tasks[index].Task);
        }
    }

    private void OnDisable()
    {
        if (_controller != null)
        {
            _controller.Changed -= Render;
            _controller.SelectionChanged -= ResetDraft;
        }

        _area?.UnregisterValueChangedCallback(OnTransportChanged);
        _item?.UnregisterValueChangedCallback(OnTransportChanged);
        _quantity?.UnregisterValueChangedCallback(OnTransportChanged);
        _outline?.Dispose();
        _outline = null;
        if (_document != null)
        {
            _document.gameObject.SetActive(false);
            UnityObjectLifecycleUtility.DestroyOwned(_document.gameObject);
        }

        _document = null;
        _panel = null;
        _factSections.Clear();
        _taskRows.Clear();
        _areas.Clear();
        _transportItems.Clear();
    }
}
