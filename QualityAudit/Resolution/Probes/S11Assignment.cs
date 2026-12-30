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

public sealed class S11Assignment
{
    [UnityTest]
    public IEnumerator ClaimingAnOccupiedWorker([Values(false, true)] bool exchange)
    {
        using var source = CreateWorld("Concurrent recovery and station transfer");
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var em = source.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(em).MainFacility;
        var origin = em.GetComponentData<GridPosition>(main).Value;
        var task = DroneStationWorldTests.StartRelocation(source, origin + new int2(35, 0), false);
        TickUntil(source, () => em.GetBuffer<DroneStationReservedSlotElement>(main).Length == 2);
        var loose = CreateLooseItem(source, origin + new int2(0, 10), ItemIndex.Iron);
        var create = DroneTaskRequestUtility.SubmitCreate(em, DroneLogisticsTaskKindEnum.WorldItemRecovery, loose, ItemIndex.Iron);
        Tick(source);
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(em, create, out var result));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, result.Status);
        CreateWorker(source, new float3(origin.x + 5, origin.y + 6, 0));
        using var workerQuery = em.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<DroneWorker>() },
            None = new[] { ComponentType.ReadOnly<DroneStationRelocation>() }
        });
        var worker = workerQuery.GetSingletonEntity();
        for (int i = 0; i < 35 && em.GetComponentData<DroneWorkerAssignment>(worker).Assignment == Entity.Null; ++i) Tick(source);
        var order = em.GetComponentData<DroneWorkerAssignment>(worker);
        Assert.AreNotEqual(Entity.Null, order.Assignment);
        var active = em.GetComponentData<DroneTaskAssignment>(order.Assignment);
        Assert.AreEqual(worker, active.Worker);
        Assert.AreEqual(result.Task, active.Task);
        var incoming = em.GetBuffer<DroneStationRelocationMemberElement>(task, true)[0].Drone;
        Assert.IsTrue(em.HasComponent<DroneStationRelocation>(incoming));
        Assert.AreEqual(Entity.Null, em.GetComponentData<DroneWorkerAssignment>(incoming).Assignment);
        Assert.AreEqual(0, em.GetComponentData<DroneCargoState>(incoming).Quantity);
        Assert.AreEqual(DroneCargoOriginEnum.None, em.GetComponentData<DroneCargoState>(incoming).Origin);
        var snapshot = GameWorldCapture.Capture(em);
        var logistics = snapshot.DroneLogistics;
        var ordinary = logistics.Entities.Single(e => e.Kind == SavedDroneKindEnum.Worker && !e.Has<DroneStationRelocation>());
        Assert.IsTrue(ordinary.TryGet(out DroneWorkerAssignment saved));
        var row = logistics.Entities.Single(e => e.Id == GameDroneSave.ReadReferenceId(logistics, saved.Assignment));
        Assert.IsTrue(row.TryGet(out DroneTaskAssignment assignment));
        Assert.AreEqual(ordinary.Id, GameDroneSave.ReadReferenceId(logistics, assignment.Worker));
        if (exchange)
        {
            var member = logistics.Entities.Single(e =>
                e.TryGet<DroneStationRelocation>(out var link) && link.MemberIndex == 0);
            int index = logistics.References.IndexOf(member.Id);
            Assert.GreaterOrEqual(index, 0);
            assignment.Worker = new Entity { Index = index + 1 };
            row.Fields[typeof(DroneTaskAssignment)] = assignment;
            member.Fields[typeof(DroneWorkerAssignment)] = saved;
            ordinary.Fields[typeof(DroneWorkerAssignment)] = new DroneWorkerAssignment();
            Assert.AreEqual(member.Id, GameDroneSave.ReadReferenceId(logistics, assignment.Worker));
            active.Worker = incoming;
            em.SetComponentData(order.Assignment, active);
            em.SetComponentData(incoming, order);
            em.SetComponentData(worker, new DroneWorkerAssignment());
            var error = Assert.Throws<InvalidDataException>(() => GameWorldCapture.Capture(em));
            StringAssert.Contains("이관 중인 드론에 일반 배정", error.Message);
        }
        var slot = new GameSaveSlot(Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), "assigned-" + exchange));
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        using var candidate = CreateWorld("Restored concurrent recovery");
        yield return WaitForPrefabs(candidate);
        if (exchange)
        {
            candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
            var error = Assert.Throws<InvalidDataException>(() => GameWorldRestore.Apply(candidate, read.Snapshot));
            StringAssert.Contains("이관 중인 드론에 일반 배정", error.Message);
            TestContext.WriteLine($"PMSV {read.SchemaVersion} reciprocal links, relocation worker claimed, capture and restore rejected");
        }
        else
        {
            GameWorldRestore.Apply(candidate, read.Snapshot);
            var restored = candidate.EntityManager;
            using var relocations = restored.CreateEntityQuery(typeof(DroneStationRelocation), typeof(DroneWorker));
            Assert.AreEqual(2, relocations.CalculateEntityCount());
            using var assigned = restored.CreateEntityQuery(typeof(DroneTaskAssignment));
            var job = assigned.GetSingletonEntity();
            var actor = restored.GetComponentData<DroneTaskAssignment>(job).Worker;
            Assert.AreEqual(job, restored.GetComponentData<DroneWorkerAssignment>(actor).Assignment);
            Assert.IsFalse(restored.HasComponent<DroneStationRelocation>(actor));
            GameWorldCapture.Capture(restored);
            TestContext.WriteLine($"PMSV {read.SchemaVersion} two relocations, one separate active worker, recaptured");
        }
    }
}
