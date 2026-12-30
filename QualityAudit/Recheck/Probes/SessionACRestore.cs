using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class SessionACRestore
{
    private static string Folder(string name)
    {
        string directory = Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), name);
        Directory.CreateDirectory(Path.Combine(directory, "Mods"));
        return directory;
    }

    private static GameWorldSnapshot RoundTrip(GameWorldSnapshot snapshot, string folder)
    {
        var slot = new GameSaveSlot(folder);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        TestContext.WriteLine($"PMSV {read.SchemaVersion}, {read.Identity}");
        return read.Snapshot;
    }

    [UnityTest]
    public IEnumerator OriginalReceipt() => Store("original");

    [UnityTest]
    public IEnumerator FailureAfterDeletion() => Store("rejected");

    [UnityTest]
    public IEnumerator MissingDelivery() => Store("missing");

    private static IEnumerator Store(string variant)
    {
        string directory = Folder(variant);
        using var source = CreateWorld("Station receipt");
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var em = source.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(em).MainFacility;
        var cell = em.GetComponentData<GridPosition>(main).Value + new int2(35, 0);
        typeof(DroneStationWorldTests).GetMethod("StartRelocation", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, new object[] { source, cell, true });
        TickUntil(source, () => CountCargoTypeInStorage(em, main, ItemIndex.Drone) > 0);
        AssertWorldIsValid(source);
        var data = GameWorldCapture.Capture(em);
        var receipt = data.DroneLogistics.Entities.First(row => row.TryGet<DroneStationResult>(out var r)
            && r.Operation == DroneStationOperation.Store && r.Status == DroneStationRequestStatus.Applied);
        Assert.IsTrue(receipt.TryGet(out DroneStationResult result));
        var slots = data.Buildings.Single(row => row.Id == data.World.MainFacilityId).Storage.Slots;
        var delivery = slots.Single(s => s.Slot == result.SlotIndex);
        TestContext.WriteLine($"Receipt {result.Operation}/{result.Status}, slot {delivery.Slot}, count {delivery.Quantity}");
        int settled = data.DroneLogistics.Entities.Count(row => row.TryGet<DroneStationResult>(out var r)
            && r.Operation == DroneStationOperation.Store && r.Status == DroneStationRequestStatus.Applied
            && r.Station == result.Station && r.SlotIndex == delivery.Slot);
        TestContext.WriteLine($"Applied receipt count for this slot={settled}");
        Assert.AreEqual(2, settled);
        Assert.AreEqual(settled, delivery.Quantity);
        if (variant == "rejected")
        {
            result.Status = DroneStationRequestStatus.Rejected;
            receipt.Fields[typeof(DroneStationResult)] = result;
        }
        if (variant == "missing")
        {
            if (delivery.Quantity == 1) slots.Remove(delivery);
            else delivery.Quantity--;
        }

        var copy = RoundTrip(data, directory);
        using (var candidate = CreateWorld("Mandatory checks"))
        {
            yield return WaitForPrefabs(candidate);
            candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
            bool refused = false;
            try
            {
                GameWorldRestore.Apply(candidate, copy);
            }
            catch (InvalidDataException e)
            {
                TestContext.WriteLine(e.Message);
                refused = true;
            }
            if (refused)
            {
                Assert.AreNotEqual("original", variant);
                yield break;
            }
        }

        var verification = VerifyRestoredWorld(source, new GameSaveSlot(directory).ReadWorldAsync().GetAwaiter().GetResult().Snapshot,
            Path.Combine(directory, "Mods"), restored =>
        {
            var manager = restored.EntityManager;
            var receiver = ReadSingleton<GameBootstrapState>(manager).MainFacility;
            var station = At<DroneStation>(manager, cell);
            using var workers = manager.CreateEntityQuery(typeof(DroneWorker));
            using var tasks = manager.CreateEntityQuery(typeof(DroneStationRelocationMemberElement));
            void Trace(int tick)
            {
                var rows = manager.GetBuffer<DroneStationReservedSlotElement>(receiver, true);
                string owner = "";
                foreach (var row in rows)
                {
                    if (!manager.HasBuffer<DroneStationRelocationMemberElement>(row.Task)) continue;
                    var roster = manager.GetBuffer<DroneStationRelocationMemberElement>(row.Task, true);
                    if ((uint)row.MemberIndex >= (uint)roster.Length) continue;
                    var member = roster[row.MemberIndex];
                    owner += $" member={row.MemberIndex}, slot={row.SlotIndex}, stage={member.Stage}, drone={member.Drone}, alive={manager.Exists(member.Drone)}, finished={member.Finished}";
                }
                TestContext.WriteLine($"Tick {tick}: live={workers.CalculateEntityCount()}, stored={CountCargoTypeInStorage(manager, receiver, ItemIndex.Drone)}, claims={rows.Length}, rosters={tasks.CalculateEntityCount()}.{owner}");
            }
            Trace(0);
            for (int i = 1; i <= 480; i++)
            {
                Tick(restored, 0.5f);
                if (i <= 4 || i == 480) Trace(i);
            }
            int live = workers.CalculateEntityCount();
            int stored = CountCargoTypeInStorage(manager, receiver, ItemIndex.Drone);
            int remaining = manager.Exists(station) ? CountCargoTypeInStorage(manager, station, ItemIndex.Drone) : 0;
            int claims = manager.GetBuffer<DroneStationReservedSlotElement>(receiver).Length;
            string state = $"480 ticks. Source exists={manager.Exists(station)}, live={live}, stored={stored}, source stock={remaining}, claims={claims}, rosters={tasks.CalculateEntityCount()}";
            TestContext.WriteLine(state);
            AssertWorldIsValid(restored);
            Assert.AreEqual(2, live + stored + remaining, state);
            Assert.IsFalse(manager.Exists(station), state);
            Assert.AreEqual(0, claims, state);
            Assert.AreEqual("original", variant, "Inconsistent receipt was accepted. " + state);
        });
        // 후보 검사 예외가 원본 World를 소유한 이 열거자의 finally까지 전파되도록 진행한다.
        using (verification as IDisposable)
            while (verification.MoveNext()) yield return verification.Current;
    }

    [UnityTest]
    public IEnumerator OriginalPipes() => Pipes(false);

    [UnityTest]
    public IEnumerator SwappedPipes() => Pipes(true);

    private static IEnumerator Pipes(bool swap)
    {
        string directory = Folder(swap ? "swapped" : "pipes");
        using var source = CreateWorld("Disjoint pipe networks");
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var em = source.EntityManager;
        var cell = new int2(50, 50);
        foreach (int x in new[] { 0, 1, 10 })
        {
            SpawnBuilding(em, 11000012, cell + new int2(x, 0), DirectionEnum.Up);
        }
        Tick(source);
        var network = ReadFluidNetwork(em, At<FluidBuilding>(em, cell));
        network.FluidId = 16000001;
        network.Amount = 1.25;
        var snapshot = GameWorldCapture.Capture(em);
        var full = snapshot.Fluids.Networks.Single(row => row.Amount > 0).Members;
        var empty = snapshot.Fluids.Networks.Single(row => row.Amount == 0).Members;
        Assert.AreEqual(2, full.Count);
        Assert.AreEqual(1, empty.Count);
        Assert.AreEqual(full[1].Capacity, empty[0].Capacity);
        if (swap) (full[1], empty[0]) = (empty[0], full[1]);
        var copy = RoundTrip(snapshot, directory);
        using (var candidate = CreateWorld("Check disconnected members"))
        {
            yield return WaitForPrefabs(candidate);
            bool refused = false;
            try
            {
                GameWorldRestore.Apply(candidate, copy);
            }
            catch (InvalidDataException e)
            {
                TestContext.WriteLine(e.Message);
                refused = true;
            }
            if (refused)
            {
                Assert.IsTrue(swap);
                yield break;
            }
        }
        var verification = VerifyRestoredWorld(source, new GameSaveSlot(directory).ReadWorldAsync().GetAwaiter().GetResult().Snapshot,
            Path.Combine(directory, "Mods"), restored =>
        {
            var manager = restored.EntityManager;
            var local = ReadFluidNetwork(manager, At<FluidBuilding>(manager, cell)).Amount;
            var remote = ReadFluidNetwork(manager, At<FluidBuilding>(manager, cell + new int2(10, 0))).Amount;
            string state = $"Restored connected pair={local}, separate pipe={remote}, total={local + remote}";
            TestContext.WriteLine(state);
            AssertWorldIsValid(restored);
            Assert.AreEqual(1.25, local + remote, state);
            Assert.AreEqual(0, remote, state);
        });
        using (verification as IDisposable)
            while (verification.MoveNext()) yield return verification.Current;
    }
}
