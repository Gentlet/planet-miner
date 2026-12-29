using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using UnityEditor;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using System.Reflection;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public class PackBuildingTests
{
    private string _root;
    private string _mods;
    private string _folder;
    private string _manifest;
    private const string Building = "foundry:building/press";
    private const string Ore = "foundry:item/zinc_ore";
    private const string Product = "foundry:item/brass_rod";

    [SetUp]
    public void Install()
    {
        _root = PlanetMiner.Tests.BakedV2WorldTestUtility.NewProfilePath();
        _mods = Path.Combine(_root, "Mods");
        _folder = Directory.CreateDirectory(Path.Combine(_mods, "foundry")).FullName;
        _manifest = Path.Combine(_folder, "manifest.json");
        foreach (string file in Directory.GetFiles("Examples/Mods/foundry"))
        {
            File.Copy(file, Path.Combine(_folder, Path.GetFileName(file)));
        }
    }

    [TearDown]
    public void Uninstall() => Directory.Delete(_root, true);

    private WorldContent Load() => LocalContentLoader.Load(ContentCatalogLoader.ReadResource, _mods);

    [TestCase("workPower", null)]
    [TestCase("mining", "{speed: 1}")]
    [TestCase("droneCharging", "{}")]
    [TestCase("itemStorage", "{slots: 1, filterEditable: true}")]
    public void IncompatibleFeaturesReportTheOriginalRowAndField(string field, string replacement)
    {
        var json = JObject.Parse(File.ReadAllText(_manifest));
        var features = (JObject)json["buildings"][0]["features"];
        if (replacement == null)
        {
            Assert.IsTrue(features.Remove(field));
        }
        else
        {
            features.Add(field, JObject.Parse(replacement));
        }
        File.WriteAllText(_manifest, json.ToString());
        var example = Directory.CreateDirectory(Path.Combine(_mods, "ironworks"));
        File.Copy("Examples/Mods/ironworks/manifest.json", Path.Combine(example.FullName, "manifest.json"));
        string message = Assert.Throws<InvalidDataException>(() => Load()).Message;
        StringAssert.Contains(_manifest, message);
        StringAssert.DoesNotContain(example.FullName, message);
        StringAssert.Contains(Building, message);
        string parent = replacement == null ? "부모 " : "";
        StringAssert.IsMatch(@"\$\.buildings\[0\]\.features\." + field + @" \(" + parent + @"\d+행 \d+열\)", message);
    }

    [TestCase("buildings[0].texture", "../press.png", "texture")]
    [TestCase("buildings[0].texture", "C:/outside.png", "texture")]
    [TestCase("buildings[0].template", "base:building/main_facility", "template")]
    [TestCase("buildings[0].features.crafting.speed", "fast", "speed")]
    [TestCase("buildings[0].footprint[0]", 0, "footprint")]
    [TestCase("buildings[0].materials[0].amount", 0, "amount")]
    [TestCase("buildings[0].requiredResearch", "foundry:research/absent", "requiredResearch")]
    [TestCase("items[0].deposit.maxPatchRadius", 6, "deposit")]
    [TestCase("items[0].template", "base:item/copper", "deposit")]
    [TestCase("items[0].maxStack", 0, "maxStack")]
    [TestCase("recipes[0].building", "base:building/coal_generator", "building")]
    public void RejectsInvalidDefinitions(string path, object value, string reason)
    {
        var json = JObject.Parse(File.ReadAllText(_manifest));
        json.SelectToken(path).Replace(JToken.FromObject(value));
        File.WriteAllText(_manifest, json.ToString());
        var error = Assert.Throws<InvalidDataException>(() => Load());
        StringAssert.Contains(_manifest, error.Message);
        StringAssert.Contains(reason, error.Message);
    }

    [TestCase("beltRouting", "mode", "{mode:'Splitt'}", "Split", "Merge")]
    [TestCase("fluidStorage", "kind", "{kind:'Tankk',capacity:24}", "Pipe", "Tank")]
    public void InvalidFeatureOptionPointsAtTheLeafAndListsChoices(string feature, string field, string value,
        string first, string second)
    {
        var json = JObject.Parse(File.ReadAllText(_manifest));
        json["buildings"][0]["features"] = new JObject { [feature] = JObject.Parse(value) };
        File.WriteAllText(_manifest, json.ToString());
        var error = Assert.Throws<InvalidDataException>(() => Load()).Message;
        StringAssert.Contains(_manifest, error);
        StringAssert.Contains("$.buildings[0].features." + feature + "." + field, error);
        StringAssert.Contains(first, error);
        StringAssert.Contains(second, error);
    }

    [TestCase("Split")]
    [TestCase("Merge")]
    public void RoutingRequiresOneCellAndExclusiveAccessToItems(string mode)
    {
        var json = JObject.Parse(File.ReadAllText(_manifest));
        var routing = new JObject { ["beltRouting"] = new JObject { ["mode"] = mode } };
        json["buildings"][0]["features"] = routing;
        File.WriteAllText(_manifest, json.ToString());
        StringAssert.Contains("beltRouting", Assert.Throws<InvalidDataException>(() => Load()).Message);
        json["buildings"][0]["footprint"] = new JArray(1, 1);
        routing["itemStorage"] = new JObject { ["slots"] = 3, ["filterEditable"] = true };
        File.WriteAllText(_manifest, json.ToString());
        StringAssert.Contains("beltRouting", Assert.Throws<InvalidDataException>(() => Load()).Message);
    }

    [Test]
    public void ChecksImageHeaderAndContentAndIgnoresUnrelatedFiles()
    {
        var loaded = Load();
        string press = Path.Combine(_folder, "press.png");
        string other = Path.Combine(_folder, "zinc.png");
        File.WriteAllText(Path.Combine(_folder, "notes.txt"), "example");
        Assert.IsNull(ContentPackSet.Incompatibility(loaded.Packs, Load().Packs));
        File.Copy(other, press, true);
        StringAssert.Contains("내용", ContentPackSet.Incompatibility(loaded.Packs, Load().Packs));
        byte[] bytes = File.ReadAllBytes(press);
        bytes[16] = 1;
        File.WriteAllBytes(press, bytes);
        StringAssert.Contains("해상도", Assert.Throws<InvalidDataException>(() => Load()).Message);
        File.WriteAllBytes(press, new byte[64]);
        StringAssert.Contains("PNG", Assert.Throws<InvalidDataException>(() => Load()).Message);
    }

    [Test]
    public void DepositSeedAndBuildingKeysDoNotFollowPackItemOrder()
    {
        var original = Load();
        var before = original.Items.Single(i => i.Deposit.HasValue);
        var json = JObject.Parse(File.ReadAllText(_manifest));
        var extra = new JObject
        {
            ["id"] = "foundry:item/amber", ["displayName"] = "호박", ["template"] = "base:item/iron", ["maxStack"] = 10
        };
        ((JArray)json["items"]).Add(extra);
        File.WriteAllText(_manifest, json.ToString());
        var after = Load().Items.Single(i => i.Deposit.HasValue);
        Assert.AreNotEqual(before.Config.ItemType, after.Config.ItemType);
        Assert.AreEqual(before.Deposit.Value.PackSeed, after.Deposit.Value.PackSeed);
        Assert.AreNotEqual(0u, after.Deposit.Value.PackSeed);
    }

    [UnityTest]
    public IEnumerator ResearchBuildProduceAndRestoreCustomRenderer()
    {
        using var source = CreateWorld("Foundry");
        var catalog = source.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(source);
        var manager = source.EntityManager;
        var packs = catalog.Packs;
        int press = packs.Resolve(Building, ContentKindEnum.Building);
        int study = packs.Resolve("foundry:research/brass", ContentKindEnum.Research);
        int recipe = packs.Resolve("foundry:recipe/brass_rod", ContentKindEnum.Recipe);
        ItemIndex ore = packs.ResolveItem(packs.Resolve(Ore, ContentKindEnum.Item));
        ItemIndex product = packs.ResolveItem(packs.Resolve(Product, ContentKindEnum.Item));
        StartSimulation(source);
        Assert.IsFalse(Unlocked(manager, press));
        using (var query = manager.CreateEntityQuery(typeof(ResourceNode)))
        {
            using var resources = query.ToEntityArray(Allocator.Temp);
            Assert.IsTrue(resources.Any(r => manager.GetComponentData<ResourceNode>(r).ResourceType == ore));
        }

        var labCell = new int2(5, 1);
        var pressCell = new int2(5, -3);
        SpawnBuilding(manager, 11000005, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, 11000010, labCell, DirectionEnum.Up);
        Tick(source);
        Tick(source);
        Entity lab = At<BuildingIdentity>(manager, labCell);
        Supply(manager, lab, ItemIndex.Iron);
        ResearchSelectionRequestUtility.Submit(manager, study);
        TickUntil(source, () => Unlocked(manager, press));
        var proposal = new PlacementRequestCandidateElement(press, new int2(2), pressCell, DirectionEnum.Up);
        var preview = new System.Collections.Generic.List<BuildingToolPreviewItem>();
        if (!BuildingToolWorld.Preview(manager, new[] { proposal }, preview))
        {
            Assert.AreEqual(PlacementValidationCode.ReservedForFluidIntake, preview.Single().Validation.Code);
            // 초기 구역의 수원과 겹치면 같은 전력망 안에서 실제 배치 가능한 칸을 선택한다.
            for (int y = -4; y <= 2; y++)
            {
                proposal.OriginPosition = new int2(7, y);
                if (BuildingToolWorld.Preview(manager, new[] { proposal }, preview))
                {
                    break;
                }
            }
        }
        Assert.AreEqual(PlacementValidationCode.Success, preview.Single().Validation.Code);
        pressCell = proposal.OriginPosition;
        Entity request = BuildingPlacementRequestUtility.Submit(manager, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), new[] { proposal });
        manager.AddComponent<WorldUiRequestOwner>(request);
        Tick(source);
        Assert.AreEqual(PlacementValidationCode.Success, manager.GetComponentData<WorldUiBuildingCommandResult>(request).Rejection);
        manager.DestroyEntity(request);
        Entity site = At<ConstructionSite>(manager, pressCell);
        var materials = manager.GetBuffer<ConstructionMaterialRequirementElement>(site);
        Assert.AreEqual(1, materials.Length);
        var cost = materials[0];
        Assert.AreEqual(ItemIndex.Iron, cost.ItemType);
        Assert.AreEqual(3, cost.RequiredQuantity);
        cost.DeliveredQuantity = cost.RequiredQuantity;
        materials[0] = cost;
        Tick(source);
        Entity machine = At<BuildingIdentity>(manager, pressCell);
        Assert.AreEqual(press, manager.GetComponentData<BuildingIdentity>(machine).BuildingId);
        var image = Texture(manager, machine);
        Assert.AreEqual("press.png", image.name);
        var command = manager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        manager.SetComponentData(command, new ChangeCrafterRecipeRequest(machine, recipe));
        Tick(source);
        Supply(manager, machine, ore);
        Supply(manager, machine, ItemIndex.Copper);
        TickUntil(source, () => HasOutput(manager, machine, product));
        Entity loose = CreateLooseItem(source, new int2(9, 3), product);
        Assert.AreEqual("brass.png", Texture(manager, loose).name);
        AssertWorldIsValid(source);

        var snapshot = GameWorldCapture.Capture(manager);
        using var stream = new MemoryStream();
        GameWorldBinarySnapshot.Write(stream, snapshot, DateTimeOffset.UtcNow);
        StringAssert.Contains(Building, Encoding.UTF8.GetString(stream.ToArray()));
        var slot = new GameSaveSlot(_root);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var saved = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, saved.Status);
        var scene = new Unity.Entities.Hash128(AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
        using var candidate = new GameLoadWorldPreparation(scene, _mods);
        double deadline = Time.realtimeSinceStartupAsDouble + 45;
        while (!candidate.IsReady)
        {
            candidate.AdvanceInitialization();
            Assert.IsFalse(candidate.HasFailed, candidate.ContentError);
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
            yield return null;
        }
        var loop = PlayerLoop.GetCurrentPlayerLoop();
        var previous = World.DefaultGameObjectInjectionWorld;
        World restored = null;
        Texture2D restoredTexture = null;
        var hud = new GameObject("Local mod HUD");
        hud.SetActive(false);
        BuildingToolbarView toolbar = null;
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var refresh = typeof(PeriodicWorldView).GetMethod("LateUpdate", hidden);
        try
        {
            World.DefaultGameObjectInjectionWorld = source;
            hud.AddComponent<Camera>().orthographic = true;
            hud.AddComponent<CameraMovementController>();
            var input = hud.AddComponent<WorldInputController>();
            typeof(WorldInputController).GetField("_inputActions", hidden).SetValue(input,
                AssetDatabase.LoadAssetAtPath<UnityEngine.InputSystem.InputActionAsset>("Assets/InputSystem_Actions.inputactions"));
            var tools = hud.AddComponent<WorldConstructionController>();
            toolbar = hud.AddComponent<BuildingToolbarView>();
            typeof(BuildingToolbarView).GetField("_panelSettings", hidden).SetValue(toolbar,
                AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/UI Toolkit/V2HudPanelSettings.asset"));
            hud.SetActive(true);
            if (!input.IsReady)
            {
                typeof(WorldInputController).GetMethod("OnEnable", hidden).Invoke(input, null);
            }
            if (tools.Catalog.Count == 0)
            {
                typeof(WorldConstructionController).GetMethod("OnEnable", hidden).Invoke(tools, null);
            }
            if (hud.GetComponentInChildren<UIDocument>() == null)
            {
                typeof(BuildingToolbarView).GetMethod("OnEnable", hidden).Invoke(toolbar, null);
            }
            VisualElement root = hud.GetComponentInChildren<UIDocument>().rootVisualElement;
            refresh.Invoke(toolbar, null);
            Assert.AreSame(image, root.Q<Button>("building-" + press).Q<Image>("building-icon").image);
            restored = candidate.RestoreAndActivate(saved.Snapshot, source);
            // 같은 프레임에서 입력 이벤트와 0.2초 주기 없이도 이전 World의 이미지가 남지 않아야 한다.
            refresh.Invoke(toolbar, null);
            Tick(restored);
            var current = restored.EntityManager;
            Entity newMachine = At<BuildingIdentity>(current, pressCell);
            Assert.AreEqual(press, current.GetComponentData<BuildingIdentity>(newMachine).BuildingId);
            Assert.IsTrue(HasOutput(current, newMachine, product));
            restoredTexture = new BuildingToolbarContent().GetTexture(press);
            Assert.AreSame(restoredTexture, Texture(current, newMachine));
            Assert.AreSame(restoredTexture, root.Q<Button>("building-" + press).Q<Image>("building-icon").image);
            Assert.AreNotSame(image, restoredTexture);
            Assert.AreEqual("황동 막대", BuildingInfoItemCatalog.GetName(product));
            Assert.AreEqual("brass.png", new BuildingInfoItemCatalog().GetTexture(product).name);
            AssertWorldIsValid(restored);
        }
        finally
        {
            PlayerLoop.SetPlayerLoop(loop);
            if (toolbar != null && hud.GetComponentInChildren<UIDocument>() != null)
            {
                typeof(BuildingToolbarView).GetMethod("OnDisable", hidden).Invoke(toolbar, null);
            }
            foreach (var component in new MonoBehaviour[] { hud.GetComponent<WorldConstructionController>(), hud.GetComponent<WorldInputController>() })
            {
                if (component != null)
                {
                    component.GetType().GetMethod("OnDisable", hidden).Invoke(component, null);
                }
            }
            UnityEngine.Object.DestroyImmediate(hud);
            World.DefaultGameObjectInjectionWorld = previous;
            restored?.Dispose();
        }
        Assert.IsTrue(restoredTexture == null);
        Assert.IsFalse(image == null);
    }

    [Test]
    public void FailedPrefabRegistrationReleasesGraphicsBeforeHiddenCardsRefresh()
    {
        using var world = new World("Rejected prefab");
        var catalog = world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        int id = catalog.Packs.Resolve(Building, ContentKindEnum.Building);
        var previous = World.DefaultGameObjectInjectionWorld;
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            var toolbar = new BuildingToolbarContent();
            var texture = toolbar.GetTexture(id);
            Assert.IsTrue(texture != null);
            catalog.RejectVisuals("press.png / unsupported renderer");
            Assert.IsTrue(texture == null);
            Assert.IsNull(toolbar.GetTexture(id));
            StringAssert.Contains("press.png", catalog.FailureReason);
        }
        finally
        {
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    [Test]
    public void PreRegisteredSettingsAfterCatalogCannotSilentlyRemoveDeposits()
    {
        using var world = new World("Late registration");
        var catalog = world.GetOrCreateSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsTrue(catalog.HasDeposits, catalog.FailureReason);
        var original = world.EntityManager.CreateEntity(typeof(ResourceGenerationSettings));
        LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("Pre-registered generation would replace pack deposits"));
        world.GetOrCreateSystem<WorldGenerationConfigLoadSystem>().Update(world.Unmanaged);
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(world.EntityManager));
        Assert.IsTrue(world.EntityManager.Exists(original));
    }

    [UnityTest]
    public IEnumerator DroneBuildsFiltersAndRefundsNewMaterialExactlyOnce()
    {
        var json = JObject.Parse(File.ReadAllText(_manifest));
        ((JArray)json["buildings"]).Add(new JObject
        {
            ["id"] = "foundry:building/bin", ["template"] = "base:building/storage", ["displayName"] = "아연 창고",
            ["materials"] = new JArray(new JObject { ["item"] = Ore, ["amount"] = 2 })
        });
        File.WriteAllText(_manifest, json.ToString());
        using var world = CreateWorld("Pack building delivery");
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        EntityManager manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        int bin = catalog.Packs.Resolve("foundry:building/bin", ContentKindEnum.Building);
        var type = catalog.Packs.ResolveItem(catalog.Packs.Resolve(Ore, ContentKindEnum.Item));
        var slots = manager.GetBuffer<StorageSlotElement>(main);
        int free = 0;
        while (free < slots.Length && slots[free].Quantity != 0) free++;
        Assert.Less(free, slots.Length);
        InventoryTestUtility.Add(manager, main, type, free, 2);
        CreateWorker(world, new float3(1.5f, 1.5f, 0));
        var preview = new System.Collections.Generic.List<BuildingToolPreviewItem>();
        var candidate = new PlacementRequestCandidateElement(bin, new int2(1), new int2(6, 0));
        while (!BuildingToolWorld.Preview(manager, new[] { candidate }, preview))
        {
            Assert.AreEqual(PlacementValidationCode.ReservedForFluidIntake, preview.Single().Validation.Code);
            Assert.Less(candidate.OriginPosition.x, 14);
            candidate.OriginPosition.x++;
        }
        BuildingPlacementRequestUtility.Submit(manager, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), new[] { candidate });
        Tick(world);
        var site = At<ConstructionSite>(manager, candidate.OriginPosition);
        Assert.AreEqual(type, manager.GetBuffer<ConstructionMaterialRequirementElement>(site)[0].ItemType);
        TickUntil(world, () => !manager.Exists(site));
        Entity building = At<BuildingIdentity>(manager, candidate.OriginPosition);
        Assert.AreEqual(bin, manager.GetComponentData<BuildingIdentity>(building).BuildingId);
        Assert.AreEqual(0, CountCargoTypeInStorage(manager, main, type));
        var filter = new StorageFilter(StorageFilterMode.Whitelist);
        filter.Mask.Set(type.Value, true);
        var command = manager.CreateEntity(typeof(ChangeStorageFilterRequest));
        manager.SetComponentData(command, new ChangeStorageFilterRequest { Target = building, Filter = filter, Sequence = 1 });
        Tick(world);
        Assert.IsTrue(manager.GetComponentData<StorageFilter>(building).IsItemAllowed(type));
        Assert.IsFalse(manager.GetComponentData<StorageFilter>(building).IsItemAllowed(ItemIndex.Iron));
        BuildingToolWorld.RequestBuildingRemoval(manager, candidate.OriginPosition, candidate.OriginPosition);
        TickUntil(world, () => !manager.Exists(building));
        TickUntil(world, () => CountCargoTypeInStorage(manager, main, type) == 2);
        Tick(world);
        Assert.AreEqual(2, CountCargoTypeInStorage(manager, main, type));
        AssertWorldIsValid(world);
    }

    private static Texture Texture(EntityManager manager, Entity entity)
    {
        var info = manager.GetComponentData<MaterialMeshInfo>(entity);
        return manager.GetSharedComponent<RenderMeshArray>(entity).GetMaterial(info).GetTexture("_BaseMap");
    }

    private static bool HasOutput(EntityManager manager, Entity machine, ItemIndex product)
    {
        foreach (var row in manager.GetBuffer<ProductSlotElement>(machine, true))
        {
            if (row.ItemType == product && row.Quantity == 3)
            {
                return true;
            }
        }
        return false;
    }

    private static bool Unlocked(EntityManager manager, int id)
    {
        using var query = manager.CreateEntityQuery(typeof(BuildingConfig));
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(manager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity(), true),
            id, out var definition));
        return definition.IsUnlocked;
    }

    private static void Supply(EntityManager manager, Entity target, ItemIndex type)
    {
        var slots = manager.GetBuffer<BuildingInputSlotElement>(target, true);
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i].ItemType == type)
            {
                InventoryTestUtility.Add(manager, target, type, i);
                return;
            }
        }
        Assert.Fail("Missing input for " + type);
    }
}
