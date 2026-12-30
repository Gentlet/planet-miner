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

public sealed class SessionACLiveRelay
{
    [UnityTest]
    public IEnumerator Connected() => Observe(false, false);

    [UnityTest]
    public IEnumerator RelayDemolition() => Observe(true, false);

    [UnityTest]
    public IEnumerator RelayDemolitionWithSave() => Observe(true, true);

    private static IEnumerator Observe(bool cut, bool resume)
    {
        using var world = CreateWorld("Station withdrawal before launch");
        string folder = Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), resume ? "resume" : cut ? "cut" : "connected");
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
        if (!cut)
        {
            int steps = 0;
            while (steps++ < 480 && CountCargoTypeInStorage(em, main, ItemIndex.Drone) < 2) Tick(world, .5f);
            TestContext.WriteLine($"Connected: steps={steps}, main={CountCargoTypeInStorage(em, main, ItemIndex.Drone)}, source alive={em.Exists(station)}, workers={query.CalculateEntityCount()}");
            Assert.AreEqual(2, CountCargoTypeInStorage(em, main, ItemIndex.Drone));
            Assert.IsTrue(em.GetBuffer<DroneStationReservedSlotElement>(main).IsEmpty);
            AssertWorldIsValid(world);
            yield break;
        }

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
            int ObserveState(int tick)
            {
                int claims = 0;
                string status = "";
                var slots = manager.GetBuffer<DroneStationReservedSlotElement>(receiver, true);
                foreach (var claim in slots)
                {
                    if (!manager.HasBuffer<DroneStationRelocationMemberElement>(claim.Task) || claim.MemberIndex < 0) continue;
                    var member = manager.GetBuffer<DroneStationRelocationMemberElement>(claim.Task, true)[claim.MemberIndex];
                    if (member.Source != depot) continue;
                    claims++;
                    if (manager.Exists(member.Drone))
                        status = $"stage={member.Stage}, drone={manager.GetComponentData<LocalTransform>(member.Drone).Position}, charge={manager.GetComponentData<DroneBatteryState>(member.Drone).CurrentCharge}";
                }
                TestContext.WriteLine($"tick={tick}, delta={running.Time.DeltaTime}, source claims={claims}, all main claims={slots.Length}, live={workers.CalculateEntityCount()}, main stock={CountCargoTypeInStorage(manager, receiver, ItemIndex.Drone)}, {status}");
                return claims;
            }
            for (int i = 1; i <= 2400; i++)
            {
                Tick(running, .5f);
                if (i == 1 || i == 360 || i == 1200) ObserveState(i);
            }
            int claims = ObserveState(2400);
            int remaining = CountCargoTypeInStorage(manager, depot, ItemIndex.Drone);
            string trace = $"After 2400 ticks: original claims={claims}, source stock={remaining}, live={workers.CalculateEntityCount()}, main={CountCargoTypeInStorage(manager, receiver, ItemIndex.Drone)}";
            TestContext.WriteLine(trace);
            AssertWorldIsValid(running);
            if (claims != 0)
            {
                var replacement = origin + new int2(96, 0);
                SpawnBuilding(manager, relayType, replacement, DirectionEnum.Up);
                for (int i = 0; i < 560; i++) Tick(running, .5f);
                var bridge = At<DroneStation>(manager, replacement);
                TestContext.WriteLine($"Added an alternate charger, stored={CountCargoTypeInStorage(manager, bridge, ItemIndex.Drone)}");
                Assert.AreEqual(0, ObserveState(2960), "Unsettled after restoring the route");
                AssertWorldIsValid(running);
            }
            Assert.AreEqual(0, claims, trace);
            Assert.AreEqual(1, remaining, trace);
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
