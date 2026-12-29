using System;
using System.Collections;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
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
            int chosen = FloorBiomeSampler.SelectBiomeIndex(seed, biomes, new int2(i, -3), settings.GeneratorVersion);
            if (biomes[chosen].Id == id) found = true;
        }
        Assert.IsTrue(found);
        var slot = new GameSaveSlot(_root);
        var snapshot = GameWorldCapture.Capture(manager);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var saved = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(17, saved.SchemaVersion);
        Assert.AreEqual(GameSaveSlot.WorldGeneratorVersion, (int)saved.Snapshot.GeneratorVersion);
        Assert.AreEqual(seed, saved.Snapshot.World.Seed);
        Assert.AreEqual(id, saved.Packs.Resolve(Key, ContentKindEnum.Biome));
        yield return VerifyRestoredWorld(source, saved.Snapshot, _mods, restored =>
        {
            Tick(restored);
            var current = restored.EntityManager;
            using var loaded = current.CreateEntityQuery(typeof(FloorGenerationSettings));
            var newEntity = loaded.GetSingletonEntity();
            var other = current.GetBuffer<FloorBiomeElement>(newEntity, true);
            var otherSettings = current.GetComponentData<FloorGenerationSettings>(newEntity);
            Assert.AreEqual(WorldGeneratorVersionEnum.Natural, otherSettings.GeneratorVersion);
            var otherSeed = current.GetComponentData<ResourceGenerationSettings>(newEntity).WorldSeed;
            Assert.AreEqual(seed, otherSeed);
            biomes = manager.GetBuffer<FloorBiomeElement>(entity, true);
            for (int i = -20; i < 20; i++)
            {
                int2 region = new int2(i, -3);
                Assert.AreEqual(biomes[FloorBiomeSampler.SelectBiomeIndex(seed, biomes, region, settings.GeneratorVersion)].Id,
                    other[FloorBiomeSampler.SelectBiomeIndex(otherSeed, other, region, otherSettings.GeneratorVersion)].Id);
                int2 cell = region * ChunkUtility.ChunkSize;
                Assert.AreEqual(FloorBiomeSampler.SelectBiomeIndexForCell(seed, settings, biomes, cell, out _, out _),
                    FloorBiomeSampler.SelectBiomeIndexForCell(otherSeed, otherSettings, other, cell, out _, out _));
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

    // 시드 1에서 기본 수원이 있고 해당 생성 버전에서는 네 꼭짓점이 모두 화산재인 셀을 검사한다.
    [UnityTest]
    public IEnumerator NaturalLakesAndAshExclusionsSurviveSaveAndRestore() =>
        CheckAshFloor(WorldGeneratorVersionEnum.Natural, new int2(-37, 12));

    [UnityTest]
    public IEnumerator LegacyAshFloorSurvivesSaveAndRestore() =>
        CheckAshFloor(WorldGeneratorVersionEnum.Grid, new int2(-81, -35));

    private IEnumerator CheckAshFloor(WorldGeneratorVersionEnum version, int2 cell)
    {
        using var world = CreateWorld("Visible terrain and resource constraints");
        var content = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        content.Initialize(ContentCatalogLoader.ReadResource, _mods);
        yield return WaitForPrefabs(world);
        var manager = world.EntityManager;
        using var query = manager.CreateEntityQuery(typeof(FloorGenerationSettings));
        var entity = query.GetSingletonEntity();
        var settings = manager.GetComponentData<FloorGenerationSettings>(entity);
        settings.GeneratorVersion = version;
        manager.SetComponentData(entity, settings);
        StartSimulation(world);
        AssertAshFloorBlocksWater(manager, entity, content, cell);

        var slot = new GameSaveSlot(_root);
        var original = GameWorldCapture.Capture(manager);
        Assert.AreEqual(version, original.GeneratorVersion);
        var snapshot = original;
        // 복원한 World의 첫 틱에서 다시 캡처한 값을 같은 슬롯에 써도 최초의 생성 규칙과 수원을 유지한다.
        for (int round = 0; round < 2; round++)
        {
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
            var saved = slot.ReadWorldAsync().GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, saved.Status);
            Assert.AreEqual(version, saved.Snapshot.GeneratorVersion);
            yield return VerifyRestoredWorld(world, saved.Snapshot, _mods, restored =>
            {
                Tick(restored);
                var loaded = restored.EntityManager;
                using var floor = loaded.CreateEntityQuery(typeof(FloorGenerationSettings));
                Assert.AreEqual(version, floor.GetSingleton<FloorGenerationSettings>().GeneratorVersion);
                AssertAshFloorBlocksWater(loaded, floor.GetSingletonEntity(),
                    restored.GetExistingSystemManaged<ContentCatalogInitializationSystem>(), cell);
                snapshot = GameWorldCapture.Capture(loaded);
                Assert.AreEqual(version, snapshot.GeneratorVersion);
                Assert.AreEqual(original.World.Seed, snapshot.World.Seed);
                CollectionAssert.AreEquivalent(original.Fluids.FluidSources, snapshot.Fluids.FluidSources);
                if (version == WorldGeneratorVersionEnum.Natural)
                {
                    AssertRestoredLakeRenderers(restored, snapshot.Fluids);
                }
            });
        }
    }

    private static void AssertRestoredLakeRenderers(World restored, SavedFluidWorld fluids)
    {
        Assert.IsNotEmpty(fluids.FluidSources);
        var manager = restored.EntityManager;
        var graphics = restored.GetExistingSystemManaged<EntitiesGraphicsSystem>();
        bool hasGraphics = graphics != null && EntitiesGraphicsSystem.EntitiesGraphicsEnabled;
        if (hasGraphics)
        {
            restored.GetExistingSystemManaged<ResourceTilePresentationSystem>().Update();
            manager.CompleteAllTrackedJobs();
        }
        using var index = manager.CreateEntityQuery(typeof(ResourceSpatialIndex));
        var nodes = index.GetSingleton<ResourceSpatialIndex>().Map;
        // 8방향의 원본 수원으로 첫 표시를 독립 검산한다. 프리팹의 기본 머티리얼도 같은 셰이더를 쓴다.
        var savedSources = fluids.FluidSources.ToDictionary(s => s.Cell, s => s.FluidId);
        int2[] offsets =
        {
            new(0, 1), new(1, 0), new(0, -1), new(-1, 0),
            new(1, 1), new(1, -1), new(-1, -1), new(-1, 1)
        };
        foreach (var source in fluids.FluidSources)
        {
            Assert.IsTrue(nodes.TryGetValue(source.Cell, out Entity entity));
            Assert.AreEqual(source.FluidId, manager.GetComponentData<ResourceNode>(entity).FluidId);
            Assert.IsTrue(manager.HasComponent<WaterShoreNeighbors>(entity));
            if (!hasGraphics) continue;
            int mask = 0;
            for (int i = 0; i < offsets.Length; i++)
            {
                if (savedSources.TryGetValue(source.Cell + offsets[i], out int fluid) && fluid == source.FluidId)
                {
                    mask |= 1 << i;
                }
            }
            Assert.AreEqual((float)mask, manager.GetComponentData<WaterShoreNeighbors>(entity).Value);
            var selection = manager.GetComponentData<MaterialMeshInfo>(entity);
            var material = selection.Material >= 0 ? graphics.GetMaterial(selection.MaterialID) :
                manager.GetSharedComponent<RenderMeshArray>(entity).GetMaterial(selection);
            Assert.AreEqual("Planet Miner/Water Shore", material.shader.name);
            int tile = ResourceTileSelector.SelectConnected((ResourceTileNeighbors)mask);
            Assert.AreEqual(ResourceTileAtlasLayout.GetTileUv(tile, true).position, material.GetTextureOffset("_BaseMap"));
        }
    }

    private static void AssertAshFloorBlocksWater(EntityManager manager, Entity entity,
        ContentCatalogInitializationSystem content, int2 cell)
    {
        var settings = manager.GetComponentData<FloorGenerationSettings>(entity);
        var biomes = manager.GetBuffer<FloorBiomeElement>(entity, true);
        var variants = manager.GetBuffer<FloorVariantElement>(entity, true);
        var resources = manager.GetBuffer<ResourceGenerationConfigElement>(entity, true);
        var rules = new ResourceGenerationUtility.BiomeRules(manager, entity);
        int ash = content.Packs.Resolve(Key, ContentKindEnum.Biome);
        uint seed = manager.GetComponentData<ResourceGenerationSettings>(entity).WorldSeed;
        var chunk = ChunkUtility.ToChunkPosition(cell);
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
