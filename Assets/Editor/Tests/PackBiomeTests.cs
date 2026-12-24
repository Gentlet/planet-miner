using System;
using System.Collections;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class PackBiomeTests
{
    private string _root;
    private string _mods;
    private string _folder;
    private string _file;
    private const string Key = "volcanic:biome/ash";

    [SetUp]
    public void Install()
    {
        _root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        _mods = Path.Combine(_root, "Mods");
        _folder = Directory.CreateDirectory(Path.Combine(_mods, "example")).FullName;
        foreach (string file in Directory.GetFiles("Examples/Mods/volcanic"))
        {
            File.Copy(file, Path.Combine(_folder, Path.GetFileName(file)));
        }
        _file = Path.Combine(_folder, "manifest.json");
    }

    [TearDown]
    public void Clean() => Directory.Delete(_root, true);

    private WorldContent Load() => LocalContentLoader.Load(ContentCatalogLoader.ReadResource, _mods);

    [TestCase("selectionWeight", 0)]
    [TestCase("floorVariants[0].weight", -1)]
    [TestCase("floorVariants[1].texture", "../ash.png")]
    [TestCase("floorVariants[0].texture", "missing.png")]
    [TestCase("id", "volcanic:item/ash")]
    public void InvalidBiomeReportsPath(string field, object value)
    {
        var manifest = JObject.Parse(File.ReadAllText(_file));
        manifest.SelectToken("biomes[0]." + field, true).Replace(JToken.FromObject(value));
        File.WriteAllText(_file, manifest.ToString());
        var error = Assert.Throws<InvalidDataException>(() => Load());
        StringAssert.Contains("manifest.json", error.Message);
    }

    [Test]
    public void VariantBytesAndDisabledSelectionHaveIndependentLifetimes()
    {
        var saved = Load().Packs;
        File.Copy(Path.Combine(_folder, "ash_02.png"), Path.Combine(_folder, "ash.png"), true);
        StringAssert.Contains("내용", ContentPackSet.Incompatibility(saved, Load().Packs));
        var selection = ModSelection.Discover(_mods);
        Assert.Throws<InvalidDataException>(() => selection.MatchSave(saved));
        selection.SetEnabled(selection.Sources.Single(), false);
        Assert.IsNull(LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource, selection.Enabled).Biomes);
    }

    [UnityTest]
    public IEnumerator AppendsWeightedTerrainBeforeCornersAndRestoresTheSameSeed()
    {
        using var source = CreateWorld("Volcanic terrain");
        var content = source.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        content.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.NotNull(content.Packs, content.FailureReason);
        int id = content.Packs.Resolve(Key, ContentKindEnum.Biome);
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var manager = source.EntityManager;
        using var query = manager.CreateEntityQuery(typeof(FloorGenerationSettings));
        var entity = query.GetSingletonEntity();
        var settings = manager.GetComponentData<FloorGenerationSettings>(entity);
        var biomes = manager.GetBuffer<FloorBiomeElement>(entity, true);
        var variants = manager.GetBuffer<FloorVariantElement>(entity, true);
        uint seed = manager.GetComponentData<ResourceGenerationSettings>(entity).WorldSeed;
        Assert.AreEqual(4, biomes.Length);
        Assert.AreEqual(15000001, biomes[0].Id);
        Assert.AreEqual(id, biomes[3].Id);
        Assert.AreEqual(2, biomes[3].VariantCount);
        Assert.AreEqual(biomes[3].VariantStart + 2, settings.CornerTiles.VariantStart);
        Assert.AreEqual(settings.CornerTiles.VariantStart + FloorBiomeCornerTiles.MixedTileCount, variants.Length);
        Assert.AreEqual(1, variants[biomes[3].VariantStart].PackTextureIndex);
        Assert.AreEqual("ash.png", content.Visuals.FloorTexture(1).name);
        Assert.IsTrue(WorldGenerationConfigLoader.TryValidatePreRegisteredConfig(manager, entity, out string error), error);
        var material = new Material(Shader.Find("Planet Miner/Floor Biome"));
        Mesh mesh = null;
        try
        {
            using var builder = new FloorChunkMeshBuilder();
            Assert.IsTrue(builder.TryPrepare(material, seed, biomes, variants, out error, content.Visuals), error);
            Assert.AreEqual(11, ((Texture2DArray)builder.Material.GetTexture("_FloorTiles")).depth);
            mesh = builder.Build(int2.zero, seed, settings, biomes);
            Assert.Greater(mesh.vertexCount, 0);
        }
        finally
        {
            if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
            UnityEngine.Object.DestroyImmediate(material);
        }
        bool found = false;
        for (int i = -20; i < 20; i++)
        {
            int chosen = FloorBiomeSampler.SelectBiomeIndex(seed, biomes, new int2(i, -3));
            if (biomes[chosen].Id == id) found = true;
        }
        Assert.IsTrue(found);
        var slot = new GameSaveSlot(_root);
        var snapshot = GameWorldCapture.Capture(manager);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var saved = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(17, saved.SchemaVersion);
        Assert.AreEqual(seed, saved.Snapshot.World.Seed);
        Assert.AreEqual(id, saved.Packs.Resolve(Key, ContentKindEnum.Biome));
        yield return VerifyRestoredWorld(source, saved.Snapshot, _mods, restored =>
        {
            Tick(restored);
            var current = restored.EntityManager;
            using var loaded = current.CreateEntityQuery(typeof(FloorGenerationSettings));
            var newEntity = loaded.GetSingletonEntity();
            var other = current.GetBuffer<FloorBiomeElement>(newEntity, true);
            var otherSeed = current.GetComponentData<ResourceGenerationSettings>(newEntity).WorldSeed;
            Assert.AreEqual(seed, otherSeed);
            biomes = manager.GetBuffer<FloorBiomeElement>(entity, true);
            for (int i = -20; i < 20; i++)
            {
                int2 region = new int2(i, -3);
                Assert.AreEqual(biomes[FloorBiomeSampler.SelectBiomeIndex(seed, biomes, region)].Id,
                    other[FloorBiomeSampler.SelectBiomeIndex(otherSeed, other, region)].Id);
            }
        });
    }

    [TestCase("base:item/iron", 1)]
    [TestCase("base:fluid/steam", 1)]
    [TestCase("base:item/coal", -1)]
    [TestCase("base:item/coal", 2)]
    [TestCase("base:research/mining", 1)]
    public void WeightNeedsAnExistingSourceAndAProbability(string key, int weight)
    {
        var data = JObject.Parse(File.ReadAllText(_file));
        data["biomes"][0]["resources"] = new JArray(new JObject { ["resource"] = key, ["weight"] = weight });
        File.WriteAllText(_file, data.ToString());
        StringAssert.Contains("biomes", Assert.Throws<InvalidDataException>(() => Load()).Message);
    }

    [UnityTest]
    public IEnumerator UniformAshFloorBlocksWaterEvenInATransitionBand()
    {
        using var world = CreateWorld("Visible terrain and resource constraints");
        var content = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        content.Initialize(ContentCatalogLoader.ReadResource, _mods);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        using var query = manager.CreateEntityQuery(typeof(FloorGenerationSettings));
        var entity = query.GetSingletonEntity();
        var settings = manager.GetComponentData<FloorGenerationSettings>(entity);
        var biomes = manager.GetBuffer<FloorBiomeElement>(entity, true);
        var variants = manager.GetBuffer<FloorVariantElement>(entity, true);
        var resources = manager.GetBuffer<ResourceGenerationConfigElement>(entity, true);
        var rules = new ResourceGenerationUtility.BiomeRules(manager, entity);
        int ash = content.Packs.Resolve(Key, ContentKindEnum.Biome);
        const uint seed = 1;
        var cell = new int2(-81, -35);
        var chunk = new int2(-6, -3);
        var origin = chunk * GameConstants.ChunkSize;
        var local = cell - origin;
        var material = new Material(Shader.Find("Planet Miner/Floor Biome"));
        Mesh mesh = null;
        try
        {
            using var builder = new FloorChunkMeshBuilder();
            Assert.IsTrue(builder.TryPrepare(material, seed, biomes, variants, out string error, content.Visuals), error);
            mesh = builder.Build(origin, seed, settings, biomes);
            var layers = new System.Collections.Generic.List<Vector4>();
            mesh.GetUVs(1, layers);
            var actual = layers[4 * (local.y * GameConstants.ChunkSize + local.x)];
            // 기본 바이옴의 세 변형 세 묶음 뒤에 화산재 변형이 시작된다.
            Assert.AreEqual(new Vector4(9, 9, 9, 9), actual);
        }
        finally
        {
            if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
            UnityEngine.Object.DestroyImmediate(material);
        }

        using var prefabStorage = new NativeArray<Entity>(resources.Length, Allocator.Temp);
        using var prefabs = manager.CreateEntityQuery(typeof(ResourcePrefabElement));
        Assert.IsTrue(ResourceGenerationUtility.TryResolvePrefabs(resources, prefabs.GetSingletonBuffer<ResourcePrefabElement>(true), prefabStorage));
        using var occupied = new NativeParallelHashSet<int2>(ChunkUtility.CellCount, Allocator.Temp);
        using var water = new NativeList<ResourceGenerationUtility.FluidSourceCandidate>(Allocator.Temp);
        var ecb = new EntityCommandBuffer(Allocator.Temp);
        try
        {
            ResourceGenerationUtility.GenerateChunkResources(ref ecb, chunk, seed, resources, prefabStorage, occupied, water, rules);
            foreach (var candidate in water) Assert.AreNotEqual(cell, candidate.Cell);
            Assert.AreEqual(ash, biomes[FloorBiomeSampler.SelectBiomeIndexForCell(seed, settings, biomes, cell, out _, out _)].Id);
        }
        finally
        {
            ecb.Dispose();
        }
    }

    [UnityTest]
    public IEnumerator MineralAndFluidRestrictionsUseEachWorldCellIncludingChunkEdges()
    {
        var data = JObject.Parse(File.ReadAllText(_file));
        data["biomes"][0]["resources"] = new JArray(
            new JObject { ["resource"] = "base:item/iron_ore", ["weight"] = 0 },
            new JObject { ["resource"] = "base:fluid/water", ["weight"] = 0 },
            new JObject { ["resource"] = "base:item/coal", ["weight"] = 1 });
        File.WriteAllText(_file, data.ToString());
        using var world = CreateWorld("Biome restrictions");
        var content = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        content.Initialize(ContentCatalogLoader.ReadResource, _mods);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        using var query = manager.CreateEntityQuery(typeof(FloorGenerationSettings));
        var entity = query.GetSingletonEntity();
        var settings = manager.GetComponentData<FloorGenerationSettings>(entity);
        var biomes = manager.GetBuffer<FloorBiomeElement>(entity, true);
        var resources = manager.GetBuffer<ResourceGenerationConfigElement>(entity, true);
        var rules = new ResourceGenerationUtility.BiomeRules(manager, entity);
        using var prefabStorage = new NativeArray<Entity>(resources.Length, Allocator.Temp);
        using var prefabs = manager.CreateEntityQuery(typeof(ResourcePrefabElement));
        Assert.IsTrue(ResourceGenerationUtility.TryResolvePrefabs(resources, prefabs.GetSingletonBuffer<ResourcePrefabElement>(true), prefabStorage));
        using var cells = new NativeParallelHashSet<int2>(ChunkUtility.CellCount, Allocator.Temp);
        using var water = new NativeList<ResourceGenerationUtility.FluidSourceCandidate>(Allocator.Temp);
        var commandBuffer = new EntityCommandBuffer(Allocator.Temp);
        int ash = content.Packs.Resolve(Key, ContentKindEnum.Biome);
        const uint seed = 424242;
        int inside = 0, outside = 0;
        int Biome(int2 cell) => biomes[FloorBiomeSampler.SelectBiomeIndexForCell(seed, settings, biomes, cell, out _, out _)].Id;
        try
        {
            for (int y = -4; y <= 4; y++)
            {
                for (int x = -4; x <= 4; x++)
                {
                    water.Clear();
                    cells.Clear();
                    ResourceGenerationUtility.GenerateChunkResources(ref commandBuffer, new int2(x, y), seed, resources,
                        prefabStorage, cells, water, rules);
                    foreach (var candidate in water)
                    {
                        Assert.AreNotEqual(ash, Biome(candidate.Cell));
                        outside++;
                    }
                }
            }
            Assert.Greater(outside, 0);
            commandBuffer.Playback(manager);
        }
        finally
        {
            commandBuffer.Dispose();
        }
        biomes = manager.GetBuffer<FloorBiomeElement>(entity, true);
        using var nodes = manager.CreateEntityQuery(typeof(ResourceNode), typeof(GridPosition));
        using var all = nodes.ToEntityArray(Allocator.Temp);
        foreach (var node in all)
        {
            var cell = manager.GetComponentData<GridPosition>(node).Value;
            if (math.all(math.abs(cell) <= 32) || Biome(cell) != ash) continue;
            var type = manager.GetComponentData<ResourceNode>(node).ResourceType;
            Assert.AreNotEqual(ItemIndex.Iron_Ore, type);
            if (type == ItemIndex.Coal) inside++;
        }
        Assert.Greater(inside, 0);
    }
}
