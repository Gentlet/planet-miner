using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class SessionAFlowTests : EcsWorldTestFixture
{
    [UnityTest]
    public IEnumerator MovingBeltContentsKeepTheSameRemovalRisk()
    {
        using var world = CreateWorld("Belt range confirmation");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        int2 a = new(50, 50), b = new(51, 50);
        SpawnBuilding(manager, TestBuildingIds.Belt, a, DirectionEnum.Right);
        SpawnBuilding(manager, TestBuildingIds.Belt, b, DirectionEnum.Right);
        Tick(world);
        SpawnBeltItem(manager, a, 0.10f, DirectionEnum.Right);
        SpawnBeltItem(manager, a, 0.95f, DirectionEnum.Right);
        SpawnBeltItem(manager, b, 0.5f, DirectionEnum.Right);
        world.GetExistingSystemManaged<SynchronizationGroup>().Update();
        manager.CompleteAllTrackedJobs();
        var previous = World.DefaultGameObjectInjectionWorld;
        UnityEngine.GameObject camera = null;
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            const BindingFlags methods = BindingFlags.Static | BindingFlags.NonPublic;
            var arguments = new object[] { null };
            camera = (UnityEngine.GameObject)typeof(ConstructionToolTests).GetMethod("CreateController", methods)
                .Invoke(null, arguments);
            var tools = (WorldConstructionController)arguments[0];
            void Frame(int2 cell, WorldPointerButtonStateEnum primary)
            {
                typeof(ConstructionToolTests).GetMethod("Frame", methods).Invoke(null, new object[]
                {
                    tools, cell, primary, default(WorldPointerButtonStateEnum), default(WorldConstructionInput)
                });
            }
            tools.BeginDemolitionRange();
            Frame(a, WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Held);
            Frame(b, WorldPointerButtonStateEnum.Held);
            Frame(b, WorldPointerButtonStateEnum.Released);
            Assert.IsTrue(tools.HasRangeConfirmation);
            var before = new List<BuildingToolRangeTarget>();
            BuildingToolWorld.ReadRangeTargets(manager, a, b, before);
            Tick(world, 0.05f);
            var after = new List<BuildingToolRangeTarget>();
            BuildingToolWorld.ReadRangeTargets(manager, a, b, after);
            foreach (var targets in new[] { before, after })
            {
                Assert.AreEqual(2, targets.FindAll(t => t.Kind == BuildingToolRangeRequestKind.Demolition && t.HasStock).Count);
                Assert.AreEqual(3, targets.FindAll(t => t.Kind == BuildingToolRangeRequestKind.Excluded).Count);
            }
            Assert.AreEqual(2, before.FindAll(t => t.Kind == BuildingToolRangeRequestKind.Excluded && t.Position.Equals(a)).Count);
            Assert.AreEqual(1, after.FindAll(t => t.Kind == BuildingToolRangeRequestKind.Excluded && t.Position.Equals(a)).Count);
            tools.ConfirmRange();
            bool repeated = tools.HasRangeConfirmation;
            using var requests = manager.CreateEntityQuery(typeof(DroneTaskRequest), typeof(WorldUiRequestOwner));
            int first = requests.CalculateEntityCount();
            if (repeated)
            {
                tools.ConfirmRange();
            }
            Assert.AreEqual(2, requests.CalculateEntityCount());
            Assert.AreEqual(2, first, "Same removal targets and stock flags, but cell crossing required a second confirmation");
        }
        finally
        {
            if (camera != null)
            {
                var tools = camera.GetComponent<WorldConstructionController>();
                typeof(WorldConstructionController).GetMethod("OnDisable", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(tools, null);
                UnityEngine.Object.DestroyImmediate(camera);
            }
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    [UnityTest, Timeout(1800000)]
    public IEnumerator TransportTrace()
    {
        var rig = CreateFullGameSimulation();
        rig.SeedTransport(100, 2000, sustainedLoad: true);
        int payload = rig.StoredQuantity(rig.Source, ItemIndex.Iron);
        Entity target = rig.Destination;
        Entity Submit() => DroneTaskRequestUtility.SubmitCreate(_entityManager, DroneLogisticsTaskKindEnum.StorageImport,
            target, ItemIndex.Iron, payload);
        Entity request = Submit();
        bool arrived = false;
        int waves = 0;
        string file = Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), "transport.csv");
        using var trace = new StreamWriter(file);
        trace.WriteLine("tick,ecsMs,updateIntervalMs,workers,totalIron,sourceIron,destinationIron,completedWaves,managedBytes");
        long previous = 0;
        for (int i = 0; i < 2000; i++)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double interval = previous == 0 ? 0 : (now - previous) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            previous = now;
            rig.Tick();
            if (request != Entity.Null &&
                RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, request, out var result))
            {
                Assert.AreEqual(DroneTaskRequestStatusEnum.Created, result.Status);
                request = Entity.Null;
            }
            int iron = rig.ItemCount(ItemIndex.Iron);
            Assert.AreEqual(payload, iron);
            if (!arrived && rig.StoredQuantity(target, ItemIndex.Iron) == payload)
            {
                arrived = true;
                waves++;
            }
            if (i < 1000 && arrived && request == Entity.Null)
            {
                target = target == rig.Destination ? rig.Source : rig.Destination;
                request = Submit();
                arrived = false;
            }
            trace.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4},{5},{6},{7},{8}",
                i, rig.LastTickMilliseconds, interval, rig.ActiveDroneCount(), iron,
                rig.StoredQuantity(rig.Source, ItemIndex.Iron), rig.StoredQuantity(rig.Destination, ItemIndex.Iron),
                waves, GC.GetTotalMemory(false)));
            yield return null;
        }
        Assert.IsTrue(arrived);
        Assert.Greater(waves, 1);
        Assert.AreEqual(Entity.Null, request);
        rig.AssertSettled();
    }
}
