using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class S11Pending
{
    [UnityTest]
    public IEnumerator PendingLaunch([Values("stock", "docked", "both")] string pending,
        [Values("clear", "cancel", "cut")] string change) => Observe(pending, change);

    [UnityTest]
    public IEnumerator RelayRecharge([Values("original", "pending")] string pending) => Observe(pending, "relay");

    [UnityTest]
    public IEnumerator ChargingBeforeDeparture([Values("idle", "request", "dockReceipt")] string state) => Observe(state, "invalid");

    private static IEnumerator Observe(string pending, string change)
    {
        using var world = CreateWorld("Station withdrawal before launch");
        string folder = Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), "pending-" + pending + "-" + change);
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
        if (change == "relay")
        {
            int index = em.GetComponentData<DroneStationRelocation>(worker).MemberIndex;
            TickUntil(world, () =>
            {
                var row = em.GetBuffer<DroneStationRelocationMemberElement>(task, true)[index];
                return row.Stage == DroneStationRelocationStageEnum.Charging && row.Request == Entity.Null;
            });
            Assert.AreEqual(relay, em.GetComponentData<DroneDocked>(worker).Station);
            var row = em.GetBuffer<DroneStationRelocationMemberElement>(task, true)[index];
            Assert.IsTrue(row.HasDeparted);
            float start = em.GetComponentData<DroneBatteryState>(worker).CurrentCharge;
            TestContext.WriteLine($"After real flight: charge={start}, departed={row.HasDeparted}");
            Assert.Less(start, 90f);
            if (pending == "pending")
            {
                row.Request = DroneStationRequestUtility.Submit(em, worker, relay, DroneStationOperation.Activate, -1, task, index);
                em.AddComponent<DroneStationRelocationRequest>(row.Request);
                var roster = em.GetBuffer<DroneStationRelocationMemberElement>(task);
                roster[index] = row;
            }
            var transit = new GameSaveSlot(folder);
            Assert.AreEqual(GameSaveStatusEnum.Success, transit.WriteAsync(GameWorldCapture.Capture(em)).GetAwaiter().GetResult());
            var record = transit.ReadWorldAsync().GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, record.Status);
            void CheckCharge(World running)
            {
                var manager = running.EntityManager;
                var depot = At<DroneStation>(manager, sourceCell);
                var owner = manager.GetComponentData<PreparingStationDemolition>(depot).Task;
                var restoredRow = manager.GetBuffer<DroneStationRelocationMemberElement>(owner, true)[index];
                Assert.AreEqual(pending == "pending", manager.HasComponent<DroneStationRequest>(restoredRow.Request));
                Entity drone = restoredRow.Drone;
                Entity charger = At<DroneStation>(manager, relayCell);
                Assert.AreEqual(charger, manager.GetComponentData<DroneDocked>(drone).Station);
                Assert.AreEqual(start, manager.GetComponentData<DroneBatteryState>(drone).CurrentCharge);
                float maximum = ReadSingleton<DroneBatteryConfig>(manager).MaximumCharge;
                for (int tick = 1; tick <= 480; tick++)
                {
                    float before = manager.GetComponentData<DroneBatteryState>(drone).CurrentCharge;
                    Tick(running, .2f);
                    GameDroneSaveValidation.Validate(manager);
                    bool docked = manager.HasComponent<DroneDocked>(drone);
                    if (tick == 1 || !docked)
                        TestContext.WriteLine($"PMSV {record.SchemaVersion} tick={tick}, docked={docked}, charge before={before}");
                    if (!docked)
                    {
                        Assert.AreEqual(maximum, before, "Undocked before charging completed");
                        return;
                    }
                    Assert.AreEqual(charger, manager.GetComponentData<DroneDocked>(drone).Station);
                }
                Assert.Fail("Did not depart after charging");
            }
            var check = VerifyRestoredWorld(world, record.Snapshot, mods, CheckCharge);
            using (check as IDisposable)
                while (check.MoveNext()) yield return check.Current;
            yield break;
        }
        // 아직 전환 결과가 없는 저장 행을 구성한다. 정상 플레이가 이 중간 상태를 저장한다는 전제는 없다.
        for (int i = 0; i < 2; i++)
        {
            var member = em.GetBuffer<DroneStationRelocationMemberElement>(task, true)[i];
            bool stored = member.Drone == Entity.Null;
            if (pending != "both" && stored != (pending == "stock")) continue;
            Assert.AreEqual(DroneStationRelocationStageEnum.WaitingForActivation, member.Stage);
            Assert.AreEqual(Entity.Null, member.Request);
            if (pending == "idle") continue;
            var operation = stored ? DroneStationOperation.ActivateStored : DroneStationOperation.Activate;
            member.Request = DroneStationRequestUtility.Submit(em, member.Drone, station, operation, member.SourceSlotIndex, task, i);
            em.AddComponent<DroneStationRelocationRequest>(member.Request);
            var rows = em.GetBuffer<DroneStationRelocationMemberElement>(task);
            rows[i] = member;
        }
        var slot = new GameSaveSlot(folder);
        var snapshot = GameWorldCapture.Capture(em);
        bool refusedCapture = false;
        if (change == "invalid")
        {
            int index = em.GetComponentData<DroneStationRelocation>(worker).MemberIndex;
            var member = em.GetBuffer<DroneStationRelocationMemberElement>(task, true)[index];
            Assert.IsFalse(member.DepartureCommitted);
            var table = snapshot.DroneLogistics.Entities.Single(r => r.Has<List<DroneStationRelocationMemberElement>>());
            Assert.IsTrue(table.TryGet(out List<DroneStationRelocationMemberElement> rows));
            var saved = rows[index];
            Assert.IsFalse(saved.DepartureCommitted);
            member.Stage = saved.Stage = pending == "dockReceipt" ?
                DroneStationRelocationStageEnum.Travelling : DroneStationRelocationStageEnum.Charging;
            if (pending == "dockReceipt")
            {
                var ticket = snapshot.DroneLogistics.Entities.Single(r => r.Has<DroneStationRelocationRequest>());
                Assert.IsTrue(ticket.TryGet(out DroneStationRequest requestRow));
                var receipt = new DroneStationResult
                {
                    Drone = requestRow.Drone, Station = requestRow.Station, SlotIndex = -1,
                    Operation = DroneStationOperation.Dock, Status = DroneStationRequestStatus.Applied
                };
                ticket.Fields.Remove(typeof(DroneStationRequest));
                ticket.Fields[typeof(DroneStationResult)] = receipt;
                receipt.Drone = worker;
                receipt.Station = station;
                em.RemoveComponent<DroneStationRequest>(member.Request);
                em.RemoveComponent<DroneStationDecision>(member.Request);
                em.AddComponentData(member.Request, receipt);
            }
            rows[index] = saved;
            var roster = em.GetBuffer<DroneStationRelocationMemberElement>(task);
            roster[index] = member;
            try { GameWorldCapture.Capture(em); }
            catch (InvalidDataException error)
            {
                StringAssert.Contains("이관 요청과 멤버", error.Message);
                refusedCapture = true;
            }
        }
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        if (change == "invalid")
        {
            using var candidate = CreateWorld("Uncommitted departure");
            candidate.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Initialize(ContentCatalogLoader.ReadResource, mods);
            yield return WaitForPrefabs(candidate);
            candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
            bool refusedRestore = false;
            try { GameWorldRestore.Apply(candidate, read.Snapshot); }
            catch (InvalidDataException error)
            {
                StringAssert.Contains("이관 요청과 멤버", error.Message);
                refusedRestore = true;
            }
            TestContext.WriteLine($"PMSV {read.SchemaVersion} {pending}: refused capture={refusedCapture}, refused restore={refusedRestore}");
            Assert.IsTrue(refusedCapture && refusedRestore);
            yield break;
        }

        void Check(World restored)
        {
            var manager = restored.EntityManager;
            var from = At<DroneStation>(manager, sourceCell);
            var via = At<DroneStation>(manager, relayCell);
            var receiver = ReadSingleton<GameBootstrapState>(manager).MainFacility;
            var owner = manager.GetComponentData<PreparingStationDemolition>(from).Task;
            var actor = manager.GetBuffer<DockedDroneElement>(from, true)[0].Drone;
            using var requests = manager.CreateEntityQuery(typeof(DroneStationRelocationRequest), typeof(DroneStationRequest));
            Assert.AreEqual(pending == "both" ? 2 : 1, requests.CalculateEntityCount());
            Assert.AreEqual(2, manager.GetBuffer<DroneStationReservedSlotElement>(receiver).Length);
            TestContext.WriteLine($"Restored PMSV {read.SchemaVersion}, {pending}, {change}, outstanding={requests.CalculateEntityCount()}");
            Entity action = change == "cancel" ? DroneTaskRequestUtility.SubmitCancel(manager, owner) :
                change == "cut" ? DroneTaskRequestUtility.SubmitCreate(manager, DroneLogisticsTaskKindEnum.BuildingDemolition, via, ItemIndex.None) :
                Entity.Null;
            int firstStockLaunch = 0, firstUndock = 0, claims = -1;
            using var outcomes = manager.CreateEntityQuery(typeof(DroneStationResult));
            bool automaticReturn = false;
            for (int t = 1; t <= 5; t++)
            {
                Tick(restored, .2f);
                if (t == 1 && action != Entity.Null)
                {
                    Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(manager, action, out var reply));
                    Assert.AreEqual(change == "cancel" ? DroneTaskRequestStatusEnum.Cancelled : DroneTaskRequestStatusEnum.Created, reply.Status);
                }
                int stock = CountCargoTypeInStorage(manager, from, ItemIndex.Drone);
                bool docked = manager.HasComponent<DroneDocked>(actor) && manager.GetComponentData<DroneDocked>(actor).Station == from;
                if (firstStockLaunch == 0 && stock == 0) firstStockLaunch = t;
                if (firstUndock == 0 && !docked) firstUndock = t;
                claims = 0;
                foreach (var reservation in manager.GetBuffer<DroneStationReservedSlotElement>(receiver, true))
                    if (reservation.Task == owner) claims++;
                TestContext.WriteLine($"tick={t}, stock={stock}, docked={docked}, owner claims={claims}, pending={requests.CalculateEntityCount()}");
                using var events = outcomes.ToEntityArray(Unity.Collections.Allocator.Temp);
                foreach (var e in events)
                {
                    var receipt = manager.GetComponentData<DroneStationResult>(e);
                    if (receipt.Station != from) continue;
                    bool relocation = manager.HasComponent<DroneStationRelocationRequest>(e);
                    bool automatic = manager.HasComponent<DroneAutomaticStationRequest>(e);
                    bool linked = manager.HasComponent<DroneStationRelocation>(actor);
                    TestContext.WriteLine($"  {receipt.Operation}/{receipt.Status}, automatic={automatic}, relocation={relocation}, actor linked={linked}");
                    if (change == "cancel" && receipt.Operation == DroneStationOperation.Activate &&
                        receipt.Status == DroneStationRequestStatus.Applied && receipt.Drone == actor)
                    {
                        Assert.IsTrue(automatic);
                        Assert.IsFalse(relocation || linked);
                        Assert.AreEqual(0, claims);
                        Assert.Greater(t, 1);
                        automaticReturn = true;
                    }
                }
                GameDroneSaveValidation.Validate(manager);
            }
            if (change == "clear")
            {
                Assert.Greater(firstStockLaunch, 0);
                Assert.Greater(firstUndock, 0);
            }
            else
            {
                Assert.AreEqual(0, firstStockLaunch, "Stock departure before launch clearance");
                if (change == "cancel")
                {
                    Assert.AreEqual(0, claims);
                    Assert.Greater(firstUndock, 1);
                    Assert.IsTrue(automaticReturn);
                }
                else Assert.AreEqual(0, firstUndock, "Dock departure before launch clearance");
            }
        }

        var verify = VerifyRestoredWorld(world, read.Snapshot, mods, Check);
        using (verify as IDisposable)
            while (verify.MoveNext()) yield return verify.Current;
    }
}
