using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using UnityEngine;
using UnityEngine.TestTools;

public class StartingItemConfigurationTests : EcsWorldTestFixture
{
    [Test]
    public void GeneratedSettings_ResolveItemIdsFromTheirOwnWorld()
    {
        string itemJson = Resources.Load<TextAsset>(ItemConfigInitSystem.DefaultResourcePath).text;
        var config = JsonUtility.FromJson<ItemConfigJsonData>(itemJson);
        SwapIds(config, ItemTypeEnum.Iron, ItemTypeEnum.Copper);
        SwapIds(config, ItemTypeEnum.Iron_Ore, ItemTypeEnum.Copper_Ore);

        Assert.AreNotEqual(Entity.Null, ItemConfigInitSystem.InitializeItemRegistry(_entityManager, JsonUtility.ToJson(config)));
        AssertResolvedSettings(_world, ItemTypeEnum.Copper, ItemTypeEnum.Copper_Ore);

        using var defaultWorld = new World("Default item IDs");
        AssertResolvedSettings(defaultWorld, ItemTypeEnum.Iron, ItemTypeEnum.Iron_Ore);
    }

    private static void SwapIds(ItemConfigJsonData config, ItemTypeEnum firstType, ItemTypeEnum secondType)
    {
        var first = config.Items.Find(row => row.ItemType == firstType.ToString());
        var second = config.Items.Find(row => row.ItemType == secondType.ToString());
        (first.ItemId, second.ItemId) = (second.ItemId, first.ItemId);
    }

    private static void AssertResolvedSettings(World world, ItemTypeEnum expectedMetal, ItemTypeEnum expectedOre)
    {
        var group = world.GetOrCreateSystemManaged<InitializationSystemGroup>();
        group.AddSystemToUpdateList(world.GetOrCreateSystemManaged<StartingItemConfigInitializationSystem>());
        group.AddSystemToUpdateList(world.GetOrCreateSystemManaged<ResearchConfigInitializationSystem>());
        group.AddSystemToUpdateList(world.GetOrCreateSystemManaged<RecipeInitSystem>());
        group.AddSystemToUpdateList(world.GetOrCreateSystemManaged<FluidConfigInitializationSystem>());
        group.AddSystemToUpdateList(world.GetOrCreateSystemManaged<BuildingConfigInitSystem>());
        group.AddSystemToUpdateList(world.GetOrCreateSystem<WorldGenerationConfigLoadSystem>());
        group.AddSystemToUpdateList(world.GetOrCreateSystemManaged<ItemConfigInitSystem>());
        group.SortSystems();
        group.Update();

        var manager = world.EntityManager;
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(manager));
        using var starting = manager.CreateEntityQuery(typeof(StartingItemConfig));
        using var buildings = manager.CreateEntityQuery(typeof(BuildingConfig));
        using var recipes = manager.CreateEntityQuery(typeof(RecipeRegistry));
        using var research = manager.CreateEntityQuery(typeof(ResearchRegistry));
        using var worldConfig = manager.CreateEntityQuery(typeof(ResourceGenerationSettings));
        Assert.AreEqual(expectedMetal, manager.GetBuffer<StartingItemConfigElement>(starting.GetSingletonEntity(), true)[0].ItemType);
        Assert.AreEqual(expectedMetal, manager.GetBuffer<BuildingConstructionMaterialElement>(buildings.GetSingletonEntity(), true)[0].ItemType);
        Assert.AreEqual(expectedMetal, manager.GetBuffer<RecipeOutputElement>(recipes.GetSingletonEntity(), true)[0].ItemType);
        Assert.AreEqual(expectedOre, manager.GetBuffer<RecipeIngredientElement>(recipes.GetSingletonEntity(), true)[0].ItemType);
        Assert.AreEqual(expectedMetal, manager.GetBuffer<ResearchIngredientElement>(research.GetSingletonEntity(), true)[0].ItemType);
        Assert.AreEqual(expectedOre, manager.GetBuffer<ResourceGenerationConfigElement>(worldConfig.GetSingletonEntity(), true)[0].ResourceType);
        Assert.AreEqual(14000001, manager.GetBuffer<ResearchDefinitionElement>(research.GetSingletonEntity(), true)[0].StableId);
        Assert.AreEqual(15000001, manager.GetBuffer<FloorBiomeElement>(worldConfig.GetSingletonEntity(), true)[0].Id);
    }

    [Test]
    public void DefaultResource_PublishesDefinitionsOnce_WithoutCreatingAnyItemsOrBuildings()
    {
        EnsureItemConfig();
        var system = _world.GetOrCreateSystemManaged<StartingItemConfigInitializationSystem>();
        system.Update();
        Assert.IsFalse(system.Enabled);
        Entity registered = GetConfiguration();
        var definitions = _entityManager.GetBuffer<StartingItemConfigElement>(registered, true);
        Assert.AreEqual(5, definitions.Length);
        var expectedTypes = new[]
        {
            ItemTypeEnum.Iron, ItemTypeEnum.Copper, ItemTypeEnum.Iron_Stick,
            ItemTypeEnum.Copper_Stick, ItemTypeEnum.Drone
        };
        for (int i = 0; i < definitions.Length; i++)
        {
            Assert.AreEqual(expectedTypes[i], definitions[i].ItemType);
            Assert.AreEqual(i == 4 ? 10 : 30, definitions[i].Quantity);
        }

        system.Enabled = true;
        system.Update();
        Assert.IsFalse(system.Enabled);
        Assert.AreEqual(registered, GetConfiguration());
        AssertNoSpawnedEntities();
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager));
    }

    [Test]
    public void ExplicitEmptyArray_IsReadyAndPreserved_WithoutReloadingOrCreatingItems()
    {
        Entity registered = StartingItemConfigInitializationSystem.Initialize(_entityManager, "{\"items\":[]}");
        Assert.AreEqual(registered, GetConfiguration());
        Assert.AreEqual(0, _entityManager.GetBuffer<StartingItemConfigElement>(registered).Length);
        Assert.AreEqual(registered, StartingItemConfigInitializationSystem.Initialize(_entityManager, "not JSON"));
        AssertNoSpawnedEntities();
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager));
    }

    [Test]
    public void CanonicalNames_AcceptCaseAndWhitespace_AndPreserveExactPositiveQuantities()
    {
        const string json = "{\"items\":[{\"itemType\":\" iron \",\"quantity\":2147483647},{\"itemType\":\"dRoNe\",\"quantity\":1}]}";
        Entity registered = StartingItemConfigInitializationSystem.Initialize(_entityManager, json);
        Assert.AreEqual(registered, GetConfiguration());
        var definitions = _entityManager.GetBuffer<StartingItemConfigElement>(registered, true);
        Assert.AreEqual(2, definitions.Length);
        Assert.AreEqual(ItemTypeEnum.Iron, definitions[0].ItemType);
        Assert.AreEqual(int.MaxValue, definitions[0].Quantity);
        Assert.AreEqual(ItemTypeEnum.Drone, definitions[1].ItemType);
        Assert.AreEqual(1, definitions[1].Quantity);
        AssertNoSpawnedEntities();
    }

    [TestCase("")]
    [TestCase("not JSON")]
    [TestCase("null")]
    [TestCase("[]")]
    [TestCase("{}")]
    [TestCase("{\"items\":null}")]
    [TestCase("{\"items\":{}}")]
    [TestCase("{\"items\":[null]}")]
    [TestCase("{\"items\":[1]}")]
    [TestCase("{\"items\":[{\"quantity\":1}]}")]
    [TestCase("{\"items\":[{\"itemType\":null,\"quantity\":1}]}")]
    [TestCase("{\"items\":[{\"itemType\":1,\"quantity\":1}]}")]
    [TestCase("{\"items\":[{\"itemType\":\"\",\"quantity\":1}]}")]
    [TestCase("{\"items\":[{\"itemType\":\"None\",\"quantity\":1}]}")]
    [TestCase("{\"items\":[{\"itemType\":\"Unknown\",\"quantity\":1}]}")]
    [TestCase("{\"items\":[{\"itemType\":\"5\",\"quantity\":1}]}")]
    [TestCase("{\"items\":[{\"itemType\":\"Iron\"}]}")]
    [TestCase("{\"items\":[{\"itemType\":\"Iron\",\"quantity\":null}]}")]
    [TestCase("{\"items\":[{\"itemType\":\"Iron\",\"quantity\":0}]}")]
    [TestCase("{\"items\":[{\"itemType\":\"Iron\",\"quantity\":-1}]}")]
    [TestCase("{\"items\":[{\"itemType\":\"Iron\",\"quantity\":1.5}]}")]
    [TestCase("{\"items\":[{\"itemType\":\"Iron\",\"quantity\":\"1\"}]}")]
    [TestCase("{\"items\":[{\"itemType\":\"Iron\",\"quantity\":true}]}")]
    [TestCase("{\"items\":[{\"itemType\":\"Iron\",\"quantity\":2147483648}]}")]
    [TestCase("{\"items\":[{\"itemType\":\"Iron\",\"quantity\":999999999999999999999999999999999}]}")]
    [TestCase("{\"items\":[{\"itemType\":\"Iron\",\"quantity\":1},{\"itemType\":\" iron \",\"quantity\":2}]}")]
    [TestCase("{\"items\":[{\"itemType\":\"Iron\",\"quantity\":1},{\"itemType\":\"Drone\",\"quantity\":0}]}")]
    public void InvalidInput_PublishesNothing_AndStopsWithoutRetry(string json)
    {
        ExpectInitializationFailure();
        Assert.AreEqual(Entity.Null, StartingItemConfigInitializationSystem.Initialize(_entityManager, json));
        using var configurations = _entityManager.CreateEntityQuery(typeof(StartingItemConfig));
        Assert.AreEqual(0, configurations.CalculateEntityCount());
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual(Entity.Null, StartingItemConfigInitializationSystem.Initialize(_entityManager));
        using var errors = _entityManager.CreateEntityQuery(typeof(SimulationFatalError));
        Assert.AreEqual(1, errors.CalculateEntityCount());
        AssertNoSpawnedEntities();
    }

    [Test]
    public void MissingResource_UsesCommonFatal_WithoutFallbackOrRetry()
    {
        ExpectInitializationFailure();
        Assert.AreEqual(Entity.Null, StartingItemConfigInitializationSystem.Initialize(_entityManager,
            resourcePath: "Config/__MissingStartingItemsForTests__"));
        using var configurations = _entityManager.CreateEntityQuery(typeof(StartingItemConfig));
        Assert.AreEqual(0, configurations.CalculateEntityCount());
        var system = _world.GetOrCreateSystemManaged<StartingItemConfigInitializationSystem>();
        system.Update();
        Assert.IsFalse(system.Enabled);
        Assert.AreEqual(0, configurations.CalculateEntityCount());
        using var errors = _entityManager.CreateEntityQuery(typeof(SimulationFatalError));
        Assert.AreEqual(1, errors.CalculateEntityCount());
    }

    [TestCase("bufferMissing")]
    [TestCase("zeroQuantity")]
    [TestCase("invalidType")]
    [TestCase("duplicateRow")]
    [TestCase("duplicateSingleton")]
    public void InvalidPreregistration_IsPreserved_AndDisablesInitialization(string fault)
    {
        Entity registered = _entityManager.CreateEntity(typeof(StartingItemConfig));
        if (fault != "bufferMissing")
        {
            var definitions = _entityManager.AddBuffer<StartingItemConfigElement>(registered);
            definitions.Add(new StartingItemConfigElement(
                fault == "invalidType" ? ItemTypeEnum.None : ItemTypeEnum.Iron,
                fault == "zeroQuantity" ? 0 : 3));
            if (fault == "duplicateRow")
            {
                definitions.Add(new StartingItemConfigElement(ItemTypeEnum.Iron, 4));
            }
        }

        if (fault == "duplicateSingleton")
        {
            _entityManager.CreateEntity(typeof(StartingItemConfig));
        }

        int definitionCount = _entityManager.HasBuffer<StartingItemConfigElement>(registered)
            ? _entityManager.GetBuffer<StartingItemConfigElement>(registered).Length : -1;
        ExpectInitializationFailure();
        var system = _world.GetOrCreateSystemManaged<StartingItemConfigInitializationSystem>();
        system.Update();
        Assert.IsFalse(system.Enabled);
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.IsTrue(_entityManager.Exists(registered));
        using var configurations = _entityManager.CreateEntityQuery(typeof(StartingItemConfig));
        Assert.AreEqual(fault == "duplicateSingleton" ? 2 : 1, configurations.CalculateEntityCount());
        Assert.AreEqual(definitionCount, _entityManager.HasBuffer<StartingItemConfigElement>(registered)
            ? _entityManager.GetBuffer<StartingItemConfigElement>(registered).Length : -1);
        if (definitionCount > 0)
        {
            var original = _entityManager.GetBuffer<StartingItemConfigElement>(registered, true)[0];
            Assert.AreEqual(fault == "invalidType" ? ItemTypeEnum.None : ItemTypeEnum.Iron, original.ItemType);
            Assert.AreEqual(fault == "zeroQuantity" ? 0 : 3, original.Quantity);
        }
    }

    [Test]
    public void PublishBoundary_RejectsMalformedDefinitionsAndReplacement_AndPreservesValidRegistration()
    {
        var invalid = new List<StartingItemConfigElement>
        {
            new StartingItemConfigElement(ItemTypeEnum.Iron, 1),
            new StartingItemConfigElement(ItemTypeEnum.Iron, 2)
        };
        Assert.Throws<ArgumentException>(() => StartingItemConfigLoader.PublishConfig(_entityManager, invalid));
        using var configurations = _entityManager.CreateEntityQuery(typeof(StartingItemConfig));
        Assert.AreEqual(0, configurations.CalculateEntityCount());
        var valid = new[] { new StartingItemConfigElement(ItemTypeEnum.Drone, 7) };
        Entity registered = StartingItemConfigLoader.PublishConfig(_entityManager, valid);
        Assert.AreEqual(registered, StartingItemConfigInitializationSystem.Initialize(_entityManager, "not JSON"));
        Assert.Throws<InvalidOperationException>(() => StartingItemConfigLoader.PublishConfig(_entityManager, valid));
        Assert.AreEqual(registered, configurations.GetSingletonEntity());
        Assert.AreEqual(7, _entityManager.GetBuffer<StartingItemConfigElement>(registered)[0].Quantity);
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager));
        AssertNoSpawnedEntities();
    }

    private Entity GetConfiguration()
    {
        using var query = _entityManager.CreateEntityQuery(typeof(StartingItemConfig));
        Assert.AreEqual(1, query.CalculateEntityCount());
        return query.GetSingletonEntity();
    }

    private void AssertNoSpawnedEntities()
    {
        using var items = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        using var workers = _entityManager.CreateEntityQuery(typeof(DroneWorker));
        using var buildings = _entityManager.CreateEntityQuery(typeof(BuildingIdentity));
        Assert.AreEqual(0, items.CalculateEntityCount());
        Assert.AreEqual(0, workers.CalculateEntityCount());
        Assert.AreEqual(0, buildings.CalculateEntityCount());
    }

    private static void ExpectInitializationFailure()
    {
        LogAssert.Expect(LogType.Error, new Regex("^\\[StartingItemConfigInitializationSystem\\]"));
    }
}
