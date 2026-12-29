using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

/// <summary>제작 도구와 같은 격리 표본을 게임 로더에 전달한다. 로컬 설치나 저장을 자동 탐색하지 않는다.</summary>
public sealed class ModKitLoaderTests
{
    private static readonly string Workspace = Directory.GetParent(Application.dataPath).FullName;
    private static readonly string Root = Path.Combine(Workspace, "Library", "ModSystemValidation", "ToolTemp", "LoaderCases");

    [SetUp]
    public void VerifyWorkspace()
    {
        AssertRegular(Path.Combine(Workspace, "Library"));
        AssertRegular(Path.Combine(Workspace, "Library", "ModSystemValidation"));
        AssertRegular(Path.Combine(Workspace, "Library", "ModSystemValidation", "ToolTemp"));
        AssertRegular(Root);
    }

    private static void AssertRegular(string path)
    {
        Assert.IsFalse(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), path);
    }

    private static string TestMods(string name)
    {
        Assert.IsTrue(Regex.IsMatch(name, @"\A[a-z][a-z0-9_]*\z"), name);
        var path = Path.Combine(Root, name);
        AssertRegular(path);
        path = Path.Combine(path, "Mods");
        AssertRegular(path);
        return path;
    }

    private static void Publish(string file, JObject data)
    {
        var destination = Path.Combine(Root, file);
        string serialized = data.ToString();
        if (File.Exists(destination))
        {
            AssertRegular(destination);
            // JSON을 다시 읽으면 Single이 Double이 된다. 양쪽 모두 같은 직렬화 단계를 거쳐 비교한다.
            Assert.IsTrue(JToken.DeepEquals(JObject.Parse(File.ReadAllText(destination)), JObject.Parse(serialized)), file);
            return;
        }
        using var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(serialized);
    }

    private static JObject PackDigests(ContentPackSet packs)
    {
        var result = new JObject();
        foreach (var pack in packs.Packs)
        {
            result.Add(pack.Id, pack.Digest);
        }
        return result;
    }

    [Test]
    public void LoadManifestCases()
    {
        string matrix = Path.Combine(Root, "cases.json");
        AssertRegular(matrix);
        var cases = JObject.Parse(File.ReadAllText(matrix));
        var observations = new JObject();
        var mismatches = new List<string>();
        foreach (string required in new[] { "sounding", "combined", "condensate", "extended_set", "definitions_512",
            "definitions_513", "goals_64", "goals_65", "max_recipe", "ports_15", "ports_16", "atlases", "atlas_reused_icon" })
        {
            Assert.IsNotNull(cases[required], required);
        }
        foreach (var example in cases.Properties())
        {
            string path = TestMods(example.Name);
            bool accepted;
            JObject digests = new JObject();
            JArray keys = new JArray();
            int goalCount = 0;
            string failure = null;
            try
            {
                var content = LocalContentLoader.Load(ContentCatalogLoader.ReadResource, path);
                Assert.IsNotNull(content.Packs);
                digests = PackDigests(content.Packs);
                keys = JArray.FromObject(content.Packs.Keys);
                goalCount = content.Goals?.Definitions.Count ?? 0;
                accepted = true;
            }
            catch (InvalidDataException error)
            {
                accepted = false;
                failure = error.Message.Replace(path, "Mods");
            }
            observations[example.Name] = new JObject
            {
                ["accepted"] = accepted, ["digests"] = digests, ["keys"] = keys,
                ["goalCount"] = goalCount, ["failure"] = failure
            };
            if (accepted != (bool)example.Value)
            {
                mismatches.Add(example.Name + " / " + failure);
            }
        }
        Publish("observations.json", observations);
        Assert.IsEmpty(mismatches, string.Join("\n", mismatches));
    }

    [Test]
    public void SampleRecipePortsGoalsAndTranslationResolveTogether()
    {
        var sources = ModSource.Local(TestMods("condensate")).ToArray();
        var original = LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource, sources);
        var digests = PackDigests(original.Packs);
        var languages = new JObject();
        foreach (string language in new[] { "ko", "en" })
        {
            foreach (var source in sources) source.TranslationCode = language;
            var data = LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource, sources);
            Assert.IsTrue(JToken.DeepEquals(digests, PackDigests(data.Packs)));
            CollectionAssert.AreEqual(original.Packs.Keys, data.Packs.Keys);
            int id = data.Packs.Resolve("condensate:recipe/wash", ContentKindEnum.Recipe);
            var recipe = data.Recipes.Recipes.Single(r => r.Id == id);
            var machine = data.Buildings.Definitions.Single(r => r.BuildingId == recipe.BuildingId);
            string title = data.Recipes.Names[id];
            Assert.AreEqual(language == "en" ? "Wash silica" : "규산 세척", title);
            Assert.AreEqual(language == "en" ? "Silica washer" : "규산 세정기", machine.DisplayName.ToString());
            Assert.AreEqual(3, machine.FluidPorts.Entries.Length);
            Assert.AreEqual(2, recipe.OutputCount);
            Assert.IsTrue(recipe.WaitForOutputs);
            Assert.AreEqual(2, recipe.IngredientCount);
            Assert.IsFalse(data.Recipes.Ingredients[recipe.IngredientStart].IsCatalyst);
            Assert.IsTrue(data.Recipes.Ingredients[recipe.IngredientStart + 1].IsCatalyst);
            Assert.AreEqual(2, recipe.CheckCount);
            Assert.AreEqual(0.8f, recipe.MinimumPowerRatio);
            Assert.AreEqual(2, data.Goals.Definitions.Count);
            var first = data.Goals.Definitions[0];
            var delivery = data.Goals.Definitions[1];
            Assert.AreEqual(language == "en" ? "Start the line" : "정제선 가동", first.DisplayName);
            Assert.AreEqual(first.Id, delivery.Prerequisites.Single());
            Assert.AreEqual(2, first.Buildings.Single().Count);
            Assert.IsTrue(first.Buildings.Single().Powered);
            Assert.AreEqual(12, delivery.Deliveries.Single().Amount);
            languages[language] = new JObject
            {
                ["recipe"] = title, ["building"] = machine.DisplayName.ToString(),
                ["goal"] = first.DisplayName, ["delivery"] = delivery.Description
            };
        }
        Publish("sample.json", new JObject { ["digests"] = digests, ["languages"] = languages });
    }

    [Test]
    public void DepositAndFluidSourceResolveWithoutReplacingOrdinaryIcons()
    {
        var data = LocalContentLoader.Load(ContentCatalogLoader.ReadResource, TestMods("atlases"));
        var item = data.Items.Single(i => i.Deposit.HasValue);
        var fluid = data.Fluids.Single();
        Assert.AreEqual(16, item.Image.Width);
        Assert.AreEqual(672, item.DepositAtlas.Width);
        Assert.IsNull(fluid.Image);
        Assert.AreEqual(1024, fluid.SourceAtlas.Width);
    }

    [UnityTest]
    public IEnumerator ComparePublishedVariantIntervals()
    {
        var result = new JObject();
        foreach (string name in new[] { "volcanic", "ordered", "narrow" })
        {
            using var world = CreateWorld("ModKit floor intervals");
            var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
            catalog.Initialize(ContentCatalogLoader.ReadResource, TestMods(name));
            Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
            yield return WaitForPrefabs(world);
            var manager = world.EntityManager;
            using var query = manager.CreateEntityQuery(typeof(FloorGenerationSettings));
            var config = query.GetSingletonEntity();
            var biomes = manager.GetBuffer<FloorBiomeElement>(config, true);
            var variants = manager.GetBuffer<FloorVariantElement>(config, true);
            int index = biomes.Length - 1;
            var biome = biomes[index];
            Assert.AreEqual(catalog.Packs.Resolve("volcanic:biome/ash", ContentKindEnum.Biome), biome.Id);
            Assert.AreEqual(name == "narrow" ? 3 : 2, biome.VariantCount);
            var first = variants[biome.VariantStart];
            var second = variants[biome.VariantStart + 1];
            int secondCount = 0;
            // 두 행의 PNG가 같아도 변형 번호는 고유하므로 그림 대신 등록 인덱스로 센다.
            Assert.AreNotEqual(first.PackTextureIndex, second.PackTextureIndex);
            for (int y = 0; y < 256; y++)
            {
                for (int x = 0; x < 256; x++)
                {
                    var selected = FloorBiomeSampler.SelectBiomeVariant(1u, biome, variants, index, new int2(x, y));
                    if (selected.PackTextureIndex == second.PackTextureIndex)
                    {
                        secondCount++;
                    }
                }
            }
            bool lost = BitConverter.SingleToInt32Bits(first.Weight) == BitConverter.SingleToInt32Bits(first.Weight + second.Weight);
            Assert.AreEqual(name == "ordered", lost);
            float total = 0;
            for (int i = 0; i < biome.VariantCount; i++)
            {
                total += variants[biome.VariantStart + i].Weight;
            }
            int possible = CountSecondInterval(first.Weight, first.Weight + second.Weight, total, biome.VariantCount == 2);
            if (name == "volcanic")
            {
                Assert.That(secondCount, Is.InRange(1, 65535));
                Assert.AreEqual(1 << 22, possible);
            }
            else
            {
                Assert.Zero(possible);
                Assert.Zero(secondCount);
            }
            result[name] = new JObject
            {
                ["first"] = first.Weight, ["second"] = second.Weight, ["sameFloatAfterSum"] = lost,
                ["total"] = total, ["possibleSecondDraws"] = possible,
                ["samples"] = 65536, ["secondCount"] = secondCount
            };
        }
        Publish("variants.json", result);
    }

    // FloorBiomeSampler의 24비트 정규화와 누적 비교를 전수 검사한다. 좌표를 실제로 뽑은 횟수와 구분한다.
    private static int CountSecondInterval(float start, float end, float total, bool last)
    {
        int count = 0;
        for (int i = 0; i < (1 << 24); i++)
        {
            float threshold = i / 16777216f * total;
            if (threshold >= start && (last || threshold < end))
            {
                count++;
            }
        }
        return count;
    }

    [UnityTest]
    public IEnumerator SampleSinglePack()
    {
        yield return SampleRegions("sounding");
    }

    [UnityTest]
    public IEnumerator SamplePackSet()
    {
        yield return SampleRegions("combined");
    }

    private static IEnumerator SampleRegions(string name)
    {
        using var world = CreateWorld("ModKit resource survey");
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, TestMods(name));
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(world);
        var manager = world.EntityManager;
        var keys = ResourceKeys(catalog);
        using var buildings = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(buildings.GetSingletonBuffer<BuildingConfigElement>(true),
            TestBuildingIds.MainFacility, out var facility));
        var samples = new JArray();
        // 시드는 생성 함수의 인자로만 주입한다. 플레이 설정과 World의 원본 시드를 변경하지 않는다.
        for (uint seed = 1; seed <= 16; seed++)
        {
            foreach (int radius in new[] { 1, 4 })
            {
                samples.Add(Sample(manager, keys, seed, radius, facility.Footprint));
                yield return null;
            }
        }
        Assert.AreEqual(1u, ReadSingleton<ResourceGenerationSettings>(manager).WorldSeed);
        Publish(name + "-survey.json", new JObject
        {
            ["format"] = "planetminer-survey-v1",
            ["digests"] = PackDigests(catalog.Packs),
            ["tables"] = JObject.Parse(File.ReadAllText(Path.Combine(Root, "tables.json"))),
            ["samples"] = samples
        });
    }

    private static Dictionary<int, string> ResourceKeys(ContentCatalogInitializationSystem system)
    {
        var keys = new Dictionary<int, string>();
        for (int i = 1; i <= system.Catalog.Count; i++)
        {
            var definition = system.Catalog[i];
            if (definition.Kind != ContentKindEnum.Item && definition.Kind != ContentKindEnum.Fluid)
            {
                continue;
            }
            int id = definition.LegacyId;
            if (definition.Kind == ContentKindEnum.Item)
            {
                id = id == 0 ? system.Packs.ResolveItem(system.Packs.Resolve(definition.Key, definition.Kind)).Value
                    : ConfigIdUtility.GetSequence(id);
            }
            else if (id == 0)
            {
                id = system.Packs.Resolve(definition.Key, definition.Kind);
            }
            keys.Add(id, definition.Key);
        }
        return keys;
    }

    private static JObject Sample(EntityManager manager, Dictionary<int, string> keys, uint seed, int radius, int2 mainSize)
    {
        using var configQuery = manager.CreateEntityQuery(typeof(ResourceGenerationSettings));
        using var prefabQuery = manager.CreateEntityQuery(typeof(ResourcePrefabElement));
        var config = configQuery.GetSingletonEntity();
        var rows = manager.GetBuffer<ResourceGenerationConfigElement>(config, true);
        var rules = new ResourceGenerationUtility.BiomeRules(manager, config);
        using var prefabs = new NativeArray<Entity>(rows.Length, Allocator.Temp);
        Assert.IsTrue(ResourceGenerationUtility.TryResolvePrefabs(rows, prefabQuery.GetSingletonBuffer<ResourcePrefabElement>(true), prefabs));
        using var cells = new NativeParallelHashSet<int2>(ChunkUtility.CellCount, Allocator.Temp);
        using var sources = new NativeList<ResourceGenerationUtility.FluidSourceCandidate>(Allocator.Temp);
        using var nodes = manager.CreateEntityQuery(typeof(ResourceNode), typeof(GridPosition));
        Assert.IsTrue(nodes.IsEmptyIgnoreFilter);
        var counts = new Dictionary<string, int>();
        foreach (var row in rows)
        {
            counts.Add(keys[row.TileId], 0);
        }
        var commands = new EntityCommandBuffer(Allocator.Temp);
        try
        {
            for (int y = -radius; y <= radius; y++)
            {
                for (int x = -radius; x <= radius; x++)
                {
                    cells.Clear();
                    sources.Clear();
                    ResourceGenerationUtility.GenerateChunkResources(ref commands, new int2(x, y), seed,
                        rows, prefabs, cells, sources, rules);
                    // 수원 후보는 지상 자원이나 시작 주 시설이 점유하지 않은 칸에만 등록한다.
                    foreach (var source in sources)
                    {
                        int2 cell = source.Cell;
                        if (math.all(cell >= 0) && math.all(cell < mainSize) || !cells.Add(cell))
                        {
                            continue;
                        }
                        ResourceGenerationUtility.SpawnResourceNode(ref commands, prefabs[source.ConfigIndex], cell,
                            new ResourceNode(rows[source.ConfigIndex].FluidId));
                    }
                }
            }
            commands.Playback(manager);
        }
        finally
        {
            commands.Dispose();
        }
        // 시작 게이트를 유지한 전용 World에 방금 생성한 노드만 집계하고 제거한다.
        using var entities = nodes.ToEntityArray(Allocator.Temp);
        using var clear = new EntityCommandBuffer(Allocator.Temp);
        foreach (var entity in entities)
        {
            counts[keys[manager.GetComponentData<ResourceNode>(entity).TileId]]++;
            clear.DestroyEntity(entity);
        }
        clear.Playback(manager);
        return new JObject { ["seed"] = seed, ["radius"] = radius, ["counts"] = JObject.FromObject(counts) };
    }
}
