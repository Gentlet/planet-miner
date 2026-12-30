using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class S11Classification
{
    [UnityTest]
    public IEnumerator ActivateStored([Values(false, true)] bool automatic, [Values(false, true)] bool foreignOwner)
    {
        using var world = CreateWorld("Manual and automatic station withdrawal");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        int slot = manager.GetComponentData<Storage>(main).SlotCount - 1;
        InventoryTestUtility.Add(manager, main, ItemIndex.Drone, slot);
        var request = DroneStationRequestUtility.Submit(manager, Entity.Null, main, DroneStationOperation.ActivateStored, slot,
            Entity.Null, 0);
        if (automatic) manager.AddComponent<DroneAutomaticStationRequest>(request);
        var snapshot = GameWorldCapture.Capture(manager);
        if (foreignOwner)
        {
            var row = snapshot.DroneLogistics.Entities.Single(r => r.Has<DroneStationRequest>());
            AssignTask(manager, request, main, row, true);
        }
        yield return Observe(world, snapshot, "activation-" + automatic + "-" + foreignOwner, foreignOwner, 1, false);
    }

    [UnityTest]
    public IEnumerator StoreWithAnotherTasksReservation([Values(0, 1, 2)] int unmarked)
    {
        using var world = CreateWorld("Reservation ownership when storing");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var origin = manager.GetComponentData<GridPosition>(main).Value;
        var cell = origin + new int2(12, 0);
        SpawnBuilding(manager, TestBuildingIds.DroneStation, cell, DirectionEnum.Up);
        Tick(world);
        var source = At<DroneStation>(manager, cell);
        InventoryTestUtility.Add(manager, source, ItemIndex.Drone, manager.GetComponentData<Storage>(source).SlotCount - 1);
        var create = DroneTaskRequestUtility.SubmitCreate(manager, DroneLogisticsTaskKindEnum.BuildingDemolition, source, ItemIndex.None);
        Tick(world);
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(manager, create, out var created));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, created.Status);
        TickUntil(world, () => manager.GetBuffer<DroneStationReservedSlotElement>(main).Length == 1);
        var reservation = manager.GetBuffer<DroneStationReservedSlotElement>(main, true)[0];
        Assert.AreEqual(created.Task, reservation.Task);
        Assert.AreEqual(0, reservation.MemberIndex);
        using var registry = manager.CreateEntityQuery(typeof(ItemRegistry));
        int stack = ItemRegistry.GetMaxStack(manager.GetBuffer<ItemConfigElement>(registry.GetSingletonEntity(), true), ItemIndex.Drone);
        if (stack > 1) InventoryTestUtility.Add(manager, main, ItemIndex.Drone, reservation.SlotIndex, stack - 1);
        for (int i = 0; i < 2; i++) CreateWorker(world, new float3(origin.x, origin.y, 0));
        using var active = manager.CreateEntityQuery(typeof(DroneWorker));
        var tickets = new Entity[2];
        using (var workers = active.ToEntityArray(Allocator.Temp))
        {
            Assert.AreEqual(2, workers.Length);
            for (int i = 0; i < 2; i++)
                tickets[i] = DroneStationRequestUtility.Submit(manager, workers[i], main, DroneStationOperation.Store, -1, Entity.Null, 0);
        }
        var snapshot = GameWorldCapture.Capture(manager);
        var records = snapshot.DroneLogistics.Entities.Where(r => r.Has<DroneStationRequest>()).ToArray();
        Assert.AreEqual(2, records.Length);
        var table = snapshot.DroneLogistics.Entities.Single(r => r.Has<List<DroneStationRelocationMemberElement>>());
        Assert.IsTrue(table.TryGet(out List<DroneStationRelocationMemberElement> roster));
        for (int i = 0; i < unmarked; i++)
            AssignTask(manager, tickets[i], created.Task, records[i], false, roster[0].Task);
        TestContext.WriteLine($"Max stack={stack}, inventory before={CountCargoTypeInStorage(manager, main, ItemIndex.Drone)}, incoming=1, unmarked={unmarked}");
        yield return Observe(world, snapshot, "stores-" + unmarked, unmarked > 0, stack + 2, true);
    }

    private static void AssignTask(EntityManager manager, Entity ticket, Entity task, SavedDroneEntity row,
        bool station, Entity savedTask = default)
    {
        Assert.IsFalse(manager.HasComponent<DroneStationRelocationRequest>(ticket));
        Assert.IsFalse(row.Has<DroneStationRelocationRequest>());
        Assert.IsTrue(row.TryGet(out DroneStationRequest saved));
        var live = manager.GetComponentData<DroneStationRequest>(ticket);
        Assert.AreEqual(Entity.Null, live.RelocationTask);
        Assert.AreEqual(Entity.Null, saved.RelocationTask);
        live.RelocationTask = task;
        saved.RelocationTask = station ? saved.Station : savedTask;
        Assert.AreNotEqual(Entity.Null, saved.RelocationTask);
        manager.SetComponentData(ticket, live);
        row.Fields[typeof(DroneStationRequest)] = saved;
    }

    [UnityTest]
    public IEnumerator TwoOwners([Values(false, true)] bool receipt)
    {
        using var world = CreateWorld("Automatic and relocation owners");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var cell = manager.GetComponentData<GridPosition>(main).Value + new int2(12, 0);
        var task = DroneStationWorldTests.StartRelocation(world, cell, false);
        TickUntil(world, () => manager.GetBuffer<DroneStationReservedSlotElement>(main).Length == 2);
        Entity ticket;
        if (receipt)
        {
            Tick(world);
            ticket = manager.GetBuffer<DroneStationRelocationMemberElement>(task, true)[0].Request;
            Assert.IsTrue(manager.HasComponent<DroneStationResult>(ticket));
        }
        else
        {
            var member = manager.GetBuffer<DroneStationRelocationMemberElement>(task, true)[0];
            Assert.AreEqual(Entity.Null, member.Request);
            ticket = DroneStationRequestUtility.Submit(manager, Entity.Null, member.Source, DroneStationOperation.ActivateStored,
                member.SourceSlotIndex, task, 0);
            manager.AddComponent<DroneStationRelocationRequest>(ticket);
            member.Request = ticket;
            var roster = manager.GetBuffer<DroneStationRelocationMemberElement>(task);
            roster[0] = member;
        }
        var snapshot = GameWorldCapture.Capture(manager);
        var row = snapshot.DroneLogistics.Entities.First(r => r.Has<DroneStationRelocationRequest>());
        Assert.IsFalse(row.Has<DroneAutomaticStationRequest>());
        manager.AddComponent<DroneAutomaticStationRequest>(ticket);
        row.Fields.Add(typeof(DroneAutomaticStationRequest), new DroneAutomaticStationRequest());
        yield return Observe(world, snapshot, "both-" + receipt, true, 2, false, true);
    }

    private static IEnumerator Observe(World source, GameWorldSnapshot snapshot, string label, bool invalid,
        int expected, bool store, bool dual = false)
    {
        var em = source.EntityManager;
        bool captureRejected = false;
        try { GameWorldCapture.Capture(em); }
        catch (InvalidDataException error)
        {
            if (!invalid) throw;
            TestContext.WriteLine("Capture rejected: " + error.Message);
            StringAssert.Contains("이관", error.Message);
            captureRejected = true;
        }
        var slot = new GameSaveSlot(Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), "owner-" + label));
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        using var candidate = CreateWorld("Classified request");
        yield return WaitForPrefabs(candidate);
        if (invalid) candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
        bool restoreRejected = false;
        try { GameWorldRestore.Apply(candidate, read.Snapshot); }
        catch (InvalidDataException error)
        {
            if (!invalid) throw;
            TestContext.WriteLine("Restore rejected: " + error.Message);
            StringAssert.Contains("이관", error.Message);
            restoreRejected = true;
        }
        TestContext.WriteLine($"PMSV {read.SchemaVersion} {label}, capture rejected={captureRejected}, restore rejected={restoreRejected}");
        if (!restoreRejected && !dual)
        {
            var restored = candidate.EntityManager;
            candidate.GetExistingSystemManaged<GameBootstrapInitializationSystem>().Enabled = false;
            var initial = candidate.GetExistingSystem<InitialChunkLoadBootstrapSystem>();
            candidate.Unmanaged.ResolveSystemStateRef(initial).Enabled = false;
            using var gate = restored.CreateEntityQuery(typeof(GameSessionStartPending));
            restored.DestroyEntity(gate.GetSingletonEntity());
            FirstTick(candidate, "restored", expected, store, invalid, false);
        }
        if (!dual)
        {
            if (invalid) source.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
            FirstTick(source, "direct", expected, store, invalid, true);
        }
        Assert.AreEqual(invalid, captureRejected);
        Assert.AreEqual(invalid, restoreRejected);
    }

    private static void FirstTick(World world, string label, int expected, bool store, bool invalid, bool direct)
    {
        int ticks = 0;
        world.GetExistingSystemManaged<GameSimulationGroup>().TickCompleted += _ => ticks++;
        Tick(world);
        Assert.AreEqual(1, ticks);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        using var workers = manager.CreateEntityQuery(typeof(DroneWorker));
        using var linked = manager.CreateEntityQuery(typeof(DroneWorker), typeof(DroneStationRelocation));
        using var receipts = manager.CreateEntityQuery(typeof(DroneStationResult));
        using var outcomes = receipts.ToComponentDataArray<DroneStationResult>(Allocator.Temp);
        int total = CountCargoTypeInStorage(manager, main, ItemIndex.Drone) + workers.CalculateEntityCount();
        if (store)
        {
            var origin = manager.GetComponentData<GridPosition>(main).Value;
            total += CountCargoTypeInStorage(manager, At<DroneStation>(manager, origin + new int2(12, 0)), ItemIndex.Drone);
        }
        int refused = 0;
        foreach (var result in outcomes)
        {
            TestContext.WriteLine($"{label} {result.Operation}: {result.Status}, slot={result.SlotIndex}");
            if (result.Status == DroneStationRequestStatus.Rejected) refused++;
        }
        int claims = manager.GetBuffer<DroneStationReservedSlotElement>(main).Length;
        TestContext.WriteLine($"{label} tick 1: stock={CountCargoTypeInStorage(manager, main, ItemIndex.Drone)}, live={workers.CalculateEntityCount()}, links={linked.CalculateEntityCount()}, claims={claims}, total={total}/{expected}");
        bool saved = true;
        try { GameWorldCapture.Capture(manager); }
        catch (InvalidDataException error)
        {
            TestContext.WriteLine($"{label} recapture: {error.Message}");
            saved = false;
        }
        if (direct || !invalid)
        {
            Assert.AreEqual(expected, total);
            Assert.IsTrue(saved, "The first completed tick must be capturable");
            Assert.AreEqual(store ? 1 : 0, claims);
            Assert.AreEqual(store ? 1 : 0, linked.CalculateEntityCount());
            if (invalid) Assert.Greater(refused, 0);
            else Assert.AreEqual(0, refused);
            if (!store) Assert.AreEqual(invalid ? 1 : 0, CountCargoTypeInStorage(manager, main, ItemIndex.Drone));
        }
    }
}
