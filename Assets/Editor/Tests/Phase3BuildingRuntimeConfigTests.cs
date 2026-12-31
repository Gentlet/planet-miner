using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// 역할·목적: 건물 설정 초기 게시와 중복 생성 방지에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: 초기 게시의 유일성과 무효/중복 건축 자재의 입력 거부, 사전 등록 실패 시 원본 보존을 검사한다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase3BuildingRuntimeConfigTests : EcsWorldTestFixture
{
    public override void SetUp()
    {
        base.SetUp();
        PrepareProductFluidDefinitions();
    }

    [TestCase("null")]
    [TestCase("[]")]
    [TestCase("[null]")]
    [TestCase("[{itemId:12000001},{itemId:12000001}]")]
    [TestCase("[{itemId:12999999}]")]
    public void RejectsMalformedMiningTargetsBeforePublication(string targets)
    {
        var definitions = JObject.Parse(ContentCatalogLoader.ReadResource(BuildingConfigLoader.DefaultResourcePath));
        var row = definitions.SelectToken($"buildingDefinitions[?(@.buildingId == {TestBuildingIds.Miner})]");
        row["features"]["mining"]["targets"] = JToken.Parse(targets);
        string costs = ContentCatalogLoader.ReadResource(BuildingConfigLoader.DefaultMaterialsResourcePath);
        Assert.Catch<JsonSerializationException>(() => BuildingConfigLoader.ReadTables(
            definitions.ToString(), costs, RegisteredItemIds(), out _, out _));
    }

    [Test]
    public void OnlyRegisteredMineralsAllowPublicationAndPreRegisteredStartup()
    {
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(BuildingConfigLoader.DefaultResourcePath,
            out var configs, out var materials, itemIds: RegisteredItemIds()));
        int index = configs.FindIndex(c => c.Mining.IsPresent);
        var miner = configs[index];
        miner.MiningTargets.Items.Set(ItemIndex.Iron_Ore.Value, true);
        configs[index] = miner;
        LogAssert.Expect(LogType.Error, new Regex("mining.targets requires"));
        Assert.AreEqual(Entity.Null, BuildingConfigLoader.PublishConfig(_entityManager, configs, materials));

        var generation = _entityManager.CreateEntity(typeof(ResourceGenerationConfigElement));
        _entityManager.GetBuffer<ResourceGenerationConfigElement>(generation).Add(
            new ResourceGenerationConfigElement { ResourceType = ItemIndex.Iron_Ore, Weight = 0 });
        var owner = BuildingConfigLoader.PublishConfig(_entityManager, configs, materials);
        Assert.AreNotEqual(Entity.Null, owner);
        _entityManager.GetBuffer<ResourceGenerationConfigElement>(generation).Clear();
        LogAssert.Expect(LogType.Error, new Regex("mining.targets.*no mineral deposit"));
        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigInitSystem.*Game simulation stopped"));
        _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
    }

    [Test]
    public void MatchingDepositCannotAuthorizeAnUnregisteredMiningTarget()
    {
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(BuildingConfigLoader.DefaultResourcePath,
            out var configs, out var materials, itemIds: RegisteredItemIds()));
        var unknown = (ItemIndex)(ItemMask.Capacity - 1);
        var generation = _entityManager.CreateEntity(typeof(ResourceGenerationConfigElement));
        _entityManager.GetBuffer<ResourceGenerationConfigElement>(generation).Add(
            new ResourceGenerationConfigElement { ResourceType = unknown, Weight = 0 });
        int index = configs.FindIndex(c => c.Mining.IsPresent);
        var miner = configs[index];
        miner.MiningTargets.Items.Set(unknown.Value, true);
        configs[index] = miner;
        LogAssert.Expect(LogType.Error, new Regex("mining.targets.*not registered"));
        Assert.AreEqual(Entity.Null, BuildingConfigLoader.PublishConfig(_entityManager, configs, materials));

        var unrestricted = miner;
        unrestricted.MiningTargets = default;
        configs[index] = unrestricted;
        var owner = BuildingConfigLoader.PublishConfig(_entityManager, configs, materials);
        Assert.AreNotEqual(Entity.Null, owner);
        var published = _entityManager.GetBuffer<BuildingConfigElement>(owner);
        published[index] = miner;
        LogAssert.Expect(LogType.Error, new Regex("mining.targets.*not registered"));
        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigInitSystem.*Game simulation stopped"));
        _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
    }

    [TestCase(TestBuildingIds.Splitter, true)]
    [TestCase(TestBuildingIds.Merger, true)]
    [TestCase(TestBuildingIds.Splitter, false)]
    [TestCase(TestBuildingIds.Merger, false)]
    public void InvalidRouting_RejectsPublicationAndPreservesPreregisteredInput(int buildingId, bool addStorage)
    {
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(
            BuildingConfigLoader.DefaultResourcePath, out var configs, out var materials, itemIds: RegisteredItemIds()));
        int index = configs.FindIndex(row => row.BuildingId == buildingId);
        var valid = configs[index];
        var invalid = valid;
        if (addStorage)
        {
            invalid.ItemStorage = configs.Find(row => row.BuildingId == TestBuildingIds.Storage).ItemStorage;
        }
        else
        {
            invalid.Footprint.x = 2;
        }

        configs[index] = invalid;
        var error = new Regex($"BuildingConfigLoader.*{buildingId}.*beltRouting");
        LogAssert.Expect(LogType.Error, error);
        Assert.AreEqual(Entity.Null, BuildingConfigLoader.PublishConfig(_entityManager, configs, materials));
        using var query = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        Assert.AreEqual(0, query.CalculateEntityCount());

        configs[index] = valid;
        Entity entity = BuildingConfigLoader.PublishConfig(_entityManager, configs, materials);
        Assert.AreNotEqual(Entity.Null, entity);
        Assert.IsTrue(BuildingConfigLoader.ValidatePublishedConfig(_entityManager, entity));
        var registered = _entityManager.GetBuffer<BuildingConfigElement>(entity);
        registered[index] = invalid;
        LogAssert.Expect(LogType.Error, error);
        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigInitSystem.*Game simulation stopped"));
        _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();

        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual(entity, query.GetSingletonEntity());
        var preserved = _entityManager.GetBuffer<BuildingConfigElement>(entity, true);
        Assert.AreEqual(configs.Count, preserved.Length);
        Assert.AreEqual(invalid, preserved[index]);
        Assert.AreEqual(materials.Count, _entityManager.GetBuffer<BuildingConstructionMaterialElement>(entity, true).Length);
    }

    [TestCase(BuiltInItemEnum.None, 1)]
    [TestCase((BuiltInItemEnum)255, 1)]
    [TestCase(BuiltInItemEnum.Iron, 0)]
    [TestCase(BuiltInItemEnum.Iron, -1)]
    public void InvalidConstructionMaterial_PublicationRejectsAndPreregisteredInitStops(BuiltInItemEnum itemType, int quantity)
    {
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(
            BuildingConfigLoader.DefaultResourcePath, out var configs, out var materials, itemIds: RegisteredItemIds()));
        Assert.IsNotEmpty(materials);
        var validMaterial = materials[0];
        var invalidMaterial = validMaterial;
        invalidMaterial.ItemType = itemType;
        invalidMaterial.Quantity = quantity;
        materials[0] = invalidMaterial;

        // 공개 API가 무효 행을 부분 게시하지 않고 거부하는지 확인한다.
        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigLoader.*Construction material"));
        Assert.AreEqual(Entity.Null, BuildingConfigLoader.PublishConfig(_entityManager, configs, materials));
        using var query = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        Assert.AreEqual(0, query.CalculateEntityCount());

        // 초기화 전 사전 등록된 입력도 같은 검사로 중단하고 원본을 보존해야 한다.
        materials[0] = validMaterial;
        Entity entity = BuildingConfigLoader.PublishConfig(_entityManager, configs, materials);
        Assert.AreNotEqual(Entity.Null, entity);
        var preregisteredMaterials = _entityManager.GetBuffer<BuildingConstructionMaterialElement>(entity);
        preregisteredMaterials[0] = invalidMaterial;
        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigLoader.*Construction material"));
        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigInitSystem.*Game simulation stopped"));
        _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();

        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual(entity, query.GetSingletonEntity());
        var preservedMaterials = _entityManager.GetBuffer<BuildingConstructionMaterialElement>(entity);
        Assert.AreEqual(materials.Count, preservedMaterials.Length);
        Assert.AreEqual((int)itemType, preservedMaterials[0].ItemType.Value);
        Assert.AreEqual(quantity, preservedMaterials[0].Quantity);
    }

    [Test]
    public void DuplicateConstructionMaterial_RejectsPublicationAndPreregisteredInput()
    {
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(
            BuildingConfigLoader.DefaultResourcePath, out var configs, out var materials, itemIds: RegisteredItemIds()));
        var material = materials[0];
        material.Quantity = int.MaxValue;
        materials[0] = material;
        var duplicate = material;
        duplicate.Quantity = 1;
        materials.Add(duplicate);

        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigLoader.*Duplicate construction material"));
        Assert.AreEqual(Entity.Null, BuildingConfigLoader.PublishConfig(_entityManager, configs, materials));
        using var query = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        Assert.AreEqual(0, query.CalculateEntityCount());

        materials.RemoveAt(materials.Count - 1);
        Entity entity = BuildingConfigLoader.PublishConfig(_entityManager, configs, materials);
        Assert.AreNotEqual(Entity.Null, entity);
        _entityManager.GetBuffer<BuildingConstructionMaterialElement>(entity).Add(duplicate);

        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigLoader.*Duplicate construction material"));
        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigInitSystem.*Game simulation stopped"));
        _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();

        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual(entity, query.GetSingletonEntity());
        var preservedMaterials = _entityManager.GetBuffer<BuildingConstructionMaterialElement>(entity);
        Assert.AreEqual(materials.Count + 1, preservedMaterials.Length);
        Assert.AreEqual(int.MaxValue, preservedMaterials[0].Quantity);
        var preservedDuplicate = preservedMaterials[preservedMaterials.Length - 1];
        Assert.AreEqual(duplicate.BuildingId, preservedDuplicate.BuildingId);
        Assert.AreEqual(duplicate.ItemType, preservedDuplicate.ItemType);
        Assert.AreEqual(1, preservedDuplicate.Quantity);
    }

    [Test]
    public void ConstructionMaterialUniqueness_IsScopedToBuildingId()
    {
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(
            BuildingConfigLoader.DefaultResourcePath, out var configs, out var materials, itemIds: RegisteredItemIds()));
        var extraConfig = configs.Find(config => config.BuildingId == materials[0].BuildingId);
        extraConfig.BuildingId = 11009998;
        configs.Add(extraConfig);
        var extraMaterial = materials[0];
        extraMaterial.BuildingId = extraConfig.BuildingId;
        materials.Add(extraMaterial);

        Entity entity = BuildingConfigLoader.PublishConfig(_entityManager, configs, materials);

        Assert.AreNotEqual(Entity.Null, entity);
        Assert.IsTrue(BuildingConfigLoader.ValidatePublishedConfig(_entityManager, entity));
        Assert.AreEqual(materials.Count, _entityManager.GetBuffer<BuildingConstructionMaterialElement>(entity).Length);
    }

    [TestCase("null")]
    [TestCase("{input:null,output:{belt:false,drone:true}}")]
    [TestCase("{input:{belt:false,drone:false},output:null}")]
    [TestCase("{input:{belt:true,drone:false}}")]
    [TestCase("{input:{belt:true,drone:false},output:{belt:'false',drone:true}}")]
    public void BaseTableRejectsIncompleteTransportConfig(string settings)
    {
        var definitions = JObject.Parse(ContentCatalogLoader.ReadResource(BuildingConfigLoader.DefaultResourcePath));
        var storage = definitions.SelectToken($"buildingDefinitions[?(@.buildingId == {TestBuildingIds.Storage})]");
        storage["features"]["itemIO"] = JToken.Parse(settings);
        string costs = ContentCatalogLoader.ReadResource(BuildingConfigLoader.DefaultMaterialsResourcePath);
        var error = Assert.Catch<JsonSerializationException>(() => BuildingConfigLoader.ReadTables(
            definitions.ToString(), costs, RegisteredItemIds(), out _, out _));
        StringAssert.Contains("itemIO", error.Message);
    }

    [TestCase("belt-io", "이 건물이 지원하지 않는 입출고 방식입니다. 기능과 재고에 맞는 경로만 허용하세요.")]
    [TestCase("miner-input", "이 건물이 지원하지 않는 입출고 방식입니다. 기능과 재고에 맞는 경로만 허용하세요.")]
    [TestCase("station-drone", "이 건물이 지원하지 않는 입출고 방식입니다. 기능과 재고에 맞는 경로만 허용하세요.")]
    [TestCase("research-belt", "이 건물이 지원하지 않는 입출고 방식입니다. 기능과 재고에 맞는 경로만 허용하세요.")]
    [TestCase("belt-routing", "beltRouting은 1x1 건물에 다른 기능 없이 단독으로 지정하세요.")]
    [TestCase("belt-worker", "건물 기능이 없거나 운송, 작업, 보관 기능의 조합이 올바르지 않습니다.")]
    [TestCase("unused-power", "작업 기능이 없는 건물에서 workPower를 제거하세요.")]
    [TestCase("charging", "드론 충전에는 droneStation이 필요하며 다른 작업과 결합할 수 없습니다.")]
    [TestCase("research-fuel", "제작과 연구의 입력 칸을 창고, 드론 정거장 또는 연료 보관함과 공유할 수 없습니다.")]
    [TestCase("fuel-only", "건물 기능이 없거나 운송, 작업, 보관 기능의 조합이 올바르지 않습니다.")]
    [TestCase("multiple", "채굴, 제작, 연구, 펌프, 바닥 수집 중 한 가지 작업만 지정하세요.")]
    public void FeatureConflictKeepsFirstDiagnosticAcrossPublicationPaths(string combination, string reason)
    {
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(BuildingConfigLoader.DefaultResourcePath,
            out var configs, out var materials, itemIds: RegisteredItemIds()));
        int index = configs.FindIndex(row => row.BeltTransport.IsPresent);
        var original = configs[index];
        var invalid = original;
        var miner = configs.Find(row => row.Mining.IsPresent);
        var fuel = configs.Find(row => row.Power.Generation.FuelStorage.IsPresent).Power.Generation;
        switch (combination)
        {
            case "belt-io":
                invalid.ItemIO.IsPresent = true;
                break;
            case "miner-input":
                invalid = miner;
                invalid.ItemIO = new BuildingItemIOConfig { IsPresent = true, BeltInput = true };
                break;
            case "station-drone":
                invalid.BeltTransport = default;
                invalid.DroneStation = configs.Find(row => row.DroneStation.IsPresent).DroneStation;
                invalid.ItemIO = new BuildingItemIOConfig { IsPresent = true, DroneOutput = true };
                break;
            case "research-belt":
                invalid = configs.Find(row => row.Research.IsPresent);
                invalid.ItemIO = new BuildingItemIOConfig { IsPresent = true, BeltOutput = true };
                break;
            case "belt-routing":
                invalid.BeltRouting = BeltRoutingMode.Split;
                break;
            case "belt-worker":
                invalid.Mining = miner.Mining;
                invalid.Power.Work = miner.Power.Work;
                break;
            case "unused-power":
                invalid.BeltTransport = default;
                invalid.ItemStorage = configs.Find(row => row.ItemStorage.IsPresent).ItemStorage;
                invalid.Power.Work = miner.Power.Work;
                break;
            case "charging":
                invalid.DroneCharging = true;
                break;
            case "research-fuel":
                invalid.BeltTransport = default;
                invalid.Research = configs.Find(row => row.Research.IsPresent).Research;
                invalid.Power.Work = miner.Power.Work;
                invalid.Power.Generation = fuel;
                break;
            case "fuel-only":
                invalid.BeltTransport = default;
                invalid.Power.Generation.FuelStorage = fuel.FuelStorage;
                break;
            case "multiple":
                // 작업 전력 누락과 벨트 겸용보다 작업 중복을 먼저 진단한다.
                invalid.Mining = miner.Mining;
                invalid.Research = configs.Find(row => row.Research.IsPresent).Research;
                break;
        }

        invalid.BuildingId = original.BuildingId;
        string error = $"[BuildingConfigLoader] Building {invalid.BuildingId}: {reason}";
        configs[index] = invalid;
        LogAssert.Expect(LogType.Error, error);
        Assert.AreEqual(Entity.Null, BuildingConfigLoader.PublishConfig(_entityManager, configs, materials));

        configs[index] = original;
        Entity owner = BuildingConfigLoader.PublishConfig(_entityManager, configs, materials);
        var rows = _entityManager.GetBuffer<BuildingConfigElement>(owner);
        rows[index] = invalid;
        LogAssert.Expect(LogType.Error, error);
        Assert.IsFalse(BuildingConfigLoader.ValidatePublishedConfig(_entityManager, owner));
    }

    [Test]
    public void PreregisteredUndergroundConfigRejectsUnknownTransportKind()
    {
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(BuildingConfigLoader.DefaultResourcePath,
            out var configs, out var materials, itemIds: RegisteredItemIds()));
        Entity owner = BuildingConfigLoader.PublishConfig(_entityManager, configs, materials);
        var rows = _entityManager.GetBuffer<BuildingConfigElement>(owner);
        int index = configs.FindIndex(row => row.Underground.Kind == UndergroundTransportKind.Belt);
        var invalid = rows[index];
        invalid.Underground.Kind = (UndergroundTransportKind)255;
        rows[index] = invalid;
        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigLoader.*Invalid underground transport configuration"));
        LogAssert.Expect(LogType.Error, new Regex("BuildingConfigInitSystem.*Game simulation stopped"));
        _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual((UndergroundTransportKind)255, _entityManager.GetBuffer<BuildingConfigElement>(owner)[index].Underground.Kind);
    }

}
