using System;
using System.IO;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Entities;
using Unity.Scenes;
using UnityEngine;
using UnityEngine.UIElements;

[DisallowMultipleComponent]
[RequireComponent(typeof(WorldInputController))]
public sealed class GameSessionStartView : MonoBehaviour
{
    private const double WorldPreparationTimeoutSeconds = 60;

    [SerializeField] private PanelSettings _panelSettings;
    [SerializeField] private SubScene _prefabSubScene;

    private GameSaveSlot _slot;
    private World _world;
    private Entity _startGate;
    private bool _sessionReady;
    private int _startClickFrame = -1;
    private Task<GameWorldReadResult> _slotCheck;
    private GameSaveStatusEnum _slotStatus;
    private string _slotDetailsText = string.Empty;
    private string _startStatusText = string.Empty;
    private Task<GameWorldReadResult> _readTask;
    private GameLoadWorldPreparation _preparedWorld;
    private GameWorldReadResult _loadResult;
    private double _preparationDeadline;
    private bool _returningToTitle;
    private bool _returnPromptOpen;
    private string _menuStatusText = string.Empty;
    private GameSimulationGroup _pauseGroup;
    private int _resumeClickFrame = -1;

    private GameSimulationGroup _captureGroup;
    private bool _confirmCaptureOverwrite;
    private Task<GameSaveStatusEnum> _writeTask;
    private bool _awaitingOverwrite;
    private string _lastSaveResult = string.Empty;
    private string _fatalMessage;
    private string _fatalScope;
    private int _modalDismissedFrame = -1;

    private GameObject _documentObject;
    private VisualElement _root;
    private WorldInputController _input;
    private VisualElement _titleScreen;
    private VisualElement _sessionHud;
    private VisualElement _pauseScreen;
    private VisualElement _overwriteScreen;
    private VisualElement _returnScreen;
    private VisualElement _fatalScreen;
    private VisualElement _inputShield;
    private Button _newGameButton;
    private Button _loadButton;
    private Button _refreshSlotButton;
    private Button _titleQuitButton;
    private Button _titleSettingsButton;
    private Button _saveButton;
    private Button _menuButton;
    private Button _resumeButton;
    private Button _pauseQuitButton;
    private Button _returnButton;
    private Button _confirmReturnButton;
    private Button _cancelReturnButton;
    private Button _fatalQuitButton;
    private Label _slotDetails;
    private Label _startStatus;
    private Label _saveStatus;
    private Label _menuStatus;
    private Label _returnStatus;
    private Label _fatalDetails;
    private Label _fatalScopeLabel;
    private Label _fatalSaveStatus;
    private WorldInputSettingsView _controls;
    private bool _settingsLoaded;
    private string _settingsLoadStatus;
    private Camera _camera;
    private Vector3 _entryCameraPosition;
    private float _entryCameraSize;

    private bool SaveInProgress => _captureGroup != null || _writeTask != null;
    private bool CurrentWorldAvailable => _world != null && _world.IsCreated &&
        ReferenceEquals(_world, World.DefaultGameObjectInjectionWorld);

    private void OnEnable()
    {
        BindWorld();
        if (_panelSettings == null)
        {
            Debug.LogError("시작 화면의 HUD 패널 설정이 필요합니다.", this);
            return;
        }
        if (_prefabSubScene == null)
        {
            Debug.LogError("시작 화면의 프리팹 SubScene 참조가 필요합니다.", this);
            return;
        }

        _slot ??= new GameSaveSlot(Application.persistentDataPath);
        _input = GetComponent<WorldInputController>();
        CreateMenu();
        if (!_settingsLoaded)
        {
            _camera = GetComponent<Camera>();
            _entryCameraPosition = _camera.transform.position;
            _entryCameraSize = _camera.orthographicSize;
            _settingsLoadStatus = WorldInputSettingsPreferences.Load(_input);
            _settingsLoaded = true;
        }
        if (_startGate != Entity.Null)
        {
            CheckSlot();
        }
        DetectFatalError();
        RefreshScreens();
    }

    private void Update()
    {
        if (!CurrentWorldAvailable && BindWorld() && _documentObject != null && _startGate != Entity.Null)
        {
            CheckSlot();
        }
        if (_documentObject == null)
        {
            return;
        }

        if (_startClickFrame >= 0 && _startClickFrame != Time.frameCount)
        {
            ReleaseStartGate();
        }
        if (_resumeClickFrame >= 0 && _resumeClickFrame != Time.frameCount)
        {
            ReleasePause();
        }

        DetectFatalError();
        if (_readTask != null)
        {
            CompleteRead();
        }
        if (_preparedWorld != null)
        {
            AdvancePreparedWorld();
        }
        if (_slotCheck != null)
        {
            CompleteSlotCheck();
        }
        if (_writeTask != null)
        {
            CompleteWrite();
        }
        if (_captureGroup != null && (_fatalMessage != null || !_captureGroup.Enabled))
        {
            StopCapture();
            _lastSaveResult = "게임 틱이 중단되어 저장할 수 없습니다.";
        }
        if (!_sessionReady && _startGate == Entity.Null && CurrentWorldAvailable && _fatalMessage == null)
        {
            ReadBootstrapState();
        }
        _controls.UpdateCapture();
        RefreshScreens();
    }

    private bool BindWorld()
    {
        World world = World.DefaultGameObjectInjectionWorld;
        if (world != null && !world.IsCreated)
        {
            world = null;
        }
        if (ReferenceEquals(_world, world))
        {
            return false;
        }

        StopCapture();
        ReleasePause();
        ReleaseStartGate();
        ReleasePreparedWorld();
        _controls?.Close();
        _readTask = null;
        _slotCheck = null;
        _writeTask = null;
        _awaitingOverwrite = false;
        _returnPromptOpen = false;
        _returningToTitle = false;
        _sessionReady = false;
        _lastSaveResult = string.Empty;
        _slotStatus = GameSaveStatusEnum.Missing;
        _slotDetailsText = string.Empty;
        _startStatusText = string.Empty;
        _menuStatusText = string.Empty;
        _fatalMessage = null;
        _fatalScope = null;
        _world = world;
        if (world == null)
        {
            return true;
        }

        ReadBootstrapState();
        if (!_sessionReady)
        {
            _startGate = world.EntityManager.CreateEntity(typeof(GameSessionStartPending));
        }
        if (_slot != null)
        {
            _slot = new GameSaveSlot(Application.persistentDataPath);
        }
        return true;
    }

    private void ReadBootstrapState()
    {
        using var bootstrap = _world.EntityManager.CreateEntityQuery(typeof(GameBootstrapState));
        _sessionReady = !bootstrap.IsEmptyIgnoreFilter;
    }

    private void StartNewGame()
    {
        if (!CanStart())
        {
            return;
        }

        // 클릭 프레임의 입력을 모달 안에서 끝내고 다음 프레임에 기존 시작 게이트를 연다.
        _startClickFrame = Time.frameCount;
        _slotCheck = null;
        _startStatusText = "새 월드를 시작하고 있습니다.";
        RefreshScreens();
    }

    private bool CanStart()
    {
        return CurrentWorldAvailable && _startGate != Entity.Null && _startClickFrame < 0 &&
            _readTask == null && _preparedWorld == null && _fatalMessage == null;
    }

    private void CheckSlot()
    {
        _slotDetailsText = "저장 슬롯 확인 중";
        _slotCheck = _slot.ReadWorldAsync();
    }

    private void RefreshSlot()
    {
        if (!CanStart() || _slotCheck != null)
        {
            return;
        }

        _startStatusText = string.Empty;
        CheckSlot();
        RefreshScreens();
    }

    private void CompleteSlotCheck()
    {
        if (!_slotCheck.IsCompleted)
        {
            return;
        }

        Task<GameWorldReadResult> check = _slotCheck;
        _slotCheck = null;
        try
        {
            SetSlotDetails(check.GetAwaiter().GetResult());
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
            SetSlotDetails(new GameWorldReadResult(GameSaveStatusEnum.IoError));
        }
    }

    private void SetSlotDetails(in GameWorldReadResult result)
    {
        _slotStatus = result.Status;
        _slotDetailsText = result.Status switch
        {
            GameSaveStatusEnum.Success => $"마지막 저장 / {result.SavedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}",
            GameSaveStatusEnum.Missing => "저장된 게임이 없습니다.",
            GameSaveStatusEnum.Corrupt => "저장 파일이 손상되었습니다.",
            GameSaveStatusEnum.Incompatible => "이 버전에서 열 수 없는 저장 파일입니다.",
            _ => "저장 파일을 읽을 수 없습니다."
        };
    }

    private void ReadSave()
    {
        if (!CanStart() || _slotCheck != null || _slotStatus != GameSaveStatusEnum.Success)
        {
            return;
        }

        _startStatusText = "저장 파일을 확인하고 있습니다.";
        _readTask = _slot.ReadWorldAsync();
        RefreshScreens();
    }

    private void CompleteRead()
    {
        if (!_readTask.IsCompleted)
        {
            return;
        }

        Task<GameWorldReadResult> readTask = _readTask;
        _readTask = null;
        if (_fatalMessage != null)
        {
            return;
        }

        try
        {
            GameWorldReadResult result = readTask.GetAwaiter().GetResult();
            SetSlotDetails(result);
            if (result.Status != GameSaveStatusEnum.Success)
            {
                _startStatusText = "저장 파일을 불러오지 못했습니다.";
                return;
            }

            _loadResult = result;
            PrepareWorld();
            _startStatusText = string.Empty;
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
            ReportPreparationFailure("저장 파일을 불러올 수 없습니다.");
        }
    }

    private void PrepareWorld()
    {
        _preparedWorld = new GameLoadWorldPreparation(_prefabSubScene.SceneGUID);
        _preparationDeadline = Time.realtimeSinceStartupAsDouble + WorldPreparationTimeoutSeconds;
    }

    private void AdvancePreparedWorld()
    {
        if (!CurrentWorldAvailable)
        {
            ReportPreparationFailure("현재 세션이 변경되어 월드 전환을 취소했습니다.");
            return;
        }

        World previous = _world;
        try
        {
            _preparedWorld.AdvanceInitialization();
            if (_preparedWorld.HasFailed)
            {
                ReportPreparationFailure("월드 초기화에 실패했습니다.");
                return;
            }
            if (!_preparedWorld.IsReady)
            {
                if (Time.realtimeSinceStartupAsDouble >= _preparationDeadline)
                {
                    ReportPreparationFailure("월드 준비 시간이 초과되었습니다.");
                }
                return;
            }

            if (_returningToTitle)
            {
                _world = _preparedWorld.ActivateTitle(previous, out _startGate);
            }
            else
            {
                _world = _preparedWorld.RestoreAndActivate(_loadResult.Snapshot, previous);
                _startGate = Entity.Null;
            }
        }
        catch (InvalidDataException error)
        {
            ReportPreparationFailure(error.Message);
            return;
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
            ReportPreparationFailure("월드를 전환할 수 없습니다.");
            return;
        }

        // 새 기본 World가 공개된 뒤에는 이전 그룹을 다시 켜지 않는다.
        _pauseGroup = null;
        _resumeClickFrame = -1;
        _returnPromptOpen = false;
        _menuStatusText = string.Empty;
        _fatalMessage = null;
        _fatalScope = null;
        if (_returningToTitle)
        {
            _sessionReady = false;
            _slot = new GameSaveSlot(Application.persistentDataPath);
            _lastSaveResult = string.Empty;
            _startStatusText = string.Empty;
            ResetEntryCamera();
            CheckSlot();
        }
        else
        {
            _slot.ConfirmRestored(_loadResult);
            _sessionReady = true;
            _lastSaveResult = "슬롯 01에서 이어갑니다.";
            _modalDismissedFrame = Time.frameCount;
        }
        _returningToTitle = false;
        ReleasePreparedWorld();
        try
        {
            previous.Dispose();
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
        }
    }

    private void ReportPreparationFailure(string message)
    {
        ReleasePreparedWorld();
        if (_returningToTitle)
        {
            _returningToTitle = false;
            _menuStatusText = message;
        }
        else
        {
            _startStatusText = message;
        }
    }

    private void ResetEntryCamera()
    {
        CameraMovementSettings settings = GetComponent<CameraMovementController>().GetSettings();
        _camera.transform.position = _entryCameraPosition;
        _camera.orthographicSize = Mathf.Clamp(_entryCameraSize, settings.MinOrthographicSize, settings.MaxOrthographicSize);
    }

    private void ReleasePreparedWorld()
    {
        GameLoadWorldPreparation preparedWorld = _preparedWorld;
        _preparedWorld = null;
        _loadResult = default;
        preparedWorld?.Dispose();
    }

    private void OpenPause()
    {
        if (!CurrentWorldAvailable || !_sessionReady || _fatalMessage != null ||
            SaveInProgress || _pauseGroup != null || _awaitingOverwrite)
        {
            return;
        }

        GameSimulationGroup group = _world.GetExistingSystemManaged<GameSimulationGroup>();
        if (group == null || !group.Enabled)
        {
            _lastSaveResult = "현재 게임 틱을 일시정지할 수 없습니다.";
            RefreshScreens();
            return;
        }

        // 이 화면이 실제로 끈 World의 전체 게임 그룹만 같은 수명에서 복구한다.
        group.Enabled = false;
        _pauseGroup = group;
        _menuStatusText = string.Empty;
        RefreshScreens();
    }

    private void QueueResume()
    {
        if (_pauseGroup != null && _fatalMessage == null && _preparedWorld == null)
        {
            _resumeClickFrame = Time.frameCount;
        }
    }

    private void ReleasePause()
    {
        if (_pauseGroup != null && _world != null && _world.IsCreated)
        {
            _pauseGroup.Enabled = true;
        }
        _pauseGroup = null;
        _resumeClickFrame = -1;
        _returnPromptOpen = false;
    }

    private void OpenReturnConfirmation()
    {
        if (!CurrentWorldAvailable || SaveInProgress || _preparedWorld != null ||
            (_pauseGroup == null && _fatalMessage == null))
        {
            return;
        }

        _menuStatusText = string.Empty;
        _returnPromptOpen = true;
        RefreshScreens();
    }

    private void CancelReturn()
    {
        if (_preparedWorld == null)
        {
            _returnPromptOpen = false;
            _menuStatusText = string.Empty;
            RefreshScreens();
        }
    }

    private void ReturnToTitle()
    {
        if (!_returnPromptOpen || !CurrentWorldAvailable || SaveInProgress || _preparedWorld != null)
        {
            return;
        }

        _returningToTitle = true;
        _menuStatusText = "타이틀의 새 월드를 준비하고 있습니다.";
        try
        {
            PrepareWorld();
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
            ReportPreparationFailure("타이틀로 돌아갈 수 없습니다.");
        }
        RefreshScreens();
    }

    private void RequestSave(bool confirmOverwrite)
    {
        if (!CurrentWorldAvailable || !_sessionReady || SaveInProgress || _pauseGroup != null ||
            _preparedWorld != null || _awaitingOverwrite != confirmOverwrite)
        {
            return;
        }

        if (_fatalMessage != null || SimulationFailureUtility.HasFatalError(_world.EntityManager))
        {
            _lastSaveResult = "게임 틱이 중단되어 저장할 수 없습니다.";
            RefreshScreens();
            return;
        }

        GameSimulationGroup group = _world.GetExistingSystemManaged<GameSimulationGroup>();
        if (group == null || !group.Enabled)
        {
            _lastSaveResult = "게임 틱을 실행할 수 없어 저장하지 못했습니다.";
            RefreshScreens();
            return;
        }

        if (confirmOverwrite)
        {
            _awaitingOverwrite = false;
            _modalDismissedFrame = Time.frameCount;
        }
        _confirmCaptureOverwrite = confirmOverwrite;
        _captureGroup = group;
        group.TickCompleted += CaptureAndWrite;
        RefreshScreens();
    }

    private void CaptureAndWrite(EntityManager manager)
    {
        StopCapture();
        if (!CurrentWorldAvailable || SimulationFailureUtility.HasFatalError(manager))
        {
            _lastSaveResult = "게임 틱이 중단되어 저장할 수 없습니다.";
            return;
        }

        try
        {
            GameWorldSnapshot snapshot = GameWorldCapture.Capture(manager);
            _writeTask = _confirmCaptureOverwrite ? _slot.WriteConfirmedAsync(snapshot) : _slot.WriteAsync(snapshot);
        }
        catch (InvalidOperationException error)
        {
            _lastSaveResult = error.Message;
        }
        catch (InvalidDataException error)
        {
            _lastSaveResult = error.Message;
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
            _lastSaveResult = "월드 상태를 저장할 수 없습니다.";
        }
    }

    private void StopCapture()
    {
        if (_captureGroup != null)
        {
            _captureGroup.TickCompleted -= CaptureAndWrite;
            _captureGroup = null;
        }
    }

    private void CompleteWrite()
    {
        if (!_writeTask.IsCompleted)
        {
            return;
        }

        Task<GameSaveStatusEnum> task = _writeTask;
        _writeTask = null;
        try
        {
            GameSaveStatusEnum status = task.GetAwaiter().GetResult();
            _awaitingOverwrite = status == GameSaveStatusEnum.ConfirmOverwrite && _fatalMessage == null;
            _lastSaveResult = status switch
            {
                GameSaveStatusEnum.Success => "슬롯 01에 저장했습니다.",
                GameSaveStatusEnum.ConfirmOverwrite => string.Empty,
                GameSaveStatusEnum.Incompatible => "다른 버전의 기존 저장 파일을 보존했습니다.",
                _ => "저장 파일을 쓸 수 없습니다."
            };
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
            _lastSaveResult = "저장 파일을 쓸 수 없습니다.";
        }
    }

    private void CancelOverwrite()
    {
        _awaitingOverwrite = false;
        _modalDismissedFrame = Time.frameCount;
        _lastSaveResult = "기존 저장 파일을 보존했습니다.";
        RefreshScreens();
    }

    private void DetectFatalError()
    {
        if (_fatalMessage != null || !CurrentWorldAvailable)
        {
            return;
        }

        using var errors = _world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimulationFatalError>());
        if (errors.IsEmptyIgnoreFilter)
        {
            return;
        }

        using var failures = errors.ToComponentDataArray<SimulationFatalError>(Allocator.Temp);
        SimulationFatalError failure = failures[0];
        foreach (SimulationFatalError candidate in failures)
        {
            if (candidate.StopScope == SimulationFailureStopScope.RemainingDomains)
            {
                failure = candidate;
                break;
            }
        }
        _fatalMessage = failure.Message.ToString().Replace('\u00b7', '/');
        _fatalScope = failure.StopScope == SimulationFailureStopScope.RemainingDomains
            ? "남은 시뮬레이션 단계가 중단되었습니다. 이 세션에서는 저장하거나 재개할 수 없습니다."
            : "이 세션에서는 시뮬레이션을 계속하거나 저장할 수 없습니다.";
        _awaitingOverwrite = false;
        _controls.Close();
        if (_preparedWorld != null && !_returningToTitle)
        {
            ReleasePreparedWorld();
        }
    }

    private void OpenSettings()
    {
        _controls.Open(_settingsLoadStatus);
        _settingsLoadStatus = null;
        RefreshScreens();
    }

    private void CloseSettings()
    {
        _controls.Close();
        RefreshScreens();
    }

    private void RefreshScreens()
    {
        if (_documentObject == null)
        {
            return;
        }

        bool fatal = _fatalMessage != null;
        bool configuring = _controls.IsOpen;
        bool showingWorld = _sessionReady && CurrentWorldAvailable;
        bool showingTitle = !showingWorld && !fatal;
        bool canStart = CanStart();
        bool preparing = _preparedWorld != null;
        bool shieldingInput = _modalDismissedFrame == Time.frameCount;
        bool hasModal = showingTitle || fatal || configuring || _pauseGroup != null ||
            _awaitingOverwrite || _returnPromptOpen || shieldingInput;
        // 이미 배치된 루트에서도 모달을 표시해 같은 프레임의 차단이 새 레이아웃을 기다리지 않게 한다.
        _root.EnableInClassList(WorldInputUiBlocker.ModalUiClass, hasModal);
        PlanetMinerUi.SetGameplayPresentation(_input, _root, visible: showingWorld, interactive: !hasModal);
        PlanetMinerUi.Show(_titleScreen, showingTitle && !configuring);
        PlanetMinerUi.Show(_sessionHud, showingWorld && !fatal);
        _sessionHud.SetEnabled(!hasModal);
        PlanetMinerUi.Show(_pauseScreen, _pauseGroup != null && !fatal && !configuring && !_returnPromptOpen);
        PlanetMinerUi.Show(_overwriteScreen, _awaitingOverwrite && !fatal);
        PlanetMinerUi.Show(_fatalScreen, fatal && !_returnPromptOpen);
        PlanetMinerUi.Show(_returnScreen, _returnPromptOpen);
        PlanetMinerUi.Show(_inputShield, shieldingInput);

        _slotDetails.text = _slotDetailsText;
        _startStatus.text = _startStatusText;
        PlanetMinerUi.Show(_startStatus, !string.IsNullOrEmpty(_startStatusText));
        _newGameButton.SetEnabled(canStart);
        _loadButton.SetEnabled(canStart && _slotCheck == null && _slotStatus == GameSaveStatusEnum.Success);
        _refreshSlotButton.SetEnabled(canStart && _slotCheck == null);
        bool titleIdle = _startClickFrame < 0 && _readTask == null && !preparing &&
            (_startGate != Entity.Null || !CurrentWorldAvailable);
        _titleQuitButton.SetEnabled(titleIdle);
        _titleSettingsButton.SetEnabled(titleIdle);

        bool canUseSessionHud = !hasModal && !SaveInProgress;
        _saveButton.SetEnabled(canUseSessionHud);
        _menuButton.SetEnabled(canUseSessionHud);
        _saveStatus.text = SaveInProgress ? "저장하고 있습니다." : _lastSaveResult;
        PlanetMinerUi.Show(_saveStatus, !string.IsNullOrEmpty(_saveStatus.text));

        _resumeButton.SetEnabled(_resumeClickFrame < 0);
        _pauseQuitButton.SetEnabled(!SaveInProgress);
        _menuStatus.text = _menuStatusText;
        PlanetMinerUi.Show(_menuStatus, !string.IsNullOrEmpty(_menuStatusText));
        _returnStatus.text = _menuStatusText;
        PlanetMinerUi.Show(_returnStatus, !string.IsNullOrEmpty(_menuStatusText));
        _confirmReturnButton.SetEnabled(!preparing && !SaveInProgress);
        _cancelReturnButton.SetEnabled(!preparing);
        _returnButton.SetEnabled(!SaveInProgress);
        _fatalQuitButton.SetEnabled(!SaveInProgress);
        _fatalDetails.text = _fatalMessage ?? string.Empty;
        PlanetMinerUi.Show(_fatalDetails, !string.IsNullOrEmpty(_fatalMessage));
        _fatalScopeLabel.text = _fatalScope ?? string.Empty;
        _fatalSaveStatus.text = SaveInProgress ? _saveStatus.text : _lastSaveResult;
        PlanetMinerUi.Show(_fatalSaveStatus, !string.IsNullOrEmpty(_fatalSaveStatus.text));
    }

    private void CreateMenu()
    {
        UIDocument document = PlanetMinerUi.CreateDocument(this, _panelSettings, "Game session", 30, isGameplay: false);
        _documentObject = document.gameObject;
        VisualElement root = document.rootVisualElement;
        _root = root;
        root.focusable = true;
        root.tabIndex = -1;
        StyleSheet style = Resources.Load<StyleSheet>("UI/GameSession");
        if (style != null)
        {
            root.styleSheets.Add(style);
        }

        VisualElement title = AddModal(root, "title-screen", "Planet Miner", out _titleScreen);
        title.AddToClassList("pm-session-title");
        _slotDetails = PlanetMinerUi.Text(string.Empty, "pm-caption", "slot-details");
        title.Add(_slotDetails);
        _newGameButton = PlanetMinerUi.Button("새 게임", StartNewGame, "pm-button--accent", "new-game");
        _loadButton = PlanetMinerUi.Button("이어하기", ReadSave, name: "continue-game");
        var startActions = AddActions(title, "start-actions");
        startActions.Add(_newGameButton);
        startActions.Add(_loadButton);
        _startStatus = PlanetMinerUi.Text(string.Empty, "pm-status", "load-status");
        title.Add(_startStatus);
        var titleActions = AddActions(title, "title-actions");
        _refreshSlotButton = PlanetMinerUi.Button("슬롯 새로고침", RefreshSlot, name: "refresh-slot");
        _titleSettingsButton = PlanetMinerUi.Button("조작 설정", OpenSettings, name: "title-settings");
        _titleQuitButton = PlanetMinerUi.Button("종료", QuitGame, name: "quit-game");
        titleActions.Add(_refreshSlotButton);
        titleActions.Add(_titleSettingsButton);
        titleActions.Add(_titleQuitButton);

        _sessionHud = PlanetMinerUi.Panel("pm-dock-top-right", "session-hud");
        _sessionHud.AddToClassList("pm-session-hud");
        root.Add(_sessionHud);
        var sessionActions = AddActions(_sessionHud, "session-actions");
        _saveButton = PlanetMinerUi.Button("저장", () => RequestSave(false), name: "save-game");
        _menuButton = PlanetMinerUi.Button("메뉴", OpenPause, name: "pause-game");
        sessionActions.Add(_saveButton);
        sessionActions.Add(_menuButton);
        _saveStatus = PlanetMinerUi.Text(string.Empty, "pm-status", "save-status");
        _sessionHud.Add(_saveStatus);

        VisualElement pause = AddModal(root, "pause-screen", "일시정지", out _pauseScreen);
        _resumeButton = PlanetMinerUi.Button("계속하기", QueueResume, "pm-button--accent", "resume-game");
        pause.Add(_resumeButton);
        pause.Add(PlanetMinerUi.Button("조작 설정", OpenSettings, name: "pause-settings"));
        pause.Add(PlanetMinerUi.Button("타이틀로 돌아가기", OpenReturnConfirmation, name: "return-to-title"));
        _pauseQuitButton = PlanetMinerUi.Button("종료", QuitGame, name: "quit-paused-game");
        pause.Add(_pauseQuitButton);
        _menuStatus = PlanetMinerUi.Text(string.Empty, "pm-warning", "pause-status");
        pause.Add(_menuStatus);

        VisualElement overwrite = AddModal(root, "overwrite-screen", "저장 덮어쓰기", out _overwriteScreen);
        overwrite.Add(PlanetMinerUi.Text("슬롯 01에 기존 진행이 있습니다. 덮어쓰면 이전 진행을 복구할 수 없습니다.", "pm-warning"));
        var overwriteActions = AddActions(overwrite, "overwrite-actions");
        overwriteActions.Add(PlanetMinerUi.Button("덮어쓰기", () => RequestSave(true), "pm-button--accent", "confirm-overwrite"));
        overwriteActions.Add(PlanetMinerUi.Button("취소", CancelOverwrite, name: "cancel-overwrite"));

        VisualElement fatal = AddModal(root, "fatal-screen", "게임이 중단되었습니다", out _fatalScreen);
        _fatalScopeLabel = PlanetMinerUi.Text(string.Empty, "pm-warning", "fatal-scope");
        _fatalDetails = PlanetMinerUi.Text(string.Empty, "pm-caption", "fatal-details");
        _fatalSaveStatus = PlanetMinerUi.Text(string.Empty, "pm-status", "fatal-save-status");
        fatal.Add(_fatalScopeLabel);
        fatal.Add(_fatalDetails);
        fatal.Add(_fatalSaveStatus);
        var fatalActions = AddActions(fatal, "fatal-actions");
        _returnButton = PlanetMinerUi.Button("타이틀로 돌아가기", OpenReturnConfirmation, "pm-button--accent", "recover-to-title");
        _fatalQuitButton = PlanetMinerUi.Button("종료", QuitGame, name: "quit-failed-game");
        fatalActions.Add(_returnButton);
        fatalActions.Add(_fatalQuitButton);

        VisualElement confirmReturn = AddModal(root, "return-screen", "타이틀로 돌아가기", out _returnScreen);
        confirmReturn.Add(PlanetMinerUi.Text("현재 게임을 끝냅니다. 저장하지 않은 진행은 사라집니다.", "pm-warning"));
        _returnStatus = PlanetMinerUi.Text(string.Empty, "pm-status", "return-status");
        confirmReturn.Add(_returnStatus);
        var returnActions = AddActions(confirmReturn, "return-actions");
        _confirmReturnButton = PlanetMinerUi.Button("돌아가기", ReturnToTitle, "pm-button--accent", "confirm-return");
        _cancelReturnButton = PlanetMinerUi.Button("취소", CancelReturn, name: "cancel-return");
        returnActions.Add(_confirmReturnButton);
        returnActions.Add(_cancelReturnButton);

        _controls = new WorldInputSettingsView(root, _input, CloseSettings);

        _inputShield = new VisualElement { name = "modal-dismissal-shield" };
        _inputShield.AddToClassList("pm-session-input-shield");
        _inputShield.AddToClassList(WorldInputUiBlocker.ModalUiClass);
        root.Add(_inputShield);
    }

    internal static VisualElement AddModal(VisualElement root, string name, string heading, out VisualElement backdrop)
    {
        backdrop = new VisualElement { name = name };
        backdrop.AddToClassList("pm-modal-backdrop");
        backdrop.AddToClassList(WorldInputUiBlocker.ModalUiClass);
        var panel = PlanetMinerUi.Panel("pm-modal", name + "-panel");
        panel.AddToClassList("pm-session-modal");
        panel.Add(PlanetMinerUi.Text(heading, "pm-title", name + "-heading"));
        backdrop.Add(panel);
        root.Add(backdrop);
        return panel;
    }

    private static VisualElement AddActions(VisualElement parent, string name)
    {
        var row = new VisualElement { name = name };
        row.AddToClassList("pm-wrap");
        row.AddToClassList("pm-session-actions");
        parent.Add(row);
        return row;
    }

    private void QuitGame()
    {
        if (!SaveInProgress && _readTask == null && _preparedWorld == null)
        {
            Application.Quit();
        }
    }

    private void OnDisable()
    {
        // 시작 게이트와 접수한 저장은 World/세션 수명을 따르고 일시정지는 메뉴 수명을 따른다.
        _readTask = null;
        _slotCheck = null;
        _startClickFrame = -1;
        _returningToTitle = false;
        ReleasePreparedWorld();
        ReleasePause();
        _controls?.Close();
        _controls = null;
        if (_root != null)
        {
            PlanetMinerUi.ReleaseGameplayPresentation(_input, _root);
        }
        if (_documentObject != null)
        {
            _documentObject.SetActive(false);
            UnityObjectLifecycleUtility.DestroyOwned(_documentObject);
            _documentObject = null;
        }
        _root = null;
        _input = null;
    }

    private void OnDestroy()
    {
        StopCapture();
        ReleaseStartGate();
    }

    private void ReleaseStartGate()
    {
        Entity gate = _startGate;
        _startGate = Entity.Null;
        _startClickFrame = -1;
        if (gate != Entity.Null && _world != null && _world.IsCreated && _world.EntityManager.Exists(gate))
        {
            _world.EntityManager.DestroyEntity(gate);
        }
    }
}
