using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

public sealed class GameSessionStartViewTests
{
    private static GameWorldSnapshot CreateSlotSnapshot()
    {
        using var world = new World("Slot replacement");
        var manager = world.EntityManager;
        manager.CreateEntity(typeof(DroneBatteryConfig), typeof(DroneCapacityState));
        WorldSequenceUtility.GetOrCreate(manager, new DroneTaskSequence { NextValue = 1 });
        DroneSchedulingUtility.GetOrCreateCandidates(manager);
        return new GameWorldSnapshot
        {
            Research = new SavedResearch(),
            DroneLogistics = GameDroneSave.Capture(manager, new Dictionary<Entity, string>())
        };
    }

    private sealed class RecoveryFiles : System.IDisposable
    {
        public readonly string Root = Path.GetFullPath(Path.Combine(Application.dataPath, "../TestResults/SlotRecovery",
            System.Guid.NewGuid().ToString("N")));
        public readonly GameWorldSnapshot Snapshot = CreateSlotSnapshot();
        public readonly string Primary;
        public readonly byte[] Original;

        public RecoveryFiles()
        {
            string saves = Directory.CreateDirectory(Path.Combine(Root, GameSaveSlot.DirectoryName)).FullName;
            Primary = Path.Combine(saves, GameSaveSlot.PrimaryName);
            using var stream = new MemoryStream();
            GameSaveContainer.Write(stream, Snapshot, System.DateTimeOffset.UtcNow);
            Original = stream.ToArray();
        }

        public string AddPrevious(byte[] data)
        {
            string path = Primary + "." + System.Guid.NewGuid().ToString("N") + ".previous";
            File.WriteAllBytes(path, data);
            return path;
        }

        public void Dispose() => Directory.Delete(Root, true);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RecoveryRestoresIdenticalOriginalsWithoutTrustingThem(bool writeFirst)
    {
        using var files = new RecoveryFiles();
        string first = files.AddPrevious(files.Original);
        string second = writeFirst ? files.AddPrevious(files.Original) : null;
        var slot = new GameSaveSlot(files.Root);
        if (writeFirst)
            Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, slot.WriteAsync(files.Snapshot).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        CollectionAssert.AreEqual(files.Original, File.ReadAllBytes(files.Primary));
        Assert.IsFalse(File.Exists(first));
        if (second != null) Assert.IsFalse(File.Exists(second));
        Assert.IsNull(slot.LastPublishedSave.Identity);
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, slot.WriteAsync(files.Snapshot).GetAwaiter().GetResult());
        Assert.AreEqual(read.Identity, slot.PendingOverwriteDetails.Identity);
        CollectionAssert.AreEqual(files.Original, File.ReadAllBytes(files.Primary));
        if (!writeFirst) slot.ConfirmRestored(read);
        var write = writeFirst ? slot.WriteConfirmedAsync(files.Snapshot) : slot.WriteAsync(files.Snapshot);
        Assert.AreEqual(GameSaveStatusEnum.Success, write.GetAwaiter().GetResult());
        Assert.AreEqual(slot.LastPublishedSave.Identity, slot.ReadWorldAsync().GetAwaiter().GetResult().Identity);
    }

    [TestCase("different")]
    [TestCase("invalid")]
    [TestCase("locked")]
    [TestCase("move")]
    [TestCase("race")]
    public void RecoveryPreservesCandidatesAndReportsWhereToLook(string condition)
    {
        using var files = new RecoveryFiles();
        string first = files.AddPrevious(files.Original);
        byte[] other = { 2, 8, 5 };
        string second = null;
        if (condition == "different")
        {
            using var stream = new MemoryStream();
            GameSaveContainer.Write(stream, files.Snapshot, System.DateTimeOffset.UtcNow.AddDays(-1));
            other = stream.ToArray();
        }
        if (condition is "invalid" or "different") second = files.AddPrevious(other);
        int moves = 0;
        void Restore(string source, string destination)
        {
            moves++;
            if (condition == "move") throw new IOException("Recovery move failed");
            if (condition == "race") File.WriteAllBytes(destination, other);
            File.Move(source, destination);
        }
        using var held = condition == "locked"
            ? File.Open(files.Primary + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None) : null;
        var slot = new GameSaveSlot(files.Root, 1, File.Replace, Restore);
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        var expected = condition == "locked" ? GameSaveStatusEnum.IoError : GameSaveStatusEnum.RecoveryRequired;
        Assert.AreEqual(expected, read.Status);
        if (condition != "race")
        {
            Assert.AreEqual(expected, slot.WriteAsync(files.Snapshot).GetAwaiter().GetResult());
            Assert.IsFalse(File.Exists(files.Primary));
        }
        else CollectionAssert.AreEqual(other, File.ReadAllBytes(files.Primary));
        Assert.AreEqual(condition == "move" ? 2 : condition == "race" ? 1 : 0, moves);
        CollectionAssert.AreEqual(files.Original, File.ReadAllBytes(first));
        if (second != null) CollectionAssert.AreEqual(other, File.ReadAllBytes(second));
        AssertSlotNotice(read, slot, expected);
    }

    private static void AssertSlotNotice(GameWorldReadResult read, GameSaveSlot slot, GameSaveStatusEnum writeStatus)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var owner = new GameObject("Slot recovery notice");
        owner.SetActive(false);
        try
        {
            var view = owner.AddComponent<GameSessionStartView>();
            var type = typeof(GameSessionStartView);
            type.GetField("_slot", hidden).SetValue(view, slot);
            type.GetMethod("SetSlotDetails", hidden).Invoke(view, new object[] { read });
            type.GetField("_writeTask", hidden).SetValue(view, Task.FromResult(writeStatus));
            type.GetMethod("CompleteWrite", hidden).Invoke(view, null);
            string title = (string)type.GetField("_slotTitleText", hidden).GetValue(view);
            string notice = (string)type.GetField(writeStatus == GameSaveStatusEnum.ConfirmOverwrite
                ? "_overwriteSlotSummary" : "_lastSaveResult", hidden).GetValue(view);
            foreach (string text in new[] { title, notice })
            {
                if (writeStatus == GameSaveStatusEnum.IoError)
                {
                    StringAssert.Contains("파일 접근", text);
                    StringAssert.DoesNotContain(".previous", text);
                }
                else if (writeStatus == GameSaveStatusEnum.Incompatible)
                {
                    StringAssert.Contains("버전", text);
                    StringAssert.DoesNotContain("손상", text);
                }
                else
                {
                    StringAssert.Contains("복구", text);
                    StringAssert.Contains("Saves", text);
                    StringAssert.Contains(".previous", text);
                }
            }
        }
        finally
        {
            Object.DestroyImmediate(owner);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RecoveryRefusesChangedCandidatesOrBlockedExternalWrites(bool changeDuplicate)
    {
        using var files = new RecoveryFiles();
        string first = files.AddPrevious(files.Original);
        string second = files.AddPrevious(files.Original);
        using var stream = new MemoryStream();
        GameSaveContainer.Write(stream, files.Snapshot, System.DateTimeOffset.UtcNow.AddDays(-1));
        byte[] changed = stream.ToArray();
        string modified = null;
        bool blocked = false;
        void Copy(FileStream source, FileStream copy)
        {
            source.CopyTo(copy);
            string duplicate = source.Name == first ? second : first;
            modified = changeDuplicate ? duplicate : source.Name;
            // 한 경우에는 외부 동기화가 읽기 잠금을 무시하고 원본을 교체하는 상황을 재현한다.
            if (!changeDuplicate) source.Dispose();
            try
            {
                File.WriteAllBytes(modified, changed);
            }
            catch (IOException) when (changeDuplicate)
            {
                blocked = true;
                throw;
            }
        }
        var slot = new GameSaveSlot(files.Root, 1, File.Replace, copyRecovery: Copy);
        Assert.AreEqual(GameSaveStatusEnum.RecoveryRequired, slot.ReadWorldAsync().GetAwaiter().GetResult().Status);
        Assert.IsNotNull(modified);
        Assert.IsFalse(File.Exists(files.Primary));
        if (blocked)
        {
            CollectionAssert.AreEqual(files.Original, File.ReadAllBytes(first));
            CollectionAssert.AreEqual(files.Original, File.ReadAllBytes(second));
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.CreateSession().ReadWorldAsync().GetAwaiter().GetResult().Status);
            return;
        }
        Assert.AreEqual(GameSaveStatusEnum.RecoveryRequired, slot.CreateSession().ReadWorldAsync().GetAwaiter().GetResult().Status);
        CollectionAssert.AreEqual(modified == first ? changed : files.Original, File.ReadAllBytes(first));
        CollectionAssert.AreEqual(modified == second ? changed : files.Original, File.ReadAllBytes(second));
    }

    [TestCase("space")]
    [TestCase("corruptCopy")]
    [TestCase("changedPrimary")]
    public void RecoveryCopyFailureKeepsOriginalsAndUnrelatedTemporaryFiles(string failure)
    {
        using var files = new RecoveryFiles();
        string first = files.AddPrevious(files.Original);
        string second = files.AddPrevious(files.Original);
        string pending = files.Primary + ".tmp";
        string abandoned = files.Primary + "." + System.Guid.NewGuid().ToString("N") + ".recovery.tmp";
        byte[] other = { 3, 2, 1 };
        File.WriteAllBytes(pending, other);
        File.WriteAllBytes(abandoned, other);
        string created = null;
        void Copy(FileStream source, FileStream copy)
        {
            created = copy.Name;
            if (failure == "changedPrimary") source.CopyTo(copy);
            else copy.WriteByte(1);
            if (failure == "space") throw new IOException("Disk full", unchecked((int)0x80070070));
        }
        void Move(string source, string destination)
        {
            File.Move(source, destination);
            File.WriteAllBytes(destination, other);
        }
        var slot = new GameSaveSlot(files.Root, 1, File.Replace, Move, Copy);
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.RecoveryRequired, read.Status);
        AssertSlotNotice(read, slot, read.Status);
        Assert.IsNotNull(created);
        Assert.IsFalse(File.Exists(created));
        CollectionAssert.AreEqual(files.Original, File.ReadAllBytes(first));
        CollectionAssert.AreEqual(files.Original, File.ReadAllBytes(second));
        CollectionAssert.AreEqual(other, File.ReadAllBytes(pending));
        CollectionAssert.AreEqual(other, File.ReadAllBytes(abandoned));
        if (failure == "changedPrimary")
        {
            CollectionAssert.AreEqual(other, File.ReadAllBytes(files.Primary));
            return;
        }
        Assert.IsFalse(File.Exists(files.Primary));
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.CreateSession().ReadWorldAsync().GetAwaiter().GetResult().Status);
        CollectionAssert.AreEqual(files.Original, File.ReadAllBytes(files.Primary));
        CollectionAssert.AreEqual(other, File.ReadAllBytes(pending));
        CollectionAssert.AreEqual(other, File.ReadAllBytes(abandoned));
    }

#if UNITY_EDITOR_WIN
    [Test]
    public void ReadOnlyPreviousDoesNotFailReadOrWriteAndIsCleanedOnNextRead()
    {
        using var files = new RecoveryFiles();
        File.WriteAllBytes(files.Primary, files.Original);
        string previous = files.AddPrevious(files.Original);
        File.SetAttributes(previous, FileAttributes.ReadOnly);
        var slot = new GameSaveSlot(files.Root);
        try
        {
            var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
            slot.ConfirmRestored(read);
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(files.Snapshot).GetAwaiter().GetResult());
            CollectionAssert.AreEqual(files.Original, File.ReadAllBytes(previous));
        }
        finally
        {
            if (File.Exists(previous)) File.SetAttributes(previous, FileAttributes.Normal);
        }
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.CreateSession().ReadWorldAsync().GetAwaiter().GetResult().Status);
        Assert.IsFalse(File.Exists(previous));
    }
#endif

    [Test]
    public void CorruptPreviousNeedsConsentForTheSameBytesBeforePublishing()
    {
        using var files = new RecoveryFiles();
        byte[] first = { 1, 2, 3 };
        byte[] other = { 4, 5, 6 };
        string previous = files.AddPrevious(first);
        var slot = new GameSaveSlot(files.Root);
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Corrupt, read.Status);
        Assert.IsTrue(read.IsPreviousFile);
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, slot.WriteAsync(files.Snapshot).GetAwaiter().GetResult());
        AssertSlotNotice(read, slot, GameSaveStatusEnum.ConfirmOverwrite);
        Assert.IsFalse(File.Exists(files.Primary));
        CollectionAssert.AreEqual(first, File.ReadAllBytes(previous));
        File.WriteAllBytes(previous, other);
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, slot.WriteConfirmedAsync(files.Snapshot).GetAwaiter().GetResult());
        Assert.AreNotEqual(read.Identity, slot.PendingOverwriteDetails.Identity);
        Assert.IsFalse(File.Exists(files.Primary));
        CollectionAssert.AreEqual(other, File.ReadAllBytes(previous));
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteConfirmedAsync(files.Snapshot).GetAwaiter().GetResult());
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.ReadWorldAsync().GetAwaiter().GetResult().Status);
        Assert.IsFalse(File.Exists(previous));
    }

    private static byte[] BuildContainer(System.Action<BinaryWriter> writeBody, ushort containerVersion = 1)
    {
        // 버전 확인 전에 압축과 컨테이너 해시를 실제 Reader가 먼저 검증한다.
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0x5a474d50u);
        writer.Write(containerVersion);
        long lengthPosition = stream.Position;
        writer.Write(0L);
        long hashPosition = stream.Position;
        writer.Write(new byte[32]);
        long payload = stream.Position;
        using (var gzip = new System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionMode.Compress, true))
        using (var body = new BinaryWriter(gzip))
        {
            writeBody(body);
        }
        stream.Position = lengthPosition;
        writer.Write(stream.Length - payload);
        var hash = typeof(GameSaveContainer).GetMethod("HashContent", BindingFlags.Static | BindingFlags.NonPublic);
        byte[] digest = (byte[])hash.Invoke(null, new object[] { stream });
        stream.Position = hashPosition;
        writer.Write(digest);
        return stream.ToArray();
    }

    private static byte[] DifferentGameVersion(GameWorldSnapshot snapshot, System.DateTimeOffset savedAt, bool changeGenerator)
    {
        return BuildContainer(body =>
        {
            // 제품 Writer의 본문에서 버전 하나만 바꾸고 나머지를 그대로 복사한다.
            using var source = new MemoryStream();
            GameWorldBinarySnapshot.Write(source, snapshot, savedAt);
            source.Position = 0;
            using var reader = new BinaryReader(source);
            body.Write(reader.ReadUInt32());
            body.Write(reader.ReadUInt16());
            body.Write(reader.ReadInt64());
            string version = null;
            new GameSnapshotArchive(reader).Value(ref version);
            int generator = reader.ReadInt32();
            Assert.AreEqual(GameSaveSlot.ContentVersion, version);
            // 이전 생성 버전도 계속 지원하므로 아직 없는 다음 버전으로 바꾼다.
            if (changeGenerator) generator = GameSaveSlot.WorldGeneratorVersion + 1;
            else version += "-other";
            new GameSnapshotArchive(body).Value(ref version);
            body.Write(generator);
            source.CopyTo(body.BaseStream);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DifferentGameVersionBlocksContinueAndRequiresConsentForTheExactFile(bool changeGenerator)
    {
        using var files = new RecoveryFiles();
        var savedAt = System.DateTimeOffset.UtcNow.AddDays(-1);
        byte[] original = DifferentGameVersion(files.Snapshot, savedAt, changeGenerator);
        File.WriteAllBytes(files.Primary, original);
        var slot = new GameSaveSlot(files.Root);
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Incompatible, read.Status);
        Assert.AreEqual(GameWorldBinarySnapshot.CurrentSchemaVersion, read.SchemaVersion);
        Assert.AreEqual(savedAt, read.SavedAtUtc);
        Assert.IsNotNull(read.Identity);
        Assert.IsNull(read.Snapshot);
        Assert.IsTrue(read.IsGameVersionMismatch);
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, slot.WriteAsync(files.Snapshot).GetAwaiter().GetResult());
        Assert.AreEqual(read.Identity, slot.PendingOverwriteDetails.Identity);
        Assert.AreEqual(savedAt, slot.PendingOverwriteDetails.SavedAtUtc);
        Assert.IsTrue(slot.PendingOverwriteDetails.IsGameVersionMismatch);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(files.Primary));

        byte[] changed = DifferentGameVersion(files.Snapshot, savedAt.AddHours(1), changeGenerator);
        File.WriteAllBytes(files.Primary, changed);
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, slot.WriteConfirmedAsync(files.Snapshot).GetAwaiter().GetResult());
        Assert.AreNotEqual(read.Identity, slot.PendingOverwriteDetails.Identity);
        Assert.AreEqual(savedAt.AddHours(1), slot.PendingOverwriteDetails.SavedAtUtc);
        CollectionAssert.AreEqual(changed, File.ReadAllBytes(files.Primary));
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteConfirmedAsync(files.Snapshot).GetAwaiter().GetResult());
        var published = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, published.Status);
        Assert.IsNotNull(published.Snapshot);
        Assert.AreEqual(slot.LastPublishedSave.Identity, published.Identity);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DifferentGameVersionPreservesBytesOnFailedReplacementAndRequiresAnIntactHash(bool changeGenerator)
    {
        using var files = new RecoveryFiles();
        byte[] original = DifferentGameVersion(files.Snapshot, System.DateTimeOffset.UtcNow, changeGenerator);
        File.WriteAllBytes(files.Primary, original);
        int attempts = 0;
        void FailReplacement(string temporary, string primary, string previous)
        {
            attempts++;
            throw new IOException("Replacement failed", unchecked((int)0x80070497));
        }
        var slot = new GameSaveSlot(files.Root, 1, FailReplacement);
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, slot.WriteAsync(files.Snapshot).GetAwaiter().GetResult());
        Assert.AreEqual(GameSaveStatusEnum.IoError, slot.WriteConfirmedAsync(files.Snapshot).GetAwaiter().GetResult());
        Assert.AreEqual(3, attempts);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(files.Primary));

        original[sizeof(uint) + sizeof(ushort) + sizeof(long)] ^= 1;
        File.WriteAllBytes(files.Primary, original);
        var damaged = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Corrupt, damaged.Status);
        Assert.IsFalse(damaged.IsGameVersionMismatch);
        Assert.IsFalse(damaged.HasVerifiedHeader);
        Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, slot.WriteConfirmedAsync(files.Snapshot).GetAwaiter().GetResult());
        Assert.AreEqual(GameSaveStatusEnum.Corrupt, slot.PendingOverwriteDetails.Status);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(files.Primary));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DifferentGameVersionInPreviousRequiresOneCandidateAndConsent(bool multiple)
    {
        using var files = new RecoveryFiles();
        byte[] original = DifferentGameVersion(files.Snapshot, System.DateTimeOffset.UtcNow, false);
        string first = files.AddPrevious(original);
        string second = multiple ? files.AddPrevious(original) : null;
        var slot = new GameSaveSlot(files.Root);
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(multiple ? GameSaveStatusEnum.RecoveryRequired : GameSaveStatusEnum.Incompatible, read.Status);
        Assert.AreEqual(!multiple, read.IsPreviousFile);
        Assert.AreEqual(!multiple, read.IsGameVersionMismatch);
        Assert.AreEqual(multiple ? GameSaveStatusEnum.RecoveryRequired : GameSaveStatusEnum.ConfirmOverwrite,
            slot.WriteAsync(files.Snapshot).GetAwaiter().GetResult());
        Assert.IsFalse(File.Exists(files.Primary));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(first));
        if (multiple)
        {
            Assert.AreEqual(GameSaveStatusEnum.RecoveryRequired, slot.WriteConfirmedAsync(files.Snapshot).GetAwaiter().GetResult());
            Assert.IsFalse(File.Exists(files.Primary));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(first));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(second));
            return;
        }
        Assert.AreEqual(read.Identity, slot.PendingOverwriteDetails.Identity);
        AssertSlotNotice(read, slot, GameSaveStatusEnum.ConfirmOverwrite);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteConfirmedAsync(files.Snapshot).GetAwaiter().GetResult());
        Assert.IsFalse(File.Exists(first));
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.ReadWorldAsync().GetAwaiter().GetResult().Status);
    }

    [TestCase("futureSchema")]
    [TestCase("container")]
    [TestCase("packKind")]
    public void UnsupportedFormatsNeverAuthorizeOverwrite(string kind)
    {
        using var files = new RecoveryFiles();
        byte[] original = BuildContainer(body =>
        {
            if (kind == "container")
            {
                GameWorldBinarySnapshot.Write(body.BaseStream, files.Snapshot, System.DateTimeOffset.UtcNow);
                return;
            }
            if (kind == "futureSchema")
            {
                body.Write(0x56534d50u);
                body.Write((ushort)21);
                return;
            }
            // 검증된 헤더 뒤에서 발생한 팩 종류 불일치도 덮어쓰기 대상에 포함하지 않는다.
            var pack = LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource,
                ModSource.Local("Examples/Mods").Where(row => row.Label is "foundry" or "ironworks"));
            var snapshot = CreateSlotSnapshot();
            snapshot.Packs = pack.Packs;
            using var source = new MemoryStream();
            GameWorldBinarySnapshot.Write(source, snapshot, System.DateTimeOffset.UtcNow);
            source.Position = 0;
            using var reader = new BinaryReader(source);
            body.Write(reader.ReadUInt32());
            Assert.AreEqual(GameWorldBinarySnapshot.PackSchemaVersion, reader.ReadUInt16());
            body.Write(GameWorldBinarySnapshot.WorldPackSchemaVersion);
            source.CopyTo(body.BaseStream);
        }, containerVersion: kind == "container" ? (ushort)3 : (ushort)1);
        File.WriteAllBytes(files.Primary, original);
        var slot = new GameSaveSlot(files.Root);
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Incompatible, read.Status);
        Assert.AreEqual(kind == "packKind", read.HasVerifiedHeader);
        Assert.IsNull(read.Identity);
        Assert.IsFalse(read.IsGameVersionMismatch);
        Assert.AreEqual(GameSaveStatusEnum.Incompatible, slot.WriteAsync(files.Snapshot).GetAwaiter().GetResult());
        AssertSlotNotice(read, slot, GameSaveStatusEnum.Incompatible);
        Assert.AreEqual(GameSaveStatusEnum.Incompatible, slot.WriteConfirmedAsync(files.Snapshot).GetAwaiter().GetResult());
        CollectionAssert.AreEqual(original, File.ReadAllBytes(files.Primary));
    }

    [TestCase(14)]
    [TestCase(21)]
    public void OnlyRetiredSchemaWithVerifiedIdentityAllowsPreviousOverwrite(int schema)
    {
        using var files = new RecoveryFiles();
        byte[] original = BuildContainer(body =>
        {
            body.Write(0x56534d50u);
            body.Write((ushort)schema);
        });
        string previous = files.AddPrevious(original);
        var slot = new GameSaveSlot(files.Root);
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        bool retired = schema == 14;
        Assert.AreEqual(retired ? GameSaveStatusEnum.Incompatible : GameSaveStatusEnum.RecoveryRequired, read.Status);
        Assert.AreEqual(retired, read.IsPreviousFile);
        Assert.AreEqual(retired ? GameSaveStatusEnum.ConfirmOverwrite : GameSaveStatusEnum.RecoveryRequired,
            slot.WriteAsync(files.Snapshot).GetAwaiter().GetResult());
        Assert.IsFalse(File.Exists(files.Primary));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(previous));
        Assert.AreEqual(retired ? GameSaveStatusEnum.Success : GameSaveStatusEnum.RecoveryRequired,
            slot.WriteConfirmedAsync(files.Snapshot).GetAwaiter().GetResult());
        Assert.AreEqual(retired, File.Exists(files.Primary));
        Assert.AreEqual(!retired, File.Exists(previous));
        if (!retired) CollectionAssert.AreEqual(original, File.ReadAllBytes(previous));
    }

    [Test]
    public void CleanupRequiresAValidPrimaryAndOnlyTouchesExactPreviousNames()
    {
        using var files = new RecoveryFiles();
        var slot = new GameSaveSlot(files.Root);
        string previous = files.AddPrevious(files.Original);
        string guid = "0123456789abcdef0123456789abcdef";
        string[] others =
        {
            files.Primary + ".bak", files.Primary + ".invalid.previous", files.Primary + "." + guid.ToUpperInvariant() + ".previous",
            files.Primary + "." + guid + ".previous.bak", files.Primary + "." + new string('a', 32) + ".PREVIOUS",
            files.Primary + "." + guid + "0.previous", files.Primary + "." + guid.Replace('a', 'x') + ".previous"
        };
        foreach (string path in others) File.WriteAllBytes(path, files.Original);
        File.WriteAllBytes(files.Primary, new byte[] { 3, 2, 1 });
        Assert.AreEqual(GameSaveStatusEnum.Corrupt, slot.ReadWorldAsync().GetAwaiter().GetResult().Status);
        CollectionAssert.AreEqual(files.Original, File.ReadAllBytes(previous));
        File.WriteAllBytes(files.Primary, files.Original);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.ReadWorldAsync().GetAwaiter().GetResult().Status);
        Assert.IsFalse(File.Exists(previous));
        File.Delete(files.Primary);
        Assert.AreEqual(GameSaveStatusEnum.Missing, slot.ReadWorldAsync().GetAwaiter().GetResult().Status);
        foreach (string path in others) CollectionAssert.AreEqual(files.Original, File.ReadAllBytes(path));
    }

    [Test]
    public void SummaryRecoversOnlyItsOwnSlotAndDeletionDoesNotReviveAnOldSave()
    {
        using var files = new RecoveryFiles();
        string second = Path.Combine(Path.GetDirectoryName(files.Primary), "slot-02.sav");
        string other = files.AddPrevious(files.Original);
        string previous = second + "." + System.Guid.NewGuid().ToString("N") + ".previous";
        File.WriteAllBytes(previous, files.Original);
        var slot = new GameSaveSlot(files.Root, 2);
        Assert.AreEqual(GameSaveStatusEnum.HeaderOnly, slot.ReadSummaryAsync().GetAwaiter().GetResult().Status);
        CollectionAssert.AreEqual(files.Original, File.ReadAllBytes(second));
        Assert.IsFalse(File.Exists(previous));
        Assert.IsFalse(File.Exists(files.Primary));
        CollectionAssert.AreEqual(files.Original, File.ReadAllBytes(other));

        File.WriteAllBytes(previous, files.Original);
        string fingerprint = slot.ReadDeletionPreviewAsync().GetAwaiter().GetResult().Fingerprint;
        using (File.Open(previous, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.AreEqual(GameSaveStatusEnum.IoError, slot.DeleteConfirmedAsync(fingerprint).GetAwaiter().GetResult());
            CollectionAssert.AreEqual(files.Original, File.ReadAllBytes(second));
        }
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.DeleteConfirmedAsync(fingerprint).GetAwaiter().GetResult());
        Assert.IsFalse(File.Exists(previous));
        Assert.AreEqual(GameSaveStatusEnum.Missing, slot.ReadWorldAsync().GetAwaiter().GetResult().Status);

        // 손상된 본 파일을 지울 때는 아직 복구할 수 있는 원본을 함께 지우지 않는다.
        File.WriteAllBytes(second, new byte[] { 1, 2, 3 });
        File.WriteAllBytes(previous, files.Original);
        fingerprint = slot.ReadDeletionPreviewAsync().GetAwaiter().GetResult().Fingerprint;
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.DeleteConfirmedAsync(fingerprint).GetAwaiter().GetResult());
        CollectionAssert.AreEqual(files.Original, File.ReadAllBytes(previous));
        Assert.AreEqual(GameSaveStatusEnum.HeaderOnly, slot.ReadSummaryAsync().GetAwaiter().GetResult().Status);
        CollectionAssert.AreEqual(files.Original, File.ReadAllBytes(second));
    }

    [TestCase("transient", 3, true)]
    [TestCase("exhausted", 3, false)]
    [TestCase("diskFull", 1, false)]
    [TestCase("access", 1, false)]
    [TestCase("sharing", 1, false)]
    [TestCase("changedOriginal", 1, false)]
    [TestCase("changedTemporary", 1, false)]
    [TestCase("missingTemporary", 1, false)]
    [TestCase("interrupted", 1, false)]
    [TestCase("lockedOriginal", 1, false)]
    [TestCase("published", 1, true)]
    public void ReplacementRetriesOnlyWithBothVerifiedFiles(string failure, int expectedCalls, bool success)
    {
        var snapshot = CreateSlotSnapshot();
        string directory = Path.Combine(Application.dataPath, "../TestResults/Post15Slot", System.Guid.NewGuid().ToString("N"));
        string saves = Directory.CreateDirectory(Path.Combine(directory, GameSaveSlot.DirectoryName)).FullName;
        string path = Path.Combine(saves, GameSaveSlot.PrimaryName);
        byte[] original = { 1, 2, 3 };
        byte[] changed = { 4, 5, 6 };
        int calls = 0;
        int mainThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
        int worker = mainThread;
        FileStream lockedOriginal = null;
        void Replace(string temporary, string primary, string previous)
        {
            calls++;
            worker = System.Threading.Thread.CurrentThread.ManagedThreadId;
            switch (failure)
            {
                case "diskFull": throw new IOException("full", unchecked((int)0x80070070));
                case "access": throw new System.UnauthorizedAccessException();
                case "sharing": throw new IOException("locked", unchecked((int)0x80070020));
                case "changedOriginal": File.WriteAllBytes(primary, changed); break;
                case "changedTemporary": File.WriteAllBytes(temporary, changed); break;
                case "missingTemporary": File.Delete(temporary); break;
                case "interrupted": File.Move(primary, previous); break;
                case "lockedOriginal":
                    File.Move(primary, previous);
                    lockedOriginal = File.Open(previous, FileMode.Open, FileAccess.Read, FileShare.None);
                    break;
                case "published": File.Replace(temporary, primary, previous); break;
                case "transient" when calls == 3:
                    File.Replace(temporary, primary, previous);
                    return;
            }
            throw new IOException("replace", unchecked((int)0x80070497));
        }
        try
        {
            File.WriteAllBytes(path, original);
            var slot = new GameSaveSlot(directory, 1, Replace);
            Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
            Assert.AreEqual(0, calls);
            var result = slot.WriteConfirmedAsync(snapshot).GetAwaiter().GetResult();
            var failedStatus = failure == "lockedOriginal" ? GameSaveStatusEnum.RecoveryRequired : GameSaveStatusEnum.IoError;
            Assert.AreEqual(success ? GameSaveStatusEnum.Success : failedStatus, result);
            Assert.AreEqual(expectedCalls, calls);
            Assert.AreNotEqual(mainThread, worker);
            if (failure == "lockedOriginal")
            {
                lockedOriginal.Dispose();
                var nextSession = slot.CreateSession();
                Assert.IsNull(slot.LastPublishedSave.Identity);
                var remaining = nextSession.ReadWorldAsync().GetAwaiter().GetResult();
                Assert.AreEqual(GameSaveStatusEnum.Corrupt, remaining.Status);
                Assert.IsTrue(remaining.IsPreviousFile);
                Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, nextSession.WriteAsync(snapshot).GetAwaiter().GetResult());
                Assert.AreEqual(remaining.Identity, nextSession.PendingOverwriteDetails.Identity);
                Assert.IsFalse(File.Exists(path));
                CollectionAssert.AreEqual(original, File.ReadAllBytes(Directory.GetFiles(saves, "*.previous").Single()));
                return;
            }
            Assert.IsEmpty(Directory.GetFiles(saves, "*.previous"));
            if (success)
            {
                var published = slot.ReadWorldAsync().GetAwaiter().GetResult();
                Assert.AreEqual(GameSaveStatusEnum.Success, published.Status);
                Assert.AreEqual(published.Identity, slot.LastPublishedSave.Identity);
            }
            else
            {
                Assert.IsNull(slot.LastPublishedSave.Identity);
                CollectionAssert.AreEqual(failure == "changedOriginal" ? changed : original, File.ReadAllBytes(path));
                Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
            }
        }
        finally
        {
            lockedOriginal?.Dispose();
            Directory.Delete(directory, true);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MissingUiReferenceKeepsStartupBlocked(bool hasPanel)
    {
        World previous = World.DefaultGameObjectInjectionWorld;
        using var world = new World("Start without panel");
        var owner = new GameObject("Start view");
        owner.SetActive(false);
        var view = owner.AddComponent<GameSessionStartView>();
        var input = owner.GetComponent<WorldInputController>();
        PanelSettings panel = hasPanel ? ScriptableObject.CreateInstance<PanelSettings>() : null;
        SetReference(view, "_panelSettings", panel);
        var enable = typeof(GameSessionStartView).GetMethod("OnEnable", BindingFlags.Instance | BindingFlags.NonPublic);
        var disable = typeof(GameSessionStartView).GetMethod("OnDisable", BindingFlags.Instance | BindingFlags.NonPublic);
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            LogAssert.Expect(LogType.Error, hasPanel
                ? "시작 화면의 프리팹 SubScene 참조가 필요합니다."
                : "시작 화면의 HUD 패널 설정이 필요합니다.");
            enable.Invoke(view, null);
            using var gate = world.EntityManager.CreateEntityQuery(typeof(GameSessionStartPending));
            Assert.AreEqual(1, gate.CalculateEntityCount());
            Assert.IsTrue(input.IsGameplayStartupBlocked());
            disable.Invoke(view, null);
            Assert.AreEqual(1, gate.CalculateEntityCount());
            Assert.IsTrue(input.IsGameplayStartupBlocked());
            typeof(GameSessionStartView).GetMethod("OnDestroy", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, null);
            Assert.IsTrue(gate.IsEmptyIgnoreFilter);
        }
        finally
        {
            disable.Invoke(view, null);
            World.DefaultGameObjectInjectionWorld = previous;
            Object.DestroyImmediate(owner);
            Object.DestroyImmediate(panel);
        }
    }

    [Test]
    public void TitleSlotRefreshEnablesContinueAfterAReadableSaveAppears()
    {
        World previous = World.DefaultGameObjectInjectionWorld;
        using var world = new World("Title slot refresh");
        var owner = new GameObject("Slot refresh view");
        var view = owner.AddComponent<GameSessionStartView>();
        string directory = PlanetMiner.Tests.BakedV2WorldTestUtility.NewProfilePath();
        string saves = Path.Combine(directory, GameSaveSlot.DirectoryName);
        string slotPath = Path.Combine(saves, GameSaveSlot.PrimaryName);
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        System.Type viewType = typeof(GameSessionStartView);
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            var slot = new GameSaveSlot(directory);
            using var menu = new SessionMenu(view, slot);
            VisualElement root = menu.Root;
            Button refresh = root.Q<Button>("refresh-slot");
            Button continueButton = root.Q<Button>("continue-game");
            Submit(refresh);
            var initialRead = menu.FinishSlotCheck();
            Assert.AreEqual(GameSaveStatusEnum.Missing, initialRead.Status);
            menu.Update();
            Assert.IsFalse(continueButton.enabledSelf);
            Assert.IsTrue(refresh.enabledSelf);
            Assert.IsTrue(root.Q<Button>("new-game").ClassListContains("pm-button--accent"));

            Directory.CreateDirectory(saves);
            using (var file = new FileStream(slotPath, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                var manager = world.EntityManager;
                manager.CreateEntity(typeof(DroneBatteryConfig), typeof(DroneCapacityState));
                WorldSequenceUtility.GetOrCreate(manager, new DroneTaskSequence { NextValue = 1 });
                DroneSchedulingUtility.GetOrCreateCandidates(manager);
                var snapshot = new GameWorldSnapshot
                {
                    Research = new SavedResearch(),
                    DroneLogistics = GameDroneSave.Capture(manager, new Dictionary<Entity, string>())
                };
                GameSaveContainer.Write(file, snapshot, System.DateTimeOffset.UtcNow);
            }
            Submit(refresh);
            Assert.IsFalse(refresh.enabledSelf);
            Assert.IsFalse(root.Q<Button>("slot-list").enabledSelf);
            Assert.IsTrue(root.Q("delete-slot-screen").ClassListContains("pm-hidden"));
            Assert.That(root.Q<Label>("return-warning").text, Does.Contain("확인하고 있습니다"));
            var refreshed = menu.FinishSlotCheck();
            Assert.AreEqual(GameSaveStatusEnum.Success, refreshed.Status);
            menu.Update();
            Assert.IsTrue(continueButton.enabledSelf);
            Assert.IsTrue(refresh.enabledSelf);
            Assert.That(root.Q<Label>("slot-badge").text, Is.EqualTo("이어하기 가능"));
            Assert.That(root.Q<Label>("slot-details").text, Does.Contain("마지막 저장"));
            Assert.That(root.Q<Label>("slot-details").text, Does.Not.Contain("저장 형식"));
            Assert.That(root.Q<Label>("slot-file-metadata").text, Does.Contain("저장 형식"));
            Assert.IsTrue(continueButton.ClassListContains("pm-button--accent"));
            Assert.IsFalse(root.Q<Button>("new-game").ClassListContains("pm-button--accent"));
            Assert.That(root.Q<Label>("return-warning").text, Does.Contain("이번 게임의 진행이 모두"));
            viewType.GetField("_sessionCheckpointIdentity", members).SetValue(view, refreshed.Identity);
            menu.Update();
            Assert.That(root.Q<Label>("return-warning").text, Does.Contain("마지막 저장 이후"));

            Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, slot.WriteAsync(refreshed.Snapshot).GetAwaiter().GetResult());
            Assert.IsNull(slot.LastPublishedSave.Identity);
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteConfirmedAsync(refreshed.Snapshot).GetAwaiter().GetResult());
            GameWorldReadResult published = slot.ReadWorldAsync().GetAwaiter().GetResult();
            Assert.AreEqual(published.Identity, slot.LastPublishedSave.Identity);
            Assert.AreEqual(published.SavedAtUtc, slot.LastPublishedSave.SavedAtUtc);
            viewType.GetField("_writeTask", members).SetValue(view, Task.FromResult(GameSaveStatusEnum.Success));
            menu.Update();
            Assert.That(root.Q<Label>("pause-last-save").text,
                Does.Contain(published.SavedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")));
            menu.FinishSlotCheck();
            menu.Update();

            world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>().Initialize(ContentCatalogLoader.ReadResource);
            var pack = LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource,
                ModSource.Local("Examples/Mods").Where(row => row.Label is "foundry" or "ironworks"));
            published.Snapshot.Packs = pack.Packs;
            using (var file = new FileStream(slotPath, FileMode.Create, FileAccess.ReadWrite))
            {
                GameSaveContainer.Write(file, published.Snapshot, System.DateTimeOffset.UtcNow);
            }
            Submit(refresh);
            menu.FinishSlotCheck();
            menu.Update();
            Assert.IsFalse(continueButton.enabledSelf);
            Assert.That(root.Q<Label>("slot-details").text, Does.Contain("ironworks 1.0.0"));
            Assert.That(root.Q<Label>("slot-details").text, Does.Contain("foundry 1.0.0"));
            Assert.That(root.Q<Label>("slot-file-metadata").text, Does.Contain("저장 형식 16"));

            // 다른 게임 버전은 팩 비교보다 먼저 판정한다. 기존 파일을 유지한 채 확인창을 취소할 수 있다.
            byte[] otherVersion = DifferentGameVersion(published.Snapshot, published.SavedAtUtc, true);
            File.WriteAllBytes(slotPath, otherVersion);
            Submit(refresh);
            menu.FinishSlotCheck();
            menu.Update();
            Assert.IsFalse(continueButton.enabledSelf);
            Assert.That(root.Q<Label>("slot-details").text, Does.Contain("다른 게임 버전").And.Contain("이어할 수 없습니다"));
            Assert.That(root.Q<Label>("slot-file-metadata").text, Does.Contain("저장 형식 16"));
            Assert.That(root.Q<Label>("slot-policy").text, Does.Contain("처음 저장할 때 덮어쓰기를 확인"));
            var pending = slot.WriteAsync(CreateSlotSnapshot());
            Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, pending.GetAwaiter().GetResult());
            viewType.GetField("_writeTask", members).SetValue(view, pending);
            menu.Update();
            var overwrite = root.Q("overwrite-screen");
            Assert.AreSame(overwrite, viewType.GetField("_frontScreen", members).GetValue(view));
            Assert.That(overwrite.Q<Label>("overwrite-slot-details").text, Does.Contain("다른 게임 버전").And.Contain("마지막 저장"));
            Assert.IsTrue(overwrite.Query<Label>().ToList().Any(label => label.text.Contains("복구할 수 없습니다")));
            var cancel = overwrite.Q<Button>("cancel-overwrite");
            Assert.AreSame(cancel, overwrite.Q("overwrite-actions").ElementAt(0));
            Submit(cancel);
            Assert.IsFalse((bool)viewType.GetField("_awaitingOverwrite", members).GetValue(view));
            CollectionAssert.AreEqual(otherVersion, File.ReadAllBytes(slotPath));

            // 팩 본문을 읽기 전 끊긴 파일도 확인한 스키마를 잃지 않는다.
            using (var truncated = new MemoryStream())
            {
                GameWorldBinarySnapshot.Write(truncated, published.Snapshot, published.SavedAtUtc);
                truncated.SetLength(sizeof(uint) + sizeof(ushort) + sizeof(long));
                truncated.Position = 0;
                ushort schema = 0;
                System.DateTimeOffset savedAt = default;
                Assert.Throws<EndOfStreamException>(() => GameWorldBinarySnapshot.Read(truncated, out savedAt, out schema));
                Assert.AreEqual(16, schema);
                var damaged = new GameWorldReadResult(GameSaveStatusEnum.Corrupt, savedAt: savedAt, schemaVersion: schema);
                viewType.GetMethod("SetSlotDetails", members).Invoke(view, new object[] { damaged });
                menu.Update();
                Assert.That(root.Q<Label>("slot-file-metadata").text, Does.Contain("저장 형식 16"));
                Assert.IsFalse(continueButton.enabledSelf);
            }

            File.WriteAllBytes(slotPath, new byte[] { 1, 2, 3 });
            Submit(refresh);
            menu.FinishSlotCheck();
            menu.Update();
            Assert.IsFalse(continueButton.enabledSelf);
            Assert.That(root.Q<Label>("slot-badge").text, Is.EqualTo("손상됨"));
            Assert.That(root.Q<Label>("slot-file-metadata").text, Does.Contain("확인할 수 없습니다"));
            Assert.That(root.Q<Label>("return-warning").text, Does.Contain("이번 게임의 진행이 모두"));
        }
        finally
        {
            Object.DestroyImmediate(owner);
            World.DefaultGameObjectInjectionWorld = previous;
            if (Directory.Exists(saves))
            {
                File.Delete(slotPath);
                File.Delete(slotPath + ".lock");
                File.Delete(slotPath + ".tmp");
                Directory.Delete(saves);
                Directory.Delete(directory);
            }
        }
    }

    [Test]
    public void PendingSaveKeepsGameTicksRunningAndPauseReleasesOwnedGroup()
    {
        World previous = World.DefaultGameObjectInjectionWorld;
        using var world = new World("Session pause and save");
        GameSimulationGroup group = world.CreateSystemManaged<GameSimulationGroup>();
        world.EntityManager.CreateEntity(typeof(GameBootstrapState));
        var owner = new GameObject("Session view");
        var view = owner.AddComponent<GameSessionStartView>();
        const BindingFlags methods = BindingFlags.Instance | BindingFlags.NonPublic;
        System.Type viewType = typeof(GameSessionStartView);
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            using (var menu = new SessionMenu(view, new GameSaveSlot(PlanetMiner.Tests.BakedV2WorldTestUtility.NewProfilePath())))
            {
                var pause = menu.Root.Q<Button>("pause-game");
                Submit(menu.Root.Q<Button>("save-game"));
                Assert.IsFalse(pause.enabledInHierarchy);
                // 차단된 버튼을 우회한 요청도 저장용 틱을 막아서는 안 된다.
                viewType.GetMethod("OpenPause", methods).Invoke(view, null);
                Assert.IsTrue(group.Enabled, "A pending save requires another completed game tick.");

                viewType.GetMethod("StopCapture", methods).Invoke(view, null);
                menu.Update();
                Submit(pause);
                Assert.IsFalse(group.Enabled);
                menu.Disable();
                Assert.IsTrue(group.Enabled, "Disabling the menu must release its pause.");
            }
        }
        finally
        {
            World.DefaultGameObjectInjectionWorld = previous;
            UnityEngine.Object.DestroyImmediate(owner);
        }
    }

    [Test]
    public void WriteFailureAfterFatalPreservesAnEarlierCaptureFailure()
    {
        var owner = new GameObject("Fatal save view");
        owner.SetActive(false);
        var view = owner.AddComponent<GameSessionStartView>();
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        System.Type viewType = typeof(GameSessionStartView);
        FieldInfo writeTask = viewType.GetField("_writeTask", members);
        FieldInfo fatalFailure = viewType.GetField("_fatalSaveFailure", members);
        MethodInfo completeWrite = viewType.GetMethod("CompleteWrite", members);
        try
        {
            viewType.GetField("_fatalMessage", members).SetValue(view, "fatal");
            writeTask.SetValue(view, Task.FromResult(GameSaveStatusEnum.IoError));
            completeWrite.Invoke(view, null);
            Assert.That(fatalFailure.GetValue(view), Does.Contain("파일 접근"));

            fatalFailure.SetValue(view, "캡처를 중단했습니다.");
            writeTask.SetValue(view, Task.FromResult(GameSaveStatusEnum.Incompatible));
            completeWrite.Invoke(view, null);
            Assert.That(fatalFailure.GetValue(view), Is.EqualTo("캡처를 중단했습니다."));
        }
        finally
        {
            Object.DestroyImmediate(owner);
        }
    }

    [Test]
    public void OppositeMovementDraftRequiresExplicitConfirmation()
    {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        System.Type fixtureType = System.Type.GetType(
            "UnityEngine.InputSystem.InputTestFixture, Unity.InputSystem.TestFramework", true);
        object fixture = System.Activator.CreateInstance(fixtureType);
        fixtureType.GetMethod("Setup").Invoke(fixture, null);
        var owner = new GameObject("Settings conflict");
        owner.SetActive(false);
        owner.AddComponent<Camera>().orthographic = true;
        var input = owner.AddComponent<WorldInputController>();
        var bindings = AssetDatabase.LoadAssetAtPath<InputActionAsset>("Assets/InputSystem_Actions.inputactions");
        SetReference(input, "_inputActions", bindings);
        var window = ScriptableObject.CreateInstance<SettingsTestWindow>();
        WorldInputSettingsView view = null;
        try
        {
            owner.SetActive(true);
            if (!input.IsReady)
            {
                typeof(WorldInputController).GetMethod("OnEnable", members).Invoke(input, null);
            }
            // 실제 패널에 연결되어야 Slider가 변경 이벤트를 발행한다.
            window.Show();
            VisualElement root = window.rootVisualElement;
            view = new WorldInputSettingsView(root, input, () => { });
            view.Open(null);
            WorldInputBindingDescriptor up = input.GetRebindableBindings().First(binding =>
                binding.ActionName == "Player/Move" && binding.Name == "up");
            uint revision = input.SettingsRevision;

            Submit(root.Q<Button>("change-" + up.BindingId));
            typeof(WorldInputSettingsView).GetMethod("EndCapture", members).Invoke(view, new object[] { "<Keyboard>/s" });
            Assert.That(root.Q<Label>("controls-conflicts").text, Does.Contain("위 / 아래 이동"));
            root.Q<Slider>("ui-text-scale").value = 1.35f;
            Label preview = root.Q<Label>("ui-scale-preview");
            Assert.That(preview.style.fontSize.value.value, Is.EqualTo(14f * 1.35f).Within(0.01f));

            Submit(root.Q<Button>("apply-controls"));
            Assert.IsFalse(root.Q("controls-confirm-conflicts").ClassListContains("pm-hidden"));
            Assert.AreEqual(revision, input.SettingsRevision);
            Submit(root.Q<Button>("accept-conflicting-controls"));
            Assert.AreEqual(revision + 1, input.SettingsRevision);
            Assert.That(preview.style.fontSize.value.value, Is.EqualTo(14f).Within(0.01f));
            Assert.That(input.GetSettings().BindingOverrides.Single(entry => entry.BindingId == up.BindingId).OverridePath,
                Is.EqualTo("<Keyboard>/s"));
        }
        finally
        {
            view?.Close();
            window.Close();
            if (input.IsReady)
            {
                typeof(WorldInputController).GetMethod("OnDisable", members).Invoke(input, null);
            }
            Object.DestroyImmediate(owner);
            fixtureType.GetMethod("TearDown").Invoke(fixture, null);
        }
    }

    private static void SetReference(Object owner, string property, Object value)
    {
        using var serialized = new SerializedObject(owner);
        serialized.FindProperty(property).objectReferenceValue = value;
        serialized.ApplyModifiedPropertiesWithoutUndo();
    }

    // EditMode에서는 MonoBehaviour의 프레임과 종료 콜백을 직접 구동한다.
    // OnEnable의 사용자 설정 로딩은 건너뛰고 격리된 슬롯을 메뉴 생성 전에 연결한다.
    private sealed class SessionMenu : System.IDisposable
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly GameSessionStartView _view;
        private readonly PanelSettings _panel;
        internal readonly VisualElement Root;
        internal readonly System.Action Update;

        internal SessionMenu(GameSessionStartView view, GameSaveSlot slot)
        {
            _view = view;
            var type = typeof(GameSessionStartView);
            _panel = Object.Instantiate(AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/UI Toolkit/PanelSettings.asset"));
            try
            {
                type.GetMethod("BindWorld", Hidden).Invoke(view, null);
                type.GetField("_slot", Hidden).SetValue(view, slot);
                SetReference(view, "_panelSettings", _panel);
                type.GetField("_input", Hidden).SetValue(view, view.GetComponent<WorldInputController>());
                type.GetMethod("CreateMenu", Hidden).Invoke(view, null);
                Root = view.GetComponentInChildren<UIDocument>().rootVisualElement;
                Update = (System.Action)type.GetMethod("Update", Hidden).CreateDelegate(typeof(System.Action), view);
                Update();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal GameWorldReadResult FinishSlotCheck()
        {
            var check = typeof(GameSessionStartView).GetField("_slotCheck", Hidden).GetValue(_view);
            Assert.IsNotNull(check, "슬롯 조회 요청이 접수되어야 한다.");
            return ((Task<(GameWorldReadResult Slot, string PackError)>)check).GetAwaiter().GetResult().Slot;
        }

        private bool _disabled;

        internal void Disable()
        {
            if (_disabled) return;
            typeof(GameSessionStartView).GetMethod("OnDisable", Hidden).Invoke(_view, null);
            _disabled = true;
        }

        public void Dispose()
        {
            Disable();
            typeof(GameSessionStartView).GetMethod("OnDestroy", Hidden).Invoke(_view, null);
            Object.DestroyImmediate(_panel);
        }
    }

    public sealed class SettingsTestWindow : EditorWindow
    {
    }

    private static void Submit(Button button)
    {
        Assert.IsNotNull(button);
        Assert.IsTrue(button.enabledInHierarchy, button.name);
        using var submit = NavigationSubmitEvent.GetPooled();
        submit.target = button;
        button.SendEvent(submit);
    }

    [Test]
    public void PausedSaveReturnsToPauseAtTheCompletedTickEvenWhenCaptureIsRejected()
    {
        World previous = World.DefaultGameObjectInjectionWorld;
        using var world = new World("Paused save tick");
        var owner = new GameObject("Paused save view");
        var view = owner.AddComponent<GameSessionStartView>();
        var group = world.CreateSystemManaged<GameSimulationGroup>();
        var unrelatedGroup = world.CreateSystemManaged<InitializationSystemGroup>();
        unrelatedGroup.Enabled = false;
        EntityManager manager = world.EntityManager;
        manager.CreateEntity(typeof(GameBootstrapState), typeof(PrefabDatabaseReady));
        manager.CreateEntity(typeof(BuildingConfig), typeof(BuildingConfigElement),
            typeof(BuildingConstructionMaterialElement), typeof(ResearchStatBonuses));
        manager.CreateEntity(typeof(ItemRegistry), typeof(ItemConfigElement));
        manager.CreateEntity(typeof(RecipeRegistry), typeof(RecipeConfigElement),
            typeof(RecipeIngredientElement), typeof(RecipeOutputElement));
        manager.CreateEntity(typeof(ResourceGenerationSettings), typeof(ResourceGenerationConfigElement),
            typeof(FloorGenerationSettings), typeof(FloorBiomeElement), typeof(FloorVariantElement));
        int completedTicks = 0;
        Entity error = Entity.Null;
        group.TickCompleted += entityManager =>
        {
            completedTicks++;
            error = entityManager.CreateEntity(typeof(SimulationFatalError));
        };

        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        System.Type viewType = typeof(GameSessionStartView);
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            using var menu = new SessionMenu(view, new GameSaveSlot(PlanetMiner.Tests.BakedV2WorldTestUtility.NewProfilePath()));
            Submit(menu.Root.Q<Button>("pause-game"));
            Assert.IsFalse(group.Enabled);
            Assert.IsFalse(unrelatedGroup.Enabled);

            Submit(menu.Root.Q<Button>("save-paused-game"));
            Assert.IsTrue(group.Enabled);
            group.Update();
            Assert.AreEqual(1, completedTicks);
            Assert.IsFalse(group.Enabled);
            Assert.IsFalse(unrelatedGroup.Enabled);
            Assert.IsNull(viewType.GetField("_captureGroup", members).GetValue(view));
            Assert.IsNull(viewType.GetField("_writeTask", members).GetValue(view));
            manager.DestroyEntity(error);

            group.Update();
            Assert.AreEqual(1, completedTicks, "The owned game group stays paused after its save tick.");
        }
        finally
        {
            World.DefaultGameObjectInjectionWorld = previous;
            Object.DestroyImmediate(owner);
        }
    }

    [Test]
    public async Task OverwriteSummaryDescribesTheFileAwaitingConsentAndNewSessionKeepsTheTestPath()
    {
        string directory = PlanetMiner.Tests.BakedV2WorldTestUtility.NewProfilePath();
        string saves = Path.Combine(directory, GameSaveSlot.DirectoryName);
        string slotPath = Path.Combine(saves, GameSaveSlot.PrimaryName);
        byte[] firstContents = { 1, 2, 3 };
        byte[] changedContents = { 4, 5, 6 };
        Directory.CreateDirectory(saves);
        try
        {
            File.WriteAllBytes(slotPath, firstContents);
            var slot = new GameSaveSlot(directory).CreateSession();
            Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, await slot.WriteAsync(null));
            Assert.AreEqual(GameSaveStatusEnum.Corrupt, slot.PendingOverwriteDetails.Status);
            Assert.IsFalse(slot.PendingOverwriteDetails.HasVerifiedHeader);
            Assert.That(File.ReadAllBytes(slotPath), Is.EqualTo(firstContents));

            File.WriteAllBytes(slotPath, changedContents);
            Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, await slot.WriteConfirmedAsync(null));
            Assert.AreEqual(GameSaveStatusEnum.Corrupt, slot.PendingOverwriteDetails.Status);
            Assert.That(File.ReadAllBytes(slotPath), Is.EqualTo(changedContents));
        }
        finally
        {
            File.Delete(slotPath);
            File.Delete(slotPath + ".lock");
            File.Delete(slotPath + ".tmp");
            Directory.Delete(saves);
            Directory.Delete(directory);
        }
    }
}
