using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class S11EndedOwner
{
    [UnityTest]
    public IEnumerator Release([Values("cancel", "retired", "both", "retry", "disabled", "roster-cancel")] string state)
    {
        using var source = CreateWorld("Station marker cleanup");
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var manager = source.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var cell = manager.GetComponentData<GridPosition>(main).Value + new int2(12, 0);
        SpawnBuilding(manager, TestBuildingIds.DroneStation, cell, DirectionEnum.Up);
        Tick(source);
        var station = At<DroneStation>(manager, cell);
        int slot = manager.GetComponentData<Storage>(station).SlotCount - 1;
        InventoryTestUtility.Add(manager, station, ItemIndex.Drone, slot);
        bool hasRoster = state == "roster-cancel";
        bool cancelled = state == "cancel" || state == "retry" || hasRoster;
        bool both = state == "both" || state == "disabled";
        Entity owner;
        if (cancelled)
        {
            var create = DroneTaskRequestUtility.SubmitCreate(manager, DroneLogisticsTaskKindEnum.BuildingDemolition, station, ItemIndex.None);
            Tick(source);
            Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(manager, create, out var created));
            Assert.AreEqual(DroneTaskRequestStatusEnum.Created, created.Status);
            owner = created.Task;
            if (hasRoster) TickUntil(source, () => manager.GetBuffer<DroneStationReservedSlotElement>(main).Length == 1);
            var cancel = DroneTaskRequestUtility.SubmitCancel(manager, owner);
            Tick(source);
            Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(manager, cancel, out var result));
            Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
            Assert.AreEqual(hasRoster, manager.Exists(owner));
            if (hasRoster) Assert.AreEqual(DroneLogisticsTaskStateEnum.Cancelled, manager.GetComponentData<DroneLogisticsTask>(owner).State);
        }
        else
        {
            // 삭제된 작업의 참조가 빈 참조로 바뀌면 두 해제 Job 모두 이 표식을 지나친다.
            owner = manager.CreateEntity();
            manager.AddComponentData(station, new PreparingStationDemolition { Task = owner, Started = true });
            if (both) manager.AddComponentData(station, new PendingBuildingDemolition { Task = owner });
            manager.DestroyEntity(owner);
            if (state == "disabled") manager.SetEnabled(station, false);
        }
        Assert.AreEqual(owner, manager.GetComponentData<PreparingStationDemolition>(station).Task);
        var file = new GameSaveSlot(Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), "ended-" + state));
        Assert.AreEqual(GameSaveStatusEnum.Success, file.WriteAsync(GameWorldCapture.Capture(manager)).GetAwaiter().GetResult());
        var record = file.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, record.Status);
        using var candidate = CreateWorld("Release on next Command");
        yield return WaitForPrefabs(candidate);
        GameWorldRestore.Apply(candidate, record.Snapshot);
        var em = candidate.EntityManager;
        var restored = Entity.Null;
        using var query = em.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<PreparingStationDemolition>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        using (var rows = query.ToEntityArray(Unity.Collections.Allocator.Temp))
        {
            Assert.AreEqual(1, rows.Length);
            restored = rows[0];
        }
        Assert.AreEqual(cell, em.GetComponentData<GridPosition>(restored).Value);
        var task = em.GetComponentData<PreparingStationDemolition>(restored).Task;
        Assert.AreNotEqual(Entity.Null, task);
        Assert.AreEqual(hasRoster, em.Exists(task));
        if (hasRoster) Assert.AreEqual(DroneLogisticsTaskStateEnum.Cancelled, em.GetComponentData<DroneLogisticsTask>(task).State);
        Assert.AreEqual(both, em.HasComponent<PendingBuildingDemolition>(restored));
        if (both) Assert.AreEqual(task, em.GetComponentData<PendingBuildingDemolition>(restored).Task);
        bool wasDisabled = em.HasComponent<Disabled>(restored);
        candidate.GetExistingSystemManaged<GameBootstrapInitializationSystem>().Enabled = false;
        var initial = candidate.GetExistingSystem<InitialChunkLoadBootstrapSystem>();
        candidate.Unmanaged.ResolveSystemStateRef(initial).Enabled = false;
        using var gate = em.CreateEntityQuery(typeof(GameSessionStartPending));
        em.DestroyEntity(gate.GetSingletonEntity());
        bool retry = state == "retry";
        var next = retry ? DroneTaskRequestUtility.SubmitCreate(em, DroneLogisticsTaskKindEnum.BuildingDemolition, restored, ItemIndex.None) :
            wasDisabled ? Entity.Null : DroneStationRequestUtility.Submit(em, Entity.Null, restored, DroneStationOperation.ActivateStored, slot);
        int ticks = 0;
        candidate.GetExistingSystemManaged<GameSimulationGroup>().TickCompleted += _ => ticks++;
        Tick(candidate);
        bool preparing = em.HasComponent<PreparingStationDemolition>(restored);
        bool pending = em.HasComponent<PendingBuildingDemolition>(restored);
        TestContext.WriteLine($"PMSV {record.SchemaVersion} {state}, disabled={wasDisabled}, tick={ticks}, preparing={preparing}, pending={pending}, stock={CountCargoTypeInStorage(em, restored, ItemIndex.Drone)}");
        Assert.AreEqual(1, ticks);
        Assert.AreEqual(retry, preparing);
        Assert.IsFalse(pending);
        if (retry)
        {
            Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(em, next, out var reply));
            Assert.AreEqual(DroneTaskRequestStatusEnum.Created, reply.Status);
            Assert.AreNotEqual(task, reply.Task);
            Assert.AreEqual(reply.Task, em.GetComponentData<PreparingStationDemolition>(restored).Task);
        }
        else if (!wasDisabled)
        {
            Assert.IsTrue(DroneStationRequestUtility.TryConsumeResult(em, next, out var reply));
            Assert.AreEqual(DroneStationRequestStatus.Applied, reply.Status);
            Assert.AreEqual(0, CountCargoTypeInStorage(em, restored, ItemIndex.Drone));
        }
        GameWorldCapture.Capture(em);
        AssertWorldIsValid(candidate);
    }
}
