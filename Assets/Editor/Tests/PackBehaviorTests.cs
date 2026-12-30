using System;
using System.Collections;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class PackBehaviorTests
{
    private string _root;
    private string _mods;
    private string _file;
    private const string Collector = "automation:building/collector";
    private const string Press = "automation:building/press";

    [SetUp]
    public void Install()
    {
        _root = PlanetMiner.Tests.BakedV2WorldTestUtility.NewProfilePath();
        _mods = Path.Combine(_root, "Mods");
        var directory = Directory.CreateDirectory(Path.Combine(_mods, "factory"));
        _file = Path.Combine(directory.FullName, "manifest.json");
        File.Copy("Examples/Mods/automation/manifest.json", _file);
    }

    [TearDown]
    public void Clean() => Directory.Delete(_root, true);

    private void Change(Action<JObject> edit)
    {
        var data = JObject.Parse(File.ReadAllText(_file));
        edit(data);
        File.WriteAllText(_file, data.ToString());
    }

    private ContentPackSet Initialize(World world)
    {
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        return catalog.Packs;
    }

    [TestCase("actions[0].radius", 0)]
    [TestCase("actions[0].radius", 17)]
    [TestCase("actions[0].order", "random")]
    [TestCase("actions[0].type", "scanBelt")]
    [TestCase("actions[1].mode", "other")]
    [TestCase("actions[1].items[1]", "base:item/iron")]
    [TestCase("actions[1].items[1]", "base:item/missing")]
    [TestCase("actions[2].limit", 0)]
    [TestCase("actions[2].type", "produce")]
    [TestCase("when[0].ratio", 1.01)]
    [TestCase("when[1].type", "outputBelow")]
    [TestCase("when[1].amount", -1)]
    public void InvalidBehaviorRejectsTheEntirePack(string field, object value)
    {
        Change(data => data.SelectToken("buildings[0].behavior." + field, true).Replace(JToken.FromObject(value)));
        var error = Assert.Throws<InvalidDataException>(() => LocalContentLoader.Load(ContentCatalogLoader.ReadResource, _mods));
        StringAssert.Contains("manifest.json", error.Message);
        StringAssert.Contains(Collector, error.Message);
    }

    [UnityTest]
    public IEnumerator CollectorHonorsRangeFiltersOrderAndPerTickLimit()
    {
        using var world = CreateWorld("Ground collection");
        var packs = Initialize(world);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var cell = new int2(5, 1);
        SpawnBuilding(manager, 11000005, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, packs.Resolve(Collector, ContentKindEnum.Building), cell, DirectionEnum.Up);
        Tick(world);
        Tick(world);
        var collector = At<BuildingIdentity>(manager, cell);
        Assert.IsTrue(manager.HasComponent<BuildingBehavior>(collector));
        var near = CreateLooseItem(world, cell + new int2(1, 0), ItemIndex.Iron);
        var middle = CreateLooseItem(world, cell + new int2(0, 2), ItemIndex.Copper);
        var far = CreateLooseItem(world, cell + new int2(3, 0), ItemIndex.Iron);
        var stone = CreateLooseItem(world, cell + new int2(0, 1), ItemIndex.Stone);
        var outside = CreateLooseItem(world, cell + new int2(4, 1), ItemIndex.Iron);
        Tick(world);
        Assert.IsFalse(manager.Exists(near));
        Assert.IsFalse(manager.Exists(middle));
        Assert.IsTrue(manager.Exists(far));
        Assert.AreEqual(1, CountCargoTypeInStorage(manager, collector, ItemIndex.Iron));
        Assert.AreEqual(1, CountCargoTypeInStorage(manager, collector, ItemIndex.Copper));
        manager.SetComponentData(collector, new StorageFilter(StorageFilterMode.Whitelist));
        Tick(world);
        Assert.IsTrue(manager.Exists(far));
        manager.SetComponentData(collector, new StorageFilter(StorageFilterMode.AllowAll));
        Tick(world);
        Assert.IsFalse(manager.Exists(far));
        Assert.IsTrue(manager.Exists(stone));
        Assert.IsTrue(manager.Exists(outside));
        Assert.AreEqual(2, CountCargoTypeInStorage(manager, collector, ItemIndex.Iron));
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator EqualGridRatioStartsCollectorsWithDifferentRoundedAllocations() => CheckGridThreshold(false);

    [UnityTest]
    public IEnumerator CrafterStartsAtGridThresholdAndAdvancesOnlyByAllocatedEnergy() => CheckGridThreshold(true);

    private IEnumerator CheckGridThreshold(bool usePress)
    {
        const string secondKey = "automation:building/large_collector";
        const string generatorKey = "automation:building/power";
        Change(pack =>
        {
            var rows = (JArray)pack["buildings"];
            var first = (JObject)rows[0];
            first["features"]["workPower"]["maximumConsumption"] = 1;
            first["behavior"]["when"][0]["ratio"] = 0.75;
            first["behavior"]["actions"][0]["radius"] = 1;
            rows[1]["features"] = JObject.Parse("{crafting:{speed:1},workPower:{maximumConsumption:1}}");
            var second = (JObject)first.DeepClone();
            second["id"] = secondKey;
            second["features"]["workPower"]["maximumConsumption"] = 3;
            rows.Add(second);
            var generator = (JObject)first.DeepClone();
            generator["id"] = generatorKey;
            generator.Remove("behavior");
            generator["features"] = JObject.Parse("{powerGeneration:{maximumGeneration:3}}");
            rows.Add(generator);
        });
        using var world = CreateWorld("Shared supply threshold");
        var packs = Initialize(world);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var pole = new int2(12, 10);
        var left = pole - new int2(2, 0);
        var right = pole + new int2(2, 0);
        SpawnBuilding(manager, TestBuildingIds.PowerPole, pole, DirectionEnum.Up);
        SpawnBuilding(manager, packs.Resolve(generatorKey, ContentKindEnum.Building), pole + new int2(0, 2), DirectionEnum.Up);
        if (usePress)
        {
            UnlockAndPlacePress(world, packs, left);
        }
        else
        {
            SpawnBuilding(manager, packs.Resolve(Collector, ContentKindEnum.Building), left, DirectionEnum.Up);
        }
        SpawnBuilding(manager, packs.Resolve(secondKey, ContentKindEnum.Building), right, DirectionEnum.Up);
        Tick(world);
        Tick(world);
        var a = At<BuildingIdentity>(manager, left);
        var b = At<BuildingIdentity>(manager, right);
        if (usePress)
        {
            var stored = manager.GetBuffer<StorageSlotElement>(a);
            stored[0] = new StorageSlotElement(ItemIndex.Copper, 3);
        }
        else
        {
            CreateLooseItem(world, left + new int2(0, 1), ItemIndex.Iron);
        }
        CreateLooseItem(world, right + new int2(0, 1), ItemIndex.Iron);
        Tick(world, 0.05f);
        var supply = manager.GetComponentData<PowerSupplyResult>(a);
        Assert.AreEqual(0.75f, supply.SupplyRatio);
        Assert.AreEqual(0.75f, manager.GetComponentData<PowerSupplyResult>(b).SupplyRatio);
        float workRatio = supply.AllocatedEnergy / manager.GetComponentData<PowerDemand>(a).RequestedEnergy;
        Assert.Less(workRatio, 0.75f);
        Assert.AreEqual(1, CountCargoTypeInStorage(manager, b, ItemIndex.Iron));
        if (usePress)
        {
            var state = manager.GetComponentData<CrafterState>(a);
            Assert.IsTrue(state.IsCraftingActive);
            Assert.AreEqual(2, CountCargoTypeInStorage(manager, a, ItemIndex.Copper));
            Assert.AreEqual(0.05f * workRatio, (float)state.Progress);
        }
        else
        {
            Assert.AreEqual(1, CountCargoTypeInStorage(manager, a, ItemIndex.Iron));
        }
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator LastStackSpaceHonorsNearestFirst() => CheckLastStackSpace("nearest", 3, 1);

    [UnityTest]
    public IEnumerator LastStackSpaceHonorsFarthestFirst() => CheckLastStackSpace("farthest", 1, 3);

    private IEnumerator CheckLastStackSpace(string order, int firstDistance, int preferredDistance)
    {
        Change(pack =>
        {
            var building = pack["buildings"][0];
            building["features"]["itemStorage"]["slots"] = 1;
            building["behavior"]["actions"][0]["order"] = order;
        });
        using var world = CreateWorld("Collection priority " + order);
        var packs = Initialize(world);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var cell = new int2(5, 1);
        SpawnBuilding(manager, 11000005, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, packs.Resolve(Collector, ContentKindEnum.Building), cell, DirectionEnum.Up);
        Tick(world);
        Tick(world);
        var collector = At<BuildingIdentity>(manager, cell);
        using var registry = manager.CreateEntityQuery(typeof(ItemRegistry));
        int maximum = ItemRegistry.GetMaxStack(manager.GetBuffer<ItemConfigElement>(registry.GetSingletonEntity(), true), ItemIndex.Copper);
        var slots = manager.GetBuffer<StorageSlotElement>(collector);
        Assert.AreEqual(1, slots.Length);
        slots[0] = new StorageSlotElement(ItemIndex.Copper, maximum - 1);
        var other = CreateLooseItem(world, cell + new int2(firstDistance, 0), ItemIndex.Copper);
        var preferred = CreateLooseItem(world, cell + new int2(preferredDistance, 0), ItemIndex.Copper);
        Tick(world);
        Assert.AreEqual(maximum, CountCargoTypeInStorage(manager, collector, ItemIndex.Copper));
        Assert.IsFalse(manager.Exists(preferred), order);
        Assert.IsTrue(manager.Exists(other));
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator DirectBeltDeliveryKeepsTheOnlySlotAheadOfGroundCollection()
    {
        Change(pack => pack["buildings"][0]["features"]["itemStorage"]["slots"] = 1);
        using var world = CreateWorld("Collector and direct delivery");
        var packs = Initialize(world);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var cell = new int2(5, 1);
        var beltCell = cell - new int2(1, 0);
        SpawnBuilding(manager, 11000005, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, packs.Resolve(Collector, ContentKindEnum.Building), cell, DirectionEnum.Up);
        SpawnBuilding(manager, 11000001, beltCell, DirectionEnum.Right);
        Tick(world);
        Tick(world);
        var collector = At<BuildingIdentity>(manager, cell);
        SpawnBeltItem(manager, beltCell, 1f, DirectionEnum.Right);
        var incoming = At<ItemIdentity>(manager, beltCell);
        var ground = CreateLooseItem(world, cell + new int2(2, 0), ItemIndex.Copper);
        Tick(world);
        Assert.AreEqual(1, manager.GetBuffer<GroundCollectionCandidate>(collector, true).Length);
        Assert.IsFalse(manager.Exists(incoming));
        Assert.IsTrue(manager.Exists(ground));
        Assert.AreEqual(1, CountCargoTypeInStorage(manager, collector, ItemIndex.Iron));
        Assert.AreEqual(0, CountCargoTypeInStorage(manager, collector, ItemIndex.Copper));
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator RejectedGroundItemsAreAvailableToAnotherCollectorOnlyNextTick()
    {
        // 두 수집기 모두 모든 실물을 시도할 수 있고 구리 한 스택에 전부 들어간다.
        const int itemCount = 70;
        Change(pack =>
        {
            var collector = pack["buildings"][0];
            collector["features"]["itemStorage"]["slots"] = 1;
            collector["behavior"]["actions"][0]["radius"] = 12;
            collector["behavior"]["actions"][2]["limit"] = itemCount;
        });
        using var world = CreateWorld("Overlapping collectors");
        var packs = Initialize(world);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        int id = packs.Resolve(Collector, ContentKindEnum.Building);
        var first = new int2(5, 1);
        var second = new int2(7, 1);
        var belt = new int2(4, 1);
        SpawnBuilding(manager, 11000005, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, id, first, DirectionEnum.Up);
        SpawnBuilding(manager, id, second, DirectionEnum.Up);
        SpawnBuilding(manager, 11000001, belt, DirectionEnum.Right);
        Tick(world);
        Tick(world);
        var left = At<BuildingIdentity>(manager, first);
        var right = At<BuildingIdentity>(manager, second);
        SpawnBeltItem(manager, belt, 1f, DirectionEnum.Right);
        var items = new Entity[itemCount];
        for (int i = 0; i < items.Length; i++)
        {
            items[i] = CreateLooseItem(world, new int2(5 + i % 10, 2 + i / 10), ItemIndex.Copper);
        }

        // 양쪽 수집기의 후보는 같지만 왼쪽의 유일한 슬롯은 벨트에서 온 철이 예약한다.
        Tick(world);
        Assert.AreEqual(items.Length, manager.GetBuffer<GroundCollectionCandidate>(left, true).Length);
        Assert.AreEqual(items.Length, manager.GetBuffer<GroundCollectionCandidate>(right, true).Length);
        Assert.AreEqual(1, CountCargoTypeInStorage(manager, left, ItemIndex.Iron));
        Assert.AreEqual(0, CountCargoTypeInStorage(manager, right, ItemIndex.Copper));
        foreach (var item in items) Assert.IsTrue(manager.Exists(item));
        Tick(world);
        Assert.AreEqual(items.Length, CountCargoTypeInStorage(manager, right, ItemIndex.Copper));
        foreach (var item in items) Assert.IsFalse(manager.Exists(item));
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator TwoCollectorsProtectBeltAndDroneTargetsAndCannotDuplicateStock()
    {
        using var world = CreateWorld("Ground claims");
        var packs = Initialize(world);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        int id = packs.Resolve(Collector, ContentKindEnum.Building);
        var first = new int2(5, 1);
        var second = new int2(7, 1);
        var beltCell = new int2(6, 3);
        SpawnBuilding(manager, 11000005, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, id, first, DirectionEnum.Up);
        SpawnBuilding(manager, id, second, DirectionEnum.Up);
        SpawnBuilding(manager, 11000001, beltCell, DirectionEnum.Up);
        Tick(world);
        Tick(world);
        var left = At<BuildingIdentity>(manager, first);
        var right = At<BuildingIdentity>(manager, second);
        var shared = CreateLooseItem(world, new int2(6, 1), ItemIndex.Iron);
        var protectedItem = CreateLooseItem(world, new int2(6, 0), ItemIndex.Iron);
        var onBelt = CreateLooseItem(world, beltCell, ItemIndex.Copper);
        DroneTaskRequestUtility.SubmitCreate(manager, DroneLogisticsTaskKindEnum.WorldItemRecovery, protectedItem, ItemIndex.Iron);
        Tick(world);
        Assert.IsFalse(manager.Exists(shared));
        Assert.IsTrue(manager.Exists(protectedItem));
        Assert.IsTrue(manager.Exists(onBelt));
        Assert.AreEqual(1, CountCargoTypeInStorage(manager, left, ItemIndex.Iron));
        Assert.AreEqual(0, CountCargoTypeInStorage(manager, right, ItemIndex.Iron));
        using var tasks = manager.CreateEntityQuery(typeof(DroneLogisticsTask));
        using var roots = tasks.ToComponentDataArray<DroneLogisticsTask>(Unity.Collections.Allocator.Temp);
        Assert.IsTrue(roots.Any(t => t.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery && t.Target == protectedItem));
        Tick(world);
        Assert.IsTrue(manager.Exists(protectedItem));
        Assert.IsTrue(manager.Exists(onBelt));
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator CollectorCannotClaimDisabledBeltsOrAssignedDroneSources()
    {
        Change(data =>
        {
            var actions = data["buildings"][0]["behavior"]["actions"];
            actions[0]["order"] = "farthest";
            actions[1]["mode"] = "exclude";
            actions[1]["items"] = new JArray("base:item/stone");
            actions[2]["limit"] = 1;
        });
        using var world = CreateWorld("Reserved ground stock");
        var packs = Initialize(world);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var cell = new int2(5, 1);
        var beltCell = new int2(5, 5);
        SpawnBuilding(manager, 11000005, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, packs.Resolve(Collector, ContentKindEnum.Building), cell, DirectionEnum.Up);
        SpawnBuilding(manager, 11000001, beltCell, DirectionEnum.Up);
        Tick(world);
        Tick(world);
        manager.AddComponent<Disabled>(At<BeltComponent>(manager, beltCell));
        var beltItem = CreateLooseItem(world, beltCell, ItemIndex.Iron);
        var near = CreateLooseItem(world, cell + new int2(1, 0), ItemIndex.Copper);
        var far = CreateLooseItem(world, cell + new int2(3, 0), ItemIndex.Iron);
        var claimed = CreateLooseItem(world, cell + new int2(4, 0), ItemIndex.Copper);
        var excluded = CreateLooseItem(world, cell + new int2(0, -4), ItemIndex.Stone);
        // 배정만 남아 있는 경계는 탐색 단계에서 검사하고 불완전한 표본은 실제 드론 틱 전에 제거한다.
        Entity assignment = manager.CreateEntity(typeof(DroneTaskAssignment));
        manager.SetComponentData(assignment, new DroneTaskAssignment { NextAction = DroneActionKindEnum.RecoverWorldItem, Source = claimed });
        world.GetExistingSystem<GroundCollectionPreparationSystem>().Update(world.Unmanaged);
        manager.CompleteAllTrackedJobs();
        var collector = At<BuildingIdentity>(manager, cell);
        var candidates = manager.GetBuffer<GroundCollectionCandidate>(collector, true);
        Assert.AreEqual(2, candidates.Length);
        foreach (var candidate in candidates) Assert.IsTrue(candidate.Item == near || candidate.Item == far);
        manager.DestroyEntity(assignment);
        DroneTaskRequestUtility.SubmitCreate(manager, DroneLogisticsTaskKindEnum.WorldItemRecovery, claimed, ItemIndex.Copper);
        Tick(world);
        Assert.IsTrue(manager.Exists(near));
        Assert.IsFalse(manager.Exists(far));
        Assert.IsTrue(manager.Exists(excluded));
        Assert.IsTrue(manager.Exists(beltItem));
        Assert.IsTrue(manager.Exists(claimed));
        Assert.AreEqual(1, CountCargoTypeInStorage(manager, collector, ItemIndex.Iron));
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator NoPowerOrStockThresholdPreventsCollectionAndSaveRecreatesTheRule()
    {
        using var world = CreateWorld("Collector restart");
        var packs = Initialize(world);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var cell = new int2(5, 1);
        SpawnBuilding(manager, packs.Resolve(Collector, ContentKindEnum.Building), cell, DirectionEnum.Up);
        Tick(world);
        var collector = At<BuildingIdentity>(manager, cell);
        var item = CreateLooseItem(world, new int2(6, 1), ItemIndex.Iron);
        Tick(world);
        Assert.IsTrue(manager.Exists(item));
        SpawnBuilding(manager, 11000005, new int2(4, 0), DirectionEnum.Up);
        var initialSlots = manager.GetBuffer<StorageSlotElement>(collector);
        initialSlots[0] = new StorageSlotElement(ItemIndex.Iron, 10);
        Tick(world);
        Tick(world);
        Assert.IsTrue(manager.Exists(item));
        var slot = new GameSaveSlot(_root);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(GameWorldCapture.Capture(manager)).GetAwaiter().GetResult());
        var saved = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, saved.Status);
        Assert.AreEqual(16, saved.SchemaVersion);
        yield return VerifyRestoredWorld(world, saved.Snapshot, _mods, restored =>
        {
            var current = restored.EntityManager;
            var storage = At<BuildingIdentity>(current, cell);
            Tick(restored);
            Assert.AreEqual(10, CountCargoTypeInStorage(current, storage, ItemIndex.Iron));
            var slots = current.GetBuffer<StorageSlotElement>(storage);
            slots[0] = new StorageSlotElement(ItemIndex.Iron, 9);
            Tick(restored);
            Assert.AreEqual(10, CountCargoTypeInStorage(current, storage, ItemIndex.Iron));
        });
    }

    private static void AssertBehaviorPanel(World world, Entity building, int productCount)
    {
        World previous = World.DefaultGameObjectInjectionWorld;
        var owner = new UnityEngine.GameObject("Auto production panel");
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            var selection = owner.AddComponent<WorldSelectionController>();
            var panel = owner.AddComponent<BuildingInfoController>();
            if (typeof(BuildingInfoController).GetField("_selection", hidden).GetValue(panel) == null)
                typeof(BuildingInfoController).GetMethod("OnEnable", hidden).Invoke(panel, null);
            Assert.IsTrue(selection.SelectEntity(world, building));
            panel.Refresh();
            string text = panel.Sections.Single(section => section.Name == "behavior").Text;
            StringAssert.Contains("구리 3개 이상", text);
            StringAssert.Contains("구리 막대 4개 미만", text);
            StringAssert.Contains("75", text);
            if (productCount == 4)
            {
                StringAssert.Contains("현재 4개 / 미충족", text);
                Assert.AreEqual("재료 또는 착수 조건 대기", panel.CraftingStatus);
            }
            else
            {
                StringAssert.Contains("현재 0개 / 충족", text);
            }
            typeof(BuildingInfoController).GetMethod("OnDisable", hidden).Invoke(panel, null);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(owner);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    [UnityTest]
    public IEnumerator CompletionRecipe_UsesPermanentPackKeyAndResumesAfterRestore()
    {
        using var source = CreateWorld("Pack recipe before first command");
        var packs = Initialize(source);
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        UnlockAndPlacePress(source, packs, new int2(12, 12));
        var cell = new int2(50, 50);
        var manager = source.EntityManager;
        SpawnBuilding(manager, packs.Resolve(Press, ContentKindEnum.Building), cell, DirectionEnum.Up);
        Tick(source);
        int recipe = packs.Resolve("automation:recipe/rod", ContentKindEnum.Recipe);
        var target = At<CrafterState>(manager, cell);
        manager.SetComponentData(manager.CreateEntity(typeof(ChangeCrafterRecipeRequest)),
            new ChangeCrafterRecipeRequest(target, recipe, CrafterRecipeRequestSourceEnum.Construction));
        var slot = new GameSaveSlot(_root);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(GameWorldCapture.Capture(manager)).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        Assert.AreEqual(19, read.SchemaVersion);
        Assert.AreEqual(read.Packs.Resolve("automation:recipe/rod", ContentKindEnum.Recipe),
            read.Snapshot.CompletionRecipes.Single().RecipeId);
        yield return VerifyRestoredWorld(source, read.Snapshot, _mods, restored =>
        {
            var em = restored.EntityManager;
            var press = At<CrafterState>(em, cell);
            Assert.AreEqual(0, em.GetComponentData<CrafterState>(press).SelectedRecipeId);
            Tick(restored);
            Assert.AreEqual(recipe, em.GetComponentData<CrafterState>(press).SelectedRecipeId);
            Assert.IsTrue(em.HasComponent<CrafterRecipeInputHold>(press));
        });
    }

    private static Entity UnlockAndPlacePress(World world, ContentPackSet packs, int2 machineCell)
    {
        var manager = world.EntityManager;
        var labCell = new int2(5, 1);
        SpawnBuilding(manager, 11000005, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, 11000010, labCell, DirectionEnum.Up);
        Tick(world);
        Tick(world);
        var lab = At<BuildingIdentity>(manager, labCell);
        var labSlots = manager.GetBuffer<BuildingInputSlotElement>(lab);
        int slot = 0;
        while (slot < labSlots.Length && labSlots[slot].ItemType != ItemIndex.Iron) slot++;
        InventoryTestUtility.Add(manager, lab, ItemIndex.Iron, slot);
        int research = packs.Resolve("automation:research/control", ContentKindEnum.Research);
        ResearchSelectionRequestUtility.Submit(manager, research);
        TickUntil(world, () =>
        {
            using var registry = manager.CreateEntityQuery(typeof(ResearchProgressElement));
            foreach (var progress in registry.GetSingletonBuffer<ResearchProgressElement>(true))
                if (progress.ResearchId == research) return progress.IsCompleted;
            return false;
        });
        SpawnBuilding(manager, packs.Resolve(Press, ContentKindEnum.Building), machineCell, DirectionEnum.Up);
        Tick(world);
        var press = At<CrafterState>(manager, machineCell);
        manager.SetComponentData(manager.CreateEntity(typeof(ChangeCrafterRecipeRequest)),
            new ChangeCrafterRecipeRequest(press, packs.Resolve("automation:recipe/rod", ContentKindEnum.Recipe)));
        Tick(world);
        return press;
    }

    [UnityTest]
    public IEnumerator ProductionChecksStockAndPowerBeforeStartingAndFinishesThePaidBatch()
    {
        // 주 시설의 발전량 40으로는 가동 조건(75%)에 부족하다. 별도 발전소를 연결한 뒤에만 시작한다.
        Change(data => data["buildings"][1]["features"] = JObject.Parse(
            "{crafting:{speed:1},workPower:{maximumConsumption:80}}"));
        using var world = CreateWorld("Conditional production");
        var packs = Initialize(world);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var press = UnlockAndPlacePress(world, packs, new int2(5, -3));
        var stored = manager.GetBuffer<StorageSlotElement>(press);
        stored[0] = new StorageSlotElement(ItemIndex.Copper, 2);
        Tick(world);
        Assert.AreEqual(0f, manager.GetComponentData<PowerDemand>(press).RequestedEnergy);
        stored = manager.GetBuffer<StorageSlotElement>(press);
        stored[0] = new StorageSlotElement(ItemIndex.Copper, 3);
        Tick(world);
        Assert.Less(manager.GetComponentData<PowerSupplyResult>(press).SupplyRatio, 0.75f);
        Assert.AreEqual(3, CountCargoTypeInStorage(manager, press, ItemIndex.Copper));
        AssertBehaviorPanel(world, press, 0);
        SpawnBuilding(manager, 11000008, new int2(7, 0), DirectionEnum.Up);
        Tick(world);
        var generator = At<BuildingIdentity>(manager, new int2(7, 0));
        var fuel = manager.GetBuffer<StorageSlotElement>(generator);
        fuel[0] = new StorageSlotElement(ItemIndex.Coal, 3);
        TickUntil(world, () => manager.GetComponentData<CrafterState>(press).IsCraftingActive);
        Assert.AreEqual(2, CountCargoTypeInStorage(manager, press, ItemIndex.Copper));
        manager.AddComponent<Disabled>(generator);
        TickUntil(world, () => manager.GetBuffer<ProductSlotElement>(press).Length > 0);
        Assert.AreEqual(2, manager.GetBuffer<ProductSlotElement>(press)[0].Quantity);
        manager.RemoveComponent<Disabled>(generator);
        stored = manager.GetBuffer<StorageSlotElement>(press);
        stored[0] = new StorageSlotElement(ItemIndex.Copper, 6);
        TickUntil(world, () => manager.GetBuffer<ProductSlotElement>(press)[0].Quantity == 4);
        Tick(world);
        Assert.AreEqual(5, CountCargoTypeInStorage(manager, press, ItemIndex.Copper));
        Assert.IsFalse(manager.GetComponentData<CrafterState>(press).IsCraftingActive);
        AssertBehaviorPanel(world, press, 4);
        AssertWorldIsValid(world);
    }
}
