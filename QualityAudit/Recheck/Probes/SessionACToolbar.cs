using System.Collections;
using System.Reflection;
using NUnit.Framework;
using PlanetMiner.Tests;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

public sealed class SessionACToolbar
{
    [UnityTest] public IEnumerator RightRotates() => Hints("rightButton", false);
    [UnityTest] public IEnumerator LeftRotates() => Hints("leftButton", false);
    [UnityTest] public IEnumerator MiddleKeepsFixed() => Hints("middleButton", false);
    [UnityTest] public IEnumerator DefaultKeepsFixed() => Hints(null, false);
    [UnityTest] public IEnumerator ResetKeepsFixed() => Hints("rightButton", true);

    private static IEnumerator Hints(string button, bool reset)
    {
        var fixture = new WorldInputPipelineTests();
        fixture.SetUp();
        BuildingToolbarView toolbar = null;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        object Call(string name, params object[] args) =>
            typeof(WorldInputPipelineTests).GetMethod(name, hidden).Invoke(fixture, args);
        GameObject Hud() => (GameObject)typeof(BuildingToolbarView).GetField("_rootObject", hidden).GetValue(toolbar);
        void ToggleHud(string method) => typeof(BuildingToolbarView).GetMethod(method, hidden).Invoke(toolbar, null);
        try
        {
            var tools = (WorldConstructionController)Call("CreateBuildingTools");
            var input = tools.GetComponent<WorldInputController>();
            var point = tools.GetComponent<Camera>().pixelRect.center;
            toolbar = tools.gameObject.AddComponent<BuildingToolbarView>();
            var panel = AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/UI Toolkit/V2HudPanelSettings.asset");
            Assert.IsNotNull(panel);
            typeof(BuildingToolbarView).GetField("_panelSettings", hidden).SetValue(toolbar, panel);
            if (Hud() == null) ToggleHud("OnEnable");
            yield return null;
            var label = Hud().GetComponent<UIDocument>().rootVisualElement.Q<Label>("construction-mode");
            Assert.IsNotNull(label);
            if (button != null)
            {
                var settings = input.GetSettings();
                var original = input.GetSettings();
                settings.BindingOverrides = new[] { (WorldInputBindingOverride)Call("Override",
                    "Construction/Rotate", "<Keyboard>/r", "<Mouse>/" + button) };
                Assert.IsTrue(input.TryApplySettings(settings, out string error), error);
                if (reset) Assert.IsTrue(input.TryApplySettings(original, out error), error);
            }
            Call("StepMouse", point, false, 0f);
            Assert.AreEqual(BuildingToolModeEnum.None, tools.Mode);
            string idle = label.text;
            tools.SelectBuilding(TestBuildingIds.Belt);
            Assert.IsTrue(tools.CanRotate);
            string active = label.text;
            TestContext.WriteLine($"Idle={idle}; active={active}");
            bool right = button == "rightButton" && !reset;
            bool left = button == "leftButton" && !reset;
            if (right || left)
            {
                var direction = typeof(WorldInputPipelineTests).GetMethod("SelectedDirection", BindingFlags.Static | BindingFlags.NonPublic);
                object BeforeOrAfter() => direction.Invoke(null, new object[] { tools });
                object original = BeforeOrAfter();
                void Click(bool down)
                {
                    if (right) Call("QueueRight", point, down);
                    else Call("QueueMouse", point, down, 0f);
                    Call("StepPointerEvents", 0f);
                }
                Click(true);
                Assert.AreNotEqual(original, BeforeOrAfter(), "Rotation must really occur");
                var state = right ? input.CurrentFrame.Secondary : input.CurrentFrame.Primary;
                Assert.AreEqual(WorldPointerButtonStateEnum.None, state);
                Click(false);
                Assert.IsTrue(tools.CanRotate);
                Assert.AreEqual(BuildingToolModeEnum.Building, tools.Mode);
                TestContext.WriteLine($"Rotation={original} -> {BeforeOrAfter()}, fixed={state}, tool={tools.Mode}");
                StringAssert.Contains((right ? "우클릭" : "좌클릭") + " 회전", active);
            }
            else
            {
                Call("QueueRight", point, true);
                Call("StepPointerEvents", 0f);
                Call("QueueRight", point, false);
                Call("StepPointerEvents", 0f);
                Assert.AreEqual(BuildingToolModeEnum.None, tools.Mode);
                TestContext.WriteLine("Fixed right click cancelled the tool");
            }
            Assert.AreEqual(!right, active.Contains("우클릭 해제"), active);
            Assert.AreEqual(!left, active.Contains("좌클릭 배치"), active);
            Assert.AreEqual(!right, idle.Contains("우클릭 드래그 철거"), idle);
            Assert.AreEqual(!right, idle.Contains("우클릭 설정 복사"), idle);
            Assert.AreEqual(!left, idle.Contains("좌클릭 붙여넣기"), idle);
        }
        finally
        {
            if (toolbar != null && Hud() != null) ToggleHud("OnDisable");
            fixture.TearDown();
        }
    }
}
