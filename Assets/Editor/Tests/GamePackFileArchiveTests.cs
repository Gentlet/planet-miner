using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Entities;
using UnityEngine;

public sealed class GamePackFileArchiveTests
{
    private static readonly DateTimeOffset Stamp = new(2025, 2, 4, 1, 2, 3, TimeSpan.Zero);

    [TestCase(null, 15)]
    [TestCase("ironworks", 16)]
    [TestCase("foundry", 16)]
    [TestCase("saltworks", 17)]
    [TestCase("volcanic", 17)]
    public void OriginalAndIndexedContainersPreserveWorldBytesAndPackRules(string name, int schema)
    {
        var packs = name == null ? null : Example(name);
        var snapshot = Snapshot(packs);
        byte[] body = WorldBytes(snapshot);
        // 기존 PMSV 본문에는 파일별 지문이 없다. 같은 본문을 v1과 v2 컨테이너에서 비교한다.
        using var original = new MemoryStream(body);
        var old = GameWorldBinarySnapshot.Read(original, out _);
        var legacy = RoundTrip(old, 1, schema);
        var current = RoundTrip(snapshot, name == null ? 1 : 2, schema);
        CollectionAssert.AreEqual(body, WorldBytes(legacy));
        CollectionAssert.AreEqual(body, WorldBytes(current));
        Assert.IsNull(ContentPackSet.Incompatibility(legacy.Packs, current.Packs));
        Assert.IsNull(ContentPackSet.Incompatibility(current.Packs, legacy.Packs));
        if (name == null)
        {
            Assert.IsNull(current.Packs);
            return;
        }
        Assert.IsNull(legacy.Packs.Packs.Single().Files);
        var files = current.Packs.Packs.Single().Files;
        var source = packs.Packs.Single().Files;
        Assert.AreEqual(source.ManifestDigest, files.ManifestDigest);
        CollectionAssert.AreEqual(source.Images, files.Images);
    }

    [Test]
    public void PackSummaryStopsBeforeTheWorldAndCannotValidateATruncatedBody()
    {
        using var source = new MemoryStream(WorldBytes(Snapshot(Example("foundry"))));
        var packs = GameWorldBinarySnapshot.ReadPackSummary(source, out var stamp, out ushort schema);
        Assert.AreEqual(Stamp, stamp);
        Assert.AreEqual(16, schema);
        Assert.Less(source.Position, source.Length);
        source.SetLength(source.Position);
        source.Position = 0;
        var header = GameWorldBinarySnapshot.ReadPackSummary(source, out _, out _);
        Assert.IsNull(ContentPackSet.Incompatibility(packs, header));
        source.Position = 0;
        Assert.Throws<EndOfStreamException>(() => GameWorldBinarySnapshot.Read(source, out _));
    }

    [TestCase("Profile", FileAttributes.Directory, true)]
    [TestCase("Profile/Player", FileAttributes.Directory, true)]
    [TestCase("Saves", FileAttributes.Directory, true)]
    [TestCase("Saves/slot-02.sav", FileAttributes.Archive, false)]
    [TestCase("Saves/slot-02.sav.tmp", FileAttributes.Temporary, false)]
    [TestCase("Saves/slot-02.sav.lock", FileAttributes.Hidden, false)]
    public void LinkedEntryAttributesAreRejectedBeforeOpeningTheSlot(string path, FileAttributes type, bool directory)
    {
        GameSaveSlot.CheckEntryAttributes(path, type, directory);
        Assert.Throws<IOException>(() =>
            GameSaveSlot.CheckEntryAttributes(path, type | FileAttributes.ReparsePoint, directory));
    }

    [TestCase("Saves")]
    [TestCase("Saves/slot-02.sav")]
    [TestCase("Saves/slot-02.sav.tmp")]
    [TestCase("Saves/slot-02.sav.lock")]
    public void InvalidSlotEntriesBlockAllAccessAndPreserveOtherSlots(string entry)
    {
        string root = NewRoot();
        try
        {
            var slot = new GameSaveSlot(root, 2);
            Assert.AreEqual(GameSaveStatusEnum.Missing, slot.ReadWorldAsync().GetAwaiter().GetResult().Status);
            Assert.AreEqual(GameSaveStatusEnum.Missing, slot.ReadSummaryAsync().GetAwaiter().GetResult().Status);
            string path = Path.Combine(root, entry);
            if (entry == "Saves")
            {
                File.WriteAllText(path, "keep");
            }
            else
            {
                Directory.CreateDirectory(path);
            }
            Assert.AreEqual(GameSaveStatusEnum.IoError, slot.ReadWorldAsync().GetAwaiter().GetResult().Status);
            Assert.AreEqual(GameSaveStatusEnum.IoError, slot.ReadSummaryAsync().GetAwaiter().GetResult().Status);
            Assert.Throws<IOException>(() => slot.HoldForActivation());
            Assert.IsNull(slot.ReadDeletionPreviewAsync().GetAwaiter().GetResult().Fingerprint);
            Assert.AreEqual(GameSaveStatusEnum.IoError, slot.DeleteConfirmedAsync("invalid").GetAwaiter().GetResult());
            Assert.AreEqual(GameSaveStatusEnum.IoError, slot.WriteAsync(Snapshot(null)).GetAwaiter().GetResult());
            if (entry == "Saves")
            {
                Assert.AreEqual("keep", File.ReadAllText(path));
            }
            else
            {
                Assert.IsTrue(Directory.Exists(path));
                var other = new GameSaveSlot(root);
                Assert.AreEqual(GameSaveStatusEnum.Success, other.WriteAsync(Snapshot(null)).GetAwaiter().GetResult());
                Assert.AreEqual(GameSaveStatusEnum.Success, other.ReadWorldAsync().GetAwaiter().GetResult().Status);
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    // 음수는 PMGZ 식별자 손상, 나머지는 해시가 유효한 미지원 버전이다.
    [TestCase(-1, GameSaveStatusEnum.Corrupt)]
    [TestCase(0, GameSaveStatusEnum.Incompatible)]
    [TestCase(3, GameSaveStatusEnum.Incompatible)]
    public void DeletionIdentifiesUnreadableFilesByRawBytesAndPreservesSidecars(int version, GameSaveStatusEnum status)
    {
        string root = NewRoot();
        try
        {
            var slot = new GameSaveSlot(root);
            string saves = Directory.CreateDirectory(Path.Combine(root, "Saves")).FullName;
            string path = Path.Combine(saves, "slot-01.sav");
            using var stream = new MemoryStream();
            GameSaveContainer.Write(stream, Snapshot(null), Stamp);
            var bytes = stream.ToArray();
            if (version < 0)
            {
                bytes[0] ^= 1;
            }
            else
            {
                // PMGZ 해시는 버전까지 보호한다. 유효한 미지원 파일과 단순 손상을 구분한다.
                bytes[sizeof(uint)] = (byte)version;
                SealContainer(bytes);
            }
            File.WriteAllBytes(path, bytes);
            var untouched = new[] { "slot-01.json", "slot-01.sav.tmp", "slot-01.sav.old.tmp", "slot-01.sav.bak", "slot-02.sav" };
            foreach (string name in untouched) File.WriteAllText(Path.Combine(saves, name), name);

            var preview = slot.ReadDeletionPreviewAsync().GetAwaiter().GetResult();
            Assert.AreEqual(status, preview.Summary.Status);
            Assert.IsNotEmpty(preview.Fingerprint);
            bytes[sizeof(uint)]++;
            File.WriteAllBytes(path, bytes);
            Assert.AreEqual(GameSaveStatusEnum.Changed, slot.DeleteConfirmedAsync(preview.Fingerprint).GetAwaiter().GetResult());
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
            bytes[sizeof(uint)]--;
            File.WriteAllBytes(path, bytes);
            preview = slot.ReadDeletionPreviewAsync().GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.DeleteConfirmedAsync(preview.Fingerprint).GetAwaiter().GetResult());
            Assert.IsFalse(File.Exists(path));
            foreach (string name in untouched) Assert.AreEqual(name, File.ReadAllText(Path.Combine(saves, name)));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void SealContainer(byte[] bytes)
    {
        const int hashOffset = sizeof(uint) + sizeof(ushort) + sizeof(long);
        using var hash = SHA256.Create();
        var content = bytes.Take(hashOffset).Concat(bytes.Skip(hashOffset + 32)).ToArray();
        hash.ComputeHash(content).CopyTo(bytes, hashOffset);
    }

    [Test]
    public void DeletionKeepsTheVerifiedTimestampWhenTheRemainingHeaderIsTruncated()
    {
        string root = NewRoot();
        try
        {
            var slot = new GameSaveSlot(root);
            string saves = Directory.CreateDirectory(Path.Combine(root, "Saves")).FullName;
            string path = Path.Combine(saves, "slot-01.sav");
            byte[] world = WorldBytes(Snapshot(null));
            using var compressed = new MemoryStream();
            using (var gzip = new GZipStream(compressed, CompressionMode.Compress, leaveOpen: true))
            {
                gzip.Write(world, 0, sizeof(uint) + sizeof(ushort) + sizeof(long));
            }
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(0x5a474d50u);
            writer.Write((ushort)1);
            writer.Write(compressed.Length);
            writer.Write(new byte[32]);
            writer.Write(compressed.ToArray());
            byte[] bytes = stream.ToArray();
            SealContainer(bytes);
            File.WriteAllBytes(path, bytes);

            var preview = slot.ReadDeletionPreviewAsync().GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Corrupt, preview.Summary.Status);
            Assert.AreEqual(Stamp, preview.Summary.SavedAtUtc);
            Assert.IsTrue(preview.Summary.HasVerifiedHeader);
            Assert.IsNull(preview.Summary.Packs);
            Assert.IsNotEmpty(preview.Fingerprint);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Test]
    public void DeletionDoesNotAcceptRestoreOrOverwriteConsentAndClearsTrustedSave()
    {
        string root = NewRoot();
        try
        {
            var slot = new GameSaveSlot(root);
            var snapshot = Snapshot(null);
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
            string path = Path.Combine(root, "Saves", "slot-01.sav");
            byte[] bytes = File.ReadAllBytes(path);
            var other = slot.CreateSession();
            Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, other.WriteAsync(snapshot).GetAwaiter().GetResult());
            Assert.AreEqual(GameSaveStatusEnum.Changed, other.DeleteConfirmedAsync(null).GetAwaiter().GetResult());
            var restored = slot.ReadWorldAsync().GetAwaiter().GetResult();
            slot.ConfirmRestored(restored);
            Assert.AreEqual(GameSaveStatusEnum.Changed, slot.DeleteConfirmedAsync(restored.Identity).GetAwaiter().GetResult());
            var preview = slot.ReadDeletionPreviewAsync().GetAwaiter().GetResult();
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.IsNull(slot.ReadDeletionPreviewAsync().GetAwaiter().GetResult().Fingerprint);
                Assert.AreEqual(GameSaveStatusEnum.IoError, slot.DeleteConfirmedAsync(preview.Fingerprint).GetAwaiter().GetResult());
            }
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.DeleteConfirmedAsync(preview.Fingerprint).GetAwaiter().GetResult());
            Assert.IsNull(slot.LastPublishedSave.Identity);
            File.WriteAllBytes(path, bytes);
            Assert.AreEqual(GameSaveStatusEnum.ConfirmOverwrite, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Test]
    public void ExistingTemporaryFileIsNeverTruncatedOrReused()
    {
        string root = NewRoot();
        try
        {
            var slot = new GameSaveSlot(root);
            string saves = Directory.CreateDirectory(Path.Combine(root, "Saves")).FullName;
            string previous = Path.Combine(saves, "slot-01.sav.tmp");
            File.WriteAllText(previous, "keep");
            var snapshot = Snapshot(null);
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
            Assert.AreEqual("keep", File.ReadAllText(previous));
            CollectionAssert.AreEqual(new[] { previous }, Directory.GetFiles(saves, "*.tmp"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static string NewRoot() => Directory.CreateDirectory(Path.GetFullPath(Path.Combine(Application.dataPath,
        "..", "Library", "PackFileArchiveTests", Guid.NewGuid().ToString("N")))).FullName;

    [Test]
    public void ChangedPngAndManifestAreNamedAndDoNotAuthorizeOverwrite()
    {
        string root = NewRoot();
        string mods = Path.Combine(root, "Mods");
        string folder = Directory.CreateDirectory(Path.Combine(mods, "foundry")).FullName;
        string savePath = Path.Combine(root, "Saves", "slot-02.sav");
        var slot = new GameSaveSlot(root, 2);
        try
        {
            foreach (string source in Directory.GetFiles("Examples/Mods/foundry"))
            {
                File.Copy(source, Path.Combine(folder, Path.GetFileName(source)));
            }
            ContentPackSet Load() => LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource, ModSource.Local(mods)).Packs;
            var snapshot = Snapshot(Load());
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
            byte[] original = File.ReadAllBytes(savePath);
            var saved = slot.ReadWorldAsync().GetAwaiter().GetResult().Packs;
            Assert.IsNull(ModSelection.CheckInstalled(mods, saved));
            File.Copy(Path.Combine(folder, "brass.png"), Path.Combine(folder, "zinc.png"), true);
            var imageChange = Load();
            CollectionAssert.AreEqual(new[] { "PNG 변경 / zinc.png" },
                ContentPackSet.DescribeFileChanges(saved.Packs.Single(), imageChange.Packs.Single()));
            StringAssert.Contains("zinc.png", ModSelection.CheckInstalled(mods, saved));
            snapshot.Packs = imageChange;
            Assert.AreEqual(GameSaveStatusEnum.Incompatible, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
            StringAssert.Contains("zinc.png", slot.PackMismatch);
            var manifestPath = Path.Combine(folder, "manifest.json");
            var manifest = JObject.Parse(File.ReadAllText(manifestPath));
            manifest["items"][1]["texture"] = "ingot.png";
            File.Copy(Path.Combine(folder, "brass.png"), Path.Combine(folder, "ingot.png"));
            File.WriteAllText(manifestPath, manifest.ToString());
            var changed = Load();
            CollectionAssert.AreEquivalent(new[] { "manifest.json 변경", "PNG 참조 추가 / ingot.png",
                "PNG 참조 제거 / brass.png", "PNG 변경 / zinc.png" },
                ContentPackSet.DescribeFileChanges(saved.Packs.Single(), changed.Packs.Single()));
            StringAssert.Contains("manifest.json", ContentPackSet.Incompatibility(saved, changed));
            using var oldBytes = new MemoryStream(WorldBytes(snapshot));
            var old = GameWorldBinarySnapshot.Read(oldBytes, out _);
            StringAssert.Contains("파일별 지문 기록 없음", ContentPackSet.Incompatibility(old.Packs, changed));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(savePath));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Test]
    public void RepeatedAndNestedTextureReferencesKeepDeclaredDigestOrder()
    {
        const string folder = "Examples/Mods/foundry";
        var reader = new PackImageReader();
        string Expected(JObject data, params string[] names)
        {
            string text = data.ToString(Formatting.None) + string.Concat(names.Select(name =>
                "\n" + PackImageReader.Digest(File.ReadAllBytes(Path.Combine(folder, name)))));
            return PackImageReader.Digest(Encoding.UTF8.GetBytes(text));
        }
        var manifest = JObject.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
        Assert.AreEqual(Expected(manifest, "zinc.png", "brass.png", "press.png"),
            reader.Fingerprint(folder, manifest, out _));
        manifest["items"][0]["deposit"]["texture"] = "press.png";
        manifest["fluids"] = JArray.Parse("[{ 'source': { 'texture': 'zinc.png' } }]");
        manifest["biomes"] = JArray.Parse("[{ 'floorVariants': [{ 'texture': 'brass.png' }] }]");
        Assert.AreEqual(Expected(manifest, "zinc.png", "press.png", "brass.png", "press.png", "zinc.png", "brass.png"),
            reader.Fingerprint(folder, manifest, out var files));
        Assert.AreEqual(3, files.Images.Count);
    }

    [Test]
    public void FileIndexRejectsInvalidCountsLengthsNamesAndForeignPackIdentity()
    {
        Assert.Throws<InvalidDataException>(() => GamePackFileArchive.Read(new MemoryStream(new byte[] { 0 })));
        Assert.Throws<InvalidDataException>(() => GamePackFileArchive.Read(new MemoryStream(new byte[] { 65 })));
        Assert.Throws<InvalidDataException>(() => GamePackFileArchive.Read(new MemoryStream(new byte[] { 1, 49 })));
        var packs = Example("foundry");
        using var stream = new MemoryStream();
        GamePackFileArchive.Write(stream, packs);
        stream.Position = 0;
        var records = GamePackFileArchive.Read(stream);
        Assert.Throws<InvalidDataException>(() => GamePackFileArchive.Attach(Example("ironworks"), records));
        Assert.Throws<InvalidDataException>(() => GamePackFileArchive.Attach(null, records));
        var first = records.Single();
        byte[] bytes = stream.ToArray();
        int countOffset = 1 + 1 + first.Id.Length + 1 + first.Version.Length + 64 * 2;
        int nameOffset = countOffset + sizeof(ushort);
        byte[] changed = (byte[])bytes.Clone();
        changed[countOffset + 1] = byte.MaxValue;
        Assert.Throws<InvalidDataException>(() => GamePackFileArchive.Read(new MemoryStream(changed)));
        changed = (byte[])bytes.Clone();
        changed[nameOffset] = 101;
        Assert.Throws<InvalidDataException>(() => GamePackFileArchive.Read(new MemoryStream(changed)));
        changed = (byte[])bytes.Clone();
        changed[nameOffset + 1] = (byte)'/';
        Assert.Throws<InvalidDataException>(() => GamePackFileArchive.Read(new MemoryStream(changed)));
        changed = (byte[])bytes.Clone();
        changed[countOffset - 1] = (byte)'z';
        Assert.Throws<InvalidDataException>(() => GamePackFileArchive.Read(new MemoryStream(changed)));
        Assert.Throws<EndOfStreamException>(() => GamePackFileArchive.Read(new MemoryStream(bytes, 0, bytes.Length - 1)));
        var image = first.Files.Images.First();
        Assert.Throws<InvalidDataException>(() => new PackFileIndex(first.Files.ManifestDigest, new[] { image, image }));
    }

    private static ContentPackSet Example(string id) => LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource,
        ModSource.Local("Examples/Mods").Where(source => source.Label == id)).Packs;

    private static GameWorldSnapshot Snapshot(ContentPackSet packs)
    {
        using var world = new World("Pack file archive");
        var manager = world.EntityManager;
        manager.CreateEntity(typeof(DroneBatteryConfig), typeof(DroneCapacityState));
        WorldSequenceUtility.GetOrCreate(manager, new DroneTaskSequence { NextValue = 1 });
        DroneSchedulingUtility.GetOrCreateCandidates(manager);
        return new GameWorldSnapshot
        {
            Packs = packs,
            Research = new SavedResearch(),
            DroneLogistics = GameDroneSave.Capture(manager, new Dictionary<Entity, string>())
        };
    }

    private static byte[] WorldBytes(GameWorldSnapshot snapshot)
    {
        using var buffer = new MemoryStream();
        GameWorldBinarySnapshot.Write(buffer, snapshot, Stamp);
        return buffer.ToArray();
    }

    private static GameWorldSnapshot RoundTrip(GameWorldSnapshot snapshot, int version, int schema)
    {
        using var file = new MemoryStream();
        GameSaveContainer.Write(file, snapshot, Stamp);
        Assert.AreEqual(version, BitConverter.ToUInt16(file.ToArray(), sizeof(uint)));
        file.Position = 0;
        var result = GameSaveContainer.Read(file, out var savedAt, out string identity, out ushort actualSchema);
        Assert.IsNotEmpty(identity);
        Assert.AreEqual(Stamp, savedAt);
        Assert.AreEqual(schema, actualSchema);
        file.Position = 0;
        var summary = GameSaveContainer.ReadSummary(file);
        Assert.AreEqual(GameSaveStatusEnum.HeaderOnly, summary.Status);
        Assert.AreEqual(schema, summary.SchemaVersion);
        Assert.AreEqual(Stamp, summary.SavedAtUtc);
        Assert.IsNull(summary.Snapshot);
        Assert.IsNull(summary.Identity);
        Assert.IsNull(ContentPackSet.Incompatibility(result.Packs, summary.Packs));
        var corrupt = file.ToArray();
        corrupt[corrupt.Length - 1] ^= 1;
        Assert.Throws<InvalidDataException>(() => GameSaveContainer.ReadSummary(new MemoryStream(corrupt)));
        return result;
    }
}
