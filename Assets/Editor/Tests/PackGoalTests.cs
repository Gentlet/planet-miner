using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class PackGoalTests
{
    private const string First = "survey:goal/stock";
    private const string Next = "survey:goal/assembly";
    private const string Manifest = @"{
        'format':1, 'id':'survey', 'version':'1.0.0',
        'goals':[
            {'id':'survey:goal/stock', 'displayName':'전초 기지', 'description':'주 시설에 철을 보냅니다.',
             'buildings':[{'building':'base:building/main_facility','count':1}],
             'deliveries':[{'item':'base:item/iron','amount':32}]},
            {'id':'survey:goal/assembly', 'displayName':'조립 준비', 'description':'창고 한 곳과 구리가 필요합니다.',
             'prerequisites':['survey:goal/stock'],
             'buildings':[{'building':'base:building/storage','count':1}],
             'deliveries':[{'item':'base:item/copper','amount':2}]}
        ]
    }";
    private string _root;
    private string _mods;
    private string _file;

    [SetUp]
    public void Install()
    {
        _root = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", "PackGoalTests",
            Guid.NewGuid().ToString("N")));
        _mods = Path.Combine(_root, "Mods");
        _file = Path.Combine(Directory.CreateDirectory(Path.Combine(_mods, "survey")).FullName, "manifest.json");
        File.WriteAllText(_file, JObject.Parse(Manifest).ToString());
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_root, true);

    private PackGoals Initialize(World world)
    {
        var catalog = world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsNotNull(catalog.Goals, catalog.FailureReason);
        return catalog.Goals;
    }

    [TestCase("goals[0].deliveries[0].amount", 0)]
    [TestCase("goals[0].deliveries[0].amount", 1000001)]
    [TestCase("goals[0].deliveries[0].item", "base:item/drone")]
    [TestCase("goals[0].buildings[0].count", 2)]
    [TestCase("goals[0].buildings[0].building", "base:item/iron")]
    [TestCase("goals[1].prerequisites[0]", Next)]
    [TestCase("goals[1].prerequisites[0]", "other:goal/missing")]
    [TestCase("goals[0].description", "<b>")]
    public void InvalidGoalFieldsRejectThePack(string path, object value)
    {
        var manifest = JObject.Parse(Manifest);
        manifest.SelectToken(path, true).Replace(JToken.FromObject(value));
        File.WriteAllText(_file, manifest.ToString());
        var error = Assert.Throws<InvalidDataException>(() => LocalContentLoader.Load(ContentCatalogLoader.ReadResource, _mods));
        StringAssert.Contains("goals", error.Message);
    }

    private void InstallResearch(int amount)
    {
        var manifest = JObject.Parse(Manifest);
        manifest["recipes"] = JArray.Parse(@"[{
            'id':'survey:recipe/rod', 'building':'base:building/crafter', 'craftTime':1,
            'ingredients':[{'item':'base:item/iron','amount':1}],
            'output':{'item':'base:item/iron_stick','amount':3}
        }]");
        manifest["researches"] = JArray.Parse(@"[{
            'id':'survey:research/rods','displayName':'관측봉','description':'관측봉 제작',
            'prerequisites':[], 'ingredients':[{'item':'base:item/iron','amount':1}],
            'cycleDuration':2,'progressPerCycle':1,'requiredProgress':1,'unlocks':['survey:recipe/rod']
        }]");
        manifest["researches"][0]["ingredients"][0]["amount"] = amount;
        File.WriteAllText(_file, manifest.ToString());
    }

    [TestCase(1, 61, false)]
    [TestCase(150, 121, true)]
    public void ResearchUsesRegisteredItemCapacityBeforeBoardPublication(int stack, int amount, bool accepted)
    {
        using var world = new World("Registered stacks");
        var manager = world.EntityManager;
        InstallResearch(amount);
        var table = JObject.Parse(ContentCatalogLoader.ReadResource(ItemConfigInitSystem.DefaultResourcePath));
        table["Items"].Single(row => (string)row["ItemType"] == "Iron")["MaxStack"] = stack;
        var owner = ItemConfigInitSystem.InitializeItemRegistry(manager, table.ToString());
        Assert.AreNotEqual(Entity.Null, owner);
        var catalog = world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
        if (!accepted)
        {
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("ContentCatalogInitializationSystem.*ingredients.*amount"));
        }
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.AreEqual(accepted, catalog.Catalog != null, catalog.FailureReason);
        Assert.AreEqual(accepted, ModGoalBoard.TryGet(manager, out _));
        Assert.AreEqual(!accepted, SimulationFailureUtility.HasFatalError(manager));
        Assert.AreEqual(stack, ItemRegistry.GetMaxStack(manager.GetBuffer<ItemConfigElement>(owner, true), ItemIndex.Iron));
        if (!accepted) return;
        world.GetOrCreateSystemManaged<ItemConfigInitSystem>().Update();
        world.GetOrCreateSystemManaged<FluidConfigInitializationSystem>().Update();
        world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
        world.GetOrCreateSystemManaged<RecipeInitSystem>().Update();
        Assert.AreNotEqual(Entity.Null, ResearchConfigInitializationSystem.Initialize(manager));
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(manager));
    }

    [TestCase(false, 120, 5, "fluidPorts")]
    [TestCase(true, 120, 121, "maxStack")]
    [TestCase(true, 120, 110, null)]
    public void RegisteredPortsAndFluidLimitsApplyBeforeGoals(bool waterOutlet, int capacity, int amount, string error)
    {
        using var world = new World("Registered fluid requirements");
        var manager = world.EntityManager;
        InstallResearch(1);
        var manifest = JObject.Parse(File.ReadAllText(_file));
        manifest["recipes"][0]["fluidOutputs"] = new JArray(new JObject { ["fluid"] = "base:fluid/water", ["amount"] = amount });
        File.WriteAllText(_file, manifest.ToString());
        Assert.AreNotEqual(Entity.Null, ItemConfigInitSystem.InitializeItemRegistry(manager));
        Entity source = FluidConfigLoader.LoadAndPublish(manager);
        var fluids = manager.GetBuffer<FluidDefinitionElement>(source);
        var water = fluids[0];
        water.MaxStack = capacity;
        fluids[0] = water;
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(BuildingConfigLoader.DefaultResourcePath,
            out var configs, out var materials, ItemConfigInitSystem.ReadRegisteredItemIds(manager)));
        int index = configs.FindIndex(c => c.BuildingId == TestBuildingIds.Crafter);
        var machine = configs[index];
        var ports = new BuildingFluidPorts();
        ports.Entries.Add(new BuildingFluidPort(int2.zero, DirectionEnum.Left, FluidInventoryMode.Input, 16000001));
        ports.Entries.Add(new BuildingFluidPort(new int2(0, 1), DirectionEnum.Up, FluidInventoryMode.Input, 16000002));
        ports.Entries.Add(new BuildingFluidPort(new int2(1, 0), DirectionEnum.Right, FluidInventoryMode.Output, 16000002));
        if (waterOutlet)
            ports.Entries.Add(new BuildingFluidPort(int2.zero, DirectionEnum.Down, FluidInventoryMode.Output, 16000001));
        machine.FluidPorts = ports;
        configs[index] = machine;
        Assert.AreNotEqual(Entity.Null, BuildingConfigLoader.PublishConfig(manager, configs, materials));
        var system = world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
        if (error != null)
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("ContentCatalogInitializationSystem.*fluidOutputs.*" + error));
        system.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.AreEqual(error == null, system.Catalog != null, system.FailureReason);
        Assert.AreEqual(error == null, ModGoalBoard.TryGet(manager, out _));
        Assert.AreEqual(error != null, SimulationFailureUtility.HasFatalError(manager));
        if (error != null) return;
        world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
        world.GetOrCreateSystemManaged<RecipeInitSystem>().Update();
        Assert.AreNotEqual(Entity.Null, ResearchConfigInitializationSystem.Initialize(manager));
    }

    [Test]
    public void ExistingGoalBoardDoesNotLeaveCandidateVisualsPublished()
    {
        using var world = new World("Registered goal board");
        var manager = world.EntityManager;
        Entity original = manager.CreateEntity(typeof(ModGoalBoard));
        var system = world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
        LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("ContentCatalogInitializationSystem.*이미 목표 보드"));
        system.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(manager));
        Assert.IsNull(system.Catalog);
        Assert.IsNull(system.Visuals);
        Assert.IsTrue(ModGoalBoard.TryGet(manager, out var board));
        Assert.AreEqual(original, board);
    }

    [Test]
    public void RegisteredGoalBuildingMustHaveAMatchingUnlockBeforePublication()
    {
        using var world = new World("Registered unlock");
        var manager = world.EntityManager;
        Assert.AreNotEqual(Entity.Null, ItemConfigInitSystem.InitializeItemRegistry(manager));
        world.GetOrCreateSystemManaged<FluidConfigInitializationSystem>().Update();
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(BuildingConfigLoader.DefaultResourcePath,
            out var configs, out var materials, ItemConfigInitSystem.ReadRegisteredItemIds(manager)));
        int index = configs.FindIndex(c => c.BuildingId == TestBuildingIds.Storage);
        var storage = configs[index];
        storage.IsUnlocked = false;
        storage.RequiredResearch = 14009999;
        configs[index] = storage;
        var owner = BuildingConfigLoader.PublishConfig(manager, configs, materials);
        Assert.AreNotEqual(Entity.Null, owner);
        var system = world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
        LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("ContentCatalogInitializationSystem.*[Bb]uilding"));
        system.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(manager));
        Assert.IsNull(system.Catalog);
        Assert.IsNull(system.Visuals);
        Assert.IsFalse(ModGoalBoard.TryGet(manager, out _));
        Assert.AreEqual(storage, manager.GetBuffer<BuildingConfigElement>(owner, true)[index]);
    }

    [TestCase("ingredients", 1)]
    [TestCase("ingredients", 2)]
    [TestCase("catalysts", 2)]
    [TestCase("researches", 2)]
    [TestCase("buildings", 2)]
    public void PackMaterialsUseOneStackEvenWhenRegisteredAfterTheCatalog(string field, int amount)
    {
        using var world = new World("Registered item limits");
        var manager = world.EntityManager;
        InstallResearch(field == "researches" ? amount : 1);
        var manifest = JObject.Parse(File.ReadAllText(_file));
        var materials = new JArray(new JObject { ["item"] = "base:item/stone", ["amount"] = amount });
        if (field == "buildings")
        {
            manifest["buildings"] = new JArray(new JObject
            {
                ["id"] = "survey:building/bin", ["displayName"] = "관측소 창고",
                ["template"] = "base:building/storage", ["materials"] = materials
            });
        }
        else if (field != "researches")
        {
            manifest["recipes"][0][field] = materials;
        }
        File.WriteAllText(_file, manifest.ToString());
        Initialize(world);
        var table = JObject.Parse(ContentCatalogLoader.ReadResource(ItemConfigInitSystem.DefaultResourcePath));
        foreach (var row in table["Items"])
            if ((string)row["ItemType"] is "Iron" or "Stone") row["MaxStack"] = 1;
        var original = ItemConfigInitSystem.InitializeItemRegistry(manager, table.ToString());
        Assert.AreNotEqual(Entity.Null, original);
        bool valid = amount == 1;
        if (!valid) LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("survey:.*1~1"));
        world.GetOrCreateSystemManaged<FluidConfigInitializationSystem>().Update();
        world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
        world.GetOrCreateSystemManaged<RecipeInitSystem>().Update();
        world.GetOrCreateSystemManaged<ResearchConfigInitializationSystem>().Update();
        Assert.AreEqual(!valid, SimulationFailureUtility.HasFatalError(manager));
        var rejectedType = field == "buildings" ? typeof(BuildingConfig) :
            field == "researches" ? typeof(ResearchRegistry) : typeof(RecipeRegistry);
        using var registry = manager.CreateEntityQuery(ComponentType.ReadOnly(rejectedType));
        Assert.AreEqual(valid ? 1 : 0, registry.CalculateEntityCount());
        Assert.AreEqual(1, ItemRegistry.GetMaxStack(manager.GetBuffer<ItemConfigElement>(original, true), ItemIndex.Stone));
    }

    [Test]
    public void InvalidRegisteredMaterialsPreserveOriginalAndPreventBoardPublication()
    {
        using var world = new World("Duplicate material");
        var manager = world.EntityManager;
        Assert.AreNotEqual(Entity.Null, ItemConfigInitSystem.InitializeItemRegistry(manager));
        world.GetOrCreateSystemManaged<FluidConfigInitializationSystem>().Update();
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(BuildingConfigLoader.DefaultResourcePath,
            out var configs, out var materials, ItemConfigInitSystem.ReadRegisteredItemIds(manager)));
        Entity owner = BuildingConfigLoader.PublishConfig(manager, configs, materials);
        Assert.AreNotEqual(Entity.Null, owner);
        manager.GetBuffer<BuildingConstructionMaterialElement>(owner).Add(materials[0]);
        var system = world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
        LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("BuildingConfigLoader.*Duplicate construction material"));
        LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("ContentCatalogInitializationSystem.*사전 등록 건물"));
        system.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(manager));
        Assert.IsNull(system.Catalog);
        Assert.IsNull(system.Visuals);
        Assert.IsFalse(ModGoalBoard.TryGet(manager, out _));
        Assert.AreEqual(materials.Count + 1, manager.GetBuffer<BuildingConstructionMaterialElement>(owner, true).Length);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void PoweredGoalUsesRegisteredBuildingSettingsBeforeBoardPublication(bool powered)
    {
        using var world = new World("Registered work requirements");
        var manager = world.EntityManager;
        var manifest = JObject.Parse(Manifest);
        var requirement = manifest["goals"][1]["buildings"][0];
        requirement["building"] = powered ? "base:building/storage" : "base:building/miner";
        requirement["powered"] = true;
        File.WriteAllText(_file, manifest.ToString());
        Assert.AreNotEqual(Entity.Null, ItemConfigInitSystem.InitializeItemRegistry(manager));
        world.GetOrCreateSystemManaged<FluidConfigInitializationSystem>().Update();
        Assert.IsTrue(BuildingConfigLoader.TryLoadConfigFromResources(BuildingConfigLoader.DefaultResourcePath,
            out var configs, out var materials, ItemConfigInitSystem.ReadRegisteredItemIds(manager)));
        int index = configs.FindIndex(c => c.BuildingId == (powered ? TestBuildingIds.Storage : TestBuildingIds.Miner));
        var registered = configs[index];
        registered.DisplayName = "채굴 시험 시설";
        registered.Mining = powered ? new BuildingSpeedConfig(1f) : default;
        registered.Power.Work = powered ? new BuildingWorkPowerConfig { IsPresent = true, MaximumConsumption = 5f } : default;
        registered.ItemStorage = new BuildingItemStorageConfig { IsPresent = true, Slots = 8 };
        configs[index] = registered;
        Entity owner = BuildingConfigLoader.PublishConfig(manager, configs, materials);
        Assert.AreNotEqual(Entity.Null, owner);
        Assert.IsTrue(BuildingConfigLoader.ValidatePublishedConfig(manager, owner));
        var system = world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
        if (powered)
        {
            system.Initialize(ContentCatalogLoader.ReadResource, _mods);
            Assert.IsNotNull(system.Catalog, system.FailureReason);
            Assert.IsTrue(ModGoalBoard.TryGet(manager, out _));
            var condition = system.Goals.Definitions.Single(g => g.Key == Next).Buildings.Single();
            Assert.IsTrue(condition.Powered);
            Assert.AreEqual(registered.DisplayName.ToString(), condition.DisplayName);
            world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
            Assert.IsFalse(SimulationFailureUtility.HasFatalError(manager));
            return;
        }
        LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("ContentCatalogInitializationSystem.*작업 전력"));
        system.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(manager));
        Assert.IsNull(system.Catalog);
        StringAssert.Contains(Next, system.FailureReason);
        Assert.IsFalse(ModGoalBoard.TryGet(manager, out _));
        Assert.AreEqual(registered, manager.GetBuffer<BuildingConfigElement>(owner, true)[index]);
    }

    [Test]
    public void CyclesDuplicatesImpossiblePowerAndEmptyGoalsAreRejected()
    {
        void Reject(Action<JObject> change, string reason)
        {
            var manifest = JObject.Parse(Manifest);
            change((JObject)manifest["goals"][0]);
            File.WriteAllText(_file, manifest.ToString());
            var error = Assert.Throws<InvalidDataException>(() => LocalContentLoader.Load(ContentCatalogLoader.ReadResource, _mods));
            StringAssert.Contains(reason, error.Message);
        }
        Reject(row => row["prerequisites"] = new JArray(Next), "순환");
        Reject(row => row["buildings"][0]["powered"] = true, "작업 전력");
        Reject(row => ((JArray)row["buildings"]).Add(row["buildings"][0].DeepClone()), "중복");
        Reject(row => ((JArray)row["deliveries"]).Add(row["deliveries"][0].DeepClone()), "서로 다른");
        Reject(row =>
        {
            row.Remove("buildings");
            row.Remove("deliveries");
        }, "조건");
    }

    [Test]
    public void ReservationProtectsBeltDroneFuelAndLateArrivalsUntilNextRequest()
    {
        using var world = new World("Goal reservation");
        var goals = Initialize(world);
        var goal = goals.Definitions.First();
        Assert.AreEqual(First, goal.Key);
        var manager = world.EntityManager;
        var main = manager.CreateEntity(typeof(BuildingIdentity), typeof(GeneralItemStorage), typeof(Storage),
            typeof(StorageSlotElement), typeof(DroneStationStorage), typeof(FuelStorageSlots),
            typeof(DroneStationReservedSlotElement), typeof(BuildingItemOutputDecision));
        manager.SetComponentData(main, new BuildingIdentity(TestBuildingIds.MainFacility));
        manager.SetComponentData(main, new Storage(6));
        manager.SetComponentData(main, new DroneStationStorage { DedicatedSlotCount = 1 });
        manager.SetComponentData(main, new FuelStorageSlots { Start = 5, Count = 1 });
        manager.SetComponentData(main, new BuildingItemOutputDecision
        {
            CanOutput = true, SourceSlotIndex = 0, ItemType = ItemIndex.Iron
        });
        manager.GetBuffer<DroneStationReservedSlotElement>(main).Add(new DroneStationReservedSlotElement
        {
            SlotIndex = 1, ItemType = ItemIndex.Iron, Quantity = 1, TransportWorker = main
        });
        var slots = manager.GetBuffer<StorageSlotElement>(main);
        slots.Add(new StorageSlotElement(ItemIndex.Iron, 5));
        slots.Add(new StorageSlotElement(ItemIndex.Iron, 3));
        slots.Add(new StorageSlotElement(ItemIndex.Copper, 7));
        slots.Add(default);
        slots.Add(new StorageSlotElement(ItemIndex.Drone, 1));
        slots.Add(new StorageSlotElement(ItemIndex.Iron, 10));
        var state = manager.CreateEntity(typeof(GameBootstrapState));
        manager.SetComponentData(state, new GameBootstrapState { MainFacility = main });
        Assert.IsTrue(ModGoalBoard.TryGet(manager, out var owner));
        Assert.IsTrue(ModGoalBoard.TrySubmit(manager, owner, goal.Id));
        Assert.IsFalse(ModGoalBoard.TrySubmit(manager, owner, goal.Id));
        world.GetOrCreateSystemManaged<ModGoalCommandSystem>().Update();
        Assert.IsFalse(manager.HasComponent<ModGoalPlan>(owner));
        world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>().Update();
        Assert.IsTrue(manager.HasComponent<ModGoalPlan>(owner));
        world.GetOrCreateSystemManaged<ModGoalDecisionSystem>().Update();
        world.GetOrCreateSystemManaged<ModGoalReservationSystem>().Update();
        Assert.Throws<InvalidDataException>(() => GameModGoalSave.Capture(manager));
        slots = manager.GetBuffer<StorageSlotElement>(main);
        slots[3] = new StorageSlotElement(ItemIndex.Iron, 8);
        world.GetOrCreateSystemManaged<ModGoalApplySystem>().Update();
        Assert.IsTrue(ModGoalBoard.Pending(manager, owner));
        world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>().Update();
        Assert.IsFalse(ModGoalBoard.Pending(manager, owner));
        Assert.AreEqual(4, manager.GetComponentData<ModGoalBoard>(owner).Accepted);
        Assert.AreEqual(4, GameModGoalSave.Capture(manager)[First].Delivered["base:item/iron"]);
        slots = manager.GetBuffer<StorageSlotElement>(main);
        CollectionAssert.AreEqual(new[] { 1, 3, 7, 8, 1, 10 }, Enumerable.Range(0, 6).Select(i => slots[i].Quantity));
        Assert.AreEqual(1, manager.GetBuffer<DroneStationReservedSlotElement>(main).Length);
    }

    [UnityTest]
    public IEnumerator GoalMenuPartialDeliveryRestoresAndMixedGoalRequiresAnEarlierCompletedBuilding()
    {
        using var world = CreateWorld("Goal UI and save");
        var goals = Initialize(world);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        Assert.IsTrue(ModGoalBoard.TryGet(manager, out var owner));
        Assert.IsTrue(ModGoalBoard.TrySubmit(manager, owner, goals.Definitions.Last().Id));
        Tick(world);
        Assert.AreEqual(ModGoalStatusEnum.Locked, manager.GetComponentData<ModGoalBoard>(owner).Status);
        var page = new VisualElement();
        var view = new ModGoalsView(page);
        var previous = World.DefaultGameObjectInjectionWorld;
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            view.Refresh();
            Assert.AreEqual("전초 기지", page.Q<Label>("mod-goal-heading").text);
            Click(page.Q<Button>("mod-goal-submit"));
            Assert.IsFalse(page.Q<Button>("mod-goal-submit").enabledSelf);
            Tick(world);
            view.Refresh();
            StringAssert.Contains("30 / 32", page.Q<Label>("mod-goal-requirements").text);
            StringAssert.Contains("30개", page.Q<Label>("mod-goal-feedback").text);
        }
        finally
        {
            World.DefaultGameObjectInjectionWorld = previous;
        }
        var slot = new GameSaveSlot(_root, 3);
        var captured = GameWorldCapture.Capture(manager);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(captured).GetAwaiter().GetResult());
        var saved = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(18, saved.SchemaVersion);
        Assert.AreEqual(30, saved.Snapshot.Goals[First].Delivered["base:item/iron"]);
        var path = Path.Combine(_root, "Saves", "slot-03.sav");
        byte[] original = File.ReadAllBytes(path);
        Assert.AreEqual(2, BitConverter.ToUInt16(original, sizeof(uint)));
        Assert.AreEqual(GameSaveStatusEnum.Incompatible,
            slot.WriteAsync(new GameWorldSnapshot()).GetAwaiter().GetResult());
        yield return VerifyRestoredWorld(world, saved.Snapshot, _mods, restored =>
        {
            var current = restored.EntityManager;
            Assert.IsTrue(ModGoalBoard.TryGet(current, out var board));
            Click(page.Q<Button>("mod-goal-submit"));
            Assert.IsFalse(ModGoalBoard.Pending(current, board));
            Assert.AreEqual(30, GameModGoalSave.Capture(current)[First].Delivered["base:item/iron"]);
            var main = ReadSingleton<GameBootstrapState>(current).MainFacility;
            Put(current, main, ItemIndex.Iron, 5);
            SubmitAndTick(restored, goals.Definitions.First().Id, ModGoalStatusEnum.Completed);
            Assert.AreEqual(3, CountCargoTypeInStorage(current, main, ItemIndex.Iron));
            SubmitAndTick(restored, goals.Definitions.First().Id, ModGoalStatusEnum.AlreadyComplete);
            Assert.AreEqual(3, CountCargoTypeInStorage(current, main, ItemIndex.Iron));
            int next = goals.Definitions.Last().Id;
            SpawnBuilding(current, TestBuildingIds.Storage, new int2(5, 1), DirectionEnum.Up);
            SubmitAndTick(restored, next, ModGoalStatusEnum.Delivered);
            int copper = CountCargoTypeInStorage(current, main, ItemIndex.Copper);
            Assert.AreEqual(28, copper);
            Assert.IsFalse(GameModGoalSave.Capture(current)[Next].Completed);
            SubmitAndTick(restored, next, ModGoalStatusEnum.Completed);
            Assert.AreEqual(copper, CountCargoTypeInStorage(current, main, ItemIndex.Copper));
            var complete = GameWorldCapture.Capture(current);
            Assert.IsTrue(complete.Goals[Next].Completed);
            complete.Goals[First].Completed = false;
            Assert.Throws<InvalidDataException>(() => GameModGoalSave.Restore(current, complete.Goals));
            complete.Goals[First].Completed = true;
            complete.Goals[Next].Delivered["base:item/copper"] = 3;
            Assert.Throws<InvalidDataException>(() => GameModGoalSave.Restore(current, complete.Goals));
            Assert.AreEqual(2, GameModGoalSave.Capture(current)[Next].Delivered["base:item/copper"]);
        });
        view.Clear();
        CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator SurveyRestoresExternalCargoAndBiomeThenRejectsDisabledGoalPack()
    {
        foreach (string id in new[] { "foundry", "volcanic" })
        {
            string folder = Directory.CreateDirectory(Path.Combine(_mods, id)).FullName;
            foreach (string path in Directory.GetFiles(Path.Combine("Examples", "Mods", id)))
            {
                File.Copy(path, Path.Combine(folder, Path.GetFileName(path)));
            }
        }
        var manifest = JObject.Parse(Manifest);
        manifest["dependencies"] = JArray.Parse(@"[{'id':'foundry','version':'1.0.0'}]");
        manifest["goals"] = JArray.Parse(@"[{'id':'survey:goal/stock','displayName':'아연 조사',
            'description':'아연 광석 표본 두 개를 보냅니다.','deliveries':[{'item':'foundry:item/zinc_ore','amount':2}]}]");
        File.WriteAllText(_file, manifest.ToString());

        using var world = CreateWorld("Survey with zinc and volcanic biome");
        var goal = Initialize(world).Definitions.Single();
        var zinc = goal.Deliveries.Single().Item;
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        Put(manager, ReadSingleton<GameBootstrapState>(manager).MainFacility, zinc, 1);
        SubmitAndTick(world, goal.Id, ModGoalStatusEnum.Delivered);
        var slot = new GameSaveSlot(_root, 2);
        var captured = GameWorldCapture.Capture(manager);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(captured).GetAwaiter().GetResult());
        var saved = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, saved.Status);
        Assert.AreEqual(18, saved.SchemaVersion);
        Assert.IsTrue(saved.Packs.HasWorldKeys && saved.Packs.HasGoals);
        Assert.AreEqual(1, saved.Snapshot.Goals[First].Delivered["foundry:item/zinc_ore"]);
        string file = Path.Combine(_root, "Saves", "slot-02.sav");
        byte[] before = File.ReadAllBytes(file);
        var summary = slot.ReadSummaryAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.HeaderOnly, summary.Status);
        Assert.AreEqual(18, summary.SchemaVersion);
        Assert.IsNull(ContentPackSet.Incompatibility(saved.Packs, summary.Packs));

        // 대기 중인 완공 레시피가 있어도 팩과 목표 섹션, 목록의 팩 요약은 같은 내용으로 읽혀야 한다.
        captured.CompletionRecipes.Add(new SavedCompletionRecipe { BuildingId = captured.World.MainFacilityId, RecipeId = 13000001 });
        var pendingSlot = new GameSaveSlot(_root, 1);
        Assert.AreEqual(GameSaveStatusEnum.Success, pendingSlot.WriteAsync(captured).GetAwaiter().GetResult());
        var pending = pendingSlot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(19, pending.SchemaVersion);
        Assert.AreEqual(1, pending.Snapshot.Goals[First].Delivered["foundry:item/zinc_ore"]);
        Assert.AreEqual(13000001, pending.Snapshot.CompletionRecipes.Single().RecipeId);
        var pendingSummary = pendingSlot.ReadSummaryAsync().GetAwaiter().GetResult();
        Assert.AreEqual(19, pendingSummary.SchemaVersion);
        Assert.IsNull(ContentPackSet.Incompatibility(saved.Packs, pendingSummary.Packs));

        // 목표, 완공 대기, 출고 순번이 함께 있는 파일의 본문과 목록을 대조한다.
        SpawnBuilding(manager, TestBuildingIds.Crafter, new int2(50, 50), DirectionEnum.Up);
        Tick(world);
        var combined = GameWorldCapture.Capture(manager);
        combined.CompletionRecipes.AddRange(captured.CompletionRecipes);
        combined.Buildings.Single(b => b.Production?.Crafting != null).Production.Crafting.NextOutputSlot = 1;
        var cursorSlot = new GameSaveSlot(_root, 3);
        Assert.AreEqual(GameSaveStatusEnum.Success, cursorSlot.WriteAsync(combined).GetAwaiter().GetResult());
        var cursorRead = cursorSlot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(20, cursorRead.SchemaVersion);
        Assert.AreEqual(1, cursorRead.Snapshot.Goals[First].Delivered["foundry:item/zinc_ore"]);
        Assert.AreEqual(13000001, cursorRead.Snapshot.CompletionRecipes.Single().RecipeId);
        Assert.AreEqual(1, cursorRead.Snapshot.Buildings.Single(b => b.Production?.Crafting != null).Production.Crafting.NextOutputSlot);
        var cursorSummary = cursorSlot.ReadSummaryAsync().GetAwaiter().GetResult();
        Assert.AreEqual(20, cursorSummary.SchemaVersion);
        Assert.IsNull(ContentPackSet.Incompatibility(saved.Packs, cursorSummary.Packs));

        yield return VerifyRestoredWorld(world, saved.Snapshot, _mods, restored =>
        {
            var current = restored.EntityManager;
            Put(current, ReadSingleton<GameBootstrapState>(current).MainFacility, zinc, 1);
            SubmitAndTick(restored, goal.Id, ModGoalStatusEnum.Completed);
            Assert.AreEqual(2, GameModGoalSave.Capture(current)[First].Delivered["foundry:item/zinc_ore"]);
        });

        var selection = ModSelection.Discover(_mods);
        selection.SetEnabled(selection.Sources.Single(s => s.Label == "survey"), false);
        selection.Save();
        StringAssert.Contains("survey", ModSelection.CheckInstalled(_mods, saved.Packs));
        using var candidate = new World("Disabled goal candidate");
        candidate.EntityManager.CreateEntity(typeof(GameSessionStartPending));
        var catalog = candidate.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
        catalog.InitializeSelected(ContentCatalogLoader.ReadResource, () => ModSelection.Discover(_mods).Enabled);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        Assert.IsFalse(catalog.Packs.HasGoals);
        var error = Assert.Throws<InvalidDataException>(() => GameWorldRestore.Apply(candidate, saved.Snapshot));
        StringAssert.Contains("survey", error.Message);
        Assert.AreEqual(GameSaveStatusEnum.Incompatible,
            slot.WriteAsync(new GameWorldSnapshot { Packs = catalog.Packs }).GetAwaiter().GetResult());
        CollectionAssert.AreEqual(before, File.ReadAllBytes(file));
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator PoweredGoalNeedsCurrentWorkAllocationAndIgnoresAnIdleConnection()
    {
        var pack = JObject.Parse(File.ReadAllText("Examples/Mods/automation/manifest.json"));
        pack["goals"] = JArray.Parse(@"[{'id':'automation:goal/live','displayName':'가동','description':'수집기에 작업 전력 공급',
            'buildings':[{'building':'automation:building/collector','count':1,'powered':true}]}]");
        File.WriteAllText(_file, pack.ToString());
        using var world = CreateWorld("Powered goal");
        var goals = Initialize(world);
        int id = goals.Definitions.Single().Id;
        int collectorId = goals.Definitions.Single().Buildings.Single().BuildingId;
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var cell = new int2(5, 1);
        SpawnBuilding(manager, TestBuildingIds.PowerPole, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, collectorId, cell, DirectionEnum.Up);
        Tick(world);
        Tick(world);
        var collector = At<BuildingIdentity>(manager, cell);
        SubmitAndTick(world, id, ModGoalStatusEnum.Waiting);
        Assert.AreEqual(0, manager.GetComponentData<PowerSupplyResult>(collector).AllocatedEnergy);
        var item = CreateLooseItem(world, cell + new int2(1, 0), ItemIndex.Iron);
        SubmitAndTick(world, id, ModGoalStatusEnum.Completed);
        Assert.IsFalse(manager.Exists(item));
        Assert.Greater(manager.GetComponentData<PowerSupplyResult>(collector).AllocatedEnergy, 0);
        AssertWorldIsValid(world);
    }

    private static void Click(Button button)
    {
        Assert.IsTrue(button.enabledSelf);
        typeof(Clickable).GetMethod("SimulateSingleClick", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Invoke(button.clickable, new object[] { null, 0 });
    }

    private static void SubmitAndTick(World world, int id, ModGoalStatusEnum expected)
    {
        var manager = world.EntityManager;
        Assert.IsTrue(ModGoalBoard.TryGet(manager, out var owner));
        Assert.IsTrue(ModGoalBoard.TrySubmit(manager, owner, id));
        Tick(world);
        Assert.AreEqual(expected, manager.GetComponentData<ModGoalBoard>(owner).Status);
        AssertWorldIsValid(world);
    }

    private static void Put(EntityManager manager, Entity main, ItemIndex type, int quantity)
    {
        var slots = manager.GetBuffer<StorageSlotElement>(main);
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i].Quantity != 0) continue;
            slots[i] = new StorageSlotElement(type, quantity);
            return;
        }
        Assert.Fail("주 시설에 빈 슬롯이 없습니다.");
    }
}
