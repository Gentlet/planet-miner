using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

public sealed class SessionBCheckpoints
{
    private const string Workspace = @"C:\Users\cyc07\orca\workspaces\planet miner\planetminer-content-mod";

    [Test]
    public void InspectSavedFootprintsBeforePlay()
    {
        Assert.AreEqual(Workspace, Directory.GetParent(Application.dataPath).FullName);
        Assert.IsTrue(Application.isBatchMode);
        var profile = Path.Combine(Workspace, "Library", "ModSystemValidation", "Bridge");
        var path = Path.Combine(profile, "slot-03.sav");
        Assert.IsFalse(File.GetAttributes(profile).HasFlag(FileAttributes.ReparsePoint));
        Assert.IsFalse(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint));
        var bytes = File.ReadAllBytes(path);
        var copy = Path.Combine(Workspace, "Library", "ModSystemValidation", Guid.NewGuid().ToString("N"));
        Assert.IsFalse(Directory.Exists(copy));
        string file = Path.Combine(Directory.CreateDirectory(Path.Combine(copy, "Saves")).FullName, "slot-03.sav");
        using (var destination = new FileStream(file, FileMode.CreateNew)) destination.Write(bytes);
        var slot = new GameSaveSlot(copy, 3);
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        var mods = Path.Combine(Workspace, "ModSystemResults", "Evidence", "Unpacked", "Mods");
        Assert.IsNull(ModSelection.CheckInstalled(mods, read.Packs));
        var content = LocalContentLoader.Load(ContentCatalogLoader.ReadResource, mods);
        var taken = new Dictionary<int2, string>();
        var marks = new JArray();
        var overlaps = new List<string>();
        foreach (var building in read.Snapshot.Buildings)
        {
            var config = content.Buildings.Definitions.Single(entry => entry.BuildingId == building.BuildingTypeId);
            int2 origin = GameWorldSnapshot.ReadCell(building.Origin);
            var size = config.UsesDirection ? BuildingFootprintUtility.GetEffectiveSize(config.Footprint, building.Direction)
                : config.Footprint;
            string detail = building.Id + " " + config.DisplayName + " " + origin + " " + size;
            marks.Add(detail);
            for (int y = 0; y < size.y; y++)
                for (int x = 0; x < size.x; x++)
                {
                    int2 cell = origin + new int2(x, y);
                    if (taken.TryGetValue(cell, out string prior)) overlaps.Add(cell + " " + prior + " vs " + detail);
                    else taken.Add(cell, detail);
                }
        }
        string report = Path.Combine(profile, "footprints.json");
        Assert.IsFalse(File.Exists(report));
        File.WriteAllText(report, new JObject
        {
            ["slots"] = marks, ["overlaps"] = new JArray(overlaps), ["sites"] = read.Snapshot.ConstructionSites.Count,
            ["occupied"] = taken.Count, ["bytes"] = bytes.Length
        }.ToString());
        Assert.IsTrue(bytes.SequenceEqual(File.ReadAllBytes(path)));
        Assert.IsEmpty(overlaps, string.Join("\n", overlaps));
    }
}
