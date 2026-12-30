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

public sealed class S11OrphanMarkers
{
    [UnityTest]
    public IEnumerator Ownerless([Values(false, true)] bool facility, [Values("none", "preparing", "pending", "both")] string state)
    {
        using var world = CreateWorld("Station without a demolition task");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        int2 cell = manager.GetComponentData<GridPosition>(main).Value + new int2(12, 0);
        if (!facility)
        {
            SpawnBuilding(manager, TestBuildingIds.DroneStation, cell, DirectionEnum.Up);
            Tick(world);
        }
        var station = facility ? main : At<DroneStation>(manager, cell);
        Assert.IsTrue(manager.HasComponent<DroneStation>(station));
        Assert.IsFalse(manager.HasComponent<PreparingStationDemolition>(station));
        Assert.IsFalse(manager.HasComponent<PendingBuildingDemolition>(station));
        int index = manager.GetComponentData<Storage>(station).SlotCount - 1;
        InventoryTestUtility.Add(manager, station, ItemIndex.Drone, index);
        DroneStationRequestUtility.Submit(manager, Entity.Null, station, DroneStationOperation.ActivateStored, index);
        var snapshot = GameWorldCapture.Capture(manager);
        var id = facility ? snapshot.World.MainFacilityId :
            snapshot.DroneLogistics.Entities.Single(r => (r.Kind == SavedDroneKindEnum.Building && r.Id != snapshot.World.MainFacilityId && r.Has<System.Collections.Generic.List<DockedDroneElement>>())).Id;
        var row = snapshot.DroneLogistics.Entities.Single(r => r.Id == id);
        if (state == "preparing" || state == "both")
        {
            row.Fields.Add(typeof(PreparingStationDemolition), new PreparingStationDemolition());
            manager.AddComponent<PreparingStationDemolition>(station);
        }
        if (state == "pending" || state == "both")
        {
            row.Fields.Add(typeof(PendingBuildingDemolition), new PendingBuildingDemolition());
            manager.AddComponent<PendingBuildingDemolition>(station);
        }
        bool invalid = state != "none";
        bool captureRejected = false;
        try { GameWorldCapture.Capture(manager); }
        catch (InvalidDataException error)
        {
            if (!invalid) throw;
            TestContext.WriteLine("Capture rejected: " + error.Message);
            StringAssert.Contains("철거", error.Message);
            captureRejected = true;
        }
        var slot = new GameSaveSlot(Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), "marker-" + facility + "-" + state));
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        using var candidate = CreateWorld("Marker restore");
        yield return WaitForPrefabs(candidate);
        if (invalid) candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
        bool restoreRejected = false;
        try { GameWorldRestore.Apply(candidate, read.Snapshot); }
        catch (InvalidDataException error)
        {
            if (!invalid) throw;
            TestContext.WriteLine("Restore rejected: " + error.Message);
            StringAssert.Contains("철거", error.Message);
            restoreRejected = true;
        }
        TestContext.WriteLine($"PMSV {read.SchemaVersion}, main={facility}, {state}, capture rejected={captureRejected}, restore rejected={restoreRejected}");
        if (!restoreRejected)
        {
            var em = candidate.EntityManager;
            var restored = facility ? ReadSingleton<GameBootstrapState>(em).MainFacility : At<DroneStation>(em, cell);
            candidate.GetExistingSystemManaged<GameBootstrapInitializationSystem>().Enabled = false;
            var initial = candidate.GetExistingSystem<InitialChunkLoadBootstrapSystem>();
            candidate.Unmanaged.ResolveSystemStateRef(initial).Enabled = false;
            using var gate = em.CreateEntityQuery(typeof(GameSessionStartPending));
            em.DestroyEntity(gate.GetSingletonEntity());
            using var receipts = em.CreateEntityQuery(typeof(DroneStationResult));
            int ticks = 0;
            candidate.GetExistingSystemManaged<GameSimulationGroup>().TickCompleted += _ => ticks++;
            Tick(candidate);
            var result = receipts.GetSingleton<DroneStationResult>();
            Assert.AreEqual(DroneStationOperation.ActivateStored, result.Operation);
            TestContext.WriteLine($"First withdrawal: {result.Status}, source={CountCargoTypeInStorage(em, restored, ItemIndex.Drone)}");
            if (!invalid)
            {
                Assert.AreEqual(DroneStationRequestStatus.Applied, result.Status);
                Assert.AreEqual(0, CountCargoTypeInStorage(em, restored, ItemIndex.Drone));
                GameWorldCapture.Capture(em);
            }
            else
            {
                for (int i = 1; i < 120; ++i) Tick(candidate);
                TestContext.WriteLine($"tick={ticks}, preparing={em.HasComponent<PreparingStationDemolition>(restored)}, pending={em.HasComponent<PendingBuildingDemolition>(restored)}");
                Assert.AreEqual(120, ticks);
            }
        }
        Assert.AreEqual(invalid, captureRejected);
        Assert.AreEqual(invalid, restoreRejected);
    }
}
