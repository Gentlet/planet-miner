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

public sealed class S11Receipts
{
    [UnityTest]
    public IEnumerator DockControl() => Observe(DroneStationOperation.Dock, false);
    [UnityTest]
    public IEnumerator UnrecordedDock() => Observe(DroneStationOperation.Dock, true);
    [UnityTest]
    public IEnumerator ActivationControl() => Observe(DroneStationOperation.Activate, false);
    [UnityTest]
    public IEnumerator UnrecordedActivation() => Observe(DroneStationOperation.Activate, true);
    [UnityTest]
    public IEnumerator DockedMemberMarkedTravelling() => Observe(DroneStationOperation.Activate, true, "Travelling");
    [UnityTest]
    public IEnumerator DockedMemberMarkedDeparted() => Observe(DroneStationOperation.Activate, true, "Departed");
    [UnityTest]
    public IEnumerator DockedMemberMarkedStored() => Observe(DroneStationOperation.Activate, true, "Stored");
    [UnityTest]
    public IEnumerator DockedMemberCancelControl() => Observe(DroneStationOperation.Activate, false, "Cancel");

    private static IEnumerator Observe(DroneStationOperation operation, bool edit, string mutation = null)
    {
        bool changeStage = mutation != null;
        using var world = CreateWorld("Relocation and docking status");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var origin = manager.GetComponentData<GridPosition>(main).Value;
        var cell = origin + new int2(12, 0);
        Entity task;
        if (operation == DroneStationOperation.Dock)
        {
            task = DroneStationWorldTests.StartRelocation(world, cell, false);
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
        }
        Entity receipt = Entity.Null;
        int observed = 0;
        TickUntil(world, () =>
        {
            GameDroneSaveValidation.Validate(manager);
            observed++;
            if (!manager.HasBuffer<DroneStationRelocationMemberElement>(task)) return false;
            var members = manager.GetBuffer<DroneStationRelocationMemberElement>(task, true);
            if (members.IsEmpty) return false;
            receipt = members[0].Request;
            if (changeStage) return members[0].Stage == DroneStationRelocationStageEnum.WaitingForActivation && receipt == Entity.Null;
            return manager.HasComponent<DroneStationResult>(receipt) &&
                manager.GetComponentData<DroneStationResult>(receipt).Operation == operation;
        });
        var snapshot = GameWorldCapture.Capture(manager);
        if (changeStage)
        {
            var rosterRow = snapshot.DroneLogistics.Entities.Single(r => r.Has<List<DroneStationRelocationMemberElement>>());
            Assert.IsTrue(rosterRow.TryGet(out List<DroneStationRelocationMemberElement> roster));
            var member = roster[0];
            Assert.AreNotEqual(Entity.Null, member.Drone);
            Assert.AreEqual(-1, member.SourceSlotIndex);
            Assert.IsFalse(member.HasDeparted);
            if (mutation == "Travelling") member.Stage = DroneStationRelocationStageEnum.Travelling;
            if (mutation == "Stored") member.SourceSlotIndex = 0;
            if (mutation == "Departed") member.HasDeparted = true;
            roster[0] = member;
        }
        else
        {
            var live = manager.GetComponentData<DroneStationResult>(receipt);
            Assert.AreEqual(DroneStationRequestStatus.Applied, live.Status);
            Assert.AreEqual(operation == DroneStationOperation.Dock, manager.HasComponent<DroneDocked>(live.Drone));
            var row = snapshot.DroneLogistics.Entities.First(r => r.Has<DroneStationRelocationRequest>() &&
                r.TryGet<DroneStationResult>(out var result) && result.Operation == operation);
            Assert.IsTrue(row.TryGet(out DroneStationResult stored));
            Assert.AreEqual(DroneStationRequestStatus.Applied, stored.Status);
            if (edit)
            {
                stored.Status = DroneStationRequestStatus.Rejected;
                row.Fields[typeof(DroneStationResult)] = stored;
            }
        }
        var root = Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), operation + (changeStage ? mutation : edit ? "Edited" : "Live"));
        var slot = new GameSaveSlot(root);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        using var candidate = CreateWorld("Restore before consuming station result");
        yield return WaitForPrefabs(candidate);
        if (edit) candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
        bool accepted = false;
        try
        {
            GameWorldRestore.Apply(candidate, read.Snapshot);
            accepted = true;
        }
        catch (InvalidDataException e)
        {
            TestContext.WriteLine("Restore rejected / " + e.Message);
        }
        TestContext.WriteLine($"{operation}, edited={edit}, accepted={accepted}, checked boundaries including final re-read={observed}");
        if (accepted)
        {
            var em = candidate.EntityManager;
            candidate.GetExistingSystemManaged<GameBootstrapInitializationSystem>().Enabled = false;
            var loader = candidate.GetExistingSystem<InitialChunkLoadBootstrapSystem>();
            candidate.Unmanaged.ResolveSystemStateRef(loader).Enabled = false;
            using var pending = em.CreateEntityQuery(typeof(GameSessionStartPending));
            em.DestroyEntity(pending.GetSingletonEntity());
            bool cancel = mutation == "Stored" || mutation == "Departed" || mutation == "Cancel";
            var from = At<DroneStation>(em, cell);
            Entity request = Entity.Null;
            if (cancel) request = DroneTaskRequestUtility.SubmitCancel(em, em.GetComponentData<PreparingStationDemolition>(from).Task);
            int checkedTicks = 0;
            string invalid = null;
            for (int i = 1; i <= 360; i++)
            {
                Tick(candidate, .2f);
                if (cancel && i == 1)
                {
                    Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(em, request, out var status));
                    Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, status.Status);
                    TestContext.WriteLine("Cancellation accepted / source docks=" + em.GetBuffer<DockedDroneElement>(from).Length);
                }
                try
                {
                    GameDroneSaveValidation.Validate(em);
                    checkedTicks++;
                }
                catch (InvalidDataException e)
                {
                    invalid ??= $"tick {i}, " + e.Message;
                }
            }
            int claims = em.GetBuffer<DroneStationReservedSlotElement>(ReadSingleton<GameBootstrapState>(em).MainFacility).Length;
            if (cancel)
            {
                var receiver = ReadSingleton<GameBootstrapState>(em).MainFacility;
                TestContext.WriteLine($"After cancellation / source docks={em.GetBuffer<DockedDroneElement>(from).Length}, source stock={CountCargoTypeInStorage(em, from, ItemIndex.Drone)}, main stock={CountCargoTypeInStorage(em, receiver, ItemIndex.Drone)}");
            }
            TestContext.WriteLine($"Valid saves={checkedTicks}/360. First invalid={invalid}, claims={claims}");
            if (!edit)
            {
                Assert.AreEqual(360, checkedTicks);
                Assert.AreEqual(0, claims);
                AssertWorldIsValid(candidate);
            }
        }
        Assert.AreEqual(!edit, accepted);
        AssertWorldIsValid(world);
    }
}

