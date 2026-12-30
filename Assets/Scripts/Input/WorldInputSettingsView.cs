using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UIElements;

internal sealed class WorldInputSettingsView
{
    private const string EscapePath = "<Keyboard>/escape";
    private const string CancelAction = "Construction/Cancel";
    private const string CopyAction = "Construction/Copy";
    private const string SettingsModifierAction = "Construction/SettingsModifier";
    private const string MoveAction = "Player/Move";

    private enum SettingsPrompt { None, Close, Reset, Conflicts }
    private enum ApplyIntent { None, Apply, Save, ApplyAndClose, SaveAndClose }

    private readonly WorldInputController _input;
    private readonly Action _close;
    private readonly VisualElement _backdrop;
    private readonly Slider _zoomSlider;
    private readonly FloatField _zoomSpeed;
    private readonly Slider _textScale;
    private readonly Label _scalePercent;
    private readonly Label _scalePreview;
    private readonly ScrollView _bindingList;
    private readonly Label _bindingGroup;
    private readonly Button _applyButton;
    private readonly Button _saveButton;
    private readonly Button _resetButton;
    private readonly Button _closeButton;
    private readonly Label _status;
    private readonly Label _closeStatus;
    private readonly Label _conflictStatus;
    private readonly VisualElement _conflictFeedback;
    private readonly Button _firstConflictButton;
    private readonly Button _secondConflictButton;
    private readonly VisualElement _captureBackdrop;
    private readonly VisualElement _mouseCaptureArea;
    private readonly Button _captureCancelButton;
    private readonly Button _assignEscapeButton;
    private readonly Button _assignTabButton;
    private readonly Button _resetBindingButton;
    private readonly Label _captureStatus;
    private readonly Label _captureCurrentKey;
    private readonly VisualElement _confirmBackdrop;
    private readonly VisualElement _resetBackdrop;
    private readonly VisualElement _duplicateBackdrop;
    private readonly Button _keepEditingButton;
    private readonly Button _cancelResetButton;
    private readonly Button _editDuplicateButton;
    private readonly Label _duplicateWarning;
    private readonly Dictionary<string, string> _draftOverrides = new();
    private readonly Dictionary<string, Button> _bindingButtons = new();
    private (WorldInputBindingDescriptor First, WorldInputBindingDescriptor Second, string Path) _shownConflict;
    private int _opposingConflicts;
    private WorldInputBindingDescriptor[] _bindings = Array.Empty<WorldInputBindingDescriptor>();
    private WorldInputSettings _applied;
    private float _appliedTextScale = WorldInputSettingsPreferences.DefaultTextScale;
    private WorldInputBindingDescriptor? _capturing;
    private ButtonControl _capturedButton;
    private string _capturedPath;
    private bool _captureEscapePressed;
    private int _captureDismissedFrame = -1;
    private SettingsPrompt _prompt;
    private ApplyIntent _pendingApply;
    private bool _preferencesSaveFailed;

    public bool IsOpen { get; private set; }

    public WorldInputSettingsView(VisualElement root, WorldInputController input, Action close)
    {
        _input = input;
        _close = close;
        VisualElement panel = GameSessionStartView.AddModal(root, "controls-settings", "조작 설정", out _backdrop);
        panel.AddToClassList("pm-controls-settings");

        var navigation = new VisualElement { name = "controls-navigation" };
        navigation.AddToClassList("pm-wrap");
        panel.Add(navigation);
        Button cameraGroup = PlanetMinerUi.Button("카메라", () => ScrollToGroup("controls-camera"), name: "controls-camera-group");
        Button constructionGroup = PlanetMinerUi.Button("건설", () => ScrollToGroup("controls-construction"), name: "controls-construction-group");
        navigation.Add(cameraGroup);
        navigation.Add(constructionGroup);
        _resetButton = PlanetMinerUi.Button("전체 기본값", RequestReset, name: "reset-controls");

        var zoomRow = new VisualElement { name = "zoom-row" };
        zoomRow.AddToClassList("pm-controls-zoom-row");
        panel.Add(zoomRow);
        _zoomSlider = new Slider("줌 감도", 0.1f, 4f) { name = "zoom-slider" };
        _zoomSpeed = new FloatField { name = "zoom-sensitivity", isDelayed = true };
        _zoomSpeed.AddToClassList("pm-controls-value");
        _zoomSpeed.tooltip = "마우스 휠 한 칸당 줌 변화량";
        zoomRow.Add(_zoomSlider);
        zoomRow.Add(_zoomSpeed);
        zoomRow.Add(PlanetMinerUi.Text($"기본 {CameraMovementSettings.Default.ZoomSpeed:0.##}", "pm-controls-default"));
        _zoomSlider.RegisterValueChangedCallback(evt =>
        {
            _zoomSpeed.SetValueWithoutNotify(evt.newValue);
            SetStatus(null);
        });
        _zoomSpeed.RegisterValueChangedCallback(evt =>
        {
            SyncZoomSlider(evt.newValue);
            SetStatus(null);
        });

        var scaleRow = new VisualElement { name = "ui-scale-row" };
        scaleRow.AddToClassList("pm-controls-zoom-row");
        panel.Add(scaleRow);
        _textScale = new Slider("UI 크기", WorldInputSettingsPreferences.MinTextScale,
            WorldInputSettingsPreferences.MaxTextScale) { name = "ui-text-scale" };
        _scalePercent = PlanetMinerUi.Text(string.Empty, "pm-controls-value", "ui-scale-percent");
        _scalePreview = PlanetMinerUi.Text("미리보기", "pm-controls-scale-preview", "ui-scale-preview");
        scaleRow.Add(_textScale);
        scaleRow.Add(_scalePercent);
        scaleRow.Add(PlanetMinerUi.Text("기본 100%", "pm-controls-default"));
        scaleRow.Add(_scalePreview);
        zoomRow.Add(new VisualElement { pickingMode = PickingMode.Ignore, name = "zoom-preview-spacer" });
        _textScale.RegisterValueChangedCallback(evt =>
        {
            UpdateScalePreview(evt.newValue);
            SetStatus(null);
        });

        var bindingHeader = new VisualElement { name = "controls-binding-header" };
        bindingHeader.AddToClassList("pm-controls-binding-header");
        panel.Add(bindingHeader);
        VisualElement heading = AddBindingRow(bindingHeader, string.Empty);
        _bindingGroup = heading.Q<Label>();
        _bindingGroup.AddToClassList("pm-section__title");
        heading.Add(PlanetMinerUi.Text("기본 키", "pm-controls-column"));
        heading.Add(PlanetMinerUi.Text("보조 키", "pm-controls-column"));

        _bindingList = new ScrollView { name = "controls-bindings" };
        _bindingList.AddToClassList("pm-controls-bindings");
        _bindingList.verticalScroller.valueChanged += _ => UpdateBindingGroup();
        panel.Add(_bindingList);
        _conflictFeedback = new VisualElement { name = "controls-conflict-feedback" };
        _conflictFeedback.AddToClassList("pm-wrap");
        panel.Add(_conflictFeedback);
        _conflictStatus = PlanetMinerUi.Text(string.Empty, "pm-warning", "controls-conflicts");
        _firstConflictButton = PlanetMinerUi.Button(string.Empty, () => FocusBinding(_shownConflict.First.BindingId), name: "controls-conflict-first");
        _secondConflictButton = PlanetMinerUi.Button(string.Empty, () => FocusBinding(_shownConflict.Second.BindingId), name: "controls-conflict-second");
        _conflictFeedback.Add(_conflictStatus);
        _conflictFeedback.Add(_firstConflictButton);
        _conflictFeedback.Add(_secondConflictButton);
        _status = PlanetMinerUi.Text(string.Empty, "pm-status", "controls-settings-status");
        panel.Add(_status);

        panel.Add(PlanetMinerUi.Text("적용은 이번 실행에만 반영합니다. 저장하면 다음 실행에도 유지됩니다.", "pm-caption"));
        var actions = new VisualElement { name = "controls-actions" };
        actions.AddToClassList("pm-wrap");
        actions.AddToClassList("pm-session-actions");
        panel.Add(actions);
        _applyButton = PlanetMinerUi.Button("적용", () => RequestApply(ApplyIntent.Apply), name: "apply-controls");
        _saveButton = PlanetMinerUi.Button("설정 저장", () => RequestApply(ApplyIntent.Save), "pm-button--accent", "save-controls");
        _closeButton = PlanetMinerUi.Button("닫기", RequestClose, name: "close-controls");
        actions.Add(_applyButton);
        actions.Add(_saveButton);
        actions.Add(_closeButton);
        var resetArea = new VisualElement { name = "controls-reset-area" };
        resetArea.AddToClassList("pm-controls-reset-area");
        resetArea.Add(_resetButton);
        panel.Add(resetArea);

        VisualElement capture = GameSessionStartView.AddModal(root, "binding-capture", "바꿀 키를 누르세요", out _captureBackdrop);
        capture.AddToClassList("pm-controls-capture");
        capture.RegisterCallback<NavigationSubmitEvent>(OnCaptureNavigationSubmit, TrickleDown.TrickleDown);
        capture.RegisterCallback<NavigationMoveEvent>(OnCaptureNavigationMove, TrickleDown.TrickleDown);
        _captureStatus = PlanetMinerUi.Text(string.Empty, "pm-section__title", "binding-capture-status");
        _captureCurrentKey = PlanetMinerUi.Text(string.Empty, "pm-caption", "binding-capture-current");
        capture.Add(_captureStatus);
        capture.Add(_captureCurrentKey);
        _mouseCaptureArea = new VisualElement { name = "mouse-capture-area", focusable = true };
        _mouseCaptureArea.AddToClassList("pm-controls-mouse-capture");
        _mouseCaptureArea.Add(PlanetMinerUi.Text("마우스 버튼은 이 영역에서 누르세요."));
        capture.Add(_mouseCaptureArea);
        capture.Add(PlanetMinerUi.Text("Esc는 취소입니다. 입력 영역에서는 Enter와 Space를 지정하고, Tab으로 버튼에 이동한 뒤 Enter나 Space로 실행합니다.", "pm-caption"));
        _captureCancelButton = PlanetMinerUi.Button("취소", () => EndCapture(), "pm-session-safe-action", "cancel-binding-capture");
        _assignEscapeButton = PlanetMinerUi.Button("Esc를 건설 취소 키로 지정", () => EndCapture(EscapePath), name: "assign-escape");
        _assignTabButton = PlanetMinerUi.Button("Tab 지정", () => EndCapture("<Keyboard>/tab"), name: "assign-tab");
        _resetBindingButton = PlanetMinerUi.Button("이 키만 기본값", () => EndCapture(_capturing?.DefaultPath), name: "reset-binding");
        capture.Add(_captureCancelButton);
        capture.Add(_resetBindingButton);
        capture.Add(_assignTabButton);
        capture.Add(_assignEscapeButton);

        VisualElement confirm = GameSessionStartView.AddModal(root, "controls-confirm-close", "조작 설정 변경", out _confirmBackdrop);
        confirm.Add(PlanetMinerUi.Text("저장하면 다음 실행에도 유지합니다. 버리면 마지막으로 적용한 설정으로 돌아갑니다."));
        _closeStatus = PlanetMinerUi.Text(string.Empty, "pm-warning", "controls-close-status");
        confirm.Add(_closeStatus);
        _keepEditingButton = PlanetMinerUi.Button("계속 편집", KeepEditing, "pm-session-safe-action", "keep-editing-controls");
        confirm.Add(_keepEditingButton);
        confirm.Add(PlanetMinerUi.Button("저장하고 닫기", () => RequestApply(ApplyIntent.SaveAndClose), name: "save-close-controls"));
        confirm.Add(PlanetMinerUi.Button("이번 실행만 적용", () => RequestApply(ApplyIntent.ApplyAndClose), name: "apply-close-controls"));
        confirm.Add(PlanetMinerUi.Button("변경 버리기", _close, "pm-session-danger", "discard-controls"));

        VisualElement reset = GameSessionStartView.AddModal(root, "controls-confirm-reset", "전체 기본값으로 되돌릴까요?", out _resetBackdrop);
        reset.Add(PlanetMinerUi.Text("지금 편집 중인 값이 사라집니다. 취소하면 편집값을 유지합니다."));
        _cancelResetButton = PlanetMinerUi.Button("취소", KeepEditing, "pm-session-safe-action", "cancel-reset-controls");
        reset.Add(_cancelResetButton);
        reset.Add(PlanetMinerUi.Button("기본값으로 되돌리기", ResetDraft, "pm-session-danger", "confirm-reset-controls"));

        VisualElement duplicate = GameSessionStartView.AddModal(root, "controls-confirm-conflicts", "이동 키가 겹칩니다", out _duplicateBackdrop);
        _duplicateWarning = PlanetMinerUi.Text(string.Empty, "pm-warning", "controls-duplicate-warning");
        duplicate.Add(_duplicateWarning);
        _editDuplicateButton = PlanetMinerUi.Button("키 다시 편집", () =>
        {
            KeepEditing();
            FocusBinding(_shownConflict.First.BindingId);
        }, "pm-session-safe-action", "edit-conflicting-controls");
        duplicate.Add(_editDuplicateButton);
        duplicate.Add(PlanetMinerUi.Button("중복 키 적용", ConfirmConflicts, name: "accept-conflicting-controls"));
        Close();
    }

    public void Open(string loadStatus)
    {
        _applied = _input.GetSettings();
        _appliedTextScale = PlanetMinerUi.GetTextScale(_input);
        _draftOverrides.Clear();
        foreach (WorldInputBindingOverride entry in _applied.BindingOverrides)
        {
            if (entry.OverridePath != null)
            {
                _draftOverrides.Add(entry.BindingId, entry.OverridePath);
            }
        }
        SetZoom(_applied.Camera.ZoomSpeed);
        SetScale(_appliedTextScale);
        _preferencesSaveFailed = false;
        bool ready = _input.IsReady;
        _bindings = ready ? _input.GetRebindableBindings() : Array.Empty<WorldInputBindingDescriptor>();
        _zoomSlider.SetEnabled(ready);
        _zoomSpeed.SetEnabled(ready);
        _textScale.SetEnabled(ready);
        _applyButton.SetEnabled(ready);
        _saveButton.SetEnabled(ready);
        _resetButton.SetEnabled(ready);
        _bindingList.Clear();
        _bindingButtons.Clear();
        if (ready)
        {
            CreateBindingRows();
        }
        _bindingList.scrollOffset = Vector2.zero;
        UpdateBindingGroup();
        UpdateBindingPresentation();
        SetStatus(ready ? loadStatus : "월드 입력 설정을 사용할 수 없습니다.", !ready);
        IsOpen = true;
        RefreshLayers();
        _closeButton.schedule.Execute(() =>
        {
            if (IsOpen && _prompt == SettingsPrompt.None && !_capturing.HasValue)
            {
                _closeButton.Focus();
            }
        });
    }

    public void Close()
    {
        IsOpen = false;
        _prompt = SettingsPrompt.None;
        _pendingApply = ApplyIntent.None;
        EndCapture();
        RefreshLayers();
    }

    internal bool TryHandleBack()
    {
        if (_captureDismissedFrame == Time.frameCount)
        {
            return true;
        }
        if (!IsOpen)
        {
            return false;
        }
        if (_capturing.HasValue)
        {
            EndCapture();
        }
        else if (_prompt != SettingsPrompt.None)
        {
            KeepEditing();
        }
        else
        {
            RequestClose();
        }
        return true;
    }

    public void UpdateCapture()
    {
        if (!_capturing.HasValue)
        {
            return;
        }
        if (!Application.isFocused || (_capturedButton != null && !_capturedButton.device.added))
        {
            EndCapture();
            return;
        }
        if (_captureEscapePressed)
        {
            // 실제 Esc 닫기는 공통 뒤로 가기에서 처리한다. 같은 입력 갱신의 다른 키는 반영하지 않는다.
            _captureEscapePressed = false;
            _capturedButton = null;
            _capturedPath = null;
            return;
        }
        if (_capturedButton != null && !_capturedButton.isPressed)
        {
            // 버튼을 놓을 때까지 모달을 유지해 클릭과 Submit이 아래 컨트롤에 닿지 않게 한다.
            EndCapture(_capturedPath);
        }
    }

    private void RequestClose()
    {
        if (!IsOpen || _capturing.HasValue || _prompt != SettingsPrompt.None)
        {
            return;
        }
        if (!HasChanges() && !_preferencesSaveFailed)
        {
            _close();
            return;
        }

        ShowPrompt(SettingsPrompt.Close, _keepEditingButton);
    }

    private void KeepEditing()
    {
        Button target = _prompt == SettingsPrompt.Reset ? _resetButton : _closeButton;
        _pendingApply = ApplyIntent.None;
        ShowPrompt(SettingsPrompt.None, target);
    }

    private void ShowPrompt(SettingsPrompt prompt, Button focus)
    {
        _prompt = prompt;
        RefreshLayers();
        focus.schedule.Execute(() =>
        {
            if (IsOpen && _prompt == prompt)
            {
                focus.Focus();
            }
        });
    }

    private void RequestApply(ApplyIntent intent)
    {
        if (_opposingConflicts > 0)
        {
            _pendingApply = intent;
            _duplicateWarning.text = _opposingConflicts == 1 ? DescribeConflict(_shownConflict, opposing: true) :
                $"{DescribeConflict(_shownConflict, opposing: true)} 상반된 중복 배치가 {_opposingConflicts}개 있습니다.";
            ShowPrompt(SettingsPrompt.Conflicts, _editDuplicateButton);
            return;
        }
        ApplyRequestedSettings(intent);
    }

    private void ConfirmConflicts()
    {
        ApplyIntent intent = _pendingApply;
        _pendingApply = ApplyIntent.None;
        if (intent != ApplyIntent.None)
        {
            ApplyRequestedSettings(intent);
        }
    }

    private void ApplyRequestedSettings(ApplyIntent intent)
    {
        bool close = intent is ApplyIntent.ApplyAndClose or ApplyIntent.SaveAndClose;
        bool save = intent is ApplyIntent.Save or ApplyIntent.SaveAndClose;
        if (Apply(save) && close)
        {
            _close();
            return;
        }
        if (close || _prompt == SettingsPrompt.Conflicts)
        {
            ShowPrompt(close ? SettingsPrompt.Close : SettingsPrompt.None, close ? _keepEditingButton : _applyButton);
        }
    }

    private bool HasChanges()
    {
        if (_applied.Camera.ZoomSpeed != _zoomSpeed.value || _appliedTextScale != _textScale.value)
        {
            return true;
        }
        foreach (var binding in _bindings)
        {
            string applied = binding.DefaultPath;
            foreach (var entry in _applied.BindingOverrides)
            {
                if (entry.BindingId == binding.BindingId && entry.OverridePath != null)
                {
                    applied = entry.OverridePath;
                    break;
                }
            }
            if (!string.Equals(applied, DraftPath(binding), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private bool Apply(bool save)
    {
        if (!IsOpen || _capturing.HasValue || !_input.IsReady)
        {
            SetStatus("월드 입력 설정을 사용할 수 없습니다.", true);
            return false;
        }
        CameraMovementSettings camera = _applied.Camera;
        camera.ZoomSpeed = _zoomSpeed.value;
        var replacements = new WorldInputBindingOverride[_draftOverrides.Count];
        int index = 0;
        foreach (var entry in _draftOverrides)
        {
            replacements[index++] = new WorldInputBindingOverride { BindingId = entry.Key, OverridePath = entry.Value };
        }
        var settings = new WorldInputSettings { Camera = camera, BindingOverrides = replacements };
        if (!_input.TryApplySettings(settings, out string error))
        {
            SetStatus(error, true);
            return false;
        }

        _applied = _input.GetSettings();
        _appliedTextScale = _textScale.value;
        PlanetMinerUi.SetTextScale(_input, _appliedTextScale);
        UpdateScalePreview(_appliedTextScale);
        if (!save)
        {
            SetStatus("이번 실행에 조작 설정을 적용했습니다.");
            return true;
        }

        bool saved = WorldInputSettingsPreferences.TrySave(_applied, _appliedTextScale);
        _preferencesSaveFailed = !saved;
        SetStatus(saved ? "다음 실행에도 조작 설정을 유지합니다."
            : "이번 실행에 적용했습니다. 로컬 저장에 실패했습니다.", !saved);
        return saved;
    }

    private void RequestReset()
    {
        if (HasChanges())
        {
            ShowPrompt(SettingsPrompt.Reset, _cancelResetButton);
            return;
        }
        ResetDraft();
    }

    private void ResetDraft()
    {
        _draftOverrides.Clear();
        SetZoom(CameraMovementSettings.Default.ZoomSpeed);
        SetScale(WorldInputSettingsPreferences.DefaultTextScale);
        UpdateBindingPresentation();
        SetStatus("기본값을 편집 중입니다. 적용하거나 저장할 수 있습니다.");
        ShowPrompt(SettingsPrompt.None, _resetButton);
    }

    private void SetZoom(float value)
    {
        _zoomSpeed.SetValueWithoutNotify(value);
        SyncZoomSlider(value);
    }

    private void SyncZoomSlider(float value)
    {
        if (float.IsFinite(value) && value > 0f)
        {
            _zoomSlider.lowValue = Mathf.Min(0.1f, value);
            _zoomSlider.highValue = Mathf.Max(4f, value);
            _zoomSlider.SetValueWithoutNotify(value);
        }
    }

    private void SetScale(float value)
    {
        _textScale.SetValueWithoutNotify(value);
        UpdateScalePreview(value);
    }

    private void UpdateScalePreview(float value)
    {
        _scalePercent.text = $"{Mathf.RoundToInt(value * 100f)}%";
        float previewScale = value / _appliedTextScale;
        _scalePreview.style.fontSize = 14f * previewScale;
        _scalePreview.style.minHeight = 22f * previewScale;
    }

    private void ScrollToGroup(string groupName)
    {
        VisualElement group = _bindingList.Q(groupName);
        Button first = group?.Q<Button>();
        if (first != null)
        {
            float top = _bindingList.contentContainer.WorldToLocal(group.worldBound.position).y;
            if (float.IsFinite(top))
            {
                _bindingList.scrollOffset = new Vector2(0f, top);
                UpdateBindingGroup();
            }
            first.Focus();
        }
    }

    private void UpdateBindingGroup()
    {
        VisualElement construction = _bindingList.Q("controls-construction");
        float top = construction == null ? float.PositiveInfinity :
            _bindingList.contentContainer.WorldToLocal(construction.worldBound.position).y;
        // 레이아웃 전 두 그룹의 시작 좌표는 모두 0이다.
        _bindingGroup.text = top > 0f && _bindingList.scrollOffset.y + 0.5f >= top ? "건설" : "카메라";
    }

    private void FocusBinding(string bindingId)
    {
        if (bindingId == null || !_bindingButtons.TryGetValue(bindingId, out Button button))
        {
            return;
        }
        button.schedule.Execute(() =>
        {
            if (IsOpen && _prompt == SettingsPrompt.None)
            {
                _bindingList.ScrollTo(button);
                button.Focus();
            }
        });
    }

    private void CreateBindingRows()
    {
        VisualElement section = null;
        bool first = true;
        bool camera = false;
        var rows = new Dictionary<(string Action, string Part), VisualElement>();
        foreach (WorldInputBindingDescriptor binding in _bindings)
        {
            bool cameraAction = binding.ActionName.StartsWith("Player/", StringComparison.Ordinal);
            if (first || cameraAction != camera)
            {
                first = false;
                camera = cameraAction;
                section = new VisualElement();
                section.name = camera ? "controls-camera" : "controls-construction";
                section.AddToClassList("pm-controls-binding-section");
                _bindingList.Add(section);
                if (!camera)
                {
                    section.RegisterCallback<GeometryChangedEvent>(_ => UpdateBindingGroup());
                }
            }
            var key = (binding.ActionName, binding.Name);
            if (!rows.TryGetValue(key, out VisualElement row))
            {
                row = AddBindingRow(section, BindingTitle(binding));
                rows.Add(key, row);
            }
            WorldInputBindingDescriptor descriptor = binding;
            Button change = PlanetMinerUi.Button(string.Empty, () => StartCapture(descriptor),
                "pm-controls-binding-change", "change-" + binding.BindingId);
            row.Add(change);
            _bindingButtons.Add(binding.BindingId, change);
        }
        foreach (VisualElement row in rows.Values)
        {
            if (row.childCount == 2)
            {
                row.Add(PlanetMinerUi.Text("—", "pm-controls-column"));
            }
        }
    }

    private static VisualElement AddBindingRow(VisualElement section, string description)
    {
        var row = new VisualElement();
        row.AddToClassList("pm-controls-binding-row");
        row.Add(PlanetMinerUi.Text(description, "pm-controls-binding-label"));
        section.Add(row);
        return row;
    }

    private void UpdateBindingPresentation()
    {
        _shownConflict = default;
        _opposingConflicts = 0;
        for (int i = 0; i < _bindings.Length; i++)
        {
            var binding = _bindings[i];
            Button button = _bindingButtons[binding.BindingId];
            string path = DraftPath(binding);
            button.text = FormatPath(path);
            button.tooltip = ClickNotice(path) ?? $"기본값 {FormatPath(binding.DefaultPath)}";
            button.EnableInClassList("pm-controls-conflict", false);
        }
        for (int i = 0; i < _bindings.Length; i++)
        {
            var first = _bindings[i];
            string path = DraftPath(first);
            if (string.IsNullOrEmpty(path) || IsHeldModifier(first))
            {
                continue;
            }
            for (int j = i + 1; j < _bindings.Length; j++)
            {
                var second = _bindings[j];
                if (IsHeldModifier(second) || (first.ActionName == second.ActionName && first.Name == second.Name) ||
                    !WorldInputBindingUtility.SameButton(path, DraftPath(second)))
                {
                    continue;
                }
                bool opposing = first.ActionName == MoveAction && second.ActionName == MoveAction &&
                    AreOpposingDirections(first.Name, second.Name);
                if (_shownConflict.Path == null || (opposing && _opposingConflicts == 0))
                {
                    _shownConflict = (first, second, path);
                }
                if (opposing)
                {
                    _opposingConflicts++;
                }
                MarkConflict(first, second);
                MarkConflict(second, first);
            }
        }
        bool hasConflict = _shownConflict.Path != null;
        PlanetMinerUi.Show(_conflictFeedback, hasConflict);
        if (hasConflict)
        {
            _conflictStatus.text = DescribeConflict(_shownConflict, _opposingConflicts > 0);
            _firstConflictButton.text = CaptureTitle(_shownConflict.First);
            _secondConflictButton.text = CaptureTitle(_shownConflict.Second);
        }
    }

    private static string ClickNotice(string path)
    {
        if (WorldInputBindingUtility.UsesPrimaryClick(path))
        {
            return "이 키를 적용하면 왼쪽 클릭의 월드 선택, 배치와 설정 붙여넣기가 중지됩니다.";
        }
        return WorldInputBindingUtility.UsesSecondaryClick(path)
            ? "이 키를 적용하면 오른쪽 클릭의 도구 해제, 설정 복사와 철거가 중지됩니다."
            : null;
    }

    private void MarkConflict(in WorldInputBindingDescriptor binding, in WorldInputBindingDescriptor other)
    {
        Button button = _bindingButtons[binding.BindingId];
        button.tooltip = $"중복 키 / {CaptureTitle(other)}";
        button.EnableInClassList("pm-controls-conflict", true);
    }

    private static string DescribeConflict(
        (WorldInputBindingDescriptor First, WorldInputBindingDescriptor Second, string Path) conflict, bool opposing)
    {
        string path = FormatPath(conflict.Path);
        return opposing
            ? $"{PartTitle(conflict.First.Name)} / {PartTitle(conflict.Second.Name)} 이동에 {path} 키가 중복됩니다."
            : $"{CaptureTitle(conflict.First)} / {CaptureTitle(conflict.Second)}에 {path} 키가 중복됩니다.";
    }

    private static bool AreOpposingDirections(string first, string second) =>
        (first, second) is ("up", "down") or ("down", "up") or ("left", "right") or ("right", "left");

    private static bool IsHeldModifier(in WorldInputBindingDescriptor binding) =>
        binding.ActionName == SettingsModifierAction || (binding.ActionName == CopyAction && binding.Name == "Modifier");

    private string DraftPath(in WorldInputBindingDescriptor binding) =>
        _draftOverrides.TryGetValue(binding.BindingId, out string path) ? path : binding.DefaultPath;

    private void StartCapture(WorldInputBindingDescriptor binding)
    {
        if (!IsOpen || _capturing.HasValue || _prompt != SettingsPrompt.None)
        {
            return;
        }

        _capturing = binding;
        _captureStatus.text = CaptureTitle(binding);
        _captureCurrentKey.text = $"현재 {FormatPath(DraftPath(binding))} / 기본 {FormatPath(binding.DefaultPath)}";
        PlanetMinerUi.Show(_assignEscapeButton, binding.ActionName == CancelAction);
        RefreshLayers();
        _mouseCaptureArea.schedule.Execute(() =>
        {
            if (_capturing?.BindingId == binding.BindingId)
            {
                _mouseCaptureArea.Focus();
            }
        });
        InputSystem.onEvent += OnBindingEvent;
    }

    private void EndCapture(string path = null)
    {
        if (!_capturing.HasValue)
        {
            return;
        }

        WorldInputBindingDescriptor binding = _capturing.Value;
        InputSystem.onEvent -= OnBindingEvent;
        _capturing = null;
        _capturedButton = null;
        _capturedPath = null;
        _captureEscapePressed = false;
        _captureDismissedFrame = Time.frameCount;
        if (path != null)
        {
            if (string.Equals(path, binding.DefaultPath, StringComparison.OrdinalIgnoreCase))
            {
                _draftOverrides.Remove(binding.BindingId);
            }
            else
            {
                _draftOverrides[binding.BindingId] = path;
            }
            UpdateBindingPresentation();
            SetStatus(ClickNotice(path));
        }
        RefreshLayers();
        Button button = _bindingButtons[binding.BindingId];
        button.schedule.Execute(() =>
        {
            if (IsOpen && !_capturing.HasValue && _prompt == SettingsPrompt.None)
            {
                button.Focus();
            }
        });
    }

    private void RefreshLayers()
    {
        PlanetMinerUi.Show(_backdrop, IsOpen && !_capturing.HasValue && _prompt == SettingsPrompt.None);
        PlanetMinerUi.Show(_captureBackdrop, IsOpen && _capturing.HasValue);
        PlanetMinerUi.Show(_confirmBackdrop, IsOpen && _prompt == SettingsPrompt.Close);
        PlanetMinerUi.Show(_resetBackdrop, IsOpen && _prompt == SettingsPrompt.Reset);
        PlanetMinerUi.Show(_duplicateBackdrop, IsOpen && _prompt == SettingsPrompt.Conflicts);
    }

    private void OnBindingEvent(InputEventPtr inputEvent, InputDevice device)
    {
        if ((device is not Keyboard && device is not Mouse) ||
            (inputEvent.type != StateEvent.Type && inputEvent.type != DeltaStateEvent.Type))
        {
            return;
        }
        if (device is Keyboard keyboard && HandleCaptureNavigationKey(inputEvent, keyboard))
        {
            return;
        }
        if (_captureEscapePressed || _capturedButton != null || (device is Mouse mouse && !IsInMouseCaptureArea(mouse, inputEvent)))
        {
            return;
        }
        bool actionFocused = _captureBackdrop.focusController?.focusedElement is Button;
        foreach (InputControl control in inputEvent.EnumerateChangedControls(device, 0.5f))
        {
            if (control is KeyControl key && key.keyCode != Key.Escape && key.keyCode != Key.Tab &&
                (!actionFocused || (key.keyCode != Key.Enter &&
                    key.keyCode != Key.NumpadEnter && key.keyCode != Key.Space)))
            {
                _capturedButton = key;
                _capturedPath = "<Keyboard>/" + key.name;
                return;
            }
            if (device is Mouse pointer && control is ButtonControl button &&
                (button == pointer.leftButton || button == pointer.rightButton || button == pointer.middleButton ||
                    button == pointer.backButton || button == pointer.forwardButton))
            {
                _capturedButton = button;
                _capturedPath = "<Mouse>/" + button.name;
                return;
            }
        }
    }

    private bool HandleCaptureNavigationKey(InputEventPtr inputEvent, Keyboard keyboard)
    {
        if (IsNewPress(inputEvent, keyboard.escapeKey))
        {
            _captureEscapePressed = true;
            return true;
        }
        if (!IsNewPress(inputEvent, keyboard.tabKey))
        {
            return false;
        }

        // Shift+Tab은 탐색으로 사용한다. 먼저 눌린 Shift를 단독 지정 후보에서 뺀다.
        if (_capturedButton == keyboard.leftShiftKey || _capturedButton == keyboard.rightShiftKey)
        {
            _capturedButton = null;
            _capturedPath = null;
        }
        return true;
    }

    private static bool IsNewPress(InputEventPtr inputEvent, KeyControl key) =>
        !key.isPressed && key.ReadValueFromEvent(inputEvent, out float value) && value >= 0.5f;

    private static void OnCaptureNavigationMove(NavigationMoveEvent evt)
    {
        if (evt.direction is not (NavigationMoveEvent.Direction.Next or NavigationMoveEvent.Direction.Previous))
        {
            evt.StopImmediatePropagation();
        }
    }

    private void OnCaptureNavigationSubmit(NavigationSubmitEvent evt)
    {
        if (_capturedButton != null || (evt.target != _assignEscapeButton &&
            evt.target != _captureCancelButton && evt.target != _resetBindingButton && evt.target != _assignTabButton))
        {
            evt.StopImmediatePropagation();
        }
    }

    private bool IsInMouseCaptureArea(Mouse mouse, InputEventPtr inputEvent)
    {
        IPanel panel = _mouseCaptureArea.panel;
        if (panel == null)
        {
            return false;
        }
        if (!mouse.position.ReadValueFromEvent(inputEvent, out Vector2 position))
        {
            position = mouse.position.ReadValue();
        }
        Vector2 panelPosition = RuntimePanelUtils.ScreenToPanel(panel, new Vector2(position.x, Screen.height - position.y));
        return _mouseCaptureArea.worldBound.Contains(panelPosition);
    }

    private void SetStatus(string message, bool error = false)
    {
        _status.text = message ?? string.Empty;
        _status.EnableInClassList("pm-warning", error);
        PlanetMinerUi.Show(_status, !string.IsNullOrEmpty(message));
        _closeStatus.text = error ? _status.text : string.Empty;
        PlanetMinerUi.Show(_closeStatus, !string.IsNullOrEmpty(_closeStatus.text));
    }

    private static string FormatPath(string path) => path?.ToLowerInvariant() switch
    {
        null or "" => "미지정",
        "<keyboard>/uparrow" => "↑",
        "<keyboard>/downarrow" => "↓",
        "<keyboard>/leftarrow" => "←",
        "<keyboard>/rightarrow" => "→",
        "<keyboard>/escape" => "Esc",
        "<keyboard>/leftshift" => "왼쪽 Shift",
        "<keyboard>/rightshift" => "오른쪽 Shift",
        "<keyboard>/leftctrl" => "왼쪽 Ctrl",
        "<keyboard>/rightctrl" => "오른쪽 Ctrl",
        "<mouse>/leftbutton" or "<mouse>/press" => "마우스 왼쪽",
        "<mouse>/rightbutton" => "마우스 오른쪽",
        "<mouse>/middlebutton" => "마우스 가운데",
        "<mouse>/backbutton" => "마우스 뒤로",
        "<mouse>/forwardbutton" => "마우스 앞으로",
        _ => InputControlPath.ToHumanReadableString(path, InputControlPath.HumanReadableStringOptions.OmitDevice)
    };

    private static string BindingTitle(in WorldInputBindingDescriptor binding)
    {
        string part = PartTitle(binding.Name);
        if (binding.ActionName == MoveAction)
        {
            return part;
        }
        string action = ActionTitle(binding.ActionName);
        return part == null ? action : $"{action} / {part}";
    }

    private static string CaptureTitle(in WorldInputBindingDescriptor binding) => binding.ActionName == MoveAction
        ? $"카메라 이동 / {PartTitle(binding.Name)}"
        : BindingTitle(binding);

    private static string PartTitle(string name) => name switch
    {
        "up" => "위",
        "down" => "아래",
        "left" => "왼쪽",
        "right" => "오른쪽",
        "Modifier" => "조합 키",
        "Button" => "실행 키",
        _ => null
    };

    private static string ActionTitle(string action) => action switch
    {
        "Player/Sprint" => "카메라 가속",
        "Construction/Rotate" => "건설 방향 회전",
        CopyAction => "범위 복사",
        CancelAction => "건설 도구 / 선택 해제",
        SettingsModifierAction => "건물 설정 복사 / 적용 조합",
        _ when action.StartsWith("Construction/SelectSlot", StringComparison.Ordinal) =>
            $"건설 도구 슬롯 {action.Substring("Construction/SelectSlot".Length)}",
        _ => action
    };
}
