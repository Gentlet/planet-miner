using System.Text.RegularExpressions;
using NUnit.Framework;
using Newtonsoft.Json.Linq;
using PlanetMiner.Config;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// 역할·목적: 건물 설정 검증·해금 조회·Authoring 목록에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: Loader/lookup과 임시 GameObject로 설정/Resources 참조를 확인하고 사례에서 GameObject를 정리한다. 실제 SubScene 베이킹/건물 가동은 실행하지 않는다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase7BuildingAuthoringPrefabTests : EcsWorldTestFixture
{
    [TestCase(null)]
    [TestCase("[]")]
    [TestCase("[1, 1, 1]")]
    [TestCase("[1.5, 1]")]
    [TestCase("[2147483648, 1]")]
    public void UnreadableFootprint_RejectsJsonWithoutReturningLists(string footprintJson)
    {
        var json = JObject.Parse(Resources.Load<TextAsset>(BuildingConfigLoader.DefaultResourcePath).text);
        var entry = (JObject)json["buildingDefinitions"][0];
        if (footprintJson == null) entry.Remove("footprint");
        else entry["footprint"] = JToken.Parse(footprintJson);

        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigLoader.*[Ff]ootprint"));
        Assert.IsFalse(BuildingConfigLoader.TryParseJson(json.ToString(), LoadMaterialsJson(), out var configs, out var materials, itemIds: RegisteredItemIds()));
        Assert.IsNull(configs);
        Assert.IsNull(materials);
    }

    [TestCase("footprint")]
    [TestCase("displayName")]
    [TestCase("duplicate")]
    public void InvalidPreregisteredDefinition_StopsSimulationAtInit_AndPreservesSource(string field)
    {
        _world.GetOrCreateSystemManaged<FluidConfigInitializationSystem>().Update();
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(
            BuildingConfigLoader.DefaultResourcePath, out var configs, out var materials, itemIds: RegisteredItemIds()));
        Entity configEntity = BuildingConfigLoader.PublishConfig(_entityManager, configs, materials);
        Assert.AreNotEqual(Entity.Null, configEntity);
        var buffer = _entityManager.GetBuffer<BuildingConfigElement>(configEntity);
        var invalid = buffer[0];
        if (field == "footprint") invalid.Footprint = int2.zero;
        if (field == "displayName") invalid.DisplayName = default;
        buffer[0] = invalid;
        if (field == "duplicate") buffer.Add(invalid);

        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigLoader.*"));
        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigInitSystem.*Game simulation stopped"));
        _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();

        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.IsTrue(_entityManager.Exists(configEntity));
        var preserved = _entityManager.GetBuffer<BuildingConfigElement>(configEntity)[0];
        Assert.AreEqual(invalid.DisplayName, preserved.DisplayName);
        Assert.AreEqual(invalid.Footprint, preserved.Footprint);
    }

    [Test]
    public void Test01_BuildingConfigLoader_ParsesAndValidatesFootprintsAndMainFacility()
    {
        // 1. Resources/Config/BuildingDefinitions.json 로드
        bool success = BuildingConfigLoader.TryLoadConfigFromResources(
            BuildingConfigLoader.DefaultResourcePath,
            out var configs,
            out var materials, itemIds: RegisteredItemIds());

        Assert.IsTrue(success, "BuildingDefinitions.json 로드가 성공해야 함");
        Assert.IsNotNull(configs);
        Assert.AreEqual(17, configs.Count);
        Assert.IsTrue(configs.Exists(c => c.BuildingId == 11000016 && c.Underground.Kind == UndergroundTransportKind.Belt &&
            c.Underground.MaximumGap == 4 && c.Underground.Speed == 7.5f && c.IsUnlocked));
        Assert.IsTrue(configs.Exists(c => c.BuildingId == 11000017 && c.Underground.Kind == UndergroundTransportKind.Pipe &&
            c.Underground.MaximumGap == 8 && c.Fluid.NetworkCapacity == 2 && c.IsUnlocked));
        Assert.IsTrue(configs.Exists(c => c.BuildingId == 11000012 && c.Fluid.Role == FluidBuildingRole.Pipe));
        Assert.IsTrue(configs.Exists(c => c.BuildingId == 11000013 && c.Fluid.Role == FluidBuildingRole.Pump));
        Assert.IsTrue(configs.Exists(c => c.BuildingId == 11000014 && c.Fluid.Role == FluidBuildingRole.Tank));
        Assert.IsTrue(configs.Exists(c => c.BuildingId == 11000015 && c.Fluid.Role == FluidBuildingRole.WaterIntake));

        // 2. 각 건물의 Footprint 검증
        bool foundBelt = false;
        bool foundMiner = false;
        bool foundCrafter = false;
        bool foundStorage = false;
        bool foundResearch = false;
        bool foundMainFacility = false;

        foreach (var c in configs)
        {
            Assert.IsNotEmpty(c.DisplayName.ToString());
            switch (c.BuildingId)
            {
                case TestBuildingIds.Belt:
                    foundBelt = true;
                    Assert.AreEqual(new int2(1, 1), c.Footprint);
                    break;
                case TestBuildingIds.Miner:
                    foundMiner = true;
                    Assert.AreEqual(new int2(2, 2), c.Footprint);
                    break;
                case TestBuildingIds.Crafter:
                    foundCrafter = true;
                    Assert.AreEqual(new int2(2, 2), c.Footprint);
                    break;
                case TestBuildingIds.Storage:
                    foundStorage = true;
                    Assert.AreEqual(new int2(1, 1), c.Footprint);
                    break;
                case TestBuildingIds.ResearchBuilding:
                    foundResearch = true;
                    Assert.AreEqual(new int2(3, 3), c.Footprint);
                    break;
                case TestBuildingIds.MainFacility:
                    foundMainFacility = true;
                    Assert.AreEqual(new int2(3, 3), c.Footprint);
                    Assert.AreEqual(50, c.ItemStorage.Slots);
                    break;
            }
        }

        Assert.IsTrue(foundBelt);
        Assert.IsTrue(foundMiner);
        Assert.IsTrue(foundCrafter);
        Assert.IsTrue(foundStorage);
        Assert.IsTrue(foundResearch);
        Assert.IsTrue(foundMainFacility);
    }

    [Test]
    public void BuildingConfigLookup_UnlockStateAndMissingType_ArePreserved()
    {
        var configEntity = _entityManager.CreateEntity(typeof(BuildingConfigElement));
        var buffer = _entityManager.GetBuffer<BuildingConfigElement>(configEntity);
        buffer.Add(TestEntityFactory.BuildingDefinition(TestBuildingIds.Belt, "Belt", 10f, 0, true, footprint: new int2(1, 1)));
        buffer.Add(TestEntityFactory.BuildingDefinition(TestBuildingIds.Miner, "Miner", 0.1f, 0, false, footprint: new int2(2, 2), power: TestEntityFactory.GetFixtureBuildingPower(TestBuildingIds.Miner)));

        Assert.IsTrue(BuildingConfigLookupUtility.IsBuildingUnlocked(buffer, TestBuildingIds.Belt));
        Assert.IsFalse(BuildingConfigLookupUtility.IsBuildingUnlocked(buffer, TestBuildingIds.Miner));
        Assert.IsFalse(BuildingConfigLookupUtility.IsBuildingUnlocked(buffer, TestBuildingIds.PowerPole));
        Assert.IsFalse(BuildingConfigLookupUtility.TryGetConfig(buffer, TestBuildingIds.PowerPole, out BuildingConfigElement missing));
        Assert.AreEqual(default(BuildingConfigElement), missing);

        Assert.IsTrue(BuildingConfigLookupUtility.SetBuildingUnlocked(ref buffer, TestBuildingIds.Miner, true));
        Assert.IsTrue(BuildingConfigLookupUtility.IsBuildingUnlocked(buffer, TestBuildingIds.Miner));
    }

    [Test]
    public void MissingDisplayName_RejectsJsonWithoutPublishingLists()
    {
        var json = JObject.Parse(Resources.Load<TextAsset>(BuildingConfigLoader.DefaultResourcePath).text);
        var entry = (JObject)json["buildingDefinitions"][0];
        entry.Remove("displayName");
        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigLoader.*"));
        Assert.IsFalse(BuildingConfigLoader.TryParseJson(json.ToString(), LoadMaterialsJson(), out var configs, out var materials, itemIds: RegisteredItemIds()));
        Assert.IsNull(configs);
        Assert.IsNull(materials);
    }

    private static string LoadMaterialsJson()
    {
        return Resources.Load<TextAsset>(BuildingConfigLoader.DefaultMaterialsResourcePath).text;
    }
}
