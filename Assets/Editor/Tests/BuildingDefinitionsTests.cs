using System.Linq;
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
        var materials = _entityManager.GetBuffer<BuildingConstructionMaterialElement>(entity, true);
        Assert.AreEqual(expected.Count, configs.Length);
        Assert.AreEqual(costs.Count, materials.Length);
        for (int i = 0; i < configs.Length; i++)
        {
            var actual = configs[i];
            Assert.AreEqual(110, actual.BuildingId / 100000);
            Assert.AreEqual(expected[i], actual);
        }
        for (int i = 0; i < materials.Length; i++)
        {
            Assert.AreEqual(costs[i], materials[i]);
        }

        Assert.IsFalse(initialization.Enabled);
        initialization.Update();
        Assert.AreEqual(entity, query.GetSingletonEntity());
        Assert.AreEqual(expected.Count, _entityManager.GetBuffer<BuildingConfigElement>(entity, true).Length);
        Assert.AreEqual(costs.Count, _entityManager.GetBuffer<BuildingConstructionMaterialElement>(entity, true).Length);
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager));
    }

    [TestCase(TestBuildingIds.Splitter, "storage")]
    [TestCase(TestBuildingIds.Merger, "storage")]
    [TestCase(TestBuildingIds.Splitter, "width")]
    [TestCase(TestBuildingIds.Merger, "height")]
    [TestCase(TestBuildingIds.Splitter, "grid")]
    [TestCase(TestBuildingIds.Merger, "placement")]
    public void Routing_RejectsOtherFeaturesAndLargerFootprints(int buildingId, string fault)
    {
        var tables = JObject.Parse(Resources.Load<TextAsset>(BuildingConfigLoader.DefaultResourcePath).text);
        var buildings = (JArray)tables["buildingDefinitions"];
        var router = buildings.Single(row => (int)row["buildingId"] == buildingId);
        switch (fault)
        {
            case "storage":
                router["features"]["itemStorage"] = new JObject { ["slots"] = 3, ["filterEditable"] = true };
                break;
            case "grid":
                router["features"]["powerGrid"] = new JObject { ["supplyRange"] = 5, ["connectionRange"] = 8 };
                break;
            case "placement":
                router["features"]["placement"] = new JObject { ["mode"] = "Normal", ["indestructible"] = false };
                break;
            case "width": router["footprint"][0] = 2; break;
            case "height": router["footprint"][1] = 2; break;
        }

        string materialJson = Resources.Load<TextAsset>(BuildingConfigLoader.DefaultMaterialsResourcePath).text;
        LogAssert.Expect(LogType.Error, new Regex($"BuildingConfigLoader.*{buildingId}.*beltRouting"));
        Assert.IsFalse(BuildingConfigLoader.TryParseJson(tables.ToString(), materialJson,
            out var configs, out var costs, itemIds: RegisteredItemIds()));
        Assert.IsNull(configs);
        Assert.IsNull(costs);
    }

    [TestCase("duplicateId", "duplicate buildingId")]
    [TestCase("fractionalQuantity", "quantity")]
    [TestCase("unknownMaterialBuilding", "unknown buildingId")]
    [TestCase("unknownMaterialItem", "Unknown itemId")]
    [TestCase("mixedMaterialFormats", "materials")]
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
        Assert.AreEqual(1, materials.Find(row => row.BuildingId == TestBuildingIds.Belt && row.ItemType == ItemIndex.Iron).Quantity);
        Assert.AreEqual(10, materials.Find(row => row.BuildingId == TestBuildingIds.MainFacility && row.ItemType == ItemIndex.Iron).Quantity);
    }
}
