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

public sealed class S11Departures
{
    [UnityTest]
    public IEnumerator TwoUnlaunchedDrones() => Validate("ok");

    [UnityTest]
    public IEnumerator UnlaunchedDroneInGeneralSlot() => Validate("general");

    [UnityTest]
    public IEnumerator UnlaunchedDronePastLastSlot() => Validate("past");

    [UnityTest]
    public IEnumerator TwoUnlaunchedDronesClaimOne() => Validate("duplicate");

    [UnityTest]
    public IEnumerator OtherSource() => Validate("source");

    [UnityTest]
    public IEnumerator UnsettledActivationIsNotASecondWithdrawal() => Validate("launched");

    [UnityTest]
    public IEnumerator UnsettledActivationCannotBeRelabelledAsFailed() => Validate("failed");

    [UnityTest]
    public IEnumerator PendingActivation() => Validate("pending");

    [UnityTest]
    public IEnumerator DisabledActivation() => Validate("disabled");

    [UnityTest]
    public IEnumerator DepartureMarkedCommittedBeforeActivation() => Validate("departed");

    private static IEnumerator Validate(string variant)
    {
        using var source = CreateWorld("Departure inventory");
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var em = source.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(em).MainFacility;
        var cell = em.GetComponentData<GridPosition>(main).Value + new int2(35, 0);
        var task = DroneStationWorldTests.StartRelocation(source, cell, false);
        TickUntil(source, () => em.GetBuffer<DroneStationReservedSlotElement>(main).Length == 2);
        bool launched = variant == "launched" || variant == "failed";
        if (launched) Tick(source);
        bool pending = variant == "pending" || variant == "disabled";
        if (pending)
        {
            var first = em.GetBuffer<DroneStationRelocationMemberElement>(task, true)[0];
            var request = DroneStationRequestUtility.Submit(em, Entity.Null, first.Source, DroneStationOperation.ActivateStored,
                first.SourceSlotIndex, task, 0);
            em.AddComponent<DroneStationRelocationRequest>(request);
            var roster = em.GetBuffer<DroneStationRelocationMemberElement>(task);
            first.Request = request;
            roster[0] = first;
        }
        var snapshot = GameWorldCapture.Capture(em);
        var row = snapshot.DroneLogistics.Entities.Single(r => r.Has<List<DroneStationRelocationMemberElement>>());
        Assert.IsTrue(row.TryGet(out List<DroneStationRelocationMemberElement> members));
        var member = members[0];
        Assert.AreEqual(Entity.Null, member.Drone);
        Assert.AreEqual(launched || pending, member.Request != Entity.Null);
        Assert.AreEqual(DroneStationRelocationStageEnum.WaitingForActivation, member.Stage);
        Assert.AreNotEqual(members[1].SourceSlotIndex, member.SourceSlotIndex);
        Assert.Greater(member.SourceSlotIndex, 0);
        if (variant == "general") member.SourceSlotIndex = 0;
        if (variant == "past") member.SourceSlotIndex = int.MaxValue;
        if (variant == "duplicate") member.SourceSlotIndex = members[1].SourceSlotIndex;
        if (variant == "source") member.Source = member.Destination;
        if (variant == "departed") member.HasDeparted = true;
        if (variant == "disabled")
        {
            var ticket = snapshot.DroneLogistics.Entities.Single(r => r.Has<DroneStationRelocationRequest>() && r.Has<DroneStationRequest>());
            Assert.IsFalse(ticket.Disabled);
            ticket.Disabled = true;
        }
        if (variant == "failed")
        {
            var receipt = snapshot.DroneLogistics.Entities.First(r => r.TryGet<DroneStationResult>(out var result)
                && result.Operation == DroneStationOperation.ActivateStored);
            Assert.IsTrue(receipt.TryGet(out DroneStationResult result));
            Assert.AreEqual(DroneStationRequestStatus.Applied, result.Status);
            result.Status = DroneStationRequestStatus.Rejected;
            result.Drone = Entity.Null;
            receipt.Fields[typeof(DroneStationResult)] = result;
        }
        members[0] = member;
        string folder = Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), "departure-" + variant);
        var slot = new GameSaveSlot(folder);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        using var candidate = CreateWorld("Departure candidate");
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
            int completed = 0, rejections = 0;
            candidate.GetExistingSystemManaged<GameSimulationGroup>().TickCompleted += _ => completed++;
            using var results = manager.CreateEntityQuery(typeof(DroneStationResult), typeof(DroneStationRelocationRequest));
            for (int i = 0; i < 480; i++)
            {
                Tick(candidate, .5f);
                using var receipts = results.ToComponentDataArray<DroneStationResult>(Unity.Collections.Allocator.Temp);
                foreach (var receipt in receipts)
                    if (receipt.Operation == DroneStationOperation.ActivateStored && receipt.Status != DroneStationRequestStatus.Applied)
                        rejections++;
            }
            int count = manager.GetBuffer<DroneStationReservedSlotElement>(receiver).Length;
            TestContext.WriteLine($"{variant} / {completed} ticks / source={manager.Exists(origin)}, claims={count}, failures={rejections}");
            Assert.AreEqual(480, completed);
            if (variant == "ok" || variant == "launched" || variant == "pending")
            {
                Assert.IsFalse(manager.Exists(origin));
                Assert.AreEqual(0, count);
            }
        }
        Assert.AreEqual(variant == "ok" || variant == "launched" || variant == "pending", accepted, variant);
        Assert.IsTrue(em.Exists(task));
        AssertWorldIsValid(source);
    }
}
