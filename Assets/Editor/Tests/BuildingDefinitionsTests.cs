using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using UnityEngine;
using UnityEngine.TestTools;

public class BuildingDefinitionsTests : EcsWorldTestFixture
{
    [Test]
    public void Initialization_PublishesGeneratedDefinitionsAndCostsOnceWithStableIds()
    {
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(
            BuildingConfigLoader.DefaultResourcePath, out var expected, out var costs, itemIds: RegisteredItemIds()));
        PrepareProductFluidDefinitions();
        var initialization = _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>();
        initialization.Update();
        using var query = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        Entity entity = query.GetSingletonEntity();
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager));
        var configs = _entityManager.GetBuffer<BuildingConfigElement>(entity, true);
        using var runtimeQuery = _entityManager.CreateEntityQuery(typeof(BuildingRuntimeConfig));
        Assert.AreEqual(entity, runtimeQuery.GetSingletonEntity());
        var runtime = _entityManager.GetBuffer<BuildingRuntimeConfigElement>(entity, true);
        var materials = _entityManager.GetBuffer<BuildingConstructionMaterialElement>(entity, true);
        Assert.AreEqual(expected.Count, configs.Length);
        Assert.AreEqual(expected.Count, runtime.Length);
        Assert.AreEqual(costs.Count, materials.Length);
        for (int i = 0; i < configs.Length; i++)
        {
            var actual = configs[i];
            Assert.AreEqual(110, actual.BuildingId / 100000);
            Assert.AreEqual(expected[i], actual);
            Assert.AreEqual(new BuildingRuntimeConfigElement(actual.BuildingId, actual.Mining.Speed + actual.Crafting.Speed + actual.Research.Speed + actual.BeltTransport.Speed, actual.ItemStorage.Slots), runtime[i]);
        }
        for (int i = 0; i < materials.Length; i++)
        {
            Assert.AreEqual(costs[i], materials[i]);
        }

        initialization.Update();
        Assert.AreEqual(entity, query.GetSingletonEntity());
        Assert.AreEqual(entity, runtimeQuery.GetSingletonEntity());
    }

    [TestCase("duplicateId", "duplicate buildingId")]
    [TestCase("fractionalQuantity", "quantity")]
    [TestCase("unknownMaterialBuilding", "unknown buildingId")]
    [TestCase("unknownMaterialItem", "Unknown itemId")]
    [TestCase("mixedMaterialFormats", "separate buildingConstructionMaterials")]
    [TestCase("missingMaterialFile", "Missing BuildingConstructionMaterials JSON")]
    [TestCase("missingMaterialRows", "buildingConstructionMaterials")]
    [TestCase("missingDefinitionRows", "Missing buildingDefinitions array")]
    [TestCase("bothDefinitionKeys", "buildings")]
    [TestCase("legacyBuildingType", "buildingType")]
    [TestCase("flatPower", "power")]
    [TestCase("missingFeatures", "(?i:features)")]
    public void InvalidGeneratedJson_DoesNotReturnPartialDefinitions(string fault, string errorField)
    {
        var tables = JObject.Parse(Resources.Load<TextAsset>(BuildingConfigLoader.DefaultResourcePath).text);
        var materialTable = JObject.Parse(Resources.Load<TextAsset>(BuildingConfigLoader.DefaultMaterialsResourcePath).text);
        var buildings = (JArray)tables["buildingDefinitions"];
        var materials = (JArray)materialTable["buildingConstructionMaterials"];
        switch (fault)
        {
            case "duplicateId": buildings[1]["buildingId"] = buildings[0]["buildingId"].DeepClone(); break;
            case "fractionalQuantity": materials[0]["quantity"] = 1.5; break;
            case "unknownMaterialBuilding": materials[0]["buildingId"] = int.MaxValue; break;
            case "unknownMaterialItem": materials[0]["itemId"] = 12099999; break;
            case "mixedMaterialFormats": buildings[0]["materials"] = new JArray(); break;
            case "missingMaterialRows": materialTable.Remove("buildingConstructionMaterials"); break;
            case "missingDefinitionRows": tables.Remove("buildingDefinitions"); break;
            case "bothDefinitionKeys": tables["buildings"] = buildings.DeepClone(); break;
            case "legacyBuildingType": buildings[0]["buildingType"] = "Belt"; break;
            case "flatPower": buildings[0]["power"] = new JObject(); break;
            case "missingFeatures": ((JObject)buildings[0]).Remove("features"); break;
        }
        string materialJson = fault == "missingMaterialFile" ? null : materialTable.ToString();
        LogAssert.Expect(LogType.Error, new Regex($"BuildingConfigLoader.*{errorField}"));
        Assert.IsFalse(BuildingConfigLoader.TryParseJson(tables.ToString(), materialJson, out var configs, out var costs, itemIds: RegisteredItemIds()));
        Assert.IsNull(configs);
        Assert.IsNull(costs);
    }

    [Test]
    public void ConstructionMaterials_AreLinkedByIdWhenBuildingRowsAreReordered()
    {
        var tables = JObject.Parse(Resources.Load<TextAsset>(BuildingConfigLoader.DefaultResourcePath).text);
        var buildings = (JArray)tables["buildingDefinitions"];
        JToken belt = buildings[0];
        buildings.RemoveAt(0);
        buildings.Add(belt);

        string materialJson = Resources.Load<TextAsset>(BuildingConfigLoader.DefaultMaterialsResourcePath).text;
        Assert.IsTrue(BuildingConfigLoader.TryParseJson(tables.ToString(), materialJson, out _, out var materials, itemIds: RegisteredItemIds()));
        Assert.AreEqual(1, materials.Find(row => row.BuildingId == TestBuildingIds.Belt && row.ItemType == ItemTypeEnum.Iron).Quantity);
        Assert.AreEqual(10, materials.Find(row => row.BuildingId == TestBuildingIds.MainFacility && row.ItemType == ItemTypeEnum.Iron).Quantity);
    }
}
