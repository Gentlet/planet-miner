using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class SessionACRange
{
    [UnityTest] public IEnumerator SameTargets() => Confirm("same");
    [UnityTest] public IEnumerator ReplacedAtSameCell() => Confirm("replacement");
    [UnityTest] public IEnumerator NewlyExcluded() => Confirm("protect");
    [UnityTest] public IEnumerator NewlyEligible() => Confirm("unprotect");
    [UnityTest] public IEnumerator FluidAdded() => Confirm("added");
    [UnityTest] public IEnumerator FluidDrained() => Confirm("drained");

    private static IEnumerator Confirm(string change)
    {
        using var source = CreateWorld("Range confirmation");
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var em = source.EntityManager;
        var a = new int2(50, 50);
        var b = a + new int2(1, 0);
        var end = b + new int2(2, 0);
        SpawnBuilding(em, 11000012, a, DirectionEnum.Up);
        SpawnBuilding(em, 11000012, b, DirectionEnum.Up);
        SpawnBuilding(em, TestBuildingIds.Belt, end, DirectionEnum.Up);
        Tick(source);
        var first = At<FluidBuilding>(em, a);
        var second = At<FluidBuilding>(em, b);
        var last = At<BeltComponent>(em, end);
        var network = ReadFluidNetwork(em, first);
        Assert.AreSame(network, ReadFluidNetwork(em, second));
        if (change == "drained")
        {
            network.FluidId = 16000001;
            network.Amount = 1.25;
        }
        if (change == "unprotect") em.AddComponent<IndestructibleBuilding>(last);

        const BindingFlags hidden = BindingFlags.Static | BindingFlags.NonPublic;
        var fixture = typeof(ConstructionToolTests);
        var previous = World.DefaultGameObjectInjectionWorld;
        UnityEngine.GameObject host = null;
        WorldConstructionController tools = null;
        try
        {
            World.DefaultGameObjectInjectionWorld = source;
            object[] args = { null };
            host = (UnityEngine.GameObject)fixture.GetMethod("CreateController", hidden).Invoke(null, args);
            tools = (WorldConstructionController)args[0];
            void Frame(int2 at, WorldPointerButtonStateEnum primary) =>
                fixture.GetMethod("Frame", hidden).Invoke(null, new object[] { tools, at, primary,
                    default(WorldPointerButtonStateEnum), default(WorldConstructionInput) });
            tools.BeginDemolitionRange();
            Frame(a, WorldPointerButtonStateEnum.Pressed | WorldPointerButtonStateEnum.Held);
            Frame(end, WorldPointerButtonStateEnum.Released);
            Assert.IsTrue(tools.HasRangeConfirmation);
            Assert.AreEqual(3, tools.RangeTargets.Count);
            using var requests = em.CreateEntityQuery(typeof(DroneTaskRequest), typeof(WorldUiRequestOwner));
            Assert.AreEqual(0, requests.CalculateEntityCount());
            var expected = new HashSet<Entity> { first, second, last };
            switch (change)
            {
                case "replacement":
                    // 확인 대기 중 같은 칸의 다른 Entity로 교체된 읽기 경계만 만든다.
                    expected.Remove(last);
                    var replacement = em.Instantiate(last);
                    Assert.AreNotEqual(last, replacement);
                    expected.Add(replacement);
                    em.DestroyEntity(last);
                    break;
                case "protect":
                    em.AddComponent<IndestructibleBuilding>(last);
                    expected.Remove(last);
                    break;
                case "unprotect":
                    em.RemoveComponent<IndestructibleBuilding>(last);
                    break;
                case "added":
                    network.FluidId = 16000001;
                    network.Amount = 1.25;
                    break;
                case "drained":
                    network.Amount = 0;
                    network.FluidId = 0;
                    break;
            }
            tools.ConfirmRange();
            TestContext.WriteLine($"After first confirm: {change}, confirm={tools.HasRangeConfirmation}, requests={requests.CalculateEntityCount()}");
            Assert.AreEqual(change != "same", tools.HasRangeConfirmation);
            if (change != "same")
            {
                Assert.AreEqual(0, requests.CalculateEntityCount());
                tools.ConfirmRange();
            }
            Assert.IsFalse(tools.HasRangeConfirmation);
            using var rows = requests.ToComponentDataArray<DroneTaskRequest>(Allocator.Temp);
            Assert.AreEqual(expected.Count, rows.Length);
            foreach (var row in rows) Assert.IsTrue(expected.Remove(row.Target));
            Assert.IsEmpty(expected);
        }
        finally
        {
            if (tools != null)
                typeof(WorldConstructionController).GetMethod("OnDisable", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(tools, null);
            if (host != null) UnityEngine.Object.DestroyImmediate(host);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }
}
