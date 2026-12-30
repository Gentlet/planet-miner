using System.Collections;
using System.Reflection;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class SessionACProfileWorld
{
    [UnityTest] public IEnumerator DefaultClick() => Apply(null);
    [UnityTest] public IEnumerator StandardButton() => Apply("<Mouse>/rightButton");
    [UnityTest] public IEnumerator QualifiedButton() => Apply("<Mouse>/<Button>rightButton");
    [UnityTest] public IEnumerator ButtonLayout() => Apply("<Mouse>/<Button>");

    private static IEnumerator Apply(string path)
    {
        using var world = CreateWorld("Input to demolition");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var em = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(em).MainFacility;
        var start = em.GetComponentData<GridPosition>(main).Value + new int2(5, 2);
        for (int i = 0; i < 3; i++)
            SpawnBuilding(em, TestBuildingIds.Belt, start + new int2(i, 0), DirectionEnum.Up);
        Tick(world);
        Entity[] belts = new Entity[3];
        for (int i = 0; i < belts.Length; i++)
        {
            belts[i] = At<BeltComponent>(em, start + new int2(i, 0));
            CreateWorker(world, new float3(start.x + i + .5f, start.y + .5f, 0));
        }
        var fixture = new WorldInputPipelineTests();
        fixture.SetUp();
        WorldConstructionController tools = null;
        int count;
        try
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            object Call(string name, params object[] args) =>
                typeof(WorldInputPipelineTests).GetMethod(name, hidden).Invoke(fixture, args);
            void Step(float time = 0) => Call("StepPointerEvents", time);
            World.DefaultGameObjectInjectionWorld = world;
            var camera = (Camera)typeof(WorldInputPipelineTests).GetField("_camera", hidden).GetValue(fixture);
            camera.transform.position = new Vector3(start.x, start.y, -10);
            var input = camera.GetComponent<WorldInputController>();
            tools = camera.gameObject.AddComponent<WorldConstructionController>();
            if (typeof(WorldConstructionController).GetField("_input", hidden).GetValue(tools) == null)
                typeof(WorldConstructionController).GetMethod("OnEnable", hidden).Invoke(tools, null);
            if (path != null)
            {
                var settings = input.GetSettings();
                settings.BindingOverrides = new[] { (WorldInputBindingOverride)Call("Override", "Player/Move", "<Keyboard>/d", path) };
                bool accepted = WorldInputSettingsPreferences.TryApplySavedSettings(input, settings, out string error);
                TestContext.WriteLine($"Move binding {path} accepted={accepted}, error={error}");
                if (!accepted)
                {
                    Assert.AreNotEqual("<Mouse>/rightButton", path);
                    yield break;
                }
            }
            var point = camera.pixelRect.center;
            Call("StepMouse", point, false, 0f);
            Step();
            Assert.IsTrue(input.CurrentFrame.HasWorldPosition);
            Assert.AreEqual(start, input.CurrentFrame.GridCell);
            Call("QueueRight", point, true);
            Step();
            var fixedButton = input.CurrentFrame.Secondary;
            Step(.25f);
            float travel = camera.transform.position.x - start.x;
            Call("QueueRight", point, false);
            Step();
            using var requests = em.CreateEntityQuery(typeof(DroneTaskRequest), typeof(WorldUiRequestOwner));
            count = requests.CalculateEntityCount();
            TestContext.WriteLine($"Start={start}, end={input.CurrentFrame.GridCell}, travel={travel}, fixed={fixedButton}, requests={count}");
            Assert.AreEqual(path == null ? 0 : 2, travel, .001f);
        }
        finally
        {
            if (tools != null)
                typeof(WorldConstructionController).GetMethod("OnDisable", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(tools, null);
            fixture.TearDown();
        }

        int marked = 0;
        for (int i = 0; i < 180; i++)
        {
            Tick(world, .2f);
            if (i == 0)
                foreach (var belt in belts)
                    if (em.HasComponent<PendingBuildingDemolition>(belt)) marked++;
        }
        AssertWorldIsValid(world);
        int removed = 0;
        foreach (var belt in belts) if (!em.Exists(belt)) removed++;
        string result = $"Submitted={count}, first tick marked={marked}, after 180 ticks removed={removed} of 3";
        TestContext.WriteLine(result);
        Assert.AreEqual(path == null ? 1 : 0, removed, result);
        Assert.AreEqual(path == null ? 1 : 0, count, result);
    }
}
