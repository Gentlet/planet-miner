using System;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Newtonsoft.Json.Linq;
using PlanetMiner.Config;
using PlanetMiner.Tests;
using Unity.Entities;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// 역할·목적: 레시피 JSON의 재료/주생산품/부산물 매핑에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: 기본/사용자 레시피를 ECS 버퍼로 게시해 구간·순서·개수·품목을 검사한다. 실제 제작 진행/생산은 별도 파이프라인 범위다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase5RecipeConfigTests : EcsWorldTestFixture
{
    [SetUp]
    public override void SetUp()
    {
        base.SetUp();
        Entities.PrepareBuildingConfiguration(TestBuildingIds.Crafter);
    }

    [Test]
    public void RequiredRecipeIds_AllowAdditionalRecipe()
    {
        var config = RecipeConfigLoader.CreateDefaultConfig();
        var extra = config.Recipes[0];
        extra.Id = 13000006;
        config.Recipes.Add(extra);
        Assert.DoesNotThrow(() => RecipeConfigLoader.ValidateRequiredRecipes(config));
        for (int i = 0; i < 5; i++)
        {
            var recipe = config.Recipes[i];
            recipe.Id = i + 1;
            config.Recipes[i] = recipe;
        }
        Assert.Throws<ArgumentException>(() => RecipeConfigLoader.ValidateRequiredRecipes(config));
    }

    [Test]
    public void FluidRecipeRequiresFluidCapabilityOnItsSpecifiedCraftingBuilding()
    {
        PrepareProductFluidDefinitions();
        var config = RecipeConfigLoader.LoadFromResources(itemIds: RegisteredItemIds());
        using var registry = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        var buildings = _entityManager.GetBuffer<BuildingConfigElement>(registry.GetSingletonEntity());
        var alternate = buildings[0];
        alternate.BuildingId = 11000999;
        alternate.Fluid = default;
        buildings.Add(alternate);
        int index = config.Recipes.FindIndex(row => row.FluidOutputs.Length != 0);
        var recipe = config.Recipes[index];
        recipe.BuildingId = alternate.BuildingId;
        config.Recipes[index] = recipe;
        var error = Assert.Throws<ArgumentException>(() => RecipeConfigLoader.PublishConfig(_entityManager, config));
        StringAssert.Contains("requires fluid crafting", error.Message);
        using var recipes = _entityManager.CreateEntityQuery(typeof(RecipeRegistry));
        Assert.IsTrue(recipes.IsEmptyIgnoreFilter);
        alternate.Fluid = buildings[0].Fluid;
        buildings[1] = alternate;
        Entity published = RecipeConfigLoader.PublishConfig(_entityManager, config);
        Assert.AreEqual(published, recipes.GetSingletonEntity());

        buildings = _entityManager.GetBuffer<BuildingConfigElement>(registry.GetSingletonEntity());
        alternate.Fluid = default;
        buildings[1] = alternate;
        LogAssert.Expect(LogType.Error, new Regex(Regex.Escape(error.Message)));
        _world.GetOrCreateSystemManaged<RecipeInitSystem>().Update();
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual(published, recipes.GetSingletonEntity());
        Assert.AreEqual(recipe.BuildingId, _entityManager.GetBuffer<RecipeConfigElement>(published)[index].BuildingId);
    }

    [TestCase("buildingId", 0)]
    [TestCase("craftTime", 0)]
    [TestCase("amount", 0)]
    [TestCase("outputAmount", -1)]
    public void NonPositiveRecipeValuesAreRejected(string field, int value)
    {
        var json = JObject.Parse(CreateRecipeJson(@"{ ""itemId"": 12000001, ""amount"": 1 }"));
        var recipe = (JObject)json["recipes"][0];
        var row = field == "amount" ? (JObject)recipe["ingredients"][0] : recipe;
        row[field] = value;
        Assert.Throws<ArgumentException>(() => RecipeConfigLoader.ParseJson(json.ToString(), RegisteredItemIds()));
    }

    [TestCase(0f, 1)]
    [TestCase(-1f, 1)]
    [TestCase(float.NaN, 1)]
    [TestCase(float.PositiveInfinity, 1)]
    [TestCase(1f, 0)]
    [TestCase(1f, -1)]
    public void InvalidRecipeValuesAreRejectedByPublicationAndPreregisteredInitialization(float craftTime, int amount)
    {
        EnsureItemConfig();
        var config = RecipeConfigLoader.CreateDefaultConfig();
        var recipe = config.Recipes[0];
        recipe.CraftTime = craftTime;
        config.Recipes[0] = recipe;
        var extraIngredient = new RecipeIngredientElement(ItemIndex.Iron_Ore, amount);
        int extraIndex = config.Ingredients.Count;
        config.Ingredients.Add(extraIngredient);
        string message = amount <= 0
            ? $"Ingredient at index {extraIndex} requires a positive amount."
            : $"Recipe {recipe.Id} requires a finite positive craftTime.";

        var error = Assert.Throws<ArgumentException>(() => RecipeConfigLoader.PublishConfig(_entityManager, config));
        StringAssert.Contains(message, error.Message);
        using var registry = _entityManager.CreateEntityQuery(typeof(RecipeRegistry));
        Assert.IsTrue(registry.IsEmptyIgnoreFilter);

        Entity entity = RecipeConfigLoader.PublishConfig(_entityManager, RecipeConfigLoader.CreateDefaultConfig());
        var recipes = _entityManager.GetBuffer<RecipeConfigElement>(entity);
        recipes[0] = recipe;
        _entityManager.GetBuffer<RecipeIngredientElement>(entity).Add(extraIngredient);
        LogAssert.Expect(LogType.Error, new Regex(Regex.Escape("[RecipeInitSystem] " + message)));
        var initialization = _world.GetOrCreateSystemManaged<RecipeInitSystem>();
        initialization.Update();

        Assert.IsFalse(initialization.Enabled);
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual(entity, registry.GetSingletonEntity());
        Assert.AreEqual(craftTime, _entityManager.GetBuffer<RecipeConfigElement>(entity, true)[0].CraftTime);
        Assert.AreEqual(amount, _entityManager.GetBuffer<RecipeIngredientElement>(entity, true)[extraIndex].Amount);
    }

    [TestCase(0)]
    [TestCase(1)]
    public void NonFiniteStartCheckIsRejectedBeforePublicationAndInAnExistingRegistry(int references)
    {
        EnsureItemConfig();
        var config = RecipeConfigLoader.CreateDefaultConfig();
        var recipe = config.Recipes[0];
        recipe.CheckCount = references;
        config.Recipes[0] = recipe;
        var check = new RecipeStartCheckElement
        {
            Check = BuildingStockCheckEnum.StoredAtLeast,
            Item = config.Ingredients[recipe.IngredientStart].ItemType,
            Amount = double.NaN
        };
        config.Checks.Add(check);
        Assert.Throws<ArgumentException>(() => RecipeConfigLoader.PublishConfig(_entityManager, config));
        using var query = _entityManager.CreateEntityQuery(typeof(RecipeRegistry));
        Assert.IsTrue(query.IsEmptyIgnoreFilter);
        Entity source = RecipeConfigLoader.PublishConfig(_entityManager, RecipeConfigLoader.CreateDefaultConfig());
        var recipeRows = _entityManager.GetBuffer<RecipeConfigElement>(source);
        recipeRows[0] = recipe;
        _entityManager.GetBuffer<RecipeStartCheckElement>(source).Add(check);
        LogAssert.Expect(LogType.Error, new Regex(@"\[RecipeInitSystem\] Recipe .*start condition"));
        var initialization = _world.GetOrCreateSystemManaged<RecipeInitSystem>();
        initialization.Update();
        Assert.IsFalse(initialization.Enabled);
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual(source, query.GetSingletonEntity());
        Assert.IsTrue(double.IsNaN(_entityManager.GetBuffer<RecipeStartCheckElement>(source, true)[0].Amount));
        Assert.AreEqual(recipe, _entityManager.GetBuffer<RecipeConfigElement>(source, true)[0]);
    }

    [Test]
    public void Test02_SingleIngredientRecipe_IronAndCopper_CorrectMapping()
    {
        PrepareProductFluidDefinitions();
        Entity configEntity = RecipeConfigLoader.PublishConfig(
            _entityManager, RecipeConfigLoader.LoadFromResources(itemIds: RegisteredItemIds()));
        Assert.IsTrue(_entityManager.Exists(configEntity));
        var recipes = _entityManager.GetBuffer<RecipeConfigElement>(configEntity, true);
        var ingredients = _entityManager.GetBuffer<RecipeIngredientElement>(configEntity, true);
        var outputs = _entityManager.GetBuffer<RecipeOutputElement>(configEntity, true);

        // Recipe 1: Iron_Ore 1 -> Iron 1 (1.0s)
        bool found = RecipeConfigLookupUtility.TryGetRecipeIndex(recipes, 13000001, out int ironIdx);
        Assert.IsTrue(found);
        var ironRecipe = recipes[ironIdx];
        Assert.AreEqual(1.0f, ironRecipe.CraftTime);
        Assert.AreEqual(1, ironRecipe.IngredientCount);
        Assert.AreEqual(ItemIndex.Iron_Ore, ingredients[ironRecipe.IngredientStart].ItemType);
        Assert.AreEqual(1, ingredients[ironRecipe.IngredientStart].Amount);

        Assert.AreEqual(1, ironRecipe.OutputCount);
        Assert.AreEqual(ItemIndex.Iron, outputs[ironRecipe.OutputStart].ItemType);
        Assert.AreEqual(1, outputs[ironRecipe.OutputStart].Amount);
        Assert.IsFalse(outputs[ironRecipe.OutputStart].IsByproduct);

        // Recipe 2: Copper_Ore 1 -> Copper 1 (1.0s)
        bool foundCopper = RecipeConfigLookupUtility.TryGetRecipeIndex(recipes, 13000002, out int copperIdx);
        Assert.IsTrue(foundCopper);
        var copperRecipe = recipes[copperIdx];
        Assert.AreEqual(ItemIndex.Copper_Ore, ingredients[copperRecipe.IngredientStart].ItemType);
        Assert.AreEqual(ItemIndex.Copper, outputs[copperRecipe.OutputStart].ItemType);
    }

    [TestCase(1)]
    [TestCase(2)]
    public void Test05_CustomJsonWithByproducts_CorrectlyBuildsOutputs(int byproductCount)
    {
        // 부산물 개수를 바꿔 출력 구간/순서 매핑을 검사한다. 실제 제작을 진행하는 사례는 아니다.
        // 두 번째 부산물 유무만 바꾸어 공통 파싱·출력 계약을 검증한다.
        string secondByproduct = byproductCount == 2
            ? ", { \"itemId\": 12000006, \"amount\": 1 }"
            : string.Empty;
        string customJson = @"
        {
          ""recipes"": [
            {
              ""id"": 10,
              ""buildingId"": 11000003,
              ""outputItemId"": 12000005,
              ""outputAmount"": 2,
              ""craftTime"": 2.5,
              ""ingredients"": [
                { ""itemId"": 12000001, ""amount"": 3 }
              ],
              ""byproducts"": [
                { ""itemId"": 12000004, ""amount"": 1 }" + secondByproduct + @"
              ]
            }
          ]
        }";

        EnsureItemConfig();
        // Act
        Entity configEntity = RecipeConfigLoader.PublishConfig(
            _entityManager, RecipeConfigLoader.ParseJson(customJson, RegisteredItemIds()));
        var recipes = _entityManager.GetBuffer<RecipeConfigElement>(configEntity, true);
        var outputs = _entityManager.GetBuffer<RecipeOutputElement>(configEntity, true);

        // Assert
        Assert.AreEqual(1, recipes.Length);
        var recipe = recipes[0];
        Assert.AreEqual(10, recipe.Id);
        Assert.AreEqual(2.5f, recipe.CraftTime);

        Assert.AreEqual(1 + byproductCount, recipe.OutputCount);

        // 주생산품
        Assert.AreEqual(ItemIndex.Iron, outputs[recipe.OutputStart].ItemType);
        Assert.AreEqual(2, outputs[recipe.OutputStart].Amount);
        Assert.IsFalse(outputs[recipe.OutputStart].IsByproduct);

        var expectedByproducts = new[] { ItemIndex.Stone, ItemIndex.Copper };
        for (int i = 0; i < byproductCount; i++)
        {
            Assert.AreEqual(expectedByproducts[i], outputs[recipe.OutputStart + i + 1].ItemType);
            Assert.AreEqual(1, outputs[recipe.OutputStart + i + 1].Amount);
            Assert.IsTrue(outputs[recipe.OutputStart + i + 1].IsByproduct);
        }

        // Primary 헬퍼 검증
        Assert.IsTrue(recipe.TryGetPrimaryOutput(outputs, out var primary));
        Assert.AreEqual(ItemIndex.Iron, primary.ItemType);
        Assert.AreEqual(2, primary.Amount);
    }

    [TestCase(12000005)]
    [TestCase(12000004)]
    public void DuplicateSolidOutputsAreRejectedInJsonAndPreregisteredRecipes(int duplicateId)
    {
        var json = JObject.Parse(CreateRecipeJson(@"{ ""itemId"": 12000001, ""amount"": 1 }"));
        json["recipes"][0]["byproducts"] = JArray.FromObject(new[]
        {
            new { itemId = 12000004, amount = 1 },
            new { itemId = duplicateId, amount = 2 }
        });
        var ids = RegisteredItemIds();
        var error = Assert.Throws<ArgumentException>(() => RecipeConfigLoader.ParseJson(json.ToString(), ids));
        StringAssert.Contains($"duplicate output '{ids[duplicateId]}'", error.Message);

        var config = RecipeConfigLoader.CreateDefaultConfig();
        var recipe = config.Recipes[0];
        recipe.OutputStart = config.Outputs.Count;
        recipe.OutputCount = 3;
        config.Recipes[0] = recipe;
        config.Outputs.Add(new RecipeOutputElement(ItemIndex.Iron, 1));
        config.Outputs.Add(new RecipeOutputElement(ItemIndex.Stone, 1, isByproduct: true));
        config.Outputs.Add(new RecipeOutputElement(ids[duplicateId], 2, isByproduct: true));
        var rejected = Assert.Throws<ArgumentException>(() => RecipeConfigLoader.PublishConfig(_entityManager, config));
        StringAssert.Contains("duplicate output", rejected.Message);
        using var registry = _entityManager.CreateEntityQuery(typeof(RecipeRegistry));
        Assert.IsTrue(registry.IsEmptyIgnoreFilter);

        Entity entity = RecipeConfigLoader.PublishConfig(_entityManager, RecipeConfigLoader.CreateDefaultConfig());
        var recipes = _entityManager.GetBuffer<RecipeConfigElement>(entity);
        recipes[0] = recipe;
        var outputs = _entityManager.GetBuffer<RecipeOutputElement>(entity);
        for (int i = recipe.OutputStart; i < config.Outputs.Count; i++)
        {
            outputs.Add(config.Outputs[i]);
        }
        LogAssert.Expect(LogType.Error, new Regex(Regex.Escape(rejected.Message)));
        _world.GetOrCreateSystemManaged<RecipeInitSystem>().Update();
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual(entity, registry.GetSingletonEntity());
        Assert.AreEqual(config.Outputs.Count, _entityManager.GetBuffer<RecipeOutputElement>(entity).Length);
    }

    [TestCase(1, 1)]
    [TestCase(2, 3)]
    [TestCase(int.MaxValue, 1)]
    public void DuplicateIngredients_RejectPublicationAndStopInitialization(int firstAmount, int secondAmount)
    {
        EnsureItemConfig();
        var config = new RecipeConfigData();
        config.Recipes.Add(new RecipeConfigElement { Id = 10, BuildingId = TestBuildingIds.Crafter, CraftTime = 1f, IngredientCount = 2, OutputCount = 1 });
        config.Ingredients.Add(new RecipeIngredientElement(ItemIndex.Iron_Ore, firstAmount));
        config.Ingredients.Add(new RecipeIngredientElement(ItemIndex.Iron_Ore, secondAmount));
        config.Outputs.Add(new RecipeOutputElement(ItemIndex.Iron, 1));

        Assert.Throws<ArgumentException>(() => RecipeConfigLoader.PublishConfig(_entityManager, config));
        using var registryQuery = _entityManager.CreateEntityQuery(typeof(RecipeRegistry));
        Assert.IsTrue(registryQuery.IsEmptyIgnoreFilter);

        string ingredientsJson = $@"{{ ""itemId"": 12000001, ""amount"": {firstAmount} }},
            {{ ""itemId"": 12000001, ""amount"": {secondAmount} }}";
        string json = CreateRecipeJson(ingredientsJson);
        LogAssert.Expect(LogType.Error, new Regex(@"^\[RecipeInitSystem\] Recipe 10 contains duplicate ingredient 'Iron_Ore'\."));

        Assert.AreEqual(Entity.Null, RecipeInitSystem.InitializeRecipeRegistry(_entityManager, json));
        using var errorQuery = _entityManager.CreateEntityQuery(typeof(SimulationFatalError));
        Assert.AreEqual(1, errorQuery.CalculateEntityCount());
        Assert.IsTrue(registryQuery.IsEmptyIgnoreFilter);

        var initialization = _world.GetOrCreateSystemManaged<RecipeInitSystem>();
        initialization.Update();
        Assert.IsFalse(initialization.Enabled);
        Assert.IsTrue(registryQuery.IsEmptyIgnoreFilter, "Failed initialization must not retry with default recipes.");
    }

    [Test]
    public void IngredientAmountOutsideIntRange_StopsInitializationWithoutSmallCostFallback()
    {
        EnsureItemConfig();
        string json = CreateRecipeJson(@"{ ""itemId"": 12000001, ""amount"": 2147483648 }");
        LogAssert.Expect(LogType.Error, new Regex(@"^\[RecipeInitSystem\] Recipe 10 ingredient 'Iron_Ore' amount 2147483648 is outside the Int32 range\."));

        Assert.AreEqual(Entity.Null, RecipeInitSystem.InitializeRecipeRegistry(_entityManager, json));
        using var registryQuery = _entityManager.CreateEntityQuery(typeof(RecipeRegistry));
        using var errorQuery = _entityManager.CreateEntityQuery(typeof(SimulationFatalError));
        Assert.IsTrue(registryQuery.IsEmptyIgnoreFilter);
        Assert.AreEqual(1, errorQuery.CalculateEntityCount());
    }

    [Test]
    public void PreregisteredUnreferencedOutput_StopsInitializationAndPreservesBuffers()
    {
        EnsureItemConfig();
        Entity entity = RecipeConfigLoader.PublishConfig(_entityManager, RecipeConfigLoader.CreateDefaultConfig());
        var recipes = _entityManager.GetBuffer<RecipeConfigElement>(entity);
        var first = recipes[0];
        first.IsUnlocked = true;
        recipes[0] = first;
        var outputs = _entityManager.GetBuffer<RecipeOutputElement>(entity);
        int orphanIndex = outputs.Length;
        outputs.Add(new RecipeOutputElement(ItemIndex.Iron, 0, isByproduct: true));

        using var expectedRecipes = recipes.ToNativeArray(Unity.Collections.Allocator.Temp);
        using var expectedIngredients = _entityManager.GetBuffer<RecipeIngredientElement>(entity, true)
            .ToNativeArray(Unity.Collections.Allocator.Temp);
        using var expectedOutputs = outputs.ToNativeArray(Unity.Collections.Allocator.Temp);
        LogAssert.Expect(LogType.Error,
            new Regex($@"^\[RecipeInitSystem\] Output at index {orphanIndex} requires a positive amount\."));
        var initialization = _world.GetOrCreateSystemManaged<RecipeInitSystem>();

        initialization.Update();

        Assert.IsFalse(initialization.Enabled);
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        using var query = _entityManager.CreateEntityQuery(typeof(RecipeRegistry));
        Assert.AreEqual(entity, query.GetSingletonEntity());
        var preservedRecipes = _entityManager.GetBuffer<RecipeConfigElement>(entity, true);
        var preservedIngredients = _entityManager.GetBuffer<RecipeIngredientElement>(entity, true);
        var preservedOutputs = _entityManager.GetBuffer<RecipeOutputElement>(entity, true);
        Assert.AreEqual(expectedRecipes.Length, preservedRecipes.Length);
        Assert.AreEqual(expectedIngredients.Length, preservedIngredients.Length);
        Assert.AreEqual(expectedOutputs.Length, preservedOutputs.Length);
        for (int index = 0; index < expectedRecipes.Length; index++)
        {
            Assert.AreEqual(expectedRecipes[index], preservedRecipes[index]);
        }
        for (int index = 0; index < expectedIngredients.Length; index++)
        {
            Assert.AreEqual(expectedIngredients[index], preservedIngredients[index]);
        }
        for (int index = 0; index < expectedOutputs.Length; index++)
        {
            Assert.AreEqual(expectedOutputs[index], preservedOutputs[index]);
        }
    }

    private static string CreateRecipeJson(string ingredientsJson)
        => @"{ ""recipes"": [{ ""id"": 10, ""buildingId"": 11000003, ""outputItemId"": 12000005, ""craftTime"": 1,
            ""ingredients"": [" + ingredientsJson + @"] }] }";
    [TestCase(40, true)]
    [TestCase(41, false)]
    public void GeneratedRecipeInputSlotsIncludeEveryDistinctItem(int stacks, bool accepted)
    {
        EnsureItemConfig();
        using var query = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        var items = _entityManager.GetBuffer<ItemConfigElement>(query.GetSingletonEntity(), true);
        var config = new RecipeConfigData();
        foreach (var item in new[] { ItemIndex.Iron_Ore, ItemIndex.Copper_Ore, ItemIndex.Stone })
        {
            config.Ingredients.Add(new RecipeIngredientElement(item, stacks * ItemRegistry.GetMaxStack(items, item)));
        }
        config.Recipes.Add(new RecipeConfigElement
        {
            Id = 10, BuildingId = TestBuildingIds.Crafter, IngredientCount = 3, OutputCount = 1, CraftTime = 1
        });
        config.Outputs.Add(new RecipeOutputElement(ItemIndex.Iron, 1));
        if (accepted) Assert.DoesNotThrow(() => RecipeConfigLoader.ValidateItemSlots(_entityManager, config));
        else StringAssert.Contains("123/120", Assert.Throws<ArgumentException>(() =>
            RecipeConfigLoader.ValidateItemSlots(_entityManager, config)).Message);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SingleOutputSlotRejectsBatchLargerThanItsItemStack(bool byproduct)
    {
        EnsureItemConfig();
        var config = new RecipeConfigData();
        config.Recipes.Add(new RecipeConfigElement { Id = 10, BuildingId = TestBuildingIds.Crafter, OutputCount = byproduct ? 2 : 1, CraftTime = 1 });
        config.Outputs.Add(new RecipeOutputElement(ItemIndex.Iron, byproduct ? 1 : 101));
        if (byproduct) config.Outputs.Add(new RecipeOutputElement(ItemIndex.Coal, 51, isByproduct: true));
        Assert.Throws<ArgumentException>(() => RecipeConfigLoader.PublishConfig(_entityManager, config));
        using var registry = _entityManager.CreateEntityQuery(typeof(RecipeRegistry));
        Assert.IsTrue(registry.IsEmptyIgnoreFilter);
    }

}
