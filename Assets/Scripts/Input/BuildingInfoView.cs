using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>선택 상세의 표시와 사용자 초안을 소유한다. 실물과 요청은 Controller를 통해 다룬다.</summary>
[RequireComponent(typeof(BuildingInfoController), typeof(WorldInputController))]
public sealed class BuildingInfoView : MonoBehaviour
{
    private const int ResearchOverviewPage = 1;

    private enum Page { Details, Storage, Transport, Tasks }

    [SerializeField] private PanelSettings _panelSettings;
    private BuildingInfoController _controller;
    private WorldSelectionController _selection;
    private Camera _camera;
    private UIDocument _document;
    private BuildingSelectionOutline _outline;
    private VisualElement _panel;
    private ScrollView _content;
    private VisualElement _navigation;
    private VisualElement _details;
    private VisualElement _storage;
    private Page _page;
    private Label _title;
    private Label _selectionState;
    private Label _siteMarker;
    private Label _feedback;
    private Label _workPower;
    private VisualElement _facts;
    private VisualElement _progress;
    private ProgressBar _miningProgress;
    private ProgressBar _craftingProgress;
    private ProgressBar _researchProgress;
    private ProgressBar _constructionProgress;
    private ProgressBar _batteryProgress;
    private ProgressBar _fuelProgress;
    private Label _fuelSummary;
    private DropdownField _transportDirection;
    private DropdownField _area;
    private DropdownField _item;
    private IntegerField _quantity;
    private VisualElement _transport;
    private Label _transportHint;
    private Button _submitTransport;
    private Button _less;
    private Button _more;
    private Button _maximum;
    private int _transportLimit;
    private bool _updatingTransport;
    private BuildingInfoSettingsView _settings;
    private BuildingInfoInventoryView _generalSlots;
    private BuildingInfoInventoryView _inputSlots;
    private BuildingInfoInventoryView _productSlots;
    private BuildingInfoInventoryView _droneSlots;
    private BuildingInfoInventoryView _craftingRequirements;
    private BuildingInfoInventoryView _constructionMaterials;
    private Button _cancelConstruction;
    private VisualElement _resumeSupplies;
    private readonly Dictionary<ItemTypeEnum, Button> _resumeButtons = new();
    private Button _openResearch;
    private Label _stationCharging;
    private VisualElement _droneActions;
    private Button _dockDrone;
    private Button _undockDrone;
    private Button _storeDrone;
    private Label _droneActionHint;
    private VisualElement _powerGrid;
    private VisualElement _powerMetrics;
    private Label _powerParticipants;
    private Label _powerConnection;
    private Label _maximumGeneration;
    private Label _maximumConsumption;
    private Label _gridCoverage;
    private Label _powerFlow;
    private Button _powerDetails;
    private bool _powerExpanded;
    private VisualElement _fluidDetails;
    private VisualElement _routing;
    private VisualElement _tasks;
    private readonly List<(Label Title, Label Text, VisualElement Root)> _factSections = new();
    private readonly List<(Label Text, Button Cancel)> _taskRows = new();
    private readonly List<DroneTransportAreaEnum> _areas = new();
    private readonly List<DroneTransportAreaEnum> _availableAreas = new();
    private readonly List<ItemTypeEnum> _transportItems = new();
    private readonly List<ItemTypeEnum> _availableItems = new();
    private readonly List<(Label Status, ProgressBar Level)> _fluidMeters = new();
    private readonly Dictionary<DirectionEnum, Label> _routingPorts = new();
    private readonly Dictionary<Page, Button> _tabs = new();

    private void OnEnable()
    {
        if (_panelSettings == null)
        {
            Debug.LogError($"{nameof(BuildingInfoView)}: HUD 패널 설정 참조가 필요합니다.", this);
            return;
        }

        _controller = GetComponent<BuildingInfoController>();
        _selection = GetComponent<WorldSelectionController>();
        _camera = GetComponent<Camera>();
        _document = PlanetMinerUi.CreateDocument(this, _panelSettings, "Selection details", 10);
        var root = _document.rootVisualElement;
        var styleSheet = Resources.Load<StyleSheet>("UI/BuildingSelection");
        if (styleSheet != null)
        {
            root.styleSheets.Add(styleSheet);
        }

        _siteMarker = PlanetMinerUi.Text(string.Empty, "pm-selection-site-marker", "selected-site-marker");
        root.Add(_siteMarker);

        var dock = new VisualElement { name = "selection-dock", pickingMode = PickingMode.Ignore };
        dock.AddToClassList("pm-dock-right");
        dock.AddToClassList("pm-selection-dock");
        root.Add(dock);
        PlanetMinerDocking.RegisterSide(dock);

        _panel = PlanetMinerUi.Panel("pm-selection", "selection-details");
        dock.Add(_panel);
        BuildHeader();
        BuildNavigation();
        var content = new ScrollView { name = "selection-content" };
        _content = content;
        content.AddToClassList("pm-selection__content");
        _panel.Add(content);

        _details = new VisualElement { name = "selection-detail-page" };
        content.Add(_details);
        _facts = new VisualElement { name = "selection-facts" };
        _details.Add(_facts);
        _workPower = PlanetMinerUi.Text(string.Empty, "pm-selection__badge", "work-power-status");
        _facts.Add(_workPower);
        _progress = AddSection(_details, null, "selection-progress");
        _miningProgress = AddProgressBar(_progress, "mining-progress");
        _craftingProgress = AddProgressBar(_progress, "crafting-progress");
        _researchProgress = AddProgressBar(_progress, "research-progress");
        _constructionProgress = AddProgressBar(_progress, "construction-progress");
        _batteryProgress = AddProgressBar(_progress, "drone-battery");
        _openResearch = PlanetMinerUi.Button("연구 열기", OpenResearch, "pm-button--accent", "open-facility-research");
        _details.Add(_openResearch);
        BuildPowerGrid(_details);
        BuildRouting(_details);
        _fluidDetails = AddSection(_details, "연결망", "fluid-networks");

        var catalog = new BuildingInfoItemCatalog();
        _settings = new BuildingInfoSettingsView(_controller, catalog);
        _settings.EditorChanged += RenderPage;
        _details.Add(_settings.Entry);
        _storage = new VisualElement { name = "selection-storage-page" };
        content.Add(_storage);
        BuildInventory(catalog);
        BuildDroneActions(_details);
        BuildTransport(content);
        _tasks = AddSection(content, "선택 대상의 작업", "selection-tasks");
        _panel.Add(_settings.Root);
        _feedback = PlanetMinerUi.Text(string.Empty, "pm-status", "feedback");
        _feedback.AddToClassList("pm-selection__text");
        _panel.Add(_feedback);
        _outline = new BuildingSelectionOutline();
        _controller.Changed += Render;
        _controller.SelectionChanged += ResetDraft;
        PlanetMinerUi.RegisterBackHandler(this, root, PlanetMinerBackStage.Editor, TryCloseEditor);
        PlanetMinerUi.RegisterBackHandler(this, root, PlanetMinerBackStage.Selection, TryClearSelection);
        ResetDraft();
    }

    private void BuildHeader()
    {
        var header = new VisualElement { name = "selection-header" };
        header.AddToClassList("pm-selection__header");
        var titleRow = new VisualElement();
        titleRow.AddToClassList("pm-selection__title-row");
        _title = PlanetMinerUi.Text(string.Empty, "pm-title", "title");
        _title.AddToClassList("pm-selection__heading");
        titleRow.Add(_title);
        titleRow.Add(PlanetMinerUi.Button("닫기", _selection.Clear, "pm-selection__close", "close-selection"));
        header.Add(titleRow);
        _selectionState = PlanetMinerUi.Text(string.Empty, "pm-selection__badge", "selection-state");
        header.Add(_selectionState);
        _panel.Add(header);
    }

    private void BuildNavigation()
    {
        _navigation = new VisualElement { name = "selection-navigation" };
        _navigation.AddToClassList("pm-row");
        AddPageButton(Page.Details, "상세", "selection-tab-details");
        AddPageButton(Page.Storage, "보관", "selection-tab-storage");
        AddPageButton(Page.Transport, "운반", "selection-tab-transport");
        AddPageButton(Page.Tasks, "작업", "selection-tab-tasks");
        _panel.Add(_navigation);
    }

    private void AddPageButton(Page page, string label, string name)
    {
        var button = PlanetMinerUi.Button(label, () =>
        {
            _page = page;
            _content.scrollOffset = Vector2.zero;
            RenderPage();
        }, "pm-selection__tab", name);
        _tabs.Add(page, button);
        _navigation.Add(button);
    }

    private Page DefaultPage() => _controller.IsMainFacility && _controller.GeneralSlots.Count > 0 ? Page.Storage : Page.Details;

    private bool IsAvailable(Page page) => page switch
    {
        Page.Storage => _controller.GeneralSlots.Count > 0,
        Page.Transport => _controller.HasGeneralStorage || _controller.HasInput || _controller.HasProductOutput,
        Page.Tasks => _controller.Tasks.Count > 0,
        _ => true
    };

    private void RenderPage()
    {
        if (!IsAvailable(_page))
        {
            _page = DefaultPage();
        }
        bool editing = _settings.IsOpen;
        PlanetMinerUi.Show(_navigation, !editing && (IsAvailable(Page.Storage) || IsAvailable(Page.Transport) || IsAvailable(Page.Tasks)));
        PlanetMinerUi.Show(_content, !editing);
        foreach (var tab in _tabs)
        {
            PlanetMinerUi.Show(tab.Value, IsAvailable(tab.Key));
            tab.Value.EnableInClassList("pm-button--selected", tab.Key == _page);
        }
        PlanetMinerUi.Show(_details, _page == Page.Details);
        PlanetMinerUi.Show(_storage, _page == Page.Storage);
        PlanetMinerUi.Show(_transport, _page == Page.Transport);
        PlanetMinerUi.Show(_tasks, _page == Page.Tasks);
    }

    private void OpenResearch() => GetComponent<SimulationOverviewView>()?.ShowPage(ResearchOverviewPage);

    internal bool TryHandleBack() => TryCloseEditor() || TryClearSelection();

    private bool TryCloseEditor() => _controller != null && _controller.HasSelection && _settings != null && _settings.TryCloseEditor();

    private bool TryClearSelection()
    {
        if (_selection == null || _selection.Selected == Unity.Entities.Entity.Null)
        {
            return false;
        }

        _selection.Clear();
        return true;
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
        var battery = _controller.DroneBattery;
        PlanetMinerUi.Show(_progress, _controller.MiningProgress.HasValue || _controller.CraftingProgress.HasValue ||
            _controller.ResearchProgress.HasValue || _controller.ConstructionProgress.HasValue || battery.HasValue);
        RenderWorkProgress(_miningProgress, _controller.MiningProgress, "채굴 주기");
        RenderWorkProgress(_craftingProgress, _controller.CraftingProgress, "제작 주기");
        RenderWorkProgress(_researchProgress, _controller.ResearchProgress, "연구 주기");
        RenderWorkProgress(_constructionProgress, _controller.ConstructionProgress, "자재 도착");
        PlanetMinerUi.Show(_batteryProgress, battery.HasValue);
        if (battery is { } charge)
        {
            _batteryProgress.value = charge.Maximum > 0f ? Mathf.Clamp01(charge.Current / charge.Maximum) : 0f;
            _batteryProgress.title = $"배터리  {charge.Current:0.##} / {charge.Maximum:0.##} 에너지";
        }
    }

    private void BuildInventory(BuildingInfoItemCatalog catalog)
    {
        _generalSlots = new BuildingInfoInventoryView(catalog, "일반 보관", "storage-slots", collapseEmpty: true);
        _inputSlots = new BuildingInfoInventoryView(catalog, "투입 재고", "input-slots", collapseEmpty: true);
        _productSlots = new BuildingInfoInventoryView(catalog, "생산품 보관", "product-slots", collapseEmpty: true);
        _droneSlots = new BuildingInfoInventoryView(catalog, "드론 전용 보관", "drone-slots", _controller.ActivateStoredDrone);
        _constructionMaterials = new BuildingInfoInventoryView(catalog, "도착 / 필요 자재", "construction-materials", showOccupancy: false);
        _craftingRequirements = new BuildingInfoInventoryView(catalog, "착수 재료 / 보유 대 필요", "crafting-requirements", showOccupancy: false);
        _storage.Add(_generalSlots.Root);
        _details.Add(_droneSlots.Root);
        _stationCharging = PlanetMinerUi.Text(string.Empty, "pm-selection__text", "station-charging");
        _details.Add(_stationCharging);
        _details.Add(_constructionMaterials.Root);
        _resumeSupplies = new VisualElement { name = "resume-supplies" };
        _details.Add(_resumeSupplies);
        _cancelConstruction = PlanetMinerUi.Button("공사 취소", _controller.CancelConstruction, "pm-button--danger", "cancel-construction");
        _details.Add(_cancelConstruction);
        _details.Add(_craftingRequirements.Root);
        _fuelSummary = PlanetMinerUi.Text(string.Empty, "pm-selection__badge", "fuel-generation-summary");
        _details.Add(_fuelSummary);
        _fuelProgress = AddProgressBar(_details, "fuel-progress");
        _fuelProgress.AddToClassList("pm-selection-progress--fuel");
        _details.Add(_inputSlots.Root);
        _details.Add(_productSlots.Root);
    }

    private void BuildDroneActions(VisualElement parent)
    {
        _droneActions = new VisualElement { name = "selected-drone-actions" };
        _droneActionHint = PlanetMinerUi.Text(string.Empty, "pm-selection__text", "drone-station-hint");
        _droneActions.Add(_droneActionHint);
        var buttons = new VisualElement();
        buttons.AddToClassList("pm-row");
        buttons.AddToClassList("pm-wrap");
        _dockDrone = PlanetMinerUi.Button("정박", () => _controller.RequestDroneStation(DroneStationOperation.Dock), name: "dock-drone");
        _undockDrone = PlanetMinerUi.Button("정박 해제", () => _controller.RequestDroneStation(DroneStationOperation.Activate), name: "undock-drone");
        _storeDrone = PlanetMinerUi.Button("수납", () => _controller.RequestDroneStation(DroneStationOperation.Store), name: "store-drone");
        PlanetMinerUi.AttachTooltip(_dockDrone, () => $"{_controller.DroneStationName}에서 충전을 위해 정박합니다. 화물과 배정은 유지합니다.");
        PlanetMinerUi.AttachTooltip(_undockDrone, () => $"{_controller.DroneStationName}의 정박을 해제합니다.");
        PlanetMinerUi.AttachTooltip(_storeDrone, () => $"{_controller.DroneStationName} 전용 보관에 드론 아이템 1개로 수납합니다.");
        buttons.Add(_dockDrone);
        buttons.Add(_undockDrone);
        buttons.Add(_storeDrone);
        _droneActions.Add(buttons);
        parent.Add(_droneActions);
    }

    private void RenderDroneActions()
    {
        PlanetMinerUi.Show(_droneActions, _controller.IsDroneSelected);
        if (!_controller.IsDroneSelected)
        {
            return;
        }
        bool atStation = _controller.HasDroneStationTarget;
        bool canDock = atStation && string.IsNullOrEmpty(_controller.DroneStationActionReason);
        _dockDrone.SetEnabled(canDock);
        _undockDrone.SetEnabled(canDock);
        _storeDrone.SetEnabled(atStation && string.IsNullOrEmpty(_controller.DroneStoreReason));
        PlanetMinerUi.Show(_dockDrone, !_controller.IsSelectedDroneDocked);
        PlanetMinerUi.Show(_undockDrone, _controller.IsSelectedDroneDocked);
        string controls = $"대상 / {_controller.DroneStationName}\n정박 후에는 기체가 유지됩니다. 수납하면 드론 아이템으로 돌아갑니다.";
        string reason = !string.IsNullOrEmpty(_controller.DroneStationActionReason) ? _controller.DroneStationActionReason : _controller.DroneStoreReason;
        _droneActionHint.text = !atStation ? reason : string.IsNullOrEmpty(reason) ? controls : $"{controls}\n{reason}";
    }

    private void RenderFuel()
    {
        var fuel = _controller.FuelProgress;
        PlanetMinerUi.Show(_fuelSummary, fuel.HasValue);
        if (!fuel.HasValue)
        {
            PlanetMinerUi.Show(_fuelProgress, false);
            return;
        }

        float capacity = fuel.Value.ActiveFuelCapacity;
        float remaining = fuel.Value.RemainingEnergy;
        bool hasActiveFuel = capacity > 0f && remaining > 0f;
        _fuelSummary.text = hasActiveFuel ? _controller.FuelGenerationSummary : $"{_controller.FuelGenerationSummary} / 활성 연료 없음";
        PlanetMinerUi.Show(_fuelProgress, hasActiveFuel);
        _fuelProgress.value = hasActiveFuel ? Mathf.Clamp01(remaining / capacity) : 0f;
        _fuelProgress.title = $"활성 연료 잔여량  {remaining:0.##} / {capacity:0.##} 에너지";
    }

    private void RenderFluid()
    {
        var networks = _controller.FluidNetworks;
        PlanetMinerUi.Show(_fluidDetails, networks.Count > 0);
        while (_fluidMeters.Count < networks.Count)
        {
            int index = _fluidMeters.Count;
            var status = PlanetMinerUi.Text(string.Empty, "pm-selection__badge", $"fluid-network-{index}-status");
            _fluidDetails.Add(status);
            _fluidMeters.Add((status, AddProgressBar(_fluidDetails, $"fluid-network-{index}-level")));
        }
        for (int index = 0; index < _fluidMeters.Count; index++)
        {
            var meter = _fluidMeters[index];
            bool present = index < networks.Count;
            PlanetMinerUi.Show(meter.Status, present);
            PlanetMinerUi.Show(meter.Level, present && networks[index].Capacity > 0d);
            if (present)
            {
                var network = networks[index];
                meter.Status.text = $"{network.Name} / {network.Status}";
                if (network.Capacity > 0d)
                {
                    meter.Level.value = Mathf.Clamp01((float)(network.Amount / network.Capacity));
                    meter.Level.title = $"망 전체  {network.Amount:0.##} / {network.Capacity:0.##} 유체 단위";
                }
            }
        }
    }

    private void BuildRouting(VisualElement parent)
    {
        _routing = new VisualElement { name = "selection-routing" };
        _routing.AddToClassList("pm-selection-routing");
        parent.Add(_routing);
        foreach (DirectionEnum side in new[] { DirectionEnum.Up, DirectionEnum.Left, DirectionEnum.Right, DirectionEnum.Down })
        {
            var port = PlanetMinerUi.Text(string.Empty, "pm-selection-routing__port", $"routing-port-{side.ToString().ToLowerInvariant()}");
            port.AddToClassList("pm-selection-routing__port--" + side.ToString().ToLowerInvariant());
            _routing.Add(port);
            _routingPorts.Add(side, port);
        }
        _routing.Add(PlanetMinerUi.Text("설비", "pm-selection-routing__center"));
    }

    private void RenderRouting()
    {
        var ports = _controller.RoutingPorts;
        PlanetMinerUi.Show(_routing, ports.Count > 0);
        foreach (var (side, input) in ports)
        {
            var arrow = input ? RoutingDirectionUtility.RotateQuarterTurns(side, RoutingDirectionUtility.OppositeQuarterTurns) : side;
            string glyph = arrow switch
            {
                DirectionEnum.Up => "↑",
                DirectionEnum.Right => "→",
                DirectionEnum.Down => "↓",
                _ => "←"
            };
            Label port = _routingPorts[side];
            port.text = $"{glyph} {(input ? "입력" : "출력")}";
            port.EnableInClassList("pm-selection-routing__port--input", input);
        }
    }

    private void BuildPowerGrid(VisualElement parent)
    {
        _powerGrid = AddSection(parent, "전력망", "power-grid-summary");
        _powerConnection = PlanetMinerUi.Text(string.Empty, "pm-status", "power-grid-status");
        _powerGrid.Add(_powerConnection);
        _powerFlow = PlanetMinerUi.Text(string.Empty, "pm-selection__text", "power-grid-flow");
        _powerGrid.Add(_powerFlow);
        _powerDetails = PlanetMinerUi.Button("전력망 한도 보기", TogglePowerDetails, name: "power-grid-details");
        _powerGrid.Add(_powerDetails);
        _powerMetrics = BuildingInfoItemTile.NewGrid("power-grid-metrics");
        _maximumGeneration = AddPowerMetric(_powerMetrics, "최대 생산", "power-max-generation");
        _maximumConsumption = AddPowerMetric(_powerMetrics, "최대 소비", "power-max-consumption");
        _gridCoverage = AddPowerMetric(_powerMetrics, "수요 충족 / 실제 소비", "power-grid-coverage");
        _powerGrid.Add(_powerMetrics);
        _powerParticipants = PlanetMinerUi.Text(string.Empty, "pm-selection__text", "power-grid-participants");
        _powerGrid.Add(_powerParticipants);
    }

    private void TogglePowerDetails()
    {
        _powerExpanded = !_powerExpanded;
        _controller.ShowPowerParticipants = _powerExpanded;
        _controller.Refresh();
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
        PlanetMinerUi.Show(_powerFlow, grid.IsConnected);
        PlanetMinerUi.Show(_powerDetails, grid.IsConnected);
        PlanetMinerUi.Show(_powerMetrics, grid.IsConnected && _powerExpanded);
        PlanetMinerUi.Show(_powerParticipants, grid.IsConnected && _powerExpanded && _controller.PowerParticipants.Count > 0);
        if (_powerExpanded)
        {
            _powerParticipants.text = string.Join("\n", _controller.PowerParticipants);
        }
        _powerDetails.text = _powerExpanded ? "전력망 한도 접기" : "전력망 한도 보기";
        _powerFlow.text = !grid.HasPowerSample || !grid.HasConfiguration ? "공급 / 수요 측정 대기" : grid.RequestedEnergy <= 0d
            ? $"공급 {grid.CurrentGeneration:0.##} 에너지/초 / 현재 수요 없음"
            : $"공급 {grid.CurrentGeneration:0.##} / 수요 {grid.CurrentDemand:0.##} 에너지/초";
        _maximumGeneration.text = grid.HasConfiguration ? $"{grid.MaximumGeneration:0.##} 에너지/초" : "설정 준비 중";
        _maximumConsumption.text = grid.HasConfiguration ? $"{grid.MaximumConsumption:0.##} 에너지/초" : "설정 준비 중";
        _gridCoverage.text = !grid.HasPowerSample ? "측정 대기" :
            grid.RequestedEnergy > 0d ? $"{grid.AllocatedEnergy / grid.RequestedEnergy:P0} / {grid.CurrentConsumption:0.##} 에너지/초" : "현재 수요 없음";
    }

    private void BuildTransport(VisualElement parent)
    {
        _transport = AddSection(parent, "일회성 운반", "selection-transport");
        _transportDirection = new DropdownField("방향", new List<string> { "반입", "반출" }, 0) { name = "transport-direction" };
        _area = new DropdownField("영역") { name = "transport-area" };
        _item = new DropdownField("품목") { name = "transport-item" };
        _quantity = new IntegerField("수량 (개)") { value = 1, name = "transport-quantity" };
        _transportDirection.RegisterValueChangedCallback(OnTransportChanged);
        _area.RegisterValueChangedCallback(OnTransportChanged);
        _item.RegisterValueChangedCallback(OnTransportChanged);
        _quantity.RegisterValueChangedCallback(OnTransportChanged);
        _transport.Add(_transportDirection);
        _transport.Add(_area);
        _transport.Add(_item);
        _transport.Add(_quantity);
        var quantityActions = new VisualElement { name = "transport-quantity-actions" };
        quantityActions.AddToClassList("pm-row");
        _less = PlanetMinerUi.Button("−1", () => ChangeTransportQuantity(-1), name: "transport-less");
        _more = PlanetMinerUi.Button("+1", () => ChangeTransportQuantity(1), name: "transport-more");
        _maximum = PlanetMinerUi.Button("최대", () => _quantity.value = _transportLimit, name: "transport-maximum");
        quantityActions.Add(_less);
        quantityActions.Add(_more);
        quantityActions.Add(_maximum);
        _transport.Add(quantityActions);
        _transportHint = PlanetMinerUi.Text(string.Empty, "pm-selection__text", "transport-hint");
        _transport.Add(_transportHint);
        _submitTransport = PlanetMinerUi.Button("반입 요청", SubmitTransport, "pm-button--accent", "submit-transport");
        _transport.Add(_submitTransport);
    }

    private DroneLogisticsTaskKindEnum TransportKind => _transportDirection.index == 1
        ? DroneLogisticsTaskKindEnum.StorageExport : DroneLogisticsTaskKindEnum.StorageImport;

    private void ChangeTransportQuantity(int change)
    {
        if (_transportLimit > 0)
        {
            _quantity.value = (int)Math.Clamp((long)_quantity.value + change, 1L, _transportLimit);
        }
    }

    private void SubmitTransport()
    {
        if (HasTransportChoice())
        {
            _controller.RequestTransport(TransportKind, _areas[_area.index], _transportItems[_item.index], _quantity.value);
        }
    }

    private void OnTransportChanged(EventBase change)
    {
        if (_updatingTransport)
        {
            return;
        }
        if (ReferenceEquals(change.target, _transportDirection) || ReferenceEquals(change.target, _area))
        {
            _quantity.SetValueWithoutNotify(1);
            RenderTransport(selectDefaults: true);
            return;
        }
        if (ReferenceEquals(change.target, _item))
        {
            _quantity.SetValueWithoutNotify(1);
        }
        UpdateTransportButtons();
    }

    private bool HasTransportChoice() => (uint)_area.index < (uint)_areas.Count && (uint)_item.index < (uint)_transportItems.Count;

    private void UpdateTransportButtons()
    {
        bool importing = TransportKind == DroneLogisticsTaskKindEnum.StorageImport;
        string unavailable = _areas.Count == 0 ? "이 방향으로 운반할 수 있는 영역이 없습니다." :
            _area.index < 0 ? "운반할 영역을 선택하세요." : _transportItems.Count > 0 ? "운반할 품목을 선택하세요." :
            importing ? "이 영역에서 현재 받는 품목이 없습니다." : "이 영역에 반출할 재고가 없습니다.";
        _transportLimit = HasTransportChoice()
            ? _controller.ReadTransportMaximum(TransportKind, _areas[_area.index], _transportItems[_item.index], out unavailable) : 0;
        bool hasLimit = _transportLimit > 0;
        int value = _quantity.value;
        bool valid = hasLimit && value >= 1 && value <= _transportLimit;
        _less.SetEnabled(hasLimit && value > 1);
        _more.SetEnabled(hasLimit && value < _transportLimit);
        _maximum.SetEnabled(hasLimit && value != _transportLimit);
        _quantity.SetEnabled(hasLimit);
        _submitTransport.text = importing ? "반입 요청" : "반출 요청";
        _submitTransport.SetEnabled(valid);
        _transportHint.text = !hasLimit ? unavailable : valid ? $"{(importing ? "현재 반입 공간" : "현재 반출 재고")} {_transportLimit}개 / 1~{_transportLimit}개 요청 가능"
            : $"수량을 1~{_transportLimit}개로 입력하세요.";
    }

    private void ResetDraft()
    {
        _settings.CloseEditors();
        _generalSlots.ResetSelection();
        _inputSlots.ResetSelection();
        _productSlots.ResetSelection();
        _droneSlots.ResetSelection();
        _powerExpanded = false;
        _controller.ShowPowerParticipants = false;
        _page = DefaultPage();
        _content.scrollOffset = Vector2.zero;
        _quantity.SetValueWithoutNotify(1);
        _updatingTransport = true;
        _transportDirection.index = _controller.HasGeneralStorage || _controller.HasInput ? 0 : 1;
        _area.index = -1;
        _item.index = -1;
        _updatingTransport = false;
        RenderTransport(selectDefaults: true);
        Render();
    }

    private void Render()
    {
        if (_controller.HasSelection)
        {
            _outline.Render(_selection.SelectedWorld, _selection.Selected, _controller.RoutingPorts);
        }
        else
        {
            _outline.Hide();
        }
        UpdateSiteMarker();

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
        _workPower.text = _controller.WorkPowerStatus;
        PlanetMinerUi.Show(_workPower, !string.IsNullOrEmpty(_workPower.text));
        RenderProgress();
        RenderPowerGrid();
        _settings.Render();
        _generalSlots.Render(_controller.GeneralSlots);
        _inputSlots.Render(_controller.InputSlots, _controller.FuelProgress.HasValue ? "연료 투입 재고" : null);
        _productSlots.Render(_controller.ProductSlots);
        _droneSlots.Render(_controller.DroneSlots);
        _constructionMaterials.Render(_controller.ConstructionMaterials);
        _craftingRequirements.Render(_controller.CraftingRequirements);
        PlanetMinerUi.Show(_inputSlots.Root, _controller.InputSlots.Count > 0 && (!_controller.IsResearchFacility || _controller.HasActiveResearch));
        PlanetMinerUi.Show(_productSlots.Root, _controller.ProductSlots.Count > 0 &&
            (!_controller.ProductSlots.TrueForAll(slot => slot.Quantity <= 0) || _controller.MiningProgress.HasValue || _controller.HasCrafting));
        PlanetMinerUi.Show(_openResearch, _controller.IsResearchFacility && !_controller.HasActiveResearch);
        RenderSupplyActions();
        PlanetMinerUi.Show(_cancelConstruction, _controller.CanCancelConstruction);
        RenderFuel();
        RenderFluid();
        RenderRouting();
        _stationCharging.text = _controller.StationChargingSummary;
        PlanetMinerUi.Show(_stationCharging, !string.IsNullOrEmpty(_stationCharging.text));
        RenderDroneActions();
        RenderTransport();
        RenderTasks();
        RenderPage();
    }

    private void LateUpdate()
    {
        if (_panel != null && _controller.HasSelection && _controller.IsDroneSelected)
        {
            _outline.Render(_selection.SelectedWorld, _selection.Selected);
        }
        if (_panel != null)
        {
            UpdateSiteMarker();
        }
    }

    private void RenderSupplyActions()
    {
        bool visible = _controller.CanCancelConstruction && _controller.StoppedSupplies.Count > 0;
        PlanetMinerUi.Show(_resumeSupplies, visible);
        if (!visible)
        {
            return;
        }

        foreach (var item in _controller.StoppedSupplies)
        {
            if (!_resumeButtons.ContainsKey(item))
            {
                var button = PlanetMinerUi.Button(string.Empty, () => _controller.ResumeSupply(item),
                    "pm-button--accent", $"resume-supply-{item}");
                _resumeButtons.Add(item, button);
                _resumeSupplies.Add(button);
            }
        }
        foreach (var pair in _resumeButtons)
        {
            bool stopped = _controller.StoppedSupplies.Contains(pair.Key);
            PlanetMinerUi.Show(pair.Value, stopped);
            if (stopped)
            {
                bool pending = _controller.IsSupplyResumePending(pair.Key);
                pair.Value.SetEnabled(!pending);
                pair.Value.text = BuildingInfoItemCatalog.GetName(pair.Key) + (pending ? " 공급 재개 요청 중" : " 공급 재개");
            }
        }
    }

    private void UpdateSiteMarker()
    {
        if (_camera == null || !_outline.SiteLabelAnchor.HasValue || _siteMarker.panel == null)
        {
            PlanetMinerUi.Show(_siteMarker, false);
            return;
        }

        Vector3 anchor = _outline.SiteLabelAnchor.Value;
        Vector3 viewport = _camera.WorldToViewportPoint(anchor);
        bool visible = viewport.z > 0f && viewport.x > 0f && viewport.x < 1f && viewport.y > 0f && viewport.y < 1f;
        PlanetMinerUi.Show(_siteMarker, visible);
        if (visible)
        {
            Vector2 point = RuntimePanelUtils.CameraTransformWorldToPanel(_siteMarker.panel, anchor, _camera);
            _siteMarker.style.left = point.x;
            _siteMarker.style.top = point.y - 6f;
            _siteMarker.text = _controller.ConstructionProgress is float progress ? $"{_controller.Title} / 자재 {progress:P0}" : _controller.Title;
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
            if (_factSections.Count == 0)
            {
                _facts.Insert(0, section);
            }
            else
            {
                _facts.Add(section);
            }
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

    private void RenderTransport(bool selectDefaults = false)
    {
        _updatingTransport = true;
        _availableAreas.Clear();
        if (_controller.HasGeneralStorage) _availableAreas.Add(DroneTransportAreaEnum.GeneralStorage);
        if (_controller.HasInput) _availableAreas.Add(DroneTransportAreaEnum.Input);
        if (_controller.HasProductOutput && TransportKind == DroneLogisticsTaskKindEnum.StorageExport)
            _availableAreas.Add(DroneTransportAreaEnum.Product);
        bool areaRemoved = SetChoices(_area, _areas, _availableAreas, BuildingInfoController.TransportAreaName, selectDefaults);

        _availableItems.Clear();
        if ((uint)_area.index < (uint)_areas.Count)
        {
            _controller.ReadTransportItems(TransportKind, _areas[_area.index], _availableItems);
        }
        bool itemRemoved = SetChoices(_item, _transportItems, _availableItems, BuildingInfoItemCatalog.GetName, selectDefaults);
        if (areaRemoved || itemRemoved)
        {
            _quantity.SetValueWithoutNotify(1);
        }
        _updatingTransport = false;
        UpdateTransportButtons();
    }

    private static bool SetChoices<T>(DropdownField field, List<T> values, List<T> available,
        Converter<T, string> label, bool selectDefault)
    {
        bool selectionRemoved = false;
        if (!SameChoices(values, available))
        {
            int currentIndex = field.index;
            bool wasSelected = (uint)currentIndex < (uint)values.Count;
            int match = wasSelected ? available.IndexOf(values[currentIndex]) : -1;
            selectionRemoved = wasSelected && match < 0;
            values.Clear();
            values.AddRange(available);
            field.choices = values.ConvertAll(label);
            field.index = match;
        }
        if (selectDefault && values.Count > 0 && field.index < 0)
        {
            field.index = 0;
        }
        field.SetEnabled(values.Count > 0);
        return selectionRemoved;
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
            _controller.ShowPowerParticipants = false;
            _controller.Changed -= Render;
            _controller.SelectionChanged -= ResetDraft;
        }

        if (_settings != null)
        {
            _settings.EditorChanged -= RenderPage;
        }
        _transportDirection?.UnregisterValueChangedCallback(OnTransportChanged);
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
        _resumeButtons.Clear();
        _factSections.Clear();
        _taskRows.Clear();
        _areas.Clear();
        _transportItems.Clear();
        _availableItems.Clear();
        _availableAreas.Clear();
        _fluidMeters.Clear();
        _routingPorts.Clear();
        _tabs.Clear();
    }
}
