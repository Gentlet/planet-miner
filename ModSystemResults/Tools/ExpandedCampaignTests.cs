using System;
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
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

/// <summary>전용 Editor에서만 실행한다. 신규 월드와 복원 후보는 같은 격리 설치 폴더를 읽는다.</summary>
public sealed class ExpandedCampaignTests
{
    private const string Workspace = @"C:\Users\cyc07\orca\workspaces\planet miner\planetminer-content-mod";
    private string _root;
    private string _mods;
    private string _folder;
    private JObject _pack;
    private ContentCatalogInitializationSystem _catalog;
    private readonly List<int2> _poles = new();

    [SetUp]
    public void InstallIsolatedPack()
    {
        var project = Directory.GetParent(Application.dataPath).FullName;
        Assert.AreEqual(Workspace, project);
        string path = project;
        foreach (var child in new[] { "Library", "ModSystemValidation", "Campaigns", Guid.NewGuid().ToString("N"), "Mods", "sounding" })
        {
            path = Directory.CreateDirectory(Path.Combine(path, child)).FullName;
            Assert.IsFalse(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), path);
        }
        _folder = path;
        _mods = Directory.GetParent(_folder).FullName;
        _root = Directory.GetParent(_mods).FullName;
        _poles.Clear();
        string final = Path.Combine(project, "ModSystemResults", "Evidence", "Unpacked", "Mods", "sounding");
        string trial = Path.Combine(project, "Library", "ModSystemValidation", "Trial", "Unpacked", "Mods", "sounding");
        Assert.IsTrue(Application.isBatchMode);
        CopyPack(Directory.Exists(final) ? final : trial, _folder);
        _pack = JObject.Parse(File.ReadAllText(Path.Combine(_folder, "manifest.json")));
        Log(TestContext.CurrentContext.Test.Name);
    }

    private static void CopyPack(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }
    }

    private void Log(string detail)
    {
        File.AppendAllText(Path.Combine(_root, "events.txt"), detail + Environment.NewLine);
        TestContext.WriteLine(detail);
    }

    [Test]
    public void AuthoringErrorsAreRejectedWithoutTouchingTheRelease()
    {
        var path = Path.Combine(_folder, "manifest.json");
        void Check(string name, string field, Action<JObject> change)
        {
            var edited = (JObject)_pack.DeepClone();
            change(edited);
            File.WriteAllText(path, edited.ToString());
            var error = Assert.Throws<InvalidDataException>(() => LocalContentLoader.Load(ContentCatalogLoader.ReadResource, _mods));
            Log(name + " rejected / " + error.Message);
            StringAssert.Contains(field, error.Message);
        }
        Check("missing recipes[15].id", "$.recipes[15].id", p => p["recipes"][15]["id"].Parent.Remove());
        Check("unknown action", "scanBelt", p => p["buildings"].Single(b => (string)b["id"] == "sounding:building/collector")
            ["behavior"]["actions"][0]["type"] = "scanBelt");
        Check("recipe conditions", "recipes[0].conditions", p => p["recipes"][0]["conditions"] = new JArray());
        Check("intake workPower", "workPower", p => p["buildings"].Single(b => (string)b["id"] == "sounding:building/intake")
            ["features"]["workPower"] = new JObject { ["maximumConsumption"] = 5 });
        Check("research cycle", "선행 연구 순환", p => p["researches"][0]["prerequisites"] = new JArray("sounding:research/array"));
        File.WriteAllText(path, _pack.ToString());
        File.Delete(Path.Combine(_folder, "probe.png"));
        var missing = Assert.Throws<InvalidDataException>(() => LocalContentLoader.Load(ContentCatalogLoader.ReadResource, _mods));
        Log("missing probe.png rejected / " + missing.Message);
        StringAssert.Contains("probe.png", missing.Message);
    }

    [Test]
    public void SelectionDetectsChangedImageAndManifestAndAcceptsExactPack()
    {
        var selection = ModSelection.Discover(_mods);
        Assert.AreEqual("local:sounding", selection.Enabled.Single().SourceId);
        var saved = LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource, selection.Enabled).Packs;
        selection.ValidateCandidate(saved);
        Assert.AreEqual("sounding", saved.Packs.Single().Id);
        Log($"digest={saved.Packs.Single().Digest} keys={saved.Keys.Count}");
        string path = Path.Combine(_folder, "manifest.json");
        var manifest = File.ReadAllBytes(path);
        _pack["version"] = "9.9.9";
        File.WriteAllText(path, _pack.ToString());
        Assert.Throws<InvalidDataException>(() => selection.MatchSave(saved));
        Assert.IsNotEmpty(ModSelection.CheckInstalled(_mods, saved));
        File.WriteAllBytes(path, manifest);
        string[] images = Directory.GetFiles(_folder, "*.png");
        byte[] original = File.ReadAllBytes(images[0]);
        File.Copy(images[1], images[0], true);
        Assert.Throws<InvalidDataException>(() => selection.MatchSave(saved));
        Assert.IsNotEmpty(ModSelection.CheckInstalled(_mods, saved));
        File.WriteAllBytes(images[0], original);
        selection.MatchSave(saved);
        selection.ValidateCandidate(saved);
        Assert.IsNull(ModSelection.CheckInstalled(_mods, saved));
        Log("version mismatch / PNG mismatch / exact match");
    }

    [UnityTest]
    public IEnumerator StartsTogetherWithFiveExamplePacks()
    {
        foreach (string name in new[] { "automation", "foundry", "ironworks", "saltworks", "volcanic" })
        {
            CopyPack(Path.Combine(Workspace, "Examples", "Mods", name), Path.Combine(_mods, name));
        }
        using var world = CreateWorld("Sounding combined packs");
        yield return Start(world);
        Assert.AreEqual(6, _catalog.Packs.Packs.Count);
        AssertWorldIsValid(world);
        Log($"combined keys={_catalog.Packs.Keys.Count}");
        var report = ModInspectionReport.Create(world.EntityManager, 24681357, null, false);
        foreach (string line in report.Issues) Log("combined issue / " + line);
        Assert.IsTrue(report.Route.Any(line => line.Contains("sounding:goal/triangle")));
    }

    private IEnumerator Start(World world)
    {
        var selection = ModSelection.Discover(_mods);
        _catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        _catalog.InitializeSelected(ContentCatalogLoader.ReadResource, () => selection.Enabled);
        Assert.NotNull(_catalog.Packs, _catalog.FailureReason);
        yield return WaitForPrefabs(world);
        selection.ValidateCandidate(_catalog.Packs);
        Log($"sounding digest={_catalog.Packs.Packs.Single(p => p.Id == "sounding").Digest}");
        StartSimulation(world);
        Tick(world);
        AssertWorldIsValid(world);
    }

    private int Id(string key, ContentKindEnum kind)
    {
        var catalog = _catalog.Catalog;
        int legacy = catalog[catalog.Resolve(kind, key, "sounding")].LegacyId;
        return legacy != 0 ? legacy : _catalog.Packs.Resolve(key, kind);
    }

    private ItemIndex Item(string key)
    {
        int id = Id(key, ContentKindEnum.Item);
        return key.StartsWith("base:", StringComparison.Ordinal)
            ? (ItemIndex)ConfigIdUtility.GetSequence(id)
            : _catalog.Packs.ResolveItem(id);
    }

    [UnityTest]
    public IEnumerator GeneratesDepositsAndSourcesAndMinesEveryOre()
    {
        using var world = CreateWorld("Sounding resource survey");
        yield return Start(world);
        var manager = world.EntityManager;
        CheckTextures(manager);
        Survey(manager, 1);
        Expand(world);
        var cells = Survey(manager, 4);
        foreach (var item in _pack["items"].Where(i => i["deposit"] != null))
        {
            string key = (string)item["id"];
            var ore = Item(key);
            int2 position = cells[key].First(cell =>
                CanPlace(manager, TestBuildingIds.Miner, new int2(2), cell));
            SpawnBuilding(manager, TestBuildingIds.Miner, position, DirectionEnum.Up);
            Tick(world);
            var miner = At<MinerState>(manager, position);
            Connect(world, position);
            TickUntil(world, () => ProductCount(manager, miner, ore) > 0);
            Log($"mined {key} at {position}");
        }
        AssertWorldIsValid(world);
    }

    private static void Expand(World world)
    {
        using var requests = world.EntityManager.CreateEntityQuery(typeof(ChunkLoadRequestQueue), typeof(ChunkLoadRequestElement));
        var queue = requests.GetSingletonBuffer<ChunkLoadRequestElement>();
        for (int y = -4; y <= 4; y++)
        {
            for (int x = -4; x <= 4; x++)
            {
                queue.Add(new ChunkLoadRequestElement(new int2(x, y)));
            }
        }
        Tick(world);
        Tick(world);
        Assert.AreEqual(81, ReadSingleton<GeneratedChunkTracker>(world.EntityManager).Map.Count());
    }

    private Dictionary<string, List<int2>> Survey(EntityManager manager, int radius)
    {
        var result = new Dictionary<string, List<int2>>();
        var counts = new Dictionary<string, long>();
        var keys = new Dictionary<int, string>();
        foreach (var row in _pack["items"].Where(i => i["deposit"] != null))
        {
            string key = (string)row["id"];
            keys.Add(Item(key).Value, key);
        }
        foreach (var row in _pack["fluids"].Where(i => i["source"] != null))
        {
            string key = (string)row["id"];
            keys.Add(Id(key, ContentKindEnum.Fluid), key);
        }
        foreach (string key in keys.Values)
        {
            result.Add(key, new List<int2>());
            counts.Add(key, 0);
        }
        using var nodes = manager.CreateEntityQuery(typeof(ResourceNode), typeof(GridPosition));
        using var all = nodes.ToEntityArray(Allocator.Temp);
        foreach (Entity entity in all)
        {
            var node = manager.GetComponentData<ResourceNode>(entity);
            if (!keys.TryGetValue(node.TileId, out string key)) continue;
            result[key].Add(manager.GetComponentData<GridPosition>(entity).Value);
            counts[key] += node.Amount;
        }
        using var floor = manager.CreateEntityQuery(typeof(FloorGenerationSettings));
        Entity config = floor.GetSingletonEntity();
        uint seed = manager.GetComponentData<ResourceGenerationSettings>(config).WorldSeed;
        var biomes = manager.GetBuffer<FloorBiomeElement>(config, true);
        var settings = manager.GetComponentData<FloorGenerationSettings>(config);
        int Biome(int2 cell) => biomes[FloorBiomeSampler.SelectBiomeIndexForCell(seed, settings, biomes, cell, out _, out _)].Id;
        var terrain = new Dictionary<int, int>();
        int lower = -radius * GameConstants.ChunkSize;
        int upper = (radius + 1) * GameConstants.ChunkSize;
        for (int y = lower; y < upper; y++)
        {
            for (int x = lower; x < upper; x++)
            {
                int id = Biome(new int2(x, y));
                terrain[id] = terrain.GetValueOrDefault(id) + 1;
            }
        }
        Log($"seed={seed} region=[{lower},{upper})² total nodes={all.Length}");
        foreach (var pair in result)
        {
            pair.Value.Sort((a, b) => math.lengthsq((float2)a).CompareTo(math.lengthsq((float2)b)));
            string nearest = pair.Value.Count == 0 ? "none" : pair.Value[0].ToString();
            Log($"{pair.Key} cells={pair.Value.Count} stock={counts[pair.Key]} nearest={nearest}");
            if (radius == 4) Assert.IsNotEmpty(pair.Value, pair.Key);
        }
        foreach (var row in _pack["biomes"])
        {
            int id = Id((string)row["id"], ContentKindEnum.Biome);
            Log($"{row["id"]} cells={terrain.GetValueOrDefault(id)} " +
                string.Join(" ", result.Select(p => $"{p.Key}={p.Value.Count(c => Biome(c) == id)}")));
        }
        return result;
    }


    [UnityTest]
    public IEnumerator SurveysNewBiomesAndSixteenStartingRegions()
    {
        using var world = CreateWorld("Sounding field survey");
        yield return Start(world);
        var manager = world.EntityManager;
        var settings = ReadSingleton<ResourceGenerationSettings>(manager);
        Assert.AreEqual(1u, settings.WorldSeed);
        Assert.AreEqual(3, settings.InitialChunkSize);
        var tileNames = new Dictionary<int, string>
        {
            [ItemIndex.Iron_Ore.Value] = "iron_ore", [ItemIndex.Copper_Ore.Value] = "copper_ore",
            [ItemIndex.Coal.Value] = "coal", [ItemIndex.Stone.Value] = "stone",
            [Id("base:fluid/water", ContentKindEnum.Fluid)] = "water"
        };
        foreach (var item in _pack["items"].Where(i => i["deposit"] != null))
        {
            string key = (string)item["id"];
            tileNames.Add(Item(key).Value, key.Split('/')[1]);
        }
        tileNames.Add(Id("sounding:fluid/brine", ContentKindEnum.Fluid), "brine");
        var start = ReadNodes(manager);
        foreach (var row in _pack["biomes"])
        {
            SurveyBiome(world, (string)row["id"], tileNames);
        }
        AssertWorldIsValid(world);

        // 별도 베이크 World의 시작 게이트를 유지한다. 시드는 생성 함수의 인자로만 넘긴다.
        using var samples = CreateWorld("Sounding seed samples");
        var catalog = samples.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.NotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(samples);
        Assert.IsNull(ContentPackSet.Incompatibility(_catalog.Packs, catalog.Packs));
        string csv = Path.Combine(_root, "starting-regions.csv");
        File.WriteAllText(csv, "seed," + string.Join(",", tileNames.Values) + Environment.NewLine);
        var available = tileNames.Keys.ToDictionary(key => key, _ => 0);
        for (uint seed = 1; seed <= 16; seed++)
        {
            var sample = SampleStart(samples.EntityManager, seed);
            if (seed == settings.WorldSeed)
            {
                Assert.AreEqual(start.Count, sample.Count);
                foreach (var pair in start)
                {
                    Assert.AreEqual(pair.Value.TileId, sample[pair.Key].TileId, pair.Key.ToString());
                    Assert.AreEqual(pair.Value.Amount, sample[pair.Key].Amount, pair.Key.ToString());
                }
                Log($"seed=1 matched initial world: {start.Count} resource coordinates, types and amounts");
            }
            var counts = tileNames.Keys.Select(key => sample.Values.Count(node => node.TileId == key)).ToArray();
            Assert.AreEqual(sample.Count, counts.Sum());
            foreach (var key in sample.Values.Select(node => node.TileId).Distinct()) available[key]++;
            File.AppendAllText(csv, seed + "," + string.Join(",", counts) + Environment.NewLine);
            yield return null;
        }
        Log("initial 3x3 chunks, seeds 1..16, nonempty " +
            string.Join(" ", tileNames.Select(pair => $"{pair.Value}={available[pair.Key]}")));
        Assert.AreEqual(settings.WorldSeed, ReadSingleton<ResourceGenerationSettings>(samples.EntityManager).WorldSeed);
    }

    private static Dictionary<int2, ResourceNode> ReadNodes(EntityManager manager)
    {
        using var nodes = manager.CreateEntityQuery(typeof(ResourceNode), typeof(GridPosition));
        using var all = nodes.ToEntityArray(Allocator.Temp);
        var result = new Dictionary<int2, ResourceNode>();
        foreach (Entity entity in all)
        {
            result.Add(manager.GetComponentData<GridPosition>(entity).Value, manager.GetComponentData<ResourceNode>(entity));
        }
        return result;
    }

    private void SurveyBiome(World world, string key, Dictionary<int, string> tileNames)
    {
        var manager = world.EntityManager;
        int id = Id(key, ContentKindEnum.Biome);
        using var floorQuery = manager.CreateEntityQuery(typeof(FloorGenerationSettings));
        var floor = floorQuery.GetSingletonEntity();
        var settings = manager.GetComponentData<FloorGenerationSettings>(floor);
        var seed = manager.GetComponentData<ResourceGenerationSettings>(floor).WorldSeed;
        var biomes = manager.GetBuffer<FloorBiomeElement>(floor, true);
        const int size = GameConstants.ChunkSize;
        bool Matches(int2 cell) => biomes[FloorBiomeSampler.SelectBiomeIndexForCell(seed, settings, biomes, cell, out _, out _)].Id == id;
        // [-512,512) 안에 완전히 들어가는 3×3 범위 중 중앙이 해당 바이옴인 후보를 찾는다.
        // 기존 원점에서 가까운 순서로 9개 청크 중심점이 가장 많이 일치하는 지대를 택한다.
        var centers = new HashSet<int2>();
        for (int y = -32; y < 32; y++)
        {
            for (int x = -32; x < 32; x++)
            {
                var chunk = new int2(x, y);
                if (Matches(chunk * size + size / 2)) centers.Add(chunk);
            }
        }
        var center = centers.Where(p => math.all(p >= -31) && math.all(p <= 30))
            .OrderByDescending(p => Around(p, 1).Count(centers.Contains))
            .ThenBy(p => math.lengthsq((float2)(p * size + size / 2))).ThenBy(p => p.y).ThenBy(p => p.x).First();
        using var requests = manager.CreateEntityQuery(typeof(ChunkLoadRequestQueue), typeof(ChunkLoadRequestElement));
        var queue = requests.GetSingletonBuffer<ChunkLoadRequestElement>();
        foreach (var coord in Around(center, 1)) queue.Add(new ChunkLoadRequestElement(coord));
        Tick(world);
        Tick(world);
        var tracker = ReadSingleton<GeneratedChunkTracker>(manager);
        foreach (var coord in Around(center, 1)) Assert.IsTrue(tracker.Map.Contains(coord));
        biomes = manager.GetBuffer<FloorBiomeElement>(floor, true);
        var lower = (center - 1) * size;
        var upper = (center + 2) * size;
        var cells = new HashSet<int2>();
        for (int y = lower.y; y < upper.y; y++)
        {
            for (int x = lower.x; x < upper.x; x++)
            {
                var cell = new int2(x, y);
                if (Matches(cell)) cells.Add(cell);
            }
        }
        var nodes = ReadNodes(manager).Where(pair => cells.Contains(pair.Key)).Select(pair => pair.Value).ToList();
        Assert.IsNotEmpty(cells);
        Assert.IsNotEmpty(nodes);
        Log($"seed={seed} {key} center={center * size + size / 2} lower={lower} upperExclusive={upper} " +
            $"matching={cells.Count}/{9 * ChunkUtility.CellCount} nodes={nodes.Count} " +
            string.Join(" ", tileNames.Select(pair => $"{pair.Value}={nodes.Count(node => node.TileId == pair.Key)}")));
    }

    private static Dictionary<int2, ResourceNode> SampleStart(EntityManager manager, uint seed)
    {
        using var configQuery = manager.CreateEntityQuery(typeof(ResourceGenerationSettings));
        using var prefabQuery = manager.CreateEntityQuery(typeof(ResourcePrefabElement));
        var config = configQuery.GetSingletonEntity();
        var rows = manager.GetBuffer<ResourceGenerationConfigElement>(config, true);
        var rules = new ResourceGenerationUtility.BiomeRules(manager, config);
        var mainSize = Building(manager, TestBuildingIds.MainFacility).Footprint;
        using var prefabs = new NativeArray<Entity>(rows.Length, Allocator.Temp);
        Assert.IsTrue(ResourceGenerationUtility.TryResolvePrefabs(rows, prefabQuery.GetSingletonBuffer<ResourcePrefabElement>(true), prefabs));
        using var cells = new NativeParallelHashSet<int2>(ChunkUtility.CellCount, Allocator.Temp);
        using var sources = new NativeList<ResourceGenerationUtility.FluidSourceCandidate>(Allocator.Temp);
        using var generated = manager.CreateEntityQuery(typeof(ResourceNode), typeof(GridPosition));
        Assert.IsTrue(generated.IsEmptyIgnoreFilter);
        var commands = new EntityCommandBuffer(Allocator.Temp);
        try
        {
            // 초기 부트스트랩과 같은 y/x 순서로 요청한다. 수원은 Command에서 주 시설과 광물이 선점한 칸을 제외한다.
            for (int y = -1; y <= 1; y++)
            {
                for (int x = -1; x <= 1; x++)
                {
                    cells.Clear();
                    sources.Clear();
                    ResourceGenerationUtility.GenerateChunkResources(ref commands, new int2(x, y), seed,
                        rows, prefabs, cells, sources, rules);
                    foreach (var source in sources)
                    {
                        int2 cell = source.Cell;
                        if (math.all(cell >= 0) && math.all(cell < mainSize)) continue;
                        if (!cells.Add(cell)) continue;
                        var row = rows[source.ConfigIndex];
                        ResourceGenerationUtility.SpawnResourceNode(ref commands, prefabs[source.ConfigIndex], cell,
                            new ResourceNode(row.FluidId));
                    }
                }
            }
            commands.Playback(manager);
        }
        finally
        {
            commands.Dispose();
        }
        var result = ReadNodes(manager);
        // 시뮬레이션을 시작하지 않은 표본 World에는 방금 생성한 노드만 있다.
        using var entities = generated.ToEntityArray(Allocator.Temp);
        using var clear = new EntityCommandBuffer(Allocator.Temp);
        foreach (Entity entity in entities) clear.DestroyEntity(entity);
        clear.Playback(manager);
        return result;
    }

    private void CheckTextures(EntityManager manager)
    {
        using var items = manager.CreateEntityQuery(typeof(ItemPrefabDatabase), typeof(ItemPrefabElement));
        using var buildings = manager.CreateEntityQuery(typeof(BuildingPrefabDatabase), typeof(BuildingPrefabElement));
        var itemRows = items.GetSingletonBuffer<ItemPrefabElement>(true);
        var buildingRows = buildings.GetSingletonBuffer<BuildingPrefabElement>(true);
        foreach (var row in _pack["items"])
        {
            var item = Item((string)row["id"]);
            Assert.IsTrue(PrefabLookupUtility.TryGetItemPrefab(itemRows, item, out Entity prefab));
            Assert.AreEqual((string)row["texture"], TextureName(manager, prefab));
        }
        foreach (var row in _pack["buildings"].Where(b => b["texture"] != null))
        {
            int id = Id((string)row["id"], ContentKindEnum.Building);
            Assert.IsTrue(PrefabLookupUtility.TryGetBuildingPrefab(buildingRows, id, out Entity prefab, out _));
            Assert.AreEqual((string)row["texture"], TextureName(manager, prefab));
        }
        foreach (var row in _pack["fluids"])
        {
            int id = Id((string)row["id"], ContentKindEnum.Fluid);
            Assert.AreEqual((string)row["texture"], _catalog.Visuals.FluidIcon(id).name);
        }
        var expected = _pack["biomes"].SelectMany(b => b["floorVariants"]).Select(v => (string)v["texture"]).ToList();
        CollectionAssert.AreEquivalent(expected, Enumerable.Range(1, expected.Count).Select(i => _catalog.Visuals.FloorTexture(i).name));
        Log("verified item and building prefab textures, fluid icons and floor variants");
    }

    private static string TextureName(EntityManager manager, Entity entity)
    {
        if (!manager.HasComponent<MaterialMeshInfo>(entity))
        {
            foreach (var child in manager.GetBuffer<LinkedEntityGroup>(entity, true))
            {
                if (manager.HasComponent<MaterialMeshInfo>(child.Value))
                {
                    entity = child.Value;
                    break;
                }
            }
        }
        var info = manager.GetComponentData<MaterialMeshInfo>(entity);
        return manager.GetSharedComponent<RenderMeshArray>(entity).GetMaterial(info).GetTexture("_BaseMap").name;
    }

    private static bool CanPlace(EntityManager manager, int id, int2 size, int2 cell)
    {
        var proposal = new PlacementRequestCandidateElement(id, size, cell, DirectionEnum.Up);
        if (!BuildingToolWorld.Preview(manager, new[] { proposal }, new List<BuildingToolPreviewItem>())) return false;
        // 채취량 제한으로 멈춘 시험용 설비도 저장하면 점유 칸을 차지한다.
        using var disabled = manager.CreateEntityQuery(new EntityQueryDesc {
            All = new[] { ComponentType.ReadOnly<Disabled>(), ComponentType.ReadOnly<BuildingFootprint>(), ComponentType.ReadOnly<GridPosition>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        using var occupied = disabled.ToEntityArray(Allocator.Temp);
        foreach (var entity in occupied)
        {
            var origin = manager.GetComponentData<GridPosition>(entity).Value;
            var footprint = manager.GetComponentData<BuildingFootprint>(entity).Size;
            if (math.all(cell < origin + footprint) && math.all(origin < cell + size)) return false;
        }
        return true;
    }

    private static IEnumerable<int2> Around(int2 center, int radius)
    {
        for (int distance = 0; distance <= radius; distance++)
        {
            for (int y = -distance; y <= distance; y++)
            {
                for (int x = -distance; x <= distance; x++)
                {
                    if (math.max(math.abs(x), math.abs(y)) == distance)
                    {
                        yield return center + new int2(x, y);
                    }
                }
            }
        }
    }

    private static int2 Nearby(EntityManager manager, int id, int2 size, int2 center, int range)
    {
        return Around(center, range).First(cell => CanPlace(manager, id, size, cell));
    }

    private void Connect(World world, int2 target)
    {
        var manager = world.EntityManager;
        int2 from = _poles.Append(int2.zero).OrderBy(p => math.lengthsq((float2)(p - target))).First();
        while (!_poles.Any(p => PowerRangeUtility.Contains(p, 5, target)))
        {
            // 주 시설과 전신주의 연결 범위는 8칸이다. 수원과 기존 건물을 피해서 한 곳씩 연장한다.
            var candidates = Around(from, 8).OrderBy(p => math.lengthsq((float2)(p - target)));
            int2 next = candidates.First(p => CanPlace(manager, TestBuildingIds.PowerPole, new int2(1), p));
            Assert.Less(_poles.Count, 80, "failed to reach " + target);
            SpawnBuilding(manager, TestBuildingIds.PowerPole, next, DirectionEnum.Up);
            Tick(world);
            _poles.Add(next);
            from = next;
        }
        Tick(world);
    }

    private static BuildingConfigElement Building(EntityManager manager, int id)
    {
        using var query = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(query.GetSingletonBuffer<BuildingConfigElement>(true),
            id, out var definition));
        return definition;
    }

    private static RecipeConfigElement Recipe(EntityManager manager, int id)
    {
        using var query = manager.CreateEntityQuery(typeof(RecipeRegistry), typeof(RecipeConfigElement));
        Assert.IsTrue(RecipeConfigLookupUtility.TryGetRecipe(query.GetSingletonBuffer<RecipeConfigElement>(true),
            id, out var recipe));
        return recipe;
    }

    private static void Supply(EntityManager manager, Entity target, ItemIndex item, int quantity)
    {
        var slots = manager.GetBuffer<BuildingInputSlotElement>(target, true);
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i].ItemType != item) continue;
            InventoryTestUtility.Add(manager, target, item, i, quantity);
            return;
        }
        Assert.Fail("Missing input slot " + item);
    }

    private static bool Completed(EntityManager manager, int id)
    {
        using var query = manager.CreateEntityQuery(typeof(ResearchRegistry), typeof(ResearchProgressElement));
        foreach (var progress in query.GetSingletonBuffer<ResearchProgressElement>(true))
        {
            if (progress.ResearchId == id) return progress.IsCompleted;
        }
        Assert.Fail("Missing research " + id);
        return false;
    }

    private void Study(World world, Entity[] labs, int id)
    {
        var manager = world.EntityManager;
        if (Completed(manager, id)) return;
        var data = _catalog.Research;
        var definition = data.Definitions.Single(r => r.StableId == id);
        foreach (var parent in data.Prerequisites.GetRange(definition.PrerequisiteStart, definition.PrerequisiteCount))
        {
            Study(world, labs, parent.ResearchId);
        }
        var inputs = data.Ingredients.GetRange(definition.IngredientStart, definition.IngredientCount);
        ResearchSelectionRequestUtility.Submit(manager, id);
        Tick(world);
        Assert.AreEqual(id, ReadSingleton<ResearchState>(manager).ActiveResearchId, definition.DisplayName.ToString());
        int cycles = (int)Math.Ceiling((double)definition.RequiredProgress / definition.ProgressPerCycle);
        for (int index = 0; index < cycles; index += labs.Length)
        {
            // 마지막 주기는 남은 진척도에 필요한 시설에만 재료를 넣는다.
            int active = Math.Min(labs.Length, cycles - index);
            for (int i = 0; i < active; i++)
            {
                foreach (var ingredient in inputs)
                {
                    Supply(manager, labs[i], ingredient.ItemType, ingredient.Amount);
                }
            }
            int timeout = (int)Math.Ceiling(definition.CycleDuration * 20) + 10;
            do
            {
                Tick(world, GameConstants.MaxSimulationDeltaTime);
                Assert.Greater(--timeout, 0, definition.DisplayName.ToString());
            }
            while (labs.Any(lab => manager.GetComponentData<ResearchCycleState>(lab).ResearchId != 0 ||
                InventoryTestUtility.Count(manager, lab) > 0));
        }
        Assert.IsTrue(Completed(manager, id), definition.DisplayName.ToString());
        foreach (var reward in data.Rewards.GetRange(definition.RewardStart, definition.RewardCount))
        {
            if (reward.Type == ResearchRewardTypeEnum.RecipeUnlock) Assert.IsTrue(Recipe(manager, reward.RecipeId).IsUnlocked);
            if (reward.Type == ResearchRewardTypeEnum.BuildingUnlock) Assert.IsTrue(Building(manager, reward.BuildingId).IsUnlocked);
        }
        Log($"completed {definition.DisplayName} cycles={cycles} rewards={definition.RewardCount}");
    }

    private Entity Build(World world, int id, int2 position, DirectionEnum facing = DirectionEnum.Up)
    {
        var manager = world.EntityManager;
        var config = Building(manager, id);
        var candidate = new PlacementRequestCandidateElement(id, config.Footprint, position, facing);
        Entity request = BuildingPlacementRequestUtility.Submit(manager,
            new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), new[] { candidate });
        manager.AddComponent<WorldUiRequestOwner>(request);
        Tick(world);
        Assert.AreEqual(PlacementValidationCode.Success, manager.GetComponentData<WorldUiBuildingCommandResult>(request).Rejection,
            config.DisplayName.ToString());
        manager.DestroyEntity(request);
        var site = At<ConstructionSite>(manager, position);
        var costs = manager.GetBuffer<ConstructionMaterialRequirementElement>(site);
        var row = _pack["buildings"].SingleOrDefault(b => Id((string)b["id"], ContentKindEnum.Building) == id);
        if (row != null) Assert.AreEqual(row["materials"].Count(), costs.Length);
        // 현장까지 운반한 결과만 공급한다. 자재 요구량과 공사 완료는 실제 건설 시스템이 처리한다.
        for (int i = 0; i < costs.Length; i++)
        {
            var cost = costs[i];
            if (row != null)
            {
                var material = row["materials"].Single(m => Item((string)m["item"]) == cost.ItemType);
                Assert.AreEqual((int)material["amount"], cost.RequiredQuantity);
            }
            cost.DeliveredQuantity = cost.RequiredQuantity;
            costs[i] = cost;
        }
        Tick(world);
        Entity building = At<BuildingIdentity>(manager, position);
        Assert.AreEqual(id, manager.GetComponentData<BuildingIdentity>(building).BuildingId);
        Log($"built {config.DisplayName} at {position}");
        return building;
    }

    private Entity BuildNearBase(World world, int id)
    {
        var size = Building(world.EntityManager, id).Footprint;
        var cell = Nearby(world.EntityManager, id, size, int2.zero, 15);
        Entity building = Build(world, id, cell);
        Connect(world, cell);
        return building;
    }

    private static int ProductCount(EntityManager manager, Entity machine, ItemIndex item)
    {
        int count = 0;
        foreach (var slot in manager.GetBuffer<ProductSlotElement>(machine, true))
        {
            if (slot.ItemType == item) count += slot.Quantity;
        }
        return count;
    }

    private static double Fluid(EntityManager manager, Entity machine, int id, FluidInventoryMode mode)
    {
        return FluidInventoryUtility.GetAmount(manager.GetBuffer<FluidInventoryElement>(machine, true), id, mode);
    }

    private void Select(World world, Entity machine, JToken row)
    {
        var manager = world.EntityManager;
        int id = Id((string)row["id"], ContentKindEnum.Recipe);
        var command = manager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        manager.SetComponentData(command, new ChangeCrafterRecipeRequest(machine, id));
        Tick(world);
        Assert.AreEqual(id, manager.GetComponentData<CrafterState>(machine).SelectedRecipeId, (string)row["id"]);
    }

    private static JArray Rows(JToken row, string field) => (JArray)row?[field] ?? new JArray();

    private void SupplyRecipe(World world, Entity machine, JToken row, int skipFluid = 0)
    {
        var manager = world.EntityManager;
        foreach (var ingredient in Rows(row, "ingredients").Concat(Rows(row, "catalysts")))
        {
            Supply(manager, machine, Item((string)ingredient["item"]), (int)ingredient["amount"]);
        }
        foreach (var ingredient in Rows(row, "fluidIngredients"))
        {
            int fluid = Id((string)ingredient["fluid"], ContentKindEnum.Fluid);
            if (fluid == skipFluid) continue;
            var inventory = manager.GetBuffer<FluidInventoryElement>(machine);
            FluidInventoryUtility.SetAmount(ref inventory, fluid, FluidInventoryMode.Input, (double)ingredient["amount"]);
        }

        var building = _pack["buildings"].SingleOrDefault(b => (string)b["id"] == (string)row["building"]);
        var when = Rows(building?["behavior"], "when");
        foreach (var condition in when.Where(c => (string)c["type"] == "storedAtLeast"))
        {
            ItemIndex item = Item((string)condition["item"]);
            int required = (int)condition["amount"];
            int current = CountCargoTypeInStorage(manager, machine, item);
            if (current >= required) continue;
            Tick(world);
            Assert.IsFalse(manager.GetComponentData<CrafterState>(machine).IsCraftingActive);
            Assert.AreEqual(current, CountCargoTypeInStorage(manager, machine, item));
            Assert.AreEqual(0f, manager.GetComponentData<PowerDemand>(machine).RequestedEnergy);
            Log($"blocked by stock {row["id"]} stock={current} minimum={required}");
            Supply(manager, machine, item, required - current);
        }
    }

    private bool OutputReady(EntityManager manager, Entity machine, JToken row)
    {
        foreach (var output in Rows(row, "byproducts").Concat(row["output"] == null ? Array.Empty<JToken>() : new[] { row["output"] }))
        {
            if (ProductCount(manager, machine, Item((string)output["item"])) != (int)output["amount"]) return false;
        }
        foreach (var output in Rows(row, "fluidOutputs"))
        {
            int fluid = Id((string)output["fluid"], ContentKindEnum.Fluid);
            if (Math.Abs(Fluid(manager, machine, fluid, FluidInventoryMode.Output) - (double)output["amount"]) > 1e-6)
            {
                return false;
            }
        }
        return true;
    }

    private int2 Produce(World world, JToken row)
    {
        var manager = world.EntityManager;
        var machine = BuildNearBase(world, Id((string)row["building"], ContentKindEnum.Building));
        Select(world, machine, row);
        SupplyRecipe(world, machine, row);
        int before = InventoryTestUtility.Count(manager, machine);
        int ticks = 0;
        while (!OutputReady(manager, machine, row))
        {
            Tick(world, GameConstants.MaxSimulationDeltaTime);
            Assert.Less(++ticks, 1500, (string)row["id"]);
        }
        int consumed = Rows(row, "ingredients").Sum(i => (int)i["amount"]);
        Assert.AreEqual(before - consumed, InventoryTestUtility.Count(manager, machine), (string)row["id"]);
        foreach (var ingredient in Rows(row, "fluidIngredients"))
        {
            int fluid = Id((string)ingredient["fluid"], ContentKindEnum.Fluid);
            Assert.AreEqual(0d, Fluid(manager, machine, fluid, FluidInventoryMode.Input), (string)row["id"]);
        }
        foreach (var catalyst in Rows(row, "catalysts"))
        {
            Assert.AreEqual((int)catalyst["amount"], CountCargoTypeInStorage(manager, machine, Item((string)catalyst["item"])));
        }
        Log($"produced {row["id"]} ticks={ticks}");
        return manager.GetComponentData<GridPosition>(machine).Value;
    }

    [UnityTest]
    public IEnumerator UnlocksBuildsProducesEveryRecipeAndRestoresTheCampaign()
    {
        using var world = CreateWorld("Sounding campaign");
        yield return Start(world);
        var manager = world.EntityManager;
        foreach (var row in _pack["recipes"])
        {
            Assert.IsFalse(Recipe(manager, Id((string)row["id"], ContentKindEnum.Recipe)).IsUnlocked);
        }
        foreach (var row in _pack["buildings"])
        {
            Assert.AreEqual(row["requiredResearch"] == null, Building(manager,
                Id((string)row["id"], ContentKindEnum.Building)).IsUnlocked, (string)row["id"]);
        }
        var labs = new[]
        {
            BuildNearBase(world, TestBuildingIds.ResearchBuilding),
            BuildNearBase(world, TestBuildingIds.ResearchBuilding)
        };
        foreach (var row in _pack["researches"])
        {
            Study(world, labs, Id((string)row["id"], ContentKindEnum.Research));
            AssertWorldIsValid(world);
            yield return null;
        }
        var machines = new Dictionary<string, int2>();
        foreach (var row in _pack["recipes"])
        {
            machines.Add((string)row["id"], Produce(world, row));
            AssertWorldIsValid(world);
            yield return null;
        }
        foreach (var row in _pack["buildings"])
        {
            int id = Id((string)row["id"], ContentKindEnum.Building);
            Assert.IsTrue(Building(manager, id).IsUnlocked, (string)row["id"]);
        }
        int2[] beacons = BuildArray(world);
        SubmitGoals(world, machines);
        yield return CheckSlot(world, machines, beacons);
        CheckConditionalStop(world, machines["sounding:recipe/gyro"]);
        VerifyGenerator(world);
        VerifyIntakeAndPipe(world);
        foreach (var row in _pack["buildings"])
        {
            int id = Id((string)row["id"], ContentKindEnum.Building);
            var config = Building(manager, id);
            if (config.Fluid.Role == FluidBuildingRole.Pipe || config.Fluid.Role == FluidBuildingRole.Tank)
            {
                var cell = Nearby(manager, id, config.Footprint, new int2(-11, 18), 7);
                Build(world, id, cell);
            }
        }
        VerifyCollector(world);
        VerifySeparatedFeeds(world);
        AssertWorldIsValid(world);
    }

    private void VerifySeparatedFeeds(World world)
    {
        var manager = world.EntityManager;
        JToken Row(string name) => _pack["recipes"].Single(r => (string)r["id"] == "sounding:recipe/" + name);
        int Producer(string name) => Id((string)Row(name)["building"], ContentKindEnum.Building);
        int pipe = Id("base:building/fluid_pipe", ContentKindEnum.Building);
        var layout = new Dictionary<int, int>
        {
            [0] = Producer("gel"), [2] = pipe, [3] = Producer("gyro"), [6] = pipe, [7] = Producer("mist")
        };
        int2 Offset(int x) => new int2(x, x == 2 || x == 6 ? 1 : 0);
        int2 origin = Around(new int2(-10, 14), 16).First(p =>
            layout.All(b => CanPlace(manager, b.Value, Building(manager, b.Value).Footprint, p + Offset(b.Key))));
        var machines = new Dictionary<int, Entity>();
        foreach (var part in layout)
        {
            machines.Add(part.Key, Build(world, part.Value, origin + Offset(part.Key)));
        }
        foreach (int offset in new[] { 0, 3, 7 }) Connect(world, origin + new int2(offset, 0));
        Select(world, machines[0], Row("gel"));
        Select(world, machines[3], Row("gyro"));
        Select(world, machines[7], Row("mist"));
        // 교정대에는 고체만 넣는다. 젤만 도착한 시점에는 착수하지 않아야 한다.
        foreach (var part in Row("gyro")["ingredients"])
        {
            Supply(manager, machines[3], Item((string)part["item"]), (int)part["amount"]);
        }
        int gel = Id("sounding:fluid/gel", ContentKindEnum.Fluid);
        int gas = Id("sounding:fluid/mist", ContentKindEnum.Fluid);
        double Input(int id) => Fluid(manager, machines[3], id, FluidInventoryMode.Input);
        SupplyRecipe(world, machines[0], Row("gel"));
        TickUntil(world, () => Input(gel) > 11.99);
        Assert.AreEqual(0, Input(gas));
        Assert.AreEqual(3, InventoryTestUtility.Count(manager, machines[3]));
        Assert.IsFalse(manager.GetComponentData<CrafterState>(machines[3]).IsCraftingActive);
        SupplyRecipe(world, machines[7], Row("mist"));
        int ticks = 0;
        while (!OutputReady(manager, machines[3], Row("gyro")) && ticks++ < 350)
        {
            Tick(world, GameConstants.MaxSimulationDeltaTime);
        }
        Assert.IsTrue(OutputReady(manager, machines[3], Row("gyro")));
        Assert.AreEqual(8d, Input(gel), 0.001);
        Assert.AreEqual(10d, Input(gas), 0.001);
        Log($"separate pipes origin={origin}, gel only held, mist arrived, gyro=1 gel={Input(gel)} mist={Input(gas)}");
    }

    private int2[] BuildArray(World world)
    {
        int id = Id("sounding:building/beacon", ContentKindEnum.Building);
        var manager = world.EntityManager;
        var config = Building(manager, id);
        var sites = new List<int2>();
        foreach (int2 target in new[] { new int2(-11, -11), new int2(-11, 3), new int2(3, -11) })
        {
            var position = Around(target, 10).First(p =>
                PowerRangeUtility.Contains(int2.zero, config.Power.Grid.ConnectionRange, p) &&
                CanPlace(manager, id, config.Footprint, p));
            Build(world, id, position);
            sites.Add(position);
        }
        Tick(world);
        CheckArray(manager, sites);
        Log("three beacons connected to main grid");
        return sites.ToArray();
    }

    private void CheckArray(EntityManager manager, IEnumerable<int2> sites)
    {
        Entity main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        Entity grid = manager.GetComponentData<PowerGridConnection>(main).Grid;
        Assert.AreNotEqual(Entity.Null, grid);
        foreach (var cell in sites)
        {
            var beacon = At<BuildingIdentity>(manager, cell);
            Assert.AreEqual(Id("sounding:building/beacon", ContentKindEnum.Building),
                manager.GetComponentData<BuildingIdentity>(beacon).BuildingId);
            Assert.AreEqual(grid, manager.GetComponentData<PowerGridConnection>(beacon).Grid);
            Assert.IsTrue(manager.IsComponentEnabled<PowerGenerator>(beacon));
            Assert.AreEqual(3f, manager.GetComponentData<PowerGeneratorSupplyPlan>(beacon).AvailableEnergy, 0.001f);
        }
    }

    private IEnumerator CheckSlot(World world, Dictionary<string, int2> machines, int2[] beacons)
    {
        var manager = world.EntityManager;
        var slot = new GameSaveSlot(_root);
        var snapshot = GameWorldCapture.Capture(manager);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        string path = Path.Combine(_root, GameSaveSlot.DirectoryName, GameSaveSlot.PrimaryName);
        byte[] original = File.ReadAllBytes(path);
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        Assert.AreEqual(18, read.SchemaVersion);
        Assert.IsNull(ModSelection.CheckInstalled(_mods, read.Packs));
        var selection = ModSelection.Discover(_mods);
        selection.MatchSave(null);
        selection.ValidateCandidate(null);
        selection.Save();
        Assert.IsEmpty(ModSelection.Discover(_mods).Enabled);
        Assert.IsNotEmpty(ModSelection.CheckInstalled(_mods, read.Packs));
        var scene = new Unity.Entities.Hash128(AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
        using (var disabled = new GameLoadWorldPreparation(scene, _mods))
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 45;
            while (!disabled.IsReady)
            {
                disabled.AdvanceInitialization();
                Assert.IsFalse(disabled.HasFailed, disabled.ContentError);
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
                yield return null;
            }
            Assert.IsNull(disabled.Packs);
            var error = Assert.Throws<InvalidDataException>(() => disabled.RestoreSnapshot(read.Snapshot));
            StringAssert.Contains("sounding", error.Message);
            Log("disabled restore rejected " + error.Message);
        }
        snapshot.Packs = null;
        Assert.AreEqual(GameSaveStatusEnum.Incompatible, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        Assert.AreEqual(GameSaveStatusEnum.Incompatible, slot.WriteConfirmedAsync(snapshot).GetAwaiter().GetResult());
        CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
        selection = ModSelection.Discover(_mods);
        selection.MatchSave(read.Packs);
        selection.ValidateCandidate(LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource, selection.Enabled).Packs);
        selection.Save();
        Assert.IsNull(ModSelection.CheckInstalled(_mods, read.Packs));
        yield return VerifyRestoredWorld(world, read.Snapshot, _mods, restored =>
        {
            var current = restored.EntityManager;
            Tick(restored);
            CheckArray(current, beacons);
            CheckGoals(current);
            foreach (var row in _pack["researches"])
            {
                Assert.IsTrue(Completed(current, Id((string)row["id"], ContentKindEnum.Research)));
            }
            foreach (var row in _pack["recipes"])
            {
                string key = (string)row["id"];
                var machine = At<CrafterState>(current, machines[key]);
                Assert.AreEqual(Id(key, ContentKindEnum.Recipe), current.GetComponentData<CrafterState>(machine).SelectedRecipeId);
                Assert.IsTrue(OutputReady(current, machine, row), key);
            }
        });
        Log($"slot schema={read.SchemaVersion} size={original.Length} disabled overwrite rejected / matched restore OK");
    }

    private void CheckConditionalStop(World world, int2 position)
    {
        var manager = world.EntityManager;
        var machine = At<CrafterState>(manager, position);
        var row = _pack["recipes"].Single(r => (string)r["id"] == "sounding:recipe/gyro");
        var item = Item((string)row["output"]["item"]);
        SupplyRecipe(world, machine, row);
        TickUntil(world, () => ProductCount(manager, machine, item) == 2);
        SupplyRecipe(world, machine, row);
        int stock = InventoryTestUtility.Count(manager, machine);
        Assert.Greater(stock, 0);
        Tick(world);
        Tick(world);
        Assert.AreEqual(2, ProductCount(manager, machine, item));
        Assert.AreEqual(stock, InventoryTestUtility.Count(manager, machine));
        Assert.IsFalse(manager.GetComponentData<CrafterState>(machine).IsCraftingActive);
        Assert.AreEqual(0f, manager.GetComponentData<PowerDemand>(machine).RequestedEnergy);
        Log("gyro production blocked at two outputs, next inputs retained");
    }

    private void VerifyGenerator(World world)
    {
        var manager = world.EntityManager;
        int id = Id("sounding:building/dynamo", ContentKindEnum.Building);
        var row = _pack["recipes"].Single(r => (string)r["id"] == "sounding:recipe/gyro");
        int consumer = Id((string)row["building"], ContentKindEnum.Building);
        int2 pole = Nearby(manager, TestBuildingIds.PowerPole, new int2(1), new int2(24, 24), 5);
        Assert.IsFalse(_poles.Any(p => PowerRangeUtility.Contains(p, 8, pole)));
        SpawnBuilding(manager, TestBuildingIds.PowerPole, pole, DirectionEnum.Up);
        Tick(world);
        var generator = Build(world, id, Nearby(manager, id, Building(manager, id).Footprint, pole, 5));
        var machine = Build(world, consumer, Nearby(manager, consumer, Building(manager, consumer).Footprint, pole, 5));
        Select(world, machine, row);
        SupplyRecipe(world, machine, row);
        Tick(world);
        Tick(world);
        Assert.IsFalse(manager.GetComponentData<CrafterState>(machine).IsCraftingActive);
        var fuel = Item("sounding:item/fuel");
        InventoryTestUtility.Add(manager, generator, fuel, 0, 3);
        TickUntil(world, () => OutputReady(manager, machine, row));
        Assert.Less(CountCargoTypeInStorage(manager, generator, fuel), 3);
        Log($"isolated grid {pole} stopped without fuel and produced gyro with dynamo");
    }

    private void VerifyIntakeAndPipe(World world)
    {
        var manager = world.EntityManager;
        int brine = Id("sounding:fluid/brine", ContentKindEnum.Fluid);
        int intakeId = Id("sounding:building/intake", ContentKindEnum.Building);
        int pipeId = Id("base:building/fluid_pipe", ContentKindEnum.Building);
        var row = _pack["recipes"].Single(r => (string)r["id"] == "sounding:recipe/wafer");
        int etcherId = Id((string)row["building"], ContentKindEnum.Building);
        var size = Building(manager, etcherId).Footprint;
        Expand(world);
        var sources = new List<int2>();
        using var query = manager.CreateEntityQuery(typeof(FluidSourceElement));
        foreach (var source in query.GetSingletonBuffer<FluidSourceElement>(true))
        {
            if (source.FluidId == brine) sources.Add(source.Cell);
        }
        foreach (int2 cell in sources.OrderBy(p => math.lengthsq((float2)p)))
        {
            int2 pipeCell = cell + new int2(1, 0);
            int2 etcherCell = cell + new int2(2, 0);
            if (!CanPlace(manager, intakeId, new int2(1), cell) ||
                !CanPlace(manager, pipeId, new int2(1), pipeCell) ||
                !CanPlace(manager, etcherId, size, etcherCell)) continue;
            Build(world, intakeId, cell, DirectionEnum.Right);
            Entity pipe = Build(world, pipeId, pipeCell);
            Entity machine = Build(world, etcherId, etcherCell);
            Connect(world, etcherCell);
            Select(world, machine, row);
            SupplyRecipe(world, machine, row, skipFluid: brine);
            TickUntil(world, () => OutputReady(manager, machine, row));
            TickUntil(world, () => ReadFluidNetwork(manager, pipe).FluidId == brine);
            Log($"source {cell} -> intake -> pipe -> wafer");
            return;
        }
        Assert.Fail("No buildable brine shore");
    }

    private void VerifyCollector(World world)
    {
        var manager = world.EntityManager;
        int id = Id("sounding:building/collector", ContentKindEnum.Building);
        var position = Nearby(manager, id, Building(manager, id).Footprint, new int2(19, -9), 5);
        Entity collector = Build(world, id, position);
        Connect(world, position);
        var ore = Item("sounding:item/quartz");
        var near = CreateLooseItem(world, position - new int2(1, 0), ore);
        var ignored = CreateLooseItem(world, position - new int2(2, 0), ItemIndex.Stone);
        var far = CreateLooseItem(world, position - new int2(8, 0), ore);
        Tick(world);
        Assert.IsFalse(manager.Exists(near));
        Assert.IsTrue(manager.Exists(ignored));
        Assert.IsTrue(manager.Exists(far));
        Assert.AreEqual(1, CountCargoTypeInStorage(manager, collector, ore));
        Log("collected nearby quartz only / excluded stone and distant quartz");
    }

    [UnityTest]
    public IEnumerator CalibratorWaitsAtPartialPowerAndStartsAtEightyPercent()
    {
        using var world = CreateWorld("Sounding threshold");
        yield return Start(world);
        var manager = world.EntityManager;
        Entity[] labs = { BuildNearBase(world, TestBuildingIds.ResearchBuilding),
                          BuildNearBase(world, TestBuildingIds.ResearchBuilding) };
        foreach (var tech in _pack["researches"])
        {
            Study(world, labs, Id((string)tech["id"], ContentKindEnum.Research));
            yield return null;
        }
        JToken Row(string recipe) => _pack["recipes"].Single(r => (string)r["id"] == "sounding:recipe/" + recipe);
        Entity SetupMachine(string recipe)
        {
            var row = Row(recipe);
            var machine = BuildNearBase(world, Id((string)row["building"], ContentKindEnum.Building));
            Select(world, machine, row);
            return machine;
        }
        Entity kiln = SetupMachine("insulator");
        Entity press = SetupMachine("frame");
        Entity gyro = SetupMachine("gyro");
        // 40 전력망에 교정대 36과 소결로 16이 접속한다. 프레스 14가 뒤늦게 가세한다.
        SupplyRecipe(world, kiln, Row("insulator"));
        SupplyRecipe(world, gyro, Row("gyro"));
        Tick(world);
        var limited = manager.GetComponentData<PowerSupplyResult>(gyro);
        Assert.Greater(limited.AllocatedEnergy, 0);
        Assert.AreEqual(40f/52, limited.SupplyRatio, 0.0001f);
        Assert.IsFalse(manager.GetComponentData<CrafterState>(gyro).IsCraftingActive);
        Assert.AreEqual(3, InventoryTestUtility.Count(manager, gyro));
        for (int i = 0; i < 15; ++i) Tick(world);
        SupplyRecipe(world, press, Row("frame"));
        // 소결로 종료 뒤 동일한 40/50 부하에서 틱 간격에 따른 공급률 반올림을 관측한다.
        TickUntil(world, () => OutputReady(manager, kiln, Row("insulator")));
        Tick(world, .1f);
        var rounded = manager.GetComponentData<PowerSupplyResult>(gyro);
        bool active = manager.GetComponentData<CrafterState>(gyro).IsCraftingActive;
        Log($"40/50 at dt=0.1 ratio={rounded.SupplyRatio:R} active={active}");
        Assert.AreEqual(.8f, rounded.SupplyRatio, 0.0001f);
        Assert.AreEqual(.8f, rounded.StartSupplyRatio);
        Assert.IsTrue(active);
        // 이진수로 정확한 간격을 사용하면 2.5 / (2.25 + 0.875)가 된다.
        Tick(world, 1f / 16f);
        var start = manager.GetComponentData<PowerSupplyResult>(gyro);
        Assert.AreEqual(.8f, start.SupplyRatio);
        Assert.IsTrue(manager.GetComponentData<CrafterState>(gyro).IsCraftingActive);
        Assert.AreEqual(0, InventoryTestUtility.Count(manager, gyro));
        Log($"gyro held at {limited.SupplyRatio}, started at {start.SupplyRatio}");
        AssertWorldIsValid(world);
    }

    // 공사/연구를 준비한 다음 관측소 한 기에 드는 생산만 분리한다.
    // 운송 구간은 시험 장부가 대신하고, 변환/소비/산출은 베이크 월드에서 한 묶음씩 진행한다.
    [UnityTest]
    public IEnumerator OneBeaconFromFiniteRawMaterialsWithDroneDelivery()
    {
        using var world = CreateWorld("Sounding production order");
        yield return Start(world);
        var manager = world.EntityManager;
        var labs = new[] { BuildNearBase(world, TestBuildingIds.ResearchBuilding),
                           BuildNearBase(world, TestBuildingIds.ResearchBuilding) };
        foreach (var r in _pack["researches"])
        {
            Study(world, labs, Id((string)r["id"], ContentKindEnum.Research));
            yield return null;
        }
        var stock = new Dictionary<string, int>
        {
            ["base:item/iron_ore"] = 44, ["base:item/copper_ore"] = 75, ["base:item/coal"] = 6,
            ["sounding:item/quartz"] = 42, ["sounding:item/shale"] = 24, ["sounding:item/amber"] = 30,
            ["sounding:fluid/brine"] = 120
        };
        var rows = new Dictionary<string, JToken>();
        foreach (JToken row in _pack["recipes"])
        {
            string output = (string)row["output"]?["item"] ?? (string)row["fluidOutputs"][0]["fluid"];
            if (row["catalysts"] == null && !stock.ContainsKey(output) && !output.StartsWith("base:", StringComparison.Ordinal)) rows.Add(output, row);
        }
        foreach (string metal in new[] { "iron", "copper" })
        {
            rows.Add("base:item/" + metal, BaseRecipe(metal, metal + "_ore", 1));
            rows.Add("base:item/" + metal + "_stick", BaseRecipe(metal + "_stick", metal, 2));
        }
        var machines = new Dictionary<string, Entity>();
        var orders = new Dictionary<string, int>();
        int runs = 0;
        var beacon = _pack["buildings"].Single(b => (string)b["id"] == "sounding:building/beacon");
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        foreach (var cost in beacon["materials"])
        {
            string item = (string)cost["item"];
            int amount = (int)cost["amount"];
            Withdraw(item, amount);
            var bins = manager.GetBuffer<StorageSlotElement>(main, true);
            int free = 0;
            while (free < bins.Length && bins[free].Quantity > 0) free++;
            Assert.Less(free, bins.Length);
            InventoryTestUtility.Add(manager, main, Item(item), free, amount);
            Log($"order delivered to main {item} x {amount} after {runs} batches");
            yield return null;
        }
        foreach (var part in orders.OrderBy(p => p.Key)) Log($"order {part.Key} batches={part.Value}");
        foreach (var pair in stock.Where(p => p.Value > 0)) Log($"surplus {pair.Key}={pair.Value}");
        Assert.AreEqual(2, stock["sounding:fluid/brine"]);
        Assert.AreEqual(0, stock["base:item/iron_ore"] + stock["base:item/copper_ore"] + stock["base:item/coal"]);
        int id = Id((string)beacon["id"], ContentKindEnum.Building);
        int2 location = Nearby(manager, id, new int2(3), int2.zero, 13);
        CreateWorker(world, new float3(1.5f, 1.5f, 0));
        var candidate = new PlacementRequestCandidateElement(id, new int2(3), location, DirectionEnum.Up);
        BuildingPlacementRequestUtility.Submit(manager,
            new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), new[] { candidate });
        Tick(world);
        Entity site = At<ConstructionSite>(manager, location);
        int ticks = 0;
        while (manager.Exists(site) && ticks < 1800)
        {
            Tick(world, GameConstants.MaxSimulationDeltaTime);
            ticks++;
        }
        Assert.IsFalse(manager.Exists(site), "drone delivery timeout");
        var built = At<BuildingIdentity>(manager, location);
        Assert.AreEqual(id, manager.GetComponentData<BuildingIdentity>(built).BuildingId);
        foreach (var cost in beacon["materials"])
        {
            Assert.AreEqual(0, CountCargoTypeInStorage(manager, main, Item((string)cost["item"])));
        }
        AssertWorldIsValid(world);
        Log($"drone completed beacon at {location} in {ticks} ticks from {runs} batches across {orders.Count} recipes");

        void Withdraw(string key, int count)
        {
            while (stock.GetValueOrDefault(key) < count)
            {
                Assert.IsTrue(rows.TryGetValue(key, out var row), "raw deficit " + key);
                Assert.Less(++runs, 600, key);
                foreach (var part in Rows(row, "ingredients")) Withdraw((string)part["item"], (int)part["amount"]);
                foreach (var part in Rows(row, "fluidIngredients")) Withdraw((string)part["fluid"], (int)part["amount"]);
                if (!machines.TryGetValue(key, out var machine))
                {
                    machine = BuildNearBase(world, Id((string)row["building"], ContentKindEnum.Building));
                    Select(world, machine, row);
                    machines.Add(key, machine);
                }
                SupplyRecipe(world, machine, row);
                TickUntil(world, () => OutputReady(manager, machine, row));
                Assert.AreEqual(0, InventoryTestUtility.Count(manager, machine), key);
                foreach (var input in Rows(row, "fluidIngredients"))
                {
                    int fluid = Id((string)input["fluid"], ContentKindEnum.Fluid);
                    Assert.AreEqual(0, Fluid(manager, machine, fluid, FluidInventoryMode.Input));
                }
                int quantity;
                if (row["output"] != null)
                {
                    quantity = (int)row["output"]["amount"];
                    var output = manager.GetBuffer<ProductSlotElement>(machine);
                    Assert.AreEqual(quantity, InventorySlotUtility.TakeProduct(output, 0, Item(key), quantity));
                }
                else
                {
                    quantity = (int)row["fluidOutputs"][0]["amount"];
                    var output = manager.GetBuffer<FluidInventoryElement>(machine);
                    FluidInventoryUtility.SetAmount(ref output, Id(key, ContentKindEnum.Fluid), FluidInventoryMode.Output, 0);
                }
                orders[key] = orders.GetValueOrDefault(key) + 1;
                stock[key] = stock.GetValueOrDefault(key) + quantity;
            }
            stock[key] -= count;
        }
    }

    private static JObject BaseRecipe(string output, string material, int count)
    {
        return new JObject
        {
            ["id"] = "base:recipe/" + output,
            ["building"] = "base:building/crafter",
            ["ingredients"] = new JArray(new JObject { ["item"] = "base:item/" + material, ["amount"] = count }),
            ["output"] = new JObject { ["item"] = "base:item/" + output, ["amount"] = 1 }
        };
    }

    [UnityTest]
    public IEnumerator StoneAndNaturalBrineReachWafersByBeltsAndPipe()
    {
        using var world = CreateWorld("Sounding belt and pipe pilot");
        yield return Start(world);
        var manager = world.EntityManager;
        Entity lab = BuildNearBase(world, TestBuildingIds.ResearchBuilding);
        Study(world, new[] { lab }, Id("sounding:research/springfield", ContentKindEnum.Research));
        Expand(world);
        JToken RecipeRow(string name) => _pack["recipes"].Single(r => (string)r["id"] == "sounding:recipe/" + name);
        int intake = Id("sounding:building/intake", ContentKindEnum.Building);
        int pipe = Id("base:building/fluid_pipe", ContentKindEnum.Building);
        int etcher = Id("sounding:building/etcher", ContentKindEnum.Building);
        int mill = Id("sounding:building/mill", ContentKindEnum.Building);
        int brine = Id("sounding:fluid/brine", ContentKindEnum.Fluid);
        int belt = TestBuildingIds.Belt;
        int crafter = TestBuildingIds.Crafter;
        // 유체원 오른쪽에 관과 식각대를 두고, 반대편 두 벨트 구간을 따라 고체를 왼쪽으로 보낸다.
        int[] layout = { intake, pipe, etcher, 0, belt, belt, mill, 0, belt, belt, crafter };
        var sources = new List<int2>();
        using var query = manager.CreateEntityQuery(typeof(FluidSourceElement));
        foreach (var source in query.GetSingletonBuffer<FluidSourceElement>(true))
        {
            if (source.FluidId == brine) sources.Add(source.Cell);
        }
        int2 origin = sources.OrderBy(p => math.lengthsq((float2)p)).First(cell =>
            Enumerable.Range(0, layout.Length).All(x => layout[x] == 0 ||
                CanPlace(manager, layout[x], Building(manager, layout[x]).Footprint, cell + new int2(x, 0))));
        var line = new Entity[layout.Length];
        for (int x = 0; x < layout.Length; x++)
        {
            if (layout[x] == 0) continue;
            var direction = layout[x] == belt ? DirectionEnum.Left : layout[x] == intake ? DirectionEnum.Right : DirectionEnum.Up;
            line[x] = Build(world, layout[x], origin + new int2(x, 0), direction);
        }
        foreach (int x in new[] { 2, 6, 10 }) Connect(world, origin + new int2(x, 0));
        Select(world, line[2], RecipeRow("wafer"));
        Select(world, line[6], RecipeRow("grit"));
        Select(world, line[10], RecipeRow("sift_quartz"));
        // 건설/연구 종료 후 이 구간의 외부 투입물은 기본 제작기에 넣는 돌 한 번뿐이다.
        Supply(manager, line[10], ItemIndex.Stone, 12);
        var quartz = Item("sounding:item/quartz");
        var grit = Item("sounding:item/grit");
        var wafer = Item("sounding:item/wafer");
        var quartzSeen = new HashSet<Entity>();
        var gritSeen = new HashSet<Entity>();
        bool brineSeen = false;
        using var moving = manager.CreateEntityQuery(typeof(ItemIdentity), typeof(BeltMovementState));
        int ticks = 0;
        while (ProductCount(manager, line[2], wafer) < 4 && ticks < 480)
        {
            Tick(world, GameConstants.MaxSimulationDeltaTime);
            ticks++;
            brineSeen |= Fluid(manager, line[2], brine, FluidInventoryMode.Input) > 0;
            using var items = moving.ToEntityArray(Allocator.Temp);
            foreach (var item in items)
            {
                var type = manager.GetComponentData<ItemIdentity>(item).Type;
                if (type == quartz) quartzSeen.Add(item);
                if (type == grit) gritSeen.Add(item);
            }
        }
        Log($"stone=12 quartz on belt={quartzSeen.Count} grit on belt={gritSeen.Count} brine at etcher={brineSeen} " +
            $"wafers={ProductCount(manager, line[2], wafer)} ticks={ticks}");
        Assert.IsTrue(brineSeen);
        Assert.AreEqual(2, quartzSeen.Count);
        Assert.AreEqual(4, gritSeen.Count);
        Assert.AreEqual(4, ProductCount(manager, line[2], wafer));
        Assert.AreEqual(0, InventoryTestUtility.Count(manager, line[10]));
        Assert.AreEqual(0, ProductCount(manager, line[10], quartz));
        Assert.AreEqual(0, InventoryTestUtility.Count(manager, line[6]));
        Assert.AreEqual(0, ProductCount(manager, line[6], grit));
        Assert.AreEqual(0, InventoryTestUtility.Count(manager, line[2]));
        AssertWorldIsValid(world);
    }

    private void SubmitGoals(World world, Dictionary<string, int2> machines)
    {
        var manager = world.EntityManager;
        Assert.IsTrue(ModGoalBoard.TryGet(manager, out var board));
        Assert.AreEqual(4, _catalog.Goals.Definitions.Count);
        Assert.IsTrue(ModGoalConditions.TryGetMainStorage(manager, out var main, out int count));
        foreach (var goal in _catalog.Goals.Definitions)
        {
            // 납품 전용 표본만 일반 슬롯에 직접 둔다. 요청 해석과 집계, 실제 차감은 게임에 맡긴다.
            foreach (var delivery in goal.Deliveries)
            {
                var storage = manager.GetBuffer<StorageSlotElement>(main);
                int i = 0;
                while (i < count && storage[i].Quantity > 0) i++;
                Assert.Less(i, count);
                storage[i] = new StorageSlotElement(delivery.Item, delivery.Amount);
            }
            int total = goal.Deliveries.Sum(row => row.Amount);
            if (goal.Buildings.Any(b => b.Powered))
            {
                Assert.IsTrue(ModGoalBoard.TrySubmit(manager, board, goal.Id));
                Tick(world);
                Assert.AreEqual(ModGoalStatusEnum.Delivered, manager.GetComponentData<ModGoalBoard>(board).Status);
                Assert.AreEqual(total, manager.GetComponentData<ModGoalBoard>(board).Accepted);
                total = 0;
                var row = _pack["recipes"].Single(recipe => (string)recipe["id"] == "sounding:recipe/gyro");
                int id = Id((string)row["building"], ContentKindEnum.Building);
                var extra = BuildNearBase(world, id);
                Select(world, extra, row);
                SupplyRecipe(world, extra, row);
                TickUntil(world, () => manager.GetComponentData<CrafterState>(extra).IsCraftingActive);
                Assert.IsTrue(manager.GetComponentData<PowerSupplyResult>(extra).AllocatedEnergy > 0);
                Assert.AreNotEqual(machines["sounding:recipe/gyro"], manager.GetComponentData<GridPosition>(extra).Value);
            }
            Assert.IsTrue(ModGoalBoard.TrySubmit(manager, board, goal.Id));
            Tick(world);
            Assert.AreEqual(ModGoalStatusEnum.Completed, manager.GetComponentData<ModGoalBoard>(board).Status, goal.Key);
            Assert.AreEqual(total, manager.GetComponentData<ModGoalBoard>(board).Accepted);
            Assert.IsTrue(ModGoalBoard.TrySubmit(manager, board, goal.Id));
            Tick(world);
            Assert.AreEqual(ModGoalStatusEnum.AlreadyComplete, manager.GetComponentData<ModGoalBoard>(board).Status);
            Log($"goal claimed once {goal.Key}");
        }
        CheckGoals(manager);
    }

    private void CheckGoals(EntityManager manager)
    {
        Assert.IsTrue(ModGoalBoard.TryGet(manager, out var board));
        foreach (var goal in _catalog.Goals.Definitions)
        {
            Assert.IsTrue(manager.GetBuffer<ModGoalProgressElement>(board, true)[goal.Index].Completed, goal.Key);
            foreach (var row in goal.Deliveries)
            {
                Assert.AreEqual(row.Amount, manager.GetBuffer<ModGoalDeliveryElement>(board, true)[row.Index].Quantity);
            }
        }
    }

    [UnityTest]
    public IEnumerator NewGameInspectionAndTranslatedGuideUseTheSameUnlockedDefinitions()
    {
        using var world = CreateWorld("Sounding guide");
        var selection = ModSelection.Discover(_mods);
        var before = LocalContentLoader.LoadSelected(ContentCatalogLoader.ReadResource, selection.Enabled);
        selection.SetLanguage(ModLanguageEnum.English);
        selection.Save();
        yield return Start(world);
        var manager = world.EntityManager;
        var report = ModInspectionReport.Create(manager, 24681357u, before.Packs, true);
        File.WriteAllText(Path.Combine(_root, "inspection.json"), JObject.FromObject(new
        {
            report.Seed, report.Issues, report.Packs, report.Terrain, report.Route
        }).ToString());
        Assert.IsNull(ContentPackSet.Incompatibility(before.Packs, _catalog.Packs));
        Assert.IsFalse(report.Issues.Any(m => m.Contains("미도달") || m.Contains("조달 경로 미확인")), string.Join("\n", report.Issues));
        Assert.IsTrue(report.Route.Any(m => m.Contains("sounding:goal/triangle")));
        var guide = RecipeGuide.Read(manager);
        Assert.AreEqual(34, guide.Entries.Count(e => e.Key.StartsWith("sounding:", StringComparison.Ordinal)));
        var target = guide.Entries.Single(e => e.Key == "sounding:recipe/coetch");
        Assert.AreEqual("Co-etch wafers and boards", target.Title);
        Assert.IsTrue(target.Matches(RecipeGuide.Words("phase co-ETCH sounding:fluid/mist")));
        StringAssert.Contains("촉매", target.Inputs);
        StringAssert.Contains("부산물", target.Outputs);
        Assert.AreEqual("Phase reflux", target.Research);
        StringAssert.Contains("건물 산출", guide.Entries.Single(e => e.Key == "sounding:recipe/gyro").Conditions);
        Assert.IsFalse(target.Unlocked);
        Study(world, new[] { BuildNearBase(world, TestBuildingIds.ResearchBuilding) }, target.ResearchId);
        Assert.IsTrue(guide.RefreshUnlocks(manager));
        Assert.IsTrue(target.Unlocked);
        Assert.IsFalse(guide.RefreshUnlocks(manager));
        Log("guide gate, English text, linked gas, catalyst and byproduct checked");
    }

    [UnityTest, Timeout(1800000)]
    public IEnumerator FullCampaignFromFiniteRawMaterials()
    {
        using var world = CreateWorld("Sounding finite campaign");
        yield return Start(world);
        var campaign = new ClosedCampaign(this, world);
        campaign.Bootstrap();

        foreach (string research in ClosedCampaign.ResearchOrder)
        {
            campaign.StudyAndBuild(research);
            switch (research)
            {
                case "sounding:research/survey":
                    campaign.Deliver("section");
                    break;
                case "sounding:research/phase":
                    campaign.Deliver("echo");
                    break;
                case "sounding:research/lock":
                    campaign.Deliver("baseline", whileCalibrating: true);
                    break;
                case "sounding:research/array":
                    for (int index = 0; index < 3; index++)
                    {
                        campaign.Build("sounding:building/beacon");
                        yield return null;
                    }
                    campaign.Deliver("triangle");
                    break;
            }
            yield return null;
        }

        campaign.Verify();
        var checkpoint = new GameSaveSlot(_root, 3).ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, checkpoint.Status);
        yield return VerifyRestoredWorld(world, checkpoint.Snapshot, _mods, restored =>
        {
            var manager = restored.EntityManager;
            Tick(restored);
            var catalog = restored.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
            var final = catalog.Goals.Definitions.Single(g => g.Key == "sounding:goal/triangle");
            Assert.IsTrue(ModGoalBoard.TryGet(manager, out var board));
            var progress = manager.GetBuffer<ModGoalProgressElement>(board, true);
            foreach (var goal in catalog.Goals.Definitions)
                Assert.AreEqual(goal.Id != final.Id, progress[goal.Index].Completed, goal.Key);
            Assert.IsTrue(ModGoalBoard.TrySubmit(manager, board, final.Id));
            Tick(restored);
            Assert.AreEqual(3, manager.GetComponentData<ModGoalBoard>(board).Accepted);
            Assert.IsTrue(manager.GetBuffer<ModGoalProgressElement>(board, true)[final.Index].Completed);
            Log("restored checkpoint / delivery of three final units / four goals completed again");
        });
    }

    private sealed class ClosedCampaign
    {
        private const string Brine = "sounding:fluid/brine";
        private const string Intake = "sounding:building/intake";
        private const string Assembly = "sounding:building/assembly";
        private const string Beacon = "sounding:building/beacon";
        private const string Lab = "base:building/research_building";
        private const string Pole = "base:building/power_pole";
        private const string Gyro = "sounding:recipe/gyro";

        internal static readonly string[] ResearchOrder =
        {
            "sounding:research/survey", "base:research/material_processing", "sounding:research/strata",
            "sounding:research/springfield", "sounding:research/wind", "base:research/logistics_distribution",
            "sounding:research/salvage", "base:research/coal_power", "sounding:research/heat",
            "sounding:research/phase", "sounding:research/reflux", "sounding:research/damping",
            "sounding:research/readout", "base:research/drone_logistics", "sounding:research/downhole",
            "sounding:research/uplink", "sounding:research/lock", "sounding:research/array"
        };

        private readonly ExpandedCampaignTests _test;
        private readonly World _world;
        private readonly EntityManager _manager;
        private readonly JObject _expected;
        private readonly Dictionary<string, int> _stock = new();
        private readonly Dictionary<string, int> _credits = new();
        private readonly Dictionary<string, Dictionary<string, int>> _costs = new();
        private readonly Dictionary<string, int> _batches = new();
        private readonly Dictionary<string, List<Entity>> _buildings = new();
        private readonly Dictionary<ItemIndex, string> _itemKeys = new();
        private readonly Dictionary<string, JToken> _recipeByProduct = new();
        private readonly HashSet<string> _making = new();
        private readonly List<Entity> _stoppedSources = new();
        private Entity _main;
        private int _mainSlots;
        private int _researches;
        private int _cycles;
        private int _intakeCycles;

        internal ClosedCampaign(ExpandedCampaignTests test, World world)
        {
            _test = test;
            _world = world;
            _manager = world.EntityManager;
            var ordersPath = Path.Combine(Workspace, "ModSystemResults", "Evidence", "Balance", "Orders.json");
            _expected = (JObject)JObject.Parse(File.ReadAllText(ordersPath))["runs"]["all"];
            foreach (JObject tally in ((JObject)_expected["costs"]).Properties().Select(property => property.Value)
                         .Append(_expected["starting"]).Cast<JObject>())
            {
                foreach (var entry in tally.Properties().Where(property => property.Name.Contains(":item/")))
                {
                    _itemKeys[_test.Item(entry.Name)] = entry.Name;
                }
            }

            foreach (string metal in new[] { "iron", "copper" })
            {
                Register(BaseRecipe(metal, metal + "_ore", 1));
                Register(BaseRecipe(metal + "_stick", metal, 2));
            }
            foreach (JToken recipe in _test._pack["recipes"])
            {
                string recipeKey = (string)recipe["id"];
                if (_expected["batches"][recipeKey] != null)
                {
                    Register(recipe);
                }
            }
        }

        private void Register(JToken recipe)
        {
            string product = (string)recipe["output"]?["item"] ?? (string)Rows(recipe, "fluidOutputs").Single()["fluid"];
            Assert.IsEmpty(Rows(recipe, "catalysts"), (string)recipe["id"]);
            Assert.IsEmpty(Rows(recipe, "byproducts"), (string)recipe["id"]);
            _recipeByProduct.Add(product, recipe);
        }

        internal void Bootstrap()
        {
            Assert.IsTrue(ModGoalConditions.TryGetMainStorage(_manager, out _main, out _mainSlots));
            var storage = _manager.GetBuffer<StorageSlotElement>(_main);
            for (int index = 0; index < _mainSlots; index++)
            {
                var slot = storage[index];
                if (slot.Quantity == 0) continue;
                int taken = InventorySlotUtility.Take(storage, index, slot.ItemType, slot.Quantity);
                Assert.AreEqual(slot.Quantity, taken);
                Credit(_itemKeys[slot.ItemType], taken);
            }
            // 공용 시작 도우미가 제외한 드론 10대는 수동 운송 장부에 들어오지 않는다.
            CheckTally((JObject)_expected["starting"], _stock, "starting", omitDrones: true);
            var source = (JObject)_expected["sources"];
            Assert.AreEqual(1137, source.Properties().Where(property => property.Name.Contains(":item/"))
                .Sum(property => (int)property.Value));
            foreach (string key in new[] { Pole, "base:building/belt", "base:building/miner", "base:building/crafter", Lab })
            {
                Build(key);
            }
            _test.Log("assembled five starting buildings from the actual starting stock");
            MineOrder(source);
        }

        private int2 FindVein(string key, int count)
        {
            var cells = ReadNodes(_manager);
            ItemIndex resource = _test.Item(key);
            foreach (int2 cell in cells.Keys.OrderBy(p => math.lengthsq((float2)p)).ThenBy(p => p.y).ThenBy(p => p.x))
            {
                if (cells[cell].ResourceType != resource) continue;
                long available = 0;
                // 채굴기의 좌하단 우선 순서로 다른 광종이 나오기 전까지의 연속 수량을 확인한다.
                for (int j = 0; j < 4; j++)
                {
                    if (!cells.TryGetValue(cell + new int2(j % 2, j / 2), out var node) || node.Amount == 0) continue;
                    if (node.ResourceType != resource) break;
                    available += node.Amount;
                }
                if (available >= count && CanPlace(_manager, TestBuildingIds.Miner, new int2(2), cell)) return cell;
            }
            throw new InvalidOperationException($"Missing accessible vein {key} x{count}");
        }

        private void MineOrder(JObject source)
        {
            // 고형 원료는 실제 월드에서 회수한 것만 장부에 넣는다. 추가 채굴기와 전신주는 시험 설비다.
            Expand(_world);
            const string iron = "base:item/iron_ore";
            var amounts = source.Properties().Where(row => row.Name.Contains(":item/")).OrderBy(row => row.Name != iron);
            foreach (var deposit in amounts)
            {
                string key = deposit.Name;
                int amount = (int)deposit.Value;
                var type = _test.Item(key);
                var first = _buildings["base:building/miner"].Single();
                var cell = key == iron ? _manager.GetComponentData<GridPosition>(first).Value : FindVein(key, amount);
                var machine = first;
                if (key != iron)
                {
                    SpawnBuilding(_manager, TestBuildingIds.Miner, cell, DirectionEnum.Up);
                    Tick(_world);
                    machine = At<MinerState>(_manager, cell);
                }
                _test.Connect(_world, cell);
                int collected = 0;
                int ticks = 0;
                while (collected < amount)
                {
                    var products = _manager.GetBuffer<ProductSlotElement>(machine);
                    if (products.Length != 0)
                    {
                        Assert.AreEqual(type, products[0].ItemType, key);
                        collected += InventorySlotUtility.TakeProduct(products, 0, type, amount - collected);
                        if (collected == amount) break;
                    }
                    Assert.Less(++ticks, amount * 80, key);
                    Tick(_world, GameConstants.MaxSimulationDeltaTime);
                }
                Assert.AreEqual(amount, collected);
                Assert.AreEqual(0, ProductCount(_manager, machine, type));
                Credit(key, collected);
                _manager.SetEnabled(machine, false);
                _stoppedSources.Add(machine);
                _test.Log($"natural mine {key} {cell} recovered={collected} ticks={ticks}");
            }
            _test.Log("all 1137 solid units recovered from seed 1 / five additional fixture miners");
            AssertWorldIsValid(_world);
        }

        internal void StudyAndBuild(string key)
        {
            int id = _test.Id(key, ContentKindEnum.Research);
            var data = _test._catalog.Research;
            var definition = data.Definitions.Single(research => research.StableId == id);
            var ingredients = data.Ingredients.GetRange(definition.IngredientStart, definition.IngredientCount);
            var lab = _buildings[Lab].Single();
            Assert.That(Progress(id).Progress, Is.Zero, key);
            ResearchSelectionRequestUtility.Submit(_manager, id);
            Tick(_world);
            Assert.AreEqual(id, ReadSingleton<ResearchState>(_manager).ActiveResearchId, key);
            int count = (int)Math.Ceiling((double)definition.RequiredProgress / definition.ProgressPerCycle);
            for (int cycle = 0; cycle < count; cycle++)
            {
                foreach (var ingredient in ingredients)
                {
                    Take("research", _itemKeys[ingredient.ItemType], ingredient.Amount);
                    Supply(_manager, lab, ingredient.ItemType, ingredient.Amount);
                }
                double expected = (cycle + 1) * (double)definition.ProgressPerCycle;
                WaitFor(() => Progress(id).Progress >= expected, key, definition.CycleDuration);
                Assert.AreEqual(expected, Progress(id).Progress, 1e-6, key);
                Assert.AreEqual(0, InventoryTestUtility.Count(_manager, lab), key);
                Assert.AreEqual(0, _manager.GetComponentData<ResearchCycleState>(lab).ResearchId, key);
                _cycles++;
            }
            Assert.IsTrue(Progress(id).IsCompleted, key);
            Assert.AreEqual(0, ReadSingleton<ResearchState>(_manager).ActiveResearchId, key);
            _researches++;

            foreach (var reward in data.Rewards.GetRange(definition.RewardStart, definition.RewardCount))
            {
                if (reward.Type == ResearchRewardTypeEnum.RecipeUnlock)
                {
                    Assert.IsTrue(Recipe(_manager, reward.RecipeId).IsUnlocked, key);
                }
                if (reward.Type != ResearchRewardTypeEnum.BuildingUnlock) continue;
                Assert.IsTrue(Building(_manager, reward.BuildingId).IsUnlocked, key);
                var row = _test._pack["buildings"].SingleOrDefault(building =>
                    _test.Id((string)building["id"], ContentKindEnum.Building) == reward.BuildingId);
                string buildingKey = (string)row?["id"];
                if (buildingKey == null || buildingKey == Beacon) continue;
                Build(buildingKey);
                if (buildingKey == Assembly) Build(buildingKey);
            }
            _test.Log($"studied {key} cycles={count} cumulative={_cycles} crafted={_batches.Values.Sum()}");
        }

        private ResearchProgressElement Progress(int id)
        {
            using var query = _manager.CreateEntityQuery(typeof(ResearchRegistry), typeof(ResearchProgressElement));
            foreach (var progress in query.GetSingletonBuffer<ResearchProgressElement>(true))
            {
                if (progress.ResearchId == id) return progress;
            }
            Assert.Fail($"Missing research progress for {id}");
            return default;
        }

        internal void Build(string key)
        {
            int id = _test.Id(key, ContentKindEnum.Building);
            var config = ExpandedCampaignTests.Building(_manager, id);
            Assert.IsTrue(config.IsUnlocked, key);
            int2 cell = key switch
            {
                Intake => FindBrineSource(id, config.Footprint),
                "base:building/miner" => FindVein("base:item/iron_ore", (int)_expected["sources"]["base:item/iron_ore"]),
                _ => Nearby(_manager, id, config.Footprint, int2.zero, key == Beacon ? config.Power.Grid.ConnectionRange : 15)
            };
            var candidate = new PlacementRequestCandidateElement(id, config.Footprint, cell, DirectionEnum.Up);
            Entity request = BuildingPlacementRequestUtility.Submit(_manager,
                new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), new[] { candidate });
            _manager.AddComponent<WorldUiRequestOwner>(request);
            Tick(_world);
            Assert.AreEqual(PlacementValidationCode.Success,
                _manager.GetComponentData<WorldUiBuildingCommandResult>(request).Rejection, key);
            _manager.DestroyEntity(request);
            Entity site = At<ConstructionSite>(_manager, cell);
            // 생산 틱에서 버퍼를 다시 잡을 수 있도록 공사 요구사항을 값으로 복사한다.
            using var requirements = _manager.GetBuffer<ConstructionMaterialRequirementElement>(site, true).ToNativeArray(Allocator.Temp);
            foreach (var cost in requirements)
            {
                Assert.AreEqual(0, cost.DeliveredQuantity, key);
                Take("construction", _itemKeys[cost.ItemType], cost.RequiredQuantity);
            }
            var materials = _manager.GetBuffer<ConstructionMaterialRequirementElement>(site);
            for (int index = 0; index < materials.Length; index++)
            {
                var cost = materials[index];
                cost.DeliveredQuantity = requirements[index].RequiredQuantity;
                materials[index] = cost;
            }
            Tick(_world);
            Assert.IsFalse(_manager.Exists(site), key);
            Entity building = At<BuildingIdentity>(_manager, cell);
            Assert.AreEqual(id, _manager.GetComponentData<BuildingIdentity>(building).BuildingId, key);
            if (!_buildings.TryGetValue(key, out var built))
            {
                built = new List<Entity>();
                _buildings.Add(key, built);
            }
            built.Add(building);

            if (key == Pole) _test._poles.Add(cell);
            if (config.Power.Work.IsPresent && key != "base:building/miner")
            {
                _test.Connect(_world, cell);
                Entity grid = _manager.GetComponentData<PowerGridConnection>(_main).Grid;
                Assert.AreNotEqual(Entity.Null, grid, key);
                Assert.AreEqual(grid, _manager.GetComponentData<PowerGridConnection>(building).Grid, key);
            }
            if (key == Intake) CollectBrine(building);
            _test.Log($"completed {key} at {cell} costs={requirements.Length}");
        }

        private int2 FindBrineSource(int id, int2 size)
        {
            int brine = _test.Id(Brine, ContentKindEnum.Fluid);
            using var query = _manager.CreateEntityQuery(typeof(FluidSourceElement));
            var sources = new List<int2>();
            foreach (var source in query.GetSingletonBuffer<FluidSourceElement>(true))
            {
                if (source.FluidId == brine && CanPlace(_manager, id, size, source.Cell)) sources.Add(source.Cell);
            }
            Assert.IsNotEmpty(sources, "No natural brine source in the starting chunks");
            return sources.OrderBy(cell => math.lengthsq((float2)cell)).First();
        }

        private void CollectBrine(Entity intake)
        {
            int id = _test.Id(Brine, ContentKindEnum.Fluid);
            int budget = (int)_expected["sources"][Brine];
            Assert.AreEqual(600, budget);
            int collected = 0;
            while (collected < budget)
            {
                WaitFor(() => Fluid(_manager, intake, id, FluidInventoryMode.Output) > 0, Brine, 1);
                double observed = Fluid(_manager, intake, id, FluidInventoryMode.Output);
                Assert.AreEqual(5d, observed, 1e-6, Brine);
                var inventory = _manager.GetBuffer<FluidInventoryElement>(intake);
                FluidInventoryUtility.SetAmount(ref inventory, id, FluidInventoryMode.Output, 0);
                Credit(Brine, 5);
                collected += 5;
                _intakeCycles++;
            }
            // 정해진 자연 취수량을 회수한 뒤 공용 운송 fixture의 취수를 닫는다.
            _manager.SetEnabled(intake, false);
            _stoppedSources.Add(intake);
            _test.Log($"natural brine collected={collected} cycles={_intakeCycles}");
        }

        private void Take(string owner, string key, int amount)
        {
            while (_stock.GetValueOrDefault(key) < amount)
            {
                Assert.IsTrue(_recipeByProduct.TryGetValue(key, out var recipe),
                    $"Finite stock exhausted for {owner}: {key} needs {amount}, available {_stock.GetValueOrDefault(key)}");
                Craft(recipe);
            }
            _stock[key] -= amount;
            if (!_costs.TryGetValue(owner, out var tally))
            {
                tally = new Dictionary<string, int>();
                _costs.Add(owner, tally);
            }
            tally[key] = tally.GetValueOrDefault(key) + amount;
        }

        private void Credit(string key, int amount)
        {
            Assert.Greater(amount, 0, key);
            _stock[key] = _stock.GetValueOrDefault(key) + amount;
            _credits[key] = _credits.GetValueOrDefault(key) + amount;
        }

        private void Craft(JToken recipe, Action duringWork = null)
        {
            string key = (string)recipe["id"];
            int batch = _batches.GetValueOrDefault(key) + 1;
            Assert.LessOrEqual(batch, (int)_expected["batches"][key], key);
            Assert.IsTrue(_making.Add(key), $"Cyclic supply for {key}");
            string owner = (string)recipe["building"];
            var machine = _buildings[owner][0];
            foreach (var input in Rows(recipe, "ingredients"))
            {
                Take("production", (string)input["item"], (int)input["amount"]);
            }
            foreach (var input in Rows(recipe, "fluidIngredients"))
            {
                Take("production", (string)input["fluid"], (int)input["amount"]);
            }
            // 같은 기계의 하위 공정도 있으므로 재료 생산을 마친 뒤 이 레시피를 선택한다.
            int id = _test.Id(key, ContentKindEnum.Recipe);
            Assert.IsTrue(Recipe(_manager, id).IsUnlocked, key);
            if (_manager.GetComponentData<CrafterState>(machine).SelectedRecipeId != id)
            {
                _test.Select(_world, machine, recipe);
            }
            Assert.AreEqual(0, InventoryTestUtility.Count(_manager, machine), key);
            Assert.AreEqual(0, _manager.GetBuffer<ProductSlotElement>(machine, true).Length, key);
            foreach (var input in Rows(recipe, "fluidIngredients"))
            {
                Assert.AreEqual(0d, Fluid(_manager, machine, _test.Id((string)input["fluid"], ContentKindEnum.Fluid),
                    FluidInventoryMode.Input), key);
            }
            _test.SupplyRecipe(_world, machine, recipe);

            float seconds = (float?)recipe["craftTime"] ?? 2f;
            if (duringWork != null)
            {
                WaitFor(() => _manager.GetComponentData<CrafterState>(machine).IsCraftingActive, key, seconds);
                Assert.Greater(_manager.GetComponentData<PowerDemand>(machine).RequestedWorkPower, 0f, key);
                Assert.Greater(_manager.GetComponentData<PowerSupplyResult>(machine).AllocatedEnergy, 0f, key);
                duringWork();
            }
            WaitFor(() => _test.OutputReady(_manager, machine, recipe), $"{key} batch={batch}", seconds);
            Assert.AreEqual(0, InventoryTestUtility.Count(_manager, machine), key);
            foreach (var input in Rows(recipe, "fluidIngredients"))
            {
                Assert.AreEqual(0d, Fluid(_manager, machine, _test.Id((string)input["fluid"], ContentKindEnum.Fluid),
                    FluidInventoryMode.Input), key);
            }
            if (recipe["output"] != null)
            {
                string product = (string)recipe["output"]["item"];
                int amount = (int)recipe["output"]["amount"];
                var output = _manager.GetBuffer<ProductSlotElement>(machine);
                int taken = InventorySlotUtility.TakeProduct(output, 0, _test.Item(product), amount);
                Assert.AreEqual(amount, taken, key);
                Credit(product, taken);
            }
            else
            {
                var output = Rows(recipe, "fluidOutputs").Single();
                string product = (string)output["fluid"];
                int fluidId = _test.Id(product, ContentKindEnum.Fluid);
                int amount = (int)output["amount"];
                double observed = Fluid(_manager, machine, fluidId, FluidInventoryMode.Output);
                Assert.AreEqual((double)amount, observed, 1e-6, key);
                var inventory = _manager.GetBuffer<FluidInventoryElement>(machine);
                FluidInventoryUtility.SetAmount(ref inventory, fluidId, FluidInventoryMode.Output, 0);
                Credit(product, amount);
            }
            _batches[key] = batch;
            _making.Remove(key);
        }

        internal void Deliver(string name, bool whileCalibrating = false)
        {
            var goal = _test._catalog.Goals.Definitions.Single(row => row.Key == "sounding:goal/" + name);
            Assert.IsTrue(ModGoalBoard.TryGet(_manager, out var board));
            int slot = 0;
            foreach (var delivery in goal.Deliveries)
            {
                Take("delivery", _itemKeys[delivery.Item], delivery.Amount);
                Assert.Less(slot, _mainSlots, goal.Key);
                var storage = _manager.GetBuffer<StorageSlotElement>(_main);
                Assert.AreEqual(0, storage[slot].Quantity, goal.Key);
                storage[slot++] = new StorageSlotElement(delivery.Item, delivery.Amount);
            }
            if (name == "triangle") SaveForScene();
            int total = goal.Deliveries.Sum(delivery => delivery.Amount);
            if (whileCalibrating)
            {
                Submit(ModGoalStatusEnum.Delivered, total);
                var gyro = _test._pack["recipes"].Single(row => (string)row["id"] == Gyro);
                Craft(gyro, () => Submit(ModGoalStatusEnum.Completed, 0));
            }
            else
            {
                Submit(ModGoalStatusEnum.Completed, total);
            }
            foreach (var delivery in goal.Deliveries)
            {
                Assert.AreEqual(0, CountCargoTypeInStorage(_manager, _main, delivery.Item), goal.Key);
            }
            Assert.IsTrue(_manager.GetBuffer<ModGoalProgressElement>(board, true)[goal.Index].Completed, goal.Key);
            _test.Log($"completed {goal.Key} from {total} physical deliveries with {_batches.Values.Sum()} crafted batches");
            return;

            void Submit(ModGoalStatusEnum status, int accepted)
            {
                Assert.IsTrue(ModGoalBoard.TrySubmit(_manager, board, goal.Id), goal.Key);
                Tick(_world);
                var result = _manager.GetComponentData<ModGoalBoard>(board);
                Assert.AreEqual(status, result.Status, goal.Key);
                Assert.AreEqual(accepted, result.Accepted, goal.Key);
            }
        }

        private void SaveForScene()
        {
            // 시험용 채취량 제한은 저장하지 않는다. 아직 납품하지 않은 장치 세 개는 실제 주 시설에 있다.
            Assert.AreEqual(7, _stoppedSources.Count);
            foreach (var source in _stoppedSources) _manager.SetEnabled(source, true);
            try
            {
                var slot = new GameSaveSlot(_test._root, 3);
                var data = GameWorldCapture.Capture(_manager);
                Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(data).GetAwaiter().GetResult());
                var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
                Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
                Assert.AreEqual(18, read.SchemaVersion);
                Assert.IsNull(ModSelection.CheckInstalled(_test._mods, read.Packs));
                _test.Log("checkpoint slot 03 / schema 18 / seed 1 / three beacons / goals 3 of 4 / final cargo pending");
            }
            finally
            {
                foreach (var source in _stoppedSources) _manager.SetEnabled(source, false);
            }
        }

        internal void Verify()
        {
            Assert.AreEqual(18, _researches);
            Assert.AreEqual(99, _cycles);
            Assert.AreEqual(120, _intakeCycles);
            Assert.AreEqual(1746, _batches.Values.Sum());
            Assert.AreEqual(24, _buildings.Values.Sum(entities => entities.Count));
            CheckTally((JObject)_expected["batches"], _batches, "recipe batches", recipesOnly: true);
            CheckTally((JObject)_expected["buildings"],
                _buildings.ToDictionary(entry => entry.Key, entry => entry.Value.Count), "buildings");
            foreach (string owner in new[] { "construction", "research", "production", "delivery" })
            {
                CheckTally((JObject)_expected["costs"][owner], _costs[owner], owner);
            }
            foreach (var entry in _credits)
            {
                int used = _costs.Values.Sum(tally => tally.GetValueOrDefault(entry.Key));
                Assert.AreEqual(entry.Value, used + _stock.GetValueOrDefault(entry.Key), entry.Key);
            }
            CheckTally((JObject)_expected["leftover"], _stock, "remaining stock", omitDrones: true);
            Tick(_world);
            _test.CheckArray(_manager, _buildings[Beacon].Select(entity => _manager.GetComponentData<GridPosition>(entity).Value));
            _test.CheckGoals(_manager);
            AssertWorldIsValid(_world);
            _test.Log($"verified researches={_researches} cycles={_cycles} recipe batches={_batches.Values.Sum()} " +
                $"buildings={_buildings.Values.Sum(entities => entities.Count)} goals=4 beacons=3 " +
                $"intake cycles={_intakeCycles} additional fixture poles={_test._poles.Count - 1}");
        }

        private static void CheckTally(JObject expected, Dictionary<string, int> actual, string label,
            bool omitDrones = false, bool recipesOnly = false)
        {
            var rows = expected.Properties()
                .Where(row => !omitDrones || row.Name != "base:item/drone")
                .Where(row => !recipesOnly || row.Name.Contains(":recipe/"))
                .ToArray();
            CollectionAssert.AreEquivalent(rows.Select(row => row.Name),
                actual.Where(row => row.Value != 0).Select(row => row.Key), label);
            foreach (var row in rows)
            {
                Assert.AreEqual((int)row.Value, actual[row.Name], label + " / " + row.Name);
            }
        }

        private void WaitFor(Func<bool> reached, string label, float nominalSeconds)
        {
            int timeout = (int)Math.Ceiling(nominalSeconds * 40f) + 32;
            for (int tick = 0; tick < timeout; tick++)
            {
                if (reached()) return;
                Tick(_world, GameConstants.MaxSimulationDeltaTime);
            }
            Assert.IsTrue(reached(), $"Timed out waiting for {label} after {timeout} ticks");
        }
    }

}
