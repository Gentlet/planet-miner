using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class S11RelocationCargo
{
    [UnityTest]
    public IEnumerator Relocating([Values("empty", "cargo", "origin")] string cargo, [Values(false, true)] bool charged)
    {
        using var world = CreateWorld("Relocation cargo state");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var cell = manager.GetComponentData<GridPosition>(main).Value + new int2(12, 0);
        var owner = DroneStationWorldTests.StartRelocation(world, cell, false);
        TickUntil(world, () => manager.GetBuffer<DroneStationReservedSlotElement>(main).Length == 2);
        Tick(world);
        if (charged) TickUntil(world, () =>
        {
            var row = manager.GetBuffer<DroneStationRelocationMemberElement>(owner, true)[0];
            return manager.HasComponent<DroneStationResult>(row.Request) &&
                manager.GetComponentData<DroneStationResult>(row.Request).Operation == DroneStationOperation.Dock;
        });
        var member = manager.GetBuffer<DroneStationRelocationMemberElement>(owner, true)[0];
        var result = manager.GetComponentData<DroneStationResult>(member.Request);
        Assert.AreEqual(DroneStationRequestStatus.Applied, result.Status);
        Assert.AreEqual(charged ? DroneStationOperation.Dock : DroneStationOperation.ActivateStored, result.Operation);
        var worker = result.Drone;
        Assert.AreEqual(0, manager.GetComponentData<DroneStationRelocation>(worker).MemberIndex);
        Assert.AreEqual(Entity.Null, manager.GetComponentData<DroneWorkerAssignment>(worker).Assignment);
        Assert.AreEqual(0, manager.GetComponentData<DroneCargoState>(worker).Quantity);
        var snapshot = GameWorldCapture.Capture(manager);
        var row = snapshot.DroneLogistics.Entities.Single(e =>
            e.TryGet<DroneStationRelocation>(out var link) && link.MemberIndex == 0);
        bool invalid = cargo != "empty";
        if (invalid)
        {
            var injected = new DroneCargoState { Origin = DroneCargoOriginEnum.Supply };
            if (cargo == "cargo")
            {
                injected.ItemType = ItemIndex.Iron;
                injected.Quantity = 1;
            }
            row.Fields[typeof(DroneCargoState)] = injected;
            manager.SetComponentData(worker, injected);
        }
        bool captureRejected = false;
        try { GameWorldCapture.Capture(manager); }
        catch (InvalidDataException error)
        {
            if (!invalid) throw;
            TestContext.WriteLine("Capture rejected: " + error.Message);
            StringAssert.Contains("이관", error.Message);
            captureRejected = true;
        }
        var slot = new GameSaveSlot(Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), "relocation-" + cargo + "-" + charged));
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        using var candidate = CreateWorld("Incoming cargo");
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
        TestContext.WriteLine($"PMSV {read.SchemaVersion} {cargo} after {result.Operation}, capture rejected={captureRejected}, restore rejected={restoreRejected}");
        if (!restoreRejected)
        {
            var em = candidate.EntityManager;
            var receiver = ReadSingleton<GameBootstrapState>(em).MainFacility;
            var station = At<DroneStation>(em, cell);
            var root = em.GetComponentData<PreparingStationDemolition>(station).Task;
            candidate.GetExistingSystemManaged<GameBootstrapInitializationSystem>().Enabled = false;
            var initial = candidate.GetExistingSystem<InitialChunkLoadBootstrapSystem>();
            candidate.Unmanaged.ResolveSystemStateRef(initial).Enabled = false;
            using var gate = em.CreateEntityQuery(typeof(GameSessionStartPending));
            em.DestroyEntity(gate.GetSingletonEntity());
            int ticks = 0, refused = 0;
            candidate.GetExistingSystemManaged<GameSimulationGroup>().TickCompleted += _ => ticks++;
            for (int i = 0; i < 240 && em.HasBuffer<DroneStationRelocationMemberElement>(root); ++i)
            {
                Tick(candidate, .5f);
                if (!em.HasBuffer<DroneStationRelocationMemberElement>(root)) break;
                var rows = em.GetBuffer<DroneStationRelocationMemberElement>(root, true);
                if (rows.IsEmpty || rows[0].Finished) break;
                if (!em.HasComponent<DroneStationResult>(rows[0].Request)) continue;
                var receipt = em.GetComponentData<DroneStationResult>(rows[0].Request);
                if (receipt.Operation == DroneStationOperation.Store && receipt.Status == DroneStationRequestStatus.Busy) refused++;
            }
            var claims = em.GetBuffer<DroneStationReservedSlotElement>(receiver, true);
            TestContext.WriteLine($"ticks={ticks}, Store/Busy={refused}, claims={claims.Length}, inventory={CountCargoTypeInStorage(em, receiver, ItemIndex.Drone)}");
            if (!invalid)
            {
                Assert.Greater(ticks, 0);
                Assert.AreEqual(0, refused);
                Assert.AreEqual(0, claims.Length);
                GameWorldCapture.Capture(em);
            }
        }
        Assert.AreEqual(invalid, captureRejected);
        Assert.AreEqual(invalid, restoreRejected);
    }

    [UnityTest]
    public IEnumerator IndependentCargo()
    {
        using var world = CreateWorld("Idle cargo");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        CreateWorker(world, new float3(8, 5, 0));
        using var workers = manager.CreateEntityQuery(typeof(DroneWorker));
        var worker = workers.GetSingletonEntity();
        manager.SetComponentData(worker, new DroneCargoState { Quantity = 1, Origin = DroneCargoOriginEnum.Supply, ItemType = ItemIndex.Iron });
        var slot = new GameSaveSlot(Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), "independent-cargo"));
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(GameWorldCapture.Capture(manager)).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        using var candidate = CreateWorld("Restored idle cargo");
        yield return WaitForPrefabs(candidate);
        GameWorldRestore.Apply(candidate, read.Snapshot);
        var em = candidate.EntityManager;
        using var restored = em.CreateEntityQuery(typeof(DroneWorker));
        var actor = restored.GetSingletonEntity();
        Assert.IsFalse(em.HasComponent<DroneStationRelocation>(actor));
        var cargo = em.GetComponentData<DroneCargoState>(actor);
        Assert.AreEqual(1, cargo.Quantity);
        Assert.AreEqual(DroneCargoOriginEnum.Supply, cargo.Origin);
        Assert.AreEqual(ItemIndex.Iron, cargo.ItemType);
        GameWorldCapture.Capture(em);
    }
}
