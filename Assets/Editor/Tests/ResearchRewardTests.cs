using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

/// <summary>완료 기여 fixture와 실제 전체 파이프라인을 구분해 보상 공개/요청 권위/속도 소비를 검사한다.</summary>
public class ResearchRewardTests : EcsWorldTestFixture
{
    private Entity _config;
    private Entity _registry;
    private Entity _recipes;
    private JObject _json;
    private EndBuildingEntityCommandBufferSystem _end;
    private Entity _completionBuilding;

    public override void SetUp()
    {
        base.SetUp();
        _completionBuilding = Entity.Null;
        _world.GetOrCreateSystemManaged<ItemConfigInitSystem>().Update();
        PrepareProductFluidDefinitions();
        _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
        _world.GetOrCreateSystemManaged<RecipeInitSystem>().Update();
        CreateGameplayPrefabDatabases();
        using var configs = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        using var recipes = _entityManager.CreateEntityQuery(typeof(RecipeRegistry));
        _config = configs.GetSingletonEntity();
        _recipes = recipes.GetSingletonEntity();
        var buffer = _entityManager.GetBuffer<BuildingConfigElement>(_config);
        for (int i = 0; i < buffer.Length; i++)
        {
            var entry = buffer[i];
            if (entry.BuildingId == TestBuildingIds.Belt)
            {
                entry.BeltTransport.Speed = 5f;
                buffer[i] = entry;
            }
        }
        _json = JObject.Parse(Resources.Load<TextAsset>(ResearchConfigLoader.DefaultResourcePath).text);
        foreach (var research in _json["researches"])
        {
            research["cycleDuration"] = 0.1;
            research["progressPerCycle"] = 100;
            research["requiredProgress"] = 100;
        }
        AddStat(0, "MiningSpeed", 0.25);
        AddStat(0, "CraftingSpeed", 0.5);
        AddStat(0, "BeltSpeed", 0.25);
        AddStat(0, "ResearchSpeed", 0.25);
        AddStat(1, "MiningSpeed", 0.5);
        AddStat(1, "CraftingSpeed", 0.25);
        AddStat(1, "BeltSpeed", 0.25);
        AddStat(1, "ResearchSpeed", 0.25);
        _end = _world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
    }

    [Test]
    public void ParallelCompletion_PublishesMatchingBuildingUnlockAndBonusesOnce()
    {
        var configs = _entityManager.GetBuffer<BuildingConfigElement>(_config);
        var alternateSplitter = Building(TestBuildingIds.Splitter);
        alternateSplitter.BuildingId = TestBuildingIds.AlternateSplitter;
        alternateSplitter.RequiredResearch = 14000002;
        configs.Add(alternateSplitter);
        ((JArray)_json["researches"][1]["rewards"]).Add(new JObject
        {
            ["type"] = "BuildingUnlock", ["buildingId"] = alternateSplitter.BuildingId
        });
        Publish();
        Entity first = Spawn(TestBuildingIds.ResearchBuilding, int2.zero);
        Entity second = Spawn(TestBuildingIds.ResearchBuilding, new int2(5, 0));
        Select(14000001);
        Contribute(first, 14000001, 40f);
        Contribute(second, 14000001, 60f);
        _entityManager.AddComponent<Disabled>(second);
        Apply();
        Assert.IsFalse(Building(TestBuildingIds.Splitter).IsUnlocked);
        Assert.AreEqual(0d, Bonuses().MiningSpeed);
        Simulation.Playback(_end);
        Assert.IsTrue(Building(TestBuildingIds.Splitter).IsUnlocked);
        Assert.IsFalse(Building(TestBuildingIds.AlternateSplitter).IsUnlocked);
        Assert.AreEqual(0.25d, Bonuses().MiningSpeed);
        Assert.IsTrue(_entityManager.GetBuffer<ResearchProgressElement>(_registry)[0].IsCompleted);
        Assert.AreEqual(0, _entityManager.GetComponentData<ResearchCycleState>(second).ResearchId);
        Apply();
        Simulation.Playback(_end);
        Assert.AreEqual(0.25d, Bonuses().MiningSpeed);
    }

    [Test]
    public void LockedRecipeRequest_PreservesCurrentWork_ThenSucceedsAfterCompletion()
    {
        Publish();
        Entity crafter = Spawn(TestBuildingIds.Crafter, int2.zero);
        ChangeRecipe(crafter, 13000001);
        var work = _entityManager.GetComponentData<CrafterState>(crafter);
        work.Progress = 0.35f;
        work.IsCraftingActive = true;
        _entityManager.SetComponentData(crafter, work);
        Entities.CreateStoredItem(crafter, ItemTypeEnum.Iron_Ore);
        ChangeRecipe(crafter, 13000003);
        Assert.AreEqual(13000001, _entityManager.GetComponentData<CrafterState>(crafter).SelectedRecipeId);
        Assert.AreEqual(0.35f, _entityManager.GetComponentData<CrafterState>(crafter).Progress);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, crafter));
        Complete(14000002);
        ChangeRecipe(crafter, 13000003);
        Assert.AreEqual(13000003, _entityManager.GetComponentData<CrafterState>(crafter).SelectedRecipeId);
        Assert.AreEqual(0f, _entityManager.GetComponentData<CrafterState>(crafter).Progress);
        Assert.AreEqual(1, _entityManager.GetBuffer<ProductSlotElement>(crafter).Length);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));
    }

    [Test]
    public void ExistingAndNewMiners_UseAdditiveSpeedWithoutChangingProgressBaseOrSupply()
    {
        Publish();
        Entity resource = Entities.CreateResourceNode(int2.zero, ItemTypeEnum.Iron_Ore, 100);
        Entity first = Entities.CreateMiner(int2.zero, new int2(1), DirectionEnum.Up, 1f, 0.2f);
        Complete(14000001);
        Mine(first, resource);
        Assert.AreEqual(0.325f, _entityManager.GetComponentData<MinerState>(first).Progress, 0.00001f);
        Complete(14000002);
        Entity second = Entities.CreateMiner(new int2(5, 0), new int2(1), DirectionEnum.Up, 1f);
        Mine(first, resource);
        Mine(second, resource, disable: first);
        Assert.AreEqual(0.5f, _entityManager.GetComponentData<MinerState>(first).Progress, 0.00001f);
        Assert.AreEqual(0.175f, _entityManager.GetComponentData<MinerState>(second).Progress, 0.00001f);
        Assert.AreEqual(1f, _entityManager.GetComponentData<MinerState>(first).MiningSpeed);
        Assert.AreEqual(1f, _entityManager.GetComponentData<PowerDemand>(first).RequestedEnergy);
        Assert.AreEqual(1f, _entityManager.GetComponentData<PowerSupplyResult>(first).AllocatedEnergy);
    }

    [Test]
    public void ExistingCrafter_UsesBonusForRunningCycleWithoutChangingBaseSpeed()
    {
        Publish();
        Entity crafter = Entities.CreateCrafter(int2.zero, 13000001, 1f);
        var state = _entityManager.GetComponentData<CrafterState>(crafter);
        state.Progress = 0.2f;
        state.IsCraftingActive = true;
        _entityManager.SetComponentData(crafter, state);
        Complete(14000001);
        Entities.PrepareIsolatedPowerSupply(crafter);
        Simulation.SetDeltaTime(0.1f);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<CrafterWorkPreparationSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<CrafterDecisionSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<CrafterExecutionSystem>());
        var recipes = _entityManager.GetBuffer<RecipeConfigElement>(_recipes);
        Assert.IsTrue(RecipeConfigLookupUtility.TryGetRecipeIndex(recipes, 13000001, out int index));
        Assert.AreEqual(0.2f + 0.15f / recipes[index].CraftTime,
            _entityManager.GetComponentData<CrafterState>(crafter).Progress, 0.00001f);
        Assert.AreEqual(1f, _entityManager.GetComponentData<CrafterState>(crafter).Speed);
    }

    [Test]
    public void BeltBonus_AppliesToExistingAndNewBeltsFromUnchangedBaseMapSpeed()
    {
        Publish();
        Entities.CreateBelt(int2.zero, DirectionEnum.Right, 5f);
        Entities.CreateBelt(new int2(1, 0), DirectionEnum.Right, 5f);
        Entity first = Entities.CreateBeltItem(int2.zero, DirectionEnum.Right, 0f);
        Complete(14000001);
        Entities.CreateBelt(new int2(5, 0), DirectionEnum.Right, 5f);
        Entities.CreateBelt(new int2(6, 0), DirectionEnum.Right, 5f);
        Entity second = Entities.CreateBeltItem(new int2(5, 0), DirectionEnum.Right, 0f);
        Simulation.SetDeltaTime(0.1f);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BuildingSpatialSyncSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BeltSpatialSyncSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ItemSpatialSyncSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BeltMovementDecisionSystem>());
        Assert.AreEqual(0.625f, _entityManager.GetComponentData<BeltMovementDecision>(first).PlannedProgress, 0.00001f);
        Assert.AreEqual(0.625f, _entityManager.GetComponentData<BeltMovementDecision>(second).PlannedProgress, 0.00001f);
    }

    [TestCase(0.25, true, false)]
    [TestCase(0.5, false, false)]
    [TestCase(0.2, true, true)]
    public void EntireResearchBonusSum_IsCheckedAgainstBeltSafetyBeforePublication(double secondBonus, bool valid, bool decimalBoundary)
    {
        if (decimalBoundary)
        {
            foreach (var reward in _json["researches"][0]["rewards"])
            {
                if ((string)reward["statKey"] == "BeltSpeed")
                {
                    reward["bonus"] = 0.1;
                }
            }
            AddStat(0, "BeltSpeed", 0.2);
        }
        foreach (var reward in _json["researches"][1]["rewards"])
        {
            if ((string)reward["statKey"] == "BeltSpeed")
            {
                reward["bonus"] = secondBonus;
            }
        }
        var data = ResearchConfigLoader.ParseJson(_json.ToString(), itemIds: RegisteredItemIds());
        if (valid)
        {
            Assert.AreNotEqual(Entity.Null, ResearchConfigLoader.PublishConfig(_entityManager, data));
        }
        else
        {
            Assert.Throws<ArgumentException>(() => ResearchConfigLoader.PublishConfig(_entityManager, data));
            using var query = _entityManager.CreateEntityQuery(typeof(ResearchRegistry));
            Assert.IsTrue(query.IsEmptyIgnoreFilter);
            Assert.IsFalse(Building(TestBuildingIds.Splitter).IsUnlocked);
            Assert.AreEqual(0d, Bonuses().BeltSpeed);
        }
    }

    [Test]
    public void RegisteredCompletedResearch_ReconstructsEffectsWithoutDuplicatingRewards()
    {
        Publish();
        Complete(14000001);
        Complete(14000002);
        _entityManager.SetComponentData(_config, default(ResearchStatBonuses));
        Assert.AreEqual(_registry, ResearchConfigInitializationSystem.Initialize(_entityManager));
        Assert.AreEqual(0.75d, Bonuses().MiningSpeed);
        Assert.AreEqual(0.5d, Bonuses().BeltSpeed);
        Assert.AreEqual(_registry, ResearchConfigInitializationSystem.Initialize(_entityManager));
        Assert.AreEqual(0.75d, Bonuses().MiningSpeed);
        Assert.IsTrue(Building(TestBuildingIds.Splitter).IsUnlocked);
        Assert.IsTrue(_entityManager.GetBuffer<RecipeConfigElement>(_recipes)[2].IsUnlocked);
    }

    [Test]
    public void ActualPowerAndResearchPipeline_CompletesAndPublishesRewardsWithoutIncreasingRatedDemand()
    {
        _json["researches"][0]["ingredients"] = new JArray();
        _json["researches"][1]["ingredients"] = new JArray();
        _json["researches"][1]["cycleDuration"] = 1;
        _json["researches"][1]["requiredProgress"] = 1000;
        Publish();
        using (var items = _entityManager.CreateEntityQuery(typeof(ItemRegistry)))
        {
            var itemConfigs = _entityManager.GetBuffer<ItemConfigElement>(items.GetSingletonEntity());
            for (int i = 0; i < itemConfigs.Length; i++)
            {
                if (itemConfigs[i].ItemType == ItemTypeEnum.Drone)
                {
                    itemConfigs[i] = new ItemConfigElement(ItemTypeEnum.Drone, 7, itemConfigs[i].ItemId);
                }
            }
        }
        var rig = CreateFullGameSimulation();
        using (var items = _entityManager.CreateEntityQuery(typeof(ItemRegistry)))
        {
            var itemConfigs = _entityManager.GetBuffer<ItemConfigElement>(items.GetSingletonEntity());
            int preservedDroneStack = 0;
            foreach (var itemConfig in itemConfigs)
            {
                if (itemConfig.ItemType == ItemTypeEnum.Drone)
                {
                    preservedDroneStack = itemConfig.MaxStack;
                }
            }
            Assert.AreEqual(7, preservedDroneStack, "공통 준비는 운송 시나리오의 MaxStack 50을 적용하지 않는다.");
        }
        rig.SeedTransport(0, 0);
        Entity generator = rig.Spawn(TestBuildingIds.CoalGenerator, new int2(-6, 0));
        rig.Generators.Add(generator);
        Entities.CreateStoredItem(generator, ItemTypeEnum.Coal, 0);
        Entity building = rig.Spawn(TestBuildingIds.ResearchBuilding, new int2(8, 4));
        SubmitSplitterPlacement();
        rig.Tick();
        using (var sites = _entityManager.CreateEntityQuery(typeof(ConstructionSite)))
        {
            Assert.AreEqual(0, sites.CalculateEntityCount());
        }
        ResearchSelectionRequestUtility.Submit(_entityManager, 14000001);
        for (int i = 0; i < 12 && !_entityManager.GetBuffer<ResearchProgressElement>(_registry)[0].IsCompleted; i++)
        {
            rig.Tick();
        }
        Assert.IsTrue(_entityManager.GetBuffer<ResearchProgressElement>(_registry)[0].IsCompleted);
        Assert.IsTrue(Building(TestBuildingIds.Splitter).IsUnlocked);
        Assert.AreEqual(0.25d, Bonuses().ResearchSpeed);
        SubmitSplitterPlacement();
        rig.Tick();
        using (var sites = _entityManager.CreateEntityQuery(typeof(ConstructionSite)))
        {
            Assert.AreEqual(1, sites.CalculateEntityCount());
        }
        ResearchSelectionRequestUtility.Submit(_entityManager, 14000002);
        rig.Tick();
        Assert.AreEqual(0.125f, _entityManager.GetComponentData<ResearchCycleState>(building).ElapsedTime, 0.0001f);
        Assert.AreEqual(Building(TestBuildingIds.ResearchBuilding).Power.Work.MaximumConsumption * 0.1f,
            _entityManager.GetComponentData<PowerDemand>(building).RequestedEnergy, 0.0001f);
    }

    private void AddStat(int research, string key, double bonus)
    {
        ((JArray)_json["researches"][research]["rewards"]).Add(new JObject
        {
            ["type"] = "StatModifier", ["statKey"] = key, ["bonus"] = bonus
        });
    }

    private void SubmitSplitterPlacement()
    {
        BuildingPlacementRequestUtility.Submit(_entityManager,
            new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing),
            new[] { new PlacementRequestCandidateElement(TestBuildingIds.Splitter, new int2(1, 1), new int2(20, 20)) });
    }

    private void Publish()
    {
        _registry = ResearchConfigInitializationSystem.Initialize(_entityManager, _json.ToString());
        Assert.AreNotEqual(Entity.Null, _registry);
    }

    private ResearchStatBonuses Bonuses() => _entityManager.GetComponentData<ResearchStatBonuses>(_config);

    private BuildingConfigElement Building(int buildingId)
    {
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(
            _entityManager.GetBuffer<BuildingConfigElement>(_config), buildingId, out var config));
        return config;
    }

    private Entity Spawn(int type, int2 position)
    {
        BuildingPlacementRequestUtility.SubmitSpawn(_entityManager, new SpawnBuildingRequest(type, position));
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BuildingLifecycleApplySystem>());
        Simulation.Playback(_end);
        using var query = _entityManager.CreateEntityQuery(typeof(BuildingIdentity), typeof(GridPosition));
        using var buildings = query.ToEntityArray(Allocator.Temp);
        foreach (Entity building in buildings)
        {
            if (_entityManager.GetComponentData<GridPosition>(building).Value.Equals(position))
            {
                return building;
            }
        }
        throw new InvalidOperationException("Fixture spawn did not publish a building.");
    }

    private void Select(int id)
    {
        ResearchSelectionRequestUtility.Submit(_entityManager, id);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ResearchSelectionCommandSystem>());
        Simulation.Playback(_world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>());
    }

    private void Contribute(Entity building, int id, float amount)
    {
        _entityManager.GetBuffer<ResearchContributionElement>(building).Add(new ResearchContributionElement
        {
            ResearchId = id, Progress = amount
        });
    }

    private void Complete(int id)
    {
        Select(id);
        if (_completionBuilding == Entity.Null)
        {
            _completionBuilding = Spawn(TestBuildingIds.ResearchBuilding, new int2(30, 30));
        }
        Contribute(_completionBuilding, id, 100f);
        Apply();
        Simulation.Playback(_end);
    }

    private void Apply() => Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ResearchProgressApplySystem>());

    private void ChangeRecipe(Entity crafter, int id)
    {
        Entity request = _entityManager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        _entityManager.SetComponentData(request, new ChangeCrafterRecipeRequest(crafter, id));
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<CrafterRecipeCommandSystem>());
        Simulation.Playback(_world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>());
    }

    private void Mine(Entity miner, Entity resource, Entity disable = default)
    {
        if (disable != Entity.Null)
        {
            _entityManager.SetComponentEnabled<MinerDecision>(disable, false);
        }
        _entityManager.SetComponentData(miner, new MinerDecision(true, resource) { PowerTimeRatio = 1f });
        _entityManager.SetComponentEnabled<MinerDecision>(miner, true);
        Entities.PrepareIsolatedPowerSupply(miner);
        Simulation.SetDeltaTime(0.1f);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<MinerExecutionSystem>());
    }
}
