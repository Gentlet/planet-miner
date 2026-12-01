using System;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// 역할/목적: 월드 설정 유효성 검사에 대한 NUnit EditMode 회귀 검증.
/// 입력/검사: 잘못된 종류/수량/NaN 확률의 게시 거부, 사전 등록 바닥 구간과 실패 시 원본 보존을 검사한다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase4WorldGenerationConfigTests : EcsWorldTestFixture
{
    [TestCase(nameof(ResourceGenerationConfigElement.Weight))]
    [TestCase(nameof(ResourceGenerationConfigElement.CellFillChance))]
    public void NaNProbability_PublicationRejectsAndPreregisteredInitStops(string probabilityField)
    {
        Assert.IsTrue(WorldGenerationConfigLoader.TryLoadConfigFromResources(
            WorldGenerationConfigLoader.DefaultResourcePath, out var config, itemIds: RegisteredItemIds()));
        var validResource = config.Resources[0];
        var invalidResource = validResource;
        string errorField;
        if (probabilityField == nameof(ResourceGenerationConfigElement.Weight))
        {
            invalidResource.Weight = float.NaN;
            errorField = "weight";
        }
        else
        {
            invalidResource.CellFillChance = float.NaN;
            errorField = "cellFillChance";
        }
        config.Resources[0] = invalidResource;

        var exception = Assert.Throws<ArgumentException>(() =>
            WorldGenerationConfigLoader.PublishConfig(_entityManager, config));
        StringAssert.Contains($"Invalid {errorField}", exception.Message);
        using var query = _entityManager.CreateEntityQuery(typeof(ResourceGenerationSettings));
        Assert.AreEqual(0, query.CalculateEntityCount());
        using var floorQuery = _entityManager.CreateEntityQuery(typeof(FloorGenerationSettings));
        Assert.AreEqual(0, floorQuery.CalculateEntityCount());

        // 초기화 전에 구성한 사전 등록 입력은 실패해도 삭제하거나 보정하지 않는다.
        config.Resources[0] = validResource;
        Entity entity = WorldGenerationConfigLoader.PublishConfig(_entityManager, config);
        var preregisteredResources = _entityManager.GetBuffer<ResourceGenerationConfigElement>(entity);
        preregisteredResources[0] = invalidResource;
        LogAssert.Expect(LogType.Error,
            new Regex($"WorldGenerationConfigLoadSystem.*Invalid {errorField}.*Game simulation stopped"));
        _world.GetOrCreateSystem<WorldGenerationConfigLoadSystem>().Update(_world.Unmanaged);

        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual(entity, query.GetSingletonEntity());
        Assert.AreEqual(entity, floorQuery.GetSingletonEntity());
        var preservedResources = _entityManager.GetBuffer<ResourceGenerationConfigElement>(entity);
        Assert.AreEqual(config.Resources.Count, preservedResources.Length);
        var preservedResource = preservedResources[0];
        Assert.IsTrue(float.IsNaN(probabilityField == nameof(ResourceGenerationConfigElement.Weight)
            ? preservedResource.Weight : preservedResource.CellFillChance));
    }

    [Test]
    public void PreregisteredBiomeRangeStartingAtBufferEnd_PreservesInputAndStops()
    {
        Entity entity = PublishWorldConfig();
        int variantCount = _entityManager.GetBuffer<FloorVariantElement>(entity, true).Length;
        var biomes = _entityManager.GetBuffer<FloorBiomeElement>(entity);
        var invalidBiome = biomes[0];
        invalidBiome.VariantStart = variantCount;
        invalidBiome.VariantCount = 1;
        biomes[0] = invalidBiome;

        AssertPreregisteredInitStops(entity, "floor biome.*invalid variant range");

        var preservedBiome = _entityManager.GetBuffer<FloorBiomeElement>(entity, true)[0];
        Assert.AreEqual(variantCount, preservedBiome.VariantStart);
        Assert.AreEqual(1, preservedBiome.VariantCount);
        Assert.AreEqual(variantCount, _entityManager.GetBuffer<FloorVariantElement>(entity, true).Length);
    }

    [TestCase(-1, 1)]
    [TestCase(0, 0)]
    [TestCase(int.MaxValue, int.MaxValue)]
    public void InvalidPreregisteredBiomeRange_PreservesInputAndStops(int variantStart, int variantCount)
    {
        Entity entity = PublishWorldConfig();
        var biomes = _entityManager.GetBuffer<FloorBiomeElement>(entity);
        var invalidBiome = biomes[0];
        invalidBiome.VariantStart = variantStart;
        invalidBiome.VariantCount = variantCount;
        biomes[0] = invalidBiome;

        AssertPreregisteredInitStops(entity, "floor biome.*invalid variant range");

        var preservedBiome = _entityManager.GetBuffer<FloorBiomeElement>(entity, true)[0];
        Assert.AreEqual(variantStart, preservedBiome.VariantStart);
        Assert.AreEqual(variantCount, preservedBiome.VariantCount);
    }

    [TestCase(-1)]
    [TestCase(0)]
    [TestCase(int.MaxValue)]
    public void InvalidPreregisteredTransitionRange_PreservesInputAndStops(int transitionVariantCount)
    {
        Entity entity = PublishWorldConfig();
        var settings = _entityManager.GetComponentData<FloorGenerationSettings>(entity);
        settings.TransitionWidthInChunks = 1;
        settings.TransitionVariantCount = transitionVariantCount;
        _entityManager.SetComponentData(entity, settings);

        AssertPreregisteredInitStops(entity, "floor transition variants.*invalid range");

        Assert.AreEqual(transitionVariantCount,
            _entityManager.GetComponentData<FloorGenerationSettings>(entity).TransitionVariantCount);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PreregisteredFloorRanges_AllowExactBufferEndAndOptionalEmptyTransition(bool usesTransition)
    {
        Entity entity = PublishWorldConfig();
        var settings = _entityManager.GetComponentData<FloorGenerationSettings>(entity);
        int variantCount = settings.CornerTiles.VariantStart;
        settings.TransitionWidthInChunks = usesTransition ? 1 : 0;
        settings.TransitionVariantCount = usesTransition ? variantCount : 0;
        _entityManager.SetComponentData(entity, settings);
        var biomes = _entityManager.GetBuffer<FloorBiomeElement>(entity);
        var biome = biomes[0];
        biome.VariantStart = variantCount - 1;
        biome.VariantCount = 1;
        biomes[0] = biome;

        _world.GetOrCreateSystem<WorldGenerationConfigLoadSystem>().Update(_world.Unmanaged);

        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager));
        using var query = _entityManager.CreateEntityQuery(typeof(ResourceGenerationSettings));
        Assert.AreEqual(1, query.CalculateEntityCount());
        Assert.AreEqual(entity, query.GetSingletonEntity());
        var preservedBiome = _entityManager.GetBuffer<FloorBiomeElement>(entity, true)[0];
        Assert.AreEqual(variantCount - 1, preservedBiome.VariantStart);
        Assert.AreEqual(1, preservedBiome.VariantCount);
        Assert.AreEqual(settings.TransitionVariantCount,
            _entityManager.GetComponentData<FloorGenerationSettings>(entity).TransitionVariantCount);
    }

    [TestCase("11000001")]
    [TestCase("12099999")]
    public void UnknownResourceItemId_RejectsEntireConfig(string itemId)
    {
        // 잘못된 itemId 하나가 포함된 전체 입력을 거부하여 유효 행만 부분 게시되지 않는지 확인한다.
        string json = Resources.Load<TextAsset>(WorldGenerationConfigLoader.DefaultResourcePath).text;
        json = json.Replace("\"itemId\": 12000001", $"\"itemId\": {itemId}");
        LogAssert.Expect(LogType.Error, new Regex(".*Unknown itemId.*"));
        Assert.IsFalse(WorldGenerationConfigLoader.TryParseAndValidateJson(json, RegisteredItemIds(), out var config));
        Assert.AreEqual(0u, config.WorldSeed);
        Assert.AreEqual(0, config.InitialChunkSize);
        Assert.IsNull(config.Resources);
        Assert.IsNull(config.Floor);
        Assert.AreEqual(0, _entityManager.CreateEntityQuery(typeof(ResourceGenerationSettings)).CalculateEntityCount());
    }

    [TestCase("1", false)]
    [TestCase(" iron_ore ", true)]
    public void DirectJson_ResourceTypeRequiresItemName(string type, bool expected)
    {
        string json = Resources.Load<TextAsset>(WorldGenerationConfigLoader.DefaultResourcePath).text;
        json = json.Replace("\"itemId\": 12000001", $"\"type\": \"{type}\"");
        if (!expected)
        {
            LogAssert.Expect(LogType.Error, new Regex(".*Invalid or unrecognized resource type.*"));
        }

        Assert.AreEqual(expected, WorldGenerationConfigLoader.TryParseAndValidateJson(json, RegisteredItemIds(), out var config));
        if (expected)
        {
            Assert.AreEqual(ItemTypeEnum.Iron_Ore, config.Resources[0].ResourceType);
        }
        else
        {
            Assert.AreEqual(0u, config.WorldSeed);
            Assert.AreEqual(0, config.InitialChunkSize);
            Assert.IsNull(config.Resources);
            Assert.IsNull(config.Floor);
        }
    }

    [Test]
    public void Test08_ValidationFailure_MaxAmountEqualOrAboveIntMax_DoesNotPublish()
    {
        LogAssert.Expect(LogType.Error, new Regex(".*Invalid amount.*"));

        // maxAmount = int.MaxValue (2147483647)는 +1 오버플로를 유발하므로 거부되어야 함
        string overflowJson = $@"{{
            ""worldSeed"": 1,
            ""configs"": [
                {{
                    ""type"": ""Iron_Ore"",
                    ""weight"": 0.35,
                    ""minPatchRadius"": 1,
                    ""maxPatchRadius"": 2,
                    ""cellFillChance"": 0.1,
                    ""minAmount"": 100,
                    ""maxAmount"": {int.MaxValue}
                }}
            ]
        }}";

        bool success = WorldGenerationConfigLoader.TryParseAndValidateJson(overflowJson, RegisteredItemIds(), out var config);
        Assert.IsFalse(success, "maxAmount가 int.MaxValue이면 오버플로 방지를 위해 거부되어야 함");
        Assert.AreEqual(0u, config.WorldSeed);
        Assert.AreEqual(0, config.InitialChunkSize);
        Assert.IsNull(config.Resources);
        Assert.IsNull(config.Floor);

        // 반면 int.MaxValue - 1은 정상 통과
        string validMaxJson = Resources.Load<TextAsset>(WorldGenerationConfigLoader.DefaultResourcePath).text
            .Replace("\"maxAmount\": 300", $"\"maxAmount\": {int.MaxValue - 1}");

        bool validSuccess = WorldGenerationConfigLoader.TryParseAndValidateJson(validMaxJson, RegisteredItemIds(), out config);
        Assert.IsTrue(validSuccess, "maxAmount가 int.MaxValue - 1이면 정상 통과해야 함");
        Assert.IsNotNull(config.Resources);
    }
    [Test]
    public void ResourceOnlyPublication_PreservesResourcesAndNormalizesInitialSize()
    {
        Assert.IsTrue(WorldGenerationConfigLoader.TryLoadConfigFromResources(
            WorldGenerationConfigLoader.DefaultResourcePath, out var config, itemIds: RegisteredItemIds()));
        config.InitialChunkSize = 0;
        config.Floor = null;

        Entity entity = WorldGenerationConfigLoader.PublishConfig(_entityManager, config);

        var settings = _entityManager.GetComponentData<ResourceGenerationSettings>(entity);
        Assert.AreEqual(config.WorldSeed, settings.WorldSeed);
        Assert.AreEqual(GameConstants.DefaultInitialChunkSize, settings.InitialChunkSize);
        var resources = _entityManager.GetBuffer<ResourceGenerationConfigElement>(entity, true);
        Assert.AreEqual(config.Resources.Count, resources.Length);
        for (int index = 0; index < resources.Length; index++)
        {
            Assert.AreEqual(config.Resources[index], resources[index]);
        }
        Assert.IsFalse(_entityManager.HasComponent<FloorGenerationSettings>(entity));
        Assert.IsFalse(_entityManager.HasBuffer<FloorBiomeElement>(entity));
        Assert.IsFalse(_entityManager.HasBuffer<FloorVariantElement>(entity));
        using var query = _entityManager.CreateEntityQuery(typeof(ResourceGenerationSettings));
        Assert.AreEqual(entity, query.GetSingletonEntity());
    }

    private Entity PublishWorldConfig()
    {
        Assert.IsTrue(WorldGenerationConfigLoader.TryLoadConfigFromResources(
            WorldGenerationConfigLoader.DefaultResourcePath, out var config, itemIds: RegisteredItemIds()));
        return WorldGenerationConfigLoader.PublishConfig(_entityManager, config);
    }

    private void AssertPreregisteredInitStops(Entity entity, string errorPattern)
    {
        LogAssert.Expect(LogType.Error,
            new Regex($"WorldGenerationConfigLoadSystem.*{errorPattern}.*Game simulation stopped"));
        _world.GetOrCreateSystem<WorldGenerationConfigLoadSystem>().Update(_world.Unmanaged);

        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        using var query = _entityManager.CreateEntityQuery(typeof(ResourceGenerationSettings));
        Assert.AreEqual(1, query.CalculateEntityCount());
        Assert.AreEqual(entity, query.GetSingletonEntity());
    }
}
