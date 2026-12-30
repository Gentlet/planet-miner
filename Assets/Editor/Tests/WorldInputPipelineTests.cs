using PlanetMiner.Tests;
using ButtonState = WorldPointerButtonStateEnum;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using Unity.Entities;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

/// <summary>가상 입력과 실제 카메라/UI 트리로 입력 전달 경계를 검사한다. Player 조작/화면 검증은 아니다.</summary>
public class WorldInputPipelineTests
{
    private GameObject _cameraObject;
    private Camera _camera;
    private CameraMovementController _movement;
    private WorldInputController _input;
    private InputActionAsset _sourceActions;
    private Mouse _mouse;
    private Keyboard _keyboard;
    private World _world;
    private World _previousWorld;
    private WorldInputTestWindow _window;
    private GameObject _uiObject;
    private PanelSettings _panelSettings;
    private InputSettings _previousInputSettings;
    private HideFlags _previousInputSettingsFlags;
    private bool _previousEventMerging;
    private object _inputFixture;

    [Test]
    public void SelectionPressMatchesForwardButtonIntervals()
    {
        const int left = 1;
        const int right = 2;
        const int length = 4;
        var steps = new WorldPointerStep[length];
        // 각 전이는 왼쪽, 오른쪽, 양쪽 중 하나를 바꾼다. 이전 갱신에서 시작한 누름은 새 선택이 아니다.
        for (int initial = 0; initial < 4; initial++)
        for (int pattern = 0; pattern < 3 * 3 * 3 * 3; pattern++)
        for (int modifiers = 0; modifiers < 1 << length; modifiers++)
        {
            int held = initial;
            int remaining = pattern;
            int active = -1;
            int completed = -1;
            ButtonState primary = ButtonState.None;
            ButtonState secondary = ButtonState.None;
            for (int i = 0; i < length; i++)
            {
                int changed = remaining % 3 + 1;
                remaining /= 3;
                int previous = held;
                held ^= changed;
                bool modifier = (modifiers & (1 << i)) != 0;
                ButtonState Edge(int button) => (changed & button) == 0 ? ButtonState.None :
                    (held & button) == 0 ? ButtonState.Released : ButtonState.Pressed | ButtonState.Held;
                var first = Edge(left);
                var second = Edge(right);
                steps[i] = new WorldPointerStep(default, default, first, second, modifier);
                primary |= first;
                secondary |= second;
                if (first.HasFlag(ButtonState.Pressed)) active = modifier ? -1 : i;
                if (((previous | held) & right) != 0) active = -1;
                if (first == ButtonState.Released)
                {
                    if (active >= 0) completed = active;
                    active = -1;
                }
            }
            // 이전 갱신부터 계속 누른 버튼은 전이가 없어도 최종 Held에 포함된다.
            primary = (primary & ~ButtonState.Held) | ((held & left) != 0 ? ButtonState.Held : ButtonState.None);
            secondary = (secondary & ~ButtonState.Held) | ((held & right) != 0 ? ButtonState.Held : ButtonState.None);
            var frame = new WorldInputFrame(0, true, default, default, default, primary, secondary, default, steps);
            Assert.AreEqual(active >= 0 ? active : completed, frame.LastSelectionPressIndex(),
                $"initial={initial}, pattern={pattern}, modifiers={modifiers}");
        }
    }

    [SetUp]
    public void SetUp()
    {
        // 공식 격리 런타임을 사용해야 EditMode에서도 Player와 같은 버튼 프레임을 검증할 수 있다.
        // predefined Editor 어셈블리는 autoReferenced=false인 TestFramework를 직접 참조할 수 없다.
        System.Type fixtureType = System.Type.GetType(
            "UnityEngine.InputSystem.InputTestFixture, Unity.InputSystem.TestFramework", true);
        _inputFixture = System.Activator.CreateInstance(fixtureType);
        Invoke(_inputFixture, "Setup");
        _previousInputSettings = InputSystem.settings;
        _previousInputSettingsFlags = _previousInputSettings.hideFlags;
        _previousEventMerging = _previousInputSettings.disableRedundantEventsMerging;
        _previousWorld = World.DefaultGameObjectInjectionWorld;
        _world = new World("World input pipeline test");
        World.DefaultGameObjectInjectionWorld = _world;
        _mouse = InputSystem.AddDevice<Mouse>();
        _keyboard = InputSystem.AddDevice<Keyboard>();
        InputActionAsset sourceActions = AssetDatabase.LoadAssetAtPath<InputActionAsset>("Assets/InputSystem_Actions.inputactions");
        Assert.IsNotNull(sourceActions);
        // 격리 런타임마다 Action 상태를 새로 만들어 원본 에셋의 이전 입력 상태를 공유하지 않는다.
        _sourceActions = Object.Instantiate(sourceActions);
        _sourceActions.hideFlags = HideFlags.HideAndDontSave;

        _cameraObject = new GameObject("World input camera");
        _cameraObject.SetActive(false);
        _camera = _cameraObject.AddComponent<Camera>();
        _camera.orthographic = true;
        _camera.orthographicSize = 5f;
        _camera.pixelRect = new Rect(0, 0, Screen.width, Screen.height);
        _cameraObject.transform.position = new Vector3(0, 0, -10);
        _movement = _cameraObject.AddComponent<CameraMovementController>();
        _input = _cameraObject.AddComponent<WorldInputController>();
        var serialized = new SerializedObject(_input);
        serialized.FindProperty("_inputActions").objectReferenceValue = _sourceActions;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        _cameraObject.SetActive(true);
        // EditMode에서는 MonoBehaviour의 런타임 갱신을 자동 실행하지 않고 필요한 진입점을 호출한다.
        if (!_movement.CanProcessInput)
        {
            Invoke(_movement, "OnEnable");
        }

        if (!_input.IsReady)
        {
            Invoke(_input, "OnEnable");
        }
        Invoke(_input, "OnApplicationFocus", true);
        StepMouse(_camera.pixelRect.center, false);
    }

    [TearDown]
    public void TearDown()
    {
        if (_window != null)
        {
            _window.Close();
        }

        if (_uiObject != null)
        {
            Object.DestroyImmediate(_uiObject);
        }

        if (_panelSettings != null)
        {
            Object.DestroyImmediate(_panelSettings);
        }

        if (_input != null)
        {
            Invoke(_input, "OnDisable");
        }

        if (_cameraObject != null)
        {
            Object.DestroyImmediate(_cameraObject);
        }

        if (_sourceActions != null)
        {
            _sourceActions.Disable();
            Object.DestroyImmediate(_sourceActions);
            _sourceActions = null;
        }

        if (_mouse != null)
        {
            InputSystem.RemoveDevice(_mouse);
        }

        if (_keyboard != null)
        {
            InputSystem.RemoveDevice(_keyboard);
        }
        World.DefaultGameObjectInjectionWorld = _previousWorld;
        if (_world != null && _world.IsCreated)
        {
            _world.Dispose();
        }

        if (_inputFixture != null)
        {
            Invoke(_inputFixture, "TearDown");
            _inputFixture = null;
        }
    }

    [Test]
    public void DisablingTitleKeepsHudAndInputBlockedUntilBootstrapIsPublished()
    {
        var session = _cameraObject.AddComponent<GameSessionStartView>();
        _panelSettings = Object.Instantiate(AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/UI Toolkit/PanelSettings.asset"));
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(GameSessionStartView).GetField("_panelSettings", fields).SetValue(session, _panelSettings);
        typeof(GameSessionStartView).GetField("_input", fields).SetValue(session, _input);
        Invoke(session, "BindWorld");
        Invoke(session, "CreateMenu");
        UIDocument hud = PlanetMinerUi.CreateDocument(_input, _panelSettings, "Startup test HUD", 0);
        _uiObject = hud.gameObject;
        VisualElement root = hud.rootVisualElement;
        Invoke(session, "RefreshScreens");
        Assert.AreEqual(DisplayStyle.None, root.style.display.value);

        session.enabled = false;
        Invoke(session, "OnDisable");
        Assert.AreEqual(DisplayStyle.None, root.style.display.value);
        Assert.IsFalse(root.enabledSelf);
        using var gates = _world.EntityManager.CreateEntityQuery(typeof(GameSessionStartPending));
        Assert.AreEqual(1, gates.CalculateEntityCount());

        Vector2 pointer = _camera.pixelRect.center;
        Vector3 initialPosition = _camera.transform.position;
        float initialSize = _camera.orthographicSize;
        QueueMouse(pointer, true, 1f);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.W, Key.R));
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 1f);
        Assert.IsFalse(_input.CurrentFrame.HasWorldPosition);
        Assert.IsFalse(_input.CurrentFrame.Construction.Has(WorldConstructionCommandEnum.Rotate));
        Assert.AreEqual(initialPosition, _camera.transform.position);
        Assert.AreEqual(initialSize, _camera.orthographicSize);

        Invoke(session, "ReleaseStartGate");
        StepMouse(pointer, true);
        Assert.IsFalse(_input.CurrentFrame.HasWorldPosition);
        Assert.AreEqual(DisplayStyle.None, root.style.display.value);

        _world.EntityManager.CreateEntity(typeof(GameBootstrapState));
        StepMouse(pointer, true);
        Assert.IsFalse(_input.CurrentFrame.HasWorldPosition);
        Assert.AreEqual(StyleKeyword.Null, root.style.display.keyword);
        Assert.IsTrue(root.enabledSelf);
        StepMouse(pointer, true);
        Assert.IsTrue(_input.CurrentFrame.HasWorldPosition);
        Assert.AreEqual(WorldPointerButtonStateEnum.None, _input.CurrentFrame.Primary);
        StepMouse(pointer, false);
        StepMouse(pointer, true);
        Assert.That(_input.CurrentFrame.Primary.HasFlag(WorldPointerButtonStateEnum.Pressed));
    }

    [Test]
    public void PointerPipeline_PublishesFinalZoomCoordinatesAndCancelsWhenWorldEnds()
    {
        Vector2 pointer = _camera.WorldToScreenPoint(new Vector3(-0.51f, 0.49f, 0));
        StepMouse(pointer, true);
        Assert.IsTrue(_input.CurrentFrame.HasWorldPosition);
        Assert.AreEqual(new int2(-1, 0), _input.CurrentFrame.GridCell);
        Assert.That(_input.CurrentFrame.Primary.HasFlag(WorldPointerButtonStateEnum.Pressed));
        Vector3 beforeZoom = _input.CurrentFrame.WorldPosition;

        StepMouse(pointer, true, 1f);
        Assert.AreEqual(4f, _camera.orthographicSize, 0.0001f);
        Assert.Less(Vector3.Distance(beforeZoom, _input.CurrentFrame.WorldPosition), 0.0001f);
        Assert.AreEqual(new int2(-1, 0), _input.CurrentFrame.GridCell);

        _world.Dispose();
        _world = new World("Replacement input world");
        World.DefaultGameObjectInjectionWorld = _world;
        StepMouse(pointer, true);
        Assert.IsFalse(_input.CurrentFrame.HasWorldPosition);
        Assert.AreEqual(WorldPointerButtonStateEnum.Cancelled, _input.CurrentFrame.Primary);
        StepMouse(pointer, true);
        Assert.AreEqual(WorldPointerButtonStateEnum.None, _input.CurrentFrame.Primary);
        StepMouse(pointer, false);
        StepMouse(pointer, true);
        Assert.That(_input.CurrentFrame.Primary.HasFlag(WorldPointerButtonStateEnum.Pressed));
        _world.Dispose();
        StepMouse(pointer, true);
        Assert.AreEqual(WorldPointerButtonStateEnum.Cancelled, _input.CurrentFrame.Primary);
        StepMouse(pointer, false);
        QueueMouse(pointer, true);
        InputSystem.Update();
        _world = new World("World after input without a world");
        World.DefaultGameObjectInjectionWorld = _world;
        Invoke(_input, "LateUpdate");
        Assert.AreEqual(WorldPointerButtonStateEnum.None, _input.CurrentFrame.Primary);
        StepMouse(pointer, true);
        Assert.AreEqual(WorldPointerButtonStateEnum.None, _input.CurrentFrame.Primary);
        StepMouse(pointer, false);
        StepMouse(pointer, true);
        Assert.That(_input.CurrentFrame.Primary.HasFlag(WorldPointerButtonStateEnum.Pressed));
    }

    [Test]
    public void FocusLoss_CancelsOnceAndRequiresAReleasedButtonBeforeNewPress()
    {
        Vector2 pointer = _camera.pixelRect.center;
        StepMouse(pointer, true);
        int cancellations = 0;
        _input.FrameReady += frame =>
        {
            if (frame.Primary == WorldPointerButtonStateEnum.Cancelled)
            {
                cancellations++;
            }
        };

        Invoke(_input, "OnApplicationFocus", false);
        Invoke(_input, "LateUpdate");
        Assert.AreEqual(1, cancellations);
        Invoke(_input, "OnApplicationFocus", true);
        StepMouse(pointer, true);
        Assert.AreEqual(WorldPointerButtonStateEnum.None, _input.CurrentFrame.Primary);
        StepMouse(pointer, false);
        StepMouse(pointer, true);
        Assert.That(_input.CurrentFrame.Primary.HasFlag(WorldPointerButtonStateEnum.Pressed));
    }

    [Test]
    public void CameraMovement_NormalizesDiagonalBoostAndKeepsThePointerAnchorAtZoomLimits()
    {
        Vector2 pointer = _camera.ViewportToScreenPoint(new Vector3(0.8f, 0.75f, 0));
        _movement.ApplyInput(Vector2.one, true, 0, pointer, 1f);
        Assert.AreEqual(16f, ((Vector2)_camera.transform.position).magnitude, 0.0001f);
        Assert.AreEqual(-10f, _camera.transform.position.z);
        Assert.IsTrue(WorldPointerUtility.TryGetWorldPosition(_camera, pointer, out Vector3 anchor));
        _movement.ApplyInput(Vector2.zero, false, 100, pointer, 0f);
        Assert.AreEqual(2f, _camera.orthographicSize);
        Assert.IsTrue(WorldPointerUtility.TryGetWorldPosition(_camera, pointer, out Vector3 afterNear));
        Assert.Less(Vector3.Distance(anchor, afterNear), 0.0001f);
        _movement.ApplyInput(Vector2.zero, false, -100, pointer, 0f);
        Assert.AreEqual(20f, _camera.orthographicSize);
        Assert.IsTrue(WorldPointerUtility.TryGetWorldPosition(_camera, pointer, out Vector3 afterFar));
        Assert.Less(Vector3.Distance(anchor, afterFar), 0.0001f);
        Assert.IsTrue(WorldPointerUtility.TryGetGridCell(new Vector3(-0.5f, 0.5f, 0), out int2 boundary));
        Assert.AreEqual(new int2(0, 1), boundary);
    }

    [Test]
    public void DisablingInput_ReleasesOnlyItsOwnActionsAndReenableDoesNotRepeatOldPress()
    {
        InputAction sharedMove = _sourceActions.FindAction("Player/Move", true);
        bool wasEnabled = sharedMove.enabled;
        sharedMove.Enable();
        try
        {
            Assert.IsTrue(InputSystem.settings.disableRedundantEventsMerging);
            Assert.AreEqual(_previousEventMerging, _previousInputSettings.disableRedundantEventsMerging);
            using (var otherReader = new WorldInputEventScope())
            {
                StepMouse(_camera.pixelRect.center, true);
                _input.enabled = false;
                Invoke(_input, "OnDisable");
                var settings = _input.GetSettings();
                settings.Camera.MoveSpeed = 6f;
                settings.BindingOverrides = new[] { Override("Player/Sprint", "<Keyboard>/leftShift", "<Keyboard>/leftCtrl") };
                Assert.IsTrue(_input.TryApplySettings(settings, out string error), error);
                Assert.IsTrue(InputSystem.settings.disableRedundantEventsMerging);
            }

            Assert.AreSame(_previousInputSettings, InputSystem.settings);
            Assert.AreEqual(_previousEventMerging, InputSystem.settings.disableRedundantEventsMerging);
            Assert.IsTrue(sharedMove.enabled);
            Assert.IsFalse(_input.CurrentFrame.HasWorldPosition);
            _input.enabled = true;
            if (!_input.IsReady)
            {
                Invoke(_input, "OnEnable");
            }
            Invoke(_input, "OnApplicationFocus", true);
            StepMouse(_camera.pixelRect.center, true);
            Assert.AreEqual(WorldPointerButtonStateEnum.None, _input.CurrentFrame.Primary);
            Assert.AreEqual(6f, _input.GetSettings().Camera.MoveSpeed);
            Assert.AreEqual("<Keyboard>/leftCtrl", Binding("Player/Sprint", "<Keyboard>/leftShift").EffectivePath);
            Assert.IsTrue(sharedMove.enabled);
        }
        finally
        {
            if (!wasEnabled)
            {
                sharedMove.Disable();
            }
        }
    }

    [Test]
    public void RuntimeSettings_RebindActualMovementAndBoost_UpdateZoomAndCancelAcceptedPointer()
    {
        string originalOverrides = _sourceActions.SaveBindingOverridesAsJson();
        var settings = _input.GetSettings();
        settings.Camera.MoveSpeed = 6f;
        settings.Camera.SpeedBoostMultiplier = 3f;
        settings.Camera.ZoomSpeed = 0.5f;
        settings.Camera.MinOrthographicSize = 3f;
        settings.Camera.MaxOrthographicSize = 12f;
        settings.BindingOverrides = new[]
        {
            Override("Player/Move", "<Keyboard>/w", "<Keyboard>/i"),
            Override("Player/Sprint", "<Keyboard>/leftShift", "<Keyboard>/leftCtrl")
        };
        settings.BindingOverrides[0].BindingId = System.Guid.Parse(settings.BindingOverrides[0].BindingId).ToString("B").ToUpperInvariant();
        StepMouse(_camera.pixelRect.center, true);
        Assert.IsTrue(_input.CurrentFrame.Primary.HasFlag(WorldPointerButtonStateEnum.Pressed));
        Assert.IsTrue(_input.TryApplySettings(settings, out string error), error);
        Assert.AreEqual(WorldPointerButtonStateEnum.Cancelled, _input.CurrentFrame.Primary);
        StepMouse(_camera.pixelRect.center, true);
        Assert.AreEqual(WorldPointerButtonStateEnum.None, _input.CurrentFrame.Primary);
        StepMouse(_camera.pixelRect.center, false);

        Vector3 start = _cameraObject.transform.position;
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.W, Key.LeftShift));
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0.5f);
        Assert.AreEqual(start, _cameraObject.transform.position);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.I, Key.LeftCtrl));
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0.5f);
        Assert.AreEqual(start.y + 9f, _cameraObject.transform.position.y, 0.0001f);

        QueueMouse(_camera.pixelRect.center, false, 1f);
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.AreEqual(4.5f, _camera.orthographicSize, 0.0001f);
        _movement.ApplyInput(Vector2.zero, false, 100f, _camera.pixelRect.center, 0f);
        Assert.AreEqual(3f, _camera.orthographicSize);
        _movement.ApplyInput(Vector2.zero, false, -100f, _camera.pixelRect.center, 0f);
        Assert.AreEqual(12f, _camera.orthographicSize);
        Assert.AreEqual(originalOverrides, _sourceActions.SaveBindingOverridesAsJson());

        // 호출자/조회 스냅샷의 편집이 이미 적용된 키를 바꾸지 않는다.
        settings.BindingOverrides[0] = Override("Player/Move", "<Keyboard>/w", "<Keyboard>/k");
        var snapshot = _input.GetSettings();
        snapshot.BindingOverrides[0] = settings.BindingOverrides[0];
        Assert.AreEqual("<Keyboard>/i", Binding("Player/Move", "<Keyboard>/w").EffectivePath);

        // 설정 적용 전에 같은 입력 갱신에서 끝난 클릭은 새 설정의 클릭으로 다시 공개하지 않는다.
        QueueMouse(_camera.pixelRect.center, true);
        QueueMouse(_camera.pixelRect.center, false);
        InputSystem.Update();
        Assert.IsTrue(_input.TryApplySettings(_input.GetSettings(), out error), error);
        Invoke(_input, "ProcessFrame", 0f);
        Assert.AreEqual(WorldPointerButtonStateEnum.None, _input.CurrentFrame.Primary);
        StepMouse(_camera.pixelRect.center, true);
        Assert.IsTrue(_input.CurrentFrame.Primary.HasFlag(WorldPointerButtonStateEnum.Pressed));
    }

    [TestCase("binding")]
    [TestCase("duplicate")]
    [TestCase("camera")]
    public void InvalidRuntimeSettings_PreserveLiveBindingsCameraAndAcceptedGesture(string invalidPart)
    {
        var settings = _input.GetSettings();
        settings.Camera.MoveSpeed = 12f;
        var first = Override("Player/Move", "<Keyboard>/w", "<Keyboard>/i");
        settings.BindingOverrides = new[]
        {
            first,
            Override("Player/Sprint", "<Keyboard>/leftShift", "<Mouse>/position")
        };
        if (invalidPart == "duplicate")
        {
            settings.BindingOverrides[1] = first;
        }
        if (invalidPart == "camera")
        {
            settings.Camera.ZoomSpeed = float.NaN;
        }
        string before = JsonUtility.ToJson(_input.GetSettings());
        InputSettings sharedSettings = InputSystem.settings;
        StepMouse(_camera.pixelRect.center, true);
        Assert.IsFalse(_input.TryApplySettings(settings, out string error));
        Assert.IsNotEmpty(error);
        Assert.IsTrue(_input.IsReady);
        Assert.AreEqual(before, JsonUtility.ToJson(_input.GetSettings()));
        Assert.AreSame(sharedSettings, InputSystem.settings);
        StepMouse(_camera.pixelRect.center, true);
        Assert.AreEqual(WorldPointerButtonStateEnum.Held, _input.CurrentFrame.Primary);
        Vector3 start = _cameraObject.transform.position;
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.W));
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0.25f);
        Assert.AreEqual(start.y + 2f, _cameraObject.transform.position.y, 0.0001f);
    }

    [Test]
    public void TwoControllers_KeepIndependentOverridesAndSharedInputSettingsLifetime()
    {
        var otherObject = new GameObject("Second world input camera");
        otherObject.SetActive(false);
        var otherCamera = otherObject.AddComponent<Camera>();
        otherCamera.orthographic = true;
        otherCamera.orthographicSize = 5f;
        var otherMovement = otherObject.AddComponent<CameraMovementController>();
        var other = otherObject.AddComponent<WorldInputController>();
        var serialized = new SerializedObject(other);
        serialized.FindProperty("_inputActions").objectReferenceValue = _sourceActions;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        InputSettings sharedSettings = InputSystem.settings;
        try
        {
            Assert.AreNotSame(_previousInputSettings, sharedSettings);
            Assert.IsTrue(sharedSettings.disableRedundantEventsMerging);
            Assert.AreEqual(_previousInputSettingsFlags, _previousInputSettings.hideFlags);
            Assert.AreEqual(_previousEventMerging, _previousInputSettings.disableRedundantEventsMerging);
            otherObject.SetActive(true);
            // OnEnable 준비가 없는 활성 대상에는 프로필만 보관하고 Action을 먼저 활성화하지 않는다.
            Invoke(other, "OnDisable");
            Assert.IsTrue(other.isActiveAndEnabled);
            Assert.IsTrue(other.TryApplySettings(other.GetSettings(), out string stagedError), stagedError);
            Assert.IsFalse(other.IsReady);
            if (!otherMovement.CanProcessInput)
            {
                Invoke(otherMovement, "OnEnable");
            }
            if (!other.IsReady)
            {
                Invoke(other, "OnEnable");
            }
            Invoke(other, "OnApplicationFocus", true);
            var settings = _input.GetSettings();
            settings.BindingOverrides = new[] { Override("Player/Move", "<Keyboard>/w", "<Keyboard>/i") };
            Assert.IsTrue(_input.TryApplySettings(settings, out string error), error);
            Vector3 firstStart = _cameraObject.transform.position;
            Vector3 otherStart = otherObject.transform.position;
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.W));
            InputSystem.Update();
            Invoke(_input, "ProcessFrame", 0.25f);
            Invoke(other, "ProcessFrame", 0.25f);
            Assert.AreEqual(firstStart, _cameraObject.transform.position);
            Assert.AreEqual(otherStart.y + 2f, otherObject.transform.position.y, 0.0001f);
            _input.enabled = false;
            Invoke(_input, "OnDisable");
            Assert.IsTrue(other.IsReady);
            Assert.AreSame(sharedSettings, InputSystem.settings);
            Invoke(other, "ProcessFrame", 0.25f);
            Assert.AreEqual(otherStart.y + 4f, otherObject.transform.position.y, 0.0001f);
        }
        finally
        {
            Invoke(other, "OnDisable");
            Object.DestroyImmediate(otherObject);
        }
        Assert.AreSame(_previousInputSettings, InputSystem.settings);
        Assert.AreEqual(_previousInputSettingsFlags, InputSystem.settings.hideFlags);
        Assert.AreEqual(_previousEventMerging, InputSystem.settings.disableRedundantEventsMerging);
        Assert.IsTrue(sharedSettings == null);
    }

    [Test]
    public void RuntimeSettings_DisableDuringActionEnabled_RejectsHandoffAndReleasesCandidate()
    {
        string before = JsonUtility.ToJson(_input.GetSettings());
        var settings = _input.GetSettings();
        settings.Camera.MoveSpeed = 6f;
        settings.BindingOverrides = new[] { Override("Player/Move", "<Keyboard>/w", "<Keyboard>/i") };
        InputAction candidate = null;
        System.Action<object, InputActionChange> disableDuringEnable = (changed, change) =>
        {
            if (candidate != null)
            {
                return;
            }
            if (change != InputActionChange.ActionEnabled)
            {
                return;
            }
            candidate = changed as InputAction;
            Assert.IsNotNull(candidate);
            _input.enabled = false;
            Invoke(_input, "OnDisable");
        };
        InputSystem.onActionChange += disableDuringEnable;
        try
        {
            Assert.IsFalse(_input.TryApplySettings(settings, out string error));
            Assert.IsNotEmpty(error);
            Assert.IsNotNull(candidate);
            Assert.IsFalse(candidate.enabled);
            Assert.IsFalse(_input.IsReady);
            Assert.AreEqual(before, JsonUtility.ToJson(_input.GetSettings()));
            Assert.AreSame(_previousInputSettings, InputSystem.settings);
        }
        finally
        {
            InputSystem.onActionChange -= disableDuringEnable;
        }
        Assert.IsTrue(_input.TryApplySettings(settings, out string stagedError), stagedError);
        Assert.IsFalse(_input.IsReady);
        _input.enabled = true;
        if (!_input.IsReady)
        {
            Invoke(_input, "OnEnable");
        }
        Assert.AreEqual("<Keyboard>/i", Binding("Player/Move", "<Keyboard>/w").EffectivePath);
    }

    [Test]
    public void SavedSettings_IgnoreOnlyTheRetiredDemolitionBinding()
    {
        var settings = _input.GetSettings();
        settings.Camera.ZoomSpeed = 2f;
        settings.BindingOverrides = new[]
        {
            new WorldInputBindingOverride
            {
                BindingId = "ecb2b1b5-0009-4cfb-bccc-b139a489dcf4",
                OverridePath = "<Keyboard>/backspace"
            },
            Override("Construction/Rotate", "<Keyboard>/r", "<Keyboard>/t")
        };

        Assert.IsTrue(WorldInputSettingsPreferences.TryApplySavedSettings(_input, settings, out string error), error);
        Assert.AreEqual(2f, _input.GetSettings().Camera.ZoomSpeed);
        Assert.AreEqual(1, _input.GetSettings().BindingOverrides.Length);
        Assert.AreEqual("<Keyboard>/t", Binding("Construction/Rotate", "<Keyboard>/r").EffectivePath);
        settings.BindingOverrides[0].BindingId = System.Guid.Empty.ToString();
        Assert.IsFalse(WorldInputSettingsPreferences.TryApplySavedSettings(_input, settings, out _));
    }

    [Test]
    public void ConstructionKeys_ArePublishedFromActionsAndCanBeRebound()
    {
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.Delete));
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.AreEqual(WorldConstructionCommandEnum.None, _input.CurrentFrame.Construction.Commands);

        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.R, Key.Digit2, Key.LeftShift));
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.IsTrue(_input.CurrentFrame.Construction.Has(WorldConstructionCommandEnum.Rotate));
        Assert.AreEqual(2, _input.CurrentFrame.Construction.SelectedSlot);
        Assert.IsTrue(_input.CurrentFrame.Construction.SettingsModifier);
        var settings = _input.GetSettings();
        settings.BindingOverrides = new[] { Override("Construction/Rotate", "<Keyboard>/r", "<Keyboard>/t") };
        Assert.IsTrue(_input.TryApplySettings(settings, out string error), error);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.R));
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.IsFalse(_input.CurrentFrame.Construction.Has(WorldConstructionCommandEnum.Rotate));
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.T));
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.IsTrue(_input.CurrentFrame.Construction.Has(WorldConstructionCommandEnum.Rotate));
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.LeftCtrl, Key.C));
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.IsTrue(_input.CurrentFrame.Construction.Has(WorldConstructionCommandEnum.Copy));
    }

    private WorldInputBindingDescriptor Binding(string action, string defaultPath)
    {
        foreach (var binding in _input.GetRebindableBindings())
        {
            if (binding.ActionName == action && binding.DefaultPath == defaultPath)
            {
                return binding;
            }
        }
        throw new System.InvalidOperationException("Required test binding is missing: " + defaultPath);
    }

    private WorldInputBindingOverride Override(string action, string defaultPath, string newPath)
    {
        return new WorldInputBindingOverride { BindingId = Binding(action, defaultPath).BindingId, OverridePath = newPath };
    }

    [UnityTest]
    public IEnumerator RegisteredUi_RejectsPressBeforeUiClosesAndCancelsTransitInOneInputUpdate()
    {
        _camera.pixelRect = new Rect(0, 0, Screen.width, Screen.height);
        _panelSettings = Object.Instantiate(AssetDatabase.LoadAssetAtPath<PanelSettings>(
            "Assets/UI Toolkit/PanelSettings.asset"));
        _panelSettings.scaleMode = PanelScaleMode.ConstantPixelSize;
        _panelSettings.scale = 1;
        _uiObject = new GameObject("Registered input UI");
        _uiObject.SetActive(false);
        UIDocument document = _uiObject.AddComponent<UIDocument>();
        document.panelSettings = _panelSettings;
        WorldInputUiBlocker blocker = _uiObject.AddComponent<WorldInputUiBlocker>();
        var serialized = new SerializedObject(blocker);
        serialized.FindProperty("_worldInput").objectReferenceValue = _input;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        _uiObject.SetActive(true);
        Invoke(blocker, "OnEnable");
        ConfigureUiRoot(document.rootVisualElement);
        yield return null;
        PrepareRuntimeUiForInput(document.rootVisualElement);

        Vector2 uiPoint = new Vector2(50, Screen.height - 50);
        Vector2 worldPoint = new Vector2(Screen.width * 0.75f, Screen.height * 0.25f);
        Assert.IsTrue(blocker.ReadState(uiPoint).BlocksPointer);
        Assert.IsFalse(blocker.ReadState(worldPoint).BlocksPointer);
        StepMouse(worldPoint, false);
        float sizeBeforeUiWheel = _camera.orthographicSize;
        QueueMouse(uiPoint, true, 1);
        QueueMouse(worldPoint, true);
        InputSystem.Update();
        _uiObject.SetActive(false);
        Invoke(blocker, "OnDisable");
        Invoke(_input, "LateUpdate");
        Assert.IsTrue(_input.CurrentFrame.HasWorldPosition);
        Assert.AreEqual(sizeBeforeUiWheel, _camera.orthographicSize);
        Assert.AreEqual(WorldPointerButtonStateEnum.None, _input.CurrentFrame.Primary);
        StepMouse(worldPoint, true);
        Assert.AreEqual(WorldPointerButtonStateEnum.None, _input.CurrentFrame.Primary);
        StepMouse(worldPoint, false);
        StepMouse(worldPoint, true);
        Assert.That(_input.CurrentFrame.Primary.HasFlag(WorldPointerButtonStateEnum.Pressed));

        QueueMouse(worldPoint, false);
        QueueMouse(worldPoint, true);
        InputSystem.Update();
        Invoke(_input, "LateUpdate");
        Assert.That(_input.CurrentFrame.Primary.HasFlag(WorldPointerButtonStateEnum.Pressed));
        Assert.That(_input.CurrentFrame.Primary.HasFlag(WorldPointerButtonStateEnum.Held));
        Assert.That(_input.CurrentFrame.Primary.HasFlag(WorldPointerButtonStateEnum.Released));
        StepMouse(worldPoint, true);
        Assert.AreEqual(WorldPointerButtonStateEnum.Held, _input.CurrentFrame.Primary);

        _uiObject.SetActive(true);
        Invoke(blocker, "OnEnable");
        ConfigureUiRoot(document.rootVisualElement);
        yield return null;
        PrepareRuntimeUiForInput(document.rootVisualElement);
        QueueMouse(uiPoint, true);
        QueueMouse(worldPoint, true);
        InputSystem.Update();
        Invoke(_input, "LateUpdate");
        Assert.AreEqual(WorldPointerButtonStateEnum.Cancelled, _input.CurrentFrame.Primary);
        StepMouse(worldPoint, true);
        Assert.AreEqual(WorldPointerButtonStateEnum.None, _input.CurrentFrame.Primary);
        float size = _camera.orthographicSize;
        StepMouse(uiPoint, false, 1);
        Assert.IsFalse(_input.CurrentFrame.HasWorldPosition);
        Assert.AreEqual(size, _camera.orthographicSize);

        QueueMouse(worldPoint, false, 1);
        QueueMouse(uiPoint, false);
        InputSystem.Update();
        Invoke(_input, "LateUpdate");
        Assert.AreEqual(size, _camera.orthographicSize);

        // 일반 UI는 키보드 이동을 허용하고 텍스트 입력과 모달은 같은 입력 경로 전체를 막는다.
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.D, Key.LeftShift));
        InputSystem.Update();
        Vector3 beforeMovement = _camera.transform.position;
        Invoke(_input, "ProcessFrame", 0.25f);
        Assert.AreEqual(beforeMovement.x + 4f, _camera.transform.position.x, 0.0001f);

        var textField = new TextField();
        document.rootVisualElement.Add(textField);
        PrepareRuntimeUiForInput(document.rootVisualElement);
        textField.Focus();
        yield return null;
        Assert.IsTrue(blocker.ReadState(worldPoint).BlocksAllInput);
        beforeMovement = _camera.transform.position;
        Invoke(_input, "ProcessFrame", 0.25f);
        Assert.AreEqual(beforeMovement, _camera.transform.position);

        textField.Blur();
        var modal = new VisualElement();
        modal.AddToClassList(WorldInputUiBlocker.ModalUiClass);
        modal.AddToClassList("input-test-panel");
        document.rootVisualElement.Add(modal);
        PrepareRuntimeUiForInput(document.rootVisualElement);
        yield return null;
        Assert.IsTrue(blocker.ReadState(worldPoint).BlocksAllInput);
        Invoke(_input, "ProcessFrame", 0.25f);
        Assert.AreEqual(beforeMovement, _camera.transform.position);
    }

    [UnityTest]
    public IEnumerator UiPipeline_BlocksUiOriginAndCancelledDragsAndHonorsTextFocusAndHiddenModals()
    {
        _window = ScriptableObject.CreateInstance<WorldInputTestWindow>();
        _window.position = new Rect(100, 100, 500, 350);
        VisualElement root = _window.rootVisualElement;
        root.styleSheets.Add(AssetDatabase.LoadAssetAtPath<StyleSheet>(
            "Assets/Editor/Tests/Fixtures/WorldInputTest.uss"));
        var panel = new VisualElement();
        panel.AddToClassList("input-test-panel");
        panel.AddToClassList(WorldInputUiBlocker.BlockingUiClass);
        var field = new TextField();
        panel.Add(field);
        root.Add(panel);
        var modalParent = new VisualElement();
        modalParent.AddToClassList("input-test-hidden");
        var modal = new VisualElement();
        modal.AddToClassList(WorldInputUiBlocker.ModalUiClass);
        modal.AddToClassList("input-test-panel");
        modalParent.Add(modal);
        root.Add(modalParent);
        _window.Show();
        yield return null;

        Vector2 inside = panel.worldBound.center;
        Vector2 outside = root.worldBound.max - new Vector2(5, 5);
        WorldInputUiState ui = WorldInputUiBlocker.ReadPanelState(root, inside);
        Assert.IsTrue(ui.BlocksPointer);
        Assert.IsFalse(ui.BlocksAllInput);
        var gesture = new WorldPointerGesture();
        Assert.AreEqual(WorldPointerButtonStateEnum.None, gesture.Advance(!ui.BlocksPointer, true, true, false));
        Assert.AreEqual(WorldPointerButtonStateEnum.None, gesture.Advance(true, false, true, false));
        gesture.Advance(true, false, false, true);
        Assert.That(gesture.Advance(true, true, true, false).HasFlag(WorldPointerButtonStateEnum.Pressed));
        Assert.AreEqual(WorldPointerButtonStateEnum.Cancelled, gesture.Advance(!ui.BlocksPointer, false, true, false));
        Assert.AreEqual(WorldPointerButtonStateEnum.None, gesture.Advance(true, false, true, false));

        field.Focus();
        yield return null;
        Assert.IsTrue(WorldInputUiBlocker.ReadPanelState(root, outside).BlocksAllInput);
        field.Blur();
        modalParent.RemoveFromClassList("input-test-hidden");
        yield return null;
        Assert.IsTrue(WorldInputUiBlocker.ReadPanelState(root, outside).BlocksAllInput);
        modalParent.AddToClassList("input-test-hidden");
        panel.SetEnabled(false);
        yield return null;
        Assert.IsFalse(WorldInputUiBlocker.ReadPanelState(root, outside).BlocksAllInput);
        Assert.IsTrue(WorldInputUiBlocker.ReadPanelState(root, inside).BlocksPointer);

        root.Clear();
        var clip = new VisualElement();
        clip.AddToClassList("input-test-clip");
        var clippedRegion = new VisualElement();
        clippedRegion.AddToClassList("input-test-clipped-region");
        clippedRegion.AddToClassList(WorldInputUiBlocker.BlockingUiClass);
        clip.Add(clippedRegion);
        root.Add(clip);
        yield return null;
        Vector2 visiblePoint = clip.worldBound.position + new Vector2(10, 10);
        Vector2 clippedPoint = clip.worldBound.position + new Vector2(150, 10);
        Assert.IsTrue(WorldInputUiBlocker.ReadPanelState(root, visiblePoint).BlocksPointer);
        Assert.IsFalse(WorldInputUiBlocker.ReadPanelState(root, clippedPoint).BlocksPointer);
        clippedRegion.AddToClassList(WorldInputUiBlocker.ModalUiClass);
        Assert.IsTrue(WorldInputUiBlocker.ReadPanelState(root, outside).BlocksAllInput);
        clippedRegion.AddToClassList("input-test-outside-clip");
        yield return null;
        Assert.IsFalse(WorldInputUiBlocker.ReadPanelState(root, outside).BlocksAllInput);
    }

    [UnityTest]
    public IEnumerator DropdownOnPanelRoot_BlocksOutsidePressUntilThePointerIsReleased()
    {
        var document = CreateConstructionBlockingUi(out var blocker);
        yield return null;
        var root = document.rootVisualElement;
        PrepareRuntimeUiForInput(root);
        var region = root.Q<VisualElement>(className: WorldInputUiBlocker.BlockingUiClass);
        var panel = root.panel;
        Vector2 outside = new Vector2(Screen.width * 0.75f, Screen.height * 0.25f);
        StepMouse(outside, false);
        Assert.IsFalse(blocker.ReadState(outside).BlocksPointer);

        var menu = new GenericDropdownMenu();
        menu.AddItem("품목", false, () => { });
        menu.DropDown(region.worldBound, region, DropdownMenuSizeMode.Fixed);
        Invoke(panel, "UpdateForRepaint");
        Assert.AreSame(panel, menu.contentContainer.panel);
        Assert.IsFalse(root.Contains(menu.contentContainer), "The dropdown must exercise the panel-level overlay.");
        Assert.IsTrue(blocker.ReadState(outside).BlocksPointer);
        Assert.IsFalse(blocker.ReadState(outside).BlocksAllInput);

        QueueMouse(outside, true);
        InputSystem.Update();
        Invoke(menu, "Hide", false);
        Invoke(_input, "ProcessFrame", 0f);
        Assert.AreEqual(WorldPointerButtonStateEnum.None, _input.CurrentFrame.Primary,
            "The dismissal press must remain suppressed after the dropdown detaches.");
        StepMouse(outside, false);
        Assert.AreEqual(WorldPointerButtonStateEnum.None, _input.CurrentFrame.Primary);
        StepMouse(outside, true);
        Assert.That(_input.CurrentFrame.Primary.HasFlag(WorldPointerButtonStateEnum.Pressed));
        StepMouse(outside, false);
    }

    [UnityTest]
    public IEnumerator MouseConstructionBinding_RespectsUiAndPressHistoryWithoutBlockingKeyboard()
    {
        var document = CreateConstructionBlockingUi(out var blocker);
        yield return null;
        PrepareRuntimeUiForInput(document.rootVisualElement);
        var tools = CreateBuildingTools();
        tools.SelectBuilding(TestBuildingIds.Belt);
        Assert.IsTrue(tools.CanRotate);
        var settings = _input.GetSettings();
        settings.BindingOverrides = new[] { Override("Construction/Rotate", "<Keyboard>/r", "<Mouse>/middleButton") };
        Assert.IsTrue(_input.TryApplySettings(settings, out string error), error);
        Vector2 ui = new Vector2(50, Screen.height - 50);
        Vector2 world = new Vector2(Screen.width * 0.75f, Screen.height * 0.25f);
        StepMouse(world, false);
        DirectionEnum before = SelectedDirection(tools);
        QueueConstructionMouse(ui, true);
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.AreEqual(before, SelectedDirection(tools), "UI middle click must not rotate the selected building.");
        QueueConstructionMouse(world, false);
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        QueueConstructionMouse(ui, true);
        QueueConstructionMouse(world, true);
        InputSystem.Update();
        _uiObject.SetActive(false);
        Invoke(blocker, "OnDisable");
        Invoke(_input, "ProcessFrame", 0f);
        Assert.AreEqual(before, SelectedDirection(tools), "Closing UI and moving must retain the blocked press history.");
        QueueConstructionMouse(world, false);
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        QueueConstructionMouse(world, true);
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.AreNotEqual(before, SelectedDirection(tools), "A fresh world middle click must rotate.");
        QueueConstructionMouse(world, false);
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        settings.BindingOverrides = System.Array.Empty<WorldInputBindingOverride>();
        Assert.IsTrue(_input.TryApplySettings(settings, out error), error);
        _uiObject.SetActive(true);
        Invoke(blocker, "OnEnable");
        ConfigureUiRoot(document.rootVisualElement);
        yield return null;
        PrepareRuntimeUiForInput(document.rootVisualElement);
        Assert.IsTrue(blocker.ReadState(ui).BlocksPointer, "The re-enabled fixture must still block pointer input.");
        before = SelectedDirection(tools);
        QueueConstructionMouse(ui, false);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.R));
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.AreNotEqual(before, SelectedDirection(tools), "Keyboard commands remain allowed over ordinary UI.");
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        settings.BindingOverrides = new[] { Override("Construction/Copy", "<Keyboard>/leftCtrl", "<Mouse>/middleButton") };
        Assert.IsTrue(_input.TryApplySettings(settings, out error), error);
        StepMouse(world, false);
        QueueConstructionMouse(ui, true);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.C));
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.IsFalse(_input.CurrentFrame.Construction.Has(WorldConstructionCommandEnum.Copy),
            "A Mouse modifier is still a pointer contribution when the Keyboard part triggers the composite.");
        QueueConstructionMouse(ui, false);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.RightCtrl, Key.C));
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.IsTrue(_input.CurrentFrame.Construction.Has(WorldConstructionCommandEnum.Copy),
            "An alternative pure Keyboard composite must remain available over ordinary UI.");
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        tools.CancelTool();
        settings.BindingOverrides = new[] { Override("Construction/SettingsModifier", "<Keyboard>/leftShift", "<Mouse>/middleButton") };
        Assert.IsTrue(_input.TryApplySettings(settings, out error), error);
        StepMouse(world, false);
        int2 cell = _input.CurrentFrame.GridCell;
        var manager = _world.EntityManager;
        Entity storage = manager.CreateEntity(typeof(BuildingIdentity), typeof(BuildingFootprint), typeof(GridPosition),
            typeof(Direction), typeof(StorageFilter), typeof(EditableStorageFilter));
        TestEntityFactory.SetBuildingIdentity(manager, storage, TestBuildingIds.Storage);
        manager.SetComponentData(storage, new BuildingFootprint(1, 1));
        manager.SetComponentData(storage, new GridPosition(cell));
        manager.SetComponentData(storage, new Direction(DirectionEnum.Up));
        manager.SetComponentData(storage, new StorageFilter(StorageFilterMode.AllowAll));
        QueueConstructionMouse(ui, true);
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        QueueConstructionMouse(world, true);
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.RightShift));
        InputSystem.QueueStateEvent(_mouse, new MouseState { position = world }
            .WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Middle)
            .WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Right));
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.IsTrue(_input.CurrentFrame.Construction.SettingsModifier,
            "A new Keyboard alternative must work while the blocked Mouse alternative remains held.");
        Assert.AreEqual("설정을 복사했습니다", tools.Status);
        using var demolition = manager.CreateEntityQuery(typeof(DroneTaskRequest));
        Assert.AreEqual(0, demolition.CalculateEntityCount(), "Settings copy must not fall through to demolition.");
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
        QueueConstructionMouse(world, true);
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.IsFalse(_input.CurrentFrame.Construction.SettingsModifier,
            "Releasing Keyboard must not revive the still-blocked Mouse modifier.");
    }

    [Test]
    public void BuildingCatalog_PreservesSnapshotUntilVisibleBuildingsOrTheirSettingsChange()
    {
        var tools = CreateBuildingTools();
        var published = tools.Catalog;
        int publishedCount = published.Count;
        int revision = tools.CatalogVersion;
        Assert.Greater(publishedCount, 0);

        Invoke(tools, "RefreshWorld");
        Assert.AreSame(published, tools.Catalog);
        Assert.AreEqual(revision, tools.CatalogVersion);

        using var query = _world.EntityManager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        var definitions = query.GetSingletonBuffer<BuildingConfigElement>();
        int unlockedId = 0;
        for (int i = 0; i < definitions.Length; i++)
        {
            var definition = definitions[i];
            if (definition.BuildingId <= 0 || definition.IsUnlocked || definition.Placement.BootstrapOnly)
            {
                continue;
            }
            definition.IsUnlocked = true;
            definitions[i] = definition;
            unlockedId = definition.BuildingId;
            break;
        }
        Assert.Greater(unlockedId, 0);

        Invoke(tools, "RefreshWorld");
        var updated = tools.Catalog;
        Assert.AreNotSame(published, updated);
        Assert.AreEqual(publishedCount, published.Count);
        Assert.AreEqual(publishedCount, updated.Count);
        Assert.IsFalse(System.Linq.Enumerable.Single(published, entry => entry.Config.BuildingId == unlockedId).Config.IsUnlocked);
        Assert.IsTrue(System.Linq.Enumerable.Single(updated, entry => entry.Config.BuildingId == unlockedId).Config.IsUnlocked);
        Assert.AreEqual(revision + 1, tools.CatalogVersion);

        Invoke(tools, "RefreshWorld");
        Assert.AreSame(updated, tools.Catalog);
        Assert.AreEqual(publishedCount, published.Count);
        Assert.AreEqual(revision + 1, tools.CatalogVersion);

        int publishedId = updated[0].Config.BuildingId;
        for (int i = 0; i < definitions.Length; i++)
        {
            var definition = definitions[i];
            if (definition.BuildingId == publishedId)
            {
                definition.Underground.MaximumGap++;
                definitions[i] = definition;
                break;
            }
        }

        Invoke(tools, "RefreshWorld");
        Assert.AreNotSame(updated, tools.Catalog);
        Assert.AreEqual(updated[0].Config.Underground.MaximumGap + 1, tools.Catalog[0].Config.Underground.MaximumGap);
        Assert.AreEqual(revision + 2, tools.CatalogVersion);
    }

    [UnityTest]
    public IEnumerator DisabledConstructionController_RejectsLiveToolbarCallbacksAndDoesNotRestoreSelection()
    {
        var tools = CreateBuildingTools();
        var toolbar = _cameraObject.AddComponent<BuildingToolbarView>();
        var hudSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/UI Toolkit/V2HudPanelSettings.asset");
        Assert.IsNotNull(hudSettings);
        var serializedToolbar = new SerializedObject(toolbar);
        serializedToolbar.FindProperty("_panelSettings").objectReferenceValue = hudSettings;
        serializedToolbar.ApplyModifiedPropertiesWithoutUndo();
        if (typeof(BuildingToolbarView).GetField("_rootObject", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(toolbar) == null)
        {
            Invoke(toolbar, "OnEnable");
        }
        yield return null;
        try
        {
            var ui = (GameObject)typeof(BuildingToolbarView).GetField("_rootObject", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(toolbar);
            Assert.IsNotEmpty(tools.Catalog);
            var firstBuilding = System.Linq.Enumerable.First(tools.Catalog, entry => entry.Config.IsUnlocked).Config;
            string buttonName = $"building-{firstBuilding.BuildingId}";
            var root = ui.GetComponent<UIDocument>().rootVisualElement;
            Button button = root.Q<Button>(buttonName);
            Assert.IsNotNull(button);
            string displayName = firstBuilding.DisplayName.ToString();
            const InputControlPath.HumanReadableStringOptions omitDevice = InputControlPath.HumanReadableStringOptions.OmitDevice;
            Assert.AreEqual(PlanetMinerUiNames.Building(displayName), button.Q<Label>("building-name")?.text);
            Assert.AreEqual(InputControlPath.ToHumanReadableString("<Keyboard>/1", omitDevice),
                button.Q<Label>("building-shortcut")?.text);
            ClickToolbarButton(button);
            Assert.AreEqual(displayName, tools.Status);
            Assert.AreEqual(BuildingToolModeEnum.Building, tools.Mode, "The fixture must actually invoke the live button callback.");

            if (!tools.CanRotate)
            {
                tools.SelectBuilding(TestBuildingIds.Belt);
            }
            Assert.IsTrue(tools.CanRotate);
            var status = root.Q<Label>("construction-mode");
            Assert.IsNotNull(status);
            StringAssert.Contains(InputControlPath.ToHumanReadableString("<Keyboard>/r", omitDevice) + " 회전", status.text);

            var settings = _input.GetSettings();
            settings.BindingOverrides = new[]
            {
                Override("Construction/Rotate", "<Keyboard>/r", "<Keyboard>/t"),
                Override("Construction/SettingsModifier", "<Keyboard>/leftShift", "<Keyboard>/leftAlt"),
                Override("Construction/SelectSlot1", "<Keyboard>/1", "<Keyboard>/f2")
            };
            Assert.IsTrue(_input.TryApplySettings(settings, out string error), error);
            Invoke(_input, "ProcessFrame", 0f);

            StringAssert.Contains(InputControlPath.ToHumanReadableString("<Keyboard>/t", omitDevice) + " 회전", status.text);
            button = root.Q<Button>(buttonName);
            Assert.IsNotNull(button);
            Assert.AreEqual(InputControlPath.ToHumanReadableString("<Keyboard>/f2", omitDevice),
                button.Q<Label>("building-shortcut")?.text);

            tools.enabled = false;
            Invoke(tools, "OnDisable");
            StringAssert.Contains("Alt+우클릭 설정 복사", status.text);
            StringAssert.Contains("Alt+좌클릭 붙여넣기", status.text);
            ClickToolbarButton(button);
            Assert.AreEqual(BuildingToolModeEnum.None, tools.Mode, "Toolbar callbacks must not select a disabled controller.");
            Assert.AreEqual(0, tools.Preview.Count);
            tools.BeginCopyRange();
            Assert.AreEqual(BuildingToolModeEnum.None, tools.Mode);
            tools.BeginDemolitionRange();
            Assert.AreEqual(BuildingToolModeEnum.None, tools.Mode);
            tools.enabled = true;
            if (typeof(WorldConstructionController).GetField("_input", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tools) == null)
            {
                Invoke(tools, "OnEnable");
            }
            Assert.AreEqual(BuildingToolModeEnum.None, tools.Mode);
            tools.SelectBuilding(TestBuildingIds.Storage);
            Assert.AreEqual(BuildingToolModeEnum.Building, tools.Mode, "An active controller must still accept selection.");
        }
        finally
        {
            Invoke(toolbar, "OnDisable");
        }
    }

    [UnityTest]
    public IEnumerator SyntheticMousePressBinding_UsesThePhysicalButtonUiHistory()
    {
        var document = CreateConstructionBlockingUi(out var blocker);
        yield return null;
        PrepareRuntimeUiForInput(document.rootVisualElement);
        var tools = CreateBuildingTools();
        tools.SelectBuilding(TestBuildingIds.Belt);
        Assert.IsTrue(tools.CanRotate);
        var settings = _input.GetSettings();
        settings.BindingOverrides = new[] { Override("Construction/Rotate", "<Keyboard>/r", "<Mouse>/press") };
        Assert.IsTrue(_input.TryApplySettings(settings, out string error), error);
        Vector2 ui = new Vector2(50, Screen.height - 50);
        Vector2 world = new Vector2(Screen.width * 0.75f, Screen.height * 0.25f);
        Assert.IsTrue(blocker.ReadState(ui).BlocksPointer);
        StepMouse(world, false);
        DirectionEnum before = SelectedDirection(tools);
        QueueMouse(ui, true);
        QueueMouse(world, true);
        InputSystem.Update();
        _uiObject.SetActive(false);
        Invoke(blocker, "OnDisable");
        Invoke(_input, "ProcessFrame", 0f);
        Assert.AreEqual(before, SelectedDirection(tools), "Synthetic press must retain the physical UI-start history.");
        StepMouse(world, true);
        Assert.AreEqual(before, SelectedDirection(tools));
        StepMouse(world, false);
        StepMouse(world, true);
        Assert.AreNotEqual(before, SelectedDirection(tools), "A new world press must work after release.");
    }

    [UnityTest]
    public IEnumerator UiCoverWithoutMouseEvents_KeepsHeldContributionsBlockedUntilRelease()
    {
        var document = CreateConstructionBlockingUi(out var blocker);
        yield return null;
        PrepareRuntimeUiForInput(document.rootVisualElement);
        CreateBuildingTools();
        var settings = _input.GetSettings();
        settings.BindingOverrides = new[]
        {
            Override("Construction/SettingsModifier", "<Keyboard>/leftShift", "<Mouse>/middleButton"),
            Override("Construction/Copy", "<Keyboard>/leftCtrl", "<Mouse>/middleButton")
        };
        Assert.IsTrue(_input.TryApplySettings(settings, out string error), error);
        Vector2 point = new Vector2(50, Screen.height - 50);
        var root = document.rootVisualElement;
        root.style.display = DisplayStyle.None;
        yield return null;
        Assert.IsFalse(blocker.ReadState(point).BlocksPointer);
        StepMouse(point, false);
        QueueConstructionMouse(point, true);
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.IsTrue(_input.CurrentFrame.Construction.SettingsModifier);
        int mouseEvents = 0;
        System.Action<InputEventPtr, InputDevice> observeMouse = (inputEvent, device) =>
        {
            if (ReferenceEquals(device, _mouse))
            {
                mouseEvents++;
            }
        };
        InputSystem.onEvent += observeMouse;
        try
        {
            root.style.display = DisplayStyle.Flex;
            yield return null;
            PrepareRuntimeUiForInput(root);
            Assert.IsTrue(blocker.ReadState(point).BlocksPointer);
            InputSystem.Update();
            Invoke(_input, "ProcessFrame", 0f);
            Assert.IsFalse(_input.CurrentFrame.HasWorldPosition, "The actual pointer must be covered by UI in this input update.");
            Assert.IsFalse(_input.CurrentFrame.Construction.SettingsModifier);
            root.style.display = DisplayStyle.None;
            yield return null;
            Assert.IsFalse(blocker.ReadState(point).BlocksPointer);
            InputSystem.Update();
            Invoke(_input, "ProcessFrame", 0f);
            Assert.IsTrue(_input.CurrentFrame.HasWorldPosition);
            Assert.AreEqual(0, mouseEvents, "The UI-cover transition must not rely on a Mouse event.");
            Assert.IsFalse(_input.CurrentFrame.Construction.SettingsModifier, "Hiding UI must not revive the held Mouse modifier.");
        }
        finally
        {
            InputSystem.onEvent -= observeMouse;
        }
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.C));
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.IsFalse(_input.CurrentFrame.Construction.Has(WorldConstructionCommandEnum.Copy));
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.RightShift, Key.RightCtrl, Key.C));
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.IsTrue(_input.CurrentFrame.Construction.SettingsModifier);
        Assert.IsTrue(_input.CurrentFrame.Construction.Has(WorldConstructionCommandEnum.Copy), "Keyboard alternatives must remain usable.");
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.IsFalse(_input.CurrentFrame.Construction.SettingsModifier);
        QueueConstructionMouse(point, false);
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        QueueConstructionMouse(point, true);
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", 0f);
        Assert.IsTrue(_input.CurrentFrame.Construction.SettingsModifier, "A fresh press must work after release.");
    }

    [Test]
    public void PipeRotationBindingSelectsFirstFluidForWholeDrag()
    {
        const int pipeBuildingId = 11000012;
        const int waterId = 16000001;
        const int steamId = 16000002;
        var tools = CreateBuildingTools();
        var manager = _world.EntityManager;
        PublishFilledPipes((new int2(-1, 0), waterId), (new int2(2, 0), steamId));

        tools.SelectBuilding(pipeBuildingId);
        Vector2 start = _camera.WorldToScreenPoint(Vector3.zero);
        Vector2 end = _camera.WorldToScreenPoint(Vector3.right);
        StepMouse(start, true);
        StepMouse(end, true);
        Assert.IsTrue(tools.CanSelectPipeFluid);
        Assert.AreEqual("자동", tools.PipeFluidSelection);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.R));
        StepMouse(end, true);
        Assert.IsTrue(FluidConfigLoader.TryGetDefinition(manager, waterId, out var waterDefinition));
        Assert.AreEqual(waterDefinition.DisplayName.ToString(), tools.PipeFluidSelection);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
        StepMouse(end, true);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.R));
        StepMouse(end, false);

        using var requests = manager.CreateEntityQuery(typeof(BuildingPlacementRequest), typeof(PlacementRequestCandidateElement));
        var candidates = manager.GetBuffer<PlacementRequestCandidateElement>(requests.GetSingletonEntity(), true);
        Assert.AreEqual(2, candidates.Length);
        Assert.AreEqual(steamId, candidates[0].Settings.InitialPipeFluidId);
        Assert.AreEqual(steamId, candidates[1].Settings.InitialPipeFluidId);
    }

    [Test]
    public void PipeRejectedDragClearsSelectionBeforePlacementAtSameCell()
    {
        const int pipeBuildingId = 11000012;
        const int waterId = 16000001;
        const int steamId = 16000002;
        var tools = CreateBuildingTools();
        var manager = _world.EntityManager;
        PublishFilledPipes((new int2(-2, 1), waterId), (new int2(0, 1), steamId), (new int2(2, 1), waterId));

        var blockerCell = new int2(1, 0);
        var blocker = manager.CreateEntity(typeof(BuildingIdentity));
        manager.SetComponentData(blocker, new BuildingIdentity(TestBuildingIds.Storage));
        using var buildings = manager.CreateEntityQuery(typeof(BuildingSpatialIndex));
        var occupiedCells = buildings.GetSingleton<BuildingSpatialIndex>().Map;
        occupiedCells.Add(blockerCell, new BuildingInfo(blocker, DirectionEnum.Up, TestBuildingIds.Storage, blockerCell));

        tools.SelectBuilding(pipeBuildingId);
        Vector2 start = _camera.WorldToScreenPoint(Vector3.left * 2f);
        Vector2 selectableEnd = _camera.WorldToScreenPoint(Vector3.zero);
        Vector2 retryCell = _camera.WorldToScreenPoint(Vector3.right * 2f);
        StepMouse(start, true);
        StepMouse(selectableEnd, true);
        Assert.IsTrue(tools.CanSelectPipeFluid);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.R));
        StepMouse(selectableEnd, true);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
        StepMouse(selectableEnd, true);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.R));
        StepMouse(selectableEnd, true);
        Assert.IsTrue(FluidConfigLoader.TryGetDefinition(manager, steamId, out var steamDefinition));
        Assert.AreEqual(steamDefinition.DisplayName.ToString(), tools.PipeFluidSelection);

        InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
        StepMouse(retryCell, false);
        using var requests = manager.CreateEntityQuery(typeof(BuildingPlacementRequest), typeof(PlacementRequestCandidateElement));
        Assert.AreEqual(0, requests.CalculateEntityCount());
        Assert.IsEmpty(tools.PipeFluidSelection);

        StepMouse(retryCell, true);
        StepMouse(retryCell, false);
        var candidates = manager.GetBuffer<PlacementRequestCandidateElement>(requests.GetSingletonEntity(), true);
        Assert.AreEqual(1, candidates.Length);
        Assert.AreEqual(new int2(2, 0), candidates[0].OriginPosition);
        Assert.AreEqual(0, candidates[0].Settings.InitialPipeFluidId);
    }

    private void PublishFilledPipes(params (int2 Cell, int FluidId)[] fixtures)
    {
        var manager = _world.EntityManager;
        var pipes = new Entity[fixtures.Length];
        for (int i = 0; i < fixtures.Length; i++)
        {
            var pipe = manager.CreateEntity(typeof(FluidBuilding), typeof(GridPosition), typeof(Direction),
                typeof(BuildingFootprint), typeof(PlacementStamp), typeof(FluidPipeState));
            manager.SetComponentData(pipe, new FluidBuilding
            {
                Config = new BuildingFluidConfig { Role = FluidBuildingRole.Pipe, NetworkCapacity = 2 }
            });
            manager.SetComponentData(pipe, new GridPosition(fixtures[i].Cell));
            manager.SetComponentData(pipe, new BuildingFootprint(1, 1));
            pipes[i] = pipe;
        }
        using var fluidConfig = manager.CreateEntityQuery(typeof(FluidConfig));
        FluidNetworkPublication.Publish(manager, fluidConfig);
        var state = manager.GetComponentObject<FluidNetworkWorldState>(fluidConfig.GetSingletonEntity());
        for (int i = 0; i < fixtures.Length; i++)
        {
            var network = state.Topology.NetworkByBuilding[pipes[i]];
            network.FluidId = fixtures[i].FluidId;
            network.Amount = 1;
        }
    }

    private UIDocument CreateConstructionBlockingUi(out WorldInputUiBlocker blocker)
    {
        _panelSettings = Object.Instantiate(AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/UI Toolkit/PanelSettings.asset"));
        _panelSettings.scaleMode = PanelScaleMode.ConstantPixelSize;
        _panelSettings.scale = 1;
        _uiObject = new GameObject("Construction binding UI");
        _uiObject.SetActive(false);
        var document = _uiObject.AddComponent<UIDocument>();
        document.panelSettings = _panelSettings;
        blocker = _uiObject.AddComponent<WorldInputUiBlocker>();
        blocker.Initialize(_input);
        _uiObject.SetActive(true);
        Invoke(blocker, "OnEnable");
        ConfigureUiRoot(document.rootVisualElement);
        return document;
    }

    private static void ClickToolbarButton(Button button)
    {
        typeof(Clickable).GetMethod("SimulateSingleClick", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Invoke(button.clickable, new object[] { null, 0 });
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SettingsPressKeepsModifierAndTargetWhenBothChangeBeforeFrame(bool releaseMouse)
    {
        var tools = CreateBuildingTools();
        var start = _camera.pixelRect.center;
        CreateEditableStorage(start);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.LeftShift));
        QueueRight(start, true);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
        var other = start + Vector2.right * (_camera.pixelRect.height * 0.3f);
        QueueRight(other, !releaseMouse);
        StepPointerEvents();
        Assert.AreEqual("설정을 복사했습니다", tools.Status);
        QueueRight(other, false);
        StepPointerEvents();
        using var requests = _world.EntityManager.CreateEntityQuery(typeof(DroneTaskRequest));
        Assert.IsTrue(requests.IsEmpty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DemolitionEndsAtReleaseEvenWithAnotherPressInTheSameUpdate(bool pressAgain)
    {
        var tools = CreateBuildingTools();
        var start = _camera.pixelRect.center;
        var other = start + Vector2.right * (_camera.pixelRect.height * 0.3f);
        var local = CreateEditableStorage(start);
        var remote = CreateEditableStorage(other);
        QueueRight(start, true);
        StepPointerEvents();
        QueueRight(start, false);
        QueueRight(other, pressAgain);
        StepPointerEvents();
        var manager = _world.EntityManager;
        using var requests = manager.CreateEntityQuery(typeof(DroneTaskRequest));
        Assert.AreEqual(local, requests.GetSingleton<DroneTaskRequest>().Target);
        Assert.AreEqual(pressAgain, tools.HasSelectionRectangle);
        if (pressAgain)
        {
            manager.DestroyEntity(requests.GetSingletonEntity());
            QueueRight(other, false);
            StepPointerEvents();
            Assert.AreEqual(remote, requests.GetSingleton<DroneTaskRequest>().Target);
        }
    }

    [Test]
    public void ReboundMoveUsesRightButtonWithoutDemolitionAndResetRestoresGesture()
    {
        CreateBuildingTools();
        var original = _input.GetSettings();
        var settings = _input.GetSettings();
        settings.BindingOverrides = new[] { Override("Player/Move", "<Keyboard>/d", "<Mouse>/rightButton") };
        Assert.IsTrue(_input.TryApplySettings(settings, out string error), error);
        var point = _camera.pixelRect.center;
        CreateEditableStorage(point);
        var before = _camera.transform.position;
        QueueRight(point, true);
        StepPointerEvents();
        StepPointerEvents(0.25f);
        Assert.Greater(_camera.transform.position.x, before.x);
        QueueRight(point, false);
        StepPointerEvents();
        using var requests = _world.EntityManager.CreateEntityQuery(typeof(DroneTaskRequest));
        Assert.IsTrue(requests.IsEmpty);

        Assert.IsTrue(_input.TryApplySettings(original, out error), error);
        _camera.transform.position = before;
        StepPointerEvents();
        QueueRight(point, true);
        QueueRight(point, false);
        StepPointerEvents();
        Assert.AreEqual(1, requests.CalculateEntityCount());
    }

    [Test]
    public void SingleUpdateDragUsesBothEndpointsBeforeFinalMovement()
    {
        CreateBuildingTools();
        var start = _camera.pixelRect.center;
        var delta = Vector2.right * (_camera.pixelRect.height * 0.22f);
        var first = CreateEditableStorage(start);
        var last = CreateEditableStorage(start + delta);
        CreateEditableStorage(start + delta * 2);
        QueueRight(start, true);
        QueueRight(start + delta, false);
        QueueRight(start + delta * 2, false);
        StepPointerEvents();

        using var query = _world.EntityManager.CreateEntityQuery(typeof(DroneTaskRequest));
        using var requests = query.ToComponentDataArray<DroneTaskRequest>(Unity.Collections.Allocator.Temp);
        Assert.AreEqual(2, requests.Length);
        CollectionAssert.AreEquivalent(new[] { first, last }, new[] { requests[0].Target, requests[1].Target });
    }

    [UnityTest]
    public IEnumerator OnlyGesturesCompletedBeforeEnteringUiReachTheWorld()
    {
        var document = CreateConstructionBlockingUi(out var blocker);
        yield return null;
        PrepareRuntimeUiForInput(document.rootVisualElement);
        var tools = CreateBuildingTools();
        Vector2 ui = new Vector2(50, Screen.height - 50);
        Vector2 world = new Vector2(Screen.width * 0.75f, Screen.height * 0.25f);
        Assert.IsTrue(blocker.ReadState(ui).BlocksPointer);
        var storage = CreateEditableStorage(world);
        using var requests = _world.EntityManager.CreateEntityQuery(typeof(DroneTaskRequest));
        QueueRight(world, true);
        StepPointerEvents();
        QueueRight(ui, true);
        QueueRight(world, false);
        StepPointerEvents();
        Assert.AreEqual(WorldPointerButtonStateEnum.Cancelled, _input.CurrentFrame.Secondary);
        Assert.IsTrue(requests.IsEmpty);
        QueueRight(ui, true);
        QueueRight(world, false);
        StepPointerEvents();
        Assert.IsTrue(requests.IsEmpty);

        QueueRight(world, true);
        QueueRight(world, false);
        QueueRight(ui, false);
        StepPointerEvents();
        Assert.IsFalse(_input.CurrentFrame.HasWorldPosition);
        Assert.AreEqual(storage, requests.GetSingleton<DroneTaskRequest>().Target);
        Assert.IsFalse(tools.HasSelectionRectangle);
        QueueMouse(world, true);
        QueueMouse(world, false);
        QueueMouse(ui, false);
        StepPointerEvents();
        Assert.IsFalse(_input.CurrentFrame.HasWorldPosition);
        Assert.IsTrue(_input.CurrentFrame.Primary.HasFlag(WorldPointerButtonStateEnum.Pressed));
        Assert.AreEqual(_world.EntityManager.GetComponentData<GridPosition>(storage).Value,
            _input.CurrentFrame.PrimaryPress.GridCell);
    }

    [UnityTest]
    public IEnumerator CancellingRightDragWithAnOverlappingLeftClickNeverSubmitsDemolition()
    {
        var document = CreateConstructionBlockingUi(out _);
        yield return null;
        PrepareRuntimeUiForInput(document.rootVisualElement);
        var tools = CreateBuildingTools();
        Vector2 world = new Vector2(Screen.width * 0.75f, Screen.height * 0.25f);
        CreateEditableStorage(world);
        QueueRight(world, true);
        StepPointerEvents();
        Assert.IsTrue(tools.HasSelectionRectangle);
        InputSystem.QueueStateEvent(_mouse, new MouseState { position = world }
            .WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Right)
            .WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Left));
        QueueRight(world, true);
        QueueRight(new Vector2(50, Screen.height - 50), false);
        StepPointerEvents();
        Assert.IsTrue(_input.CurrentFrame.HasPrimaryPress);
        Assert.AreEqual(WorldPointerButtonStateEnum.Cancelled, _input.CurrentFrame.Secondary);
        Assert.IsFalse(tools.HasSelectionRectangle);
        StepMouse(world, false);
        using var requests = _world.EntityManager.CreateEntityQuery(typeof(DroneTaskRequest));
        Assert.IsTrue(requests.IsEmpty);
    }

    [Test]
    public void RightButtonBoundToRotateDoesNotAlsoCancelTheTool()
    {
        var tools = CreateBuildingTools();
        tools.SelectBuilding(TestBuildingIds.Belt);
        var settings = _input.GetSettings();
        settings.BindingOverrides = new[] { Override("Construction/Rotate", "<Keyboard>/r", "<Mouse>/rightButton") };
        Assert.IsTrue(_input.TryApplySettings(settings, out string error), error);
        var point = _camera.pixelRect.center;
        StepMouse(point, false);
        var before = SelectedDirection(tools);
        QueueRight(point, true);
        StepPointerEvents();
        Assert.AreNotEqual(before, SelectedDirection(tools));
        Assert.IsTrue(tools.CanRotate);
        Assert.AreEqual(WorldPointerButtonStateEnum.None, _input.CurrentFrame.Secondary);
        QueueRight(point, false);
        StepPointerEvents();
        Assert.IsTrue(tools.CanRotate);
    }

    [Test]
    public void PhysicalLeftButtonAliasesShowOpposingMovementConflict()
    {
        var settings = _input.GetSettings();
        settings.BindingOverrides = new[]
        {
            Override("Player/Move", "<Keyboard>/w", "<Mouse>/press"),
            Override("Player/Move", "<Keyboard>/s", "<Mouse>/leftButton")
        };
        Assert.IsTrue(_input.TryApplySettings(settings, out string error), error);
        var root = new VisualElement();
        var view = new WorldInputSettingsView(root, _input, () => { });
        try
        {
            view.Open(null);
            string warning = root.Q<Label>("controls-conflicts").text;
            StringAssert.Contains("위 / 아래 이동", warning);
            StringAssert.Contains("마우스 왼쪽", warning);
        }
        finally
        {
            view.Close();
        }
    }

    [TestCase("<Mouse>/<Button>")]
    [TestCase("<Mouse>/<Button>rightButton")]
    [TestCase("<Mouse>/scroll/up")]
    [TestCase("<Keyboard>/<Key>")]
    [TestCase("<Keyboard>/anyKey")]
    public void SavedProfileRejectsNonButtonNamesWithoutReplacingLiveControls(string path)
    {
        CreateBuildingTools();
        var settings = _input.GetSettings();
        settings.BindingOverrides = new[] { Override("Player/Move", "<Keyboard>/d", "<Mouse>/rightButton") };
        Assert.IsTrue(WorldInputSettingsPreferences.TryApplySavedSettings(_input, settings, out string error), error);
        var point = _camera.pixelRect.center;
        CreateEditableStorage(point);
        uint revision = _input.SettingsRevision;
        var invalid = _input.GetSettings();
        invalid.Camera.MoveSpeed = 20f;
        invalid.BindingOverrides[0].OverridePath = path;
        Assert.IsFalse(WorldInputSettingsPreferences.TryApplySavedSettings(_input, invalid, out error));
        Assert.IsNotEmpty(error);
        Assert.AreEqual(revision, _input.SettingsRevision);
        Assert.AreEqual(settings.Camera.MoveSpeed, _input.GetSettings().Camera.MoveSpeed);
        Assert.AreEqual("<Mouse>/rightButton", Binding("Player/Move", "<Keyboard>/d").EffectivePath);

        float before = _camera.transform.position.x;
        QueueRight(point, true);
        StepPointerEvents();
        Assert.AreEqual(WorldPointerButtonStateEnum.None, _input.CurrentFrame.Secondary);
        StepPointerEvents(0.25f);
        Assert.AreEqual(before + settings.Camera.MoveSpeed * 0.25f, _camera.transform.position.x, 0.001f);
        QueueRight(point, false);
        StepPointerEvents();
        using var requests = _world.EntityManager.CreateEntityQuery(typeof(DroneTaskRequest));
        Assert.IsTrue(requests.IsEmpty);
    }

    [UnityTest]
    public IEnumerator ToolbarShowsOnlyAvailableFixedClicksAfterRebindingAndReset()
    {
        var tools = CreateBuildingTools();
        var root = CreateInputToolbar(out var toolbar);
        yield return null;
        try
        {
            var mode = root.Q<Label>("construction-mode");
            Assert.IsNotNull(mode);
            var defaults = _input.GetSettings();
            foreach (string button in new[] { "rightButton", "leftButton", "press", "middleButton", null })
            {
                var settings = _input.GetSettings();
                if (button != null)
                {
                    settings.BindingOverrides = new[] { Override("Construction/Rotate", "<Keyboard>/r", "<Mouse>/" + button) };
                }
                Assert.IsTrue(_input.TryApplySettings(button == null ? defaults : settings, out string error), error);
                StepMouse(_camera.pixelRect.center, false);
                bool primary = button != "leftButton" && button != "press";
                bool secondary = button != "rightButton";
                Assert.AreEqual(secondary, mode.text.Contains("우클릭 드래그 철거"), mode.text);
                Assert.AreEqual(secondary, mode.text.Contains("우클릭 설정 복사"), mode.text);
                Assert.AreEqual(primary, mode.text.Contains("좌클릭 붙여넣기"), mode.text);
                tools.SelectBuilding(TestBuildingIds.Belt);
                Assert.AreEqual(primary, mode.text.Contains("좌클릭 배치"), mode.text);
                Assert.AreEqual(primary, mode.text.Contains("드래그 직선"), mode.text);
                Assert.AreEqual(secondary, mode.text.Contains("우클릭 해제"), mode.text);
                if (!primary) StringAssert.Contains("좌클릭 회전", mode.text);
                if (!secondary) StringAssert.Contains("우클릭 회전", mode.text);
                tools.BeginDemolitionRange();
                Assert.AreEqual(primary, mode.text.Contains("좌클릭 드래그"), mode.text);
                tools.CancelTool();
            }
        }
        finally
        {
            Invoke(toolbar, "OnDisable");
        }
    }

    [UnityTest]
    public IEnumerator SelectionAndResourceHudKeepLastIndependentPressBeforePaste()
    {
        var tools = CreateBuildingTools();
        var point = _camera.pixelRect.center + Vector2.up * (_camera.pixelRect.height * 0.2f);
        var offset = Vector2.right * (_camera.pixelRect.height * 0.2f);
        var first = CreateEditableStorage(point - offset);
        var second = CreateEditableStorage(point);
        var target = CreateEditableStorage(point + offset);
        var selection = _cameraObject.AddComponent<WorldSelectionController>();
        CreateInputToolbar(out var toolbar);
        var router = ConnectInteraction();
        yield return null;
        try
        {
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.LeftShift));
            QueueRight(point - offset, true);
            QueueRight(point - offset, false);
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
            StepPointerEvents();
            Assert.AreEqual("설정을 복사했습니다", tools.Status);
            int changes = 0;
            selection.Changed += () => changes++;
            QueueMouse(point - offset, true);
            QueueMouse(point - offset, false);
            QueueMouse(point, true);
            QueueMouse(point, false);
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.LeftShift));
            QueueMouse(point + offset, true);
            QueueMouse(point + offset, false);
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
            StepPointerEvents();
            using var requests = _world.EntityManager.CreateEntityQuery(typeof(ChangeStorageFilterRequest));
            Assert.AreEqual(target, requests.GetSingleton<ChangeStorageFilterRequest>().Target);
            Assert.AreEqual(1, changes);
            Assert.AreEqual(second, selection.Selected);
            var resource = typeof(BuildingToolbarView).GetField("_selectedResource", BindingFlags.Instance | BindingFlags.NonPublic);
            toolbar.Refresh();
            Assert.AreEqual(_world.EntityManager.GetComponentData<GridPosition>(second).Value, resource.GetValue(toolbar));

            // 빈 범위의 해제로 도구가 종료돼도 범위 시작 누름을 정보 선택으로 다시 쓰지 않는다.
            tools.BeginCopyRange();
            QueueMouse(point + Vector2.up * offset.x, true);
            QueueMouse(point + Vector2.up * offset.x, false);
            StepPointerEvents();
            Assert.AreEqual(BuildingToolModeEnum.None, tools.Mode);
            Assert.AreEqual(1, changes);
            Assert.AreEqual(second, selection.Selected);
            Assert.AreEqual(_world.EntityManager.GetComponentData<GridPosition>(second).Value, resource.GetValue(toolbar));

            QueueMouse(point - offset, true);
            QueueMouse(point - offset, false);
            StepPointerEvents();
            Assert.AreEqual(first, selection.Selected);
            Assert.AreEqual(2, changes);
            Assert.AreEqual(_world.EntityManager.GetComponentData<GridPosition>(first).Value, resource.GetValue(toolbar));
        }
        finally
        {
            Invoke(router, "OnDisable");
            Invoke(toolbar, "OnDisable");
        }
    }

    [Test]
    public void FailedCopySuppressesOnlyPastesInTheSameInputUpdate()
    {
        var tools = CreateBuildingTools();
        var a = _camera.pixelRect.center;
        var offset = new Vector2(_camera.pixelRect.height * .3f, 0);
        CreateEditableStorage(a);
        var target = CreateEditableStorage(a + offset);
        InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.LeftShift));
        QueueRight(a, true);
        QueueRight(a, false);
        StepPointerEvents();
        Assert.AreEqual("설정을 복사했습니다", tools.Status);

        QueueRight(a - offset, true);
        QueueRight(a - offset, false);
        QueueMouse(a + offset, true);
        QueueMouse(a + offset, false);
        StepPointerEvents();
        using var requests = _world.EntityManager.CreateEntityQuery(typeof(ChangeStorageFilterRequest));
        Assert.IsTrue(requests.IsEmpty);
        Assert.AreEqual("복사할 설정이 없습니다", tools.Status);

        QueueMouse(a + offset, true);
        QueueMouse(a + offset, false);
        StepPointerEvents();
        Assert.AreEqual(target, requests.GetSingleton<ChangeStorageFilterRequest>().Target);
    }

    [UnityTest]
    public IEnumerator OverlappingButtonAndUiCancellationDoNotReplaceIndependentSelection()
    {
        var document = CreateConstructionBlockingUi(out var blocker);
        yield return null;
        PrepareRuntimeUiForInput(document.rootVisualElement);
        var tools = CreateBuildingTools();
        var a = new Vector2(Screen.width * 0.4f, Screen.height * 0.25f);
        var b = new Vector2(Screen.width * 0.75f, Screen.height * 0.25f);
        var ui = new Vector2(50, Screen.height - 50);
        Assert.IsTrue(blocker.ReadState(ui).BlocksPointer);
        var first = CreateEditableStorage(a);
        var second = CreateEditableStorage(b);
        var selection = _cameraObject.AddComponent<WorldSelectionController>();
        var router = ConnectInteraction();
        var both = new MouseState { position = b }
            .WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Right)
            .WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Left);
        try
        {
            QueueMouse(a, true);
            QueueMouse(a, false);
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.LeftShift));
            QueueRight(b, true);
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
            InputSystem.QueueStateEvent(_mouse, both);
            QueueRight(b, true);
            QueueRight(b, false);
            StepPointerEvents();
            Assert.AreEqual("설정을 복사했습니다", tools.Status);
            Assert.AreEqual(first, selection.Selected);

            // 같은 갱신에서 좌버튼을 먼저 눌러도 두 버튼의 구간이 겹치면 선택하지 않는다.
            QueueMouse(b, true);
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.LeftShift));
            InputSystem.QueueStateEvent(_mouse, both);
            QueueMouse(b, false);
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
            StepPointerEvents();
            Assert.AreEqual(first, selection.Selected);

            QueueRight(b, true);
            StepPointerEvents();
            Assert.IsTrue(tools.HasSelectionRectangle);
            InputSystem.QueueStateEvent(_mouse, both);
            QueueRight(b, true);
            QueueRight(ui, false);
            StepPointerEvents();
            Assert.AreEqual(WorldPointerButtonStateEnum.Cancelled, _input.CurrentFrame.Secondary);
            Assert.AreEqual(first, selection.Selected);
            using var requests = _world.EntityManager.CreateEntityQuery(typeof(DroneTaskRequest));
            Assert.IsTrue(requests.IsEmpty);

            QueueMouse(ui, true);
            QueueMouse(b, false);
            StepPointerEvents();
            Assert.AreEqual(first, selection.Selected);
            QueueMouse(b, true);
            QueueMouse(b, false);
            QueueMouse(ui, false);
            StepPointerEvents();
            Assert.IsFalse(_input.CurrentFrame.HasWorldPosition);
            Assert.AreEqual(second, selection.Selected);
        }
        finally
        {
            Invoke(router, "OnDisable");
        }
    }

    private VisualElement CreateInputToolbar(out BuildingToolbarView toolbar)
    {
        toolbar = _cameraObject.AddComponent<BuildingToolbarView>();
        var settings = AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/UI Toolkit/V2HudPanelSettings.asset");
        Assert.IsNotNull(settings);
        var serialized = new SerializedObject(toolbar);
        serialized.FindProperty("_panelSettings").objectReferenceValue = settings;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        var root = typeof(BuildingToolbarView).GetField("_rootObject", BindingFlags.Instance | BindingFlags.NonPublic);
        if (root.GetValue(toolbar) == null) Invoke(toolbar, "OnEnable");
        return ((GameObject)root.GetValue(toolbar)).GetComponent<UIDocument>().rootVisualElement;
    }

    private WorldInteractionController ConnectInteraction()
    {
        var router = _cameraObject.AddComponent<WorldInteractionController>();
        if (typeof(WorldInteractionController).GetField("_input", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(router) == null)
        {
            Invoke(router, "OnEnable");
        }
        return router;
    }

    private void QueueRight(Vector2 point, bool pressed)
    {
        var state = new MouseState { position = point };
        if (pressed) state = state.WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Right);
        InputSystem.QueueStateEvent(_mouse, state);
    }

    private void StepPointerEvents(float seconds = 0f)
    {
        InputSystem.Update();
        Invoke(_input, "ProcessFrame", seconds);
    }

    private Entity CreateEditableStorage(Vector2 point)
    {
        StepMouse(point, false);
        var manager = _world.EntityManager;
        Entity storage = manager.CreateEntity(typeof(BuildingIdentity), typeof(BuildingFootprint), typeof(GridPosition),
            typeof(Direction), typeof(StorageFilter), typeof(EditableStorageFilter));
        TestEntityFactory.SetBuildingIdentity(manager, storage, TestBuildingIds.Storage);
        manager.SetComponentData(storage, new BuildingFootprint(1, 1));
        manager.SetComponentData(storage, new GridPosition(_input.CurrentFrame.GridCell));
        manager.SetComponentData(storage, new Direction(DirectionEnum.Up));
        manager.SetComponentData(storage, new StorageFilter(StorageFilterMode.AllowAll));
        return storage;
    }

    private WorldConstructionController CreateBuildingTools()
    {
        _world.GetOrCreateSystemManaged<ItemConfigInitSystem>().Update();
        _world.GetOrCreateSystemManaged<FluidConfigInitializationSystem>().Update();
        _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
        _world.GetOrCreateSystem<BuildingSpatialSyncSystem>();
        _world.GetOrCreateSystem<ResourceSpatialSyncSystem>();
        _world.GetOrCreateSystem<ItemSpatialSyncSystem>();
        var tools = _cameraObject.AddComponent<WorldConstructionController>();
        if (typeof(WorldConstructionController).GetField("_input", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tools) == null)
        {
            Invoke(tools, "OnEnable");
        }
        return tools;
    }

    private static DirectionEnum SelectedDirection(WorldConstructionController tools)
    {
        var selected = (PlacementRequestCandidateElement)typeof(WorldConstructionController)
            .GetField("_selected", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tools);
        return selected.Direction;
    }

    private void QueueConstructionMouse(Vector2 position, bool middlePressed)
    {
        var state = new MouseState { position = position };
        if (middlePressed)
        {
            state = state.WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Middle);
        }
        InputSystem.QueueStateEvent(_mouse, state);
    }

    private void StepMouse(Vector2 position, bool pressed, float scroll = 0)
    {
        QueueMouse(position, pressed, scroll);
        InputSystem.Update();
        Invoke(_input, "LateUpdate");
    }

    private void QueueMouse(Vector2 position, bool pressed, float scroll = 0)
    {
        var state = new MouseState { position = position, scroll = new Vector2(0, scroll) };
        if (pressed)
        {
            state = state.WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Left);
        }
        InputSystem.QueueStateEvent(_mouse, state);
    }

    private static void ConfigureUiRoot(VisualElement root)
    {
        root.Clear();
        root.styleSheets.Clear();
        root.styleSheets.Add(AssetDatabase.LoadAssetAtPath<StyleSheet>(
            "Assets/Editor/Tests/Fixtures/WorldInputTest.uss"));
        var panel = new VisualElement();
        panel.AddToClassList("input-test-panel");
        panel.AddToClassList(WorldInputUiBlocker.BlockingUiClass);
        root.Add(panel);
    }

    private static void PrepareRuntimeUiForInput(VisualElement root)
    {
        Assert.IsNotNull(root.panel, "Runtime UI panel must be attached before preparing input.");

        // worldClip은 렌더 데이터에서 읽으므로 EditMode에서도 이 패널의 Repaint 준비를 실행한다.
        // Unity 6.6에서 protected로 바뀐 동일 메서드를 이전 버전의 public 메서드와 함께 조회한다.
        MethodInfo prepareRepaint = root.panel.GetType().GetMethod("UpdateForRepaint",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.IsNotNull(prepareRepaint, "This Unity version must expose the panel repaint preparation method.");
        prepareRepaint.Invoke(root.panel, null);

        var pickedElements = new List<VisualElement>();
        Vector2 uiPoint = new Vector2(50, 50);
        root.panel.PickAll(uiPoint, pickedElements);
        VisualElement blockingElement = root.Q<VisualElement>(className: WorldInputUiBlocker.BlockingUiClass);
        Assert.IsNotNull(blockingElement);
        Assert.AreEqual(200f, blockingElement.worldBound.width, 0.001f);
        Assert.AreEqual(100f, blockingElement.worldBound.height, 0.001f);
        Assert.That(pickedElements, Does.Contain(blockingElement), "The fixture UI point must hit its blocking region.");

        PropertyInfo worldClip = typeof(VisualElement).GetProperty("worldClip",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(worldClip);
        Rect clip = (Rect)worldClip.GetValue(blockingElement);
        Assert.IsTrue(math.all(math.isfinite(new float4(clip.x, clip.y, clip.width, clip.height))),
            "Runtime UI clipping must be produced before checking input.");
        Assert.IsTrue(clip.Contains(uiPoint), "The fixture UI point must be inside the produced clip.");
    }

    private static void Invoke(object target, string method, params object[] arguments)
    {
        target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Invoke(target, arguments);
    }

    public class WorldInputTestWindow : EditorWindow
    {
    }
}
