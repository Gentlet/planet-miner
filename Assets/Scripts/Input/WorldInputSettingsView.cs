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

    private readonly WorldInputController _input;
    private readonly Action _close;
    private readonly VisualElement _backdrop;
    private readonly Slider _zoomSlider;
    private readonly FloatField _zoomSpeed;
    private readonly Slider _textScale;
    private readonly ScrollView _bindingList;
    private readonly Button _applyButton;
    private readonly Button _saveButton;
    private readonly Button _resetButton;
    private readonly Button _closeButton;
    private readonly Label _status;
    private readonly Label _conflictStatus;
    private readonly VisualElement _captureBackdrop;
    private readonly VisualElement _mouseCaptureArea;
    private readonly Button _captureCancelButton;
    private readonly Button _assignEscapeButton;
    private readonly Button _resetBindingButton;
    private readonly Label _captureStatus;
    private readonly Label _captureCurrentKey;
    private readonly VisualElement _confirmBackdrop;
    private readonly Button _keepEditingButton;
    private readonly Button _applyAndCloseButton;
    private readonly Dictionary<string, string> _draftOverrides = new();
    private readonly Dictionary<string, Button> _bindingButtons = new();
    private WorldInputBindingDescriptor[] _bindings = Array.Empty<WorldInputBindingDescriptor>();
    private WorldInputSettings _applied;
    private float _appliedTextScale;
    private WorldInputBindingDescriptor? _capturing;
    private ButtonControl _capturedButton;
    private string _capturedPath;
    private bool _captureEscapePressed;
    private int _captureDismissedFrame = -1;
    private bool _confirmingClose;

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
        _resetButton = PlanetMinerUi.Button("전체 기본값", ResetDraft, name: "reset-controls");
        navigation.Add(_resetButton);

        var zoomRow = new VisualElement { name = "zoom-row" };
        zoomRow.AddToClassList("pm-controls-zoom-row");
        panel.Add(zoomRow);
        _zoomSlider = new Slider("줌 감도", 0.1f, 4f) { name = "zoom-slider" };
        _zoomSpeed = new FloatField { name = "zoom-sensitivity", isDelayed = true };
        _zoomSpeed.tooltip = "마우스 휠 한 칸당 줌 변화량";
        zoomRow.Add(_zoomSlider);
        zoomRow.Add(_zoomSpeed);
        zoomRow.Add(PlanetMinerUi.Text($"기본 {CameraMovementSettings.Default.ZoomSpeed:0.##}", "pm-caption"));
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

        _textScale = new Slider("글자 크기", WorldInputSettingsPreferences.MinTextScale,
            WorldInputSettingsPreferences.MaxTextScale) { name = "ui-text-scale", showInputField = true };
        _textScale.RegisterValueChangedCallback(_ => SetStatus(null));
        panel.Add(_textScale);
        _bindingList = new ScrollView { name = "controls-bindings" };
        _bindingList.AddToClassList("pm-controls-bindings");
        panel.Add(_bindingList);
        _conflictStatus = PlanetMinerUi.Text("함께 작동할 수 있는 동작에 같은 키가 있습니다.", "pm-warning", "controls-conflicts");
        panel.Add(_conflictStatus);
        _status = PlanetMinerUi.Text(string.Empty, "pm-status", "controls-settings-status");
        panel.Add(_status);

        panel.Add(PlanetMinerUi.Text("적용은 이번 실행에만 반영합니다. 저장하면 다음 실행에도 유지됩니다.", "pm-caption"));
        var actions = new VisualElement { name = "controls-actions" };
        actions.AddToClassList("pm-wrap");
        actions.AddToClassList("pm-session-actions");
        panel.Add(actions);
        _applyButton = PlanetMinerUi.Button("적용", () => Apply(false), name: "apply-controls");
        _saveButton = PlanetMinerUi.Button("설정 저장", () => Apply(true), "pm-button--accent", "save-controls");
        _closeButton = PlanetMinerUi.Button("닫기", RequestClose, name: "close-controls");
        actions.Add(_applyButton);
        actions.Add(_saveButton);
        actions.Add(_closeButton);

        VisualElement capture = GameSessionStartView.AddModal(root, "binding-capture", "바꿀 키를 누르세요", out _captureBackdrop);
        capture.AddToClassList("pm-controls-capture");
        capture.RegisterCallback<NavigationSubmitEvent>(OnCaptureNavigationSubmit, TrickleDown.TrickleDown);
        capture.RegisterCallback<NavigationMoveEvent>(evt => evt.StopImmediatePropagation(), TrickleDown.TrickleDown);
        _captureStatus = PlanetMinerUi.Text(string.Empty, "pm-section__title", "binding-capture-status");
        _captureCurrentKey = PlanetMinerUi.Text(string.Empty, "pm-caption", "binding-capture-current");
        capture.Add(_captureStatus);
        capture.Add(_captureCurrentKey);
        _mouseCaptureArea = new VisualElement { name = "mouse-capture-area", focusable = true };
        _mouseCaptureArea.AddToClassList("pm-controls-mouse-capture");
        _mouseCaptureArea.Add(PlanetMinerUi.Text("마우스 키는 이 영역에서 누르세요."));
        capture.Add(_mouseCaptureArea);
        capture.Add(PlanetMinerUi.Text("Esc로 취소할 수 있습니다.", "pm-caption"));
        _captureCancelButton = PlanetMinerUi.Button("취소", () => EndCapture(), "pm-session-safe-action", "cancel-binding-capture");
        _assignEscapeButton = PlanetMinerUi.Button("Esc를 건설 취소 키로 지정", () => EndCapture(EscapePath), name: "assign-escape");
        _resetBindingButton = PlanetMinerUi.Button("이 키만 기본값", () => EndCapture(_capturing?.DefaultPath), name: "reset-binding");
        capture.Add(_captureCancelButton);
        capture.Add(_resetBindingButton);
        capture.Add(_assignEscapeButton);

        VisualElement confirm = GameSessionStartView.AddModal(root, "controls-confirm-close", "조작 설정 변경을 적용할까요?", out _confirmBackdrop);
        confirm.Add(PlanetMinerUi.Text("적용하면 이번 실행에 반영됩니다. 버리면 마지막으로 적용한 설정으로 돌아갑니다."));
        _keepEditingButton = PlanetMinerUi.Button("계속 편집", KeepEditing, "pm-session-safe-action", "keep-editing-controls");
        _applyAndCloseButton = PlanetMinerUi.Button("적용하고 닫기", ApplyAndClose, name: "apply-close-controls");
        confirm.Add(_keepEditingButton);
        confirm.Add(_applyAndCloseButton);
        confirm.Add(PlanetMinerUi.Button("변경 버리기", _close, "pm-session-danger", "discard-controls"));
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
        _textScale.SetValueWithoutNotify(_appliedTextScale);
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
        UpdateBindingPresentation();
        SetStatus(ready ? loadStatus : "월드 입력 설정을 사용할 수 없습니다.", !ready);
        IsOpen = true;
        RefreshLayers();
        _closeButton.schedule.Execute(() =>
        {
            if (IsOpen && !_confirmingClose && !_capturing.HasValue)
            {
                _closeButton.Focus();
            }
        });
    }

    public void Close()
    {
        IsOpen = false;
        _confirmingClose = false;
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
        else if (_confirmingClose)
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
        if (!IsOpen || _capturing.HasValue || _confirmingClose)
        {
            return;
        }
        if (!HasChanges())
        {
            _close();
            return;
        }

        _confirmingClose = true;
        RefreshLayers();
        _keepEditingButton.schedule.Execute(() =>
        {
            if (_confirmingClose)
            {
                _keepEditingButton.Focus();
            }
        });
    }

    private void KeepEditing()
    {
        _confirmingClose = false;
        RefreshLayers();
        _closeButton.Focus();
    }

    private void ApplyAndClose()
    {
        if (Apply(false))
        {
            _close();
            return;
        }
        KeepEditing();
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
        if (!save)
        {
            SetStatus("이번 실행에 조작 설정을 적용했습니다.");
            return true;
        }

        bool saved = WorldInputSettingsPreferences.TrySave(_applied, _appliedTextScale);
        SetStatus(saved ? "다음 실행에도 조작 설정을 유지합니다."
            : "이번 실행에 적용했습니다. 로컬 저장에 실패했습니다.", !saved);
        return true;
    }

    private void ResetDraft()
    {
        _draftOverrides.Clear();
        SetZoom(CameraMovementSettings.Default.ZoomSpeed);
        _textScale.SetValueWithoutNotify(WorldInputSettingsPreferences.DefaultTextScale);
        UpdateBindingPresentation();
        SetStatus("기본값을 편집 중입니다. 적용하거나 저장할 수 있습니다.");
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

    private void ScrollToGroup(string groupName)
    {
        VisualElement group = _bindingList.Q(groupName);
        if (group != null)
        {
            _bindingList.ScrollTo(group);
        }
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
                section = PlanetMinerUi.Section(_bindingList.contentContainer, camera ? "카메라" : "건설");
                section.name = camera ? "controls-camera" : "controls-construction";
                section.AddToClassList("pm-controls-binding-section");
                var heading = AddBindingRow(section, string.Empty);
                heading.Add(PlanetMinerUi.Text("기본 키", "pm-controls-column"));
                heading.Add(PlanetMinerUi.Text("보조 키", "pm-controls-column"));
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
        bool hasConflict = false;
        foreach (var binding in _bindings)
        {
            Button button = _bindingButtons[binding.BindingId];
            string path = DraftPath(binding);
            string conflict = FindConflict(binding, path);
            button.text = FormatPath(path);
            button.tooltip = conflict == null ? $"기본값 {FormatPath(binding.DefaultPath)}" : $"중복 키 / {conflict}";
            button.EnableInClassList("pm-controls-conflict", conflict != null);
            hasConflict |= conflict != null;
        }
        PlanetMinerUi.Show(_conflictStatus, hasConflict);
    }

    private string FindConflict(in WorldInputBindingDescriptor binding, string path)
    {
        if (string.IsNullOrEmpty(path) || IsHeldModifier(binding))
        {
            return null;
        }
        foreach (var other in _bindings)
        {
            if (IsHeldModifier(other) || (binding.ActionName == other.ActionName && binding.Name == other.Name))
            {
                continue;
            }
            if (string.Equals(path, DraftPath(other), StringComparison.OrdinalIgnoreCase))
            {
                return BindingTitle(other);
            }
        }
        return null;
    }

    private static bool IsHeldModifier(in WorldInputBindingDescriptor binding) =>
        binding.ActionName == SettingsModifierAction || (binding.ActionName == CopyAction && binding.Name == "Modifier");

    private string DraftPath(in WorldInputBindingDescriptor binding) =>
        _draftOverrides.TryGetValue(binding.BindingId, out string path) ? path : binding.DefaultPath;

    private void StartCapture(WorldInputBindingDescriptor binding)
    {
        if (!IsOpen || _capturing.HasValue || _confirmingClose)
        {
            return;
        }

        _capturing = binding;
        _captureStatus.text = CaptureTitle(binding);
        _captureCurrentKey.text = $"현재 {FormatPath(DraftPath(binding))} / 기본 {FormatPath(binding.DefaultPath)}";
        PlanetMinerUi.Show(_assignEscapeButton, binding.ActionName == CancelAction);
        RefreshLayers();
        _captureCancelButton.schedule.Execute(() =>
        {
            if (_capturing?.BindingId == binding.BindingId)
            {
                _captureCancelButton.Focus();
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
            SetStatus(null);
        }
        RefreshLayers();
        Button button = _bindingButtons[binding.BindingId];
        button.schedule.Execute(() =>
        {
            if (IsOpen && !_capturing.HasValue && !_confirmingClose)
            {
                button.Focus();
            }
        });
    }

    private void RefreshLayers()
    {
        PlanetMinerUi.Show(_backdrop, IsOpen && !_capturing.HasValue && !_confirmingClose);
        PlanetMinerUi.Show(_captureBackdrop, IsOpen && _capturing.HasValue);
        PlanetMinerUi.Show(_confirmBackdrop, IsOpen && _confirmingClose);
    }

    private void OnBindingEvent(InputEventPtr inputEvent, InputDevice device)
    {
        if ((device is not Keyboard && device is not Mouse) ||
            (inputEvent.type != StateEvent.Type && inputEvent.type != DeltaStateEvent.Type))
        {
            return;
        }
        if (device is Keyboard keyboard && !keyboard.escapeKey.isPressed &&
            keyboard.escapeKey.ReadValueFromEvent(inputEvent, out float escapeValue) && escapeValue >= 0.5f)
        {
            _captureEscapePressed = true;
            return;
        }
        if (_captureEscapePressed || _capturedButton != null || (device is Mouse mouse && !IsInMouseCaptureArea(mouse, inputEvent)))
        {
            return;
        }
        bool actionFocused = _captureBackdrop.focusController?.focusedElement is Button;
        foreach (InputControl control in inputEvent.EnumerateChangedControls(device, 0.5f))
        {
            if (control is KeyControl key && key.keyCode != Key.Escape &&
                (!actionFocused || (key.keyCode != Key.Tab && key.keyCode != Key.Enter &&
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

    private void OnCaptureNavigationSubmit(NavigationSubmitEvent evt)
    {
        if (_capturedButton != null || (evt.target != _assignEscapeButton &&
            evt.target != _captureCancelButton && evt.target != _resetBindingButton))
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
        "<mouse>/leftbutton" => "마우스 왼쪽",
        "<mouse>/rightbutton" => "마우스 오른쪽",
        "<mouse>/middlebutton" => "마우스 가운데",
        "<mouse>/backbutton" => "마우스 뒤로",
        "<mouse>/forwardbutton" => "마우스 앞으로",
        _ => InputControlPath.ToHumanReadableString(path, InputControlPath.HumanReadableStringOptions.OmitDevice)
    };

    private static string BindingTitle(in WorldInputBindingDescriptor binding)
    {
        string part = PartTitle(binding.Name);
        if (binding.ActionName == "Player/Move")
        {
            return part;
        }
        string action = ActionTitle(binding.ActionName);
        return part == null ? action : $"{action} / {part}";
    }

    private static string CaptureTitle(in WorldInputBindingDescriptor binding) => binding.ActionName == "Player/Move"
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
        "Construction/RangeDemolish" => "범위 철거 / 회수",
        CancelAction => "건설 도구 / 선택 해제",
        SettingsModifierAction => "건물 설정 복사 / 적용 조합",
        _ when action.StartsWith("Construction/SelectSlot", StringComparison.Ordinal) =>
            $"건설 도구 슬롯 {action.Substring("Construction/SelectSlot".Length)}",
        _ => action
    };
}
