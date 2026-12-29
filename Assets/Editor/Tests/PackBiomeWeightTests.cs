using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Mathematics;

public sealed class PackBiomeWeightTests : EcsWorldTestFixture
{
    [TestCase(3d, 1d, 0d, null, 4194304, 16296)]
    [TestCase(1000000d, 0.001d, 0d, "WEIGHT_PRECISION", 0, 0)]
    [TestCase(1000000d, 0.0625d, 999998d, "WEIGHT_UNREACHABLE", 0, 0)]
    public void WarningsMatchPublishedVariantIntervalsAndSeededLayout(double first, double second, double third,
        string expectedWarning, int possibleDraws, int hits)
    {
        using var pack = new PreviewPackFolder();
        pack.Install("volcanic", manifest =>
        {
            var variants = (JArray)manifest["biomes"][0]["floorVariants"];
            variants[0]["weight"] = first;
            variants[1]["weight"] = second;
            if (third > 0d) variants.Add(new JObject { ["texture"] = "ash.png", ["weight"] = third });
        });
        var content = Load(pack, out var data);
        if (expectedWarning == null)
        {
            Assert.IsEmpty(content.Biomes.Warnings);
        }
        else
        {
            string warning = content.Biomes.Warnings.Single();
            StringAssert.Contains("volcanic:biome/ash", warning);
            StringAssert.Contains("manifest.json", warning);
            StringAssert.Contains("biomes[0].floorVariants[1].weight", warning);
            StringAssert.Contains(expectedWarning, warning);
        }

        PrepareProductFluidDefinitions();
        var entity = WorldGenerationConfigLoader.PublishConfig(_entityManager, data);
        var biomes = _entityManager.GetBuffer<FloorBiomeElement>(entity, true);
        var tiles = _entityManager.GetBuffer<FloorVariantElement>(entity, true);
        int index = biomes.Length - 1;
        var biome = biomes[index];
        Assert.AreEqual(content.Packs.Resolve("volcanic:biome/ash", ContentKindEnum.Biome), biome.Id);
        Assert.AreEqual(third > 0d ? 3 : 2, biome.VariantCount);
        Assert.AreEqual(1, tiles[biome.VariantStart].PackTextureIndex);
        Assert.AreEqual(2, tiles[biome.VariantStart + 1].PackTextureIndex);
        var start = tiles[biome.VariantStart].Weight;
        float end = start + tiles[biome.VariantStart + 1].Weight;
        float total = end + (float)third;
        Assert.AreEqual(possibleDraws, FloorBiomeSampler.CountDraws(start, end, total, biome.VariantCount == 2));
        var version = _entityManager.GetComponentData<FloorGenerationSettings>(entity).GeneratorVersion;
        int selected = 0;
        for (int y = 0; y < 256; y++)
        {
            for (int x = 0; x < 256; x++)
            {
                var tile = FloorBiomeSampler.SelectBiomeVariant(1u, biome, tiles, index, new int2(x, y), version);
                if (tile.PackTextureIndex == 2) selected++;
            }
        }
        Assert.AreEqual(hits, selected);
    }

    [Test]
    public void SelectionAndVariantWarningsPointToTheirOwnWeightTokens()
    {
        using var pack = new PreviewPackFolder();
        pack.Install("volcanic", manifest =>
        {
            var main = PreviewPackFolder.Biome("volcanic:biome/ash_a", 1000000d);
            var rare = PreviewPackFolder.Biome("volcanic:biome/ash_b", 0.001d);
            rare["floorVariants"][0]["weight"] = 1000000d;
            ((JArray)rare["floorVariants"]).Add(new JObject { ["texture"] = "ash.png", ["weight"] = 0.001d });
            manifest["biomes"] = new JArray(main, rare);
        });
        var warnings = Load(pack, out _).Biomes.Warnings;
        Assert.AreEqual(2, warnings.Count);
        string path = Path.Combine(pack.Mods, "volcanic", "manifest.json");
        var second = JObject.Parse(File.ReadAllText(path))["biomes"][1];
        foreach (var token in new[] { second["selectionWeight"], second["floorVariants"][1]["weight"] })
        {
            var line = (IJsonLineInfo)token;
            Assert.IsTrue(line.HasLineInfo());
            string expected = $"volcanic:biome/ash_b / manifest.json / $.{token.Path} ({line.LineNumber}행 {line.LinePosition}열)";
            Assert.IsTrue(warnings.Any(warning => warning.Contains(expected)), string.Join("\n", warnings));
        }
    }

    [Test]
    public void LaterPacksCanHideAnEarlierBaseBiomeWithoutRemovingIt()
    {
        using var pack = new PreviewPackFolder();
        pack.Install("volcanic", manifest =>
        {
            var biomes = new JArray();
            for (int i = 0; i < 34; i++)
            {
                biomes.Add(PreviewPackFolder.Biome($"volcanic:biome/ash_{i}", 1000000d));
            }
            manifest["biomes"] = biomes;
        });
        var content = Load(pack, out var data);
        string warning = content.Biomes.Warnings.Single();
        StringAssert.Contains("base:biome/sand", warning);
        StringAssert.Contains("floor.biomes[1].selectionWeight", warning);
        StringAssert.Contains("WEIGHT_UNREACHABLE", warning);
        Assert.AreEqual(37, data.Floor.Biomes.Count);
        Assert.AreEqual(15000002, data.Floor.Biomes[1].Id);
    }

    private WorldContent Load(PreviewPackFolder pack, out WorldGenerationConfigData data)
    {
        var content = LocalContentLoader.Load(ContentCatalogLoader.ReadResource, pack.Mods);
        Assert.IsTrue(WorldGenerationConfigLoader.TryLoadConfigFromResources(
            WorldGenerationConfigLoader.DefaultResourcePath, out data, RegisteredItemIds()));
        content.Biomes.AppendTo(ref data, content.Catalog);
        return content;
    }
}
