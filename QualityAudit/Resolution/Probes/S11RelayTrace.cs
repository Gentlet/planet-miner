using System;
using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class S11RelayTrace
{
    [UnityTest]
    public IEnumerator RelayDemolition() => Observe(false);

    [UnityTest]
    public IEnumerator RelayDemolitionWithSave() => Observe(true);

    private static IEnumerator Observe(bool resume)
    {
        using var world = CreateWorld("Station withdrawal before launch");
        string folder = Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), resume ? "traceResume" : "traceCancel");
        string mods = Path.Combine(folder, "Mods");
        string file = Path.Combine(Directory.CreateDirectory(Path.Combine(mods, "factory")).FullName, "manifest.json");
        File.Copy("Examples/Mods/automation/manifest.json", file);
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var fixture = new PackBehaviorTests();
        typeof(PackBehaviorTests).GetField("_file", hidden).SetValue(fixture, file);
        typeof(PackBehaviorTests).GetMethod("InstallStationRoles", hidden).Invoke(fixture, null);
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var em = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(em).MainFacility;
        var origin = em.GetComponentData<GridPosition>(main).Value;
        var sourceCell = origin + new int2(105, 0);
        var relayCell = origin + new int2(94, 0);
        int stationType = catalog.Packs.Resolve("automation:building/depot", ContentKindEnum.Building);
        int relayType = catalog.Packs.Resolve("automation:building/charger", ContentKindEnum.Building);
        for (int x = 7; x <= 94; x += 7)
            SpawnBuilding(em, TestBuildingIds.PowerPole, origin + new int2(x, 1), DirectionEnum.Up);
        SpawnBuilding(em, stationType, sourceCell, DirectionEnum.Up);
        SpawnBuilding(em, relayType, relayCell, DirectionEnum.Up);
        Tick(world);
        var station = At<DroneStation>(em, sourceCell);
        var relay = At<DroneStation>(em, relayCell);
        Assert.IsFalse(em.HasBuffer<DroneChargingPreparationElement>(station));
        Assert.IsTrue(em.HasBuffer<DroneChargingPreparationElement>(relay));
        InventoryTestUtility.Add(em, relay, ItemIndex.Drone, 0, 50);
        InventoryTestUtility.Add(em, station, ItemIndex.Drone, 1);
        CreateWorker(world, new float3(sourceCell.x + .5f, sourceCell.y + .5f, 0));
        using var query = em.CreateEntityQuery(typeof(DroneWorker));
        var worker = query.GetSingletonEntity();
        em.SetComponentData(worker, new DroneBatteryState { CurrentCharge = 15f });
        var dock = DroneStationRequestUtility.Submit(em, worker, station, DroneStationOperation.Dock);
        Tick(world);
        Assert.IsTrue(DroneStationRequestUtility.TryConsumeResult(em, dock, out var dockResult));
        Assert.AreEqual(DroneStationRequestStatus.Applied, dockResult.Status);
        Assert.AreEqual(station, em.GetComponentData<DroneDocked>(worker).Station);
        var request = DroneTaskRequestUtility.SubmitCreate(em, DroneLogisticsTaskKindEnum.BuildingDemolition, station, ItemIndex.None);
        Tick(world);
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(em, request, out var taskResult));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, taskResult.Status);
        var task = taskResult.Task;
        TickUntil(world, () => em.GetBuffer<DroneStationReservedSlotElement>(main).Length == 2);
        Assert.AreEqual(1, CountCargoTypeInStorage(em, station, ItemIndex.Drone));
        Assert.AreEqual(station, em.GetComponentData<DroneDocked>(worker).Station);
        TestContext.WriteLine($"Both reserved at main. Relay full, docked at source, charge={em.GetComponentData<DroneBatteryState>(worker).CurrentCharge}");
        AssertWorldIsValid(world);
        var other = DroneTaskRequestUtility.SubmitCreate(em, DroneLogisticsTaskKindEnum.BuildingDemolition, relay, ItemIndex.None);
        Tick(world);
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(em, other, out var relayTask));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, relayTask.Status);
        for (int i = 0; i < 4; ++i) Tick(world, .2f);
        TestContext.WriteLine($"Post-cut: source stock={CountCargoTypeInStorage(em, station, ItemIndex.Drone)}, docked={em.HasComponent<DroneDocked>(worker)}");
        var cancel = DroneTaskRequestUtility.SubmitCancel(em, task);
        Tick(world);
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(em, cancel, out var result));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
        // 취소가 EndSimulation에 공개된 후 다음 Command가 준비 상태를 해제한다.
        Tick(world);
        Assert.IsFalse(em.HasComponent<PreparingStationDemolition>(station));
        AssertWorldIsValid(world);

        void Check(World running)
        {
            var manager = running.EntityManager;
            var receiver = ReadSingleton<GameBootstrapState>(manager).MainFacility;
            var depot = At<DroneStation>(manager, sourceCell);
            using var workers = manager.CreateEntityQuery(typeof(DroneWorker));
            var charger = At<DroneStation>(manager, relayCell);
            var originalDock = manager.GetBuffer<DockedDroneElement>(depot, true)[0].Drone;
            int previous = CountCargoTypeInStorage(manager, depot, ItemIndex.Drone);
            Assert.AreEqual(1, previous);
            Assert.AreEqual(15f, manager.GetComponentData<DroneBatteryState>(originalDock).CurrentCharge);
            using var stationResults = manager.CreateEntityQuery(typeof(DroneStationResult));
            Entity newActor = Entity.Null;
            Entity newTask = Entity.Null;
            int useTick = 0;
            for (int i = 1; i <= 2400; i++)
            {
                Tick(running, .5f);
                int count = CountCargoTypeInStorage(manager, depot, ItemIndex.Drone);
                int otherStock = manager.Exists(charger) ? CountCargoTypeInStorage(manager, charger, ItemIndex.Drone) : 0;
                int mainStock = CountCargoTypeInStorage(manager, receiver, ItemIndex.Drone);
                int active = workers.CalculateEntityCount();
                Assert.AreEqual(52, active + mainStock + otherStock + count);
                if (previous != count)
                {
                    using var ids = stationResults.ToEntityArray(Unity.Collections.Allocator.Temp);
                    foreach (var id in ids)
                    {
                        var result = manager.GetComponentData<DroneStationResult>(id);
                        if (result.Station != depot || result.Status != DroneStationRequestStatus.Applied) continue;
                        var demand = manager.HasComponent<DroneAutomaticStationRequest>(id)
                            ? manager.GetComponentData<DroneAutomaticStationRequest>(id).DemandTask : Entity.Null;
                        bool moving = manager.HasComponent<DroneStationRelocationRequest>(id);
                        TestContext.WriteLine($"tick={i}, depot {previous}->{count}, {result.Operation}, entity={result.Drone}, demand={demand}, relocation={moving}");
                        Assert.IsFalse(moving);
                        if (result.Operation != DroneStationOperation.ActivateStored) continue;
                        newActor = result.Drone;
                        newTask = demand;
                        Assert.IsTrue(manager.HasComponent<DroneLogisticsTask>(demand));
                        var demandTask = manager.GetComponentData<DroneLogisticsTask>(demand);
                        TestContext.WriteLine($"Demand={demandTask.Kind}, target={demandTask.Target}, relay={charger}, source={depot}, active={active}, main={mainStock}");
                        Assert.AreEqual(charger, demandTask.Target);
                        Assert.AreEqual(DroneLogisticsTaskKindEnum.BuildingDemolition, demandTask.Kind);
                    }
                }
                if (newActor != Entity.Null && useTick == 0 && manager.HasComponent<DroneWorkerAssignment>(newActor))
                {
                    var link = manager.GetComponentData<DroneWorkerAssignment>(newActor).Assignment;
                    if (manager.HasComponent<DroneTaskAssignment>(link))
                    {
                        var assignment = manager.GetComponentData<DroneTaskAssignment>(link);
                        TestContext.WriteLine($"tick={i}, assigned={assignment.Task}, demand={newTask}, source={assignment.Source}, destination={assignment.Destination}");
                        Assert.AreEqual(newTask, assignment.Task);
                        Assert.AreEqual(charger, assignment.Source);
                        Assert.AreEqual(depot, assignment.Destination);
                        useTick = i;
                    }
                }
                previous = count;
                if (i == 1 || i == 360 || i == 1200 || i == 2400)
                {
                    var reservations = manager.GetBuffer<DroneStationReservedSlotElement>(receiver, true);
                    TestContext.WriteLine($"tick={i}, claims={reservations.Length}, active={active}, main={mainStock}, source={count}, chargerAlive={manager.Exists(charger)}, initialActorDocked={manager.HasComponent<DroneDocked>(originalDock)}");
                    foreach (var entry in reservations)
                    {
                        if (entry.TransportWorker != Entity.Null) continue;
                        var member = manager.GetBuffer<DroneStationRelocationMemberElement>(entry.Task, true)[entry.MemberIndex];
                        Assert.AreNotEqual(depot, member.Source);
                    }
                }
            }
            AssertWorldIsValid(running);
            Assert.IsTrue(manager.GetBuffer<DroneStationReservedSlotElement>(receiver).IsEmpty);
            Assert.AreEqual(depot, manager.GetComponentData<DroneDocked>(originalDock).Station);
            Assert.IsFalse(manager.Exists(charger));
            Assert.Greater(useTick, 0);
            Assert.AreEqual(2, CountCargoTypeInStorage(manager, depot, ItemIndex.Iron));
            Assert.AreEqual(51, CountCargoTypeInStorage(manager, receiver, ItemIndex.Drone));
            Assert.AreEqual(15f, manager.GetComponentData<DroneBatteryState>(originalDock).CurrentCharge);
            TestContext.WriteLine($"New actor actually assigned on tick {useTick}");
        }

        if (resume)
        {
            var slot = new GameSaveSlot(folder);
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(GameWorldCapture.Capture(em)).GetAwaiter().GetResult());
            var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
            TestContext.WriteLine("Resume after cancellation, PMSV " + read.SchemaVersion);
            var verification = VerifyRestoredWorld(world, read.Snapshot, mods, Check);
            // 검증 실패도 원본 World의 using을 거쳐 종료한다.
            using (verification as IDisposable)
                while (verification.MoveNext()) yield return verification.Current;
        }
        else Check(world);
    }
}


