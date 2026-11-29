using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.InputSystem;

/// <summary>선택 가능한 건물/현재 키/모드의 UI 투영이다. WorldConstructionController의 요청 경계를 호출한다.</summary>
[RequireComponent(typeof(WorldConstructionController))]
public sealed class BuildingToolbarView : MonoBehaviour
{
    private WorldConstructionController _tools;
    private WorldInputController _input;
    private WorldPowerOverlayView _powerOverlay;
    private WorldDroneCoverageView _droneCoverage;
    private GameObject _rootObject;
    [SerializeField] private PanelSettings _panelSettings;
    private VisualElement _buttons;
    private Label _status;
    private VisualElement _pipeOptions;
    private Toggle _manualPipe;
    private readonly Toggle[] _pipeFaces = new Toggle[4];
    private int _catalogVersion = -1;
    private uint _settingsRevision;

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
        _rootObject = new GameObject("Construction toolbar") { hideFlags = HideFlags.DontSave };
        _rootObject.SetActive(false);
        _rootObject.transform.SetParent(transform, false);
        var document = _rootObject.AddComponent<UIDocument>();
        document.panelSettings = _panelSettings;
        _rootObject.AddComponent<WorldInputUiBlocker>().Initialize(_input);
        _rootObject.SetActive(true);
        var root = document.rootVisualElement;
        root.pickingMode = PickingMode.Ignore;
        root.style.position = Position.Absolute;
        root.style.left = 0;
        root.style.top = 0;
        root.style.right = 0;
        root.style.bottom = 0;
        root.style.justifyContent = Justify.FlexEnd;
        root.style.unityFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        var bar = new VisualElement();
        bar.AddToClassList(WorldInputUiBlocker.BlockingUiClass);
        bar.style.backgroundColor = new Color(0.035f, 0.055f, 0.08f, 0.96f);
        bar.style.paddingTop = 8;
        bar.style.paddingBottom = 8;
        bar.style.paddingLeft = 10;
        bar.style.paddingRight = 10;
        bar.style.marginLeft = 12;
        bar.style.marginRight = 12;
        bar.style.marginBottom = 12;
        root.Add(bar);
        _buttons = new VisualElement();
        _buttons.style.flexDirection = FlexDirection.Row;
        _buttons.style.flexWrap = Wrap.Wrap;
        bar.Add(_buttons);
        _status = new Label();
        _status.style.color = Color.white;
        _status.style.fontSize = 14;
        bar.Add(_status);
        CreatePipeOptions(bar);
        _tools.Changed += Refresh;
        if (_powerOverlay != null)
        {
            _powerOverlay.StatusChanged += RefreshStatus;
        }
        if (_droneCoverage != null)
        {
            _droneCoverage.StatusChanged += RefreshStatus;
        }
        _catalogVersion = -1;
        Refresh();
    }

    private void Refresh()
    {
        if (_buttons == null)
        {
            return;
        }
        if (_catalogVersion != _tools.CatalogVersion || _settingsRevision != _input.SettingsRevision)
        {
            _catalogVersion = _tools.CatalogVersion;
            _settingsRevision = _input.SettingsRevision;
            _buttons.Clear();
            for (int i = 0; i < _tools.Catalog.Count; i++)
            {
                var config = _tools.Catalog[i].Config;
                int buildingId = config.BuildingId;
                string key = i < 10 ? Key("SelectSlot" + (i + 1)) + "  " : string.Empty;
                AddButton(key + config.DisplayName + " T" + config.Tier,
                    () => _tools.SelectBuilding(buildingId));
            }
            AddButton(Key("Copy") + " 복사", _tools.BeginCopyRange);
            AddButton(Key("RangeDemolish") + " 범위 작업", _tools.BeginDemolitionRange);
            AddButton(Key("Cancel") + " 해제", _tools.CancelTool);
        }
        RefreshStatus();
        RefreshPipeOptions();
    }

    private void CreatePipeOptions(VisualElement bar)
    {
        _pipeOptions = new VisualElement();
        _pipeOptions.style.flexDirection = FlexDirection.Row;
        _pipeOptions.AddToClassList(WorldInputUiBlocker.BlockingUiClass);
        _manualPipe = new Toggle("파이프 직접 연결");
        _manualPipe.RegisterValueChangedCallback(change => ApplyPipeOptions(change.newValue));
        _pipeOptions.Add(_manualPipe);
        string[] names = { "위", "오른쪽", "아래", "왼쪽" };
        for (int i = 0; i < _pipeFaces.Length; i++)
        {
            var face = new Toggle(names[i]);
            face.RegisterValueChangedCallback(_ => ApplyPipeOptions(_manualPipe.value));
            _pipeFaces[i] = face;
            _pipeOptions.Add(face);
        }
        bar.Add(_pipeOptions);
    }

    private void ApplyPipeOptions(bool manual)
    {
        byte faces = 0;
        for (int i = 0; i < _pipeFaces.Length; i++)
        {
            if (_pipeFaces[i].value)
            {
                faces |= (byte)(1 << i);
            }
        }
        _tools.SetPipeConnections(manual, faces);
    }

    private void RefreshPipeOptions()
    {
        _pipeOptions.style.display = _tools.CanConfigurePipe ? DisplayStyle.Flex : DisplayStyle.None;
        if (!_tools.CanConfigurePipe)
        {
            return;
        }
        var settings = _tools.SelectedPipeConnections;
        _manualPipe.SetValueWithoutNotify(settings.UseManualFaces);
        for (int i = 0; i < _pipeFaces.Length; i++)
        {
            _pipeFaces[i].SetValueWithoutNotify((settings.OpenFaces & (1 << i)) != 0);
            _pipeFaces[i].SetEnabled(settings.UseManualFaces);
        }
    }

    private void RefreshStatus()
    {
        string status = _tools.Status;
        if (_powerOverlay != null && !string.IsNullOrEmpty(_powerOverlay.Status))
        {
            status += " / " + _powerOverlay.Status;
        }
        string droneStatus = _droneCoverage != null ? _droneCoverage.Status : string.Empty;
        if (!string.IsNullOrEmpty(droneStatus))
        {
            status += " / " + droneStatus;
        }
        string rotateHint = _tools.CanRotate ? Key("Rotate") + " 회전 / " : string.Empty;
        _status.text = status + "    " + rotateHint + Key("SettingsModifier") + "+우/좌클릭 설정 복사/붙이기";
    }

    private string Key(string action)
    {
        string modifier = string.Empty;
        foreach (var binding in _input.GetRebindableBindings())
        {
            if (binding.ActionName != "Construction/" + action)
            {
                continue;
            }
            string part = string.IsNullOrEmpty(binding.EffectivePath) ? string.Empty :
                InputControlPath.ToHumanReadableString(binding.EffectivePath,
                    InputControlPath.HumanReadableStringOptions.OmitDevice);
            if (action == "Copy")
            {
                if (string.Equals(binding.Name, "modifier", System.StringComparison.OrdinalIgnoreCase))
                {
                    modifier = part;
                }
                else if (string.Equals(binding.Name, "button", System.StringComparison.OrdinalIgnoreCase))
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

    private void AddButton(string text, System.Action click)
    {
        var button = new Button(click) { text = text };
        button.style.minWidth = 94;
        button.style.height = 42;
        button.style.marginRight = 5;
        button.style.marginBottom = 5;
        button.style.backgroundColor = new Color(0.13f, 0.22f, 0.3f);
        button.style.color = Color.white;
        button.style.fontSize = 13;
        _buttons.Add(button);
    }

    private void OnDisable()
    {
        if (_tools != null)
        {
            _tools.Changed -= Refresh;
        }
        if (_powerOverlay != null)
        {
            _powerOverlay.StatusChanged -= RefreshStatus;
        }
        if (_droneCoverage != null)
        {
            _droneCoverage.StatusChanged -= RefreshStatus;
        }
        _buttons = null;
        _status = null;
        if (_rootObject != null)
        {
            _rootObject.SetActive(false);
            UnityObjectLifecycleUtility.DestroyOwned(_rootObject);
            _rootObject = null;
        }
    }
}
