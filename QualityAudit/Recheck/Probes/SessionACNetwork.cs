using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class SessionACNetwork
{
    private static ContentPackSet Roles(World world, string label)
    {
        string mods = Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), label, "Mods");
        string pack = Directory.CreateDirectory(Path.Combine(mods, "factory")).FullName;
        string manifest = Path.Combine(pack, "manifest.json");
        File.Copy("Examples/Mods/automation/manifest.json", manifest);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var fixture = new PackBehaviorTests();
        typeof(PackBehaviorTests).GetField("_file", flags).SetValue(fixture, manifest);
        typeof(PackBehaviorTests).GetMethod("InstallStationRoles", flags).Invoke(fixture, null);
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        return catalog.Packs;
    }

    [UnityTest]
    public IEnumerator ChargingHome() => FullWorker(true);

    [UnityTest]
    public IEnumerator NonChargingHome() => FullWorker(false);

    private static IEnumerator FullWorker(bool charger)
    {
        using var world = CreateWorld("Manual launch from a depot");
        var packs = Roles(world, charger ? "charging" : "depot");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var em = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(em).MainFacility;
        var cell = new int2(10, 0);
        int id = packs.Resolve("automation:building/" + (charger ? "charger" : "depot"), ContentKindEnum.Building);
        SpawnBuilding(em, id, cell, DirectionEnum.Up);
        Tick(world);
        var station = At<DroneStation>(em, cell);
        Assert.AreEqual(charger, em.HasBuffer<DroneChargingPreparationElement>(station));
        var first = em.GetComponentData<Storage>(station).SlotCount - 1;
        InventoryTestUtility.Add(em, station, ItemIndex.Drone, first);
        var request = DroneStationRequestUtility.Submit(em, Entity.Null, station, DroneStationOperation.ActivateStored, first);
        Tick(world);
        Assert.IsTrue(DroneStationRequestUtility.TryConsumeResult(em, request, out var receipt));
        Assert.AreEqual(DroneStationRequestStatus.Applied, receipt.Status);
        var worker = receipt.Drone;
        Assert.AreEqual(100f, em.GetComponentData<DroneBatteryState>(worker).CurrentCharge);
        Assert.AreEqual(0, CountCargoTypeInStorage(em, station, ItemIndex.Drone));
        TestContext.WriteLine($"Launch at {em.GetComponentData<LocalTransform>(worker).Position}, full charge");
        Tick(world, .5f);
        if (em.Exists(worker))
            TestContext.WriteLine($"After movement {em.GetComponentData<LocalTransform>(worker).Position}, charge={em.GetComponentData<DroneBatteryState>(worker).CurrentCharge}");
        for (int i = 0; i < 120 && em.Exists(worker); i++) Tick(world, .2f);
        AssertWorldIsValid(world);
        int local = CountCargoTypeInStorage(em, station, ItemIndex.Drone);
        int remote = CountCargoTypeInStorage(em, main, ItemIndex.Drone);
        Assert.AreEqual(1, remote + local);
        Assert.AreEqual(1, local, $"Local depot={local}, main={remote}. Worker still active={em.Exists(worker)}");
    }

    [UnityTest]
    public IEnumerator StorageNearWorker() => AcrossNetworks(false);

    [UnityTest]
    public IEnumerator StorageNearOrigin() => AcrossNetworks(true);

    private static IEnumerator AcrossNetworks(bool nearOrigin)
    {
        using var world = CreateWorld("Transfer from station with disconnected ranges");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var em = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(em).MainFacility;
        var origin = em.GetComponentData<GridPosition>(main).Value;
        var cell = origin + new int2(35, 0);
        var location = origin + new int2(nearOrigin ? 41 : 12, 0);
        SpawnBuilding(em, TestBuildingIds.Storage, location, DirectionEnum.Up);
        SpawnBuilding(em, TestBuildingIds.DroneStation, cell, DirectionEnum.Up);
        Tick(world);
        var station = At<DroneStation>(em, cell);
        var storage = At<EditableStorageFilter>(em, location);
        Assert.AreNotEqual(em.GetComponentData<DroneStationNetwork>(station).RepresentativeStation,
            em.GetComponentData<DroneStationNetwork>(main).RepresentativeStation);
        var slots = em.GetBuffer<StorageSlotElement>(main);
        int limit = em.GetComponentData<Storage>(main).SlotCount -
            em.GetComponentData<DroneStationStorage>(main).DedicatedSlotCount;
        for (int i = 0; i < limit; i++) slots[i] = new StorageSlotElement(ItemIndex.Iron, 100);
        int first = em.GetComponentData<Storage>(station).SlotCount -
            em.GetComponentData<DroneStationStorage>(station).DedicatedSlotCount;
        InventoryTestUtility.Add(em, station, ItemIndex.Drone, first);
        InventoryTestUtility.Add(em, station, ItemIndex.Drone, first + 1);
        InventoryTestUtility.Add(em, station, ItemIndex.Iron);
        var request = DroneTaskRequestUtility.SubmitCreate(em, DroneLogisticsTaskKindEnum.BuildingDemolition, station, ItemIndex.None);
        Tick(world);
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(em, request, out var receipt));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, receipt.Status);
        var task = receipt.Task;
        bool settledRelocation = false;
        // 철거 집결 인원이 0인 경우에도 반출 배정은 존재할 수 있다. 공개된 하위 작업과 배정을 각각 읽는다.
        using var jobs = em.CreateEntityQuery(typeof(DroneLogisticsTask));
        using var assignments = em.CreateEntityQuery(typeof(DroneTaskAssignment));
        int firstExport = 0, exportTicks = 0, firstAssigned = 0, assignedTicks = 0, firstPickup = 0;
        void Observe(int tick)
        {
            using var ids = jobs.ToEntityArray(Allocator.Temp);
            using var rows = assignments.ToComponentDataArray<DroneTaskAssignment>(Allocator.Temp);
            bool open = false, assigned = false;
            foreach (var id in ids)
            {
                var child = em.GetComponentData<DroneLogisticsTask>(id);
                if (child.DemolitionRoot != task || child.Target != station || child.ItemType != ItemIndex.Iron ||
                    child.Kind != DroneLogisticsTaskKindEnum.StorageExport) continue;
                open |= child.State == DroneLogisticsTaskStateEnum.Open;
                foreach (var row in rows)
                    if (row.Task == id) assigned = true;
            }
            if (open)
            {
                if (firstExport == 0) firstExport = tick;
                exportTicks++;
            }
            if (assigned)
            {
                if (firstAssigned == 0) firstAssigned = tick;
                assignedTicks++;
            }
            if (firstPickup == 0 && em.Exists(station) && CountCargoTypeInStorage(em, station, ItemIndex.Iron) == 0)
                firstPickup = tick;
        }
        void Trace(int tick) => TestContext.WriteLine($"Tick {tick}, first observed open export={firstExport}, open ticks={exportTicks}, first assignment={firstAssigned}, assigned ticks={assignedTicks}, first empty source={firstPickup} (0 means not observed)");
        for (int i = 0; i < 480; i++)
        {
            Tick(world, .5f);
            Observe(i + 1);
            settledRelocation |= CountCargoTypeInStorage(em, main, ItemIndex.Drone) == 2;
        }
        Trace(480);
        Assert.IsTrue(settledRelocation);
        AssertWorldIsValid(world);
        string progress = "";
        if (em.HasComponent<DroneDemolitionProgress>(task))
        {
            var p = em.GetComponentData<DroneDemolitionProgress>(task);
            progress = $"remaining={p.RemainingStock}, space wait={p.AwaitingSpace}, relocating={p.AwaitingRelocation}, assigned={p.AssignedWorkers}";
        }
        int iron = CountCargoTypeInStorage(em, storage, ItemIndex.Iron);
        string state = $"After 480 ticks: source exists={em.Exists(station)}, warehouse={iron}, drones at main={CountCargoTypeInStorage(em, main, ItemIndex.Drone)}, {progress}";
        TestContext.WriteLine(state);
        if (em.Exists(station) && nearOrigin)
        {
            var other = origin + new int2(12, 0);
            SpawnBuilding(em, TestBuildingIds.Storage, other, DirectionEnum.Up);
            for (int i = 0; i < 300; ++i)
            {
                Tick(world, .5f);
                Observe(i + 481);
            }
            Trace(780);
            int total = CountCargoTypeInStorage(em, storage, ItemIndex.Iron) +
                CountCargoTypeInStorage(em, At<EditableStorageFilter>(em, other), ItemIndex.Iron);
            TestContext.WriteLine($"After adding storage near workers: source exists={em.Exists(station)}, delivered/refunded={total}");
            AssertWorldIsValid(world);
            Assert.AreEqual(6, total, "Recovery by adding storage");
            Assert.IsFalse(em.Exists(station));
        }
        Assert.Greater(firstExport, 0);
        Assert.Greater(firstAssigned, 0);
        Assert.Greater(firstPickup, 0);
        Assert.AreEqual(6, iron, state);
    }
}
