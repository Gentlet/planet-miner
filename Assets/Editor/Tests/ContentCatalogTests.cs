using System.IO;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using UnityEngine;
using UnityEngine.TestTools;

public class ContentCatalogTests : EcsWorldTestFixture
{
    [Test]
    public void SortedInitialization_PublishesOneCatalogBeforeProductRegistries()
    {
        var group = _world.GetOrCreateSystemManaged<InitializationSystemGroup>();
        var owner = _world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
        group.AddSystemToUpdateList(_world.GetOrCreateSystemManaged<ResearchConfigInitializationSystem>());
        group.AddSystemToUpdateList(_world.GetOrCreateSystemManaged<RecipeInitSystem>());
        group.AddSystemToUpdateList(_world.GetOrCreateSystemManaged<BuildingConfigInitSystem>());
        group.AddSystemToUpdateList(_world.GetOrCreateSystemManaged<FluidConfigInitializationSystem>());
        group.AddSystemToUpdateList(_world.GetOrCreateSystemManaged<ItemConfigInitSystem>());
        group.AddSystemToUpdateList(owner);
        group.SortSystems();
        group.Update();

        var catalog = owner.Catalog;
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual(42, catalog.Count);
        for (int index = 1; index <= catalog.Count; index++)
        {
            var row = catalog[index];
            Assert.AreEqual(index, catalog.Resolve(row.Kind, row.Key, "key"));
            Assert.AreEqual(index, catalog.Resolve(row.Kind, row.LegacyId.ToString(), "ID"));
        }
        using var research = _entityManager.CreateEntityQuery(typeof(ResearchRegistry));
        var initial = _entityManager.GetBuffer<ResearchInitialRecipeUnlockElement>(research.GetSingletonEntity());
        int recipe = catalog.Resolve(ContentKindEnum.Recipe, "base:recipe/iron", "initial unlock");
        Assert.AreEqual(catalog[recipe].LegacyId, initial[0].RecipeId);
        int item = catalog.Resolve(ContentKindEnum.Item, "base:item/drone", "item");
        Assert.AreEqual(ItemTypeEnum.Drone, RegisteredItemIds()[catalog[item].LegacyId]);
        group.Update();
        Assert.AreSame(catalog, owner.Catalog);
        Assert.IsFalse(owner.Enabled);
    }

    [Test]
    public void NamespacesAndEnumerationOrder_DoNotChangeResolution()
    {
        var iron = new ContentDefinition("base", ContentKindEnum.Item, "base:item/iron", 12000005, "base");
        var other = new ContentDefinition("alpha", ContentKindEnum.Item, "alpha:item/iron", 0, "alpha");
        var third = new ContentDefinition("beta", ContentKindEnum.Item, "beta:item/iron", 0, "beta");
        var left = new ContentCatalog(new[] { iron, other, third });
        var right = new ContentCatalog(new[] { third, iron, other });
        foreach (var row in new[] { iron, other, third })
        {
            int index = left.Resolve(row.Kind, row.Key, "input");
            Assert.AreEqual(index, right.Resolve(row.Kind, row.Key, "input"));
            Assert.AreEqual(row.Key, right[index].Key);
        }
        Assert.Throws<InvalidDataException>(() => new ContentDefinition("alpha", iron.Kind, iron.Key, 0, "alpha"));
        Assert.Throws<InvalidDataException>(() => new ContentCatalog(new[] { iron, iron }));
        Assert.Throws<InvalidDataException>(() => left.Resolve(ContentKindEnum.Recipe, iron.Key, "recipe"));
        Assert.Throws<InvalidDataException>(() => left.Resolve(ContentKindEnum.Item, "0", "none"));
    }

    [Test]
    public void MismatchedRegisteredItems_PreserveOriginalBufferAndStopInitialization()
    {
        EnsureItemConfig();
        using var registry = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        var entity = registry.GetSingletonEntity();
        var rows = _entityManager.GetBuffer<ItemConfigElement>(entity);
        var iron = rows[(int)ItemTypeEnum.Iron];
        var copper = rows[(int)ItemTypeEnum.Copper];
        rows[(int)iron.ItemType] = new ItemConfigElement(iron.ItemType, iron.MaxStack, copper.ItemId);
        rows[(int)copper.ItemType] = new ItemConfigElement(copper.ItemType, copper.MaxStack, iron.ItemId);
        var owner = _world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
        LogAssert.Expect(LogType.Error, new Regex("ItemRegistry mismatch"));
        owner.Update();
        Assert.IsNull(owner.Catalog);
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual(copper.ItemId, _entityManager.GetBuffer<ItemConfigElement>(entity)[(int)iron.ItemType].ItemId);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void UndefinedNumericItemType_IsRejectedBeforePublication(bool preRegistered)
    {
        if (preRegistered)
        {
            EnsureItemConfig();
        }
        var owner = _world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
        string Read(string path)
        {
            var json = JObject.Parse(ContentCatalogLoader.ReadResource(path));
            if (path == ContentCatalogLoader.ResourcePath)
            {
                ((JArray)json["entries"]).Add(new JObject { ["key"] = "base:item/tin", ["legacyId"] = 12000010 });
            }
            if (path == ItemConfigInitSystem.DefaultResourcePath)
            {
                ((JArray)json["Items"]).Add(new JObject { ["ItemId"] = 12000010, ["ItemType"] = "10", ["MaxStack"] = 50 });
            }
            return json.ToString();
        }

        LogAssert.Expect(LogType.Error, new Regex("Invalid ItemType 10 for 12000010"));
        owner.Initialize(Read);
        _world.GetOrCreateSystemManaged<ItemConfigInitSystem>().Update();
        Assert.IsNull(owner.Catalog);
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        using var registry = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        Assert.AreEqual(preRegistered ? 1 : 0, registry.CalculateEntityCount());
    }

    [TestCase("Config/ContentCatalog", "entries[0].key", "base:biome/renamed")]
    [TestCase("Config/ResearchConfig", "initiallyUnlockedRecipeIds[0]", 12000001)]
    [TestCase("Config/CrafterRecipeConfig", "recipes[0].ingredients[0].itemId", 12099999)]
    [TestCase("Config/ItemConfig", "Items[0].ItemType", "Drone")]
    public void FailedCandidate_DoesNotPublishOrReplaceCurrentCatalog(string path, string field, object replacement)
    {
        var active = _world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
        active.Update();
        var original = active.Catalog;
        Assert.NotNull(original);
        using var candidate = new World("Content validation");
        var owner = candidate.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
        var changed = JObject.Parse(ContentCatalogLoader.ReadResource(path));
        changed.SelectToken(field).Replace(new JValue(replacement));
        LogAssert.Expect(LogType.Error, new Regex("ContentCatalogInitializationSystem.*Game simulation stopped"));
        owner.Initialize(name => name == path ? changed.ToString() : ContentCatalogLoader.ReadResource(name));
        candidate.GetOrCreateSystemManaged<ItemConfigInitSystem>().Update();
        using var items = candidate.EntityManager.CreateEntityQuery(typeof(ItemRegistry));
        Assert.IsTrue(items.IsEmptyIgnoreFilter);
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(candidate.EntityManager));
        Assert.IsNull(owner.Catalog);
        Assert.IsFalse(owner.Enabled);
        Assert.Throws<System.InvalidOperationException>(() => ItemConfigInitSystem.ReadRegisteredItemIds(candidate.EntityManager));
        Assert.AreSame(original, active.Catalog);
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager));
    }
}
