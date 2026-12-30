using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class SessionACargoTests
{
    [UnityTest]
    public IEnumerator RestoreThenComplete() => CheckTransport(false);

    [UnityTest]
    public IEnumerator RestoreThenCancel() => CheckTransport(true);

    private static int Cargo(EntityManager manager)
    {
        using var query = manager.CreateEntityQuery(typeof(DroneCargoState));
        using var data = query.ToComponentDataArray<DroneCargoState>(Allocator.Temp);
        int total = 0;
        foreach (var row in data)
        {
            if (row.ItemType == ItemIndex.Iron) total += row.Quantity;
        }
        return total;
    }

    private static int Stored(EntityManager manager, ItemIndex type) =>
        CountCargoTypeInStorage(manager, ReadSingleton<GameBootstrapState>(manager).MainFacility, type);

    private static IEnumerator CheckTransport(bool cancel)
    {
        var root = Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), cancel ? "cancel" : "complete");
        var mods = Directory.CreateDirectory(Path.Combine(root, "Mods")).FullName;
        using var world = CreateWorld("Live delivery");
        yield return WaitForPrefabs(world);
        var manager = world.EntityManager;
        // 기본 시작 드론을 유지하려고 시작 게이트만 해제한다.
        using (var gate = manager.CreateEntityQuery(typeof(GameSessionStartPending)))
        {
            manager.DestroyEntity(gate.GetSingletonEntity());
        }
        world.GetExistingSystemManaged<InitializationSystemGroup>().Update();
        Tick(world);
        int iron = Stored(manager, ItemIndex.Iron);
        int drones = Stored(manager, ItemIndex.Drone);
        Assert.Greater(iron, 0);
        Assert.Greater(drones, 0);
        var cell = new int2(12, 1);
        var request = new PlacementRequestCandidateElement(TestBuildingIds.Belt, new int2(1), cell, DirectionEnum.Right);
        BuildingPlacementRequestUtility.Submit(manager, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing),
            new[] { request });
        Tick(world);
        var site = At<ConstructionSite>(manager, cell);
        for (int i = 0; i < 400 && Cargo(manager) == 0; i++) Tick(world);
        Assert.AreEqual(1, Cargo(manager));
        Assert.AreEqual(iron - 1, Stored(manager, ItemIndex.Iron));
        Assert.AreEqual(0, InventoryTestUtility.Count(manager, site, ItemIndex.Iron));
        AssertWorldIsValid(world);
        var slot = new GameSaveSlot(root);
        var snapshot = GameWorldCapture.Capture(manager);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        yield return VerifyRestoredWorld(world, read.Snapshot, mods, restored =>
        {
            var current = restored.EntityManager;
            Entity target = At<ConstructionSite>(current, cell);
            Assert.AreEqual(1, Cargo(current));
            Assert.AreEqual(iron - 1, Stored(current, ItemIndex.Iron));
            Assert.AreEqual(0, InventoryTestUtility.Count(current, target, ItemIndex.Iron));
            if (cancel)
            {
                var command = current.CreateEntity();
                current.AddComponentData(command, new CancelConstructionRequest(target));
            }
            for (int i = 0; i < 600; i++) Tick(restored);
            int remaining = Stored(current, ItemIndex.Iron);
            using var tasks = current.CreateEntityQuery(typeof(DroneLogisticsTask));
            using var workers = current.CreateEntityQuery(typeof(DroneWorker));
            using var items = current.CreateEntityQuery(typeof(ItemIdentity));
            TestContext.Out.WriteLine($"Cancel {cancel}, iron {iron} -> {remaining}, drones {drones} -> " +
                $"{Stored(current, ItemIndex.Drone)}, tasks {tasks.CalculateEntityCount()}, workers {workers.CalculateEntityCount()}, " +
                $"cargo {Cargo(current)}, loose items {items.CalculateEntityCount()}");
            Assert.IsFalse(current.Exists(target) && current.HasComponent<ConstructionSite>(target));
            Assert.AreEqual(cancel ? iron : iron - 1, remaining);
            Assert.AreEqual(drones, Stored(current, ItemIndex.Drone));
            Assert.AreEqual(0, Cargo(current));
            Assert.IsTrue(tasks.IsEmpty);
            Assert.IsTrue(workers.IsEmpty);
            Assert.IsTrue(items.IsEmpty);
            using var buildings = current.CreateEntityQuery(typeof(BuildingIdentity), typeof(GridPosition));
            using var entities = buildings.ToEntityArray(Allocator.Temp);
            int found = 0;
            foreach (Entity e in entities)
            {
                if (current.GetComponentData<GridPosition>(e).Value.Equals(cell)) found++;
            }
            Assert.AreEqual(cancel ? 0 : 1, found);
        });
    }
}
