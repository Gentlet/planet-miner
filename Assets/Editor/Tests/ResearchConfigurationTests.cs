using System;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

public class ResearchConfigurationTests : EcsWorldTestFixture
{
    public override void SetUp()
    {
        base.SetUp();
        _world.GetOrCreateSystemManaged<ItemConfigInitSystem>().Update();
        PrepareProductFluidDefinitions();
        _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
        _world.GetOrCreateSystemManaged<RecipeInitSystem>().Update();
    }

    [Test]
    public void DefaultResource_PublishesOnceWithoutSelectingOrApplyingRewards()
    {
        var system = _world.GetOrCreateSystemManaged<ResearchConfigInitializationSystem>();
        system.Update();
        Assert.IsFalse(system.Enabled);
        Entity registry = GetRegistry();
        var definitions = _entityManager.GetBuffer<ResearchDefinitionElement>(registry, true);
        Assert.AreEqual(4, definitions.Length);
        Assert.AreEqual(14000001, definitions[0].StableId);
        Assert.AreEqual(14000004, definitions[3].StableId);
        Assert.AreEqual(2, definitions[3].PrerequisiteCount);
        Assert.AreEqual(5f, definitions[0].CycleDuration);
        Assert.AreEqual(10f, definitions[0].ProgressPerCycle);
        Assert.AreEqual(100f, definitions[0].RequiredProgress);
        Assert.AreEqual(0, _entityManager.GetComponentData<ResearchState>(registry).ActiveResearchId);
        foreach (var progress in _entityManager.GetBuffer<ResearchProgressElement>(registry, true))
        {
            Assert.AreEqual(0, progress.Progress);
            Assert.IsFalse(progress.IsCompleted);
        }
        var initialRecipes = _entityManager.GetBuffer<ResearchInitialRecipeUnlockElement>(registry, true);
        Assert.AreEqual(4, initialRecipes.Length);
        Assert.AreEqual(13000001, initialRecipes[0].RecipeId);
        Assert.AreEqual(13000002, initialRecipes[1].RecipeId);
        Assert.AreEqual(13000006, initialRecipes[2].RecipeId);
        Assert.AreEqual(13000007, initialRecipes[3].RecipeId);
        Assert.IsFalse(GetBuilding(TestBuildingIds.Splitter).IsUnlocked);
        using var spawned = _entityManager.CreateEntityQuery(typeof(BuildingIdentity));
        Assert.AreEqual(0, spawned.CalculateEntityCount());
        using var items = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Assert.AreEqual(0, items.CalculateEntityCount());

        system.Enabled = true;
        system.Update();
        Assert.AreEqual(registry, GetRegistry());
        Assert.IsFalse(system.Enabled);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RegisteredDefinitionsAndProgress_SurviveInitializerAndSystemLifetime(bool completed)
    {
        Entity registry = ResearchConfigInitializationSystem.Initialize(_entityManager);
        var progress = _entityManager.GetBuffer<ResearchProgressElement>(registry);
        var entry = progress[0];
        entry.Progress = completed ? 110f : 17f;
        entry.IsCompleted = completed;
        progress[0] = entry;
        var activeId = completed ? default : entry.ResearchId;
        _entityManager.SetComponentData(registry, new ResearchState { ActiveResearchId = activeId });
        var system = _world.GetOrCreateSystemManaged<ResearchConfigInitializationSystem>();
        system.Update();
        _world.DestroySystemManaged(system);

        Assert.AreEqual(registry, ResearchConfigInitializationSystem.Initialize(_entityManager, "invalid input"));
        Assert.AreEqual(entry.Progress, _entityManager.GetBuffer<ResearchProgressElement>(registry, true)[0].Progress);
        Assert.AreEqual(completed, _entityManager.GetBuffer<ResearchProgressElement>(registry, true)[0].IsCompleted);
        Assert.AreEqual(activeId, _entityManager.GetComponentData<ResearchState>(registry).ActiveResearchId);
        Assert.Throws<InvalidOperationException>(() => ResearchConfigLoader.PublishConfig(_entityManager, null));
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager));
    }

    [TestCase("duplicate-id")]
    [TestCase("zero-id")]
    [TestCase("overflow-id")]
    [TestCase("unknown-prerequisite")]
    [TestCase("duplicate-prerequisite")]
    [TestCase("self-prerequisite")]
    [TestCase("cycle")]
    [TestCase("unknown-item")]
    [TestCase("none-item")]
    [TestCase("duplicate-ingredient")]
    [TestCase("fractional-amount")]
    [TestCase("string-amount")]
    [TestCase("zero-amount")]
    [TestCase("overflow-buffer")]
    [TestCase("layout-overflow")]
    [TestCase("zero-duration")]
    [TestCase("negative-progress")]
    [TestCase("zero-total")]
    [TestCase("unknown-reward")]
    [TestCase("unknown-building")]
    [TestCase("building-role-without-id")]
    [TestCase("building-without-required-research")]
    [TestCase("wrong-building-research")]
    [TestCase("unknown-recipe")]
    [TestCase("unknown-initial-recipe")]
    [TestCase("duplicate-initial-recipe")]
    [TestCase("duplicate-reward")]
    [TestCase("mixed-reward-payload")]
    [TestCase("duplicate-initial-buildings-source")]
    [TestCase("missing-rewards")]
    public void InvalidConfiguration_FatalsWithoutPublishingAnyResearchState(string failure)
    {
        JObject root = DefaultJson();
        var first = (JObject)root["researches"][0];
        switch (failure)
        {
            case "duplicate-id": root["researches"][1]["researchId"] = first["researchId"].DeepClone(); break;
            case "zero-id": first["researchId"] = 0; break;
            case "overflow-id": first["researchId"] = (long)int.MaxValue + 1; break;
            case "unknown-prerequisite": first["prerequisiteIds"] = new JArray(14099999); break;
            case "duplicate-prerequisite": root["researches"][3]["prerequisiteIds"] = new JArray(14000002, 14000002); break;
            case "self-prerequisite": first["prerequisiteIds"] = new JArray(14000001); break;
            case "cycle": first["prerequisiteIds"] = new JArray(14000004); break;
            case "unknown-item": first["ingredients"][0]["itemId"] = 12099999; break;
            case "none-item": first["ingredients"][0]["itemId"] = 0; break;
            case "duplicate-ingredient": first["ingredients"][1]["itemId"] = 12000005; break;
            case "fractional-amount": first["ingredients"][0]["amount"] = 1.5; break;
            case "string-amount": first["ingredients"][0]["amount"] = "1"; break;
            case "zero-amount": first["ingredients"][0]["amount"] = 0; break;
            case "overflow-buffer": first["ingredients"][0]["amount"] = int.MaxValue; break;
            case "layout-overflow": first["ingredients"][0]["amount"] = 50000; break;
            case "zero-duration": first["cycleDuration"] = 0; break;
            case "negative-progress": first["progressPerCycle"] = -1; break;
            case "zero-total": first["requiredProgress"] = 0; break;
            case "unknown-reward": first["rewards"][0]["type"] = "ArbitraryFieldWrite"; break;
            case "unknown-building": first["rewards"][0]["buildingId"] = 11099999; break;
            case "building-role-without-id":
                var reward = (JObject)first["rewards"][0];
                reward.Remove("buildingId");
                reward["buildingType"] = "Splitter";
                break;
            case "building-without-required-research": first["rewards"][0]["buildingId"] = 11000011; break;
            case "wrong-building-research": first["rewards"][0]["buildingId"] = 11000008; break;
            case "unknown-recipe": root["researches"][1]["rewards"][0]["recipeId"] = 999; break;
            case "unknown-initial-recipe": root["initiallyUnlockedRecipeIds"] = new JArray(999); break;
            case "duplicate-initial-recipe": root["initiallyUnlockedRecipeIds"] = new JArray(13000001, 13000001); break;
            case "duplicate-reward": ((JArray)first["rewards"]).Add(first["rewards"][0].DeepClone()); break;
            case "mixed-reward-payload": first["rewards"][0]["statKey"] = "MiningSpeed"; break;
            case "duplicate-initial-buildings-source": root["initiallyUnlockedBuildings"] = new JArray("Belt"); break;
            case "missing-rewards": first.Remove("rewards"); break;
        }

        ExpectInitializationFailure();
        Assert.AreEqual(Entity.Null, ResearchConfigInitializationSystem.Initialize(_entityManager, root.ToString()));
        AssertNoPublishedResearch();
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.IsFalse(GetBuilding(TestBuildingIds.Splitter).IsUnlocked);
    }

    [TestCase(0)]
    [TestCase(1)]
    public void DuplicateRecipeRewardReportsBothResearchIdsBeforePublication(int target)
    {
        var root = DefaultJson();
        var researches = (JArray)root["researches"];
        var unlock = researches[1]["rewards"][0];
        ((JArray)researches[target]["rewards"]).Add(unlock.DeepClone());

        var error = Assert.Throws<ArgumentException>(() => ResearchConfigLoader.ParseJson(root.ToString(), RegisteredItemIds()));
        StringAssert.Contains(unlock["recipeId"].ToString(), error.Message);
        StringAssert.Contains(researches[target]["researchId"].ToString(), error.Message);
        StringAssert.Contains(researches[1]["researchId"].ToString(), error.Message);
        ExpectInitializationFailure();
        Assert.AreEqual(Entity.Null, ResearchConfigInitializationSystem.Initialize(_entityManager, root.ToString()));
        AssertNoPublishedResearch();
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
    }

    [Test]
    public void FourPositiveStatKeys_ArePublishedAsDefinitionsWithoutChangingBuildingSpeeds()
    {
        using var configs = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        var buildings = _entityManager.GetBuffer<BuildingConfigElement>(configs.GetSingletonEntity());
        for (int i = 0; i < buildings.Length; i++)
        {
            var building = buildings[i];
            if (building.BuildingId == TestBuildingIds.Belt)
            {
                building.BeltTransport.Speed = 5f;
                buildings[i] = building;
            }
        }
        JObject root = DefaultJson();
        var rewards = (JArray)root["researches"][0]["rewards"];
        foreach (string key in new[] { "MiningSpeed", "CraftingSpeed", "BeltSpeed", "ResearchSpeed" })
        {
            rewards.Add(StatReward(key, 0.10));
        }
        float originalSpeed = GetBuilding(TestBuildingIds.Miner).Mining.Speed;
        Entity registry = ResearchConfigInitializationSystem.Initialize(_entityManager, root.ToString());
        Assert.AreNotEqual(Entity.Null, registry);
        int statCount = 0;
        foreach (var reward in _entityManager.GetBuffer<ResearchRewardElement>(registry, true))
        {
            if (reward.Type == ResearchRewardTypeEnum.StatModifier)
            {
                statCount++;
                Assert.AreEqual(0.10f, reward.Bonus);
            }
        }
        Assert.AreEqual(4, statCount);
        Assert.AreEqual(originalSpeed, GetBuilding(TestBuildingIds.Miner).Mining.Speed);
    }

    [TestCase(14000002, true, true)]
    [TestCase(14000001, true, true)]
    [TestCase(14000001, false, false)]
    [TestCase(14099999, false, false)]
    [TestCase(14000002, false, false)]
    public void BuildingUnlocks_ValidateEachBuildingIdAgainstItsRequiredResearch(int requiredResearch, bool addReward, bool shouldPublish)
    {
        using var inputWorld = new World("ResearchBuildingIdConfiguration");
        var manager = inputWorld.EntityManager;
        inputWorld.GetOrCreateSystemManaged<FluidConfigInitializationSystem>().Update();
        var buildingRoot = JObject.Parse(Resources.Load<TextAsset>(BuildingConfigLoader.DefaultResourcePath).text);
        var buildings = (JArray)buildingRoot["buildingDefinitions"];
        int alternateSplitterId = TestBuildingIds.AlternateSplitter;
        JObject alternateSplitter = null;
        foreach (var building in buildings)
        {
            if ((int)building["buildingId"] == TestBuildingIds.Splitter)
            {
                alternateSplitter = (JObject)building.DeepClone();
                break;
            }
        }
        Assert.IsNotNull(alternateSplitter);
        alternateSplitter["displayName"] = "Alternate Splitter";
        alternateSplitter["requiredResearchId"] = requiredResearch;
        alternateSplitter["buildingId"] = alternateSplitterId;
        buildings.Add(alternateSplitter);
        string materialJson = Resources.Load<TextAsset>(BuildingConfigLoader.DefaultMaterialsResourcePath).text;
        Assert.IsTrue(BuildingConfigLoader.TryParseJson(buildingRoot.ToString(), materialJson, out var configs, out var materials, itemIds: RegisteredItemIds()));
        Entity buildingRegistry = BuildingConfigLoader.PublishConfig(manager, configs, materials);
        inputWorld.GetOrCreateSystemManaged<ItemConfigInitSystem>().Update();
        inputWorld.GetOrCreateSystemManaged<RecipeInitSystem>().Update();

        var researchRoot = DefaultJson();
        if (addReward)
        {
            ((JArray)researchRoot["researches"][requiredResearch - 14000001]["rewards"]).Add(new JObject
            {
                ["type"] = "BuildingUnlock",
                ["buildingId"] = alternateSplitterId
            });
        }
        if (!shouldPublish)
        {
            ExpectInitializationFailure();
        }
        Entity researchRegistry = ResearchConfigInitializationSystem.Initialize(manager, researchRoot.ToString());
        if (shouldPublish)
        {
            Assert.AreNotEqual(Entity.Null, researchRegistry);
            Assert.AreEqual(4, manager.GetBuffer<ResearchDefinitionElement>(researchRegistry, true).Length);
        }
        else
        {
            Assert.AreEqual(Entity.Null, researchRegistry);
            using var query = manager.CreateEntityQuery(typeof(ResearchRegistry));
            Assert.AreEqual(0, query.CalculateEntityCount());
        }
        Assert.AreEqual(!shouldPublish, SimulationFailureUtility.HasFatalError(manager));
        var publishedBuildings = manager.GetBuffer<BuildingConfigElement>(buildingRegistry, true);
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(publishedBuildings, TestBuildingIds.Splitter, out var first));
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(publishedBuildings, alternateSplitterId, out var second));
        Assert.AreEqual(14000001, first.RequiredResearch);
        Assert.AreEqual(requiredResearch, second.RequiredResearch);
        Assert.IsFalse(first.IsUnlocked);
        Assert.IsFalse(second.IsUnlocked);
    }

    [TestCase(0d)]
    [TestCase(-0.1d)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    [TestCase(double.NegativeInfinity)]
    public void NonpositiveOrNonfiniteBonuses_AreRejected(double bonus)
    {
        JObject root = DefaultJson();
        ((JArray)root["researches"][0]["rewards"]).Add(StatReward("MiningSpeed", bonus));
        ExpectInitializationFailure();
        Assert.AreEqual(Entity.Null, ResearchConfigInitializationSystem.Initialize(_entityManager, root.ToString()));
        AssertNoPublishedResearch();
    }

    [Test]
    public void UnknownStatKey_IsRejected()
    {
        JObject root = DefaultJson();
        ((JArray)root["researches"][0]["rewards"]).Add(StatReward("DroneCapacity", 0.10));
        ExpectInitializationFailure();
        Assert.AreEqual(Entity.Null, ResearchConfigInitializationSystem.Initialize(_entityManager, root.ToString()));
        AssertNoPublishedResearch();
    }

    [TestCase("duration")]
    [TestCase("range")]
    [TestCase("reward")]
    [TestCase("padded-id")]
    public void PublicPublisher_ValidatesMutatedTypedInputBeforeCreatingEntity(string mutation)
    {
        var data = ResearchConfigLoader.ParseJson(DefaultJson().ToString(), itemIds: RegisteredItemIds());
        var definition = data.Definitions[0];
        switch (mutation)
        {
            case "duration":
                definition.CycleDuration = float.NaN;
                break;
            case "range":
                definition.IngredientCount = int.MaxValue;
                break;
            case "padded-id":
                definition.StableId = 13000001;
                break;
            case "reward":
                data.Rewards[0] = new ResearchRewardElement
                {
                    Type = ResearchRewardTypeEnum.StatModifier,
                    StatKey = ResearchStatKeyEnum.MiningSpeed,
                    Bonus = -0.1f
                };
                break;
        }
        data.Definitions[0] = definition;
        Assert.Throws<ArgumentException>(() => ResearchConfigLoader.PublishConfig(_entityManager, data));
        AssertNoPublishedResearch();
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager));
    }

    [Test]
    public void MissingResource_IsFatalWithoutPartialPublication()
    {
        ExpectInitializationFailure();
        Assert.AreEqual(Entity.Null, ResearchConfigInitializationSystem.Initialize(_entityManager, resourcePath: "Config/DoesNotExist"));
        AssertNoPublishedResearch();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void InvalidOrDuplicateRegisteredRegistry_IsPreservedAndFatals(bool duplicate)
    {
        Entity existing = _entityManager.CreateEntity(typeof(ResearchRegistry));
        if (duplicate)
        {
            _entityManager.CreateEntity(typeof(ResearchRegistry));
        }
        ExpectInitializationFailure();
        Assert.AreEqual(Entity.Null, ResearchConfigInitializationSystem.Initialize(_entityManager));
        Assert.IsTrue(_entityManager.Exists(existing));
        using var query = _entityManager.CreateEntityQuery(typeof(ResearchRegistry));
        Assert.AreEqual(duplicate ? 2 : 1, query.CalculateEntityCount());
        Assert.IsFalse(_entityManager.HasComponent<ResearchState>(existing));
    }

    [Test]
    public void MissingConfiguredIngredient_IsRejectedBeforePublication()
    {
        using var query = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        var items = _entityManager.GetBuffer<ItemConfigElement>(query.GetSingletonEntity());
        for (int i = items.Length - 1; i >= 0; i--)
        {
            if (items[i].ItemType == ItemIndex.Copper)
            {
                items.RemoveAt(i);
            }
        }
        ExpectInitializationFailure();
        Assert.AreEqual(Entity.Null, ResearchConfigInitializationSystem.Initialize(_entityManager));
        AssertNoPublishedResearch();
    }

    [TestCase("completed-active")]
    [TestCase("threshold-uncompleted")]
    [TestCase("premature-completed")]
    [TestCase("locked-active")]
    [TestCase("completed-with-unfinished-prerequisite")]
    public void ContradictoryPreregisteredState_IsPreservedAndFatal(string contradiction)
    {
        Entity registry = ResearchConfigInitializationSystem.Initialize(_entityManager);
        var progress = _entityManager.GetBuffer<ResearchProgressElement>(registry);
        int progressIndex = contradiction == "completed-with-unfinished-prerequisite" ? 2 : 0;
        var original = progress[progressIndex];
        int activeId = default;
        switch (contradiction)
        {
            case "completed-active":
                original.Progress = 100f;
                original.IsCompleted = true;
                activeId = original.ResearchId;
                break;
            case "threshold-uncompleted":
                original.Progress = 100f;
                break;
            case "premature-completed":
                original.Progress = 17f;
                original.IsCompleted = true;
                break;
            case "locked-active":
                activeId = 14000004;
                break;
            case "completed-with-unfinished-prerequisite":
                original.Progress = 100f;
                original.IsCompleted = true;
                break;
        }
        progress[progressIndex] = original;
        _entityManager.SetComponentData(registry, new ResearchState { ActiveResearchId = activeId });

        ExpectInitializationFailure();
        Assert.AreEqual(Entity.Null, ResearchConfigInitializationSystem.Initialize(_entityManager, "unused invalid JSON"));
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        Assert.AreEqual(registry, GetRegistry());
        var preserved = _entityManager.GetBuffer<ResearchProgressElement>(registry, true)[progressIndex];
        Assert.AreEqual(original.Progress, preserved.Progress);
        Assert.AreEqual(original.IsCompleted, preserved.IsCompleted);
        Assert.AreEqual(activeId, _entityManager.GetComponentData<ResearchState>(registry).ActiveResearchId);
        Assert.AreEqual(4, _entityManager.GetBuffer<ResearchDefinitionElement>(registry, true).Length);
        if (contradiction == "completed-with-unfinished-prerequisite")
        {
            var prerequisite = _entityManager.GetBuffer<ResearchProgressElement>(registry, true)[1];
            Assert.AreEqual(0f, prerequisite.Progress);
            Assert.IsFalse(prerequisite.IsCompleted);
        }
    }

    [Test]
    public void CompletedResearchWithCompletedPrerequisites_IsPreservedWhileInactive()
    {
        Entity registry = ResearchConfigInitializationSystem.Initialize(_entityManager);
        var progress = _entityManager.GetBuffer<ResearchProgressElement>(registry);
        for (int i = 1; i <= 2; i++)
        {
            var entry = progress[i];
            entry.Progress = 100f;
            entry.IsCompleted = true;
            progress[i] = entry;
        }

        Assert.AreEqual(registry, ResearchConfigInitializationSystem.Initialize(_entityManager));
        var preserved = _entityManager.GetBuffer<ResearchProgressElement>(registry, true);
        Assert.IsTrue(preserved[1].IsCompleted);
        Assert.IsTrue(preserved[2].IsCompleted);
        Assert.AreEqual(100f, preserved[2].Progress);
        Assert.AreEqual(0, _entityManager.GetComponentData<ResearchState>(registry).ActiveResearchId);
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager));
    }

    [Test]
    public void ActiveResearchWithAllPrerequisitesCompleted_IsPreserved()
    {
        Entity registry = ResearchConfigInitializationSystem.Initialize(_entityManager);
        var progress = _entityManager.GetBuffer<ResearchProgressElement>(registry);
        for (int i = 0; i < 2; i++)
        {
            var prerequisite = progress[i];
            prerequisite.Progress = 100f;
            prerequisite.IsCompleted = true;
            progress[i] = prerequisite;
        }
        var activeId = 14000004;
        _entityManager.SetComponentData(registry, new ResearchState { ActiveResearchId = activeId });

        Assert.AreEqual(registry, ResearchConfigInitializationSystem.Initialize(_entityManager));
        Assert.AreEqual(activeId, _entityManager.GetComponentData<ResearchState>(registry).ActiveResearchId);
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager));
    }

    [Test]
    public void SpawnedResearchBuilding_ReceivesOnlyEmptyLocalCycleAtEndBuilding()
    {
        CreateGameplayPrefabDatabases();
        var lifecycle = _world.GetOrCreateSystem<BuildingLifecycleApplySystem>();
        var endBuilding = _world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
        Entity request = _entityManager.CreateEntity();
        _entityManager.AddComponentData(request, new SpawnBuildingRequest(TestBuildingIds.ResearchBuilding, int2.zero));
        Simulation.UpdateAndComplete(lifecycle);
        using (var before = _entityManager.CreateEntityQuery(typeof(ResearchCycleState)))
        {
            Assert.AreEqual(0, before.CalculateEntityCount());
        }
        Simulation.Playback(endBuilding);
        using var after = _entityManager.CreateEntityQuery(typeof(ResearchCycleState), typeof(BuildingIdentity));
        Entity building = after.GetSingletonEntity();
        var cycle = _entityManager.GetComponentData<ResearchCycleState>(building);
        Assert.AreEqual(0, cycle.ResearchId);
        Assert.AreEqual(0f, cycle.ElapsedTime);
        Assert.IsFalse(_entityManager.HasComponent<ResearchState>(building));
    }

    private static JObject DefaultJson()
    {
        return JObject.Parse(Resources.Load<TextAsset>(ResearchConfigLoader.DefaultResourcePath).text);
    }

    private static JObject StatReward(string key, double bonus)
    {
        return new JObject { ["type"] = "StatModifier", ["statKey"] = key, ["bonus"] = bonus };
    }

    private Entity GetRegistry()
    {
        using var query = _entityManager.CreateEntityQuery(typeof(ResearchRegistry));
        return query.GetSingletonEntity();
    }

    private BuildingConfigElement GetBuilding(int type)
    {
        using var query = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        var buffer = _entityManager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity(), true);
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(buffer, type, out var config));
        return config;
    }

    private void AssertNoPublishedResearch()
    {
        using var query = _entityManager.CreateEntityQuery(typeof(ResearchRegistry));
        Assert.AreEqual(0, query.CalculateEntityCount());
        using var states = _entityManager.CreateEntityQuery(typeof(ResearchState));
        Assert.AreEqual(0, states.CalculateEntityCount());
    }

    private static void ExpectInitializationFailure()
    {
        LogAssert.Expect(LogType.Error, new Regex("\\[ResearchConfigInitializationSystem\\]"));
    }
}
