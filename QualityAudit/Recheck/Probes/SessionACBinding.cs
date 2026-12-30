using System.Collections;
using System.Reflection;
using NUnit.Framework;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

public sealed class SessionACBinding
{
    private readonly WorldInputPipelineTests _fixture = new();
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [SetUp] public void SetUp() => _fixture.SetUp();
    [TearDown] public void TearDown() => _fixture.TearDown();

    private object Call(string name, params object[] args) =>
        typeof(WorldInputPipelineTests).GetMethod(name, Hidden).Invoke(_fixture, args);
    private T Get<T>(string name) => (T)typeof(WorldInputPipelineTests).GetField(name, Hidden).GetValue(_fixture);
    private void Step(float time = 0) => Call("StepPointerEvents", time);

    // 설정 파일이나 PlayerPrefs를 읽거나 쓰지 않고 역직렬화 직후와 같은 전달 경로를 사용한다.
    private bool Bind(WorldInputController input, string path)
    {
        var settings = input.GetSettings();
        settings.BindingOverrides = new[] { (WorldInputBindingOverride)Call("Override", "Player/Move", "<Keyboard>/d", path) };
        bool applied = WorldInputSettingsPreferences.TryApplySavedSettings(input, settings, out string message);
        TestContext.WriteLine($"Binding {path}, applied={applied}, message={message}");
        return applied;
    }

    [TestCase("<Mouse>/rightButton")]
    [TestCase("<Mouse>/<Button>rightButton")]
    [TestCase("<Mouse>/<Button>")]
    [TestCase("<Mouse>/position")]
    public void MouseProfile(string path)
    {
        Call("CreateBuildingTools");
        var input = Get<WorldInputController>("_input");
        bool accepted = Bind(input, path);
        if (!accepted)
        {
            Assert.AreNotEqual("<Mouse>/rightButton", path);
            return;
        }
        Assert.AreNotEqual("<Mouse>/position", path);
        var camera = Get<Camera>("_camera");
        var point = camera.pixelRect.center;
        var storage = (Entity)Call("CreateEditableStorage", point);
        var before = camera.transform.position;
        Call("QueueRight", point, true);
        Step();
        var press = input.CurrentFrame.Secondary;
        Step(.25f);
        float travel = camera.transform.position.x - before.x;
        Call("QueueRight", point, false);
        Step();
        using var requests = Get<World>("_world").EntityManager.CreateEntityQuery(typeof(DroneTaskRequest));
        int count = requests.CalculateEntityCount();
        string summary = $"Moved={travel}, fixed={press}, storage={storage}, submitted={count}";
        if (count == 1)
        {
            var row = requests.GetSingleton<DroneTaskRequest>();
            summary += $", operation={row.Operation}, kind={row.Kind}, target={row.Target}";
            Assert.AreEqual(storage, row.Target);
        }
        TestContext.WriteLine(summary);
        Assert.Greater(travel, 0, summary);
        Assert.AreEqual(0, count, summary);
        Assert.AreEqual(WorldPointerButtonStateEnum.None, press, summary);
        Assert.AreNotEqual("<Mouse>/<Button>", path, "Multiple controls are not a single button");
    }

    [UnityTest] public IEnumerator PressOnPanel() => CameraOverUi("panel");
    [UnityTest] public IEnumerator DragOutOfPanel() => CameraOverUi("drag");
    [UnityTest] public IEnumerator PressOnModal() => CameraOverUi("modal");
    [UnityTest] public IEnumerator PressInWorld() => CameraOverUi("world");
    [UnityTest] public IEnumerator KeyboardOnPanel() => CameraOverUi("keyboard");

    private IEnumerator CameraOverUi(string variant)
    {
        object[] args = { null };
        var root = ((UIDocument)Call("CreateConstructionBlockingUi", args)).rootVisualElement;
        var blocker = (WorldInputUiBlocker)args[0];
        if (variant == "modal")
            root.Q<VisualElement>(className: WorldInputUiBlocker.BlockingUiClass).AddToClassList(WorldInputUiBlocker.ModalUiClass);
        yield return null;
        typeof(WorldInputPipelineTests).GetMethod("PrepareRuntimeUiForInput", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, new object[] { root });
        var camera = Get<Camera>("_camera");
        var input = Get<WorldInputController>("_input");
        var ui = new Vector2(50, Screen.height - 50);
        var world = new Vector2(Screen.width * .75f, Screen.height * .25f);
        var state = blocker.ReadState(ui);
        Assert.IsTrue(state.BlocksPointer);
        Assert.AreEqual(variant == "modal", state.BlocksAllInput);
        if (variant != "modal") Assert.IsFalse(blocker.ReadState(world).BlocksPointer);
        var keyboard = Get<Keyboard>("_keyboard");
        if (variant != "keyboard") Assert.IsTrue(Bind(input, "<Mouse>/rightButton"));
        var point = variant == "world" ? world : ui;
        Call("StepMouse", point, false, 0f);
        var before = camera.transform.position;
        if (variant == "keyboard") InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.D));
        else Call("QueueRight", point, true);
        Step();
        if (variant == "drag") Call("QueueRight", world, true);
        Step(.25f);
        float travel = camera.transform.position.x - before.x;
        string summary = $"{variant}, moved={travel}, fixed={input.CurrentFrame.Secondary}, world={input.CurrentFrame.HasWorldPosition}, initial UI={state.BlocksPointer}/{state.BlocksAllInput}";
        TestContext.WriteLine(summary);
        if (variant == "keyboard") InputSystem.QueueStateEvent(keyboard, new KeyboardState());
        else Call("QueueRight", point, false);
        Step();
        if (variant == "world" || variant == "keyboard") Assert.Greater(travel, 0, summary);
        else Assert.AreEqual(0f, travel, .001f, summary);
    }
}
