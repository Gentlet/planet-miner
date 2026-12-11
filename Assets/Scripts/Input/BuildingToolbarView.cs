using System;
using System.Collections.Generic;
using System.Text;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

[DisallowMultipleComponent]
[RequireComponent(typeof(WorldConstructionController), typeof(WorldInputController))]
public sealed class BuildingToolbarView : PeriodicWorldView
{
    private sealed class CatalogCard
    {
        public Button Button;
        public Label Size;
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
    private readonly Dictionary<PlacementValidationCode, int> _rejectionCounts = new();
    private readonly StringBuilder _candidateDetails = new();
    private VisualElement _buttons;
    private VisualElement _actions;
    private Label _status;
    private Label _preview;
    private Foldout _rejections;
    private Label _rejectionDetails;
    private Label _batchCost;
    private Label _operation;
    private Label _placementFeedback;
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
    private string _previewMessage;
    private bool _hasBatchRejections;
    private string _rotateKey;
    private string _settingsModifierKey;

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
        _tools.RequestFeedback.Changed += RefreshOperation;
        if (_powerOverlay != null)
        {
            _powerOverlay.StatusChanged += RefreshOverlays;
        }
        if (_droneCoverage != null)
        {
            _droneCoverage.StatusChanged += RefreshOverlays;
        }

        _catalogVersion = -1;
        Refresh();
        RefreshOverlays();
    }

    private void BuildLayout(VisualElement root)
    {
        var bar = PlanetMinerUi.Panel("pm-build", "construction-hud");
        bar.AddToClassList("pm-dock-bottom");
        root.Add(bar);
        PlanetMinerDocking.RegisterBottom(bar);

        _status = PlanetMinerUi.Text(string.Empty, "pm-build__mode", "construction-mode");
        bar.Add(_status);

        var catalog = new ScrollView(ScrollViewMode.Horizontal) { name = "unlocked-buildings" };
        catalog.AddToClassList("pm-build__catalog");
        catalog.horizontalScrollerVisibility = ScrollerVisibility.Auto;
        bar.Add(catalog);
        _buttons = new VisualElement { name = "building-candidates" };
        _buttons.AddToClassList("pm-build__cards");
        catalog.Add(_buttons);

        _actions = new VisualElement { name = "construction-actions", pickingMode = PickingMode.Ignore };
        _actions.AddToClassList("pm-wrap");
        _actions.AddToClassList("pm-build__actions");
        bar.Add(_actions);

        _preview = PlanetMinerUi.Text(string.Empty, name: "placement-validation");
        _batchCost = PlanetMinerUi.Text(string.Empty, "pm-caption", "placement-materials");
        _operation = PlanetMinerUi.Text(string.Empty, "pm-status", "construction-feedback");
        _placementFeedback = PlanetMinerUi.Text(string.Empty, "pm-status", "placement-command-feedback");

        var feedback = new VisualElement { name = "construction-feedback-row" };
        feedback.AddToClassList("pm-wrap");
        feedback.AddToClassList("pm-build__feedback");
        feedback.Add(_preview);
        feedback.Add(_batchCost);
        feedback.Add(_operation);
        feedback.Add(_placementFeedback);
        bar.Add(feedback);

        _rejections = new Foldout { name = "placement-rejections", value = false };
        _rejections.AddToClassList("pm-build__rejections");
        var rejectionList = new ScrollView(ScrollViewMode.Vertical) { name = "placement-rejection-list" };
        rejectionList.AddToClassList("pm-build__rejection-list");
        _rejections.Add(rejectionList);
        _rejectionDetails = PlanetMinerUi.Text(string.Empty, "pm-warning", "placement-rejection-cells");
        rejectionList.Add(_rejectionDetails);
        bar.Add(_rejections);

        var worldFeedback = new VisualElement { name = "construction-world-feedback" };
        worldFeedback.AddToClassList("pm-wrap");
        bar.Add(worldFeedback);
        _power = AddReadout(worldFeedback, "power-feedback");
        _drone = AddReadout(worldFeedback, "drone-coverage-feedback");
        _cellResource = AddReadout(worldFeedback, "pointed-cell-resource");
    }

    private static Label AddReadout(VisualElement parent, string name)
    {
        var label = PlanetMinerUi.Text(string.Empty, "pm-status", name);
        label.AddToClassList("pm-build__readout");
        parent.Add(label);
        return label;
    }

    public override void Refresh()
    {
        if (_status == null)
        {
            return;
        }

        RefreshTool();
        _resourceWorld = World.DefaultGameObjectInjectionWorld;
        var frame = _input.CurrentFrame;
        _resourceCell = frame.GridCell;
        SetText(_cellResource, frame.HasWorldPosition
            ? BuildingToolbarContent.DescribeWorldResource(_resourceWorld, _resourceCell) : string.Empty);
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
        var frame = _input.CurrentFrame;
        if (!frame.HasWorldPosition || !_resourceCell.Equals(frame.GridCell) || !ReferenceEquals(_resourceWorld, world))
        {
            SetText(_cellResource, string.Empty);
        }
    }

    private void RebuildCatalog(World world)
    {
        _catalogWorld = world;
        _catalogVersion = _tools.CatalogVersion;
        _settingsRevision = _input.SettingsRevision;
        var bindings = _input.GetRebindableBindings();
        _rotateKey = Key(bindings, "Rotate");
        _settingsModifierKey = Key(bindings, "SettingsModifier");
        _cards.Clear();
        _buttons.Clear();
        _actions.Clear();
        _highlightedBuildingId = 0;
        _content.ReadMaterials(world);

        for (int i = 0; i < _tools.Catalog.Count; i++)
        {
            var config = _tools.Catalog[i].Config;
            int buildingId = config.BuildingId;
            string shortcut = i < 10 ? Key(bindings, "SelectSlot" + (i + 1)) + "  " : string.Empty;
            string displayName = PlanetMinerUiNames.Building(config.DisplayName.ToString());
            var button = PlanetMinerUi.Button(shortcut + displayName, () => _tools.SelectBuilding(buildingId),
                "pm-build__card", "building-" + buildingId);
            var texture = _content.GetTexture(buildingId);
            if (texture != null)
            {
                var image = new Image { name = "building-icon", image = texture, scaleMode = ScaleMode.ScaleToFit,
                    pickingMode = PickingMode.Ignore };
                image.AddToClassList("pm-build__icon");
                button.AddToClassList("pm-build__card--icon");
                button.Add(image);
            }
            var size = PlanetMinerUi.Text(DescribeFootprint(config.Footprint), "pm-build__size", "building-footprint");
            var cost = PlanetMinerUi.Text(_content.DescribeCost(buildingId), "pm-build__cost", "building-materials");
            button.Add(size);
            button.Add(cost);
            _buttons.Add(button);
            _cards.Add(buildingId, new CatalogCard { Button = button, Footprint = config.Footprint, Size = size,
                DisplayName = displayName });
        }

        _copy = AddAction(Key(bindings, "Copy") + "  범위 복사", _tools.BeginCopyRange, "copy-area");
        _range = AddAction("범위 작업", _tools.BeginDemolitionRange, "work-area");
        AddAction(Key(bindings, "Cancel") + "  해제", _tools.CancelTool, "cancel-tool");
    }

    private Button AddAction(string text, Action click, string name)
    {
        var button = PlanetMinerUi.Button(text, click, name: name);
        _actions.Add(button);
        return button;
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

        string mode = _tools.Mode switch
        {
            BuildingToolModeEnum.Building => "건설",
            BuildingToolModeEnum.CopyRange => "범위 복사 / 드래그로 건물 선택",
            BuildingToolModeEnum.Blueprint => "복사한 배치 붙여넣기 / 시작 셀 선택",
            BuildingToolModeEnum.DemolitionRange => "범위 작업 / 드래그로 현장 취소, 철거, 바닥 아이템 회수",
            _ => "건설 후보 선택 / 우클릭 드래그로 직선 취소 및 철거"
        };
        if (current != null)
        {
            mode += " / " + current.DisplayName;
        }

        string hint = _tools.Mode != BuildingToolModeEnum.None ? " / 우클릭 해제" : string.Empty;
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

        SetText(_status, mode + hint + $" / {_settingsModifierKey}+우/좌클릭 설정 복사/붙여넣기");
    }

    private void RefreshPreview()
    {
        const int MaximumDetailRows = 16;
        var preview = _tools.Preview;
        // HUD로 들어가면 월드 미리보기는 취소된다. 세부 사유는 같은 도구에서 직전 후보로 표시한다.
        if (preview.Count == 0 && _hasBatchRejections && !_input.CurrentFrame.HasWorldPosition &&
            _tools.isActiveAndEnabled && ReferenceEquals(_previewWorld, _catalogWorld) &&
            _previewMode == _tools.Mode && _previewBuildingId == _tools.SelectedBuildingId)
        {
            SetText(_preview, "최근 미리보기 / " + _previewMessage);
            return;
        }

        _rejectionCounts.Clear();
        _candidateDetails.Clear();
        int groundItems = 0;
        int beltRedirects = 0;
        int rejected = 0;
        int batchWithheld = 0;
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
                _rejectionCounts.TryGetValue(code, out int count);
                _rejectionCounts[code] = count + 1;
                if (rejected > MaximumDetailRows)
                {
                    continue;
                }

                var cell = item.Candidate.OriginPosition;
                if (_candidateDetails.Length > 0)
                {
                    _candidateDetails.AppendLine();
                }
                _candidateDetails.Append(cell.x).Append(", ").Append(cell.y).Append(" / ")
                    .Append(BuildingToolbarContent.DescribeRejection(code));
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
        if (_tools.HasTunnelTool)
        {
            if (text.Length == 0)
            {
                text = DescribeTunnel();
            }
        }
        else if (text.Length == 0 && preview.Count > 0 && !hasRejection)
        {
            text = $"사전 검증 통과 / 후보 {preview.Count:N0}개";
        }
        if (rejected > 0)
        {
            text = JoinStatus(text, $"배치 불가 원인 {rejected:N0}곳 / {DescribeRejections()}");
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
        _previewMessage = text;
        _previewWorld = _catalogWorld;
        _previewMode = _tools.Mode;
        _previewBuildingId = _tools.SelectedBuildingId;
        SetText(_preview, text);
        SetText(_batchCost, preview.Count > 1 ? "후보 자재 합계 / " + _content.DescribeBatchCost(preview) :
            _tools.Mode == BuildingToolModeEnum.Blueprint && preview.Count == 1
                ? "후보 자재 / " + _content.DescribeBatchCost(preview) : string.Empty);
        if (rejected > MaximumDetailRows)
        {
            _candidateDetails.AppendLine().Append($"상세 생략 {rejected - MaximumDetailRows:N0}곳");
        }
        SetText(_rejectionDetails, _candidateDetails.ToString());
        _rejections.text = $"배치 불가 원인 위치 {rejected:N0}곳";
        _hasBatchRejections = rejected > 0 && preview.Count > 1;
        PlanetMinerUi.Show(_rejections, _hasBatchRejections);
    }

    private string DescribeRejections()
    {
        string text = string.Empty;
        foreach (var group in _rejectionCounts)
        {
            string reason = BuildingToolbarContent.DescribeRejection(group.Key);
            text = JoinStatus(text, group.Value > 1 ? $"{reason} ({group.Value:N0}곳)" : reason);
        }
        return text;
    }

    private string DescribeTunnel()
    {
        if (!_tools.IsChoosingTunnelExit)
        {
            return "지하 연결 / 입구 선택";
        }

        string instruction = $"지하 연결 / 같은 행 또는 열에서 출구 선택 / 최대 {_tools.TunnelMaximumGap}칸";
        if (!_tools.HasTunnelPreview)
        {
            return instruction;
        }
        var segment = new UndergroundSegment(_tools.TunnelStart, _tools.TunnelEnd);
        return segment.IsStraight ? instruction + $" / 현재 {segment.Distance - 1:N0}칸" : instruction;
    }

    private void RefreshOperation()
    {
        var feedback = _tools.RequestFeedback;
        bool rangeMode = _tools.Mode is BuildingToolModeEnum.None or BuildingToolModeEnum.DemolitionRange;
        string action = _tools.ActionFeedback;
        bool warning = _tools.HasActionWarning;
        if (rangeMode && feedback.HasRange)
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
            action = JoinStatus(action, work.Length == 0 ? "범위에 요청할 대상이 없습니다" : work);
            warning |= feedback.SiteCancellation.Unavailable > 0 || feedback.Demolition.Unavailable > 0 ||
                feedback.Recovery.Unavailable > 0;
        }
        _operation.EnableInClassList("pm-warning", warning);
        _operation.EnableInClassList("pm-status", !warning);
        SetText(_operation, action);
        _placementFeedback.EnableInClassList("pm-warning", feedback.PlacementRejected);
        SetText(_placementFeedback, feedback.PlacementMessage.Length > 0 ? "최근 배치 요청 / " + feedback.PlacementMessage : string.Empty);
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
        SetText(_power, _powerOverlay != null ? _powerOverlay.Status : string.Empty);
        SetText(_drone, _droneCoverage != null ? _droneCoverage.Readout : string.Empty);
    }

    private static string DescribeFootprint(int2 footprint) => $"{footprint.x} × {footprint.y}칸";

    private static string JoinStatus(string text, string part) => text.Length == 0 ? part : text + " / " + part;

    private static void SetText(Label label, string text)
    {
        if (label.text != text)
        {
            label.text = text;
        }
        PlanetMinerUi.Show(label, !string.IsNullOrEmpty(text));
    }

    private static string Key(WorldInputBindingDescriptor[] bindings, string action)
    {
        string actionName = "Construction/" + action;
        string modifier = string.Empty;
        foreach (var binding in bindings)
        {
            if (binding.ActionName != actionName)
            {
                continue;
            }
            string part = string.IsNullOrEmpty(binding.EffectivePath) ? string.Empty :
                InputControlPath.ToHumanReadableString(binding.EffectivePath,
                    InputControlPath.HumanReadableStringOptions.OmitDevice);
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
        return "미지정";
    }

    private void OnDisable()
    {
        if (_tools != null)
        {
            _tools.Changed -= RefreshTool;
            _tools.RequestFeedback.Changed -= RefreshOperation;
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
        _status = null;
        _content = null;
        _catalogWorld = null;
        _resourceWorld = null;
        _previewWorld = null;
        _hasBatchRejections = false;
        if (_rootObject != null)
        {
            _rootObject.SetActive(false);
            UnityObjectLifecycleUtility.DestroyOwned(_rootObject);
            _rootObject = null;
        }
    }
}
