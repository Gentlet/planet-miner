using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class S11SlotAccess
{
    [UnityTest]
    public IEnumerator OverwriteWithAReaderHoldingTheTarget() => Hold(false);

    [UnityTest]
    public IEnumerator OverwriteWithConcurrentWriter() => Hold(true);

    private static IEnumerator Hold(bool writerLock)
    {
        var folder = Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), writerLock ? "WriterLock" : "ReaderLock");
        var primary = Path.Combine(folder, GameSaveSlot.DirectoryName, GameSaveSlot.PrimaryName);
        var slot = new GameSaveSlot(folder);
        var other = new GameSaveSlot(folder);
        using var world = CreateWorld("Slot contention");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var snapshot = GameWorldCapture.Capture(world.EntityManager);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        byte[] original = File.ReadAllBytes(primary);
        var first = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Tick(world);
        var next = GameWorldCapture.Capture(world.EntityManager);
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, other.WriteAsync(next).GetAwaiter().GetResult());
        Assert.AreEqual(first.Identity, other.PendingOverwriteDetails.Identity);
        using (var hold = writerLock ? File.Open(primary + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None) :
            slot.HoldForModMatch())
        {
            var result = other.WriteConfirmedAsync(next).GetAwaiter().GetResult();
            TestContext.WriteLine($"writer lock={writerLock}, confirmed save while locked={result}, temporary exists={File.Exists(primary + ".tmp")}");
            Assert.AreEqual(GameSaveStatusEnum.IoError, result);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(primary));
        }
        // 합의한 파일이 교체되면 잠금 해제 후에도 새 파일에 대한 동의가 필요하다.
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(next).GetAwaiter().GetResult());
        byte[] replacement = File.ReadAllBytes(primary);
        CollectionAssert.AreNotEqual(original, replacement);
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, other.WriteConfirmedAsync(next).GetAwaiter().GetResult());
        CollectionAssert.AreEqual(replacement, File.ReadAllBytes(primary));
        Assert.AreNotEqual(first.Identity, other.PendingOverwriteDetails.Identity);
        Assert.AreEqual(GameSaveStatusEnum.Success, other.WriteConfirmedAsync(next).GetAwaiter().GetResult());
        Assert.IsFalse(File.Exists(primary + ".tmp"));
        var final = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, final.Status);
        Assert.AreEqual(next.World.PlacementTick, final.Snapshot.World.PlacementTick);
        TestContext.WriteLine("Primary intact during lock, replaced by trusted writer, reconfirmed, and read successfully.");
        AssertWorldIsValid(world);
    }
}
