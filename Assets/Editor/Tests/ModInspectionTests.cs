using System;
using System.Collections;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using UnityEngine;
using UnityEngine.TestTools;

public class ModInspectionTests
{
    private string _root;
    private string _mods;
    private JObject _pack;

    [SetUp]
    public void SetUp()
    {
        _root = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", "ModInspection", Guid.NewGuid().ToString("N")));
        _mods = Directory.CreateDirectory(Path.Combine(_root, "Mods")).FullName;
        _pack = JObject.Parse(File.ReadAllText("Examples/Mods/ironworks/manifest.json"));
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_root, true);

    private void Write(JObject pack)
    {
        string folder = Directory.CreateDirectory(Path.Combine(_mods, (string)pack["id"])).FullName;
        File.WriteAllText(Path.Combine(folder, "manifest.json"), pack.ToString());
    }

    private WorldContent Load() => LocalContentLoader.Load(ContentCatalogLoader.ReadResource, _mods);

    [TestCase(58, 120)]
    [TestCase(59, 122)]
    public void ResearchCapacityIncludesTheBaseAndNamesTheContributingPack(int kinds, int expected)
    {
        var items = new JArray();
        var ingredients = new JArray();
        for (int i = 0; i < kinds; i++)
        {
            string key = $"ironworks:item/sample_{i}";
            items.Add(new JObject
            {
                ["id"] = key, ["displayName"] = $"시료 {i}", ["maxStack"] = 1, ["template"] = "base:item/stone"
            });
            ingredients.Add(new JObject { ["item"] = key, ["amount"] = 1 });
        }
        _pack["items"] = items;
        _pack["researches"][0]["ingredients"] = ingredients;
        Write(_pack);
        if (expected == GameConstants.MaxStorageSlots)
        {
            Assert.IsNotNull(Load().Research);
            return;
        }
        var error = Assert.Throws<InvalidDataException>(() => Load()).Message;
        StringAssert.Contains("ironworks", error);
        StringAssert.Contains("$.researches[0].ingredients", error);
        StringAssert.Contains($"{expected}/{GameConstants.MaxStorageSlots}", error);
        StringAssert.Contains("2주기", error);
    }

    [TestCase("id", "BAD", "example_pack")]
    [TestCase("version", "1.0", "1.0.0")]
    [TestCase("dependencies[0].id", "base", "example_pack")]
    [TestCase("dependencies[0].version", "bad", "1.0.0")]
    public void InvalidIdentityReportsItsValueLocationWithAnExample(string field, string value, string example)
    {
        _pack["dependencies"] = JArray.Parse("[{id:'other', version:'1.2.3'}]");
        _pack.SelectToken(field).Replace(value);
        string folder = Directory.CreateDirectory(Path.Combine(_mods, "sample")).FullName;
        File.WriteAllText(Path.Combine(folder, "manifest.json"), _pack.ToString());
        string message = Assert.Throws<InvalidDataException>(() => Load()).Message;
        StringAssert.Contains("manifest.json", message);
        StringAssert.IsMatch(@"\$\." + System.Text.RegularExpressions.Regex.Escape(field) + @" \(\d+행 \d+열\)", message);
        StringAssert.Contains(example, message);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void SixteenthRecipeWithoutIdIdentifiesTheFileAndParentLocation(bool withTranslations)
    {
        if (withTranslations) _pack["translations"] = new JObject { ["en"] = new JObject() };
        var rows = (JArray)_pack["recipes"];
        for (int i = 1; i < 16; i++)
        {
            var row = rows[0].DeepClone();
            row["id"] = "ironworks:recipe/another_" + i;
            rows.Add(row);
        }
        ((JObject)rows[15]).Remove("id");
        Write(_pack);
        var message = Assert.Throws<InvalidDataException>(() => Load()).Message;
        StringAssert.Contains("manifest.json", message);
        StringAssert.IsMatch(@"\$\.recipes\[15\]\.id \(부모 [1-9]\d*행 \d+열\)", message);
    }

    [Test]
    public void BadMaterialIdentifiesOwnerAndTheExactNestedValue()
    {
        _pack["recipes"][0]["ingredients"][0]["amount"] = "one";
        Write(_pack);
        string message = Assert.Throws<InvalidDataException>(() => Load()).Message;
        StringAssert.Contains("ironworks:recipe/rolled_rods", message);
        StringAssert.IsMatch(@"\$\.recipes\[0\]\.ingredients\[0\]\.amount \(\d+행 \d+열\)", message);
    }

    [Test]
    public void CycleOmitsAnUnrelatedDependentAndReportsTheClosingEdge()
    {
        var recipes = (JArray)_pack["recipes"];
        var research = (JArray)_pack["researches"];
        foreach (string name in new[] { "parent", "tail" })
        {
            var extra = research[0].DeepClone();
            extra["id"] = "ironworks:research/" + name;
            var recipe = recipes[0].DeepClone();
            recipe["id"] = "ironworks:recipe/" + name;
            extra["unlocks"] = new JArray(recipe["id"].ToString());
            extra["prerequisites"] = new JArray("ironworks:research/rolling");
            research.Add(extra);
            recipes.Add(recipe);
        }
        research[0]["prerequisites"] = new JArray("ironworks:research/parent");
        Write(_pack);
        var message = Assert.Throws<InvalidDataException>(() => Load()).Message;
        StringAssert.Contains("prerequisites[0]", message);
        StringAssert.Contains("ironworks:research/parent → ironworks:research/rolling → ironworks:research/parent", message);
        StringAssert.DoesNotContain("ironworks:research/tail", message);
    }

    [Test]
    public void MissingPngAndEmptyArraysPointToTheOriginalManifestToken()
    {
        _pack["items"] = JArray.Parse("[{id:'ironworks:item/foil',displayName:'박판',template:'base:item/iron'," +
            "maxStack:50,texture:'missing.png'}]");
        Write(_pack);
        StringAssert.IsMatch(@"\$\.items\[0\]\.texture \(\d+행 \d+열\)", Assert.Throws<InvalidDataException>(() => Load()).Message);
        _pack.Remove("items");
        _pack["researches"][0]["unlocks"] = new JArray();
        Write(_pack);
        StringAssert.IsMatch(@"\$\.researches\[0\]\.unlocks \(\d+행 \d+열\)", Assert.Throws<InvalidDataException>(() => Load()).Message);
    }

    [UnityTest]
    public IEnumerator SharedGoalBuildingsArePaidOnceAndIdleCraftersCannotDemonstratePower()
    {
        _pack["buildings"] = JArray.Parse("[{id:'ironworks:building/mill',displayName:'판금기',template:'base:building/crafter'," +
            "materials:[{item:'base:item/iron',amount:3}]}]");
        _pack["goals"] = JArray.Parse("[" +
            "{id:'ironworks:goal/first',displayName:'하나',description:'A',buildings:[{building:'ironworks:building/mill',count:2}]}," +
            "{id:'ironworks:goal/second',displayName:'둘',description:'B',prerequisites:['ironworks:goal/first']," +
            "buildings:[{building:'ironworks:building/mill',count:3}],deliveries:[{item:'base:item/iron',amount:1}]}," +
            "{id:'ironworks:goal/third',displayName:'셋',description:'C',prerequisites:['ironworks:goal/second']," +
            "buildings:[{building:'ironworks:building/mill',count:3,powered:true}]}]");
        Write(_pack);
        using var world = BakedV2WorldTestUtility.CreateWorld("Goal cost inspection");
        var content = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        content.Initialize(ContentCatalogLoader.ReadResource, _mods);
        yield return BakedV2WorldTestUtility.WaitForPrefabs(world);
        var check = ModInspectionReport.Create(world.EntityManager, 42, null, false);
        StringAssert.Contains("base:item/iron × 3", check.Route.Single(row => row.Contains("ironworks:goal/first")));
        StringAssert.Contains("base:item/iron × 4", check.Route.Single(row => row.Contains("ironworks:goal/second")));
        Assert.IsFalse(check.Route.Any(row => row.Contains("ironworks:goal/third")));
        Assert.IsTrue(check.Issues.Any(row => row.Contains("ironworks:goal/third") && row.Contains("공정")));
    }

    [Test]
    public void UndeclaredReferenceWarnsWithoutChangingExistingPackEligibility()
    {
        var other = JObject.Parse(_pack.ToString().Replace("ironworks", "support"));
        _pack["researches"][0]["prerequisites"] = new JArray("support:research/rolling");
        Write(other);
        Write(_pack);
        StringAssert.Contains("support 1.0.0", Load().Warnings.Single());
        _pack["dependencies"] = JArray.Parse("[{id:'support',version:'1.0.0'}]");
        Write(_pack);
        CollectionAssert.IsEmpty(Load().Warnings);
    }

    [UnityTest]
    public IEnumerator FluidReturnedByTheSameProcessCanOnlyStockOneInputBatch()
    {
        var recipe = _pack["recipes"][0];
        recipe["fluidIngredients"] = JArray.Parse("[{fluid:'base:fluid/water',amount:1}]");
        recipe["fluidOutputs"] = JArray.Parse("[{fluid:'base:fluid/water',amount:1}]");
        recipe["when"] = JArray.Parse("[{type:'storedAtLeast',fluid:'base:fluid/water',amount:2}]");
        Write(_pack);
        using var world = BakedV2WorldTestUtility.CreateWorld("Fluid recirculation inspection");
        var content = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        content.Initialize(ContentCatalogLoader.ReadResource, _mods);
        yield return BakedV2WorldTestUtility.WaitForPrefabs(world);
        var check = ModInspectionReport.Create(world.EntityManager, 42, null, false);
        Assert.IsTrue(check.Issues.Any(row => row.Contains("rolled_rods") && row.Contains("입력 용량 초과") &&
            row.Contains("base:fluid/water") && row.Contains("최대 1")), string.Join("\n", check.Issues));
        Assert.IsFalse(check.Route.Any(row => row.Contains("rolled_rods")));
    }

    [UnityTest]
    public IEnumerator OneRetainedCatalystCanServeRepeatedBatches()
    {
        _pack["items"] = JArray.Parse("[{id:'ironworks:item/die',displayName:'금형',template:'base:item/iron',maxStack:5}]");
        _pack["recipes"][0]["catalysts"] = JArray.Parse("[{item:'ironworks:item/die',amount:1}]");
        Write(_pack);
        using var world = BakedV2WorldTestUtility.CreateWorld("Retained catalyst inspection");
        var content = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        content.Initialize(ContentCatalogLoader.ReadResource, _mods);
        yield return BakedV2WorldTestUtility.WaitForPrefabs(world);
        var manager = world.EntityManager;
        Assert.IsFalse(ModInspectionReport.Create(manager, 42, null, false).Route.Any(row => row.Contains("rolled_rods")));
        // 반복 생산을 여는 유한 지급품은 이 후보 World의 검사 자료에만 추가한다.
        using var query = manager.CreateEntityQuery(ComponentType.ReadWrite<StartingItemConfigElement>());
        int id = content.Packs.Resolve("ironworks:item/die", ContentKindEnum.Item);
        query.GetSingletonBuffer<StartingItemConfigElement>().Add(new StartingItemConfigElement(content.Packs.ResolveItem(id), 1));
        var check = ModInspectionReport.Create(manager, 42, null, false);
        var step = check.Route.Single(row => row.Contains("rolled_rods"));
        StringAssert.Contains("반복", step);
        StringAssert.Contains("ironworks:item/die × 1", step);
        StringAssert.DoesNotContain("ironworks:item/die", step.Split("소비 ")[1]);
    }

    [UnityTest]
    public IEnumerator CoalOnlyMineCannotSupplyIronOreInTheProgressReport()
    {
        using var world = BakedV2WorldTestUtility.CreateWorld("Restricted mineral inspection");
        yield return BakedV2WorldTestUtility.WaitForPrefabs(world);
        var manager = world.EntityManager;
        using var query = manager.CreateEntityQuery(typeof(BuildingConfig));
        var buildings = manager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity());
        for (int i = 0; i < buildings.Length; i++)
        {
            var building = buildings[i];
            if (!building.Mining.IsPresent) continue;
            building.MiningTargets.Items.Set(ItemIndex.Coal.Value, true);
            buildings[i] = building;
        }
        var report = ModInspectionReport.Create(manager, 42, null, false);
        Assert.IsTrue(report.Issues.Any(row => row.Contains("base:item/iron_ore") && row.Contains("확보 0")),
            string.Join("\n", report.Issues));
    }

    [UnityTest]
    public IEnumerator MultipleInputSlotsUseTheSelectedRecipesActualCapacity()
    {
        using var world = BakedV2WorldTestUtility.CreateWorld("Multi slot inspection");
        yield return BakedV2WorldTestUtility.WaitForPrefabs(world);
        var manager = world.EntityManager;
        using var query = manager.CreateEntityQuery(typeof(RecipeRegistry));
        using var itemQuery = manager.CreateEntityQuery(typeof(ItemRegistry), typeof(ItemConfigElement));
        var owner = query.GetSingletonEntity();
        var recipes = manager.GetBuffer<RecipeConfigElement>(owner);
        var ingredients = manager.GetBuffer<RecipeIngredientElement>(owner);
        var checks = manager.GetBuffer<RecipeStartCheckElement>(owner);
        var recipe = recipes[0];
        var input = ingredients[recipe.IngredientStart];
        int maxStack = itemQuery.GetSingletonBuffer<ItemConfigElement>(true)[input.ItemType.Value].MaxStack;
        input.Amount = maxStack + 1;
        ingredients[recipe.IngredientStart] = input;
        recipe.CheckStart = checks.Length;
        recipe.CheckCount = 1;
        recipes[0] = recipe;
        checks.Add(new RecipeStartCheckElement
        {
            Item = input.ItemType, Check = BuildingStockCheckEnum.StoredAtLeast, Amount = input.Amount
        });
        var report = ModInspectionReport.Create(manager, 42, null, false);
        Assert.IsFalse(report.Issues.Any(i => i.Contains("입력 용량 초과")), string.Join("\n", report.Issues));
        var check = checks[0];
        check.Amount = 2 * maxStack + 1;
        checks[0] = check;
        report = ModInspectionReport.Create(manager, 42, null, false);
        Assert.IsTrue(report.Issues.Any(i => i.Contains("입력 용량 초과") && i.Contains($"최대 {2 * maxStack}")));
    }

    [UnityTest]
    public IEnumerator ExistingRegistryWithNoConditionBufferKeepsTheSamePreview()
    {
        using var world = BakedV2WorldTestUtility.CreateWorld("Original recipe registry");
        yield return BakedV2WorldTestUtility.WaitForPrefabs(world);
        var manager = world.EntityManager;
        using var query = manager.CreateEntityQuery(typeof(RecipeRegistry));
        Entity original = query.GetSingletonEntity();
        var expected = ModInspectionReport.Create(manager, 42, null, false);
        Assert.IsNotEmpty(expected.Route);
        Assert.IsTrue(manager.GetBuffer<RecipeStartCheckElement>(original, true).IsEmpty);
        manager.RemoveComponent<RecipeStartCheckElement>(original);
        var initialization = world.GetExistingSystemManaged<RecipeInitSystem>();
        initialization.Enabled = true;
        initialization.Update();
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(manager));
        var actual = ModInspectionReport.Create(manager, 42, null, false);
        CollectionAssert.AreEqual(expected.Route, actual.Route);
        CollectionAssert.AreEqual(expected.Issues, actual.Issues);
        Assert.IsFalse(manager.HasBuffer<RecipeStartCheckElement>(original));
    }

    [UnityTest]
    public IEnumerator UnpoweredCandidateHasNoRenewableMiningResearchOrCrafting()
    {
        Write(_pack);
        using var world = BakedV2WorldTestUtility.CreateWorld("Zero generation inspection");
        var content = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        content.Initialize(ContentCatalogLoader.ReadResource, _mods);
        yield return BakedV2WorldTestUtility.WaitForPrefabs(world);
        var manager = world.EntityManager;
        using var query = manager.CreateEntityQuery(ComponentType.ReadWrite<BuildingConfigElement>());
        // 기본 지급품은 남겨 두고 이 후보 World에서만 발전 기능을 없앤다.
        var buildings = query.GetSingletonBuffer<BuildingConfigElement>();
        for (int i = 0; i < buildings.Length; i++)
        {
            var row = buildings[i];
            row.Power.Generation = default;
            buildings[i] = row;
        }
        var check = ModInspectionReport.Create(manager, 42, null, false);
        Assert.IsFalse(check.Route.Any(row => row.StartsWith("연구 ") || row.StartsWith("제작 /")));
        Assert.IsTrue(check.Issues.Any(row => row.Contains("base:recipe/iron") && row.Contains("전력") &&
            row.Contains("base:item/iron_ore") && row.Contains("확보 0")), string.Join("\n", check.Issues));
        Assert.IsTrue(check.Issues.Any(row => row.Contains("ironworks:research/rolling") && row.Contains("전력")));
    }

    [UnityTest]
    public IEnumerator ResearchNeedingItsOwnProductCannotStartButThePackStaysLoadable()
    {
        _pack["items"] = JArray.Parse("[{id:'ironworks:item/key',displayName:'인장',template:'base:item/iron',maxStack:20}]");
        _pack["recipes"][0]["output"]["item"] = "ironworks:item/key";
        _pack["researches"][0]["ingredients"][0]["item"] = "ironworks:item/key";
        Write(_pack);
        using var world = BakedV2WorldTestUtility.CreateWorld("Research gate inspection");
        var content = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        content.Initialize(ContentCatalogLoader.ReadResource, _mods);
        yield return BakedV2WorldTestUtility.WaitForPrefabs(world);
        var check = ModInspectionReport.Create(world.EntityManager, null, content.Packs, true);
        Assert.IsTrue(check.Issues.Any(row => row.Contains("ironworks:research/rolling") &&
            row.Contains("ironworks:item/key") && row.Contains("미도달")), string.Join("\n", check.Issues));
        Assert.IsTrue(check.Route.Any(row => row.Contains("기본 설비 차감 뒤") && row.Contains("base:item/iron × 20")));
        Assert.IsFalse(check.Route.Any(row => row.Contains("ironworks:recipe/")));
        Assert.IsTrue(check.Packs[0].Contains("일치"));
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(world.EntityManager));
    }

    [UnityTest]
    public IEnumerator EmptyProductConditionAndZeroWeightDepositAreDistinctFromSchemaFailure()
    {
        _pack["items"] = JArray.Parse("[{id:'ironworks:item/trace',displayName:'탐침',template:'base:item/iron_ore',maxStack:20," +
            "deposit:{weight:0,minPatchRadius:1,maxPatchRadius:2,cellFillChance:1,minAmount:1,maxAmount:2}}]");
        _pack["buildings"] = JArray.Parse("[{id:'ironworks:building/mill',displayName:'판금기',template:'base:building/crafter'," +
            "materials:[{item:'base:item/iron',amount:3}],behavior:{actions:[{type:'produce'}]," +
            "when:[{type:'outputAtLeast',item:'base:item/iron_stick',amount:1}]}}]");
        _pack["recipes"][0]["building"] = "ironworks:building/mill";
        Write(_pack);
        using var world = BakedV2WorldTestUtility.CreateWorld("First batch inspection");
        var content = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        content.Initialize(ContentCatalogLoader.ReadResource, _mods);
        yield return BakedV2WorldTestUtility.WaitForPrefabs(world);
        var check = ModInspectionReport.Create(world.EntityManager, 42, null, false);
        Assert.IsTrue(check.Issues.Any(row => row.Contains("첫 묶음") && row.Contains("rolled_rods")));
        Assert.IsTrue(check.Issues.Any(row => row.Contains("ironworks:item/trace") && row.Contains("생성 조건")));
        Assert.IsTrue(check.Route.Any(row => row.Contains("ironworks:research/rolling")));
        Assert.AreEqual(42u, check.Seed);
    }
}
