using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Unity.Entities;
using UnityEngine;

public sealed class SessionBWriterRaceTests
{
    private static GameWorldSnapshot Empty(ContentPackSet packs = null)
    {
        using var world = new World("External writer");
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

    [Test]
    public void ForeignReplacementDuringTemporarySaveDoesNotAuthorizePublication()
    {
        const string ws = @"C:\Users\cyc07\orca\workspaces\planet miner\planetminer-content-mod";
        Assert.AreEqual(ws, Directory.GetCurrentDirectory());
        Assert.IsTrue(Application.isBatchMode);
        string parent = Path.Combine(ws, @"Library\ModSystemValidation");
        string run = File.ReadAllText(Path.Combine(parent, "WriterRace.ready"));
        StringAssert.IsMatch(@"\ARace[0-9]{1,2}\z", run);
        string trial = Path.Combine(parent, run);
        for (var d = new DirectoryInfo(trial); d != null; d = d.Parent)
        {
            Assert.IsFalse(d.Attributes.HasFlag(FileAttributes.ReparsePoint));
        }
        Assert.IsEmpty(Directory.GetFileSystemEntries(trial));
        var other = LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource,
            ModSource.Local("Examples/Mods").Where(s => s.Label == "ironworks")).Packs;
        var pending = Empty();
        for (int i = 0; i < 200000; i++)
        {
            pending.World.GeneratedChunks.Add(new[] { i % 500, i / 500 });
        }
        var failures = new List<string>();
        foreach (string test in new[] { "same", "different", "unreadable", "removed" })
        {
            string root = Directory.CreateDirectory(Path.Combine(trial, test)).FullName;
            string path = Path.Combine(root, "Saves", "slot-01.sav");
            string incoming = Path.Combine(root, "sync.new");
            var slot = new GameSaveSlot(root);
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(Empty()).GetAwaiter().GetResult());
            string trusted = slot.LastPublishedSave.Identity;
            using (var f = new FileStream(incoming, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                if (test == "unreadable")
                {
                    f.WriteByte(42);
                }
                else
                {
                    GameSaveContainer.Write(f, Empty(test == "different" ? other : null), DateTimeOffset.UnixEpoch);
                }
            }
            byte[] original = File.ReadAllBytes(incoming);
            File.WriteAllText(Path.Combine(root, "armed"), test);
            Assert.IsTrue(SpinWait.SpinUntil(() => File.Exists(Path.Combine(root, "watching")), 10000));
            var result = slot.WriteAsync(pending).GetAwaiter().GetResult();
            File.WriteAllText(Path.Combine(root, "done"), result.ToString());
            bool intact = test == "removed" ? !File.Exists(path) :
                File.Exists(path) && original.SequenceEqual(File.ReadAllBytes(path));
            if (result == GameSaveStatusEnum.Success || trusted != slot.LastPublishedSave.Identity || !intact ||
                Directory.GetFiles(Path.GetDirectoryName(path), "*.tmp").Length != 0)
            {
                failures.Add($"{test} / {result} / preserved {intact}");
            }
        }
        Assert.IsEmpty(failures, string.Join("\n", failures));
    }
}
