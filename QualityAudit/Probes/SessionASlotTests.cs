using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class SessionASlotTests
{
    private string _root;
    private string _file;
    private GameWorldSnapshot _snapshot;

    [UnitySetUp]
    public IEnumerator PrepareSlot()
    {
        string evidence = Path.GetFullPath(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"));
        _root = Path.Combine(evidence, TestContext.CurrentContext.Test.MethodName);
        Assert.IsFalse(Directory.Exists(_root));
        Directory.CreateDirectory(_root);
        _file = Path.Combine(_root, GameSaveSlot.DirectoryName, GameSaveSlot.PrimaryName);
        using var world = CreateWorld("Isolated slot");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        Tick(world);
        _snapshot = GameWorldCapture.Capture(world.EntityManager);
    }

    [Test]
    public void ConcurrentSessionsMustReconfirmChangedIdentity()
    {
        var sessions = Enumerable.Range(0, 8).Select(_ => new GameSaveSlot(_root)).ToArray();
        var statuses = Task.WhenAll(sessions.Select(slot => slot.WriteAsync(_snapshot))).GetAwaiter().GetResult();
        Assert.AreEqual(1, statuses.Count(s => s == GameSaveStatusEnum.Success));
        Assert.AreEqual(7, statuses.Count(s => s == GameSaveStatusEnum.ConfirmOverwrite));
        int first = Array.IndexOf(statuses, GameSaveStatusEnum.Success);
        var winner = sessions[first];
        var other = sessions[(first + 1) % sessions.Length];
        // 화면 요약에는 식별값이 없다. 실제 확인 토큰과 사용자가 보는 시각을 따로 대조한다.
        string PendingToken() => (string)typeof(GameSaveSlot).GetField("_pendingOverwriteIdentity",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(other);
        Assert.AreEqual(winner.LastPublishedSave.Identity, PendingToken());
        Assert.AreEqual(winner.LastPublishedSave.SavedAtUtc, other.PendingOverwriteDetails.SavedAtUtc);
        _snapshot.World.PlacementTick++;
        Assert.AreEqual(GameSaveStatusEnum.Success, winner.WriteAsync(_snapshot).GetAwaiter().GetResult());
        byte[] current = File.ReadAllBytes(_file);
        Assert.AreNotEqual(winner.LastPublishedSave.Identity, PendingToken());
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, other.WriteConfirmedAsync(_snapshot).GetAwaiter().GetResult());
        CollectionAssert.AreEqual(current, File.ReadAllBytes(_file));
        Assert.AreEqual(winner.LastPublishedSave.Identity, PendingToken());
        Assert.AreEqual(winner.LastPublishedSave.SavedAtUtc, other.PendingOverwriteDetails.SavedAtUtc);
        Assert.AreEqual(GameSaveStatusEnum.Success, other.WriteConfirmedAsync(_snapshot).GetAwaiter().GetResult());
        Assert.AreEqual(other.LastPublishedSave.Identity, winner.ReadWorldAsync().GetAwaiter().GetResult().Identity);
    }

    [Test]
    public void WriterLockFailureLeavesPrimaryAndAllowsRetry()
    {
        var slot = new GameSaveSlot(_root);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(_snapshot).GetAwaiter().GetResult());
        byte[] primary = File.ReadAllBytes(_file);
        using (File.Open(_file + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.AreEqual(GameSaveStatusEnum.IoError, slot.WriteAsync(_snapshot).GetAwaiter().GetResult());
            CollectionAssert.AreEqual(primary, File.ReadAllBytes(_file));
            Assert.AreEqual(slot.LastPublishedSave.Identity, slot.ReadWorldAsync().GetAwaiter().GetResult().Identity);
        }
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(_snapshot).GetAwaiter().GetResult());
    }

    [Test]
    public void TruncatedPrimaryCannotSilentlyOverwriteOrLoadTemporary()
    {
        var first = new GameSaveSlot(_root);
        Assert.AreEqual(GameSaveStatusEnum.Success, first.WriteAsync(_snapshot).GetAwaiter().GetResult());
        File.Copy(_file, _file + ".tmp");
        using (var stream = File.OpenWrite(_file))
        {
            stream.SetLength(stream.Length / 2);
        }
        var session = new GameSaveSlot(_root);
        var damaged = File.ReadAllBytes(_file);
        Assert.AreEqual(GameSaveStatusEnum.Corrupt, session.ReadWorldAsync().GetAwaiter().GetResult().Status);
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, session.WriteAsync(_snapshot).GetAwaiter().GetResult());
        CollectionAssert.AreEqual(damaged, File.ReadAllBytes(_file));
        Assert.AreEqual(GameSaveStatusEnum.Success, session.WriteConfirmedAsync(_snapshot).GetAwaiter().GetResult());
        Assert.AreEqual(GameSaveStatusEnum.Success, session.ReadWorldAsync().GetAwaiter().GetResult().Status);
        Assert.IsFalse(File.Exists(_file + ".tmp"));
    }
}
