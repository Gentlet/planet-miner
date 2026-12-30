using System;
using System.IO;
using System.Reflection;
using Unity.Entities;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

// 전용 배치 프로세스만 실행한다. 장면의 메모리 인스턴스에 테스트 슬롯을 주입하고 저장 없이 종료한다.
[InitializeOnLoad]
public static class SessionAPlay
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string ScenePath = "Assets/Scenes/V2 Test Scene.unity";
    private static readonly string _run;
    private static string Root => Path.GetFullPath(Path.Combine("TestResults", "SessionA", _run));
    private static string Trace => Path.Combine(Root, "play.txt");
    private static GameSessionStartView _view;
    private static World _game;
    private static int _stage;
    private static int _frame;
    private static int _ticks;
    private static double _deadline;
    private static int _errors;

    static SessionAPlay()
    {
        var args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "-sessionAAudit");
        if (index < 0 || !Application.isBatchMode)
        {
            return;
        }
        _run = args[index + 1];
        var initialized = typeof(DefaultWorldInitialization).GetEvent("DefaultWorldInitialized",
            BindingFlags.NonPublic | BindingFlags.Static);
        initialized.GetAddMethod(true).Invoke(null, new object[] { (Action<World>)PrepareCatalog });
        EditorApplication.playModeStateChanged += OnPlayMode;
    }

    public static void Run()
    {
        Directory.CreateDirectory(Path.Combine(Root, "Mods"));
        EditorSceneManager.OpenScene(ScenePath);
        var view = Object.FindFirstObjectByType<GameSessionStartView>();
        if (view == null || !view.enabled)
        {
            throw new InvalidOperationException("Missing scene view");
        }
        view.enabled = false;
        File.WriteAllText(Trace, ScenePath + " / disabled before Play\n");
        // 에디터 검색 인덱스의 시작 콜백이 완료된 뒤 도메인을 전환한다.
        double readyAt = EditorApplication.timeSinceStartup + 5;
        EditorApplication.update += Begin;
        void Begin()
        {
            if (EditorApplication.timeSinceStartup < readyAt || EditorApplication.isUpdating) return;
            EditorApplication.update -= Begin;
            EditorApplication.EnterPlaymode();
        }
    }

    private static void PrepareCatalog(World world)
    {
        if ((world.Flags & WorldFlags.Game) != WorldFlags.Game)
        {
            return;
        }
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Enabled = false;
        catalog.Initialize(ContentCatalogLoader.ReadResource, Path.Combine(Root, "Mods"));
        File.AppendAllText(Trace, "Isolated catalog " + world.Name + "\n");
    }

    private static void OnPlayMode(PlayModeStateChange change)
    {
        if (change == PlayModeStateChange.EnteredEditMode)
        {
            EditorApplication.Exit(File.Exists(Path.Combine(Root, "success")) ? 0 : 1);
            return;
        }
        if (change != PlayModeStateChange.EnteredPlayMode)
        {
            return;
        }
        try
        {
            _view = Object.FindFirstObjectByType<GameSessionStartView>(FindObjectsInactive.Include);
            if (_view == null || _view.enabled || Read("_slot") != null)
            {
                throw new InvalidOperationException("Scene isolation check failed");
            }
            var world = World.DefaultGameObjectInjectionWorld;
            if (world.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Catalog == null)
            {
                PrepareCatalog(world);
            }
            var camera = _view.GetComponent<Camera>();
            Write("_slot", new GameSaveSlot(Root));
            Write("_camera", camera);
            Write("_entryCameraPosition", camera.transform.position);
            Write("_entryCameraSize", camera.orthographicSize);
            Write("_settingsLoaded", true);
            Application.logMessageReceived += OnLog;
            _view.enabled = true;
            _deadline = EditorApplication.timeSinceStartup + 180;
            EditorApplication.update += Pump;
            Mark("Isolated menu enabled");
        }
        catch (Exception error)
        {
            Stop(error.ToString());
        }
    }

    private static void OnLog(string message, string stack, LogType type)
    {
        if (type == LogType.Exception || type == LogType.Error || type == LogType.Assert)
        {
            _errors++;
            File.AppendAllText(Trace, type + " " + message + "\n");
        }
    }

    private static object Read(string name) => typeof(GameSessionStartView).GetField(name, Hidden).GetValue(_view);
    private static void Write(string name, object value) => typeof(GameSessionStartView).GetField(name, Hidden).SetValue(_view, value);
    private static void Call(string name, params object[] args) => typeof(GameSessionStartView).GetMethod(name, Hidden).Invoke(_view, args);
    private static void Tick(EntityManager manager) => _ticks++;

    private static void Mark(string description)
    {
        _frame = Time.frameCount;
        File.AppendAllText(Trace, $"frame {_frame} / ticks {_ticks} / {description}\n");
    }

    private static void Pump()
    {
        try
        {
            if (EditorApplication.timeSinceStartup > _deadline || Read("_fatalMessage") != null ||
                ((GameSaveSlot)Read("_slot")).PersistentDataPath != Root || _errors > 0)
            {
                throw new InvalidOperationException($"Stage {_stage}, errors {_errors}, status " +
                    Read("_startStatusText") + " / " + Read("_menuStatusText") + " / " + Read("_fatalMessage"));
            }
            if (Time.frameCount == _frame)
            {
                return;
            }
            var world = World.DefaultGameObjectInjectionWorld;
            var group = world.GetExistingSystemManaged<GameSimulationGroup>();
            var slot = (GameSaveSlot)Read("_slot");
            switch (_stage)
            {
                case 0:
                    if (!((Button)Read("_newGameButton")).enabledSelf || Read("_slotCheck") != null) return;
                    _game = world;
                    group.TickCompleted += Tick;
                    Call("StartNewGame");
                    Mark("New game");
                    break;
                case 1:
                    if (_ticks < 60 || !(bool)Read("_sessionReady")) return;
                    Call("OpenPause");
                    if (group.Enabled) throw new InvalidOperationException("Pause did not stop group");
                    Mark("Paused");
                    _ticks = 0;
                    break;
                case 2:
                    if (Time.frameCount - _frame < 4) return;
                    if (_ticks != 0) throw new InvalidOperationException("Paused simulation advanced");
                    Call("RequestSave", false);
                    Mark("Save requested");
                    break;
                case 3:
                    if (Read("_sessionCheckpointIdentity") == null || Read("_slotCheck") != null) return;
                    var saved = slot.ReadWorldAsync().GetAwaiter().GetResult();
                    if (_ticks != 1 || group.Enabled || saved.Status != GameSaveStatusEnum.Success ||
                        saved.Identity != (string)Read("_sessionCheckpointIdentity"))
                    {
                        throw new InvalidDataException("Paused save or identity mismatch");
                    }
                    group.TickCompleted -= Tick;
                    Mark("Paused save verified / schema " + saved.SchemaVersion);
                    Call("OpenReturnConfirmation");
                    Call("ConfirmExit");
                    break;
                case 4:
                    if (ReferenceEquals(world, _game) || Read("_slotCheck") != null ||
                        !((Button)Read("_loadButton")).enabledSelf) return;
                    if (_game.IsCreated) throw new InvalidOperationException("Previous game still live");
                    _game = world;
                    Call("ReadSave");
                    Mark("Title / continue requested");
                    break;
                case 5:
                    if (ReferenceEquals(world, _game) || !(bool)Read("_sessionReady")) return;
                    if (_game.IsCreated) throw new InvalidOperationException("Previous title still live");
                    _ticks = 0;
                    group.TickCompleted += Tick;
                    Mark("Restored game active");
                    break;
                case 6:
                    if (_ticks < 120) return;
                    group.TickCompleted -= Tick;
                    if (world.GetExistingSystemManaged<WorldInvariantValidationSystem>().TotalViolationCount != 0)
                        throw new InvalidOperationException("Invariant failed");
                    Mark("Restored ticks verified");
                    Stop(null);
                    return;
            }
            _stage++;
        }
        catch (Exception error)
        {
            Stop(error.ToString());
        }
    }

    private static void Stop(string error)
    {
        EditorApplication.update -= Pump;
        Application.logMessageReceived -= OnLog;
        File.AppendAllText(Trace, error ?? "PASS");
        if (error == null)
        {
            File.WriteAllText(Path.Combine(Root, "success"), "PASS");
        }
        EditorApplication.ExitPlaymode();
    }
}
