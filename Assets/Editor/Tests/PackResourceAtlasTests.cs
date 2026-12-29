using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using UnityEngine;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class PackResourceAtlasTests
{
    private const string Atlases = "Assets/Resources/Sprites/Resource/Atlases/";

    [TestCase("foundry", "items[0].deposit", "zinc.png")]
    [TestCase("foundry", "items[0].deposit", "../atlas.png")]
    [TestCase("saltworks", "fluids[0].source", "brine.png")]
    [TestCase("saltworks", "fluids[0].source", "folder/atlas.png")]
    public void RejectsIconDimensionsAndExternalPaths(string name, string path, string image)
    {
        using var packs = new PreviewPackFolder();
        packs.Install(name, manifest => manifest.SelectToken(path)["texture"] = image);
        var error = Assert.Throws<InvalidDataException>(() => LocalContentLoader.Load(ContentCatalogLoader.ReadResource, packs.Mods));
        StringAssert.Contains(path + ".texture", error.Message);
    }

    [Test]
    public void SourceFilesConsumeTheSharedDecodedPixelBudget()
    {
        using var packs = new PreviewPackFolder();
        packs.Install("saltworks", manifest =>
        {
            var fluids = (JArray)manifest["fluids"];
            var original = (JObject)fluids[0];
            original.Remove("texture");
            fluids.Clear();
            for (int i = 0; i < 17; i++)
            {
                var fluid = (JObject)original.DeepClone();
                fluid["id"] = $"saltworks:fluid/brine_{i}";
                string file = $"source_{i}.png";
                fluid["source"]["texture"] = file;
                fluids.Add(fluid);
                File.Copy(Atlases + "WaterSpring.png", Path.Combine(packs.Mods, "saltworks", file));
            }
        });
        var error = Assert.Throws<InvalidDataException>(() => LocalContentLoader.Load(ContentCatalogLoader.ReadResource, packs.Mods));
        StringAssert.Contains("해상도", error.Message);
    }

    [TestCase("foundry", "items[0].deposit")]
    [TestCase("saltworks", "fluids[0].source")]
    public void AtlasOnlyEditsChangeThePackDigestAndFileIndex(string name, string path)
    {
        using var packs = new PreviewPackFolder();
        packs.Install(name, manifest => manifest.SelectToken(path)["texture"] = "surface.png");
        string atlas = Path.Combine(packs.Mods, name, "surface.png");
        File.Copy(Atlases + "Coal.png", atlas);
        var before = LocalContentLoader.Load(ContentCatalogLoader.ReadResource, packs.Mods).Packs;
        File.Copy(Atlases + "Iron_Ore.png", atlas, true);
        var after = LocalContentLoader.Load(ContentCatalogLoader.ReadResource, packs.Mods).Packs;
        var original = before.Packs.Single().Files;
        var changed = after.Packs.Single().Files;
        Assert.AreEqual(original.ManifestDigest, changed.ManifestDigest);
        Assert.AreNotEqual(original.Images["surface.png"], changed.Images["surface.png"]);
        Assert.IsNotNull(ContentPackSet.Incompatibility(before, after));
    }

    [UnityTest]
    public IEnumerator OmittedAtlasesKeepExistingIconsWaterAndFingerprints()
    {
        using var packs = new PreviewPackFolder();
        packs.Install("foundry");
        packs.Install("saltworks");
        using var world = CreateWorld("Existing resource visuals");
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, packs.Mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(world);
        var legacy = catalog.Packs.Packs;
        Assert.AreEqual("8e48e3198e02bfa1667785ff8833b44714b78bd278764ef3738340f31ba7ce83", legacy[0].Digest);
        Assert.AreEqual("71e52b7c20e79157434e692d246e95ad8a5fe758f33de9524d8089be006eead1", legacy[1].Digest);
        var ore = catalog.Items.Single(item => item.Deposit.HasValue);
        var brine = catalog.Fluids.Single(fluid => fluid.Source.HasValue);
        var manager = world.EntityManager;
        Material deposit = MaterialFor(manager, PrefabFor(manager, ore.Config.ItemType.Value));
        Assert.AreSame(catalog.Visuals.Texture(ore.Image), deposit.GetTexture("_BaseMap"));
        Assert.AreEqual(Vector2.one, deposit.GetTextureScale("_BaseMap"));
        Assert.AreEqual(Vector2.zero, deposit.GetTextureOffset("_BaseMap"));
        Assert.AreEqual(PrefabFor(manager, brine.SourceTemplate), PrefabFor(manager, brine.Definition.FluidId));
    }

    [UnityTest]
    public IEnumerator PublishesSeparateAtlasUvsAndReleasesOnlyTheRestoredWorldsCopies()
    {
        using var packs = new PreviewPackFolder();
        packs.Install("foundry", manifest => SetAtlas(manifest["items"][0]["deposit"]));
        packs.Install("saltworks", manifest =>
        {
            ((JObject)manifest["fluids"][0]).Remove("texture");
            SetAtlas(manifest["fluids"][0]["source"]);
        });
        // 원형과 다른 규격을 골라 이웃 판정이 새 PNG의 배치를 따르는지 확인한다.
        File.Copy(Atlases + "WaterSpring.png", Path.Combine(packs.Mods, "foundry", "atlas.png"));
        File.Copy(Atlases + "Coal.png", Path.Combine(packs.Mods, "saltworks", "atlas.png"));
        using var world = CreateWorld("Custom resource atlas geometry");
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, packs.Mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(world);
        var manager = world.EntityManager;
        var item = catalog.Items.Single(entry => entry.Deposit.HasValue);
        var fluid = catalog.Fluids.Single(entry => entry.Source.HasValue);
        var oreTexture = catalog.Visuals.Texture(item.DepositAtlas);
        var springTexture = catalog.Visuals.Texture(fluid.SourceAtlas);
        int ore = item.Config.ItemType.Value;
        int spring = fluid.Definition.FluidId;
        Assert.IsNull(item.DepositAtlas.Bytes);
        Assert.IsNull(fluid.SourceAtlas.Bytes);
        Assert.IsNull(catalog.Visuals.FluidIcon(spring));
        using var items = manager.CreateEntityQuery(typeof(ItemPrefabElement));
        Assert.IsTrue(PrefabLookupUtility.TryGetItemPrefab(items.GetSingletonBuffer<ItemPrefabElement>(true),
            item.Config.ItemType, out Entity loose));
        Assert.AreSame(catalog.Visuals.Texture(item.Image), MaterialFor(manager, loose).GetTexture("_BaseMap"));
        Assert.AreNotSame(oreTexture, catalog.Visuals.Texture(item.Image));
        CheckTile(MaterialFor(manager, PrefabFor(manager, ore)), oreTexture, 0);
        CheckTile(MaterialFor(manager, PrefabFor(manager, spring)), springTexture, 0);
        CheckTile(MaterialFor(manager, PrefabFor(manager, item.Template.Value)),
            Resources.Load<Texture2D>("Sprites/Resource/Atlases/Stone"), 0);
        CheckTile(MaterialFor(manager, PrefabFor(manager, fluid.SourceTemplate)),
            Resources.Load<Texture2D>("Sprites/Resource/Atlases/WaterSpring"), 0);
        StartSimulation(world);
        AssertGeneratedTiles(world, ore, oreTexture, spring, springTexture);

        var snapshot = GameWorldCapture.Capture(manager);
        Texture restoredTexture = null;
        Material restoredMaterial = null;
        yield return VerifyRestoredWorld(world, snapshot, packs.Mods, restored =>
        {
            var target = restored.EntityManager;
            restoredMaterial = MaterialFor(target, PrefabFor(target, ore));
            restoredTexture = restoredMaterial.GetTexture("_BaseMap");
            Assert.AreNotSame(oreTexture, restoredTexture);
            CheckTile(restoredMaterial, restoredTexture, 0);
        });
        Assert.IsTrue(restoredTexture == null && restoredMaterial == null);
        Assert.IsTrue(oreTexture != null && springTexture != null);
    }

    private static void SetAtlas(JToken source)
    {
        source["texture"] = "atlas.png";
        source["weight"] = 1;
        source["cellFillChance"] = 1;
    }

    private static Entity PrefabFor(EntityManager manager, int tile)
    {
        using var query = manager.CreateEntityQuery(typeof(ResourcePrefabElement));
        Assert.IsTrue(PrefabLookupUtility.TryGetResourcePrefab(query.GetSingletonBuffer<ResourcePrefabElement>(true), tile, out Entity prefab));
        return prefab;
    }

    private static Material MaterialFor(EntityManager manager, Entity entity, EntitiesGraphicsSystem graphics = null)
    {
        var selection = manager.GetComponentData<MaterialMeshInfo>(entity);
        return selection.Material >= 0 && graphics != null
            ? graphics.GetMaterial(selection.MaterialID)
            : manager.GetSharedComponent<RenderMeshArray>(entity).GetMaterial(selection);
    }

    private static void CheckTile(Material material, Texture atlas, int tile)
    {
        var uv = ResourceTileAtlasLayout.GetTileUv(tile, atlas.width == ResourceTileAtlasLayout.ConnectedAtlasSize);
        Assert.AreSame(atlas, material.GetTexture("_BaseMap"));
        Assert.AreEqual(uv.size, material.GetTextureScale("_BaseMap"));
        Assert.AreEqual(uv.position, material.GetTextureOffset("_BaseMap"));
    }

    private readonly struct TileCells : IResourceTileCells
    {
        private readonly Dictionary<int2, int> _ids;
        internal TileCells(Dictionary<int2, int> ids) => _ids = ids;
        public bool Contains(int2 cell, int resourceId) => _ids.TryGetValue(cell, out int id) && resourceId == id;
    }

    private static void AssertGeneratedTiles(World world, int ore, Texture oreAtlas, int spring, Texture springAtlas)
    {
        var manager = world.EntityManager;
        var graphics = world.GetExistingSystemManaged<EntitiesGraphicsSystem>();
        bool active = graphics != null && EntitiesGraphicsSystem.EntitiesGraphicsEnabled;
        if (active)
        {
            world.GetExistingSystemManaged<ResourceTilePresentationSystem>().Update();
            manager.CompleteAllTrackedJobs();
        }
        using var query = manager.CreateEntityQuery(typeof(ResourceNode), typeof(GridPosition));
        using var nodes = query.ToEntityArray(Allocator.Temp);
        var cells = new Dictionary<int2, int>();
        foreach (var entity in nodes)
        {
            cells.Add(manager.GetComponentData<GridPosition>(entity).Value, manager.GetComponentData<ResourceNode>(entity).TileId);
        }
        var map = new TileCells(cells);
        var ores = new HashSet<int>();
        var springs = new HashSet<int>();
        uint seed = WorldResourcePreview.CurrentSeed(manager);
        foreach (var entity in nodes)
        {
            int2 cell = manager.GetComponentData<GridPosition>(entity).Value;
            int id = cells[cell];
            if (id != ore && id != spring) continue;
            var neighbors = ResourceTileSelector.ReadTileNeighbors(cell, id, id == ore, map);
            int tile = id == ore ? ResourceTileSelector.SelectConnected(neighbors) : ResourceTileSelector.Select(neighbors, seed, cell);
            CheckTile(MaterialFor(manager, entity, graphics), id == ore ? oreAtlas : springAtlas, active ? tile : 0);
            (id == ore ? ores : springs).Add(tile);
        }
        TestContext.WriteLine($"Atlas material selection / Entities Graphics = {active} / ore {ores.Count} / spring {springs.Count}");
        Assert.Greater(ores.Count, 1);
        Assert.Greater(springs.Count, 1);
    }
}
