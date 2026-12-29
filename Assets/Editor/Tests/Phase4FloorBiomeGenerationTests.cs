using System.Text.RegularExpressions;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// 역할·목적: 바닥 설정 게시·셀 선택 결정성·검증 실패에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: Resources 설정/좌표로 공동 게시·청크 경계 선택·잘못된 설정/스프라이트 거부를 검사한다. 실제 바닥 렌더링은 실행하지 않는다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase4FloorBiomeGenerationTests : EcsWorldTestFixture
{
    private Entity PublishDefault()
    {
        PrepareProductFluidDefinitions();
        // Resources 검증과 ECS 게시를 준비한다. 셀 선택은 실제 바닥 표시 결과와 구분한다.
        Assert.IsTrue(WorldGenerationConfigLoader.TryLoadConfigFromResources(
            WorldGenerationConfigLoader.DefaultResourcePath, out var config, itemIds: RegisteredItemIds()));
        Assert.IsNotNull(config.Floor);
        return WorldGenerationConfigLoader.PublishConfig(_entityManager, config);
    }

    [Test]
    public void Initialization_PublishesResourceAndFloorSettingsTogetherOnce()
    {
        EnsureItemConfig();
        PrepareProductFluidDefinitions();
        var initialization = _world.GetOrCreateSystem<WorldGenerationConfigLoadSystem>();
        Simulation.UpdateAndComplete(initialization);
        using var query = _entityManager.CreateEntityQuery(typeof(ResourceGenerationSettings));
        Entity entity = query.GetSingletonEntity();
        Assert.IsTrue(_entityManager.HasBuffer<ResourceGenerationConfigElement>(entity));
        var resource = _entityManager.GetComponentData<ResourceGenerationSettings>(entity);
        var floor = _entityManager.GetComponentData<FloorGenerationSettings>(entity);
        var biomes = _entityManager.GetBuffer<FloorBiomeElement>(entity);
        var variants = _entityManager.GetBuffer<FloorVariantElement>(entity);

        Assert.AreEqual(1u, resource.WorldSeed);
        Assert.AreEqual(WorldGeneratorVersionEnum.Natural, floor.GeneratorVersion);
        Assert.AreEqual(3, floor.BiomeRegionSizeInChunks);
        Assert.AreEqual(2, floor.TransitionWidthInChunks);
        Assert.AreEqual(24f, floor.BoundaryNoiseScaleInCells);
        Assert.AreEqual(6f, floor.BoundaryNoiseAmplitudeInCells);
        Assert.AreEqual(0.5f, floor.NearBiomePreferenceExponent);
        Assert.AreEqual(3, floor.TransitionVariantCount);
        Assert.AreEqual(3, biomes.Length);
        Assert.AreEqual(15000001, biomes[0].Id);
        Assert.AreEqual(15000002, biomes[1].Id);
        Assert.AreEqual(15000004, biomes[2].Id);
        Assert.IsTrue(floor.CornerTiles.IsConfigured);
        Assert.AreEqual(0, floor.CornerTiles.GrassBiomeIndex);
        Assert.AreEqual(1, floor.CornerTiles.DirtBiomeIndex);
        Assert.AreEqual(12, floor.CornerTiles.VariantStart);
        Assert.AreEqual(26, variants.Length);
        Assert.AreEqual("Sprites/Floor/GroundTransition01", variants[0].SpriteResourcePath.ToString());
        Assert.AreEqual("Sprites/Floor/GroundDirt03", variants[8].SpriteResourcePath.ToString());
        Assert.AreEqual("Sprites/Floor/GroundTransition01", variants[9].SpriteResourcePath.ToString());
        Assert.AreEqual("Sprites/Floor/GroundTransition03", variants[11].SpriteResourcePath.ToString());
        for (int mask = 1; mask <= 14; mask++)
        {
            StringAssert.StartsWith($"Sprites/Floor/GrassDirt/GrassDirt_{mask:00}_",
                variants[floor.CornerTiles.VariantStart + mask - 1].SpriteResourcePath.ToString());
        }

        Simulation.UpdateAndComplete(initialization);
        Assert.AreEqual(entity, query.GetSingletonEntity());
    }

    [Test]
    public void CellSelection_IsDeterministicAcrossChunkBordersAndIndependentOfOccupancy()
    {
        Entity entity = PublishDefault();
        uint seed = _entityManager.GetComponentData<ResourceGenerationSettings>(entity).WorldSeed;
        var floor = _entityManager.GetComponentData<FloorGenerationSettings>(entity);
        var biomes = _entityManager.GetBuffer<FloorBiomeElement>(entity);
        var variants = _entityManager.GetBuffer<FloorVariantElement>(entity);

        int2[] cells = { new int2(15, 0), new int2(16, 0), new int2(-1, -16), new int2(-16, -17), new int2(48, 1) };
        var first = new FloorTileSelection[cells.Length];
        for (int i = 0; i < cells.Length; i++)
            first[i] = FloorBiomeSampler.SelectFloor(seed, floor, biomes, variants, cells[i]);

        // Occupancy has no input to the sampler; creating a resource on one selected cell cannot change its floor.
        Entity resource = _entityManager.CreateEntity(typeof(GridPosition), typeof(ResourceNode));
        _entityManager.SetComponentData(resource, new GridPosition { Value = cells[1] });
        biomes = _entityManager.GetBuffer<FloorBiomeElement>(entity);
        variants = _entityManager.GetBuffer<FloorVariantElement>(entity);
        for (int i = cells.Length - 1; i >= 0; i--)
        {
            FloorTileSelection next = FloorBiomeSampler.SelectFloor(seed, floor, biomes, variants, cells[i]);
            Assert.AreEqual(first[i].BiomeIndex, next.BiomeIndex);
            Assert.AreEqual(first[i].VariantIndex, next.VariantIndex);
            Assert.AreEqual(first[i].UsesTransitionVariant, next.UsesTransitionVariant);
            FloorVariantElement variant = FloorBiomeSampler.GetVariant(biomes, variants, next);
            Assert.IsNotNull(Resources.Load<Sprite>(variant.SpriteResourcePath.ToString()));
        }
    }

    [TestCase(WorldGeneratorVersionEnum.Natural, -2, -2, 6.390f)]
    [TestCase(WorldGeneratorVersionEnum.Grid, -2, -1, 9.890f)]
    public void RegionAndDistance_MatchGeneratorOnBothSidesOfChunkSeam(WorldGeneratorVersionEnum version,
        int regionX, int regionY, float distance)
    {
        Entity entity = PublishDefault();
        var settings = _entityManager.GetComponentData<FloorGenerationSettings>(entity);
        settings.GeneratorVersion = version;
        var cell = new int2(-81, -35);
        int2 region = FloorBiomeSampler.SampleCornerRegion(1, settings, cell, 0, 0, out float actual);
        Assert.AreEqual(new int2(regionX, regionY), region);
        Assert.AreEqual(distance, actual, 0.002f);

        var left = new int2(-96, -48);
        var right = left + new int2(ChunkUtility.ChunkSize, 0);
        for (int row = 0; row <= ChunkUtility.ChunkSize; row++)
        {
            var a = FloorBiomeSampler.SampleCornerRegion(1, settings, left, ChunkUtility.ChunkSize, row, out float da);
            var b = FloorBiomeSampler.SampleCornerRegion(1, settings, right, 0, row, out float db);
            Assert.AreEqual(a, b);
            Assert.AreEqual(da, db);
        }
    }

    [TestCase(WorldGeneratorVersionEnum.Grid)]
    [TestCase(WorldGeneratorVersionEnum.Natural)]
    public void CoordinateLimits_KeepTableBuilderRangeAcrossGenerators(WorldGeneratorVersionEnum version)
    {
        Entity entity = PublishDefault();
        var settings = _entityManager.GetComponentData<FloorGenerationSettings>(entity);
        settings.GeneratorVersion = version;
        settings.BiomeRegionSizeInChunks = 1;
        settings.TransitionWidthInChunks = 1;
        settings.BoundaryNoiseScaleInCells = 2f;
        settings.BoundaryNoiseAmplitudeInCells = 3e10f;
        Assert.IsTrue(FloorBiomeSampler.HasSafeCoordinateConversions(settings));
        var edge = new int2(int.MaxValue, int.MinValue);
        FloorBiomeSampler.SampleCornerRegion(1, settings, edge, 1, 0, out float distance);
        Assert.IsTrue(math.isfinite(distance));
        Assert.GreaterOrEqual(distance, 0f);

        settings.BoundaryNoiseAmplitudeInCells = 3.3e10f;
        Assert.IsFalse(FloorBiomeSampler.HasSafeCoordinateConversions(settings));
    }

    [Test]
    public void OppositeRegions_DoNotForceIdenticalBiomes()
    {
        var entity = PublishDefault();
        var biomes = _entityManager.GetBuffer<FloorBiomeElement>(entity, true);
        int same = 0;
        const int side = 64;
        for (int y = 1; y <= side; y++)
        {
            for (int x = 1; x <= side; x++)
            {
                var region = new int2(x, y);
                int a = FloorBiomeSampler.SelectBiomeIndex(1, biomes, region, WorldGeneratorVersionEnum.Natural);
                int b = FloorBiomeSampler.SelectBiomeIndex(1, biomes, -region, WorldGeneratorVersionEnum.Natural);
                if (a == b) same++;
            }
        }
        // 기본 세 바이옴은 같은 가중치다. 대칭 위치도 독립적으로 고르면 약 1/3이 일치한다.
        Assert.That(same / (float)(side * side), Is.InRange(0.30f, 0.37f));
    }

    [Test]
    public void InvalidFloorSettingsOrMissingSprite_FailWithoutPartialPublication()
    {
        string json = Resources.Load<TextAsset>(WorldGenerationConfigLoader.DefaultResourcePath).text;
        string[] invalid =
        {
            json.Replace("\"transitionWidthInChunks\": 2", "\"transitionWidthInChunks\": 4"),
            json.Replace("Sprites/Floor/GroundGrass", "Sprites/Floor/DoesNotExist"),
            json.Replace("\"biomeId\": 15000001", "\"biomeId\": 14000001"),
            json.Replace("\"biomeId\": 15000001", "\"biomeId\": \"15000001\"")
        };
        foreach (string candidate in invalid)
        {
            LogAssert.Expect(LogType.Error, new Regex(".*(Invalid floor generation parameters|Invalid floor variant or missing Sprite|Invalid or duplicate floor biome|biomeId must be an integer).*"));
            Assert.IsFalse(WorldGenerationConfigLoader.TryParseAndValidateJson(
                candidate, RegisteredItemIds(), out var config));
            Assert.AreEqual(0u, config.WorldSeed);
            Assert.AreEqual(0, config.InitialChunkSize);
            Assert.IsNull(config.Resources);
            Assert.IsNull(config.Floor);
        }
        Assert.AreEqual(0, _entityManager.CreateEntityQuery(typeof(ResourceGenerationSettings)).CalculateEntityCount());
    }
}
