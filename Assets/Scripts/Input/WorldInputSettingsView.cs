using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UIElements;

internal sealed class WorldInputSettingsView
{
    private readonly WorldInputController _input;
    private readonly VisualElement _backdrop;
    private readonly VisualElement _form;
    private readonly FloatField _zoomSpeed;
    private readonly ScrollView _bindingList;
    private readonly Button _applyButton;
    private readonly Button _saveButton;
    private readonly Label _status;
    private readonly VisualElement _capturePrompt;
    private readonly VisualElement _mouseCaptureArea;
    private readonly Label _captureStatus;
    private readonly Dictionary<string, string> _draftOverrides = new();
    private readonly Dictionary<string, Button> _bindingButtons = new();

    private WorldInputSettings _draft;
    private string _capturingBinding;
    private ButtonControl _capturedButton;
    private string _capturedPath;

    public bool IsOpen { get; private set; }

    public WorldInputSettingsView(VisualElement root, WorldInputController input, Action close)
    {
        _input = input;
        VisualElement panel = GameSessionStartView.AddModal(root, "controls-settings", "조작 설정", out _backdrop);
        panel.AddToClassList("pm-controls-settings");

        _form = new VisualElement { name = "controls-form" };
        _form.AddToClassList("pm-controls-form");
        panel.Add(_form);
        _zoomSpeed = new FloatField("휠 한 칸당 줌 변화량") { name = "zoom-sensitivity" };
        _form.Add(_zoomSpeed);
        _form.Add(PlanetMinerUi.Text("카메라의 직교 크기를 변경하는 월드 단위입니다.", "pm-caption"));
        _form.Add(PlanetMinerUi.Text("키 배치", "pm-section__title", "controls-bindings-heading"));
        _bindingList = new ScrollView { name = "controls-bindings" };
        _bindingList.AddToClassList("pm-controls-bindings");
        _form.Add(_bindingList);

        _status = PlanetMinerUi.Text(string.Empty, "pm-status", "controls-settings-status");
        _form.Add(_status);
        _zoomSpeed.RegisterValueChangedCallback(_ => SetStatus(null, false));
        var actions = new VisualElement { name = "controls-actions" };
        actions.AddToClassList("pm-wrap");
        actions.AddToClassList("pm-session-actions");
        _form.Add(actions);
        _applyButton = PlanetMinerUi.Button("적용", () => Apply(false), name: "apply-controls");
        _saveButton = PlanetMinerUi.Button("설정 저장", () => Apply(true), "pm-button--accent", "save-controls");
        actions.Add(_applyButton);
        actions.Add(_saveButton);
        actions.Add(PlanetMinerUi.Button("닫기", close, name: "close-controls"));

        _capturePrompt = new VisualElement { name = "binding-capture" };
        _capturePrompt.AddToClassList("pm-controls-capture");
        _capturePrompt.RegisterCallback<NavigationSubmitEvent>(StopNavigationSubmit, TrickleDown.TrickleDown);
        _capturePrompt.RegisterCallback<NavigationMoveEvent>(StopNavigationMove, TrickleDown.TrickleDown);
        panel.Add(_capturePrompt);
        _captureStatus = PlanetMinerUi.Text(string.Empty, "pm-title", "binding-capture-status");
        _capturePrompt.Add(_captureStatus);
        _mouseCaptureArea = new VisualElement { name = "mouse-capture-area", focusable = true };
        _mouseCaptureArea.AddToClassList("pm-controls-mouse-capture");
        _mouseCaptureArea.Add(PlanetMinerUi.Text("키보드 키를 누르거나 여기서 마우스 버튼을 누르세요.", "pm-caption"));
        _capturePrompt.Add(_mouseCaptureArea);
        _capturePrompt.Add(PlanetMinerUi.Button("취소", StopCapture, name: "cancel-binding-capture"));
        Close();
    }

    public void Open(string loadStatus)
    {
        _draft = _input.GetSettings();
        _zoomSpeed.SetValueWithoutNotify(_draft.Camera.ZoomSpeed);
        _draftOverrides.Clear();
        foreach (WorldInputBindingOverride entry in _draft.BindingOverrides)
        {
            if (entry.OverridePath != null)
            {
                _draftOverrides.Add(entry.BindingId, entry.OverridePath);
            }
        }

        bool ready = _input.IsReady;
        _zoomSpeed.SetEnabled(ready);
        _applyButton.SetEnabled(ready);
        _saveButton.SetEnabled(ready);
        _bindingList.Clear();
        _bindingButtons.Clear();
        if (ready)
        {
            CreateBindingRows();
        }
        SetStatus(ready ? loadStatus : "월드 입력 설정을 사용할 수 없습니다.", !ready);
        IsOpen = true;
        PlanetMinerUi.Show(_backdrop, true);
    }

    public void Close()
    {
        StopCapture();
        IsOpen = false;
        PlanetMinerUi.Show(_backdrop, false);
    }

    public void UpdateCapture()
    {
        if (_capturingBinding == null)
        {
            return;
        }
        if (!Application.isFocused || (_capturedButton != null && !_capturedButton.device.added))
        {
            StopCapture();
            return;
        }
        if (_capturedButton == null || _capturedButton.isPressed)
        {
            return;
        }

        // 버튼을 뗄 때까지 설정 모달 안에 머물러 클릭/Submit이 아래 컨트롤에 닿지 않게 한다.
        string bindingId = _capturingBinding;
        string path = _capturedPath;
        StopCapture();
        _draftOverrides[bindingId] = path;
        _bindingButtons[bindingId].text = FormatPath(path);
        SetStatus(null, false);
    }

    private void Apply(bool save)
    {
        if (!IsOpen || _capturingBinding != null || !_input.IsReady)
        {
            return;
        }

        _draft.Camera.ZoomSpeed = _zoomSpeed.value;
        var replacements = new WorldInputBindingOverride[_draftOverrides.Count];
        int index = 0;
        foreach (KeyValuePair<string, string> entry in _draftOverrides)
        {
            replacements[index++] = new WorldInputBindingOverride
            {
                BindingId = entry.Key,
                OverridePath = entry.Value
            };
        }
        _draft.BindingOverrides = replacements;
        if (!_input.TryApplySettings(_draft, out string error))
        {
            SetStatus(error, true);
            return;
        }
        if (!save)
        {
            SetStatus("조작 설정을 적용했습니다.", false);
            return;
        }

        bool saved = WorldInputSettingsPreferences.TrySave(_input.GetSettings());
        SetStatus(saved ? "조작 설정을 저장했습니다." : "조작 설정을 적용했습니다. 저장에 실패했습니다.", !saved);
    }

    private void CreateBindingRows()
    {
        string lastAction = null;
        string modifierKey = null;
        VisualElement section = null;
        foreach (WorldInputBindingDescriptor binding in _input.GetRebindableBindings())
        {
            if (binding.ActionName != lastAction)
            {
                lastAction = binding.ActionName;
                section = PlanetMinerUi.Section(_bindingList.contentContainer, ActionTitle(lastAction));
                section.AddToClassList("pm-controls-binding-section");
                section.name = "bindings-" + lastAction.Replace('/', '-').ToLowerInvariant();
                modifierKey = null;
            }
            if (binding.Name == "Modifier")
            {
                modifierKey = FormatPath(binding.DefaultPath);
            }
            string description = BindingTitle(binding.Name, binding.DefaultPath, modifierKey);
            AddBindingRow(section, binding, description);
        }
    }

    private void AddBindingRow(VisualElement section, WorldInputBindingDescriptor binding, string description)
    {
        string bindingId = binding.BindingId;
        string defaultPath = binding.DefaultPath;
        var row = new VisualElement { name = "binding-" + bindingId };
        row.AddToClassList("pm-controls-binding-row");
        section.Add(row);
        row.Add(PlanetMinerUi.Text(description, "pm-controls-binding-label"));
        var change = PlanetMinerUi.Button(FormatPath(binding.EffectivePath), () => StartCapture(bindingId, description),
            "pm-controls-binding-change", "change-" + bindingId);
        change.tooltip = "이 키를 바꿉니다.";
        row.Add(change);
        _bindingButtons.Add(bindingId, change);
        row.Add(PlanetMinerUi.Button("기본값", () =>
        {
            _draftOverrides.Remove(bindingId);
            change.text = FormatPath(defaultPath);
            SetStatus(null, false);
        }, name: "reset-" + bindingId));
    }

    private void StartCapture(string bindingId, string bindingTitle)
    {
        if (!IsOpen || _capturingBinding != null)
        {
            return;
        }

        _capturingBinding = bindingId;
        _form.SetEnabled(false);
        _captureStatus.text = bindingTitle;
        PlanetMinerUi.Show(_capturePrompt, true);
        _mouseCaptureArea.Focus();
        InputSystem.onEvent += OnBindingEvent;
    }

    private void StopCapture()
    {
        if (_capturingBinding != null)
        {
            InputSystem.onEvent -= OnBindingEvent;
        }
        _capturingBinding = null;
        _capturedButton = null;
        _capturedPath = null;
        PlanetMinerUi.Show(_capturePrompt, false);
        _form.SetEnabled(true);
    }

    private void OnBindingEvent(InputEventPtr inputEvent, InputDevice device)
    {
        if (_capturedButton != null || (device is not Keyboard && device is not Mouse) ||
            (inputEvent.type != StateEvent.Type && inputEvent.type != DeltaStateEvent.Type))
        {
            return;
        }
        if (device is Mouse mouse && !IsInMouseCaptureArea(mouse, inputEvent))
        {
            return;
        }

        foreach (InputControl control in inputEvent.EnumerateChangedControls(device, 0.5f))
        {
            if (control is KeyControl key)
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

    private void SetStatus(string message, bool error)
    {
        _status.text = message ?? string.Empty;
        _status.EnableInClassList("pm-warning", error);
        PlanetMinerUi.Show(_status, !string.IsNullOrEmpty(message));
    }

    private static void StopNavigationSubmit(NavigationSubmitEvent evt)
    {
        evt.StopImmediatePropagation();
    }

    private static void StopNavigationMove(NavigationMoveEvent evt)
    {
        evt.StopImmediatePropagation();
    }

    private static string FormatPath(string path)
    {
        return string.IsNullOrEmpty(path) ? "미지정" :
            InputControlPath.ToHumanReadableString(path, InputControlPath.HumanReadableStringOptions.OmitDevice);
    }

    private static string BindingTitle(string name, string defaultPath, string modifierKey)
    {
        string part = name switch
        {
            "up" => "위",
            "down" => "아래",
            "left" => "왼쪽",
            "right" => "오른쪽",
            "Modifier" => "조합 키",
            "Button" => "실행 키",
            _ => null
        };
        string defaultKey = FormatPath(defaultPath);
        if (name == "Button" && modifierKey != null)
        {
            return $"{modifierKey} 조합 / {defaultKey}";
        }
        return part == null ? defaultKey : $"{part} / {defaultKey}";
    }

    private static string ActionTitle(string action)
    {
        return action switch
        {
            "Player/Move" => "카메라 이동",
            "Player/Sprint" => "카메라 가속",
            "Construction/Rotate" => "건설 방향 회전",
            "Construction/Copy" => "범위 복사",
            "Construction/RangeDemolish" => "범위 철거 / 회수",
            "Construction/Cancel" => "건설 도구 / 선택 해제",
            "Construction/SettingsModifier" => "건물 설정 복사 / 적용 조합 키",
            _ when action.StartsWith("Construction/SelectSlot", StringComparison.Ordinal) =>
                $"건설 도구 슬롯 {action.Substring("Construction/SelectSlot".Length)}",
            _ => action
        };
    }
}
