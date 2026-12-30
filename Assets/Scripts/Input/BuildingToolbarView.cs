using System;
using System.Collections.Generic;
using System.Text;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

[DisallowMultipleComponent]
[RequireComponent(typeof(WorldConstructionController), typeof(WorldInputController))]
public sealed partial class BuildingToolbarView : PeriodicWorldView
{
    private sealed class CatalogCard
    {
        public Button Button;
        public Label Size;
        public Label Cost;
        public BuildingToolbarCategory Category;
        public int2 Footprint;
        public string DisplayName;
    }

    [SerializeField] private PanelSettings _panelSettings;
    private WorldConstructionController _tools;
    private WorldInputController _input;
    private WorldPowerOverlayView _powerOverlay;
    private WorldDroneCoverageView _droneCoverage;
    private GameObject _rootObject;
    private BuildingToolbarContent _content;
    private World _catalogWorld;
    private readonly Dictionary<int, CatalogCard> _cards = new();
    private VisualElement _buttons;
    private VisualElement _actions;
    private Label _status;
    private Label _preview;
    private Foldout _rejections;
    private Label _batchCost;
    private Label _operation;
    private Label _placementFeedback;
    private Label _settingsFeedback;
    private Button _openWork;
    private Label _power;
    private Label _drone;
    private Label _cellResource;
    private Button _copy;
    private Button _range;
    private int _catalogVersion = -1;
    private uint _settingsRevision;
    private int _highlightedBuildingId;
    private World _resourceWorld;
    private int2 _resourceCell;
    private World _previewWorld;
    private BuildingToolModeEnum _previewMode;
    private int _previewBuildingId;
    private bool _hasBatchRejections;
    private string _rotateKey;
    private string _idleHint;

    private void OnEnable()
    {
        if (_panelSettings == null)
        {
            Debug.LogError($"{nameof(BuildingToolbarView)}: HUD 패널 설정 참조가 필요합니다.", this);
            return;
        }

        _tools = GetComponent<WorldConstructionController>();
        _input = GetComponent<WorldInputController>();
        _powerOverlay = GetComponent<WorldPowerOverlayView>();
        _droneCoverage = GetComponent<WorldDroneCoverageView>();
        _content = new BuildingToolbarContent();
        var document = PlanetMinerUi.CreateDocument(this, _panelSettings, "Construction HUD", 0);
        _rootObject = document.gameObject;
        var root = document.rootVisualElement;
        var style = Resources.Load<StyleSheet>("UI/ConstructionHud");
        if (style != null)
        {
            root.styleSheets.Add(style);
        }

        BuildLayout(root);
        _tools.Changed += RefreshTool;
        _tools.SelectionPressed += SelectResource;
        _tools.RequestFeedback.Changed += RefreshOperation;
        _input.FrameReady += RefreshPointer;
        if (_powerOverlay != null)
        {
            _powerOverlay.StatusChanged += RefreshOverlays;
        }
        if (_droneCoverage != null)
        {
            _droneCoverage.StatusChanged += RefreshOverlays;
        }

        _catalogVersion = -1;
        _highlightedBuildingId = 0;
        Refresh();
        RefreshOverlays();
    }

    private void BuildLayout(VisualElement root)
    {
        var bar = PlanetMinerUi.Panel("pm-build", "construction-hud");
        bar.AddToClassList("pm-dock-bottom");
        root.Add(bar);
        _bar = bar;
        PlanetMinerDocking.RegisterBottom(bar);

        _status = PlanetMinerUi.Text(string.Empty, "pm-build__mode", "construction-mode");
        AddCatalogHeader(bar);

        _catalogBody = new VisualElement { name = "construction-catalog-body" };
        bar.Add(_catalogBody);
        _catalogBody.Add(_categoryRow);
        var catalog = _catalogScroll = new ScrollView(ScrollViewMode.Horizontal) { name = "unlocked-buildings" };
        catalog.AddToClassList("pm-build__catalog");
        catalog.horizontalScrollerVisibility = ScrollerVisibility.Auto;
        _catalogBody.Add(catalog);
        _buttons = new VisualElement { name = "building-candidates" };
        _buttons.AddToClassList("pm-build__cards");
        catalog.Add(_buttons);

        _controls = PlanetMinerUi.Panel("pm-build__controls", "construction-extra-controls");
        bar.Add(_controls);
        var controlsRow = new VisualElement { name = "construction-control-row" };
        controlsRow.AddToClassList("pm-wrap");
        _controls.Add(controlsRow);
        _actions = new VisualElement { name = "construction-actions", pickingMode = PickingMode.Ignore };
        _actions.AddToClassList("pm-wrap");
        _actions.AddToClassList("pm-build__actions");
        controlsRow.Add(_actions);

        _preview = PlanetMinerUi.Text(string.Empty, name: "placement-validation");
        _batchCost = PlanetMinerUi.Text(string.Empty, "pm-caption", "placement-materials");
        _batchCost.enableRichText = true;
        _operation = PlanetMinerUi.Text(string.Empty, "pm-status", "construction-feedback");
        _placementFeedback = PlanetMinerUi.Text(string.Empty, "pm-status", "placement-command-feedback");
        _settingsFeedback = PlanetMinerUi.Text(string.Empty, "pm-status", "settings-command-feedback");
        _openWork = PlanetMinerUi.Button("전체 작업 열기", () => GetComponent<SimulationOverviewView>()?.ShowPage(2),
            name: "open-range-work");

        var feedback = new VisualElement { name = "construction-feedback-row" };
        feedback.AddToClassList("pm-wrap");
        feedback.AddToClassList("pm-build__feedback");
        feedback.Add(_batchCost);
        feedback.Add(_operation);
        feedback.Add(_placementFeedback);
        feedback.Add(_settingsFeedback);
        feedback.Add(_openWork);
        bar.Add(feedback);

        _rejections = new Foldout { name = "placement-rejections", value = false };
        _rejections.AddToClassList("pm-build__rejections");
        _rejections.AddToClassList(WorldInputUiBlocker.BlockingUiClass);
        _rejections.RegisterValueChangedCallback(evt =>
        {
            if (evt.newValue) BuildRejectionRows();
            else
            {
                _tools.HighlightRejection(null);
                SetText(_currentRejection, string.Empty);
            }
        });
        _rejections.Add(PlanetMinerUi.Text("× 원인 / 점선 함께 보류", "pm-caption"));
        var rejectionList = _rejectionList = new ScrollView(ScrollViewMode.Vertical) { name = "placement-rejection-list" };
        rejectionList.AddToClassList("pm-build__rejection-list");
        rejectionList.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
        _rejections.Add(rejectionList);
        _currentRejection = PlanetMinerUi.Text(string.Empty, "pm-warning", "placement-rejection-current");
        _rejections.Add(_currentRejection);
        _popoverStack = new VisualElement { name = "construction-popovers", pickingMode = PickingMode.Ignore };
        _popoverStack.AddToClassList("pm-build__popovers");
        _popoverStack.Add(_rejections);
        bar.Add(_popoverStack);

        var worldFeedback = new VisualElement { name = "construction-world-feedback" };
        worldFeedback.AddToClassList("pm-wrap");
        controlsRow.Add(worldFeedback);
        BuildPointerAndRangeLayout(root, worldFeedback);
    }

    public override void Refresh()
    {
        if (_status == null)
        {
            return;
        }

        if (!ReferenceEquals(_catalogWorld, World.DefaultGameObjectInjectionWorld))
        {
            _tools.RefreshWorld();
        }
        RefreshTool();
        _content.RefreshStock(_catalogWorld);
        foreach (var card in _cards)
        {
            string cost = _content.DescribeCost(card.Key);
            if (card.Value.Cost.text != cost) card.Value.Cost.text = cost;
        }
        ReadTagOccluders();
        RefreshPointer(_input.CurrentFrame);
        RefreshSelectedResource();
    }

    private void RefreshTool()
    {
        if (_status == null)
        {
            return;
        }

        World world = World.DefaultGameObjectInjectionWorld;
        if (_catalogVersion != _tools.CatalogVersion || _settingsRevision != _input.SettingsRevision ||
            !ReferenceEquals(_catalogWorld, world))
        {
            RebuildCatalog(world);
        }

        RefreshMode();
        RefreshPreview();
        RefreshOperation();
    }

    private void RebuildCatalog(World world)
    {
        _catalogWorld = world;
        _catalogVersion = _tools.CatalogVersion;
        _settingsRevision = _input.SettingsRevision;
        var bindings = _input.GetRebindableBindings();
        _rotateKey = Key(bindings, "Rotate");
        _idleHint = DescribeIdleControls(Key(bindings, "SettingsModifier", string.Empty));
        _cards.Clear();
        _buttons.Clear();
        _actions.Clear();
        _content.ReadMaterials(world);
        _content.RefreshStock(world);

        int slot = 0;
        foreach (var entry in _tools.Catalog)
        {
            var config = entry.Config;
            int buildingId = config.BuildingId;
            string shortcut = config.IsUnlocked && ++slot <= 10 ? Key(bindings, "SelectSlot" + slot) : string.Empty;
            string displayName = PlanetMinerUiNames.Building(config.DisplayName.ToString());
            var button = PlanetMinerUi.Button(string.Empty, () =>
            {
                if (config.IsUnlocked) _tools.SelectBuilding(buildingId);
                else GetComponent<SimulationOverviewView>()?.ShowBuildingResearch(buildingId);
            },
                "pm-build__card", "building-" + buildingId);
            var texture = _content.GetTexture(buildingId);
            if (texture != null)
            {
                var image = new Image { name = "building-icon", image = texture, scaleMode = ScaleMode.ScaleToFit,
                    pickingMode = PickingMode.Ignore };
                image.AddToClassList("pm-build__icon");
                button.Add(image);
            }
            button.Add(PlanetMinerUi.Text(displayName, "pm-build__card-name", "building-name"));
            if (shortcut.Length > 0)
                button.Add(PlanetMinerUi.Text(shortcut, "pm-build__shortcut", "building-shortcut"));
            var size = PlanetMinerUi.Text(config.IsUnlocked ? DescribeFootprint(config.Footprint) : _content.DescribeResearchLock(config.RequiredResearch),
                "pm-build__size", "building-footprint");
            button.EnableInClassList("pm-build__card--locked", !config.IsUnlocked);
            var cost = PlanetMinerUi.Text(_content.DescribeCost(buildingId), "pm-build__cost", "building-materials");
            cost.enableRichText = true;
            button.Add(size);
            button.Add(cost);
            _buttons.Add(button);
            var card = new CatalogCard { Button = button, Footprint = config.Footprint, Size = size,
                DisplayName = displayName, Cost = cost, Category = BuildingToolbarContent.GetCategory(config) };
            button.RegisterCallback<FocusInEvent>(_ => ScrollToCard(card));
            PlanetMinerUi.AttachTooltip(button, () => "보유 수량은 공장의 일반 보관 재고입니다.");
            _cards.Add(buildingId, card);
        }
        SelectCategory(_category);

        _copy = AddAction("복사 " + Key(bindings, "Copy"), _tools.BeginCopyRange, "copy-area");
        _range = AddAction("범위 작업", _tools.BeginDemolitionRange, "work-area");
        _cancelTool.text = "취소 " + Key(bindings, "Cancel");
    }

    private Button AddAction(string text, Action click, string name)
    {
        var button = PlanetMinerUi.Button(text, click, name: name);
        _actions.Add(button);
        return button;
    }

    private string DescribeIdleControls(string modifier)
    {
        string hint = _input.HasFixedSecondaryClick ? "우클릭 드래그 철거" : string.Empty;
        if (modifier.Length > 0)
        {
            if (_input.HasFixedSecondaryClick) hint = JoinStatus(hint, $"{modifier}+우클릭 설정 복사");
            if (_input.HasFixedPrimaryClick) hint = JoinStatus(hint, $"{modifier}+좌클릭 붙여넣기");
        }
        return hint;
    }

    private void RefreshMode()
    {
        int buildingId = _tools.SelectedBuildingId;
        if (_highlightedBuildingId != buildingId && _cards.TryGetValue(_highlightedBuildingId, out var previous))
        {
            previous.Button.RemoveFromClassList("pm-button--accent");
            previous.Size.text = DescribeFootprint(previous.Footprint);
        }
        if (_cards.TryGetValue(buildingId, out var current))
        {
            if (_highlightedBuildingId != buildingId)
            {
                SelectCategory(current.Category);
                ScrollToCard(current);
            }
            current.Button.AddToClassList("pm-button--accent");
            string size = DescribeFootprint(_tools.SelectedFootprint);
            if (current.Size.text != size)
            {
                current.Size.text = size;
            }
        }
        _highlightedBuildingId = buildingId;
        _copy.EnableInClassList("pm-button--accent", _tools.Mode is BuildingToolModeEnum.CopyRange or BuildingToolModeEnum.Blueprint);
        _range.EnableInClassList("pm-button--accent", _tools.Mode == BuildingToolModeEnum.DemolitionRange);

        string active = _tools.Mode switch
        {
            BuildingToolModeEnum.Building => (current?.DisplayName ?? "설비") + " 배치 중",
            BuildingToolModeEnum.CopyRange => "복사 범위 선택 중",
            BuildingToolModeEnum.Blueprint => "복사한 배치 적용 중",
            BuildingToolModeEnum.DemolitionRange => "범위 작업 중",
            _ when _tools.HasSelectionRectangle => "놓으면 철거 요청",
            _ => "건설"
        };
        SetText(_activeTool, active);
        _cancelTool.SetEnabled(_tools.Mode != BuildingToolModeEnum.None);
        string mode = _tools.Mode switch
        {
            BuildingToolModeEnum.None => _idleHint,
            _ when !_input.HasFixedPrimaryClick => "좌클릭이 다른 조작에 지정됨",
            BuildingToolModeEnum.Building when _tools.HasTunnelTool => _tools.IsChoosingTunnelExit ? "② 출구 클릭" : "① 입구 클릭",
            BuildingToolModeEnum.Building => "좌클릭 배치 / 드래그 직선",
            BuildingToolModeEnum.CopyRange => "좌클릭 드래그",
            BuildingToolModeEnum.Blueprint => "좌클릭 배치",
            BuildingToolModeEnum.DemolitionRange => _tools.IsAdjustingRange ? "바꿀 모서리에서 좌클릭 드래그" : "좌클릭 드래그",
            _ => string.Empty
        };

        string hint = _tools.Mode != BuildingToolModeEnum.None && _input.HasFixedSecondaryClick ? " / 우클릭 해제" : string.Empty;
        if (_tools.CanSelectPipeFluid)
        {
            hint += $" / {_rotateKey} 유체 선택";
        }
        else if (_tools.CanRotate)
        {
            hint += $" / {_rotateKey} 회전";
        }
        if (!string.IsNullOrEmpty(_tools.PipeFluidSelection))
        {
            hint += " / 첫 연결 " + _tools.PipeFluidSelection;
        }

        _status.text = mode + hint;
        PlanetMinerUi.Show(_status, !_catalogCollapsed);
    }

    private void RefreshPreview()
    {
        var preview = _tools.Preview;
        // 목록은 같은 도구의 마지막 실패 후보를 보존한다. 커서 표시는 현재 후보만 표시한다.
        bool sameTool = _tools.isActiveAndEnabled && ReferenceEquals(_previewWorld, _catalogWorld) &&
            _previewMode == _tools.Mode && _previewBuildingId == _tools.SelectedBuildingId;
        if (!sameTool) ClearRejectionRows();

        int groundItems = 0;
        int beltRedirects = 0;
        int rejected = 0;
        int batchWithheld = 0;
        string firstRejection = string.Empty;
        foreach (var item in preview)
        {
            if (!item.Validation.IsValid)
            {
                var code = item.Validation.Code;
                if (code == PlacementValidationCode.BatchAllOrNothingRolledBack)
                {
                    batchWithheld++;
                    continue;
                }

                rejected++;
                if (firstRejection.Length == 0)
                    firstRejection = BuildingToolbarContent.DescribeRejection(code);
            }
            else if (item.Validation.HasGroundItems)
            {
                groundItems++;
            }
            if (item.Validation.Code == PlacementValidationCode.BeltUpgradeAllowed)
            {
                beltRedirects++;
            }
        }

        string text = _tools.PreviewIssue;
        bool hasRejection = rejected > 0 || batchWithheld > 0;
        bool warning = text.Length > 0 || hasRejection || groundItems > 0;
        if (text.Length == 0 && preview.Count > 0 && !hasRejection)
        {
            text = $"사전 검증 통과 / 후보 {preview.Count:N0}개";
        }
        if (rejected > 0)
        {
            text = JoinStatus(text, $"배치 불가 {rejected:N0}곳 / {firstRejection}");
        }
        if (batchWithheld > 0)
        {
            text = JoinStatus(text, $"묶음에서 함께 보류된 후보 {batchWithheld:N0}개");
        }
        if (groundItems > 0)
        {
            text = JoinStatus(text, $"바닥 아이템이 있는 후보 {groundItems:N0}개");
        }
        if (beltRedirects > 0)
        {
            text = JoinStatus(text, $"기존 벨트 방향 변경 {beltRedirects:N0}개");
        }
        _preview.EnableInClassList("pm-warning", warning);
        _preview.EnableInClassList("pm-status", !warning);
        _previewWorld = _catalogWorld;
        _previewMode = _tools.Mode;
        _previewBuildingId = _tools.SelectedBuildingId;
        SetText(_preview, DescribePointerCandidate(text));
        SetText(_batchCost, preview.Count > 1 ? "후보 자재 합계\n" + _content.DescribeBatchCost(preview) :
            _tools.Mode == BuildingToolModeEnum.Blueprint && preview.Count == 1
                ? "후보 자재\n" + _content.DescribeBatchCost(preview) : string.Empty);
        if (rejected > 0)
        {
            CaptureRejectionRows(preview, rejected);
        }
        PlanetMinerUi.Show(_rejections, _hasBatchRejections);
    }

    private string DescribeTunnel()
    {
        if (!_tools.IsChoosingTunnelExit)
        {
            return "지하 연결 / 입구 선택";
        }

        if (!_tools.HasTunnelPreview) return string.Empty;
        var segment = new UndergroundSegment(_tools.TunnelStart, _tools.TunnelEnd);
        if (!segment.IsStraight) return string.Empty;

        long gap = segment.Distance - 1;
        return gap <= _tools.TunnelMaximumGap
            ? $"{DirectionName(segment.Direction)} / 남은 거리 {_tools.TunnelMaximumGap - gap:N0}칸" : string.Empty;
    }

    private void RefreshOperation()
    {
        var feedback = _tools.RequestFeedback;
        string action = _tools.HasRangeConfirmation ? string.Empty : _tools.ActionFeedback;
        bool warning = _tools.HasActionWarning;
        if (feedback.HasRange)
        {
            string work = feedback.SiteCancellation.Submitted > 0
                ? DescribeRequests("공사 취소", "취소", feedback.SiteCancellation) : string.Empty;
            if (feedback.Demolition.Submitted > 0)
            {
                work = JoinStatus(work, DescribeRequests("철거 작업", "작업 생성", feedback.Demolition));
            }
            if (feedback.Recovery.Submitted > 0)
            {
                work = JoinStatus(work, DescribeRequests("바닥 아이템 회수 작업", "작업 생성", feedback.Recovery));
            }
            if (work.Length > 0 || !warning)
                action = JoinStatus(action, work.Length == 0 ? "최근 범위 / 접수할 대상 없음" : "최근 범위 / " + work);
            warning |= feedback.SiteCancellation.Unavailable > 0 || feedback.Demolition.Unavailable > 0 ||
                feedback.Recovery.Unavailable > 0;
        }
        _operation.EnableInClassList("pm-warning", warning);
        _operation.EnableInClassList("pm-status", !warning);
        SetText(_operation, action);
        _placementFeedback.EnableInClassList("pm-warning", feedback.PlacementRejected);
        SetText(_placementFeedback, feedback.PlacementMessage.Length > 0 && Time.unscaledTime <= feedback.PlacementVisibleUntil
            ? $"{feedback.PlacementTime} / 배치 {feedback.PlacementCount:N0}개 / {feedback.PlacementMessage}" : string.Empty);
        _settingsFeedback.EnableInClassList("pm-warning", feedback.SettingsRejected);
        SetText(_settingsFeedback, feedback.SettingsMessage.Length > 0 ? $"{feedback.SettingsTarget} / {feedback.SettingsMessage}" : string.Empty);
        PlanetMinerUi.Show(_openWork, GetComponent<SimulationOverviewView>() != null &&
            (feedback.Demolition.Accepted + feedback.Demolition.Existing + feedback.Recovery.Accepted + feedback.Recovery.Existing > 0));
        RefreshRange();
    }

    private static string DescribeRequests(string label, string accepted, BuildingToolRequestFeedback.RequestCounts counts)
    {
        var result = new StringBuilder(label).Append(" 요청 ").Append(counts.Submitted.ToString("N0")).Append("건 접수");
        AppendCount(result, accepted, counts.Accepted);
        AppendCount(result, "기존 작업 연결", counts.Existing);
        AppendCount(result, "처리 불가", counts.Unavailable);
        AppendCount(result, "응답 대기", counts.Waiting);
        return result.ToString();
    }

    private static void AppendCount(StringBuilder text, string label, int count)
    {
        if (count > 0)
        {
            text.Append(" / ").Append(label).Append(' ').Append(count.ToString("N0")).Append("건");
        }
    }

    private void RefreshOverlays()
    {
        RefreshOverlayLabels();
    }

    private static string DescribeFootprint(int2 footprint) => $"{footprint.x} × {footprint.y}칸";

    private static string JoinStatus(string text, string part) =>
        text.Length == 0 ? part : part.Length == 0 ? text : text + " / " + part;

    private static void SetText(Label label, string text)
    {
        if (label.text != text)
        {
            label.text = text;
        }
        PlanetMinerUi.Show(label, !string.IsNullOrEmpty(text));
    }

    private static string Key(WorldInputBindingDescriptor[] bindings, string action, string unbound = "미지정")
    {
        string actionName = "Construction/" + action;
        string modifier = string.Empty;
        foreach (var binding in bindings)
        {
            if (binding.ActionName != actionName)
            {
                continue;
            }
            string part = ShortKey(binding.EffectivePath);
            if (action == "Copy")
            {
                if (string.Equals(binding.Name, "modifier", StringComparison.OrdinalIgnoreCase))
                {
                    modifier = part;
                }
                else if (string.Equals(binding.Name, "button", StringComparison.OrdinalIgnoreCase))
                {
                    if (modifier.Length > 0 && part.Length > 0)
                    {
                        return modifier + "+" + part;
                    }
                    modifier = string.Empty;
                }
                continue;
            }
            if (part.Length > 0)
            {
                return part;
            }
        }
        return unbound;
    }

    private void OnDisable()
    {
        if (_tools != null)
        {
            _tools.Changed -= RefreshTool;
            _tools.SelectionPressed -= SelectResource;
            _tools.RequestFeedback.Changed -= RefreshOperation;
            _tools.CancelRangeConfirmation();
            _tools.HighlightRejection(null);
        }
        if (_powerOverlay != null)
        {
            _powerOverlay.StatusChanged -= RefreshOverlays;
        }
        if (_droneCoverage != null)
        {
            _droneCoverage.StatusChanged -= RefreshOverlays;
        }

        _cards.Clear();
        if (_input != null) _input.FrameReady -= RefreshPointer;
        ClearHudState();
        _status = null;
        _content = null;
        _catalogWorld = null;
        _resourceWorld = null;
        _previewWorld = null;
        _hasBatchRejections = false;
        if (_rootObject != null)
        {
            PlanetMinerUi.ReleaseDocument(_rootObject);
            _rootObject = null;
        }
    }
}
