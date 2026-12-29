using System;
using System.Collections;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Unity.Entities;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class SessionBLegacyTests
{
    private const string Workspace = @"C:\Users\cyc07\orca\workspaces\planet miner\planetminer-content-mod";
    private const string TestRoot = Workspace + @"\Library\ModSystemValidation\Legacy";
    private const string NextMods = Workspace + @"\ModSystemResults\Evidence\Unpacked\Mods";
    private static readonly string[] Samples =
    {
        "53e55dd2b9ff4d9b91b00b505887b16d", "5f403bdcc48841e5a10f021a429d3535",
        "6b1872bc2b5142c39495ebaa9f641b28", "7b7dd475ead54be39fa595a7a95253fb",
        "a9da549b339d482f8c0bcf24931c2c69", "d62419dfcdf34e048c55e0be405df95b"
    };

    private static void Compare(GameWorldSnapshot expected, GameWorldSnapshot actual)
    {
        Assert.AreEqual(expected.World.Seed, actual.World.Seed);
        Assert.AreEqual(expected.Buildings.Count, actual.Buildings.Count);
        Assert.IsNull(actual.Goals);
        Assert.IsNull(ContentPackSet.Incompatibility(expected.Packs, actual.Packs));
        var buildings = actual.Buildings.ToDictionary(row => (row.Origin[0], row.Origin[1]));
        foreach (var old in expected.Buildings)
        {
            var current = buildings[(old.Origin[0], old.Origin[1])];
            Assert.AreEqual(old.BuildingTypeId, current.BuildingTypeId);
            Assert.AreEqual(old.Disabled, current.Disabled);
            Assert.AreEqual(old.Production?.Crafting?.RecipeId, current.Production?.Crafting?.RecipeId);
            Assert.AreEqual(JsonConvert.SerializeObject(old.Production?.Products),
                JsonConvert.SerializeObject(current.Production?.Products));
        }
        CollectionAssert.AreEquivalent(expected.Research.Progress.Select(r => (r.ResearchId, r.IsCompleted, r.Progress)),
            actual.Research.Progress.Select(r => (r.ResearchId, r.IsCompleted, r.Progress)));
    }

    [UnityTest]
    public IEnumerator ReadOldFileAndResave([ValueSource(nameof(Samples))] string id)
    {
        Assert.IsTrue(Application.isBatchMode);
        Assert.AreEqual(Path.Combine(Workspace, "Assets"), Path.GetFullPath(Application.dataPath));
        Assert.AreEqual(Workspace + @"\Library\ModSystemValidation\EditorProfile",
            Environment.GetEnvironmentVariable("PLANETMINER_PROFILE_ROOT"));
        Assert.Contains(id, Samples);
        var input = Path.Combine(TestRoot, id);
        string type = File.ReadAllText(Path.Combine(input, "source.txt"));
        Assert.IsTrue(type is "draft" or "release");
        var expectedMods = Path.Combine(TestRoot, type, "Mods");
        var otherMods = Path.Combine(TestRoot, type == "release" ? "draft" : "release", "Mods");
        var root = Path.Combine(input, Guid.NewGuid().ToString("N"));
        Assert.IsFalse(Directory.Exists(root));
        var first = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "Saves")).FullName, "slot-01.sav");
        var bytes = File.ReadAllBytes(Path.Combine(input, "input.sav"));
        Assert.AreEqual(1, BitConverter.ToUInt16(bytes, 4));
        File.Copy(Path.Combine(input, "input.sav"), first, false);
        var slot = new GameSaveSlot(root);
        var old = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, old.Status);
        Assert.AreEqual(17, old.SchemaVersion);
        var pack = old.Packs.Packs.Single();
        Assert.AreEqual("sounding", pack.Id);
        Assert.AreEqual("1.0.0", pack.Version);
        Assert.IsNull(pack.Files);
        Assert.IsNull(ModSelection.CheckInstalled(expectedMods, old.Packs));
        var changed = ModSelection.CheckInstalled(otherMods, old.Packs);
        var next = ModSelection.CheckInstalled(NextMods, old.Packs);
        Assert.IsNotEmpty(changed);
        Assert.IsNotEmpty(next);
        var scene = new Unity.Entities.Hash128(AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
        using (var bad = new GameLoadWorldPreparation(scene, NextMods))
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 60;
            while (!bad.IsReady)
            {
                bad.AdvanceInitialization();
                Assert.IsFalse(bad.HasFailed, bad.ContentError);
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
                yield return null;
            }
            StringAssert.Contains("sounding", Assert.Throws<InvalidDataException>(() => bad.RestoreSnapshot(old.Snapshot)).Message);
            var mismatch = new GameWorldSnapshot { Packs = bad.Packs };
            Assert.AreEqual(GameSaveStatusEnum.Incompatible, slot.WriteAsync(mismatch).GetAwaiter().GetResult());
            Assert.AreEqual(GameSaveStatusEnum.Incompatible, slot.WriteConfirmedAsync(mismatch).GetAwaiter().GetResult());
        }
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(first));
        var savedAgain = new GameSaveSlot(root, 2);
        using var source = CreateWorld("Old source");
        yield return VerifyRestoredWorld(source, old.Snapshot, expectedMods, restored =>
        {
            var roundTrip = GameWorldCapture.Capture(restored.EntityManager);
            Compare(old.Snapshot, roundTrip);
            Assert.AreEqual(GameSaveStatusEnum.Success, savedAgain.WriteAsync(roundTrip).GetAwaiter().GetResult());
            Tick(restored);
            AssertWorldIsValid(restored);
        });
        var newer = savedAgain.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, newer.Status);
        Assert.AreEqual(17, newer.SchemaVersion);
        var secondPack = newer.Packs.Packs.Single();
        Assert.AreEqual(pack.Digest, secondPack.Digest);
        Assert.AreEqual(52, secondPack.Files.Images.Count);
        var second = File.ReadAllBytes(Path.Combine(root, "Saves", "slot-02.sav"));
        Assert.AreEqual(2, BitConverter.ToUInt16(second, 4));
        Compare(old.Snapshot, newer.Snapshot);
        using var owner = CreateWorld("Reload after upgrade");
        yield return VerifyRestoredWorld(owner, newer.Snapshot, expectedMods, restored =>
        {
            Compare(old.Snapshot, GameWorldCapture.Capture(restored.EntityManager));
            Tick(restored);
            AssertWorldIsValid(restored);
        });
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(first));
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(Path.Combine(input, "input.sav")));
        var record = new
        {
            id, type, pack.Version, pack.Digest, changed, next,
            oldSize = bytes.Length, newSize = second.Length, schema = newer.SchemaVersion,
            images = secondPack.Files.Images.Count, old.Identity, updated = newer.Identity,
            buildings = old.Snapshot.Buildings.Count,
            selectedRecipes = old.Snapshot.Buildings.Count(item => item.Production?.Crafting?.RecipeId > 0),
            studied = old.Snapshot.Research.Progress.Count(r => r.IsCompleted),
            restoredTwice = true, firstUntouched = true
        };
        File.WriteAllText(Path.Combine(root, "report.json"), JsonConvert.SerializeObject(record, Formatting.Indented));
    }
}
