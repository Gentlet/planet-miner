using System;
using System.IO;
using System.Linq;
using System.Reflection;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

// 기존 메뉴/정지/저장/복원 Play의 시작과 종료는 그대로 두고 별도 판정 로그를 남긴다.
[InitializeOnLoad]
internal static class SessionACScene
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const int Recipe = 13000001;
    private static readonly bool Before;
    private static readonly string Root;
    private static readonly int2 Source = new(4, 4);
    private static readonly int2 Target = new(4, 0);
    private static GameSimulationGroup _group;
    private static WorldInputController _input;
    private static Camera _camera;
    private static Mouse _mouse;
    private static Keyboard _keyboard;
    private static InputSettings _owned;
    private static InputSettings.BackgroundBehavior _background;
    private static InputSettings.EditorInputBehaviorInPlayMode _routing;
    private static Entity _target;
    private static int _step;
    private static int _inputFrame = -1;
    private static bool _scheduled;
    private static int _observed = -1;
    private static bool _done;

    static SessionACScene()
    {
        string[] args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, "-sessionAAudit");
        if (i < 0 || !Application.isBatchMode || !args[i + 1].StartsWith("clip", StringComparison.Ordinal)) return;
        Root = Path.GetFullPath(Path.Combine("TestResults", "SessionA", args[i + 1]));
        Before = args[i + 1].StartsWith("clipbefore", StringComparison.Ordinal);
        EditorApplication.playModeStateChanged += OnMode;
    }

    private static void Log(string text) =>
        File.AppendAllText(Path.Combine(Root, "clipboard.txt"), $"{Time.frameCount} / {text}\n");

    private static T Read<T>(string field) => (T)typeof(SessionAPlay).GetField(field, Static).GetValue(null);

    private static void OnMode(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.EnteredPlayMode) EditorApplication.update += Attach;
        if (state == PlayModeStateChange.ExitingPlayMode) Detach();
    }

    private static void Attach()
    {
        if (Read<int>("_stage") != 1 || Read<int>("_ticks") < 7) return;
        EditorApplication.update -= Attach;
        try
        {
            var view = Read<GameSessionStartView>("_view");
            var slot = (GameSaveSlot)typeof(GameSessionStartView).GetField("_slot", Instance).GetValue(view);
            if (slot.PersistentDataPath != Root ||
                !(bool)typeof(GameSessionStartView).GetField("_settingsLoaded", Instance).GetValue(view))
                throw new InvalidOperationException("Isolation failed");
            _group = World.DefaultGameObjectInjectionWorld.GetExistingSystemManaged<GameSimulationGroup>();
            _input = view.GetComponent<WorldInputController>();
            _camera = view.GetComponent<Camera>();
            _camera.transform.position = new Vector3(4, 2, _camera.transform.position.z);
            _camera.orthographicSize = 7;
            // 배치 Editor에는 포커스가 있는 Game View가 없다. 월드가 만든 비저장 복제본에서만 입력을 전달한다.
            var clone = (InputSettings)typeof(WorldInputEventScope).GetField("_ownedSettings", Static).GetValue(null);
            if (clone == null || clone != InputSystem.settings || clone.hideFlags != HideFlags.HideAndDontSave ||
                EditorUtility.IsPersistent(clone) || AssetDatabase.Contains(clone))
                throw new InvalidOperationException("An isolated input settings instance is required");
            _background = clone.backgroundBehavior;
            _routing = clone.editorInputBehaviorInPlayMode;
            _owned = clone;
            _owned.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            _owned.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            Log($"Transient input clone. Game View routing for this probe. runInBackground={Application.runInBackground}");
            _mouse = InputSystem.AddDevice<Mouse>();
            _keyboard = InputSystem.AddDevice<Keyboard>();
            bool focused = (bool)typeof(WorldInputController).GetField("_hasFocus", Instance).GetValue(_input);
            if (!focused) typeof(WorldInputController).GetMethod("OnApplicationFocus", Instance).Invoke(_input, new object[] { true });
            Log($"Attached before={Before}, focused={focused}, virtual devices, pixel rect={_camera.pixelRect}");
            InputSystem.QueueStateEvent(_mouse, new MouseState { position = Point(Source) });
            _group.TickCompleted += OnTick;
            _input.FrameReady += OnFrame;
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    private static Vector2 Point(int2 cell) =>
        _camera.WorldToScreenPoint(new Vector3(cell.x, cell.y, 0));

    private static void QueueInput()
    {
        var right = new MouseState { position = Point(Source) };
        var left = new MouseState { position = Point(Target) };
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.LeftShift));
        InputSystem.QueueStateEvent(_mouse, right.WithButton(MouseButton.Right));
        InputSystem.QueueStateEvent(_mouse, new MouseState { position = right.position });
        InputSystem.QueueStateEvent(_mouse, left.WithButton(MouseButton.Left));
        InputSystem.QueueStateEvent(_mouse, new MouseState { position = left.position });
        _scheduled = true;
        Log($"Queued virtual Shift and four edges at {right.position} -> {left.position}");
    }

    private static void OnFrame(WorldInputFrame frame)
    {
        if (_done || !_scheduled) return;
        if (frame.PointerSteps == null)
        {
            Log($"Waiting for edges. pos={frame.ScreenPosition}, world={frame.HasWorldPosition}, primary={frame.Primary}, secondary={frame.Secondary}, virtual={Mouse.current == _mouse}, press={_mouse.rightButton.wasPressedThisFrame}");
            return;
        }
        try
        {
            _inputFrame = Time.frameCount;
            var manager = World.DefaultGameObjectInjectionWorld.EntityManager;
            using var query = manager.CreateEntityQuery(typeof(ChangeCrafterRecipeRequest));
            using var requests = query.ToComponentDataArray<ChangeCrafterRecipeRequest>(Allocator.Temp);
            string commands = string.Join(", ", requests.Select(r => $"{r.Source}={r.NewRecipeId}"));
            var active = manager.GetComponentData<CrafterState>(_target);
            string edges = string.Join(", ", frame.PointerSteps.Select(e => $"{e.GridCell}/{e.Primary}/{e.Secondary}/{e.SettingsModifier}"));
            Log($"FrameReady {edges}. Pending: {commands}. Target recipe={active.SelectedRecipeId}, active={active.IsCraftingActive}, progress={active.Progress}");
            if (frame.PointerSteps.Length != 4 || frame.PointerSteps.Any(e => !e.SettingsModifier) ||
                !frame.PointerSteps[0].GridCell.Equals(Source) || !frame.PointerSteps[2].GridCell.Equals(Target) ||
                !frame.PointerSteps[0].Secondary.HasFlag(WorldPointerButtonStateEnum.Pressed) ||
                !frame.PointerSteps[1].Secondary.HasFlag(WorldPointerButtonStateEnum.Released) ||
                !frame.PointerSteps[2].Primary.HasFlag(WorldPointerButtonStateEnum.Pressed) ||
                !frame.PointerSteps[3].Primary.HasFlag(WorldPointerButtonStateEnum.Released) ||
                !active.IsCraftingActive || !(active.Progress > 0) ||
                requests.Count(r => r.Source == CrafterRecipeRequestSourceEnum.Construction && r.NewRecipeId == Recipe) != (Before ? 1 : 0))
                throw new InvalidOperationException("PlayerLoop or input preconditions failed");
            _observed = requests.Single(r => r.Source == CrafterRecipeRequestSourceEnum.BuildingSettings && r.TargetCrafter == _target).NewRecipeId;
            _scheduled = false;
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    private static void OnTick(EntityManager em)
    {
        if (_done) return;
        try
        {
            switch (_step++)
            {
                case 0:
                    SpawnBuilding(em, TestBuildingIds.PowerPole, new int2(4, -1), DirectionEnum.Up);
                    SpawnBuilding(em, TestBuildingIds.Crafter, Target, DirectionEnum.Up);
                    Log("Spawn submitted for power pole and target");
                    break;
                case 1:
                    _target = At<CrafterState>(em, Target);
                    BuildingSettingsUtility.Submit(em, _target, new PlannedBuildingSettings { HasRecipe = true, RecipeId = Recipe });
                    break;
                case 2:
                    var candidate = new PlacementRequestCandidateElement(TestBuildingIds.Crafter, new int2(2), Source, DirectionEnum.Up)
                    {
                        Settings = new PlannedBuildingSettings { HasRecipe = true, RecipeId = Recipe }
                    };
                    BuildingPlacementRequestUtility.Submit(em, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), new[] { candidate });
                    break;
                case 3:
                    var site = At<ConstructionSite>(em, Source);
                    var costs = em.GetBuffer<ConstructionMaterialRequirementElement>(site);
                    if (costs.IsEmpty || !BuildingToolWorld.TryCapture(em, site, out var planned) || planned.Settings.RecipeId != Recipe)
                        throw new InvalidOperationException("No planned recipe");
                    costs = em.GetBuffer<ConstructionMaterialRequirementElement>(site);
                    for (int i = 0; i < costs.Length; ++i)
                    {
                        var charge = costs[i];
                        if (charge.ReservedQuantity != 0) throw new InvalidOperationException("Existing supply reservation");
                        charge.DeliveredQuantity = charge.RequiredQuantity;
                        costs[i] = charge;
                    }
                    InventoryTestUtility.Add(em, _target, ItemIndex.Iron_Ore, 0);
                    Log("Site recipe 13000001, injected delivered costs and one iron ore at target");
                    if (Before) QueueInput();
                    break;
                case 4:
                    var source = At<CrafterState>(em, Source);
                    var paid = em.GetComponentData<CrafterState>(_target);
                    int remaining = InventoryTestUtility.Count(em, _target);
                    Log($"TickCompleted source={em.GetComponentData<CrafterState>(source).SelectedRecipeId}, target={paid.SelectedRecipeId}, paid={paid.IsCraftingActive}, progress={paid.Progress}, stock={remaining}");
                    if (!paid.IsCraftingActive || paid.SelectedRecipeId != Recipe || remaining != 0)
                        throw new InvalidOperationException("Missing paid target cycle");
                    if (!Before) QueueInput();
                    break;
                default:
                    if (_inputFrame < 0)
                    {
                        if (_step > 10) throw new InvalidOperationException($"No routed input, primary={_input.CurrentFrame.Primary}, secondary={_input.CurrentFrame.Secondary}, world={_input.CurrentFrame.HasWorldPosition}");
                        return;
                    }
                    var state = em.GetComponentData<CrafterState>(_target);
                    int items = InventoryTestUtility.Count(em, _target);
                    int products = em.GetBuffer<ProductSlotElement>(_target).Length;
                    Log($"Next TickCompleted. Settings={_observed}, target={state.SelectedRecipeId}, paid={state.IsCraftingActive}, progress={state.Progress}, stock={items}, products={products}");
                    Log(_observed == Recipe && state.SelectedRecipeId == Recipe && state.IsCraftingActive ? "PASS" : "FAIL");
                    _done = true;
                    Detach();
                    break;
            }
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    private static void Fail(Exception error)
    {
        _done = true;
        Log("SETUP OR OBSERVATION ERROR " + error);
        Detach();
    }

    private static void Detach()
    {
        EditorApplication.update -= Attach;
        if (_group != null) _group.TickCompleted -= OnTick;
        if (_input != null) _input.FrameReady -= OnFrame;
        if (_keyboard != null && _keyboard.added) InputSystem.RemoveDevice(_keyboard);
        if (_mouse != null && _mouse.added) InputSystem.RemoveDevice(_mouse);
        if (_owned != null)
        {
            _owned.editorInputBehaviorInPlayMode = _routing;
            _owned.backgroundBehavior = _background;
            _owned = null;
        }
    }
}
