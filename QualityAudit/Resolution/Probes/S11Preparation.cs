using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class S11Preparation
{
    [UnityTest]
    public IEnumerator RestoredStation([Values("before", "waiting", "stored", "settled", "cancelled",
        "completed", "total", "restart", "unlinked", "wrong-source", "no-preparation", "finished-count")] string state)
    {
        using var world = CreateWorld("Demolition preparation");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var cell = manager.GetComponentData<GridPosition>(main).Value + new int2(35, 0);
        var task = DroneStationWorldTests.StartRelocation(world, cell, true);
        var source = At<DroneStation>(manager, cell);
        bool valid = state == "before" || state == "waiting" || state == "stored" || state == "settled" || state == "cancelled";
        if (state != "before")
        {
            TickUntil(world, () => manager.GetBuffer<DroneStationReservedSlotElement>(main).Length == 2);
            if (state == "cancelled")
            {
                DroneTaskRequestUtility.SubmitCancel(manager, task);
                Tick(world);
                Assert.AreEqual(DroneLogisticsTaskStateEnum.Cancelled, manager.GetComponentData<DroneLogisticsTask>(task).State);
            }
            else if (state != "waiting")
            {
                TickUntil(world, () => CountCargoTypeInStorage(manager, main, ItemIndex.Drone) == 2);
                if (state == "settled" || state == "finished-count") Tick(world);
            }
        }

        var snapshot = GameWorldCapture.Capture(manager);
        var prepRow = snapshot.DroneLogistics.Entities.Single(r => r.Has<PreparingStationDemolition>());
        Assert.IsTrue(prepRow.TryGet(out PreparingStationDemolition preparation));
        var taskRow = snapshot.DroneLogistics.Entities.Single(r => r.Has<List<DroneStationRelocationMemberElement>>());
        Assert.IsTrue(taskRow.TryGet(out List<DroneStationRelocationMemberElement> roster));
        int finished = roster.Count(m => m.Finished);
        TestContext.WriteLine($"Before {state}: started={preparation.Started}, completed={preparation.CompletedCount}/{preparation.TotalCount}, finished={finished}/{roster.Count}");
        if (!valid && state != "finished-count")
        {
            Assert.IsTrue(preparation.Started);
            Assert.AreEqual(2, preparation.TotalCount);
            Assert.AreEqual(0, preparation.CompletedCount);
            Assert.AreEqual(2, snapshot.DroneLogistics.Entities.Count(r => r.TryGet<DroneStationResult>(out var result)
                && result.Operation == DroneStationOperation.Store && result.Status == DroneStationRequestStatus.Applied));
        }
        switch (state)
        {
            case "completed": preparation.CompletedCount++; break;
            case "total": preparation.TotalCount++; break;
            case "restart": preparation.Started = false; break;
            case "finished-count":
                Assert.AreEqual(2, finished);
                preparation.CompletedCount--;
                break;
            case "unlinked": preparation.Task = Entity.Null; break;
            case "wrong-source":
                var member = roster[0];
                member.Source = member.Destination;
                roster[0] = member;
                break;
        }
        if (state == "no-preparation") prepRow.Fields.Remove(typeof(PreparingStationDemolition));
        else prepRow.Fields[typeof(PreparingStationDemolition)] = preparation;
        var slot = new GameSaveSlot(Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), "preparation-" + state));
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        using var candidate = CreateWorld("Restored station");
        yield return WaitForPrefabs(candidate);
        if (!valid) candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
        bool accepted = false;
        try
        {
            GameWorldRestore.Apply(candidate, read.Snapshot);
            accepted = true;
        }
        catch (InvalidDataException error)
        {
            TestContext.WriteLine($"PMSV {read.SchemaVersion} rejected: {error.Message}");
            if (valid) throw;
        }
        if (accepted)
        {
            var em = candidate.EntityManager;
            var origin = At<DroneStation>(em, cell);
            var receiver = ReadSingleton<GameBootstrapState>(em).MainFacility;
            candidate.GetExistingSystemManaged<GameBootstrapInitializationSystem>().Enabled = false;
            var initialChunks = candidate.GetExistingSystem<InitialChunkLoadBootstrapSystem>();
            candidate.Unmanaged.ResolveSystemStateRef(initialChunks).Enabled = false;
            using var gate = em.CreateEntityQuery(typeof(GameSessionStartPending));
            em.DestroyEntity(gate.GetSingletonEntity());
            int ticks = 0;
            candidate.GetExistingSystemManaged<GameSimulationGroup>().TickCompleted += _ => ticks++;
            for (int i = 1; i <= 480; ++i)
            {
                Tick(candidate, .5f);
                if (i == 1 || i == 480)
                {
                    var p = em.HasComponent<PreparingStationDemolition>(origin)
                        ? em.GetComponentData<PreparingStationDemolition>(origin) : default;
                    TestContext.WriteLine($"PMSV {read.SchemaVersion} {state} at {ticks}: source={em.Exists(origin)}, started={p.Started}, completed={p.CompletedCount}/{p.TotalCount}, slots={em.GetBuffer<DroneStationReservedSlotElement>(receiver).Length}");
                }
                if (valid) GameDroneSaveValidation.Validate(em);
            }
            Assert.AreEqual(480, ticks);
            if (valid)
            {
                Assert.AreEqual(state == "cancelled", em.Exists(origin));
                Assert.AreEqual(0, em.GetBuffer<DroneStationReservedSlotElement>(receiver).Length);
                AssertWorldIsValid(candidate);
            }
        }
        Assert.AreEqual(valid, accepted, state);
        Assert.IsTrue(manager.Exists(source));
        AssertWorldIsValid(world);
    }
}
