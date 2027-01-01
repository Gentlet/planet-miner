using System;
using System.Collections;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class BuildingCompositionTests
{
    private const string Mods = "Examples/BuildingComposition/Mods";
    private static readonly int2 Press = new int2(5, -3);
    private static readonly int2 Input = Press - new int2(1, 0);
    private static readonly int2 Output = Press + new int2(2, 0);
    private static readonly int2 Former = Output + new int2(1, 0);
    private string _profile;
    private ItemIndex _plate;
    private ItemIndex _slag;
    private ItemIndex _bracket;

    [SetUp]
    public void CreateProfile() => _profile = NewProfilePath();

    [TearDown]
    public void RemoveProfile()
    {
        if (Directory.Exists(_profile)) Directory.Delete(_profile, true);
    }

    private static BuildingConfigElement Definition(EntityManager manager, int id)
    {
        using var query = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(query.GetSingletonBuffer<BuildingConfigElement>(true),
            id, out var result));
        return result;
    }

    private static void Study(World world, Entity lab, int research, int building)
    {
        var manager = world.EntityManager;
        var slots = manager.GetBuffer<BuildingInputSlotElement>(lab, true);
        int index = 0;
        while (index < slots.Length && slots[index].ItemType != ItemIndex.Iron) index++;
        Assert.Less(index, slots.Length);
        InventoryTestUtility.Add(manager, lab, ItemIndex.Iron, index);
        ResearchSelectionRequestUtility.Submit(manager, research);
        TickUntil(world, () => Definition(manager, building).IsUnlocked);
    }

    private static void SelectRecipe(World world, int2 cell, int recipe)
    {
        var manager = world.EntityManager;
        var machine = At<CrafterState>(manager, cell);
        manager.SetComponentData(manager.CreateEntity(typeof(ChangeCrafterRecipeRequest)),
            new ChangeCrafterRecipeRequest(machine, recipe));
        Tick(world);
    }

    private IEnumerator Prepare(World world, bool connectFormer = false, string mods = Mods)
    {
        var content = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        content.Initialize(ContentCatalogLoader.ReadResource, mods);
        Assert.NotNull(content.Packs, content.FailureReason);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var packs = content.Packs;
        ItemIndex Item(string name) => packs.ResolveItem(packs.Resolve("ironmill:item/" + name, ContentKindEnum.Item));
        _plate = Item("plate");
        _slag = Item("slag");
        _bracket = Item("bracket");
        int press = packs.Resolve("ironmill:building/press", ContentKindEnum.Building);
        int former = packs.Resolve("ironmill:building/former", ContentKindEnum.Building);
        Assert.AreNotEqual(press, former);
        Assert.IsFalse(Definition(manager, press).IsUnlocked);
        var labCell = new int2(5, 1);
        SpawnBuilding(manager, 11000005, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, 11000010, labCell, DirectionEnum.Up);
        Tick(world);
        Tick(world);
        var lab = At<BuildingIdentity>(manager, labCell);
        Study(world, lab, packs.Resolve("ironmill:research/rolling", ContentKindEnum.Research), press);
        Assert.IsFalse(Definition(manager, former).IsUnlocked);
        if (connectFormer)
        {
            Study(world, lab, packs.Resolve("ironmill:research/forming", ContentKindEnum.Research), former);
            SpawnBuilding(manager, former, Former, DirectionEnum.Up);
            SpawnBuilding(manager, TestBuildingIds.Belt, Output, DirectionEnum.Right);
        }
        SpawnBuilding(manager, press, Press, DirectionEnum.Up);
        SpawnBuilding(manager, TestBuildingIds.Belt, Input, DirectionEnum.Right);
        Tick(world);
        SelectRecipe(world, Press, packs.Resolve("ironmill:recipe/plate", ContentKindEnum.Recipe));
        Assert.AreEqual(1f, manager.GetComponentData<CrafterState>(At<CrafterState>(manager, Press)).Speed);
        if (connectFormer)
        {
            SelectRecipe(world, Former, packs.Resolve("ironmill:recipe/bracket", ContentKindEnum.Recipe));
            var machine = At<CrafterState>(manager, Former);
            Assert.AreEqual(2f, manager.GetComponentData<CrafterState>(machine).Speed);
            Assert.IsFalse(manager.HasComponent<BuildingItemOutputDecision>(machine));
            Assert.IsFalse(manager.HasComponent<DroneOutputDisabled>(machine));
        }
    }

    private static void Feed(World world, ItemIndex type, int expected)
    {
        var manager = world.EntityManager;
        var press = At<CrafterState>(manager, Press);
        SpawnBeltItem(manager, Input, 1f, DirectionEnum.Right, type);
        TickUntil(world, () => InventoryTestUtility.Count(manager, press, type) == expected);
        Assert.IsFalse(manager.GetComponentData<CrafterState>(press).IsCraftingActive);
    }

    private static void StartBatch(World world)
    {
        Feed(world, ItemIndex.Iron_Ore, 1);
        Feed(world, ItemIndex.Iron_Ore, 2);
        Feed(world, ItemIndex.Coal, 1);
        var manager = world.EntityManager;
        var press = At<CrafterState>(manager, Press);
        Assert.AreEqual(2, InventoryTestUtility.Count(manager, press, ItemIndex.Iron_Ore));
        Tick(world);
        var state = manager.GetComponentData<CrafterState>(press);
        Assert.IsTrue(state.IsCraftingActive);
        Assert.That(state.Progress, Is.GreaterThan(0d).And.LessThan(1d));
        Assert.AreEqual(0, InventoryTestUtility.Count(manager, press));
    }

    private GameWorldSnapshot Save(World world, int schema = 16, int slotNumber = 1)
    {
        AssertWorldIsValid(world);
        var slot = new GameSaveSlot(_profile, slotNumber);
        var snapshot = GameWorldCapture.Capture(world.EntityManager);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var saved = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, saved.Status);
        Assert.AreEqual(schema, saved.SchemaVersion);
        return saved.Snapshot;
    }

    private static int Product(EntityManager manager, Entity machine, ItemIndex item)
    {
        int total = 0;
        foreach (var slot in manager.GetBuffer<ProductSlotElement>(machine, true))
            if (slot.ItemType == item) total += slot.Quantity;
        return total;
    }

    private static int OnBelt(EntityManager manager, ItemIndex item)
    {
        using var query = manager.CreateEntityQuery(typeof(ItemIdentity), typeof(BeltMovementState));
        using var items = query.ToComponentDataArray<ItemIdentity>(Allocator.Temp);
        int count = 0;
        foreach (var row in items)
            if (row.Type == item) count++;
        return count;
    }

    [UnityTest]
    public IEnumerator BatchWith121SolidOutputsRestoresAndExportsTheLastSlot()
    {
        string mods = Path.Combine(_profile, "Mods");
        string folder = Directory.CreateDirectory(Path.Combine(mods, "ironmill")).FullName;
        var pack = JObject.Parse(File.ReadAllText(Path.Combine(Mods, "ironmill", "manifest.json")));
        var items = (JArray)pack["items"];
        var byproducts = (JArray)pack["recipes"][0]["byproducts"];
        for (int slot = 2; slot <= 120; slot++)
        {
            string key = $"ironmill:item/extra{slot}";
            items.Add(JObject.FromObject(new { id = key, displayName = $"추가 품목 {slot}", template = "base:item/stone", maxStack = 50 }));
            byproducts.Add(JObject.FromObject(new { item = key, amount = 1 }));
        }
        File.WriteAllText(Path.Combine(folder, "manifest.json"), pack.ToString());

        using var world = CreateWorld("Large output batch");
        yield return Prepare(world, mods: mods);
        StartBatch(world);
        var manager = world.EntityManager;
        var press = At<CrafterState>(manager, Press);
        var packs = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Packs;
        var last = packs.ResolveItem(packs.Resolve("ironmill:item/extra120", ContentKindEnum.Item));
        TickUntil(world, () => Product(manager, press, last) == 1);
        Assert.AreEqual(121, manager.GetBuffer<ProductSlotElement>(press).Length);
        var cursor = manager.GetComponentData<ProductOutputCursor>(press);
        Assert.AreEqual(121, cursor.SlotCount);
        cursor.NextSlot = 120;
        manager.SetComponentData(press, cursor);

        yield return VerifyRestoredWorld(world, Save(world, 20), mods, restored =>
        {
            var current = restored.EntityManager;
            var producer = At<CrafterState>(current, Press);
            Assert.AreEqual(121, current.GetBuffer<ProductSlotElement>(producer).Length);
            Assert.AreEqual(120, current.GetComponentData<ProductOutputCursor>(producer).NextSlot);
            SpawnBuilding(current, TestBuildingIds.Belt, Output, DirectionEnum.Right);
            TickUntil(restored, () => OnBelt(current, last) == 1);
            Assert.AreEqual(0, Product(current, producer, last));
            Assert.AreEqual(0, current.GetComponentData<ProductOutputCursor>(producer).NextSlot);
        });
    }

    [UnityTest]
    public IEnumerator PrepaidAndBlockedBatchSurvivesRestoreAndUsesFreedSpaceNextTick()
    {
        using var world = CreateWorld("Blocked press");
        yield return Prepare(world);
        StartBatch(world);
        var manager = world.EntityManager;
        var press = At<CrafterState>(manager, Press);
        double progress = manager.GetComponentData<CrafterState>(press).Progress;
        yield return VerifyRestoredWorld(world, Save(world), Mods, restored =>
        {
            var current = restored.EntityManager;
            var producer = At<CrafterState>(current, Press);
            Assert.AreEqual(progress, current.GetComponentData<CrafterState>(producer).Progress);
            Tick(restored);
            Assert.Greater(current.GetComponentData<CrafterState>(producer).Progress, progress);
            Assert.AreEqual(0, InventoryTestUtility.Count(current, producer));
            TickUntil(restored, () => Product(current, producer, _plate) == 1);
            Tick(restored);
            Assert.AreEqual(1, Product(current, producer, _plate));
            Assert.AreEqual(1, Product(current, producer, _slag));
        });

        // 이미 선소비한 작업이 완료될 때 부산물 칸만 가득 찬 상태를 만든다.
        manager.GetBuffer<ProductSlotElement>(press).Add(new ProductSlotElement(1, _slag, 50));
        TickUntil(world, () => manager.GetComponentData<CrafterState>(press).Status == CrafterStatusEnum.WaitingForOutput);
        yield return VerifyRestoredWorld(world, Save(world, slotNumber: 2), Mods, restored =>
        {
            var current = restored.EntityManager;
            var producer = At<CrafterState>(current, Press);
            Tick(restored);
            var blocked = current.GetComponentData<CrafterState>(producer);
            Assert.AreEqual(1d, blocked.Progress);
            Assert.IsTrue(blocked.IsCraftingActive);
            Assert.AreEqual(CrafterStatusEnum.WaitingForOutput, blocked.Status);
            Assert.AreEqual(0, current.GetComponentData<PowerDemand>(producer).RequestedEnergy);
            Assert.AreEqual(50, Product(current, producer, _slag));
            SpawnBuilding(current, TestBuildingIds.Belt, Output, DirectionEnum.Right);
            TickUntil(restored, () => OnBelt(current, _slag) == 1);
            Assert.AreEqual(49, Product(current, producer, _slag));
            Assert.AreEqual(0, Product(current, producer, _plate));
            Tick(restored);
            Assert.IsFalse(current.GetComponentData<CrafterState>(producer).IsCraftingActive);
            Assert.AreEqual(1, Product(current, producer, _plate) + OnBelt(current, _plate));
            Assert.AreEqual(51, Product(current, producer, _slag) + OnBelt(current, _slag));
        });
    }

    private static int InTransit(EntityManager manager, ItemIndex type)
    {
        using var query = manager.CreateEntityQuery(typeof(DroneCargoState));
        using var drones = query.ToComponentDataArray<DroneCargoState>(Allocator.Temp);
        int total = 0;
        foreach (var cargo in drones)
            if (cargo.ItemType == type) total += cargo.Quantity;
        return total;
    }

    [UnityTest]
    public IEnumerator LastByproductResumesOnBeltThenDroneExportsAndDemolitionRecoversTheRest()
    {
        using var world = CreateWorld("Press and former");
        yield return Prepare(world, true);
        StartBatch(world);
        var manager = world.EntityManager;
        var press = At<CrafterState>(manager, Press);
        TickUntil(world, () => OnBelt(manager, _plate) == 1);
        var remaining = manager.GetBuffer<ProductSlotElement>(press);
        Assert.AreEqual(1, remaining.Length);
        Assert.AreEqual(1, remaining[0].SlotIndex);
        Assert.AreEqual(_slag, remaining[0].ItemType);
        Assert.AreEqual(1, remaining[0].Quantity);
        yield return VerifyRestoredWorld(world, Save(world, 20), Mods, restored =>
        {
            var current = restored.EntityManager;
            var producer = At<CrafterState>(current, Press);
            var former = At<CrafterState>(current, Former);
            Assert.AreEqual(1, current.GetComponentData<ProductOutputCursor>(producer).NextSlot);
            Tick(restored);
            foreach (var item in new[] { _plate, _slag })
            {
                Assert.AreEqual(1, Product(current, producer, item) + OnBelt(current, item) +
                    InventoryTestUtility.Count(current, former, item));
            }
            TickUntil(restored, () => Product(current, former, _bracket) == 2);
            Assert.AreEqual(0, current.GetBuffer<ProductSlotElement>(producer).Length);
            Assert.AreEqual(0, InventoryTestUtility.Count(current, former));
            Assert.AreEqual(0, OnBelt(current, _plate) + OnBelt(current, _slag));
            var main = ReadSingleton<GameBootstrapState>(current).MainFacility;
            CreateWorker(restored, new float3(1.5f, 1.5f, 0));
            DroneTaskRequestUtility.SubmitTransport(current, DroneLogisticsTaskKindEnum.StorageExport,
                former, _bracket, 1, DroneTransportAreaEnum.Product);
            int Delivered() => CountCargoTypeInStorage(current, main, _bracket);
            void CheckBrackets()
            {
                int stock = current.Exists(former) ? Product(current, former, _bracket) : 0;
                Assert.AreEqual(2, stock + InTransit(current, _bracket) + Delivered());
            }

            TickUntil(restored, () =>
            {
                CheckBrackets();
                return InTransit(current, _bracket) == 1;
            });
            TickUntil(restored, () =>
            {
                CheckBrackets();
                return Delivered() == 1;
            });
            Assert.AreEqual(1, Product(current, former, _bracket));

            // 철 4개의 환급은 적재량 3인 드론 두 기가 함께 맡는다.
            int iron = CountCargoTypeInStorage(current, main, ItemIndex.Iron);
            CreateWorker(restored, new float3(1.5f, 1.5f, 0));
            BuildingToolWorld.RequestBuildingRemoval(current, Former, Former);
            TickUntil(restored, () =>
            {
                CheckBrackets();
                int refund = CountCargoTypeInStorage(current, main, ItemIndex.Iron) - iron;
                Assert.AreEqual(current.Exists(former) ? 0 : 4, refund + InTransit(current, ItemIndex.Iron));
                return !current.Exists(former) && Delivered() == 2 && refund == 4;
            });
            Tick(restored);
            CheckBrackets();
            Assert.AreEqual(2, Delivered());
            Assert.AreEqual(iron + 4, CountCargoTypeInStorage(current, main, ItemIndex.Iron));
            Assert.AreEqual(0, OnBelt(current, _bracket));
        });
    }

    [UnityTest]
    public IEnumerator UnknownProductKeyInSnapshotLeavesTheRunningPressAndSlotIntact()
    {
        using var world = CreateWorld("Unknown product key");
        yield return Prepare(world);
        StartBatch(world);
        var manager = world.EntityManager;
        var press = At<CrafterState>(manager, Press);
        TickUntil(world, () => Product(manager, press, _slag) == 1);
        var snapshot = Save(world);
        string path = Path.Combine(_profile, GameSaveSlot.DirectoryName, GameSaveSlot.PrimaryName);
        byte[] original = File.ReadAllBytes(path);
        var previous = World.DefaultGameObjectInjectionWorld;
        using var stream = new MemoryStream();
        GameWorldBinarySnapshot.Write(stream, snapshot, DateTimeOffset.UtcNow);

        // 앞쪽 팩 키 목록은 유지하고 뒤쪽 생산품의 키만 같은 길이의 미등록 키로 바꾼다.
        byte[] body = stream.ToArray();
        byte[] key = Encoding.UTF8.GetBytes("ironmill:item/slag");
        int offset = body.AsSpan().LastIndexOf(key);
        Assert.Greater(offset, body.AsSpan().IndexOf(key));
        body[offset + key.Length - 1] = (byte)'x';
        using var changed = new MemoryStream(body);
        var error = Assert.Throws<InvalidDataException>(() => GameWorldBinarySnapshot.Read(changed, out _));
        StringAssert.Contains("ironmill:item/slax", error.Message);
        Assert.AreSame(previous, World.DefaultGameObjectInjectionWorld);
        Tick(world);
        Assert.AreEqual(1, Product(manager, press, _plate));
        Assert.AreEqual(1, Product(manager, press, _slag));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator ReleasedInputsKeepTheirIdentityUntilTheBeltDrainsAfterRestore()
    {
        using var world = CreateWorld("Recipe release");
        yield return Prepare(world);
        Feed(world, ItemIndex.Iron_Ore, 1);
        SelectRecipe(world, Press, 0);
        yield return VerifyRestoredWorld(world, Save(world), Mods, restored =>
        {
            var current = restored.EntityManager;
            var press = At<CrafterState>(current, Press);
            Tick(restored);
            Assert.AreEqual(CrafterStatusEnum.WaitingForByproductOutput, current.GetComponentData<CrafterState>(press).Status);
            Assert.AreEqual(0, InventoryTestUtility.Count(current, press));
            Assert.AreEqual(1, Product(current, press, ItemIndex.Iron_Ore));
            SpawnBuilding(current, TestBuildingIds.Belt, Output, DirectionEnum.Right);
            TickUntil(restored, () => OnBelt(current, ItemIndex.Iron_Ore) == 1);
            Tick(restored);
            Assert.AreEqual(0, current.GetBuffer<ProductSlotElement>(press).Length);
            Assert.AreEqual(CrafterStatusEnum.NoRecipe, current.GetComponentData<CrafterState>(press).Status);
            Assert.AreEqual(1, OnBelt(current, ItemIndex.Iron_Ore));
        });
    }
}
