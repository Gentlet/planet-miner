using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Entities;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine.TestTools;
using PlanetMiner.Tests;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public class LocalContentTests
{
    private const string Recipe = "ironworks:recipe/rolled_rods";
    private const string Research = "ironworks:research/rolling";
    private string _root;
    private string _mods;
    private string _sample;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        _mods = Path.Combine(_root, "Mods");
        _sample = File.ReadAllText("Examples/Mods/ironworks/manifest.json");
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    private string Install(string folder, string json)
    {
        string path = Path.Combine(Directory.CreateDirectory(Path.Combine(_mods, folder)).FullName, "manifest.json");
        File.WriteAllText(path, json);
        return path;
    }

    private WorldContent Load() => LocalContentLoader.Load(ContentCatalogLoader.ReadResource, _mods);

    [UnityTest]
    public IEnumerator LowGenerationDoesNotRoundEachResearchTickUpToOneFloatStep()
    {
        var data = JObject.Parse(_sample);
        data["researches"][0]["cycleDuration"] = 1;
        var buildings = new JArray();
        data["buildings"] = buildings;
        void Add(string name, string template, string features)
        {
            buildings.Add(new JObject
            {
                ["id"] = "ironworks:building/" + name, ["displayName"] = name,
                ["template"] = "base:building/" + template, ["footprint"] = new JArray(1, 1),
                ["features"] = JObject.Parse(features),
                ["materials"] = new JArray(new JObject { ["item"] = "base:item/iron", ["amount"] = 1 })
            });
        }
        Add("lab", "research_building", "{research:{speed:1},workPower:{maximumConsumption:2000}}");
        Add("small", "power_pole", "{powerGrid:{supplyRange:3,connectionRange:1},powerGeneration:{maximumGeneration:0.001}}");
        Add("large", "coal_generator", "{powerGeneration:{maximumGeneration:2000}}");
        Install("power", data.ToString());
        using var world = CreateWorld("Low power research");
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(world);
        StartSimulation(world);

        var manager = world.EntityManager;
        int Id(string name) => catalog.Packs.Resolve("ironworks:building/" + name, ContentKindEnum.Building);
        SpawnBuilding(manager, Id("small"), new int2(11, 4), DirectionEnum.Up);
        SpawnBuilding(manager, Id("large"), new int2(10, 4), DirectionEnum.Up);
        SpawnBuilding(manager, Id("lab"), new int2(12, 4), DirectionEnum.Up);
        Tick(world);
        Tick(world);
        var lab = At<BuildingIdentity>(manager, new int2(12, 4));
        var large = At<BuildingIdentity>(manager, new int2(10, 4));
        SupplyIron(manager, lab);
        ResearchSelectionRequestUtility.Submit(manager, catalog.Packs.Resolve(Research, ContentKindEnum.Research));
        const float delta = 1f / 16f;
        for (int i = 0; i < 12; i++)
        {
            Tick(world, delta);
        }

        double start = manager.GetComponentData<ResearchCycleState>(lab).ElapsedTime;
        Assert.That(start, Is.InRange(0.74999d, 0.75001d));
        manager.AddComponent<Disabled>(large);
        double budget = 0;
        for (int i = 0; i < 64; i++)
        {
            Tick(world, delta);
            var supply = manager.GetComponentData<PowerSupplyResult>(lab);
            var demand = manager.GetComponentData<PowerDemand>(lab);
            budget += delta * math.min(supply.AllocatedEnergy / demand.RequestedEnergy, supply.SupplyRatio);
        }
        Assert.That(budget, Is.EqualTo(0.000002d).Within(1e-12));
        double actual = manager.GetComponentData<ResearchCycleState>(lab).ElapsedTime - start;
        Assert.That(actual, Is.EqualTo(budget).Within(1e-12));
        AssertWorldIsValid(world);
    }

    [Test]
    public void LongestAllowedCycleAdvancesAtLowPower()
    {
        var data = JObject.Parse(_sample);
        data["recipes"][0]["craftTime"] = 60;
        data["researches"][0]["cycleDuration"] = 60;
        Install("long", data.ToString());
        var loaded = Load();
        int id = loaded.Packs.Resolve(Recipe, ContentKindEnum.Recipe);
        int research = loaded.Packs.Resolve(Research, ContentKindEnum.Research);
        float duration = loaded.Recipes.Recipes.Single(row => row.Id == id).CraftTime;
        float cycle = loaded.Research.Definitions.Single(row => row.StableId == research).CycleDuration;
        // 완료 직전의 가장 큰 간격에서도 한 틱의 전력 시간이 반영되는지 확인한다.
        const float poweredTime = 1f / 240f * 0.001f;
        float progress = math.asfloat(math.asint(1f) - 1);
        float elapsed = math.asfloat(math.asint(cycle) - 1);
        Assert.Greater(progress + poweredTime / duration, progress);
        Assert.Greater(elapsed + poweredTime, elapsed);
        data["recipes"][0]["craftTime"] = 60.01;
        Install("long", data.ToString());
        StringAssert.Contains("craftTime", Assert.Throws<InvalidDataException>(() => Load()).Message);
    }

    [Test]
    public void ExcessFolderCountIsRejectedBeforeAnyManifestRead()
    {
        for (int i = 0; i <= ContentPackSet.MaxPacks; i++)
        {
            Directory.CreateDirectory(Path.Combine(_mods, i.ToString()));
        }
        StringAssert.Contains("팩 수 제한", Assert.Throws<InvalidDataException>(() => Load()).Message);
    }

    [Test]
    public void DiscoveryOrderAndSameLocalNamesDoNotAffectReferences()
    {
        Assert.IsNull(Load().Packs);
        string other = _sample.Replace("ironworks", "copperworks");
        Install("first", _sample);
        Install("last", other);
        var a = Load();
        Install("last", _sample);
        Install("first", other);
        var b = Load();
        Assert.AreEqual(46, a.Catalog.Count);
        Assert.IsNull(ContentPackSet.Incompatibility(a.Packs, b.Packs));
        Assert.AreEqual(0, b.Catalog[b.Catalog.Resolve(ContentKindEnum.Recipe, Recipe, "test")].LegacyId);
        int recipe = a.Packs.Resolve(Recipe, ContentKindEnum.Recipe);
        int research = a.Packs.Resolve(Research, ContentKindEnum.Research);
        var study = b.Research.Definitions.Single(d => d.StableId == research);
        Assert.AreEqual(recipe, b.Research.Rewards[study.RewardStart].RecipeId);
        Assert.AreEqual(11000003, b.Recipes.Recipes.Single(r => r.Id == recipe).BuildingId);
        Assert.IsNotNull(ContentPackSet.Incompatibility(null, a.Packs));
        Install("first", other.Replace("1.0.0", "1.0.1"));
        StringAssert.Contains("copperworks", ContentPackSet.Incompatibility(a.Packs, Load().Packs));
    }

    [Test]
    public void ResolvesCrossPackReferencesAfterDiscovery()
    {
        var recipes = JObject.Parse(_sample);
        var research = JObject.Parse(_sample);
        recipes["researches"] = new JArray();
        research["recipes"] = new JArray();
        research["id"] = "early";
        research["researches"][0]["id"] = "early:research/rolling";
        Install("a", research.ToString());
        Install("z", recipes.ToString());
        var loaded = Load();
        int id = loaded.Packs.Resolve("early:research/rolling", ContentKindEnum.Research);
        var study = loaded.Research.Definitions.Single(d => d.StableId == id);
        Assert.AreEqual(loaded.Packs.Resolve(Recipe, ContentKindEnum.Recipe), loaded.Research.Rewards[study.RewardStart].RecipeId);
        Directory.Delete(Path.Combine(_mods, "z"), true);
        StringAssert.Contains(Recipe, Assert.Throws<InvalidDataException>(() => Load()).Message);
    }

    [TestCase("base:item/iron\"", "base:item/absent\"", "ingredients")]
    [TestCase("base:item/iron", "12000005", "영구 키")]
    [TestCase("base:building/crafter", "base:building/storage", "제작 기능")]
    [TestCase("base:building/crafter", "base:item/iron", "Expected Building")]
    [TestCase("ironworks:recipe/rolled_rods", "base:recipe/rolled_rods", "recipes")]
    [TestCase("1.0.0", "invalid", "version")]
    [TestCase("craftTime", "condition", "condition")]
    [TestCase("\"craftTime\": 1", "\"craftTime\": 0.001", "craftTime")]
    [TestCase("\"craftTime\": 1", "\"craftTime\": 1000000", "craftTime")]
    [TestCase("\"cycleDuration\": 2", "\"cycleDuration\": 1000000", "cycleDuration")]
    [TestCase("\"craftTime\": 1", "\"craftTime\": 0", "craftTime")]
    [TestCase("\"amount\": 3", "\"amount\": 99999", "amount")]
    [TestCase("\"format\": 1", "\"format\": 1, \"format\": 1", "format")]
    [TestCase("\"prerequisites\": []", "\"prerequisites\": [\"ironworks:research/rolling\"]", "prerequisite")]
    public void RejectsInvalidInputWithOrigin(string before, string after, string field)
    {
        string path = Install("bad", _sample.Replace(before, after));
        var error = Assert.Throws<InvalidDataException>(() => Load());
        StringAssert.Contains(path, error.Message);
        StringAssert.Contains(field, error.Message);
    }

    [Test]
    public void RejectsDuplicatePackagesKeysAndUnreachableRecipes()
    {
        string first = Install("a", _sample);
        string second = Install("b", _sample);
        var error = Assert.Throws<InvalidDataException>(() => Load());
        StringAssert.Contains(first, error.Message);
        StringAssert.Contains(second, error.Message);
        Directory.Delete(Path.GetDirectoryName(second), true);
        var data = JObject.Parse(_sample);
        var recipes = (JArray)data["recipes"];
        recipes.Add(recipes[0].DeepClone());
        Install("a", data.ToString());
        error = Assert.Throws<InvalidDataException>(() => Load());
        StringAssert.Contains("recipes[0]", error.Message);
        StringAssert.Contains("recipes[1]", error.Message);
        recipes[1]["id"] = "ironworks:recipe/locked";
        Install("a", data.ToString());
        StringAssert.Contains("locked", Assert.Throws<InvalidDataException>(() => Load()).Message);
    }

    [Test]
    public void InvalidPackBlocksRecoveryAndOverwriteEvenForReadableSlot()
    {
        string path = Install("invalid", "{}");
        using var world = new World("Broken pack");
        var previous = World.DefaultGameObjectInjectionWorld;
        var owner = new UnityEngine.GameObject("Recovery");
        owner.SetActive(false);
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            var catalog = world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
            LogAssert.Expect(UnityEngine.LogType.Error, new System.Text.RegularExpressions.Regex("ContentCatalogInitializationSystem.*manifest.json"));
            catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
            Assert.IsNull(catalog.Catalog);
            Assert.IsTrue(SimulationFailureUtility.HasFatalError(world.EntityManager));
            var view = owner.AddComponent<GameSessionStartView>();
            const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var type = typeof(GameSessionStartView);
            type.GetField("_world", hidden).SetValue(view, world);
            var result = new GameWorldReadResult(GameSaveStatusEnum.Success, schemaVersion: 15);
            type.GetMethod("SetSlotDetails", hidden).Invoke(view, new object[] { result });
            Assert.AreEqual(GameSaveStatusEnum.Incompatible, type.GetField("_slotStatus", hidden).GetValue(view));
            Assert.AreEqual(false, type.GetField("_slotAllowsOverwrite", hidden).GetValue(view));
            StringAssert.Contains(path, (string)type.GetField("_slotSummary", hidden).GetValue(view));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(owner);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    [Test]
    public void ArchiveUsesPermanentKeysAndRejectsTransientNumbers()
    {
        Install("test", _sample);
        var packs = Load().Packs;
        int id = packs.Resolve(Recipe, ContentKindEnum.Recipe);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var output = new GameSnapshotArchive(writer) { Packs = packs };
        output.ContentId(ref id, ContentKindEnum.Recipe);
        StringAssert.Contains(Recipe, Encoding.UTF8.GetString(stream.ToArray()));
        stream.Position = 0;
        writer.Write(id);
        stream.Position = 0;
        using var reader = new BinaryReader(stream);
        var input = new GameSnapshotArchive(reader) { Packs = packs };
        Assert.Throws<InvalidDataException>(() => input.ContentId(ref id, ContentKindEnum.Recipe));
    }

    [UnityTest]
    public IEnumerator ExampleUnlocksProducesAndRestoresWithoutReplacingIncompatibleWorldOrSlot()
    {
        string manifest = Install("example", _sample);
        using var source = CreateWorld("Local content source");
        var owner = source.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        owner.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsNotNull(owner.Packs, owner.FailureReason);
        int recipe = owner.Packs.Resolve(Recipe, ContentKindEnum.Recipe);
        int research = owner.Packs.Resolve(Research, ContentKindEnum.Research);
        // 초기화 이후 디스크의 변경이 이미 검증한 정의를 바꾸지 않아야 한다.
        File.WriteAllText(manifest, "{}");
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        File.WriteAllText(manifest, _sample);
        EntityManager manager = source.EntityManager;
        Assert.IsFalse(Unlocked(manager, recipe));
        var labPosition = new int2(5, 1);
        var machinePosition = new int2(5, -3);
        SpawnBuilding(manager, 11000005, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, 11000010, labPosition, DirectionEnum.Up);
        SpawnBuilding(manager, 11000003, machinePosition, DirectionEnum.Up);
        Tick(source);
        Tick(source);
        Entity lab = At<BuildingIdentity>(manager, labPosition);
        Entity machine = At<BuildingIdentity>(manager, machinePosition);
        CheckPanels(source, machine, recipe, research, false);
        SupplyIron(manager, lab);
        ResearchSelectionRequestUtility.Submit(manager, research);
        TickUntil(source, () => Unlocked(manager, recipe));
        CheckPanels(source, machine, recipe, research, true);
        var command = manager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        manager.SetComponentData(command, new ChangeCrafterRecipeRequest(machine, recipe));
        Tick(source);
        Assert.AreEqual(recipe, manager.GetComponentData<CrafterState>(machine).SelectedRecipeId);
        SupplyIron(manager, machine);
        TickUntil(source, () => Produced(manager, machine));
        AssertWorldIsValid(source);

        var slot = new GameSaveSlot(_root);
        var snapshot = GameWorldCapture.Capture(manager);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        string path = Path.Combine(_root, GameSaveSlot.DirectoryName, GameSaveSlot.PrimaryName);
        byte[] original = File.ReadAllBytes(path);
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        Assert.AreEqual(recipe, read.Snapshot.Buildings.Single(b => b.Production?.Crafting != null).Production.Crafting.RecipeId);
        Assert.IsTrue(read.Snapshot.Research.Progress.Single(r => r.ResearchId == research).IsCompleted);
        var scene = new Unity.Entities.Hash128(AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
        var previous = World.DefaultGameObjectInjectionWorld;
        using (var valid = new GameLoadWorldPreparation(scene, _mods))
        {
            yield return Prepare(valid);
            valid.RestoreSnapshot(read.Snapshot);
            Assert.IsFalse(valid.HasFailed);
        }
        foreach (string change in new[] { "누락", "버전", "내용" })
        {
            if (change == "누락")
            {
                Directory.Delete(Path.GetDirectoryName(manifest), true);
            }
            else
            {
                Install("example", change == "버전" ? _sample.Replace("1.0.0", "1.1.0") : _sample.Replace("\"amount\": 3", "\"amount\": 2"));
            }
            using var candidate = new GameLoadWorldPreparation(scene, _mods);
            yield return Prepare(candidate);
            var error = Assert.Throws<InvalidDataException>(() => candidate.RestoreSnapshot(read.Snapshot));
            StringAssert.Contains("ironworks", error.Message);
            StringAssert.Contains(change, error.Message);
            snapshot.Packs = Load().Packs;
            Assert.AreEqual(GameSaveStatusEnum.Incompatible, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
            Assert.AreEqual(GameSaveStatusEnum.Incompatible, slot.WriteConfirmedAsync(snapshot).GetAwaiter().GetResult());
            StringAssert.Contains(change, slot.PackMismatch);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
            Assert.AreSame(previous, World.DefaultGameObjectInjectionWorld);
            Assert.IsTrue(Produced(manager, machine));
        }
    }

    private static void CheckPanels(World world, Entity machine, int recipe, int research, bool unlocked)
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        World previous = World.DefaultGameObjectInjectionWorld;
        var owner = new UnityEngine.GameObject("Local pack panels");
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            var panel = owner.AddComponent<ResearchPanelController>();
            var selection = owner.AddComponent<WorldSelectionController>();
            var building = owner.AddComponent<BuildingInfoController>();
            if (typeof(BuildingInfoController).GetField("_selection", hidden).GetValue(building) == null)
            {
                typeof(BuildingInfoController).GetMethod("OnEnable", hidden).Invoke(building, null);
            }
            try
            {
                panel.Refresh();
                var node = panel.VisibleNodes.Single(row => row.Id == research);
                Assert.AreEqual("철 막대 압연", node.Name);
                StringAssert.Contains("철 막대", node.Rewards);
                Assert.AreEqual(unlocked, node.Completed);
                Assert.IsTrue(selection.SelectEntity(world, machine));
                building.Refresh();
                Assert.AreEqual(unlocked, building.Recipes.Any(r => r.Id == recipe && r.Output == ItemIndex.Iron_Stick));
            }
            finally
            {
                typeof(ResearchPanelController).GetMethod("OnDisable", hidden).Invoke(panel, null);
                typeof(BuildingInfoController).GetMethod("OnDisable", hidden).Invoke(building, null);
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(owner);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    private static bool Produced(EntityManager manager, Entity machine)
    {
        foreach (var product in manager.GetBuffer<ProductSlotElement>(machine, true))
        {
            if (product.ItemType == ItemIndex.Iron_Stick && product.Quantity == 3)
            {
                return true;
            }
        }
        return false;
    }

    private static bool Unlocked(EntityManager manager, int recipe)
    {
        using var query = manager.CreateEntityQuery(typeof(RecipeRegistry));
        return RecipeConfigLookupUtility.TryGetRecipe(manager.GetBuffer<RecipeConfigElement>(query.GetSingletonEntity(), true),
            recipe, out var config) && config.CanSelectAt(11000003);
    }

    private static void SupplyIron(EntityManager manager, Entity target)
    {
        var slots = manager.GetBuffer<BuildingInputSlotElement>(target, true);
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i].ItemType == ItemIndex.Iron)
            {
                InventoryTestUtility.Add(manager, target, ItemIndex.Iron, i);
                return;
            }
        }
        Assert.Fail("Missing iron input");
    }

    private static IEnumerator Prepare(GameLoadWorldPreparation candidate)
    {
        double deadline = UnityEngine.Time.realtimeSinceStartupAsDouble + 45;
        while (!candidate.IsReady)
        {
            Assert.Less(UnityEngine.Time.realtimeSinceStartupAsDouble, deadline);
            candidate.AdvanceInitialization();
            Assert.IsFalse(candidate.HasFailed, candidate.ContentError);
            yield return null;
        }
    }
}
