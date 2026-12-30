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

public sealed class S11PreparationOwner
{
    [UnityTest]
    public IEnumerator ActiveTask([Values("empty", "stock", "foreign", "missing-roster", "confirmed", "missing-request",
        "missing-pending", "other-pending", "early-request", "early-pending", "missing-empty-roster",
        "retry", "cancel-after-launch", "disabled", "old-format")] string variant)
    {
        using var world = CreateWorld("Preparation owner");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var em = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(em).MainFacility;
        var cell = em.GetComponentData<GridPosition>(main).Value + new int2(35, 0);
        bool valid = variant == "empty" || variant == "confirmed" || variant == "retry" ||
            variant == "cancel-after-launch" || variant == "disabled" || variant == "old-format";
        bool confirmation = variant == "confirmed" || variant == "missing-request" ||
            variant == "missing-pending" || variant == "other-pending";
        Entity Request(Entity origin)
        {
            var request = DroneTaskRequestUtility.SubmitCreate(em, DroneLogisticsTaskKindEnum.BuildingDemolition, origin, ItemIndex.None);
            Tick(world);
            Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(em, request, out var result));
            Assert.AreEqual(DroneTaskRequestStatusEnum.Created, result.Status);
            return result.Task;
        }
        Entity task;
        if (variant == "empty")
        {
            SpawnBuilding(em, TestBuildingIds.DroneStation, cell, DirectionEnum.Up);
            Tick(world);
            task = Request(At<DroneStation>(em, cell));
        }
        else
        {
            task = DroneStationWorldTests.StartRelocation(world, cell, false);
        }
        var station = At<DroneStation>(em, cell);
        if (variant != "stock" && variant != "missing-empty-roster")
            TickUntil(world, () => em.GetComponentData<PreparingStationDemolition>(station).Started);
        if (confirmation)
        {
            TickUntil(world, () => em.GetComponentData<DroneLogisticsTask>(task).State == DroneLogisticsTaskStateEnum.ExecutionConfirmed);
            Assert.IsTrue(em.HasComponent<BuildingDemolitionExecutionRequest>(task));
            Assert.AreEqual(task, em.GetComponentData<PendingBuildingDemolition>(station).Task);
        }
        if (variant == "retry" || variant == "cancel-after-launch")
        {
            if (variant == "cancel-after-launch") Tick(world);
            var cancel = DroneTaskRequestUtility.SubmitCancel(em, task);
            Tick(world);
            Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(em, cancel, out var result));
            Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
            if (variant == "retry")
            {
                Tick(world);
                Entity next = Request(station);
                Assert.AreNotEqual(task, next);
            }
        }
        if (variant == "disabled") em.SetEnabled(station, false);
        var snapshot = GameWorldCapture.Capture(em);
        var prepRow = snapshot.DroneLogistics.Entities.Single(r => r.Has<PreparingStationDemolition>());
        Assert.IsTrue(prepRow.TryGet(out PreparingStationDemolition prep));
        var root = snapshot.DroneLogistics.Entities.Single(r => r.Has<List<DroneStationRelocationMemberElement>>());
        Assert.IsTrue(root.TryGet(out List<DroneStationRelocationMemberElement> roster));
        TestContext.WriteLine($"{variant}: started={prep.Started}, roster={roster.Count}, completed={prep.CompletedCount}/{prep.TotalCount}");
        switch (variant)
        {
            case "stock":
                Assert.IsFalse(prep.Started);
                Assert.IsEmpty(roster);
                Assert.AreEqual(2, CountCargoTypeInStorage(em, station, ItemIndex.Drone));
                prep.Started = true;
                prepRow.Fields[typeof(PreparingStationDemolition)] = prep;
                break;
            case "foreign":
                var other = snapshot.DroneLogistics.Entities.Single(r => r.Id == snapshot.World.MainFacilityId);
                Assert.IsFalse(other.Has<PreparingStationDemolition>());
                other.Fields[typeof(PreparingStationDemolition)] = prep;
                break;
            case "missing-empty-roster":
            case "missing-roster": Assert.IsTrue(root.Fields.Remove(typeof(List<DroneStationRelocationMemberElement>))); break;
            case "early-request": root.Fields.Add(typeof(BuildingDemolitionExecutionRequest), new BuildingDemolitionExecutionRequest()); break;
            case "early-pending": prepRow.Fields.Add(typeof(PendingBuildingDemolition), new PendingBuildingDemolition { Task = prep.Task }); break;
            case "missing-request": Assert.IsTrue(root.Fields.Remove(typeof(BuildingDemolitionExecutionRequest))); break;
            case "missing-pending": Assert.IsTrue(prepRow.Fields.Remove(typeof(PendingBuildingDemolition))); break;
            case "other-pending": prepRow.Fields[typeof(PendingBuildingDemolition)] = new PendingBuildingDemolition(); break;
            case "old-format":
                Assert.IsTrue(root.TryGet(out DroneLogisticsTask demolition));
                demolition.RecoveryReason = DroneRecoveryReasonEnum.None;
                root.Fields[typeof(DroneLogisticsTask)] = demolition;
                break;
        }
        var slot = new GameSaveSlot(Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), "owner-" + variant));
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        if (variant == "old-format") Assert.AreEqual(15, read.SchemaVersion);
        using var candidate = CreateWorld("Owner candidate");
        yield return WaitForPrefabs(candidate);
        if (!valid) candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
        bool accepted = false;
        try
        {
            GameWorldRestore.Apply(candidate, read.Snapshot);
            accepted = true;
        }
        catch (InvalidDataException ex)
        {
            TestContext.WriteLine($"PMSV {read.SchemaVersion} rejected: {ex.Message}");
            if (valid) throw;
        }
        if (accepted && (valid || variant == "stock"))
        {
            var restored = candidate.EntityManager;
            using var sourceQuery = restored.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<PreparingStationDemolition>() },
                Options = EntityQueryOptions.IncludeDisabledEntities
            });
            var origin = sourceQuery.GetSingletonEntity();
            Assert.AreEqual(cell, restored.GetComponentData<GridPosition>(origin).Value);
            Assert.AreEqual(variant == "disabled", restored.HasComponent<Disabled>(origin));
            var receiver = ReadSingleton<GameBootstrapState>(restored).MainFacility;
            candidate.GetExistingSystemManaged<GameBootstrapInitializationSystem>().Enabled = false;
            var initial = candidate.GetExistingSystem<InitialChunkLoadBootstrapSystem>();
            candidate.Unmanaged.ResolveSystemStateRef(initial).Enabled = false;
            using var gate = restored.CreateEntityQuery(typeof(GameSessionStartPending));
            restored.DestroyEntity(gate.GetSingletonEntity());
            int ticks = 0;
            candidate.GetExistingSystemManaged<GameSimulationGroup>().TickCompleted += _ => ticks++;
            if (variant == "disabled") restored.SetEnabled(origin, true);
            for (int i = 0; i < 360; ++i)
            {
                Tick(candidate, .5f);
                if (valid) GameDroneSaveValidation.Validate(restored);
            }
            int count = restored.Exists(origin) ? CountCargoTypeInStorage(restored, origin, ItemIndex.Drone) : 0;
            int slots = restored.GetBuffer<DroneStationReservedSlotElement>(receiver).Length;
            TestContext.WriteLine($"PMSV {read.SchemaVersion} after {ticks} ticks: source={restored.Exists(origin)}, stock={count}, slots={slots}");
            Assert.AreEqual(360, ticks);
            if (valid)
            {
                if (variant != "empty") Assert.AreEqual(variant == "cancel-after-launch", restored.Exists(origin));
                Assert.AreEqual(0, slots);
                AssertWorldIsValid(candidate);
            }
        }
        Assert.AreEqual(valid, accepted, variant);
        AssertWorldIsValid(world);
    }
}
