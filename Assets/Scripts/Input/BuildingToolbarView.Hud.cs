using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

public sealed partial class BuildingToolbarView
{
    private readonly Dictionary<BuildingToolbarCategory, Button> _categoryButtons = new();
    private readonly List<BuildingToolPreviewItem> _rejectionRows = new();
    private readonly List<BuildingToolPreviewItem> _nextRejectionRows = new();
    private ScrollView _catalogScroll;
    private ScrollView _rejectionList;
    private Label _currentRejection;
    private VisualElement _categoryRow;
    private VisualElement _hudRoot;
    private VisualElement _bar;
    private VisualElement _catalogBody;
    private VisualElement _controls;
    private VisualElement _popoverStack;
    private Label _activeTool;
    private Button _cancelTool;
    private Button _catalogToggle;
    private Button _moreControls;
    private bool _catalogCollapsed;
    private bool _extraControlsOpen;
    private VisualElement _confirmation;
    private GameObject _confirmationDocument;
    private Button _cancelRangeConfirmation;
    private Label _confirmationSummary;
    private Label _confirmationWarning;
    private Button _confirmRange;
    private VisualElement _rangeExclusionButtons;
    private VisualElement _confirmationExclusionButtons;
    private VisualElement _legend;
    private string _openLegend;
    private Label _rangeSummary;
    private Label _rangeReleaseHint;
    private Label _tunnelEntrance;
    private Label _selectedResourceLabel;
    private Label _fluid;
    private VisualElement _selectionTag;
    private Label _selectionTagName;
    private Label _selectionTagFallback;
    private readonly List<Label> _selectionStatuses = new();
    private WorldSelectionController _worldSelection;
    private World _tagNameWorld;
    private Entity _tagNameEntity;
    private string _tagName = string.Empty;
    private readonly List<VisualElement> _tagOccluders = new();
    private Camera _camera;
    private WorldFluidOverlayView _fluidOverlay;
    private BuildingToolbarCategory _category;
    private int _lastRejectedCount;
    private bool _resourcePointed;
    private float _resourceSince;
    private float _resourceNextRead;
    private string _resourceText = string.Empty;
    private int2? _selectedResource;

    private void AddCatalogHeader(VisualElement bar)
    {
        var header = new VisualElement();
        header.AddToClassList("pm-build__header");
        _activeTool = PlanetMinerUi.Text(string.Empty, "pm-build__active", "active-construction-tool");
        header.Add(_activeTool);
        header.Add(_status);
        _cancelTool = PlanetMinerUi.Button("취소", _tools.CancelTool, "pm-build__compact", "cancel-tool");
        header.Add(_cancelTool);
        _moreControls = PlanetMinerUi.Button("더 보기", () =>
        {
            _extraControlsOpen = !_extraControlsOpen;
            UpdateCatalogVisibility();
        }, "pm-build__compact", "construction-more");
        header.Add(_moreControls);
        _catalogToggle = PlanetMinerUi.Button("목록 접기", () =>
        {
            _catalogCollapsed = !_catalogCollapsed;
            _extraControlsOpen = false;
            UpdateCatalogVisibility();
            if (!_catalogCollapsed && _cards.TryGetValue(_tools.SelectedBuildingId, out var card))
            {
                ScrollToCard(card);
            }
        }, "pm-build__compact", "toggle-construction-catalog");
        header.Add(_catalogToggle);
        bar.Add(header);

        _categoryRow = new VisualElement { name = "construction-categories" };
        _categoryRow.AddToClassList("pm-wrap");
        _categoryRow.AddToClassList("pm-build__categories");
        foreach (BuildingToolbarCategory category in Enum.GetValues(typeof(BuildingToolbarCategory)))
        {
            var button = PlanetMinerUi.Button(BuildingToolbarContent.GetCategoryName(category), () => SelectCategory(category),
                "pm-build__compact", "construction-category-" + category);
            _categoryButtons.Add(category, button);
            _categoryRow.Add(button);
        }
        PlanetMinerUi.Show(_moreControls, false);
    }

    private void UpdateCatalogVisibility()
    {
        _bar.EnableInClassList("pm-build--folded", _catalogCollapsed);
        PlanetMinerUi.Show(_catalogBody, !_catalogCollapsed);
        PlanetMinerUi.Show(_status, !_catalogCollapsed);
        PlanetMinerUi.Show(_moreControls, _catalogCollapsed);
        if (_catalogCollapsed && _controls.parent != _popoverStack)
            _popoverStack.Add(_controls);
        else if (!_catalogCollapsed && _controls.parent != _bar)
            _bar.Insert(_bar.IndexOf(_catalogBody) + 1, _controls);
        PlanetMinerUi.Show(_controls, !_catalogCollapsed || _extraControlsOpen);
        _catalogToggle.text = _catalogCollapsed ? "목록 펼치기" : "목록 접기";
        _moreControls.text = _extraControlsOpen ? "도구 닫기" : "더 보기";
        UpdateCatalogWidth();
    }

    private void UpdateCatalogWidth()
    {
        int visibleCards = 0;
        foreach (var card in _cards.Values)
        {
            if (card.Category == _category) visibleCards++;
        }
        _catalogScroll.style.width = visibleCards * 224f;
        _bar.style.width = _catalogCollapsed ? 308f : Mathf.Max(550f, visibleCards * 224f + 24f);
    }

    private void SelectCategory(BuildingToolbarCategory category)
    {
        if (_category != category) _catalogScroll.scrollOffset = Vector2.zero;
        _category = category;
        foreach (var tab in _categoryButtons)
            tab.Value.EnableInClassList("pm-button--accent", tab.Key == category);
        foreach (var card in _cards.Values)
            PlanetMinerUi.Show(card.Button, card.Category == category);
        UpdateCatalogWidth();
    }

    private void ScrollToCard(CatalogCard card)
    {
        if (_catalogCollapsed) return;
        _catalogScroll.schedule.Execute(() =>
        {
            if (card.Button.parent != null && card.Category == _category)
                _catalogScroll.ScrollTo(card.Button);
        });
    }

    private void BuildPointerAndRangeLayout(VisualElement root, VisualElement layers)
    {
        _hudRoot = root;
        _camera = GetComponent<Camera>();
        _worldSelection = GetComponent<WorldSelectionController>();
        _fluidOverlay = GetComponent<WorldFluidOverlayView>();
        _preview.AddToClassList("pm-build__tag");
        root.Add(_preview);
        _cellResource = AddTag("pointed-cell-resource");
        _tunnelEntrance = AddTag("tunnel-entrance");
        _selectionTag = new VisualElement { name = "world-selection-tag", pickingMode = PickingMode.Ignore };
        _selectionTag.AddToClassList("pm-build__tag");
        _selectionTag.AddToClassList("pm-build__selection-tag");
        _selectionTagName = PlanetMinerUi.Text(string.Empty, "pm-build__selection-name", "world-selection-name");
        _selectionTag.Add(_selectionTagName);
        _power = AddSelectionStatus("power-feedback");
        _drone = AddSelectionStatus("drone-coverage-feedback");
        _fluid = AddSelectionStatus("fluid-feedback");
        _selectionTagFallback = PlanetMinerUi.Text("◈", null, "world-selection-icon");
        _selectionTag.Add(_selectionTagFallback);
        root.Add(_selectionTag);
        PlanetMinerUi.Show(_selectionTag, false);
        _power.AddToClassList("pm-build__power-tag");
        _drone.AddToClassList("pm-build__drone-tag");
        _fluid.AddToClassList("pm-build__fluid-tag");
        _rangeSummary = PlanetMinerUi.Text(string.Empty, "pm-status", "range-preview-summary");
        _rangeSummary.AddToClassList("pm-build__range-summary");
        _rangeReleaseHint = AddTag("range-release-hint");
        _bar.Add(_rangeSummary);
        _rangeExclusionButtons = new VisualElement { name = "range-exclusion-reasons" };
        _rangeExclusionButtons.AddToClassList("pm-wrap");
        _bar.Add(_rangeExclusionButtons);
        _legend = new VisualElement { name = "construction-layer-legend" };
        _legend.AddToClassList("pm-wrap");
        _legend.AddToClassList("pm-build__legend");
        _controls.Add(_legend);
        _selectedResourceLabel = PlanetMinerUi.Text(string.Empty, "pm-caption", "selected-cell-resource");
        _controls.Add(_selectedResourceLabel);
        AddLayerToggle(layers, "전력망", "power", _powerOverlay,
            (WorldPowerOverlayView.Connected, false, "전력선"), (WorldPowerOverlayView.FocusedEdge, false, "공급 범위"),
            (WorldPowerOverlayView.ConnectionRange, true, "전신주 연결 거리"));
        AddLayerToggle(layers, "드론 범위", "drone", _droneCoverage,
            (WorldDroneCoverageView.CoverageEdge, true, "정거장 활동 범위"),
            (WorldDroneCoverageView.ProposedEdge, true, "설치 후보 활동 범위"));
        AddLayerToggle(layers, "유체망", "fluid", _fluidOverlay,
            (WorldFluidOverlayView.NetworkEdge, false, "유체 접속"),
            (WorldFluidOverlayView.NetworkEdge, true, "지하 연결"),
            (WorldFluidOverlayView.BlockedFace, false, "이중선 접속 차단"));
        PlanetMinerUi.Show(_legend, false);
        BuildRangeConfirmation();
    }

    private Label AddSelectionStatus(string name)
    {
        var label = PlanetMinerUi.Text(string.Empty, name: name);
        _selectionTag.Add(label);
        _selectionStatuses.Add(label);
        return label;
    }

    private void BuildRangeConfirmation()
    {
        var document = PlanetMinerUi.CreateDocument(this, _panelSettings, "Range work confirmation", 25);
        _confirmationDocument = document.gameObject;
        var root = document.rootVisualElement;
        var style = Resources.Load<StyleSheet>("UI/ConstructionHud");
        if (style != null) root.styleSheets.Add(style);
        _confirmation = new VisualElement { name = "range-confirmation" };
        _confirmation.AddToClassList("pm-build__confirmation");
        _confirmation.AddToClassList(WorldInputUiBlocker.ModalUiClass);
        _confirmation.AddToClassList(WorldInputUiBlocker.BlockingUiClass);
        var dialog = PlanetMinerUi.Panel("pm-build__confirmation-panel");
        dialog.Add(PlanetMinerUi.Text("범위 작업 확인", "pm-title"));
        _confirmationSummary = PlanetMinerUi.Text(string.Empty, "pm-status");
        _confirmationWarning = PlanetMinerUi.Text(string.Empty, "pm-warning");
        dialog.Add(_confirmationSummary);
        var effects = new ScrollView { name = "range-confirmation-effects" };
        effects.AddToClassList("pm-build__confirmation-effects");
        effects.Add(_confirmationWarning);
        dialog.Add(effects);
        _confirmationExclusionButtons = new VisualElement { name = "confirmed-range-exclusions" };
        _confirmationExclusionButtons.AddToClassList("pm-wrap");
        dialog.Add(_confirmationExclusionButtons);
        var buttons = new VisualElement();
        buttons.AddToClassList("pm-wrap");
        _cancelRangeConfirmation = PlanetMinerUi.Button("범위 선택 취소", _tools.CancelRangeConfirmation, name: "cancel-range-confirmation");
        buttons.Add(_cancelRangeConfirmation);
        buttons.Add(PlanetMinerUi.Button("범위 수정", _tools.AdjustRange, name: "adjust-range-selection"));
        _confirmRange = PlanetMinerUi.Button(string.Empty, _tools.ConfirmRange, "pm-button--danger", "confirm-range-work");
        buttons.Add(_confirmRange);
        dialog.Add(buttons);
        _confirmation.Add(dialog);
        root.Add(_confirmation);
        PlanetMinerUi.Show(_confirmation, false);
        PlanetMinerUi.RegisterBackHandler(this, root, PlanetMinerBackStage.Modal, () =>
        {
            if (!_tools.HasRangeConfirmation) return false;
            _tools.CancelRangeConfirmation();
            return true;
        });
    }

    private Label AddTag(string name)
    {
        var label = PlanetMinerUi.Text(string.Empty, "pm-build__tag", name);
        _hudRoot.Add(label);
        PlanetMinerUi.Show(label, false);
        return label;
    }

    private void AddLayerToggle(VisualElement parent, string label, string name, MonoBehaviour overlay,
        params (Color Color, bool Dashed, string Meaning)[] samples)
    {
        if (overlay == null) return;
        var layer = new VisualElement();
        layer.AddToClassList("pm-build__layer");
        var toggle = new Toggle(label) { name = "show-" + name + "-overlay", value = overlay.enabled };
        PlanetMinerUi.AttachTooltip(toggle, () => label + " 표시 전환");
        toggle.RegisterValueChangedCallback(evt =>
        {
            overlay.enabled = evt.newValue;
            RefreshOverlayLabels();
        });
        layer.Add(toggle);
        var legendButton = PlanetMinerUi.Button(string.Empty, () =>
        {
            _openLegend = _openLegend == name ? null : name;
            _legend.Clear();
            PlanetMinerUi.Show(_legend, _openLegend != null);
            if (_openLegend == null) return;
            foreach (var sample in samples)
            {
                var row = new VisualElement();
                row.AddToClassList("pm-build__legend-row");
                row.Add(MakeSwatch(sample.Color, sample.Dashed, sample.Color == WorldFluidOverlayView.BlockedFace));
                row.Add(PlanetMinerUi.Text(sample.Meaning, "pm-caption"));
                _legend.Add(row);
            }
        }, "pm-build__legend-button", name + "-overlay-legend");
        legendButton.Add(MakeSwatch(samples[0].Color, samples[0].Dashed));
        PlanetMinerUi.AttachTooltip(legendButton, () => label + " 범례");
        layer.Add(legendButton);
        parent.Add(layer);
    }

    private static VisualElement MakeSwatch(Color color, bool dashed, bool doubleLine = false)
    {
        var swatch = new VisualElement { pickingMode = PickingMode.Ignore };
        swatch.AddToClassList("pm-build__swatch");
        for (int line = 0; line < (doubleLine ? 2 : 1); line++)
        {
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.AddToClassList("pm-build__swatch-line");
            for (int index = 0; index < (dashed ? 3 : 1); index++)
            {
                var dash = new VisualElement { pickingMode = PickingMode.Ignore };
                dash.AddToClassList("pm-build__swatch-dash");
                dash.style.backgroundColor = color;
                row.Add(dash);
            }
            swatch.Add(row);
        }
        return swatch;
    }

    private void RefreshRange()
    {
        bool confirming = _tools.HasRangeConfirmation;
        bool opened = confirming && _confirmation.ClassListContains("pm-hidden");
        PlanetMinerUi.Show(_confirmation, confirming);
        bool hasRange = _tools.Mode == BuildingToolModeEnum.DemolitionRange && _tools.HasSelectionRectangle;
        string summary = hasRange ? DescribeRange(_tools.RangeTargets) : string.Empty;
        if (hasRange && !confirming)
        {
            string next = _tools.IsAdjustingRange ? "바꿀 모서리에서 드래그" : DescribeRangeRelease();
            summary = JoinStatus(summary, next);
        }
        SetText(_rangeSummary, confirming ? string.Empty : summary);
        RefreshExclusionButtons(_rangeExclusionButtons, confirming ? Array.Empty<BuildingToolRangeTarget>() : _tools.RangeExclusions);
        if (!confirming) return;
        if (opened) _cancelRangeConfirmation.schedule.Execute(() => _cancelRangeConfirmation.Focus());
        SetText(_confirmationSummary, summary);
        RefreshExclusionButtons(_confirmationExclusionButtons, _tools.RangeTargets);
        string work = DescribeRangeActions(_tools.RangeTargets);
        _confirmRange.text = work.Length == 0 ? "요청할 대상 없음" : work + " 요청";
        _confirmRange.SetEnabled(work.Length > 0);
        string notice = _tools.HasActionWarning ? _tools.ActionFeedback : string.Empty;
        var stock = new List<string>();
        bool hasFluid = false;
        bool hasDemolition = false;
        World world = _catalogWorld;
        foreach (var target in _tools.RangeTargets)
        {
            hasDemolition |= target.Kind == BuildingToolRangeRequestKind.Demolition;
            hasFluid |= target.HasNetworkFluid;
            if (target.HasStock && BuildingToolWorld.IsAvailable(world))
            {
                string name = BuildingToolbarContent.GetBuildingName(world.EntityManager, target.Target);
                stock.Add($"{name} ({target.Position.x:N0}, {target.Position.y:N0})");
            }
        }
        if (stock.Count > 0)
        {
            notice = AddNotice(notice, $"보관품 또는 정박 / {string.Join(", ", stock)}");
        }
        if (hasDemolition)
            notice = AddNotice(notice, "보관품과 정박 드론을 먼저 옮긴 뒤 철거합니다. 옮길 공간이 부족하면 기다립니다.");
        if (hasFluid)
            notice = AddNotice(notice, "철거되는 유체망 부위에 해당하는 잔량은 폐기됩니다.");
        SetText(_confirmationWarning, notice);
    }

    private static string AddNotice(string text, string notice) => text.Length == 0 ? notice : text + "\n" + notice;

    private string DescribeRangeRelease() => DescribeRangeActions(_tools.RangeTargets).Length == 0
        ? "요청할 대상 없음" : _tools.WillConfirmRange ? "놓으면 확인" : "놓으면 접수";

    private static string DescribeRange(IReadOnlyList<BuildingToolRangeTarget> targets)
    {
        int partners = 0, stock = 0, fluid = 0;
        foreach (var target in targets)
        {
            if (target.HasStock) stock++;
            if (target.HasNetworkFluid) fluid++;
            if (target.IsPartner && target.Kind != BuildingToolRangeRequestKind.Excluded) partners++;
        }
        string summary = DescribeRangeActions(targets);
        if (stock > 0) summary = JoinStatus(summary, $"보관품 또는 정박 {stock:N0}곳");
        if (fluid > 0) summary = JoinStatus(summary, $"잔량이 있는 유체망 부위 {fluid:N0}곳");
        if (partners > 0) summary = JoinStatus(summary, $"지하 쌍 반대편 {partners:N0}곳 포함");
        return summary;
    }

    private static string DescribeRangeActions(IReadOnlyList<BuildingToolRangeTarget> targets)
    {
        int construction = 0, demolition = 0, recovery = 0;
        foreach (var target in targets)
        {
            if (target.IsPartner) continue;
            switch (target.Kind)
            {
                case BuildingToolRangeRequestKind.CancelSite: construction++; break;
                case BuildingToolRangeRequestKind.Demolition: demolition++; break;
                case BuildingToolRangeRequestKind.Recovery: recovery++; break;
            }
        }
        string text = construction > 0 ? $"현장 취소 {construction:N0}곳" : string.Empty;
        if (demolition > 0) text = JoinStatus(text, $"철거 {demolition:N0}곳");
        if (recovery > 0) text = JoinStatus(text, $"회수 {recovery:N0}건");
        return text;
    }

    private static void CountRangeExclusions(IReadOnlyList<BuildingToolRangeTarget> targets, Dictionary<string, int> groups)
    {
        groups.Clear();
        foreach (var target in targets)
        {
            if (target.Kind != BuildingToolRangeRequestKind.Excluded || target.IsPartner || string.IsNullOrEmpty(target.Exclusion))
                continue;
            groups.TryGetValue(target.Exclusion, out int count);
            groups[target.Exclusion] = count + 1;
        }
    }

    private readonly Dictionary<string, int> _exclusionCounts = new();

    private void RefreshExclusionButtons(VisualElement container, IReadOnlyList<BuildingToolRangeTarget> targets)
    {
        CountRangeExclusions(targets, _exclusionCounts);
        int index = 0;
        foreach (var pair in _exclusionCounts)
        {
            string reason = pair.Key;
            Button button;
            if (index >= container.childCount || !Equals(container[index].userData, reason))
            {
                while (container.childCount > index) container.RemoveAt(index);
                button = PlanetMinerUi.Button(string.Empty, () => _tools.HighlightRangeExclusion(reason),
                    "pm-build__compact", "range-exclusion-reason");
                button.userData = reason;
                container.Add(button);
            }
            else
            {
                button = (Button)container[index];
            }
            string text = $"제외 / {reason} {pair.Value:N0}곳";
            if (button.text != text) button.text = text;
            button.EnableInClassList("pm-button--accent", reason == _tools.HighlightedRangeExclusion);
            index++;
        }
        while (container.childCount > index) container.RemoveAt(index);
        PlanetMinerUi.Show(container, index > 0);
    }

    private void CaptureRejectionRows(IReadOnlyList<BuildingToolPreviewItem> preview, int count)
    {
        _nextRejectionRows.Clear();
        foreach (var item in preview)
        {
            if (item.Validation.IsValid || item.Validation.Code == PlacementValidationCode.BatchAllOrNothingRolledBack)
                continue;
            _nextRejectionRows.Add(item);
        }
        bool same = _lastRejectedCount == count && _rejectionRows.Count == _nextRejectionRows.Count;
        for (int i = 0; same && i < _rejectionRows.Count; i++)
        {
            same = _rejectionRows[i].MatchesPlacement(_nextRejectionRows[i]) &&
                _rejectionRows[i].Validation.Code == _nextRejectionRows[i].Validation.Code;
        }
        if (same) return;
        _lastRejectedCount = count;
        _hasBatchRejections = true;
        _rejectionRows.Clear();
        _rejectionRows.AddRange(_nextRejectionRows);
        _rejections.text = $"최근 배치 사유 {count:N0}곳";
        if (_rejections.value) BuildRejectionRows();
    }

    private void ClearRejectionRows()
    {
        _hasBatchRejections = false;
        _lastRejectedCount = 0;
        _rejectionRows.Clear();
        _rejections.SetValueWithoutNotify(false);
        SetText(_currentRejection, string.Empty);
    }

    private void BuildRejectionRows()
    {
        _rejectionList.Clear();
        SetText(_currentRejection, string.Empty);
        var groups = new Dictionary<PlacementValidationCode, List<BuildingToolPreviewItem>>();
        foreach (var item in _rejectionRows)
        {
            if (!groups.TryGetValue(item.Validation.Code, out var cells))
            {
                cells = new List<BuildingToolPreviewItem>();
                groups.Add(item.Validation.Code, cells);
            }
            cells.Add(item);
        }
        foreach (var group in groups)
        {
            var cells = group.Value;
            int next = 0;
            string text = $"{BuildingToolbarContent.DescribeRejection(group.Key)} {cells.Count:N0}칸";
            _rejectionList.Add(PlanetMinerUi.Button(text, () =>
            {
                var item = cells[next];
                int2 cell = item.Candidate.OriginPosition;
                SetText(_currentRejection, $"({cell.x:N0}, {cell.y:N0}) / {next + 1:N0} / {cells.Count:N0}");
                next = (next + 1) % cells.Count;
                _tools.HighlightRejection(item);
            }, "pm-build__rejection-button", "placement-rejection-group"));
        }
        _rejectionList.style.height = 28f * Math.Min(groups.Count, 4);
    }

    private string DescribePointerCandidate(string status)
    {
        if (!_input.CurrentFrame.HasWorldPosition ||
            _tools.Mode is not (BuildingToolModeEnum.Building or BuildingToolModeEnum.Blueprint))
            return string.Empty;

        string name = _tools.Mode == BuildingToolModeEnum.Blueprint ? "복사한 배치" :
            BuildingToolbarContent.GetBuildingName(_tools.Catalog, _tools.SelectedBuildingId);
        if (_tools.HasTunnelTool)
        {
            if (!_tools.IsChoosingTunnelExit) return JoinStatus(name + " / ① 입구", status);
            if (_tools.PreviewIssue.Length > 0) return JoinStatus("② 출구", _tools.PreviewIssue);
            string tunnel = JoinStatus("② 출구", DescribeTunnel());
            foreach (var item in _tools.Preview)
            {
                if (!item.Validation.IsValid) return JoinStatus(tunnel, status);
            }
            return tunnel;
        }
        if (_tools.Preview.Count == 1 && _tools.Preview[0].ShowDirection)
            name = JoinStatus(name, DirectionName(_tools.Preview[0].Candidate.Direction));
        return JoinStatus(name, status);
    }

    private void RefreshPointer(WorldInputFrame frame)
    {
        if (_hudRoot?.panel == null) return;
        if (!ReferenceEquals(_catalogWorld, _resourceWorld))
        {
            _selectedResource = null;
            _resourceWorld = _catalogWorld;
            _resourcePointed = false;
            SetText(_selectedResourceLabel, string.Empty);
        }
        if (!frame.HasWorldPosition || !_resourcePointed || !_resourceCell.Equals(frame.GridCell))
        {
            _resourcePointed = frame.HasWorldPosition;
            _resourceText = string.Empty;
            _resourceSince = Time.unscaledTime;
            _resourceNextRead = 0f;
            _resourceCell = frame.GridCell;
        }
        if (frame.HasWorldPosition && Time.unscaledTime - _resourceSince >= 0.25f && Time.unscaledTime >= _resourceNextRead)
        {
            _resourceNextRead = Time.unscaledTime + 0.2f;
            _resourceText = BuildingToolbarContent.DescribeWorldResource(_resourceWorld, _resourceCell);
        }
        if (frame.HasWorldPosition && frame.Primary.HasFlag(WorldPointerButtonStateEnum.Pressed) &&
            !frame.Construction.SettingsModifier && _tools.Mode == BuildingToolModeEnum.None)
        {
            _selectedResource = frame.GridCell;
            RefreshSelectedResource();
        }
        string placement = frame.HasWorldPosition && !_tools.HasRangeConfirmation ? _preview.text : string.Empty;
        string resource = frame.HasWorldPosition && !_tools.HasRangeConfirmation ? _resourceText : string.Empty;
        Vector2 pointer = ToPanel(frame.ScreenPosition);
        PlaceTag(_preview, placement, pointer + new Vector2(16f, 16f));
        PlaceTag(_cellResource, resource, pointer + new Vector2(16f, placement.Length == 0 ? 16f : 41f));
        string rangeHint = frame.HasWorldPosition && _tools.Mode == BuildingToolModeEnum.DemolitionRange &&
            _tools.HasSelectionRectangle && !_tools.IsAdjustingRange && !_tools.HasRangeConfirmation
            ? DescribeRangeRelease() : string.Empty;
        PlaceTag(_rangeReleaseHint, rangeHint, pointer + new Vector2(16f, resource.Length == 0 ? 16f : 41f));
        PlaceWorldTag(_tunnelEntrance, _tools.HasTunnelPreview && frame.HasWorldPosition ? "① 입구" : string.Empty,
            _tools.TunnelStart, 0);
        RefreshOverlayLabels();
    }

    private void RefreshSelectedResource()
    {
        string text = _selectedResource.HasValue
            ? BuildingToolbarContent.DescribeWorldResource(_resourceWorld, _selectedResource.Value) : string.Empty;
        SetText(_selectedResourceLabel, text);
    }

    private void RefreshOverlayLabels()
    {
        if (_hudRoot?.panel == null) return;
        if (!TryReadSelectionTag(out Rect footprint, out string power, out string drone, out string fluid))
        {
            PlanetMinerUi.Show(_selectionTag, false);
            return;
        }
        SetText(_selectionTagName, _tagName);
        SetText(_power, power);
        SetText(_drone, drone);
        SetText(_fluid, fluid);
        PlanetMinerUi.Show(_selectionTagFallback, false);

        Vector2 size = MeasureLabel(_selectionTagName);
        foreach (var label in _selectionStatuses)
        {
            if (label.text.Length == 0) continue;
            Vector2 row = MeasureLabel(label);
            size.x = Mathf.Max(size.x, row.x);
            size.y += row.y;
        }
        size += new Vector2(30f, 14f);
        bool visible = TryPlaceNear(footprint, size, out Vector2 position);
        if (!visible)
        {
            PlanetMinerUi.Show(_selectionTagName, false);
            PlanetMinerUi.Show(_power, false);
            PlanetMinerUi.Show(_drone, false);
            PlanetMinerUi.Show(_fluid, false);
            PlanetMinerUi.Show(_selectionTagFallback, true);
            size = new Vector2(28f, 26f);
            visible = TryPlaceNear(footprint, size, out position);
        }
        PlanetMinerUi.Show(_selectionTag, visible);
        if (!visible) return;
        MoveTag(_selectionTag, position, size.x);
    }

    private bool TryReadSelectionTag(out Rect footprint, out string power, out string drone, out string fluid)
    {
        footprint = default;
        power = drone = fluid = string.Empty;
        World world = _worldSelection != null ? _worldSelection.SelectedWorld : null;
        if (_camera == null || _tools.Mode != BuildingToolModeEnum.None || !ReferenceEquals(world, _catalogWorld) ||
            !BuildingToolWorld.IsAvailable(world)) return false;

        Entity selected = _worldSelection.Selected;
        var manager = world.EntityManager;
        if (!manager.HasComponent<GridPosition>(selected) || !manager.HasComponent<BuildingFootprint>(selected) ||
            manager.HasComponent<ConstructionSite>(selected)) return false;

        if (_powerOverlay != null && _powerOverlay.AnnotationTarget == selected) power = _powerOverlay.Annotation;
        if (_droneCoverage != null && _droneCoverage.AnnotationTarget == selected) drone = _droneCoverage.Annotation;
        if (_fluidOverlay != null && _fluidOverlay.AnnotationTarget == selected) fluid = _fluidOverlay.Annotation;
        if (power.Length == 0 && drone.Length == 0 && fluid.Length == 0) return false;

        if (!ReferenceEquals(_tagNameWorld, world) || _tagNameEntity != selected)
        {
            _tagNameWorld = world;
            _tagNameEntity = selected;
            _tagName = BuildingToolbarContent.GetBuildingName(manager, selected);
        }
        int2 origin = manager.GetComponentData<GridPosition>(selected).Value;
        var direction = BuildingFootprintUtility.GetFootprintDirection(manager, selected);
        int2 size = manager.GetComponentData<BuildingFootprint>(selected).GetEffectiveSize(direction);
        Vector3 lower = _camera.WorldToScreenPoint(new Vector3(origin.x - 0.5f, origin.y - 0.5f));
        Vector3 upper = _camera.WorldToScreenPoint(new Vector3(origin.x + (float)size.x - 0.5f,
            origin.y + (float)size.y - 0.5f));
        if (lower.z <= 0f || upper.z <= 0f) return false;
        Vector2 min = Vector2.Min(ToPanel(lower), ToPanel(upper));
        Vector2 max = Vector2.Max(ToPanel(lower), ToPanel(upper));
        footprint = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        return footprint.Overlaps(_hudRoot.worldBound);
    }

    private void PlaceWorldTag(Label label, string text, int2 cell, int offset)
    {
        if (_camera == null || _tools.HasRangeConfirmation || text.Length == 0)
        {
            SetText(label, string.Empty);
            return;
        }
        Vector3 screen = _camera.WorldToScreenPoint(new Vector3(cell.x, cell.y));
        if (screen.z <= 0f || !_camera.pixelRect.Contains(new Vector2(screen.x, screen.y)))
        {
            SetText(label, string.Empty);
            return;
        }
        PlaceTag(label, text, ToPanel(screen) + new Vector2(12f, -32f - offset));
    }

    private Vector2 ToPanel(Vector2 screen) =>
        RuntimePanelUtils.ScreenToPanel(_hudRoot.panel, new Vector2(screen.x, Screen.height - screen.y));

    private void PlaceTag(Label label, string text, Vector2 position)
    {
        SetText(label, text);
        if (text.Length == 0) return;
        Vector2 size = MeasureLabel(label) + new Vector2(18f, 10f);
        bool visible = TryPlaceTag(position, size, out Vector2 fitted) ||
            TryPlaceNear(new Rect(position, Vector2.zero), size, out fitted);
        PlanetMinerUi.Show(label, visible);
        if (visible) MoveTag(label, fitted, size.x);
    }

    private static Vector2 MeasureLabel(Label label) =>
        label.MeasureTextSize(label.text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined);

    private void MoveTag(VisualElement tag, Vector2 panelPosition, float width)
    {
        Vector2 local = _hudRoot.WorldToLocal(panelPosition);
        tag.style.left = local.x;
        tag.style.top = local.y;
        tag.style.width = width;
    }

    private void ReadTagOccluders()
    {
        _tagOccluders.Clear();
        var tree = _hudRoot?.panel?.visualTree;
        if (tree == null) return;
        _tagOccluders.Add(_bar);
        _tagOccluders.Add(_rejections);
        _tagOccluders.Add(_controls);
        AddTagOccluder(tree, "simulation-overview");
        AddTagOccluder(tree, "selection-details");
        AddTagOccluder(tree, "session-hud");
        AddTagOccluder(tree, "world-navigation");
    }

    private void AddTagOccluder(VisualElement tree, string name)
    {
        var element = tree.Q<VisualElement>(name);
        if (element != null) _tagOccluders.Add(element);
    }

    private bool TryPlaceNear(Rect anchor, Vector2 size, out Vector2 position)
    {
        const float gap = 8f;
        var above = new Vector2(anchor.center.x - size.x * 0.5f, anchor.yMin - size.y - gap);
        if (TryPlaceTag(above, size, out position) ||
            TryPlaceTag(new Vector2(anchor.xMax + gap, anchor.center.y - size.y * 0.5f), size, out position) ||
            TryPlaceTag(new Vector2(anchor.xMin - size.x - gap, anchor.center.y - size.y * 0.5f), size, out position) ||
            TryPlaceTag(new Vector2(above.x, anchor.yMax + gap), size, out position))
            return true;

        foreach (VisualElement element in _tagOccluders)
        {
            if (!TryReadVisibleDock(element, out Rect dock) || !dock.Overlaps(new Rect(above, size))) continue;
            if (TryPlaceTag(new Vector2(dock.xMax + gap, above.y), size, out position) ||
                TryPlaceTag(new Vector2(dock.xMin - size.x - gap, above.y), size, out position) ||
                TryPlaceTag(new Vector2(above.x, dock.yMin - size.y - gap), size, out position) ||
                TryPlaceTag(new Vector2(above.x, dock.yMax + gap), size, out position))
                return Vector2.Distance(new Rect(position, size).center, anchor.center) < 180f;
        }
        return false;
    }

    private bool TryPlaceTag(Vector2 position, Vector2 size, out Vector2 fitted)
    {
        fitted = position;
        Rect viewport = _hudRoot.worldBound;
        if (!float.IsFinite(viewport.width) || !float.IsFinite(viewport.height) ||
            size.x > viewport.width - 8f || size.y > viewport.height - 8f) return false;
        fitted.x = Mathf.Clamp(position.x, viewport.xMin + 4f, viewport.xMax - size.x - 4f);
        fitted.y = Mathf.Clamp(position.y, viewport.yMin + 4f, viewport.yMax - size.y - 4f);
        var bounds = new Rect(fitted, size);
        foreach (VisualElement element in _tagOccluders)
        {
            if (TryReadVisibleDock(element, out Rect dock) && dock.Overlaps(bounds)) return false;
        }
        return true;
    }

    private static bool TryReadVisibleDock(VisualElement element, out Rect bounds)
    {
        bounds = element.worldBound;
        if (element.panel == null || bounds.width <= 0f || bounds.height <= 0f) return false;
        for (var parent = element; parent != null; parent = parent.parent)
        {
            if (parent.resolvedStyle.display == DisplayStyle.None || parent.resolvedStyle.visibility != Visibility.Visible)
                return false;
        }
        return true;
    }

    private static string DirectionName(DirectionEnum direction) => direction switch
    {
        DirectionEnum.Up => "↑ 북",
        DirectionEnum.Right => "→ 동",
        DirectionEnum.Down => "↓ 남",
        DirectionEnum.Left => "← 서",
        _ => string.Empty
    };

    private static string ShortKey(string path)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        return path.Substring(path.LastIndexOf('/') + 1).ToLowerInvariant() switch
        {
            "leftshift" or "rightshift" => "Shift",
            "leftctrl" or "rightctrl" => "Ctrl",
            "leftalt" or "rightalt" => "Alt",
            "escape" => "Esc",
            "delete" => "Del",
            "uparrow" => "↑",
            "rightarrow" => "→",
            "downarrow" => "↓",
            "leftarrow" => "←",
            "leftbutton" => "좌클릭",
            "rightbutton" => "우클릭",
            "middlebutton" => "휠 클릭",
            _ => InputControlPath.ToHumanReadableString(path, InputControlPath.HumanReadableStringOptions.OmitDevice)
        };
    }

    private void ClearHudState()
    {
        _categoryButtons.Clear();
        _selectionStatuses.Clear();
        _tagOccluders.Clear();
        _tagNameWorld = null;
        _tagNameEntity = Entity.Null;
        _rejectionRows.Clear();
        _nextRejectionRows.Clear();
        _lastRejectedCount = 0;
        _resourcePointed = false;
        _selectedResource = null;
        _resourceText = string.Empty;
        _catalogCollapsed = false;
        _extraControlsOpen = false;
        _hudRoot = null;
        if (_confirmationDocument != null)
        {
            _confirmationDocument.SetActive(false);
            UnityObjectLifecycleUtility.DestroyOwned(_confirmationDocument);
            _confirmationDocument = null;
        }
    }
}
