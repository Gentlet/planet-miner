using System.Reflection;
using NUnit.Framework;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public sealed class SessionACGesture
{
    [TestCase(true, true)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(false, false)]
    public void SelectAndPaste(bool sameUpdate, bool selectFirst)
    {
        var fixture = new WorldInputPipelineTests();
        fixture.SetUp();
        try
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            object Call(string name, params object[] args) =>
                typeof(WorldInputPipelineTests).GetMethod(name, hidden).Invoke(fixture, args);
            T Get<T>(string name) =>
                (T)typeof(WorldInputPipelineTests).GetField(name, hidden).GetValue(fixture);
            var tools = (WorldConstructionController)Call("CreateBuildingTools");
            var camera = Get<Camera>("_camera");
            var keys = Get<Keyboard>("_keyboard");
            var a = camera.pixelRect.center;
            var b = a + new Vector2(camera.pixelRect.height * .3f, 0);
            Entity first = (Entity)Call("CreateEditableStorage", a);
            Entity other = (Entity)Call("CreateEditableStorage", b);
            var select = camera.gameObject.AddComponent<WorldSelectionController>();
            var route = camera.gameObject.AddComponent<WorldInteractionController>();
            if (typeof(WorldInteractionController).GetField("_input", hidden).GetValue(route) == null)
                typeof(WorldInteractionController).GetMethod("OnEnable", hidden).Invoke(route, null);
            var em = World.DefaultGameObjectInjectionWorld.EntityManager;
            void Left(Vector2 at)
            {
                Call("QueueMouse", at, true, 0f);
                Call("QueueMouse", at, false, 0f);
            }
            void Flush() => Call("StepPointerEvents", 0f);
            void Paste()
            {
                InputSystem.QueueStateEvent(keys, new KeyboardState(Key.LeftShift));
                Left(b);
                InputSystem.QueueStateEvent(keys, new KeyboardState());
            }

            InputSystem.QueueStateEvent(keys, new KeyboardState(Key.LeftShift));
            Call("QueueRight", a, true);
            Call("QueueRight", a, false);
            InputSystem.QueueStateEvent(keys, new KeyboardState());
            Flush();
            Assert.AreEqual("설정을 복사했습니다", tools.Status);
            Assert.AreEqual(Entity.Null, select.Selected);
            if (selectFirst) Left(a);
            else Paste();
            if (!sameUpdate) Flush();
            if (selectFirst) Paste();
            else Left(a);
            Flush();
            using var filter = em.CreateEntityQuery(typeof(ChangeStorageFilterRequest));
            Assert.AreEqual(1, filter.CalculateEntityCount());
            Assert.AreEqual(other, filter.GetSingleton<ChangeStorageFilterRequest>().Target);
            using var demolition = em.CreateEntityQuery(typeof(DroneTaskRequest));
            Assert.IsTrue(demolition.IsEmpty);
            var frame = Get<WorldInputController>("_input").CurrentFrame;
            string message = $"Pointer steps={frame.PointerSteps?.Length}, selected={select.Selected}, expected={first}, paste={other}";
            TestContext.WriteLine(message);
            Assert.AreEqual(first, select.Selected, message);
        }
        finally
        {
            fixture.TearDown();
        }
    }
}
