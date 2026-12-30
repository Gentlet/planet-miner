using System.Reflection;
using NUnit.Framework;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public sealed class S11Pointer
{
    [TestCase("leftFirst")]
    [TestCase("rightFirst")]
    [TestCase("together")]
    [TestCase("separate")]
    [TestCase("copyMiss")]
    [TestCase("copyRecovered")]
    public void IndependentSelectionAndCopyFailure(string order)
    {
        var fixture = new WorldInputPipelineTests();
        fixture.SetUp();
        try
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            object Call(string name, params object[] args) =>
                typeof(WorldInputPipelineTests).GetMethod(name, hidden).Invoke(fixture, args);
            T Get<T>(string name) => (T)typeof(WorldInputPipelineTests).GetField(name, hidden).GetValue(fixture);
            var tools = (WorldConstructionController)Call("CreateBuildingTools");
            var camera = Get<Camera>("_camera");
            var keys = Get<Keyboard>("_keyboard");
            var mouse = Get<Mouse>("_mouse");
            var a = camera.pixelRect.center;
            var offset = new Vector2(camera.pixelRect.height * .3f, 0);
            var b = a + offset;
            var empty = a - offset;
            Entity first = (Entity)Call("CreateEditableStorage", a);
            Entity second = (Entity)Call("CreateEditableStorage", b);
            var selection = camera.gameObject.AddComponent<WorldSelectionController>();
            Call("ConnectInteraction");
            var em = World.DefaultGameObjectInjectionWorld.EntityManager;
            void Button(Vector2 p, bool left, bool right)
            {
                MouseState state = new MouseState { position = p };
                if (left) state = state.WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Left);
                if (right) state = state.WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Right);
                InputSystem.QueueStateEvent(mouse, state);
            }
            void Flush() => Call("StepPointerEvents", 0f);
            void Copy(Vector2 p)
            {
                Button(p, false, true);
                Button(p, false, false);
            }

            Button(a, true, false);
            Button(a, false, false);
            Flush();
            Assert.AreEqual(first, selection.Selected);
            if (order == "copyMiss" || order == "copyRecovered")
            {
                InputSystem.QueueStateEvent(keys, new KeyboardState(Key.LeftShift));
                Copy(a);
                Flush();
                Assert.AreEqual("설정을 복사했습니다", tools.Status);
                Copy(empty);
                if (order == "copyRecovered") Copy(a);
                Button(b, true, false);
                Button(b, false, false);
                Flush();
                using var settings = em.CreateEntityQuery(typeof(ChangeStorageFilterRequest));
                TestContext.WriteLine($"order={order}, requests={settings.CalculateEntityCount()}, status={tools.Status}");
                Assert.AreEqual(order == "copyMiss" ? 0 : 1, settings.CalculateEntityCount());
                if (order == "copyMiss")
                {
                    Button(b, true, false);
                    Button(b, false, false);
                    Flush();
                }
                Assert.AreEqual(second, settings.GetSingleton<ChangeStorageFilterRequest>().Target);
                return;
            }
            if (order == "leftFirst" || order == "separate") Button(b, true, false);
            if (order == "rightFirst") Button(b, false, true);
            if (order == "separate")
            {
                Button(b, false, false);
                Button(b, false, true);
            }
            else Button(b, true, true);
            Button(b, false, false);
            Flush();
            var frame = Get<WorldInputController>("_input").CurrentFrame;
            using var demolish = em.CreateEntityQuery(typeof(DroneTaskRequest));
            TestContext.WriteLine($"order={order}, steps={frame.PointerSteps?.Length}, chosen={selection.Selected}, first={first}, demolition={demolish.CalculateEntityCount()}");
            Assert.AreEqual(order == "separate" ? second : first, selection.Selected);
        }
        finally
        {
            fixture.TearDown();
        }
    }
}
