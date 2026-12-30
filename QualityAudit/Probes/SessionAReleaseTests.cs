using System;
using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;

public sealed class SessionAReleaseTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void ReleasePositionEndsDemolition(bool moveBeforeUpdate)
    {
        var fixture = new WorldInputPipelineTests();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        T Field<T>(string field) => (T)fixture.GetType().GetField(field, flags).GetValue(fixture);
        fixture.SetUp();
        try
        {
            fixture.GetType().GetMethod("CreateBuildingTools", flags).Invoke(fixture, null);
            var camera = Field<Camera>("_camera");
            var mouse = Field<Mouse>("_mouse");
            var input = Field<WorldInputController>("_input");
            var manager = Field<World>("_world").EntityManager;
            var start = camera.pixelRect.center;
            var end = start + Vector2.right * (camera.pixelRect.height * 0.3f);
            Assert.IsTrue(camera.pixelRect.Contains(end));
            void Advance()
            {
                InputSystem.Update();
                input.GetType().GetMethod("ProcessFrame", flags).Invoke(input, new object[] { 0f });
            }
            Entity Building(Vector2 point)
            {
                InputSystem.QueueStateEvent(mouse, new MouseState { position = point });
                Advance();
                var storage = manager.CreateEntity(typeof(BuildingIdentity), typeof(BuildingFootprint), typeof(GridPosition));
                TestEntityFactory.SetBuildingIdentity(manager, storage, TestBuildingIds.Storage);
                manager.SetComponentData(storage, new BuildingFootprint(1, 1));
                manager.SetComponentData(storage, new GridPosition(input.CurrentFrame.GridCell));
                return storage;
            }
            Entity remote = Building(end);
            Entity local = Building(start);
            Assert.AreNotEqual(manager.GetComponentData<GridPosition>(local).Value,
                manager.GetComponentData<GridPosition>(remote).Value);
            InputSystem.QueueStateEvent(mouse, new MouseState { position = start }.WithButton(MouseButton.Right));
            Advance();
            InputSystem.QueueStateEvent(mouse, new MouseState { position = start });
            if (!moveBeforeUpdate) Advance();
            InputSystem.QueueStateEvent(mouse, new MouseState { position = end });
            Advance();
            using var requests = manager.CreateEntityQuery(typeof(DroneTaskRequest));
            using var rows = requests.ToComponentDataArray<DroneTaskRequest>(Unity.Collections.Allocator.Temp);
            bool localRequest = false;
            foreach (var row in rows)
            {
                Assert.AreEqual(DroneLogisticsTaskKindEnum.BuildingDemolition, row.Kind);
                localRequest |= row.Target == local;
            }
            Assert.IsTrue(localRequest);
            Assert.AreEqual(1, rows.Length, "Release at original position included remote building");
        }
        finally
        {
            fixture.TearDown();
        }
    }

    [UnityTest]
    public IEnumerator DisposeCandidatesWhileLoading()
    {
        var guid = new Unity.Entities.Hash128(UnityEditor.AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
        string mods = Path.GetFullPath(Path.Combine("TestResults", "SessionA", Guid.NewGuid().ToString("N"), "Mods"));
        var previous = World.DefaultGameObjectInjectionWorld;
        for (int i = 0; i < 16; i++)
        {
            using (var candidate = new GameLoadWorldPreparation(guid, mods))
            {
                for (int step = 0; step < i % 4 + 1 && !candidate.IsReady; step++)
                {
                    candidate.AdvanceInitialization();
                    Assert.IsFalse(candidate.HasFailed);
                    yield return null;
                }
            }
            Assert.AreSame(previous, World.DefaultGameObjectInjectionWorld);
        }
        for (int i = 0; i < 30; i++)
        {
            yield return null;
        }
    }
}
