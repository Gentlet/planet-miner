using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class S11StationOrigin
{
    [UnityTest]
    public IEnumerator SourceOccupants([Values("stock", "extra", "docked", "early", "enrolled")] string state)
    {
        using var world = CreateWorld("Origin occupants");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var origin = manager.GetComponentData<GridPosition>(main).Value;
        var cell = origin + new int2(12, 0);
        bool valid = state != "extra" && state != "early";
        Entity task;
        if (state == "stock" || state == "extra")
        {
            task = DroneStationWorldTests.StartRelocation(world, cell, false);
            TickUntil(world, () => manager.GetBuffer<DroneStationReservedSlotElement>(main).Length == 2);
        }
        else
        {
            SpawnBuilding(manager, TestBuildingIds.PowerPole, origin + new int2(7, 1), DirectionEnum.Up);
            SpawnBuilding(manager, TestBuildingIds.PowerPole, origin + new int2(11, 1), DirectionEnum.Up);
            SpawnBuilding(manager, TestBuildingIds.DroneStation, cell, DirectionEnum.Up);
            Tick(world);
            var station = At<DroneStation>(manager, cell);
            CreateWorker(world, new float3(cell.x + .5f, cell.y + .5f, 0));
            using var workers = manager.CreateEntityQuery(typeof(DroneWorker));
            Entity worker = workers.GetSingletonEntity();
            manager.SetComponentData(worker, new DroneBatteryState { CurrentCharge = 90f });
            var dock = DroneStationRequestUtility.Submit(manager, worker, station, DroneStationOperation.Dock);
            Tick(world);
            Assert.IsTrue(DroneStationRequestUtility.TryConsumeResult(manager, dock, out var dockResult));
            Assert.AreEqual(DroneStationRequestStatus.Applied, dockResult.Status);
            var request = DroneTaskRequestUtility.SubmitCreate(manager, DroneLogisticsTaskKindEnum.BuildingDemolition, station, ItemIndex.None);
            Tick(world);
            Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(manager, request, out var reply));
            Assert.AreEqual(DroneTaskRequestStatusEnum.Created, reply.Status);
            task = reply.Task;
            if (state == "enrolled") TickUntil(world, () => manager.HasComponent<DroneStationRelocation>(worker));
            Assert.AreEqual(station, manager.GetComponentData<DroneDocked>(worker).Station);
            Assert.AreEqual(state == "enrolled", manager.HasComponent<DroneStationRelocation>(worker));
        }
        var source = At<DroneStation>(manager, cell);
        var snapshot = GameWorldCapture.Capture(manager);
        var prepRow = snapshot.DroneLogistics.Entities.Single(r => r.Has<PreparingStationDemolition>());
        Assert.IsTrue(prepRow.TryGet(out PreparingStationDemolition preparation));
        var members = manager.GetBuffer<DroneStationRelocationMemberElement>(task, true);
        TestContext.WriteLine($"Source {state}: started={preparation.Started}, members={members.Length}, stock={CountCargoTypeInStorage(manager, source, ItemIndex.Drone)}, docks={manager.GetBuffer<DockedDroneElement>(source).Length}");
        if (state == "early")
        {
            Assert.IsFalse(preparation.Started);
            Assert.IsTrue(members.IsEmpty);
            preparation.Started = true;
            prepRow.Fields[typeof(PreparingStationDemolition)] = preparation;
        }
        if (state == "extra")
        {
            Assert.IsTrue(preparation.Started);
            Assert.AreEqual(2, members.Length);
            int index = members[0].SourceSlotIndex;
            var item = snapshot.Buildings.Single(b => b.Id == prepRow.Id).Storage.Slots.Single(s => s.Slot == index);
            Assert.AreEqual(1, item.Quantity);
            item.Quantity++;
        }
        var slot = new GameSaveSlot(Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), "origin-" + state));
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
            var restoredOrigin = At<DroneStation>(em, cell);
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
                    bool remains = em.Exists(restoredOrigin);
                    int stock = remains ? CountCargoTypeInStorage(em, restoredOrigin, ItemIndex.Drone) : 0;
                    int docks = remains ? em.GetBuffer<DockedDroneElement>(restoredOrigin).Length : 0;
                    TestContext.WriteLine($"PMSV {read.SchemaVersion} {state} at {ticks}: source={remains}, stock={stock}, docks={docks}");
                    if (remains)
                    {
                        var p = em.GetComponentData<PreparingStationDemolition>(restoredOrigin);
                        var status = em.GetComponentData<DroneDemolitionProgress>(p.Task);
                        TestContext.WriteLine($"Relocation={p.CompletedCount}/{p.TotalCount}, crew={status.AssignedWorkers}/{status.RequiredWorkers}, arrived={status.ArrivedWorkers}, space={status.AwaitingSpace}, pending={status.AwaitingRelocation}");
                    }
                }
                if (valid) GameDroneSaveValidation.Validate(em);
            }
            Assert.AreEqual(480, ticks);
            if (valid)
            {
                if (em.Exists(restoredOrigin))
                {
                    var p = em.GetComponentData<PreparingStationDemolition>(restoredOrigin);
                    Assert.IsTrue(DroneStationRelocationUtility.IsComplete(em, restoredOrigin));
                    var progress = em.GetComponentData<DroneDemolitionProgress>(p.Task);
                    Assert.AreEqual(2, progress.RequiredWorkers);
                    Assert.AreEqual(0, progress.AssignedWorkers);
                    using var workers = em.CreateEntityQuery(typeof(DroneWorker));
                    int population = workers.CalculateEntityCount() + CountCargoTypeInStorage(em, receiver, ItemIndex.Drone);
                    TestContext.WriteLine($"Population before supplying a second drone={population}");
                    Assert.AreEqual(1, population);
                    CreateWorker(candidate, new float3(cell.x + .5f, cell.y + .5f, 0f));
                    TickUntil(candidate, () => !em.Exists(restoredOrigin));
                    TestContext.WriteLine($"Removed after supplying second worker at tick {ticks}");
                    int previous = CountCargoTypeInStorage(em, receiver, ItemIndex.Iron);
                    int incoming = 0;
                    var claims = em.GetBuffer<DroneStationReservedSlotElement>(receiver, true);
                    Assert.AreEqual(2, claims.Length);
                    foreach (var row in claims)
                    {
                        Assert.AreNotEqual(Entity.Null, row.TransportWorker);
                        Assert.AreEqual(ItemIndex.Iron, row.ItemType);
                        incoming += row.Quantity;
                    }
                    Assert.AreEqual(5, incoming);
                    TickUntil(candidate, () => em.GetBuffer<DroneStationReservedSlotElement>(receiver).IsEmpty);
                    Assert.AreEqual(previous + incoming, CountCargoTypeInStorage(em, receiver, ItemIndex.Iron));
                    TestContext.WriteLine($"Refund delivered at tick {ticks}, iron={incoming}, claims=0");
                }
                Assert.IsFalse(em.Exists(restoredOrigin));
                Assert.AreEqual(0, em.GetBuffer<DroneStationReservedSlotElement>(receiver).Length);
                AssertWorldIsValid(candidate);
            }
        }
        Assert.AreEqual(valid, accepted, state);
        Assert.IsTrue(manager.Exists(source));
        AssertWorldIsValid(world);
    }
}

public partial class DroneStationDemolitionTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void S11StationOriginCharger(bool cancelAndReopen)
    {
        var source = Station(int2.zero, 1);
        var destination = Station(new int2(60, 0), 2);
        var backup = Station(new int2(-80, 0), 2);
        AddStationDrone(source);
        var task = Demolish(source);
        float position = 0f;
        for (int i = 0; i < 30 && position < 30f; ++i)
        {
            Tick(.5f);
            if (_entityManager.HasComponent<LocalTransform>(RelocatingDrone(task)))
                position = _entityManager.GetComponentData<LocalTransform>(RelocatingDrone(task)).Position.x;
        }
        Assert.GreaterOrEqual(position, 30f);
        Entity drone = RelocatingDrone(task);
        if (cancelAndReopen)
        {
            var request = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
            Tick(.1f);
            Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, request, out var result));
            Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
            Tick(.1f);
            Entity next = Demolish(source);
            Assert.AreNotEqual(task, next);
            Tick(.1f);
            Assert.IsTrue(_entityManager.GetComponentData<PreparingStationDemolition>(source).Started);
        }
        _entityManager.DestroyEntity(destination);
        bool returned = false;
        int peakStock = 0, lastCount = 0;
        using var workers = _entityManager.CreateEntityQuery(typeof(DroneWorker));
        for (int i = 0; i < 80 && _entityManager.Exists(source); ++i)
        {
            Tick(10f);
            int count = InventoryTestUtility.Count(_entityManager, backup, ItemIndex.Drone);
            int active = workers.CalculateEntityCount();
            if (count != lastCount)
                TestContext.WriteLine($"Tick {i}, stored={count}, active={active}, live={_entityManager.Exists(drone)}, origin={_entityManager.Exists(source)}");
            lastCount = count;
            Assert.AreEqual(1, active + count);
            if (count > 0) Assert.IsFalse(_entityManager.Exists(drone));
            peakStock = math.max(peakStock, count);
            if (!_entityManager.HasComponent<DroneDocked>(drone) || _entityManager.GetComponentData<DroneDocked>(drone).Station != source)
                continue;
            Assert.AreEqual(task, _entityManager.GetComponentData<DroneStationRelocation>(drone).Task);
            var current = _entityManager.GetComponentData<PreparingStationDemolition>(source);
            Assert.AreEqual(cancelAndReopen, current.Task != task);
            TestContext.WriteLine($"Origin dock in active preparation. Old task={current.Task != task}, current roster={current.TotalCount}");
            GameDroneSaveValidation.Validate(_entityManager);
            returned = true;
        }
        Assert.IsTrue(returned);
        Assert.AreEqual(1, peakStock);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(backup).IsEmpty);
    }
}
