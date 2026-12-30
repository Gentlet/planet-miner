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

public sealed class S11Integrity
{
    private static string Output(string name)
    {
        string parent = Environment.GetEnvironmentVariable("SESSION_A_RESULTS") ?? throw new InvalidOperationException();
        return Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
    }

    [UnityTest]
    public IEnumerator MovingMemberMissingItsWorker_DoesNotResumeWithAnOrphanClaim()
    {
        using var source = CreateWorld("Active member with no receipt");
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var em = source.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(em).MainFacility;
        var cell = em.GetComponentData<GridPosition>(main).Value + new int2(35, 0);
        var task = DroneStationWorldTests.StartRelocation(source, cell, true);
        TickUntil(source, () =>
        {
            var roster = em.GetBuffer<DroneStationRelocationMemberElement>(task, true);
            return roster.Length == 2 && roster[0].Stage == DroneStationRelocationStageEnum.Travelling &&
                roster[0].Request == Entity.Null && em.HasComponent<DroneStationRelocation>(roster[0].Drone);
        });
        var snapshot = GameWorldCapture.Capture(em);
        var row = snapshot.DroneLogistics.Entities.Single(r => r.Has<List<DroneStationRelocationMemberElement>>());
        Assert.IsTrue(row.TryGet(out List<DroneStationRelocationMemberElement> members));
        var changed = members[0];
        Assert.AreNotEqual(Entity.Null, changed.Drone);
        changed.Drone = Entity.Null;
        members[0] = changed;
        var slot = new GameSaveSlot(Output("missingWorker"));
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        using var candidate = CreateWorld("Lost actor");
        yield return WaitForPrefabs(candidate);
        candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
        bool accepted = false;
        try
        {
            GameWorldRestore.Apply(candidate, read.Snapshot);
            accepted = true;
        }
        catch (InvalidDataException e)
        {
            TestContext.WriteLine(e.Message);
        }
        if (accepted)
        {
            var manager = candidate.EntityManager;
            var receiver = ReadSingleton<GameBootstrapState>(manager).MainFacility;
            var origin = At<DroneStation>(manager, cell);
            candidate.GetExistingSystemManaged<GameBootstrapInitializationSystem>().Enabled = false;
            var initialChunks = candidate.GetExistingSystem<InitialChunkLoadBootstrapSystem>();
            candidate.Unmanaged.ResolveSystemStateRef(initialChunks).Enabled = false;
            using var gate = manager.CreateEntityQuery(typeof(GameSessionStartPending));
            manager.DestroyEntity(gate.GetSingletonEntity());
            int completed = 0;
            candidate.GetExistingSystemManaged<GameSimulationGroup>().TickCompleted += _ => completed++;
            for (int i = 0; i < 480; i++) Tick(candidate, .5f);
            TestContext.WriteLine($"{completed} ticks after gate release. source={manager.Exists(origin)}, claims={manager.GetBuffer<DroneStationReservedSlotElement>(receiver).Length}");
            Assert.AreEqual(480, completed);
        }
        Assert.IsFalse(accepted);
        AssertWorldIsValid(source);
    }

    [UnityTest]
    public IEnumerator ConsentForAnotherFile_CannotOverwriteTheTrustedOriginal()
    {
        using var world = CreateWorld("Changed overwrite target");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var slot = new GameSaveSlot(Output("fileA"));
        var other = new GameSaveSlot(Output("fileB"));
        var em = world.EntityManager;
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(GameWorldCapture.Capture(em)).GetAwaiter().GetResult());
        Tick(world);
        Assert.AreEqual(GameSaveStatusEnum.Success, other.WriteAsync(GameWorldCapture.Capture(em)).GetAwaiter().GetResult());
        string Primary(GameSaveSlot owner) => Path.Combine(owner.PersistentDataPath, GameSaveSlot.DirectoryName, GameSaveSlot.PrimaryName);
        string path = Primary(slot);
        byte[] original = File.ReadAllBytes(path);
        File.Copy(Primary(other), path, true);
        Tick(world);
        var snapshot = GameWorldCapture.Capture(em);
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        string observed = slot.PendingOverwriteDetails.Identity;
        Assert.AreEqual(other.LastPublishedSave.Identity, observed);
        File.WriteAllBytes(path, original);
        var status = slot.WriteConfirmedAsync(snapshot).GetAwaiter().GetResult();
        TestContext.WriteLine($"Confirmed B after A returned. Status={status}, original unchanged={original.SequenceEqual(File.ReadAllBytes(path))}");
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, status);
        Assert.AreNotEqual(observed, slot.PendingOverwriteDetails.Identity);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteConfirmedAsync(snapshot).GetAwaiter().GetResult());
    }

    [UnityTest]
    public IEnumerator AlternatingOutsideStorages_ShouldNotBlockStableLocalRecovery() => Alternate(true);

    [UnityTest]
    public IEnumerator StableOutsideStorage_PrefersLocalRecovery() => Alternate(false);

    private static IEnumerator Alternate(bool changeFilters)
    {
        using var world = CreateWorld("Competing storage filters");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var em = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(em).MainFacility;
        var origin = em.GetComponentData<GridPosition>(main).Value;
        var source = origin + new int2(35, 0);
        var locations = new[] { 12, 41, 45 }.Select(x => origin + new int2(x, 0)).ToArray();
        foreach (var cell in locations) SpawnBuilding(em, TestBuildingIds.Storage, cell, DirectionEnum.Up);
        Tick(world);
        var stores = locations.Select(cell => At<EditableStorageFilter>(em, cell)).ToArray();
        int general = em.GetComponentData<Storage>(main).SlotCount - em.GetComponentData<DroneStationStorage>(main).DedicatedSlotCount;
        var slots = em.GetBuffer<StorageSlotElement>(main);
        for (int i = 0; i < general; i++) slots[i] = new StorageSlotElement(ItemIndex.Iron, 100);
        var root = DroneStationWorldTests.StartRelocation(world, source, true);
        var station = At<DroneStation>(em, source);
        Assert.AreNotEqual(em.GetComponentData<DroneStationNetwork>(main).RepresentativeStation,
            em.GetComponentData<DroneStationNetwork>(station).RepresentativeStation);
        int empty = 0, firstLocal = 0;
        for (int tick = 1; tick <= 480; tick++)
        {
            if (changeFilters && empty == 0)
            {
                em.SetComponentData(stores[1], new StorageFilter(tick % 2 == 0 ? StorageFilterMode.AllowAll : StorageFilterMode.Whitelist));
                em.SetComponentData(stores[2], new StorageFilter(tick % 2 == 1 ? StorageFilterMode.AllowAll : StorageFilterMode.Whitelist));
            }
            Tick(world, .5f);
            if (empty == 0 && (!em.Exists(station) || CountCargoTypeInStorage(em, station, ItemIndex.Iron) == 0)) empty = tick;
            if (firstLocal == 0 && CountCargoTypeInStorage(em, stores[0], ItemIndex.Iron) != 0) firstLocal = tick;
        }
        int local = CountCargoTypeInStorage(em, stores[0], ItemIndex.Iron);
        int total = stores.Sum(s => CountCargoTypeInStorage(em, s, ItemIndex.Iron));
        TestContext.WriteLine($"Alternating={changeFilters}. First pickup={empty}, first local={firstLocal}, local={local}, total={total}, exists={em.Exists(station)}, task={em.Exists(root)}");
        AssertWorldIsValid(world);
        Assert.Greater(empty, 0);
        Assert.Greater(firstLocal, 0);
        Assert.IsFalse(em.Exists(station));
        Assert.AreEqual(6, total);
    }
}
