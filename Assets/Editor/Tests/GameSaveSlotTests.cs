using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Threading.Tasks;
using NUnit.Framework;

public sealed class GameSaveSlotTests
{
    private string _persistentPath;
    private string _primary;
    private GameSaveSlot _slot;

    [SetUp]
    public void SetUp()
    {
        _persistentPath = Path.Combine(Path.GetTempPath(), "PlanetMinerSaveTests-" + Guid.NewGuid().ToString("N"));
        _primary = Path.Combine(_persistentPath, GameSaveSlot.DirectoryName, GameSaveSlot.PrimaryName);
        _slot = new GameSaveSlot(_persistentPath);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_persistentPath))
        {
            Directory.Delete(_persistentPath, recursive: true);
        }
    }

    [Test]
    public async Task QueuedReadSeesCommittedWriteWithoutCreatingBackup()
    {
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.WriteAsync(Snapshot(11)));
        byte[] original = File.ReadAllBytes(_primary);
        Assert.AreEqual("PMGZ", System.Text.Encoding.ASCII.GetString(original, 0, 4));
        Assert.AreEqual(0x1f, original[46]);
        Assert.AreEqual(0x8b, original[47]);

        Task<GameSaveStatusEnum> writing = _slot.WriteAsync(Snapshot(22));
        var reading = new GameSaveSlot(_persistentPath).ReadWorldAsync();
        Assert.AreEqual(GameSaveStatusEnum.Success, await writing);
        GameWorldReadResult result = await reading;
        Assert.AreEqual(GameSaveStatusEnum.Success, result.Status);
        Assert.AreEqual(22, result.Snapshot.World.Seed);
        Assert.IsFalse(File.Exists(_primary + ".bak"));
        Assert.IsFalse(File.Exists(_primary + ".tmp"));
    }

    [Test]
    public async Task OldBackupAndTemporaryFileAreNeverLoadCandidates()
    {
        await _slot.WriteAsync(Snapshot(11));
        byte[] original = File.ReadAllBytes(_primary);
        File.Move(_primary, _primary + ".bak");
        File.WriteAllBytes(_primary + ".tmp", original);
        Assert.AreEqual(GameSaveStatusEnum.Missing, (await _slot.ReadWorldAsync()).Status);
        File.WriteAllBytes(_primary, new byte[] { 1 });
        Assert.AreEqual(GameSaveStatusEnum.Corrupt, (await _slot.ReadWorldAsync()).Status);
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, await _slot.WriteAsync(Snapshot(33)));
        File.WriteAllBytes(_primary, new byte[] { 2 });
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, await _slot.WriteConfirmedAsync(Snapshot(33)));
        CollectionAssert.AreEqual(new byte[] { 2 }, File.ReadAllBytes(_primary));
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.WriteConfirmedAsync(Snapshot(33)));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(_primary + ".bak"));
    }

    [Test]
    public async Task IncompatiblePrimaryIsPreserved()
    {
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.WriteAsync(Snapshot(11)));
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.WriteAsync(Snapshot(22)));
        byte[] newer = File.ReadAllBytes(_primary);
        newer[4] = 2;
        UpdateContainerHash(newer);
        File.WriteAllBytes(_primary, newer);

        Assert.AreEqual(GameSaveStatusEnum.Incompatible, (await _slot.ReadWorldAsync()).Status);
        Assert.AreEqual(GameSaveStatusEnum.Incompatible, await _slot.WriteAsync(Snapshot(33)));
        CollectionAssert.AreEqual(newer, File.ReadAllBytes(_primary));
        Assert.IsFalse(File.Exists(_primary + ".bak"));
    }

    [Test]
    public async Task RetiredBinaryRequiresConfirmationBeforeReplacingTheSlot()
    {
        const int headerSize = 46;
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.WriteAsync(Snapshot(11)));
        byte[] current = File.ReadAllBytes(_primary);
        using var body = new MemoryStream();
        using (var input = new GZipStream(new MemoryStream(current, headerSize, current.Length - headerSize), CompressionMode.Decompress))
            input.CopyTo(body);
        body.Position = 4;
        body.WriteByte(3);
        body.Position = 0;

        using var file = new MemoryStream();
        file.Write(current, 0, headerSize);
        using (var compressed = new GZipStream(file, CompressionLevel.Optimal, leaveOpen: true))
            body.CopyTo(compressed);
        file.Position = 6;
        using (var header = new BinaryWriter(file, System.Text.Encoding.UTF8, leaveOpen: true))
            header.Write(file.Length - headerSize);
        byte[] retired = file.ToArray();
        UpdateContainerHash(retired);
        File.WriteAllBytes(_primary, retired);

        Assert.AreEqual(GameSaveStatusEnum.Incompatible, (await _slot.ReadWorldAsync()).Status);
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, await _slot.WriteAsync(Snapshot(22)));
        CollectionAssert.AreEqual(retired, File.ReadAllBytes(_primary));
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.WriteConfirmedAsync(Snapshot(22)));
        Assert.AreEqual(22, (await _slot.ReadWorldAsync()).Snapshot.World.Seed);
    }

    private static void UpdateContainerHash(byte[] container)
    {
        const int hashOffset = 14;
        const int headerSize = hashOffset + 32;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData(container, 0, hashOffset);
        digest.AppendData(container, headerSize, container.Length - headerSize);
        digest.GetHashAndReset().CopyTo(container, hashOffset);
    }

    [Test]
    public async Task TemporaryFileCreationFailurePreservesCurrentSlot()
    {
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.WriteAsync(Snapshot(11)));
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.WriteAsync(Snapshot(22)));
        byte[] primary = File.ReadAllBytes(_primary);

        Directory.CreateDirectory(_primary + ".tmp");
        Assert.AreEqual(GameSaveStatusEnum.IoError, await _slot.WriteAsync(Snapshot(33)));
        CollectionAssert.AreEqual(primary, File.ReadAllBytes(_primary));
        Assert.IsFalse(File.Exists(_primary + ".bak"));
    }

    [Test]
    public async Task InvalidSnapshotCannotReplaceAnySlotFile()
    {
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.WriteAsync(Snapshot(11)));
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.WriteAsync(Snapshot(22)));
        byte[] primary = File.ReadAllBytes(_primary);

        GameWorldSnapshot invalid = Snapshot(33);
        invalid.WorldItems.Add(null);
        Assert.AreEqual(GameSaveStatusEnum.Corrupt, await _slot.WriteAsync(invalid));
        CollectionAssert.AreEqual(primary, File.ReadAllBytes(_primary));
        Assert.IsFalse(File.Exists(_primary + ".bak"));
    }

    [TestCase("generationBlocks")]
    [TestCase("pendingAssignments")]
    [TestCase("pendingTransport")]
    public async Task MissingSchedulingBufferCannotReplaceHealthySlot(string missingBuffer)
    {
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.WriteAsync(Snapshot(11)));
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.WriteAsync(Snapshot(22)));

        GameWorldSnapshot invalid = Snapshot(33);
        var scheduler = invalid.DroneLogistics.Entities[0];
        Type type = missingBuffer switch
        {
            "generationBlocks" => typeof(List<DroneTaskGenerationBlockElement>),
            "pendingAssignments" => typeof(List<DroneTaskPendingPublicationElement>),
            _ => typeof(List<DroneTransportPendingReservationElement>)
        };
        Assert.IsTrue(scheduler.Fields.Remove(type));
        Assert.AreEqual(GameSaveStatusEnum.Corrupt, await _slot.WriteAsync(invalid));
        Assert.AreEqual(22, (await _slot.ReadWorldAsync()).Snapshot.World.Seed);
        Assert.IsFalse(File.Exists(_primary + ".bak"));
    }

    [Test]
    public async Task NewSessionRequiresConsentForTheSameFileBeforeOverwriting()
    {
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.WriteAsync(Snapshot(11)));
        var reopened = new GameSaveSlot(_persistentPath);
        await reopened.ReadWorldAsync();
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, await reopened.WriteAsync(Snapshot(22)));
        Assert.AreEqual(11, (await reopened.ReadWorldAsync()).Snapshot.World.Seed);
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.WriteAsync(Snapshot(33)));
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, await reopened.WriteConfirmedAsync(Snapshot(22)));
        Assert.AreEqual(33, (await reopened.ReadWorldAsync()).Snapshot.World.Seed);
        Assert.AreEqual(GameSaveStatusEnum.Success, await reopened.WriteConfirmedAsync(Snapshot(22)));
        Assert.AreEqual(22, (await reopened.ReadWorldAsync()).Snapshot.World.Seed);
        var resumed = new GameSaveSlot(_persistentPath);
        resumed.ConfirmRestored(await resumed.ReadWorldAsync());
        Assert.AreEqual(GameSaveStatusEnum.Success, await resumed.WriteAsync(Snapshot(44)));
        Assert.IsFalse(File.Exists(_primary + ".bak"));
    }

    [TestCase(4)]
    [TestCase(-8)]
    public async Task ModifiedContainerBytesReportCorrupt(int offset)
    {
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.WriteAsync(Snapshot(11)));
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.WriteAsync(Snapshot(22)));
        byte[] damaged = File.ReadAllBytes(_primary);
        damaged[offset < 0 ? damaged.Length + offset : offset] ^= 0xff;
        File.WriteAllBytes(_primary, damaged);
        Assert.AreEqual(GameSaveStatusEnum.Corrupt, (await _slot.ReadWorldAsync()).Status);
    }

    [Test]
    public async Task ImportRetriesAfterTemporaryWriteFailureWithoutReplacingAnExistingSav()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_primary));
        Directory.CreateDirectory(_primary + ".tmp");
        var source = new GameWorldReadResult(GameSaveStatusEnum.Success, Snapshot(22), savedAt: DateTimeOffset.UnixEpoch);
        Assert.AreEqual(GameSaveStatusEnum.IoError, await _slot.ImportAsync(source));
        Assert.AreEqual(GameSaveStatusEnum.Missing, (await _slot.ReadWorldAsync()).Status);
        Directory.Delete(_primary + ".tmp");
        File.WriteAllBytes(_primary + ".tmp", new byte[] { 1, 2 });
        Assert.AreEqual(GameSaveStatusEnum.Success, await _slot.ImportAsync(source));
        byte[] committed = File.ReadAllBytes(_primary);
        Assert.AreEqual(22, (await _slot.ReadWorldAsync()).Snapshot.World.Seed);
        Assert.AreEqual(GameSaveStatusEnum.AlreadyExists, await _slot.ImportAsync(source));
        CollectionAssert.AreEqual(committed, File.ReadAllBytes(_primary));
        Assert.IsFalse(File.Exists(_primary + ".bak"));
    }

    internal static GameWorldSnapshot Snapshot(uint seed)
    {
        var scheduler = new SavedDroneEntity { Id = "drone-scheduling", Kind = SavedDroneKindEnum.Scheduling };
        scheduler.Fields.Add(typeof(List<DroneTaskGenerationBlockElement>), new List<DroneTaskGenerationBlockElement>());
        scheduler.Fields.Add(typeof(List<DroneTaskPendingPublicationElement>), new List<DroneTaskPendingPublicationElement>());
        scheduler.Fields.Add(typeof(List<DroneTransportPendingReservationElement>), new List<DroneTransportPendingReservationElement>());
        var drones = new SavedDroneWorld();
        drones.Entities.Add(scheduler);
        return new GameWorldSnapshot
        {
            World = new SavedWorld { Seed = seed, MainFacilityId = "main", PlacementTick = 1, NextPlacementReceipt = 1, NextDroneTaskSequence = 1 },
            Research = new SavedResearch(),
            DroneLogistics = drones
        };
    }
}
