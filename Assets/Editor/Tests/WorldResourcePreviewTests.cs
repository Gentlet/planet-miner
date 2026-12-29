using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class WorldResourcePreviewTests
{
    [UnityTest]
    public IEnumerator PreviewMatchesActualCommandsAndRestoresTheChosenSeed()
    {
        using var packs = new PreviewPackFolder();
        packs.Install("volcanic");
        packs.Install("foundry");
        packs.Install("saltworks");
        using var world = CreateWorld("Preview and generated resource cells");
        var content = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        content.Initialize(ContentCatalogLoader.ReadResource, packs.Mods);
        Assert.IsNotNull(content.Packs, content.FailureReason);
        yield return WaitForPrefabs(world);
        var manager = world.EntityManager;
        const uint seed = 424242u;
        using var gates = manager.CreateEntityQuery(typeof(GameSessionStartPending));
        using var generation = manager.CreateEntityQuery(typeof(ResourceGenerationSettings));
        using var nodes = manager.CreateEntityQuery(typeof(ResourceNode), typeof(GridPosition));
        var configs = manager.GetBuffer<ResourceGenerationConfigElement>(generation.GetSingletonEntity(), true);
        var tracker = ReadSingleton<GeneratedChunkTracker>(manager);
        Assert.IsTrue(nodes.IsEmptyIgnoreFilter);
        Assert.AreEqual(1u, WorldResourcePreview.CurrentSeed(manager));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldResourcePreview.Sample(manager, 0u));
        var watch = Stopwatch.StartNew();
        var rows = WorldResourcePreview.Sample(manager, seed);
        watch.Stop();
        TestContext.WriteLine($"Resource preview / 81 chunks / {rows.Count} rows / {watch.Elapsed.TotalMilliseconds:F2} ms");
        var alternate = WorldResourcePreview.Sample(manager, uint.MaxValue);
        CollectionAssert.AreNotEqual(rows, alternate);
        CollectionAssert.AreEqual(rows, WorldResourcePreview.Sample(manager, seed));
        Assert.AreEqual(1u, WorldResourcePreview.CurrentSeed(manager));
        Assert.IsTrue(nodes.IsEmptyIgnoreFilter);
        Assert.Zero(tracker.Map.Count());
        Assert.Zero(tracker.Pending.Count());
        Assert.AreEqual(configs.Length, rows.Count);
        Assert.IsTrue(rows.All(row => row.CanGenerate && row.HasGenerationRule));
        var brine = rows.Single(row => row.Key == "saltworks:fluid/brine");
        Assert.IsTrue(brine.IsFluidSource && brine.HasIntake);
        Assert.Greater(brine.WideCells, 0);
        Assert.Greater(rows.Single(row => row.Key == "foundry:item/zinc_ore").WideCells, 0);
        var tileIds = new int[configs.Length];
        for (int i = 0; i < configs.Length; i++) tileIds[i] = configs[i].TileId;
        Entity gate = gates.GetSingletonEntity();
        Assert.IsTrue(WorldGenerationConfigLoader.TrySetNewGameSeed(manager, gate, seed, out string error), error);
        StartSimulation(world);
        Assert.IsFalse(WorldGenerationConfigLoader.TrySetNewGameSeed(manager, gate, 1u, out _));
        Assert.AreEqual(seed, WorldResourcePreview.CurrentSeed(manager));

        using var queue = manager.CreateEntityQuery(typeof(ChunkLoadRequestQueue));
        var requests = manager.GetBuffer<ChunkLoadRequestElement>(queue.GetSingletonEntity());
        for (int y = -4; y <= 4; y++)
        {
            for (int x = -4; x <= 4; x++) requests.Add(new ChunkLoadRequestElement(new int2(x, y)));
        }
        Tick(world);
        Tick(world);
        Assert.AreEqual(81, ReadSingleton<GeneratedChunkTracker>(manager).Map.Count());
        AssertCells(manager, nodes, rows, tileIds);
        AssertWorldIsValid(world);
        var snapshot = GameWorldCapture.Capture(manager);
        Assert.AreEqual(seed, snapshot.World.Seed);
        yield return VerifyRestoredWorld(world, snapshot, packs.Mods, restored =>
        {
            var target = restored.EntityManager;
            Assert.AreEqual(seed, WorldResourcePreview.CurrentSeed(target));
            using var restoredNodes = target.CreateEntityQuery(typeof(ResourceNode), typeof(GridPosition));
            AssertCells(target, restoredNodes, rows, tileIds);
        });
    }

    private static void AssertCells(EntityManager manager, EntityQuery nodes,
        IReadOnlyList<ResourcePreviewRow> rows, int[] tileIds)
    {
        using var entities = nodes.ToEntityArray(Allocator.Temp);
        var counts = new Dictionary<int, int2>();
        foreach (var entity in entities)
        {
            int tile = manager.GetComponentData<ResourceNode>(entity).TileId;
            int2 cell = manager.GetComponentData<GridPosition>(entity).Value;
            int2 chunk = ChunkUtility.ToChunkPosition(cell);
            counts[tile] = counts.GetValueOrDefault(tile) + new int2(math.all(math.abs(chunk) <= 1) ? 1 : 0, 1);
        }
        Assert.AreEqual(entities.Length, rows.Sum(row => row.WideCells));
        for (int i = 0; i < rows.Count; i++)
        {
            var actual = counts.GetValueOrDefault(tileIds[i]);
            Assert.AreEqual(actual.x, rows[i].NearCells, rows[i].Key);
            Assert.AreEqual(actual.y, rows[i].WideCells, rows[i].Key);
        }
    }

    [Test]
    public void IntakeWithoutARegisteredSourceIsRejectedBeforePreview()
    {
        using var packs = new PreviewPackFolder();
        packs.Install("saltworks", manifest => ((JObject)manifest["fluids"][0]).Remove("source"));
        var error = Assert.Throws<InvalidDataException>(() =>
            LocalContentLoader.Load(ContentCatalogLoader.ReadResource, packs.Mods));
        StringAssert.Contains("waterIntake.fluid", error.Message);
        StringAssert.Contains("유체원", error.Message);
    }

    [UnityTest]
    public IEnumerator DisabledSourceAndUnreachableBiomeAreDistinctFromSeedShortage()
    {
        using var packs = new PreviewPackFolder();
        packs.Install("saltworks", manifest =>
        {
            var fluids = (JArray)manifest["fluids"];
            var isolated = (JObject)fluids[0].DeepClone();
            isolated["id"] = "saltworks:fluid/hidden";
            isolated["source"]["weight"] = 0;
            fluids.Add(isolated);
            fluids[0]["source"]["cellFillChance"] = 0;
            // 앞의 기본 가중치 합이 3이므로 가운데 구간은 [1000000, 1000000.0625)이다.
            var middle = PreviewPackFolder.Biome("saltworks:biome/b", 0.0625d);
            middle["resources"] = new JArray(new JObject { ["resource"] = isolated["id"], ["weight"] = 1 });
            manifest["biomes"] = new JArray(
                PreviewPackFolder.Biome("saltworks:biome/c", 999998),
                PreviewPackFolder.Biome("saltworks:biome/a", 999997), middle);
        });
        File.Copy("Examples/Mods/volcanic/ash.png", Path.Combine(packs.Mods, "saltworks", "ash.png"));
        using var world = CreateWorld("Intake with a disabled source");
        var content = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        content.Initialize(ContentCatalogLoader.ReadResource, packs.Mods);
        Assert.IsNotNull(content.Packs, content.FailureReason);
        yield return WaitForPrefabs(world);
        string warning = content.Biomes.Warnings.Single();
        StringAssert.Contains("saltworks:biome/b", warning);
        StringAssert.Contains("biomes[2].selectionWeight", warning);
        StringAssert.Contains("WEIGHT_UNREACHABLE", warning);
        var rows = WorldResourcePreview.Sample(world.EntityManager, 11u);
        var brine = rows.Single(row => row.Key == "saltworks:fluid/brine");
        Assert.IsTrue(brine.HasIntake);
        Assert.IsTrue(brine.HasGenerationRule);
        Assert.IsFalse(brine.CanGenerate);
        Assert.Zero(brine.WideCells);
        var hidden = rows.Single(row => row.Key == "saltworks:fluid/hidden");
        Assert.IsFalse(hidden.HasIntake);
        Assert.IsTrue(hidden.HasGenerationRule);
        Assert.IsFalse(hidden.CanGenerate);
        Assert.Zero(hidden.WideCells);
        var water = rows.Single(row => row.Key == "base:fluid/water");
        Assert.IsTrue(water.HasIntake && water.CanGenerate);
    }

    [Test]
    public void SeedChangeRequiresAnUnusedReadyWorldAndItsOwnGate()
    {
        using var world = new World("Seed gate");
        var manager = world.EntityManager;
        Assert.Zero(WorldResourcePreview.CurrentSeed(manager));
        Assert.Throws<InvalidOperationException>(() => WorldResourcePreview.Sample(manager, 1u));
        world.GetOrCreateSystem<ChunkLoadCommandSystem>();
        var gate = manager.CreateEntity(typeof(GameSessionStartPending));
        var config = manager.CreateEntity(typeof(ResourceGenerationSettings));
        manager.SetComponentData(config, new ResourceGenerationSettings(337u, 2));
        Assert.IsFalse(WorldGenerationConfigLoader.TrySetNewGameSeed(manager, gate, 2u, out _));
        manager.CreateEntity(typeof(PrefabDatabaseReady));
        Assert.IsFalse(WorldGenerationConfigLoader.TrySetNewGameSeed(manager, config, 2u, out _));
        Assert.IsFalse(WorldGenerationConfigLoader.TrySetNewGameSeed(manager, gate, 0u, out _));
        var tracker = ReadSingleton<GeneratedChunkTracker>(manager);
        tracker.Pending.Add(int2.zero);
        Assert.IsFalse(WorldGenerationConfigLoader.TrySetNewGameSeed(manager, gate, 2u, out _));
        tracker.Pending.Clear();
        tracker.Map.Add(int2.zero);
        Assert.IsFalse(WorldGenerationConfigLoader.TrySetNewGameSeed(manager, gate, 2u, out _));
        tracker.Map.Clear();
        var request = manager.CreateEntity(typeof(GameBootstrapRequest));
        Assert.IsFalse(WorldGenerationConfigLoader.TrySetNewGameSeed(manager, gate, 2u, out _));
        manager.DestroyEntity(request);
        Assert.AreEqual(337u, WorldResourcePreview.CurrentSeed(manager));
        Assert.IsTrue(WorldGenerationConfigLoader.TrySetNewGameSeed(manager, gate, uint.MaxValue, out string error), error);
        var settings = manager.GetComponentData<ResourceGenerationSettings>(config);
        Assert.AreEqual(2, settings.InitialChunkSize);
        Assert.AreEqual(uint.MaxValue, settings.WorldSeed);
        manager.CreateEntity(typeof(GameBootstrapState));
        Assert.IsFalse(WorldGenerationConfigLoader.TrySetNewGameSeed(manager, gate, 2u, out _));
        Assert.AreEqual(uint.MaxValue, WorldResourcePreview.CurrentSeed(manager));
    }
}
