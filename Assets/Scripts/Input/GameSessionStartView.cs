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
    private const double SaveNoticeSeconds = 4;

    private enum SessionExitEnum
    {
        None,
        ReturnToTitle,
        Quit
    }

    [SerializeField] private PanelSettings _panelSettings;
    [SerializeField] private SubScene _prefabSubScene;

    private GameSaveSlot _slot;
    private GameSaveSlotPicker _slotPicker;
    private bool _recheckAfterDeletion;
    private Button _slotListButton;
    private Button _repairSlotButton;
    private Label _slotHeading;
    private string _slotName = "슬롯 01";
    private string _saveProgressText;
    private string _firstSaveText;
    private World _world;
    private Entity _startGate;
    private bool _sessionReady;
    private int _startClickFrame = -1;
    private uint? _requestedSeed;
    private Task<(GameWorldReadResult Slot, string PackError)> _slotCheck;
    private Task<(GameWorldReadResult Slot, string PackError)> _inspectionSlot;
    private Task<GameWorldReadResult> _matchCheck;
    private FileStream _matchedSlot;
    private GameSaveStatusEnum _slotStatus;
    private string _slotIdentity;
    // 슬롯 선택을 바꾸거나 파일을 잠시 읽지 못해도 같은 저장의 거부 사유를 잃지 않는다.
    private readonly (string Identity, string Reason)[] _rejectedRestores =
        new (string, string)[GameSaveSlot.SlotCount];
    private string SlotRestoreError
    {
        get
        {
            if (!_slotReadable || _slotIdentity == null || _slot == null) return null;
            var rejected = _rejectedRestores[_slot.Number - 1];
            return rejected.Identity == _slotIdentity ? rejected.Reason : null;
        }
    }
    private string _sessionCheckpointIdentity;
    private string _sessionSaveText;
    private bool _slotAllowsOverwrite;
    private string _slotTitleText = "저장된 게임이 없습니다.";
    private string _slotSummary;
    private string _slotFileDetailsText;
    private string _startStatusText = string.Empty;
    private Task<GameWorldReadResult> _readTask;
    private GameLoadWorldPreparation _preparedWorld;
    private GameWorldReadResult _loadResult;
    private double _preparationDeadline;
    private bool _returningToTitle;
    private SessionExitEnum _exitPrompt;
    private SessionExitEnum _exitAfterSave;
    private string _menuStatusText = string.Empty;
    private GameSimulationGroup _pauseGroup;
    private int _resumeClickFrame = -1;

    private GameSimulationGroup _captureGroup;
    private int _captureRequestedFrame;
    private bool _confirmCaptureOverwrite;
    private Task<GameSaveStatusEnum> _writeTask;
    private bool _awaitingOverwrite;
    private string _overwriteSlotSummary;
    private string _lastSaveResult = string.Empty;
    private double _saveNoticeDeadline;
    private bool _saveFailed;
    private string _fatalMessage;
    private string _fatalSaveFailure;
    private int _modalDismissedFrame = -1;

    private GameObject _documentObject;
    private VisualElement _root;
    private WorldInputController _input;
    private VisualElement _titleScreen;
    private VisualElement _titlePanel;
    private VisualElement _sessionHud;
    private VisualElement _pauseScreen;
    private VisualElement _overwriteScreen;
    private VisualElement _returnScreen;
    private VisualElement _fatalScreen;
    private VisualElement _inputShield;
    private VisualElement _saveNotice;
    private VisualElement _frontScreen;
    private Button _newGameButton;
    private TextField _newGameSeed;
    private Button _loadButton;
    private Button _refreshSlotButton;
    private Button _titleQuitButton;
    private Button _titleSettingsButton;
    private Button _saveButton;
    private Button _pauseSaveButton;
    private Button _pauseSettingsButton;
    private Button _menuButton;
    private Button _resumeButton;
    private Button _pauseQuitButton;
    private Button _returnButton;
    private Button _pauseReturnButton;
    private Button _confirmReturnButton;
    private Button _cancelReturnButton;
    private Button _saveAndExitButton;
    private Button _cancelOverwriteButton;
    private Button _dismissSaveNoticeButton;
    private Button _fatalQuitButton;
    private Label _slotBadge;
    private Label _slotDetails;
    private Label _slotPolicy;
    private Label _slotFileDetails;
    private Label _pauseLastSave;
    private Label _overwriteSlotDetails;
    private Label _startStatus;
    private Label _saveStatus;
    private Label _menuStatus;
    private Button _dismissPauseNoticeButton;
    private Label _returnStatus;
    private Button _dismissReturnNoticeButton;
    private Label _returnHeading;
    private Label _returnSlotDetails;
    private Label _returnWarning;
    private Label _fatalDetails;
    private Label _fatalSaveStatus;
    private Label _fatalRecovery;
    private Button _dismissFatalNoticeButton;
    private Foldout _fatalTechnicalDetails;
    private bool _titleFocusRequested;
    private WorldInputSettingsView _controls;
    private ModManagerView _mods;
    // 타이틀로 전환하는 동안 모드 적용 요청에만 값이 있다. 성공/실패 전에 현재 선택을 교체하지 않는다.
    private ModSelection _pendingMods;
    private ContentPackSet _slotPacks;
    private bool _slotReadable;
    private Button _modButton;
    private Button _repairModsButton;
    private Button _returnModsButton;
    private bool _returnFailed;

    private string ModsDirectory => ModSelection.DirectoryFor(_slot?.PersistentDataPath ?? GameDataPath.Root);
    private bool CanRepairReturn => _returnFailed && _exitPrompt == SessionExitEnum.ReturnToTitle &&
        (_pauseGroup != null || _fatalMessage != null) && !_awaitingOverwrite && !SaveInProgress;
    private bool _settingsLoaded;
    private string _settingsLoadStatus;
    private Camera _camera;
    private Vector3 _entryCameraPosition;
    private float _entryCameraSize;

    private bool SaveInProgress => _captureGroup != null || _writeTask != null;
    private bool SaveNoticeVisible => !string.IsNullOrEmpty(_lastSaveResult) &&
        (_saveFailed || Time.realtimeSinceStartupAsDouble < _saveNoticeDeadline);
    private bool CurrentWorldAvailable => _world != null && _world.IsCreated &&
        ReferenceEquals(_world, World.DefaultGameObjectInjectionWorld);

    private ContentCatalogInitializationSystem ContentSystem => CurrentWorldAvailable
        ? _world.GetExistingSystemManaged<ContentCatalogInitializationSystem>() : null;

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

        _slot ??= new GameSaveSlot(GameDataPath.Root);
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
        else if (_slotCheck == null && _slotStatus == GameSaveStatusEnum.Missing)
        {
            CheckSlot();
        }
        DetectFatalError();
        RefreshScreens();
    }

    private void Update()
    {
        if (!CurrentWorldAvailable && BindWorld() && _documentObject != null && CurrentWorldAvailable)
        {
            CheckSlot();
        }
        if (_documentObject == null)
        {
            return;
        }

        if (_startClickFrame >= 0 && _startClickFrame != Time.frameCount)
        {
            CompleteNewGameRequest();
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
        if (_captureGroup != null && (_fatalMessage != null || !_captureGroup.Enabled ||
            (_captureGroup == _pauseGroup && Time.frameCount - _captureRequestedFrame > 1)))
        {
            StopCapture();
            ReportSaveFailure("완료된 게임 틱을 받지 못해 저장을 중단했습니다. 기존 슬롯은 그대로입니다.",
                causedByFatal: _fatalMessage != null);
        }
        if (!_sessionReady && _startGate == Entity.Null && CurrentWorldAvailable && _fatalMessage == null)
        {
            ReadBootstrapState();
        }
        _controls.UpdateCapture();
        _slotPicker.Update();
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
        _mods?.Close();
        _slotPicker?.Close();
        _pendingMods = null;
        _readTask = null;
        _slotCheck = null;
        _writeTask = null;
        _awaitingOverwrite = false;
        _overwriteSlotSummary = null;
        _exitPrompt = SessionExitEnum.None;
        _exitAfterSave = SessionExitEnum.None;
        _returningToTitle = false;
        _returnFailed = false;
        _sessionReady = false;
        _sessionCheckpointIdentity = null;
        _sessionSaveText = null;
        _lastSaveResult = string.Empty;
        SetSlotDetails(default);
        _startStatusText = string.Empty;
        _menuStatusText = string.Empty;
        _fatalMessage = null;
        _fatalSaveFailure = null;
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
            _slot = _slot.CreateSession();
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
        if (!CanStart() || !CanSaveNewGame || !PrefabsReady())
        {
            return;
        }
        if (!ModManagerView.TryReadSeed(_newGameSeed.value, out _requestedSeed))
        {
            _startStatusText = ModManagerView.SeedError;
            _newGameSeed.Focus();
            RefreshScreens();
            return;
        }

        // 클릭 프레임의 입력을 모달 안에서 끝내고 다음 프레임에 기존 시작 게이트를 연다.
        _startClickFrame = Time.frameCount;
        _sessionCheckpointIdentity = null;
        _sessionSaveText = null;
        _slotCheck = null;
        _startStatusText = "새 월드를 시작하고 있습니다.";
        RefreshScreens();
    }

    private void CompleteNewGameRequest()
    {
        if (!PrefabsReady())
        {
            _startClickFrame = -1;
            return;
        }
        // 새 게임 버튼으로 요청한 경우에만 게이트를 열기 직전 설정을 게시한다. 복원은 저장의 시드를 쓴다.
        if (_requestedSeed.HasValue && !WorldGenerationConfigLoader.TrySetNewGameSeed(
            _world.EntityManager, _startGate, _requestedSeed.Value, out string error))
        {
            _startClickFrame = -1;
            _startStatusText = error;
            return;
        }
        _newGameSeed.SetValueWithoutNotify(string.Empty);
        ReleaseStartGate();
    }

    private bool PrefabsReady()
    {
        if (!CurrentWorldAvailable) return false;
        using var ready = _world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<PrefabDatabaseReady>());
        return !ready.IsEmptyIgnoreFilter && !SimulationFailureUtility.HasFatalError(_world.EntityManager);
    }

    private bool CanStart()
    {
        return CurrentWorldAvailable && !_sessionReady && _startGate != Entity.Null && _startClickFrame < 0 &&
            _readTask == null && _preparedWorld == null && _fatalMessage == null &&
            _mods?.IsOpen != true && _controls?.IsOpen != true && _slotPicker?.IsOpen != true;
    }

    // 호환되지 않는 정상 파일과 미지원 형식은 진행 중에도 덮어쓸 수 없다.
    private bool CanSaveNewGame => _slotCheck == null && (_slotStatus == GameSaveStatusEnum.Missing || _slotAllowsOverwrite);

    private bool CanChooseSlot => _slot != null && !_sessionReady && _exitPrompt == SessionExitEnum.None &&
        !_mods.IsOpen && CanConfigureSession();

    private void OpenSlotPicker()
    {
        if (!CanChooseSlot || _slotPicker.IsOpen)
        {
            return;
        }
        _recheckAfterDeletion = false;
        _slotPicker.Open(_slot);
        RefreshScreens();
    }

    private void SelectSlot(int number)
    {
        if (!_slotPicker.IsListActive || !CanChooseSlot || number < 1 || number > GameSaveSlot.SlotCount)
        {
            return;
        }

        // 새 번호를 선택해도 설정 파일이나 다른 슬롯은 바꾸지 않는다. 목록의 요약만으로 시작을 허용하지 않는다.
        _slot = new GameSaveSlot(_slot.PersistentDataPath, number);
        UpdateSlotLabels();
        _sessionCheckpointIdentity = null;
        _sessionSaveText = null;
        _startStatusText = string.Empty;
        SetSlotDetails(default);
        CheckSlot();
        CloseSlotPicker();
    }

    private void OnSlotDeletion(int number, GameSaveStatusEnum status)
    {
        if (status == GameSaveStatusEnum.Success)
        {
            _rejectedRestores[number - 1] = default;
        }
        if (number != _slot.Number) return;
        _recheckAfterDeletion = true;
        if (status != GameSaveStatusEnum.Success) return;

        _sessionCheckpointIdentity = null;
        _sessionSaveText = null;
        _startStatusText = string.Empty;
        _loadResult = default;
        SetSlotDetails(new GameWorldReadResult(GameSaveStatusEnum.Missing));
    }

    private void CloseSlotPicker()
    {
        if (_slotPicker.TryHandleDeletionBack()) return;
        _slotPicker.Close();
        // 삭제 잠금이 풀리고 목록을 보는 사이에 같은 번호에 새 저장이 생길 수 있다.
        if (_recheckAfterDeletion && _slotCheck == null) CheckSlot();
        _recheckAfterDeletion = false;
        _modalDismissedFrame = Time.frameCount;
        RefreshScreens();
    }

    private void CheckSlot()
    {
        // 플레이 중의 저장/종료 안내는 실행 중인 World를 기준으로 한다. 타이틀에서만 설치 파일도 검사한다.
        _slotCheck = ReadSlotAsync(_slot, _sessionReady ? null : ModsDirectory);
    }

    private static async Task<(GameWorldReadResult Slot, string PackError)> ReadSlotAsync(GameSaveSlot slot, string directory)
    {
        var result = await slot.ReadWorldAsync().ConfigureAwait(false);
        if (directory == null || result.Status != GameSaveStatusEnum.Success)
        {
            return (result, null);
        }
        // 슬롯 읽기가 이미 완료돼 동기 재개되어도 PNG 지문 조회는 작업 스레드에 맡긴다.
        try
        {
            string mismatch = await Task.Run(() => ModSelection.CheckInstalled(directory, result.Packs)).ConfigureAwait(false);
            return (result, mismatch);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Newtonsoft.Json.JsonException)
        {
            return (result, $"설치된 모드를 확인할 수 없습니다. {error.Message}");
        }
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

        // 파일 읽기가 초기화보다 먼저 끝나도 팩 구성을 확인한 뒤 이어하기를 표시한다.
        var content = ContentSystem;
        if (content != null && content.Enabled && content.Catalog == null && _fatalMessage == null)
        {
            return;
        }
        var check = _slotCheck;
        _slotCheck = null;
        try
        {
            SetCheckedSlot(check.GetAwaiter().GetResult());
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
            SetSlotDetails(new GameWorldReadResult(GameSaveStatusEnum.IoError));
        }
    }

    private void SetCheckedSlot((GameWorldReadResult Slot, string PackError) check)
    {
        SetSlotDetails(check.Slot);
        if (check.PackError != null && _slotStatus == GameSaveStatusEnum.Success)
        {
            BlockContinue(check.PackError, check.Slot.SchemaVersion);
        }
    }

    private void SetSlotDetails(in GameWorldReadResult result)
    {
        _slotPacks = result.Packs;
        _slotReadable = result.Status == GameSaveStatusEnum.Success;
        if (_mods?.IsOpen == true)
        {
            _mods.UpdateSlot(ContentSystem?.Packs, _slotPacks, _slotReadable);
        }
        _slotStatus = result.Status;
        _slotIdentity = result.Identity;
        _slotAllowsOverwrite = result.Status is GameSaveStatusEnum.Success or GameSaveStatusEnum.Corrupt ||
            (result.Status == GameSaveStatusEnum.Incompatible && result.Identity != null);
        _slotTitleText = TitleSlotText(result);
        _slotSummary = DescribeSlot(result);
        var content = ContentSystem;
        string mismatch = null;
        if (result.Status == GameSaveStatusEnum.Success && content != null)
        {
            mismatch = content.Catalog == null
                ? content.FailureReason ?? "콘텐츠 초기화가 완료되지 않았습니다."
                : ContentPackSet.Incompatibility(result.Packs, content.Packs);
        }
        var blocked = SlotRestoreError ?? mismatch;
        if (blocked != null)
        {
            BlockContinue(blocked, result.SchemaVersion);
            return;
        }
        string schema = result.HasVerifiedHeader
            ? $"저장 형식 {result.SchemaVersion}"
            : "저장 형식을 확인할 수 없습니다.";
        _slotFileDetailsText = $"{schema}\n호환 상태 / {SlotStatusText(_slotStatus)}";
    }

    private string SlotBadgeText => SlotRestoreError != null ? "복원 실패" : SlotStatusText(_slotStatus);

    private void BlockContinue(string reason, ushort schema)
    {
        _slotStatus = GameSaveStatusEnum.Incompatible;
        _slotAllowsOverwrite = false;
        _slotTitleText = reason.Replace("<", "＜");
        _slotSummary = $"{_slotName} / {_slotTitleText}";
        _slotFileDetailsText = $"저장 형식 {schema}\n호환 상태 / {SlotBadgeText}";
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
            // 파일을 읽었더라도 현재 팩과 다르면 SetSlotDetails가 복원을 차단한다.
            SetSlotDetails(result);
            if (_slotStatus != GameSaveStatusEnum.Success)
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
            SetSlotDetails(new GameWorldReadResult(GameSaveStatusEnum.IoError));
            ReportPreparationFailure("저장 파일을 불러올 수 없습니다.");
        }
    }

    private void PrepareWorld()
    {
        _preparedWorld = new GameLoadWorldPreparation(_prefabSubScene.SceneGUID, ModsDirectory, _pendingMods);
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
        bool restoringCheckedSlot = false;
        try
        {
            // 저장을 다시 읽는 동안 이미 준비가 끝난 후보는 갱신하지 않는다.
            if (_matchCheck == null && _inspectionSlot == null)
            {
                _preparedWorld.AdvanceInitialization();
            }
            if (_preparedWorld.HasFailed)
            {
                if (!_returningToTitle && _preparedWorld.ContentError != null)
                {
                    BlockContinue(_preparedWorld.ContentError, _loadResult.SchemaVersion);
                }
                ReportPreparationFailure(_preparedWorld.ContentError ?? "월드 초기화에 실패했습니다.");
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

            if (_pendingMods != null && _mods.IsInspecting)
            {
                AdvanceInspection();
                return;
            }
            if ((!_returningToTitle || _pendingMods?.MatchingSave == true) && !TryCompleteSlotCheck())
            {
                return;
            }
            if (_returningToTitle)
            {
                _world = _preparedWorld.ActivateTitle(previous, out _startGate, _pendingMods);
            }
            else
            {
                restoringCheckedSlot = true;
                _world = _preparedWorld.RestoreAndActivate(_loadResult.Snapshot, previous);
                _startGate = Entity.Null;
            }
        }
        catch (InvalidDataException error)
        {
            // 다시 읽은 슬롯이 다른 파일이라면 이전 월드의 실패로 막지 않는다.
            if (!_returningToTitle && _slotIdentity == _loadResult.Identity)
            {
                string mismatch = ContentPackSet.Incompatibility(_loadResult.Packs, _preparedWorld.Packs);
                if (mismatch != null)
                {
                    BlockContinue(mismatch, _loadResult.SchemaVersion);
                }
                else if (restoringCheckedSlot)
                {
                    _rejectedRestores[_slot.Number - 1] = (_slotIdentity, error.Message);
                    BlockContinue(error.Message, _loadResult.SchemaVersion);
                }
            }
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
        _returnFailed = false;
        _exitPrompt = SessionExitEnum.None;
        _menuStatusText = string.Empty;
        _fatalMessage = null;
        _fatalSaveFailure = null;
        if (_returningToTitle)
        {
            if (_pendingMods != null)
            {
                _mods.Close();
                _pendingMods = null;
                _modalDismissedFrame = Time.frameCount;
            }
            _sessionReady = false;
            _sessionCheckpointIdentity = null;
            _sessionSaveText = null;
            _slot = _slot.CreateSession();
            _lastSaveResult = string.Empty;
            _startStatusText = string.Empty;
            ResetEntryCamera();
            CheckSlot();
        }
        else
        {
            _slot.ConfirmRestored(_loadResult);
            _sessionCheckpointIdentity = _loadResult.Identity;
            _sessionSaveText = $"불러온 저장 {FormatSaveTime(_loadResult.SavedAtUtc)}";
            _sessionReady = true;
            SetSaveNotice($"{_slotName}에서 이어갑니다.");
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

    // 미리보기는 최신 슬롯과 후보의 차이를 보여 준다. 게시를 위한 잠금과 일치 검사는 실제 적용 때만 한다.
    private void AdvanceInspection()
    {
        _inspectionSlot ??= ReadSlotAsync(_slot, _sessionReady ? null : ModsDirectory);
        if (!_inspectionSlot.IsCompleted)
        {
            if (Time.realtimeSinceStartupAsDouble >= _preparationDeadline)
            {
                throw new InvalidDataException("미리보기의 저장 확인 시간이 초과되었습니다. 다시 시도하세요.");
            }
            return;
        }
        SetCheckedSlot(_inspectionSlot.GetAwaiter().GetResult());
        var report = _preparedWorld.InspectMods(_pendingMods, _mods.PreviewSeed, _slotPacks, _slotReadable);
        ReleasePreparedWorld();
        _pendingMods = null;
        _returningToTitle = false;
        _mods.ShowInspection(report);
    }

    // 후보 공개까지 쓰기를 막는다. 이어하기는 처음 읽은 파일과 같아야 하고, 모드 맞추기는 구성만 같으면 된다.
    private bool TryCompleteSlotCheck()
    {
        if (_matchCheck == null)
        {
            try
            {
                _matchedSlot = _slot.HoldForActivation();
                _matchCheck = _returningToTitle ? _slot.ReadWorldAsync() : _slot.RecheckAsync(_loadResult);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (!_returningToTitle) CheckSlot();
                throw new InvalidDataException("저장 파일을 다시 확인할 수 없습니다. 슬롯을 확인한 후 다시 선택하세요.", error);
            }
        }
        if (!_matchCheck.IsCompleted)
        {
            if (Time.realtimeSinceStartupAsDouble >= _preparationDeadline)
            {
                if (!_returningToTitle) CheckSlot();
                throw new InvalidDataException("저장 확인 시간이 초과되었습니다. 다시 시도하세요.");
            }
            return false;
        }
        var latest = _matchCheck.GetAwaiter().GetResult();
        SetSlotDetails(latest);
        if (!_returningToTitle && (!_slotReadable || _loadResult.Identity != latest.Identity))
        {
            throw new InvalidDataException("월드 준비 중 저장 파일이 바뀌었거나 읽을 수 없습니다. 최신 슬롯 정보를 확인하고 다시 이어가세요.");
        }
        if (!_slotReadable || ContentPackSet.Incompatibility(_slotPacks, _preparedWorld.Packs) != null)
        {
            throw new InvalidDataException("저장 파일이 변경되었거나 읽을 수 없습니다. 최신 저장에 맞춰 다시 선택하세요.");
        }
        return true;
    }

    private void ReportPreparationFailure(string message)
    {
        ReleasePreparedWorld();
        if (_pendingMods != null)
        {
            // 읽기 실패나 시간 초과 후에도 오래된 호환 상태로 이어하기가 다시 열리지 않아야 한다.
            if (_pendingMods.MatchingSave)
            {
                CheckSlot();
            }
            _pendingMods = null;
            _returningToTitle = false;
            _mods.ReportFailure(message);
            return;
        }
        if (_returningToTitle)
        {
            _returningToTitle = false;
            _returnFailed = true;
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
        _inspectionSlot = null;
        _matchCheck = null;
        _matchedSlot?.Dispose();
        _matchedSlot = null;
        GameLoadWorldPreparation preparedWorld = _preparedWorld;
        _preparedWorld = null;
        _loadResult = default;
        preparedWorld?.Dispose();
    }

    private void OpenPause() => TryOpenPause();

    private bool TryOpenPause()
    {
        if (!CurrentWorldAvailable || !_sessionReady || _fatalMessage != null ||
            SaveInProgress || _pauseGroup != null || _awaitingOverwrite)
        {
            return false;
        }

        GameSimulationGroup group = _world.GetExistingSystemManaged<GameSimulationGroup>();
        if (group == null || !group.Enabled)
        {
            SetSaveNotice("현재 게임 틱을 일시정지할 수 없습니다.");
            RefreshScreens();
            return false;
        }

        // 이 화면이 실제로 끈 World의 전체 게임 그룹만 같은 수명에서 복구한다.
        group.Enabled = false;
        _pauseGroup = group;
        _menuStatusText = string.Empty;
        RefreshScreens();
        return true;
    }

    private void QueueResume()
    {
        if (_pauseGroup != null && _fatalMessage == null && _preparedWorld == null &&
            !SaveInProgress && !_awaitingOverwrite && _exitPrompt == SessionExitEnum.None)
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
        _exitPrompt = SessionExitEnum.None;
    }

    private void OpenReturnConfirmation() => OpenExitConfirmation(SessionExitEnum.ReturnToTitle);

    private void OpenQuitConfirmation() => OpenExitConfirmation(SessionExitEnum.Quit);

    private void OpenExitConfirmation(SessionExitEnum action)
    {
        if (!CurrentWorldAvailable || SaveInProgress || _preparedWorld != null ||
            _awaitingOverwrite || (_pauseGroup == null && _fatalMessage == null))
        {
            return;
        }

        _menuStatusText = string.Empty;
        _returnFailed = false;
        _exitPrompt = action;
        if (_slotCheck == null)
        {
            CheckSlot();
        }
        _fatalTechnicalDetails.value = false;
        RefreshScreens();
    }

    private void CancelReturn()
    {
        if (_preparedWorld == null && !SaveInProgress && !_mods.IsOpen)
        {
            _returnFailed = false;
            _exitPrompt = SessionExitEnum.None;
            _menuStatusText = string.Empty;
            _modalDismissedFrame = Time.frameCount;
            RefreshScreens();
        }
    }

    private void ConfirmExit()
    {
        if (_exitPrompt == SessionExitEnum.None || !CurrentWorldAvailable || _mods.IsOpen || SaveInProgress ||
            _preparedWorld != null || _awaitingOverwrite)
        {
            return;
        }

        if (_exitPrompt == SessionExitEnum.Quit)
        {
            QuitGame();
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

    private void RequestSaveAndExit()
    {
        if (_exitPrompt != SessionExitEnum.None && !_mods.IsOpen && _pauseGroup != null && _fatalMessage == null && !SaveInProgress)
        {
            _exitAfterSave = _exitPrompt;
            RequestSave(false);
        }
    }

    private void RequestSave(bool confirmOverwrite)
    {
        if (!CurrentWorldAvailable || !_sessionReady || SaveInProgress || _resumeClickFrame >= 0 ||
            _preparedWorld != null || _awaitingOverwrite != confirmOverwrite)
        {
            return;
        }

        if (_fatalMessage != null || SimulationFailureUtility.HasFatalError(_world.EntityManager))
        {
            ReportSaveFailure("게임이 중단되어 저장 요청을 처리하지 못했습니다.", causedByFatal: true);
            RefreshScreens();
            return;
        }

        GameSimulationGroup group = _world.GetExistingSystemManaged<GameSimulationGroup>();
        if (group == null || (!group.Enabled && group != _pauseGroup))
        {
            ReportSaveFailure("게임 틱을 실행할 수 없어 저장하지 못했습니다. 기존 슬롯은 그대로입니다.");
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
        _captureRequestedFrame = Time.frameCount;
        _lastSaveResult = string.Empty;
        _menuStatusText = string.Empty;
        group.TickCompleted += CaptureAndWrite;
        // 메뉴가 정지한 전체 그룹을 PlayerLoop에서 한 틱 진행시켜 기존 완료 경계에서 캡처한다.
        if (group == _pauseGroup)
        {
            group.Enabled = true;
        }
        RefreshScreens();
    }

    private void CaptureAndWrite(EntityManager manager)
    {
        StopCapture();
        if (!CurrentWorldAvailable)
        {
            ReportSaveFailure("현재 세션이 바뀌어 저장을 중단했습니다.");
            return;
        }
        if (SimulationFailureUtility.HasFatalError(manager))
        {
            ReportSaveFailure("게임이 중단되어 요청한 저장을 취소했습니다.", causedByFatal: true);
            return;
        }

        try
        {
            GameWorldSnapshot snapshot = GameWorldCapture.Capture(manager);
            _writeTask = _confirmCaptureOverwrite ? _slot.WriteConfirmedAsync(snapshot) : _slot.WriteAsync(snapshot);
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
            ReportSaveFailure(error is InvalidDataException or InvalidOperationException
                ? "게임 상태 검사에 실패해 저장하지 못했습니다. 기존 슬롯을 유지했습니다."
                : "현재 진행을 기록할 수 없습니다. 기존 슬롯을 유지했습니다.");
        }
    }

    private void StopCapture()
    {
        GameSimulationGroup group = _captureGroup;
        if (group == null)
        {
            return;
        }

        group.TickCompleted -= CaptureAndWrite;
        _captureGroup = null;
        if (group == _pauseGroup && _world != null && _world.IsCreated)
        {
            group.Enabled = false;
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
            if (status == GameSaveStatusEnum.Success)
            {
                GameWorldReadResult published = _slot.LastPublishedSave;
                _sessionCheckpointIdentity = published.Identity;
                _sessionSaveText = $"이번 게임의 마지막 저장 {FormatSaveTime(published.SavedAtUtc)}";
                CheckSlot();
                if (_fatalMessage == null)
                {
                    SetSaveNotice($"{_slotName}에 저장했습니다.");
                }
                SessionExitEnum action = _exitAfterSave;
                _exitAfterSave = SessionExitEnum.None;
                if (action != SessionExitEnum.None && action == _exitPrompt && _pauseGroup != null && _fatalMessage == null)
                {
                    ConfirmExit();
                }
                return;
            }
            if (status == GameSaveStatusEnum.ConfirmOverwrite && _fatalMessage == null)
            {
                _overwriteSlotSummary = DescribeSlot(_slot.PendingOverwriteDetails);
                _awaitingOverwrite = true;
                return;
            }
            ReportWriteFailure(status switch
            {
                GameSaveStatusEnum.ConfirmOverwrite => "덮어쓰기를 확인하기 전에 게임이 중단되어 기존 슬롯을 유지했습니다.",
                GameSaveStatusEnum.Incompatible => _slot?.PackMismatch ?? "지원하지 않는 버전의 저장 파일을 보존했습니다.",
                GameSaveStatusEnum.RecoveryRequired => RecoveryNotice,
                GameSaveStatusEnum.IoError => $"{_slotName}을 읽거나 쓸 수 없습니다. 파일 접근을 확인한 뒤 다시 시도하세요.",
                _ => $"{_slotName}에 저장하지 못했습니다. 기존 진행을 유지했습니다."
            });
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
            ReportWriteFailure($"{_slotName}에 저장하지 못했습니다. 파일 접근을 확인한 뒤 다시 시도하세요.");
        }
    }

    private void CancelOverwrite()
    {
        _awaitingOverwrite = false;
        _exitAfterSave = SessionExitEnum.None;
        _modalDismissedFrame = Time.frameCount;
        SetSaveNotice("저장을 취소했습니다. 기존 슬롯을 보존했습니다.");
        RefreshScreens();
    }

    private void SetSaveNotice(string message, bool failed = false)
    {
        _lastSaveResult = message;
        _saveFailed = failed;
        _saveNoticeDeadline = Time.realtimeSinceStartupAsDouble + SaveNoticeSeconds;
    }

    private void ReportSaveFailure(string message, bool causedByFatal = false)
    {
        _exitAfterSave = SessionExitEnum.None;
        if (causedByFatal)
        {
            _fatalSaveFailure = message;
        }
        SetSaveNotice(message, failed: true);
    }

    private void ReportWriteFailure(string message)
    {
        if (_fatalMessage != null)
        {
            _fatalSaveFailure ??= message;
        }
        ReportSaveFailure(message);
    }

    private void DismissSaveNotice()
    {
        _lastSaveResult = string.Empty;
        _fatalSaveFailure = null;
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
        _fatalMessage = ContentSystem?.FailureReason ??
            $"{failure.StopScope}\n{failure.Message.ToString().Replace('\u00b7', '/')}";
        _lastSaveResult = string.Empty;
        _awaitingOverwrite = false;
        _exitAfterSave = SessionExitEnum.None;
        _controls?.Close();
        if (_slotCheck == null && _slot != null)
        {
            CheckSlot();
        }
        if (_preparedWorld != null && !_returningToTitle)
        {
            ReleasePreparedWorld();
        }
    }

    private bool CanConfigureSession()
    {
        if (!CurrentWorldAvailable || _startClickFrame >= 0 || _slotCheck != null ||
            _readTask != null || _preparedWorld != null || _controls.IsOpen || SaveInProgress || _awaitingOverwrite)
        {
            return false;
        }
        if (_exitPrompt != SessionExitEnum.None)
        {
            return CanRepairReturn;
        }
        return !_sessionReady && (_startGate != Entity.Null || _fatalMessage != null);
    }

    private void OpenMods()
    {
        if (!CanConfigureSession() || _mods.IsOpen || _slotPicker.IsOpen)
        {
            return;
        }
        _mods.Open(ContentSystem?.Packs, _slotPacks, _slotReadable, CanRepairReturn, _slot.Number, _newGameSeed.value);
        RefreshScreens();
    }

    private void CloseMods()
    {
        if (_pendingMods != null) return;
        _mods.Close();
        _modalDismissedFrame = Time.frameCount;
        RefreshScreens();
    }

    private void ApplyMods(ModSelection selection)
    {
        if (!CanConfigureSession() || !_mods.IsOpen || _slotPicker.IsOpen)
        {
            _mods.ReportFailure("타이틀에서 모드를 다시 선택하세요.");
            return;
        }
        _pendingMods = selection;
        _returningToTitle = true;
        try
        {
            PrepareWorld();
        }
        catch (Exception error)
        {
            ReportPreparationFailure(error.Message);
        }
        RefreshScreens();
    }

    private void OpenSettings()
    {
        if (_slotPicker.IsOpen || _mods.IsOpen)
        {
            return;
        }
        _controls.Open(_settingsLoadStatus);
        _settingsLoadStatus = null;
        RefreshScreens();
    }

    private void CloseSettings()
    {
        _controls.Close();
        _modalDismissedFrame = Time.frameCount;
        RefreshScreens();
    }

    internal bool TryHandleBack()
    {
        if (_documentObject == null)
        {
            return false;
        }
        if (_slotPicker.IsOpen)
        {
            CloseSlotPicker();
            return true;
        }
        if (_mods.HandleBack() || _controls.TryHandleBack())
        {
            return true;
        }
        if (SaveInProgress || _preparedWorld != null || _modalDismissedFrame == Time.frameCount)
        {
            return true;
        }
        if (_awaitingOverwrite)
        {
            CancelOverwrite();
            return true;
        }
        if (_exitPrompt != SessionExitEnum.None)
        {
            CancelReturn();
            return true;
        }
        if (_fatalMessage != null)
        {
            return true;
        }
        if (_pauseGroup != null)
        {
            QueueResume();
            return true;
        }
        return false;
    }

    private void RefreshScreens()
    {
        if (_documentObject == null)
        {
            return;
        }

        bool fatal = _fatalMessage != null;
        bool configuring = _controls.IsOpen || _mods.IsOpen || _slotPicker.IsOpen;
        bool showingWorld = _sessionReady && CurrentWorldAvailable;
        bool showingTitle = !showingWorld && !fatal;
        bool canStart = CanStart();
        bool preparing = _preparedWorld != null;
        bool shieldingInput = _modalDismissedFrame == Time.frameCount;
        bool confirmingExit = _exitPrompt != SessionExitEnum.None && !_awaitingOverwrite;
        bool showingPause = _pauseGroup != null && !fatal && !configuring && !confirmingExit && !_awaitingOverwrite;
        bool showingFatal = fatal && !confirmingExit;
        bool hasModal = showingTitle || fatal || configuring || _pauseGroup != null || SaveInProgress ||
            _awaitingOverwrite || confirmingExit || shieldingInput;
        // 이미 배치된 루트에서도 모달을 표시해 같은 프레임의 차단이 새 레이아웃을 기다리지 않게 한다.
        _root.EnableInClassList(WorldInputUiBlocker.ModalUiClass, hasModal);
        PlanetMinerUi.SetGameplayPresentation(_input, _root, visible: showingWorld, interactive: !hasModal);
        PlanetMinerUi.Show(_titleScreen, showingTitle && !_mods.IsOpen);
        PlanetMinerUi.Show(_titlePanel, showingTitle && !configuring);
        PlanetMinerUi.Show(_sessionHud, showingWorld && !fatal);
        _sessionHud.SetEnabled(!hasModal);
        PlanetMinerUi.Show(_pauseScreen, showingPause);
        PlanetMinerUi.Show(_overwriteScreen, _awaitingOverwrite && !fatal);
        PlanetMinerUi.Show(_fatalScreen, showingFatal && !_mods.IsOpen && !_slotPicker.IsOpen);
        PlanetMinerUi.Show(_returnScreen, confirmingExit && !_mods.IsOpen);
        bool visibleSessionDialog = showingTitle || configuring || showingPause || showingFatal ||
            _awaitingOverwrite || confirmingExit;
        PlanetMinerUi.Show(_inputShield, shieldingInput || (SaveInProgress && !visibleSessionDialog));

        bool checkingSlot = _slotCheck != null;
        _slotBadge.text = checkingSlot ? "확인 중" : SlotBadgeText;
        _slotBadge.EnableInClassList("pm-session-slot-badge--warning", !checkingSlot &&
            _slotStatus is GameSaveStatusEnum.Corrupt or GameSaveStatusEnum.Incompatible or
                GameSaveStatusEnum.IoError or GameSaveStatusEnum.RecoveryRequired);
        _slotBadge.EnableInClassList("pm-session-slot-badge--ready", !checkingSlot && _slotStatus == GameSaveStatusEnum.Success);
        _slotDetails.text = checkingSlot ? "저장 파일을 확인하고 있습니다." : _slotTitleText;
        _slotFileDetails.text = checkingSlot ? "파일을 확인하고 있습니다." : _slotFileDetailsText;
        _slotPolicy.text = _slotStatus == GameSaveStatusEnum.Missing ? _firstSaveText :
            _slotAllowsOverwrite ? "새 게임 시작 시 기존 파일을 유지합니다. 처음 저장할 때 덮어쓰기를 확인합니다." :
            SlotRestoreError != null ? "기존 파일을 보호합니다. 백업 복원 후 새로고침하거나 다른 슬롯을 선택하세요." :
            _slotReadable ? "이어하려면 모드 관리에서 저장에 맞추세요. 새 게임은 빈 슬롯을 선택하세요." :
            "기존 파일을 보호합니다. 새 게임은 다른 슬롯을 선택하세요.";
        PlanetMinerUi.Show(_slotPolicy, !checkingSlot);
        _startStatus.text = _startStatusText;
        PlanetMinerUi.Show(_startStatus, !string.IsNullOrEmpty(_startStatusText));
        _newGameButton.SetEnabled(canStart && CanSaveNewGame && PrefabsReady());
        _newGameSeed.SetEnabled(canStart);
        bool canContinue = !checkingSlot && _slotStatus == GameSaveStatusEnum.Success;
        _loadButton.SetEnabled(canStart && canContinue);
        _loadButton.EnableInClassList("pm-button--accent", canContinue);
        _newGameButton.EnableInClassList("pm-button--accent", CanSaveNewGame && !canContinue);
        _refreshSlotButton.text = _slotStatus is GameSaveStatusEnum.IoError or GameSaveStatusEnum.RecoveryRequired
            ? "다시 확인" : "슬롯 새로고침";
        _refreshSlotButton.SetEnabled(canStart && !checkingSlot);
        bool titleIdle = !configuring && _startClickFrame < 0 && _readTask == null && !preparing &&
            (_startGate != Entity.Null || !CurrentWorldAvailable);
        _titleQuitButton.SetEnabled(titleIdle);
        _titleSettingsButton.SetEnabled(titleIdle);
        bool canEditMods = CanConfigureSession() && !_mods.IsOpen && !_slotPicker.IsOpen;
        bool canOpenSlots = CanChooseSlot && !_slotPicker.IsOpen;
        _slotListButton.SetEnabled(canOpenSlots);
        PlanetMinerUi.Show(_repairSlotButton, !_sessionReady);
        _repairSlotButton.SetEnabled(canOpenSlots);
        PlanetMinerUi.Show(_returnModsButton, CanRepairReturn);
        _returnModsButton.SetEnabled(canEditMods && CanRepairReturn);
        _modButton.SetEnabled(canEditMods);
        PlanetMinerUi.Show(_repairModsButton, !_sessionReady);
        _repairModsButton.SetEnabled(canEditMods);

        bool canUseSessionHud = !hasModal && !SaveInProgress;
        _saveButton.SetEnabled(canUseSessionHud);
        _menuButton.SetEnabled(canUseSessionHud);
        string visibleSaveNotice = SaveInProgress ? _saveProgressText : SaveNoticeVisible ? _lastSaveResult : string.Empty;
        bool dismissible = _saveFailed && SaveNoticeVisible && !SaveInProgress;
        _saveStatus.text = visibleSaveNotice;
        _saveStatus.EnableInClassList("pm-warning", dismissible);
        PlanetMinerUi.Show(_saveNotice, !visibleSessionDialog && !string.IsNullOrEmpty(visibleSaveNotice));
        PlanetMinerUi.Show(_dismissSaveNoticeButton, dismissible);

        _resumeButton.SetEnabled(_resumeClickFrame < 0 && !SaveInProgress);
        _pauseSaveButton.SetEnabled(_resumeClickFrame < 0 && !SaveInProgress);
        _pauseLastSave.text = _sessionSaveText ?? "이번 게임의 저장 기록이 없습니다.";
        _pauseSettingsButton.SetEnabled(_resumeClickFrame < 0 && !SaveInProgress);
        _pauseReturnButton.SetEnabled(!SaveInProgress);
        _pauseQuitButton.SetEnabled(!SaveInProgress);
        _menuStatus.text = visibleSaveNotice;
        _menuStatus.EnableInClassList("pm-warning", dismissible);
        PlanetMinerUi.Show(_menuStatus, !string.IsNullOrEmpty(_menuStatus.text));
        PlanetMinerUi.Show(_dismissPauseNoticeButton, dismissible);
        bool quitting = _exitPrompt == SessionExitEnum.Quit;
        _returnHeading.text = quitting ? "게임을 종료할까요?" : "타이틀로 돌아갈까요?";
        _confirmReturnButton.text = quitting ? "저장 없이 종료" : "저장 없이 돌아가기";
        _saveAndExitButton.text = quitting ? "저장하고 종료" : "저장하고 돌아가기";
        _returnSlotDetails.text = checkingSlot ? $"{_slotName} / 확인 중" : _slotSummary;
        bool currentCheckpointAvailable = canContinue && _sessionCheckpointIdentity != null &&
            _sessionCheckpointIdentity == _slotIdentity;
        _returnWarning.text = checkingSlot ? "현재 저장 상태를 확인하고 있습니다." :
            currentCheckpointAvailable ? "저장 없이 나가면 마지막 저장 이후의 진행은 사라집니다." :
            "저장 없이 나가면 이번 게임의 진행이 모두 사라집니다.";
        _overwriteSlotDetails.text = _overwriteSlotSummary;
        _returnStatus.text = !string.IsNullOrEmpty(_menuStatusText) ? _menuStatusText :
            fatal ? _fatalSaveFailure ?? string.Empty : visibleSaveNotice;
        bool dismissibleReturn = fatal ? !string.IsNullOrEmpty(_fatalSaveFailure) : dismissible;
        _returnStatus.EnableInClassList("pm-warning", dismissibleReturn || (!preparing && !string.IsNullOrEmpty(_menuStatusText)));
        PlanetMinerUi.Show(_returnStatus, !string.IsNullOrEmpty(_returnStatus.text));
        PlanetMinerUi.Show(_dismissReturnNoticeButton, dismissibleReturn);
        PlanetMinerUi.Show(_saveAndExitButton, !fatal);
        _saveAndExitButton.SetEnabled(!preparing && !SaveInProgress);
        _confirmReturnButton.SetEnabled(!preparing && !SaveInProgress);
        _cancelReturnButton.SetEnabled(!preparing && !SaveInProgress);
        _returnButton.SetEnabled(!SaveInProgress);
        _fatalQuitButton.SetEnabled(!SaveInProgress);
        _fatalDetails.text = _fatalMessage ?? string.Empty;
        _fatalRecovery.text = checkingSlot ? "복구할 저장 슬롯을 확인하고 있습니다." :
            canContinue ? $"타이틀에서 이어할 수 있습니다.\n{_slotSummary}" : _slotSummary;
        _fatalSaveStatus.text = _fatalSaveFailure ?? string.Empty;
        PlanetMinerUi.Show(_fatalSaveStatus, !string.IsNullOrEmpty(_fatalSaveStatus.text));
        PlanetMinerUi.Show(_dismissFatalNoticeButton, !string.IsNullOrEmpty(_fatalSaveStatus.text));

        VisualElement screen = configuring ? null : _awaitingOverwrite ? _overwriteScreen :
            confirmingExit ? _returnScreen : showingFatal ? _fatalScreen :
            showingPause ? _pauseScreen : showingTitle ? _titleScreen : null;
        if (_frontScreen != screen)
        {
            _frontScreen = screen;
            _titleFocusRequested = false;
            if (screen != null && screen != _titleScreen)
            {
                Button target = screen == _overwriteScreen ? _cancelOverwriteButton :
                    screen == _returnScreen ? _cancelReturnButton : screen == _fatalScreen ? _returnButton :
                    _resumeButton;
                target.schedule.Execute(() =>
                {
                    if (_frontScreen == screen && target.enabledInHierarchy)
                    {
                        target.Focus();
                    }
                });
            }
        }
        if (screen == _titleScreen && !checkingSlot && !_titleFocusRequested)
        {
            _titleFocusRequested = true;
            _titleScreen.schedule.Execute(() =>
            {
                if (_frontScreen != _titleScreen || _slotCheck != null ||
                    _titleScreen.focusController?.focusedElement is VisualElement focused && _titlePanel.Contains(focused))
                {
                    return;
                }
                Button target = _loadButton.enabledInHierarchy ? _loadButton :
                    _newGameButton.enabledInHierarchy ? _newGameButton : _slotListButton;
                if (target.enabledInHierarchy)
                {
                    target.Focus();
                }
            });
        }
    }

    // 슬롯 목록도 같은 문구를 쓴다. 어느 슬롯인지는 표시하는 쪽이 이미 보여 준다.
    private const string RecoveryNotice = "저장 파일을 자동 복구하지 못했습니다. Saves 폴더에서 이 슬롯 번호의 .previous 파일을 확인하세요.";

    internal static string TitleSlotText(in GameWorldReadResult slot)
    {
        string reason = slot.Status switch
        {
            GameSaveStatusEnum.Success or GameSaveStatusEnum.HeaderOnly => string.Empty,
            GameSaveStatusEnum.Missing => "저장된 게임이 없습니다.",
            GameSaveStatusEnum.RecoveryRequired => RecoveryNotice,
            GameSaveStatusEnum.Corrupt => "파일이 손상되어 이어할 수 없습니다.",
            GameSaveStatusEnum.Incompatible when slot.IsGameVersionMismatch => "다른 게임 버전의 저장이라 이어할 수 없습니다.",
            GameSaveStatusEnum.Incompatible => "이 게임 버전에서 열 수 없어 이어할 수 없습니다.",
            _ => "파일을 읽을 수 없어 이어할 수 없습니다. 파일 접근을 확인하고 다시 시도하세요."
        };
        if (slot.IsPreviousFile) reason = $"{reason} {RecoveryNotice}";
        string metadata = DescribeSlotMetadata(slot);
        if (string.IsNullOrEmpty(reason))
        {
            return metadata;
        }
        return string.IsNullOrEmpty(metadata) ? reason : $"{reason}\n{metadata}";
    }

    private string DescribeSlot(in GameWorldReadResult slot)
    {
        string metadata = DescribeSlotMetadata(slot);
        string status = slot.IsGameVersionMismatch ? "다른 게임 버전의 저장" : SlotStatusText(slot.Status);
        if (slot.IsPreviousFile || slot.Status == GameSaveStatusEnum.RecoveryRequired) status += $"\n{RecoveryNotice}";
        return string.IsNullOrEmpty(metadata)
            ? $"{_slotName} / {status}"
            : $"{_slotName} / {status}\n{metadata}";
    }

    private static string DescribeSlotMetadata(in GameWorldReadResult slot)
    {
        if (!slot.HasVerifiedHeader)
        {
            return string.Empty;
        }
        string time = $"마지막 저장 {FormatSaveTime(slot.SavedAtUtc)}";
        if (slot.Status is not (GameSaveStatusEnum.Success or GameSaveStatusEnum.HeaderOnly))
        {
            return time;
        }
        if (slot.Packs == null)
        {
            return $"{time}\n기본 게임";
        }
        var packs = slot.Packs.Packs;
        string more = packs.Count > 1 ? $" 외 {packs.Count - 1}개" : string.Empty;
        return $"{time}\n{packs[0].Id} {packs[0].Version}{more}";
    }

    private static string FormatSaveTime(DateTimeOffset savedAt) => savedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    private static string SlotStatusText(GameSaveStatusEnum status) => status switch
    {
        GameSaveStatusEnum.Success => "이어하기 가능",
        GameSaveStatusEnum.Missing => "빈 슬롯",
        GameSaveStatusEnum.Corrupt => "손상됨",
        GameSaveStatusEnum.Incompatible => "비호환",
        GameSaveStatusEnum.RecoveryRequired => "복구 필요",
        _ => "읽기 실패"
    };

    private void UpdateSlotLabels()
    {
        _slotName = $"슬롯 {_slot?.Number ?? 1:00}";
        _slotHeading.text = _slotName;
        _saveProgressText = $"{_slotName}에 저장하고 있습니다.";
        _firstSaveText = $"첫 수동 저장 때 {_slotName}에 기록합니다.";
        _saveButton.text = $"{_slotName} 저장";
        _pauseSaveButton.text = $"{_slotName}에 저장";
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
        _titlePanel = title;
        _titleScreen.AddToClassList("pm-session-title-backdrop");
        var titleArt = new Image
        {
            image = Resources.Load<Texture2D>("Sprites/Building/MainStation"),
            scaleMode = ScaleMode.ScaleToFit,
            tintColor = new Color32(0xd9, 0xe3, 0xdf, 0xff),
            pickingMode = PickingMode.Ignore
        };
        titleArt.AddToClassList("pm-session-title-art");
        _titleScreen.Insert(0, titleArt);
        title.AddToClassList("pm-session-title");
        var slotCard = new VisualElement { name = "slot-card" };
        slotCard.AddToClassList("pm-session-slot");
        title.Add(slotCard);
        var slotHeader = new VisualElement();
        slotHeader.AddToClassList("pm-session-slot-header");
        slotCard.Add(slotHeader);
        _slotHeading = PlanetMinerUi.Text(string.Empty, "pm-section__title", "slot-heading");
        slotHeader.Add(_slotHeading);
        _slotBadge = PlanetMinerUi.Text(string.Empty, "pm-session-slot-badge", "slot-badge");
        slotHeader.Add(_slotBadge);
        _slotDetails = PlanetMinerUi.Text(string.Empty, "pm-text", "slot-details");
        slotCard.Add(_slotDetails);
        var fileDetails = new Foldout { name = "slot-file-details", text = "파일 상세", value = false };
        _slotFileDetails = PlanetMinerUi.Text(string.Empty, "pm-caption", "slot-file-metadata");
        fileDetails.Add(_slotFileDetails);
        slotCard.Add(fileDetails);
        var slotActions = AddActions(slotCard, "slot-actions");
        _slotListButton = PlanetMinerUi.Button("슬롯 선택", OpenSlotPicker, name: "slot-list");
        slotActions.Add(_slotListButton);
        _refreshSlotButton = PlanetMinerUi.Button("슬롯 새로고침", RefreshSlot, name: "refresh-slot");
        slotActions.Add(_refreshSlotButton);
        _newGameSeed = new TextField("새 게임 시드 (비우면 기본값)") { name = "new-game-seed" };
        title.Add(_newGameSeed);
        _newGameButton = PlanetMinerUi.Button("새 게임", StartNewGame, "pm-button--accent", "new-game");
        _loadButton = PlanetMinerUi.Button("이어하기", ReadSave, name: "continue-game");
        var startActions = AddActions(title, "start-actions");
        startActions.AddToClassList("pm-session-primary-actions");
        startActions.Add(_newGameButton);
        startActions.Add(_loadButton);
        _slotPolicy = PlanetMinerUi.Text(string.Empty, "pm-caption", "slot-policy");
        title.Add(_slotPolicy);
        _startStatus = PlanetMinerUi.Text(string.Empty, "pm-status", "load-status");
        title.Add(_startStatus);
        var titleActions = AddActions(title, "title-actions");
        _titleSettingsButton = PlanetMinerUi.Button("조작 설정", OpenSettings, name: "title-settings");
        _titleQuitButton = PlanetMinerUi.Button("종료", QuitGame, name: "quit-game");
        _modButton = PlanetMinerUi.Button("모드 관리", OpenMods, name: "title-mods");
        titleActions.Add(_modButton);
        titleActions.Add(_titleSettingsButton);
        titleActions.Add(_titleQuitButton);

        _sessionHud = PlanetMinerUi.Panel("pm-dock-top-right", "session-hud");
        _sessionHud.AddToClassList("pm-session-hud");
        root.Add(_sessionHud);
        PlanetMinerDocking.RegisterTop(_sessionHud);
        var sessionActions = AddActions(_sessionHud, "session-actions");
        _saveButton = PlanetMinerUi.Button(string.Empty, () => RequestSave(false), name: "save-game");
        _menuButton = PlanetMinerUi.Button("메뉴", OpenPause, name: "pause-game");
        sessionActions.Add(_saveButton);
        sessionActions.Add(_menuButton);
        _saveStatus = PlanetMinerUi.Text(string.Empty, "pm-status", "save-status");
        _saveNotice = PlanetMinerUi.Panel("pm-session-toast", "save-notice");
        _saveNotice.Add(_saveStatus);
        _dismissSaveNoticeButton = AddDismissSaveNotice(_saveNotice);
        _sessionHud.Add(_saveNotice);

        VisualElement pause = AddModal(root, "pause-screen", "일시정지", out _pauseScreen);
        _resumeButton = PlanetMinerUi.Button("계속하기", QueueResume, "pm-button--accent", "resume-game");
        pause.Add(_resumeButton);
        _pauseSaveButton = PlanetMinerUi.Button(string.Empty, () => RequestSave(false), name: "save-paused-game");
        UpdateSlotLabels();
        pause.Add(_pauseSaveButton);
        _pauseLastSave = PlanetMinerUi.Text(string.Empty, "pm-caption", "pause-last-save");
        pause.Add(_pauseLastSave);
        _pauseSettingsButton = PlanetMinerUi.Button("조작 설정", OpenSettings, name: "pause-settings");
        pause.Add(_pauseSettingsButton);
        _pauseReturnButton = PlanetMinerUi.Button("타이틀로 돌아가기", OpenReturnConfirmation, name: "return-to-title");
        pause.Add(_pauseReturnButton);
        _pauseQuitButton = PlanetMinerUi.Button("종료", OpenQuitConfirmation, name: "quit-paused-game");
        pause.Add(_pauseQuitButton);
        _menuStatus = PlanetMinerUi.Text(string.Empty, "pm-warning", "pause-status");
        pause.Add(_menuStatus);
        _dismissPauseNoticeButton = AddDismissSaveNotice(pause);

        VisualElement overwrite = AddModal(root, "overwrite-screen", "저장 덮어쓰기", out _overwriteScreen);
        _overwriteSlotDetails = PlanetMinerUi.Text(string.Empty, "pm-session-slot-summary", "overwrite-slot-details");
        overwrite.Add(_overwriteSlotDetails);
        overwrite.Add(PlanetMinerUi.Text("덮어쓰면 이전 진행을 복구할 수 없습니다. 취소하면 기존 파일을 유지합니다.", "pm-warning"));
        var overwriteActions = AddActions(overwrite, "overwrite-actions");
        _cancelOverwriteButton = PlanetMinerUi.Button("취소", CancelOverwrite, "pm-session-safe-action", "cancel-overwrite");
        overwriteActions.Add(_cancelOverwriteButton);
        overwriteActions.Add(PlanetMinerUi.Button("덮어쓰기", () => RequestSave(true), "pm-session-danger", "confirm-overwrite"));

        VisualElement fatal = AddModal(root, "fatal-screen", "게임이 중단되었습니다", out _fatalScreen);
        fatal.Add(PlanetMinerUi.Text("월드에 오류가 발생해 게임을 계속할 수 없습니다."));
        fatal.Add(PlanetMinerUi.Text("현재 진행을 저장할 수 없습니다.", "pm-warning", "fatal-scope"));
        _fatalDetails = PlanetMinerUi.Text(string.Empty, "pm-caption", "fatal-details");
        _fatalSaveStatus = PlanetMinerUi.Text(string.Empty, "pm-warning", "fatal-save-status");
        _fatalRecovery = PlanetMinerUi.Text(string.Empty, "pm-caption", "fatal-recovery-slot");
        fatal.Add(_fatalRecovery);
        fatal.Add(_fatalSaveStatus);
        _dismissFatalNoticeButton = AddDismissSaveNotice(fatal);
        var fatalActions = AddActions(fatal, "fatal-actions");
        _returnButton = PlanetMinerUi.Button("타이틀로 돌아가기", OpenReturnConfirmation, "pm-button--accent", "recover-to-title");
        _fatalQuitButton = PlanetMinerUi.Button("종료", OpenQuitConfirmation, name: "quit-failed-game");
        _repairModsButton = PlanetMinerUi.Button("모드 관리", OpenMods, name: "repair-mods");
        _repairSlotButton = PlanetMinerUi.Button("슬롯 선택", OpenSlotPicker, name: "repair-slot-list");
        fatalActions.Add(_repairSlotButton);
        fatalActions.Add(_repairModsButton);
        fatalActions.Add(_returnButton);
        fatalActions.Add(_fatalQuitButton);
        _fatalTechnicalDetails = new Foldout { name = "fatal-technical-details", text = "기술 세부 정보", value = false };
        _fatalTechnicalDetails.Add(_fatalDetails);
        fatal.Add(_fatalTechnicalDetails);

        VisualElement confirmReturn = AddModal(root, "return-screen", "타이틀로 돌아가기", out _returnScreen);
        _returnHeading = confirmReturn.Q<Label>("return-screen-heading");
        _returnSlotDetails = PlanetMinerUi.Text(string.Empty, "pm-session-slot-summary", "return-slot-details");
        confirmReturn.Add(_returnSlotDetails);
        _returnWarning = PlanetMinerUi.Text(string.Empty, "pm-warning", "return-warning");
        confirmReturn.Add(_returnWarning);
        _returnStatus = PlanetMinerUi.Text(string.Empty, "pm-status", "return-status");
        confirmReturn.Add(_returnStatus);
        _dismissReturnNoticeButton = AddDismissSaveNotice(confirmReturn);
        _returnModsButton = PlanetMinerUi.Button("모드 관리", OpenMods, name: "return-mods");
        confirmReturn.Add(_returnModsButton);
        var returnActions = AddActions(confirmReturn, "return-actions");
        returnActions.AddToClassList("pm-session-primary-actions");
        _cancelReturnButton = PlanetMinerUi.Button("취소", CancelReturn, "pm-session-safe-action", "cancel-return");
        _saveAndExitButton = PlanetMinerUi.Button("저장하고 돌아가기", RequestSaveAndExit, name: "save-and-exit");
        _confirmReturnButton = PlanetMinerUi.Button("저장 없이 돌아가기", ConfirmExit, "pm-session-danger", "confirm-return");
        returnActions.Add(_cancelReturnButton);
        returnActions.Add(_saveAndExitButton);
        returnActions.Add(_confirmReturnButton);

        _slotPicker = new GameSaveSlotPicker(root, SelectSlot, CloseSlotPicker, () => CanChooseSlot, OnSlotDeletion);
        _mods = new ModManagerView(root, ApplyMods, CloseMods, ModsDirectory,
            seed => _newGameSeed.SetValueWithoutNotify(seed.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        _controls = new WorldInputSettingsView(root, _input, CloseSettings);

        _inputShield = new VisualElement { name = "modal-dismissal-shield" };
        _inputShield.AddToClassList("pm-session-input-shield");
        _inputShield.AddToClassList(WorldInputUiBlocker.ModalUiClass);
        root.Add(_inputShield);
        PlanetMinerUi.RegisterBackHandler(this, root, PlanetMinerBackStage.Modal, TryHandleBack);
        PlanetMinerUi.RegisterBackHandler(this, root, PlanetMinerBackStage.Pause, TryOpenPause);
    }

    private Button AddDismissSaveNotice(VisualElement parent)
    {
        Button dismiss = PlanetMinerUi.Button("확인", DismissSaveNotice, "pm-session-notice-dismiss");
        parent.Add(dismiss);
        return dismiss;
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

    internal static VisualElement AddActions(VisualElement parent, string name)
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
        _returnFailed = false;
        _exitAfterSave = SessionExitEnum.None;
        ReleasePreparedWorld();
        ReleasePause();
        _controls?.Close();
        _mods?.Close();
        _slotPicker?.Close();
        _slotPicker = null;
        _pendingMods = null;
        _mods = null;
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
        _frontScreen = null;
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
