using System;
using System.Collections.Generic;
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
    private VisualElement _categoryRow;
    private VisualElement _hudRoot;
    private VisualElement _confirmation;
    private GameObject _confirmationDocument;
    private Button _cancelRangeConfirmation;
    private Label _confirmationSummary;
    private Label _confirmationWarning;
    private Label _rangeSummary;
    private Label _tunnelEntrance;
    private Label _selectedResourceLabel;
    private Label _fluid;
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
        header.Add(_status);
        var fold = PlanetMinerUi.Button("목록 접기", null, "pm-build__compact", "toggle-construction-catalog");
        fold.clicked += () =>
        {
            bool open = _catalogScroll.ClassListContains("pm-hidden");
            PlanetMinerUi.Show(_catalogScroll, open);
            PlanetMinerUi.Show(_categoryRow, open);
            fold.text = open ? "목록 접기" : "목록 펼치기";
            if (open && _cards.TryGetValue(_tools.SelectedBuildingId, out var card))
            {
                SelectCategory(card.Category);
                ScrollToCard(card);
            }
        };
        header.Add(fold);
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
        _categoryRow.Add(PlanetMinerUi.Text("일반 보관 재고 / 필요 자재", "pm-caption"));
        bar.Add(_categoryRow);
    }

    private void SelectCategory(BuildingToolbarCategory category)
    {
        if (_category != category) _catalogScroll.scrollOffset = Vector2.zero;
        _category = category;
        foreach (var tab in _categoryButtons)
            tab.Value.EnableInClassList("pm-button--accent", tab.Key == category);
        foreach (var card in _cards.Values)
            PlanetMinerUi.Show(card.Button, card.Category == category);
    }

    private void ScrollToCard(CatalogCard card)
    {
        if (_catalogScroll.ClassListContains("pm-hidden")) return;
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
        _fluidOverlay = GetComponent<WorldFluidOverlayView>();
        _preview.AddToClassList("pm-build__tag");
        root.Add(_preview);
        _cellResource = AddTag("pointed-cell-resource");
        _tunnelEntrance = AddTag("tunnel-entrance");
        _power = AddTag("power-feedback");
        _drone = AddTag("drone-coverage-feedback");
        _fluid = AddTag("fluid-feedback");
        _power.AddToClassList("pm-build__power-tag");
        _drone.AddToClassList("pm-build__drone-tag");
        _fluid.AddToClassList("pm-build__fluid-tag");
        _rangeSummary = PlanetMinerUi.Text(string.Empty, "pm-status", "range-preview-summary");
        layers.parent.Insert(layers.parent.IndexOf(layers), _rangeSummary);
        _selectedResourceLabel = PlanetMinerUi.Text(string.Empty, "pm-caption", "selected-cell-resource");
        layers.Add(_selectedResourceLabel);
        AddLayerToggle(layers, "전력 실선", "power", _powerOverlay, "실선: 전력 연결 / 금색 점선: 전신주 연결 범위");
        AddLayerToggle(layers, "드론 점선", "drone", _droneCoverage, "청록 점선: 드론 활동 범위");
        AddLayerToggle(layers, "유체 접속", "fluid", _fluidOverlay, "보라색 선: 유체 연결 / 붉은 이중 막대: 접속 차단");
        layers.Add(PlanetMinerUi.Text("∥ 유체 차단 / □ 공사 / × 철거 / ◇ 회수", "pm-caption"));
        BuildRangeConfirmation();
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
        dialog.Add(_confirmationWarning);
        var buttons = new VisualElement();
        buttons.AddToClassList("pm-wrap");
        _cancelRangeConfirmation = PlanetMinerUi.Button("돌아가기", _tools.CancelRangeConfirmation, name: "cancel-range-confirmation");
        buttons.Add(_cancelRangeConfirmation);
        buttons.Add(PlanetMinerUi.Button("요청 제출", _tools.ConfirmRange, "pm-button--accent", "confirm-range-work"));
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

    private void AddLayerToggle(VisualElement parent, string label, string name, MonoBehaviour overlay, string legend)
    {
        if (overlay == null) return;
        var toggle = new Toggle(label) { name = "show-" + name + "-overlay", value = overlay.enabled };
        toggle.AddToClassList("pm-build__layer");
        PlanetMinerUi.AttachTooltip(toggle, () => legend);
        toggle.RegisterValueChangedCallback(evt =>
        {
            overlay.enabled = evt.newValue;
            RefreshOverlayLabels();
        });
        parent.Add(toggle);
    }

    private void RefreshRange()
    {
        bool confirming = _tools.HasRangeConfirmation;
        bool opened = confirming && _confirmation.ClassListContains("pm-hidden");
        PlanetMinerUi.Show(_confirmation, confirming);
        bool hasRange = _tools.Mode == BuildingToolModeEnum.DemolitionRange && _tools.HasSelectionRectangle;
        string summary = hasRange ? DescribeRange(_tools.RangeTargets) : string.Empty;
        SetText(_rangeSummary, confirming ? string.Empty : summary);
        if (!confirming) return;
        if (opened) _cancelRangeConfirmation.schedule.Execute(() => _cancelRangeConfirmation.Focus());
        SetText(_confirmationSummary, summary);
        string notice = _tools.HasActionWarning ? _tools.ActionFeedback : string.Empty;
        foreach (var target in _tools.RangeTargets)
        {
            if (!target.HasNetworkFluid) continue;
            notice = JoinStatus(notice, "철거되는 유체망 부위에 해당하는 잔량은 폐기됩니다.");
            break;
        }
        SetText(_confirmationWarning, notice);
    }

    private static string DescribeRange(IReadOnlyList<BuildingToolRangeTarget> targets)
    {
        int construction = 0, demolition = 0, recovery = 0, excluded = 0, partners = 0, stock = 0, fluid = 0;
        string reason = string.Empty;
        foreach (var target in targets)
        {
            if (target.HasStock) stock++;
            if (target.HasNetworkFluid) fluid++;
            if (target.IsPartner)
            {
                if (target.Kind != BuildingToolRangeRequestKind.Excluded) partners++;
                continue;
            }
            switch (target.Kind)
            {
                case BuildingToolRangeRequestKind.CancelSite: construction++; break;
                case BuildingToolRangeRequestKind.Demolition: demolition++; break;
                case BuildingToolRangeRequestKind.Recovery: recovery++; break;
                case BuildingToolRangeRequestKind.Excluded:
                    excluded++;
                    if (reason.Length == 0) reason = target.Exclusion;
                    break;
            }
        }
        string summary = $"현장 취소 {construction:N0} / 철거 {demolition:N0} / 바닥 회수 {recovery:N0}";
        if (stock > 0) summary += $" / 보관품 또는 정박 {stock:N0}곳";
        if (fluid > 0) summary += $" / 잔량이 있는 유체망 부위 {fluid:N0}곳";
        if (partners > 0) summary += $" / 지하 쌍 반대편 {partners:N0}곳 포함";
        if (excluded > 0) summary += $" / 제외 {excluded:N0} ({reason})";
        return summary;
    }

    private void CaptureRejectionRows(IReadOnlyList<BuildingToolPreviewItem> preview, int count)
    {
        const int maximumRows = 24;
        _nextRejectionRows.Clear();
        foreach (var item in preview)
        {
            if (item.Validation.IsValid || item.Validation.Code == PlacementValidationCode.BatchAllOrNothingRolledBack)
                continue;
            _nextRejectionRows.Add(item);
            if (_nextRejectionRows.Count == maximumRows) break;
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
    }

    private void BuildRejectionRows()
    {
        _rejectionList.Clear();
        _rejectionList.Add(PlanetMinerUi.Text("× 실제 원인 / 점선 묶음 보류", "pm-caption"));
        foreach (var item in _rejectionRows)
        {
            int2 cell = item.Candidate.OriginPosition;
            string text = $"({cell.x:N0}, {cell.y:N0}) / {BuildingToolbarContent.DescribeRejection(item.Validation.Code)}";
            _rejectionList.Add(PlanetMinerUi.Button(text, () => _tools.HighlightRejection(item), "pm-build__rejection-button"));
        }
        if (_lastRejectedCount > _rejectionRows.Count)
            _rejectionList.Add(PlanetMinerUi.Text($"외 {_lastRejectedCount - _rejectionRows.Count:N0}곳", "pm-caption"));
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
            string tunnel = _tools.IsChoosingTunnelExit ? "② 출구 / " + DescribeTunnel() : "① 입구";
            return JoinStatus(JoinStatus(name, tunnel), status);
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
        PlaceWorldTag(_power, _powerOverlay != null ? _powerOverlay.Annotation : string.Empty,
            _powerOverlay != null ? _powerOverlay.AnnotationCell : default, 0);
        PlaceWorldTag(_drone, _droneCoverage != null ? _droneCoverage.Annotation : string.Empty,
            _droneCoverage != null ? _droneCoverage.AnnotationCell : default, 24);
        PlaceWorldTag(_fluid, _fluidOverlay != null ? _fluidOverlay.Annotation : string.Empty,
            _fluidOverlay != null ? _fluidOverlay.AnnotationCell : default, 48);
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
        bool textChanged = label.text != text;
        SetText(label, text);
        if (text.Length == 0) return;
        float width = textChanged || float.IsNaN(label.layout.width) || label.layout.width <= 0f
            ? label.MeasureTextSize(text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined).x + 18f
            : label.layout.width;
        label.style.left = Mathf.Clamp(position.x, 4f, Mathf.Max(4f, _hudRoot.layout.width - width - 4f));
        label.style.top = Mathf.Clamp(position.y, 4f, Mathf.Max(4f, _hudRoot.layout.height - 27f));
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
        _rejectionRows.Clear();
        _nextRejectionRows.Clear();
        _lastRejectedCount = 0;
        _resourcePointed = false;
        _selectedResource = null;
        _resourceText = string.Empty;
        _hudRoot = null;
        if (_confirmationDocument != null)
        {
            _confirmationDocument.SetActive(false);
            UnityObjectLifecycleUtility.DestroyOwned(_confirmationDocument);
            _confirmationDocument = null;
        }
    }
}
