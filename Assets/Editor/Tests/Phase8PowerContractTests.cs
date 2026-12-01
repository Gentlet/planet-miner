using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Config;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>Task 8.1의 통합 설정/원자적 게시/초기화 실패와 순수 범위 계약을 검증한다. 실제 망·연료·생산 실행은 포함하지 않는다.</summary>
public class Phase8PowerContractTests : EcsWorldTestFixture
{
    [SetUp]
    public override void SetUp()
    {
        base.SetUp();
        PrepareProductFluidDefinitions();
    }

    [Test]
    public void UnifiedConfig_PublishesPowerRolesAndEachFuelEnergy()
    {
        JObject json = LoadJson();
        var fuelStorage = FindEntry(json, TestBuildingIds.CoalGenerator)["features"]["powerGeneration"]["fuelStorage"];
        fuelStorage["slots"] = 2;
        fuelStorage["fuels"] = new JArray(
            new JObject { ["itemId"] = 12000003, ["energyPerItem"] = 600 },
            new JObject { ["itemId"] = 12000004, ["energyPerItem"] = 90 });
        string materialJson = Resources.Load<TextAsset>(BuildingConfigLoader.DefaultMaterialsResourcePath).text;
        Assert.IsTrue(BuildingConfigLoader.TryParseJson(json.ToString(), materialJson, out var configs, out var materials, itemIds: RegisteredItemIds()));
        Entity entity = BuildingConfigLoader.PublishConfig(_entityManager, configs, materials);
        Assert.AreNotEqual(Entity.Null, entity);
        var buffer = _entityManager.GetBuffer<BuildingConfigElement>(entity);
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(buffer, TestBuildingIds.CoalGenerator, out var generator));
        Assert.AreEqual(100f, generator.Power.Generation.MaximumGeneration);
        var publishedFuel = generator.Power.Generation.FuelStorage;
        Assert.AreEqual(2, publishedFuel.Slots);
        Assert.AreEqual(2, publishedFuel.Fuels.Length);
        Assert.AreEqual(ItemTypeEnum.Coal, publishedFuel.Fuels[0].ItemType);
        Assert.AreEqual(600f, publishedFuel.Fuels[0].EnergyPerItem);
        Assert.AreEqual(ItemTypeEnum.Stone, publishedFuel.Fuels[1].ItemType);
        Assert.AreEqual(90f, publishedFuel.Fuels[1].EnergyPerItem);
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(buffer, TestBuildingIds.PowerPole, out var pole));
        Assert.AreEqual(5, pole.Power.Grid.SupplyRange);
        Assert.AreEqual(8, pole.Power.Grid.ConnectionRange);
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(buffer, TestBuildingIds.MainFacility, out var main));
        Assert.AreEqual(0, main.Power.Grid.SupplyRange);
        Assert.AreEqual(8, main.Power.Grid.ConnectionRange);
        Assert.AreEqual(40f, main.Power.Generation.MaximumGeneration);
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(buffer, TestBuildingIds.Miner, out var miner));
        Assert.AreEqual(10f, miner.Power.Work.MaximumConsumption);
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(buffer, TestBuildingIds.Crafter, out var crafter));
        Assert.AreEqual(20f, crafter.Power.Work.MaximumConsumption);
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(buffer, TestBuildingIds.ResearchBuilding, out var research));
        Assert.AreEqual(20f, research.Power.Work.MaximumConsumption);
        Assert.IsTrue(BuildingConfigLoader.ValidatePublishedConfig(_entityManager, entity));
    }

    [Test]
    public void IntakeCycleBelowSupportedRangeIsRejectedBeforePublication()
    {
        JObject json = LoadJson();
        FindEntry(json, 11000015)["features"]["waterIntake"]["cycleSeconds"] = 1e-320;
        string materialJson = Resources.Load<TextAsset>(BuildingConfigLoader.DefaultMaterialsResourcePath).text;
        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigLoader.*Invalid fluid role"));
        Assert.IsFalse(BuildingConfigLoader.TryParseJson(json.ToString(), materialJson, out _, out _, itemIds: RegisteredItemIds()));
    }

    [Test]
    public void PowerConsumption_IsReadFromTheRequestedBuildingId()
    {
        JObject json = LoadJson();
        int efficientMinerId = TestBuildingIds.EfficientMiner;
        var efficientMinerRow = (JObject)FindEntry(json, TestBuildingIds.Miner).DeepClone();
        efficientMinerRow["buildingId"] = efficientMinerId;
        efficientMinerRow["features"]["workPower"]["maximumConsumption"] = 7;
        ((JArray)json["buildingDefinitions"]).Add(efficientMinerRow);
        string materialJson = Resources.Load<TextAsset>(BuildingConfigLoader.DefaultMaterialsResourcePath).text;
        Assert.IsTrue(BuildingConfigLoader.TryParseJson(json.ToString(), materialJson, out var configs, out var materials, itemIds: RegisteredItemIds()));
        Entity entity = BuildingConfigLoader.PublishConfig(_entityManager, configs, materials);
        var buffer = _entityManager.GetBuffer<BuildingConfigElement>(entity);
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(buffer, efficientMinerId, out var efficientMiner));
        Assert.AreEqual(7f, efficientMiner.Power.Work.MaximumConsumption);
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(buffer, TestBuildingIds.Miner, out var baseMiner));
        Assert.AreEqual(10f, baseMiner.Power.Work.MaximumConsumption);
        Assert.IsFalse(BuildingConfigLookupUtility.TryGetConfig(buffer, TestBuildingIds.Unregistered, out _));
    }

    [TestCase("missingPower")]
    [TestCase("nonfiniteGeneration")]
    [TestCase("zeroFuelSlots")]
    public void InvalidPublicPower_RejectsWithoutCreatingConfigEntity(string fault)
    {
        var config = TestEntityFactory.BuildingDefinition(TestBuildingIds.CoalGenerator, "CoalGenerator", 0f, 1, true, footprint: new int2(3, 3), power: TestEntityFactory.Power(maximumGeneration: 100f, coalEnergyPerItem: 600f));
        if (fault == "missingPower") config.Power = default;
        if (fault == "nonfiniteGeneration") config.Power.Generation.MaximumGeneration = float.NaN;
        if (fault == "zeroFuelSlots") config.Power.Generation.FuelStorage.Slots = 0;
        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigLoader.*"));
        Assert.AreEqual(Entity.Null, BuildingConfigLoader.PublishConfig(_entityManager,
            new List<BuildingConfigElement> { config }, new List<BuildingConstructionMaterialElement>()));
        using var query = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        Assert.AreEqual(0, query.CalculateEntityCount());
    }

    [Test]
    public void InvalidPreregisteredPower_InitStopsAndPreservesSource()
    {
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(
            BuildingConfigLoader.DefaultResourcePath, out var configs, out var materials, itemIds: RegisteredItemIds()));
        Entity entity = BuildingConfigLoader.PublishConfig(_entityManager, configs, materials);
        var buffer = _entityManager.GetBuffer<BuildingConfigElement>(entity);
        int index = configs.FindIndex(config => config.BuildingId == TestBuildingIds.CoalGenerator);
        var invalid = buffer[index];
        invalid.Power.Generation.FuelStorage.Fuels[0] = new BuildingFuelConfig(ItemTypeEnum.Coal, 0f);
        buffer[index] = invalid;
        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigLoader.*"));
        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigInitSystem.*Game simulation stopped"));
        _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.IsTrue(_entityManager.Exists(entity));
        Assert.AreEqual(0f, _entityManager.GetBuffer<BuildingConfigElement>(entity)[index].Power.Generation.FuelStorage.Fuels[0].EnergyPerItem);
    }

    [Test]
    public void SquareRange_IncludesBoundaryAndUsesEitherPoleRange()
    {
        Assert.IsTrue(PowerRangeUtility.Contains(int2.zero, 5, new int2(5, 5)));
        Assert.IsFalse(PowerRangeUtility.Contains(int2.zero, 5, new int2(6, 0)));
        Assert.IsTrue(PowerRangeUtility.Contains(int2.zero, 0, int2.zero));
        Assert.IsFalse(PowerRangeUtility.Contains(int2.zero, 0, new int2(1, 0)));
        Assert.IsTrue(PowerRangeUtility.AreCentersConnected(int2.zero, 1, new int2(6, 0), 8));
        Assert.IsFalse(PowerRangeUtility.AreCentersConnected(int2.zero, 1, new int2(9, 0), 8));
        Assert.IsFalse(PowerRangeUtility.Contains(new int2(int.MaxValue, 0), int.MaxValue, new int2(int.MinValue, 0)));
    }

    private static JObject LoadJson()
    {
        var asset = Resources.Load<TextAsset>(BuildingConfigLoader.DefaultResourcePath);
        Assert.IsNotNull(asset);
        return JObject.Parse(asset.text);
    }

    private static JObject FindEntry(JObject json, int buildingId)
    {
        foreach (JObject entry in (JArray)json["buildingDefinitions"])
        {
            if (entry["buildingId"].Value<int>() == buildingId) return entry;
        }
        Assert.Fail($"Missing fixture building {buildingId}.");
        return null;
    }
}
