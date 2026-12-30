using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class SessionACClaims
{
    [UnityTest]
    public IEnumerator ValidReservations() => Exercise("valid");

    [UnityTest]
    public IEnumerator NegativeSlot() => Exercise("negative");

    [UnityTest]
    public IEnumerator PastLastSlot() => Exercise("past");

    [UnityTest]
    public IEnumerator OrdinarySlot() => Exercise("general");

    [UnityTest]
    public IEnumerator RepeatedMember() => Exercise("duplicate");

    [UnityTest]
    public IEnumerator OtherMember() => Exercise("member");

    [UnityTest]
    public IEnumerator ReplanMissingClaims() => Exercise("absent");

    private static IEnumerator Exercise(string change)
    {
        using var source = CreateWorld("Independent claim checks");
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var em = source.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(em).MainFacility;
        int total = em.GetBuffer<StorageSlotElement>(main, true).Length;
        var cell = em.GetComponentData<GridPosition>(main).Value + new int2(35, 0);
        typeof(DroneStationWorldTests).GetMethod("StartRelocation", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, new object[] { source, cell, true });
        TickUntil(source, () => em.GetBuffer<DroneStationReservedSlotElement>(main).Length == 2);
        var snapshot = GameWorldCapture.Capture(em);
        var mainRow = snapshot.DroneLogistics.Entities.Single(r => r.Id == snapshot.World.MainFacilityId);
        Assert.IsTrue(mainRow.TryGet(out List<DroneStationReservedSlotElement> claims));
        var claim = claims[0];
        Assert.AreNotEqual(Entity.Null, claim.Task);
        Assert.AreNotEqual(claim.MemberIndex, claims[1].MemberIndex);
        switch (change)
        {
            case "negative": claim.SlotIndex = -1; break;
            case "past": claim.SlotIndex = total; break;
            case "general": claim.SlotIndex = 0; break;
            case "member": claim.MemberIndex = 2; break;
            case "duplicate": claims.Add(claim); break;
        }
        claims[0] = claim;
        if (change == "absent") claims.Clear();

        string root = Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), change);
        string mods = Directory.CreateDirectory(Path.Combine(root, "Mods")).FullName;
        var slot = new GameSaveSlot(root);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var copy = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, copy.Status);
        if (change == "valid" || change == "absent")
        {
            yield return VerifyRestoredWorld(source, copy.Snapshot, mods, restored =>
            {
                var manager = restored.EntityManager;
                var receiver = ReadSingleton<GameBootstrapState>(manager).MainFacility;
                var station = At<DroneStation>(manager, cell);
                for (int i = 0; i < 480; i++) Tick(restored, .5f);
                Assert.IsFalse(manager.Exists(station));
                Assert.IsTrue(manager.GetBuffer<DroneStationReservedSlotElement>(receiver).IsEmpty);
                using var workers = manager.CreateEntityQuery(typeof(DroneWorker));
                Assert.AreEqual(2, CountCargoTypeInStorage(manager, receiver, ItemIndex.Drone) + workers.CalculateEntityCount());
                AssertWorldIsValid(restored);
            });
        }
        else
        {
            foreach (bool enabled in new[] { false, true })
            {
                using var candidate = CreateWorld("Refuse malformed claim");
                yield return WaitForPrefabs(candidate);
                candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = enabled;
                var error = Assert.Throws<InvalidDataException>(() => GameWorldRestore.Apply(candidate, copy.Snapshot));
                StringAssert.Contains("슬롯 예약", error.Message);
            }
            var live = em.GetBuffer<DroneStationReservedSlotElement>(main);
            // 캡처에서는 직렬화 ID 대신 살아 있는 원본 작업 ID를 사용한다.
            var old = live[0];
            claim.Task = old.Task;
            if (change == "duplicate") live.Add(old);
            else live[0] = claim;
            var invalid = Assert.Throws<InvalidDataException>(() => GameWorldCapture.Capture(em));
            StringAssert.Contains("슬롯 예약", invalid.Message);
        }
    }
}
