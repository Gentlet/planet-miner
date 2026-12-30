using System;
using System.Collections;
using System.Reflection;
using NUnit.Framework;
using Unity.Entities;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using ButtonState = WorldPointerButtonStateEnum;

public sealed class SelectionButtonTrace
{
    [Test]
    public void LastIndependentPressMatchesForwardIntervals()
    {
        const int length = 8;
        const int left = 1;
        const int right = 2;
        var history = new WorldPointerStep[length];
        var prefixes = new WorldPointerStep[length][];
        for (int i = 0; i < length; i++) prefixes[i] = new WorldPointerStep[i + 1];
        int traces = 0;
        int selected = 0;

        // 실제 입력 이벤트에서 바뀐 버튼만 전달한다. 검증 기준은 왼쪽 누름부터 해제까지 시간순으로 계산한다.
        ButtonState Edge(int changed, int now, int button) =>
            (changed & button) == 0 ? ButtonState.None :
            (now & button) == 0 ? ButtonState.Released : ButtonState.Pressed | ButtonState.Held;
        void Append(int depth, int previous, int active, int completed, ButtonState primary, ButtonState secondary)
        {
            for (int changed = 1; changed <= 3; changed++)
            {
                int now = previous ^ changed;
                bool start = (changed & now & left) != 0;
                var first = Edge(changed, now, left);
                var second = Edge(changed, now, right);
                var allLeft = (primary & ~ButtonState.Held) | first | ((now & left) != 0 ? ButtonState.Held : 0);
                var allRight = (secondary & ~ButtonState.Held) | second | ((now & right) != 0 ? ButtonState.Held : 0);
                for (int modifier = 0; modifier <= (start ? 1 : 0); modifier++)
                {
                    int open = start ? (modifier == 0 ? depth : -1) : active;
                    int last = completed;
                    if (((previous | now) & right) != 0) open = -1;
                    if (first == ButtonState.Released)
                    {
                        if (open >= 0) last = open;
                        open = -1;
                    }
                    history[depth] = new WorldPointerStep(default, default, first, second, modifier == 1);
                    var steps = prefixes[depth];
                    Array.Copy(history, steps, steps.Length);
                    var frame = new WorldInputFrame(0, true, default, default, default, allLeft, allRight, default, steps);
                    int expected = open >= 0 ? open : last;
                    int actual = frame.LastSelectionPressIndex();
                    if (actual != expected)
                        Assert.Fail($"Trace {traces}, depth {depth}, expected {expected}, actual {actual}");
                    if (expected >= 0) selected++;
                    traces++;
                    if (depth + 1 < length) Append(depth + 1, now, open, last, allLeft, allRight);
                }
            }
        }

        // 이전 갱신에 접수한 누름은 이번 갱신의 독립 선택으로 다시 전달되지 않는다.
        for (int initial = 0; initial < 4; initial++)
            Append(0, initial, -1, -1, ButtonState.None, ButtonState.None);
        TestContext.WriteLine($"Selection intervals: traces={traces}, selected={selected}, mismatches=0");
        Assert.AreEqual(257424, traces);
        Assert.AreEqual(39561, selected);
    }

    [UnityTest]
    public IEnumerator UiAfterWorldRelease([Values(false, true)] bool pressAgain)
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var fixture = new WorldInputPipelineTests();
        fixture.SetUp();
        WorldInteractionController interaction = null;
        try
        {
            var type = typeof(WorldInputPipelineTests);
            object Call(string method, params object[] args) => type.GetMethod(method, hidden).Invoke(fixture, args);
            void Queue(Vector2 point, bool down) => Call("QueueMouse", point, down, 0f);
            void Flush() => Call("StepPointerEvents", 0f);
            var setupArgs = new object[] { null };
            var document = (UIDocument)Call("CreateConstructionBlockingUi", setupArgs);
            yield return null;
            type.GetMethod("PrepareRuntimeUiForInput", hidden | BindingFlags.Static)
                .Invoke(null, new object[] { document.rootVisualElement });
            var ui = new Vector2(50, Screen.height - 50);
            Assert.IsTrue(((WorldInputUiBlocker)setupArgs[0]).ReadState(ui).BlocksPointer);
            Call("CreateBuildingTools");
            var camera = (Camera)type.GetField("_camera", hidden).GetValue(fixture);
            var input = (WorldInputController)type.GetField("_input", hidden).GetValue(fixture);
            var a = new Vector2(Screen.width * .4f, Screen.height * .25f);
            var b = new Vector2(Screen.width * .75f, Screen.height * .25f);
            Entity original = (Entity)Call("CreateEditableStorage", a);
            Entity next = (Entity)Call("CreateEditableStorage", b);
            var selection = camera.gameObject.AddComponent<WorldSelectionController>();
            interaction = (WorldInteractionController)Call("ConnectInteraction");
            Queue(a, true);
            Queue(a, false);
            Flush();
            Assert.AreEqual(original, selection.Selected);
            Queue(b, true);
            Queue(b, false);
            if (pressAgain) Queue(ui, true);
            Queue(ui, false);
            Flush();
            var frame = input.CurrentFrame;
            TestContext.WriteLine($"UI press={pressAgain}, delivered={frame.HasPrimaryPress}, selectedNext={selection.Selected == next}");
            Assert.IsFalse(frame.HasWorldPosition);
            Assert.AreEqual(!pressAgain, frame.HasPrimaryPress);
            Assert.AreEqual(pressAgain ? original : next, selection.Selected);
            Queue(b, true);
            Queue(b, false);
            Flush();
            Assert.AreEqual(next, selection.Selected);
        }
        finally
        {
            if (interaction != null) typeof(WorldInteractionController).GetMethod("OnDisable", hidden).Invoke(interaction, null);
            fixture.TearDown();
        }
    }
}
