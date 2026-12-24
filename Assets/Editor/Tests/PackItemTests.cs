using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Entities;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine.LowLevel;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public class PackItemTests
{
    private const string Key = "materials:item/zircon";
    private string _root;
    private string _mods;

    [SetUp]
    public void CreateFolders()
    {
        _root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        _mods = Path.Combine(_root, "Mods");
        Directory.CreateDirectory(_mods);
    }

    [TearDown]
    public void RemoveFolders() => Directory.Delete(_root, true);

    private void Install(int padding)
    {
        var materials = new JObject
        {
            ["format"] = 1, ["id"] = "materials", ["version"] = "1.0.0",
            ["recipes"] = new JArray(), ["researches"] = new JArray()
        };
        var items = new JArray();
        for (int i = 0; i < padding; i++)
        {
            items.Add(Item($"materials:item/metal_{i}", $"금속 {i}"));
        }
        items.Add(Item(Key, "지르콘"));
        materials["items"] = items;
        var pack = JObject.Parse(File.ReadAllText("Examples/Mods/ironworks/manifest.json"));
        pack["recipes"][0]["output"]["item"] = Key;
        Save("last", materials);
        Save("first", pack);
    }

    private static JObject Item(string key, string name) => new()
    {
        ["id"] = key, ["displayName"] = name, ["template"] = "base:item/stone", ["maxStack"] = 12
    };

    private void Save(string folder, JObject pack)
    {
        string path = Directory.CreateDirectory(Path.Combine(_mods, folder)).FullName;
        File.WriteAllText(Path.Combine(path, "manifest.json"), pack.ToString());
    }

    [Test]
    public void RecipeRequiringMoreDedicatedSlotsThanTheCrafterIsRejected()
    {
        Install(GameConstants.MaxStorageSlots);
        string path = Path.Combine(_mods, "first", "manifest.json");
        var json = JObject.Parse(File.ReadAllText(path));
        var inputs = new JArray();
        for (int i = 0; i < GameConstants.MaxStorageSlots; i++)
        {
            inputs.Add(new JObject { ["item"] = $"materials:item/metal_{i}", ["amount"] = 1 });
        }
        json["recipes"][0]["ingredients"] = inputs;
        File.WriteAllText(path, json.ToString());
        Assert.IsNotNull(LocalContentLoader.Load(ContentCatalogLoader.ReadResource, _mods));
        inputs.Add(new JObject { ["item"] = Key, ["amount"] = 1 });
        File.WriteAllText(path, json.ToString());
        var error = Assert.Throws<InvalidDataException>(() => LocalContentLoader.Load(ContentCatalogLoader.ReadResource, _mods));
        StringAssert.Contains("입력 슬롯", error.Message);
        StringAssert.Contains("first", error.Message);
    }

    [Test]
    public void LargeFuelUnitLosesOnlyTheSmallAllocatedShare()
    {
        using var world = new World("Fuel precision");
        var manager = world.EntityManager;
        var generator = manager.CreateEntity(typeof(StorageSlotElement));
        var slots = manager.GetBuffer<StorageSlotElement>(generator);
        var type = (ItemIndex)260;
        slots.Add(new StorageSlotElement(type, 1));
        var range = new FuelStorageSlots { Start = 0, Count = 1 };
        var config = new BuildingConfigElement();
        config.Power.Generation.FuelStorage.Fuels.Add(new BuildingFuelConfig(type, 1000000f));
        const float requested = 0.001f / 60;
        Assert.IsTrue(PowerFuelUtility.TryPlan(default, requested, slots, range, config, out var spend, out var fuel));
        Assert.AreEqual(1, spend.Length);
        Assert.AreEqual(1000000d - requested, fuel.RemainingEnergy, 1e-9d);
        Assert.IsTrue(PowerFuelUtility.TryPlan(fuel, requested, slots, range, config, out spend, out var remaining));
        Assert.AreEqual(0, spend.Length);
        Assert.AreEqual(1000000d - 2d * requested, remaining.RemainingEnergy, 1e-9d);

        // 저정격 발전기의 한 틱 지분이 double의 반 ULP보다 작아도 누적 소비를 잃지 않는다.
        const float fraction = 1.66666e-11f;
        fuel = new FuelEnergyState { RemainingEnergy = 1000000d, ActiveFuelCapacity = 1000000f };
        for (int i = 0; i < 200; i++)
        {
            Assert.IsTrue(PowerFuelUtility.TryPlan(fuel, fraction, slots, range, config, out spend, out remaining));
            Assert.AreEqual(0, spend.Length);
            fuel = remaining;
        }
        Assert.Less(fuel.RemainingEnergy, 1000000d);
        Assert.AreEqual(1000000d - 200d * fraction, fuel.RemainingEnergy);
    }

    [Test]
    public void ExactDepletionChecksTheOutstandingChargeBeforePublishingPower()
    {
        using var world = new World("Fuel balance");
        var manager = world.EntityManager;
        var owner = manager.CreateEntity(typeof(StorageSlotElement));
        var slots = manager.GetBuffer<StorageSlotElement>(owner);
        slots.Add(default);
        var range = new FuelStorageSlots { Count = 1 };
        var config = new BuildingConfigElement();
        config.Power.Generation.FuelStorage.Fuels.Add(new BuildingFuelConfig(ItemIndex.Coal, 9f));
        var fuel = new FuelEnergyState { RemainingEnergy = 9d, EnergyRemainder = -1e-16d, ActiveFuelCapacity = 9f };
        Assert.Less(PowerFuelUtility.CountAvailable(fuel, slots, range, config), 9d);
        Assert.Less(GameWorldCapture.ToStoredFloat(fuel.RemainingEnergy, fuel.EnergyRemainder), 9f);
        Assert.IsFalse(PowerFuelUtility.TryPlan(fuel, 9f, slots, range, config, out _, out _));
        slots[0] = new StorageSlotElement(ItemIndex.Coal, 1);
        Assert.IsTrue(PowerFuelUtility.TryPlan(fuel, 9f, slots, range, config, out var spends, out var next));
        Assert.AreEqual(1, spends[0].Quantity);
        Assert.AreEqual(9d, next.RemainingEnergy);
        Assert.AreEqual(-1e-16d, next.EnergyRemainder);
    }

    [Test]
    public void VerySmallPowerShareIsRetainedAcrossTicksButNotCreditedBySaving()
    {
        const float step = (1f / 240) * 0.0000000005f * 0.001f / 60;
        double progress = 0.75;
        double remainder = 0;
        for (int i = 0; i < 256; i++)
        {
            progress = PowerFrameUtility.AccumulateWork(progress, step, ref remainder, preserveCadence: false);
        }
        Assert.Greater(progress, 0.75);
        Assert.AreEqual(0.75 + 256d * step, progress);
        Assert.AreEqual(0.75f, GameWorldCapture.ToStoredFloat(progress, remainder));
        Assert.Less(GameWorldCapture.ToStoredFloat(1d, -1e-18), 1f);
    }

    [TestCase(30f, 60f)]
    [TestCase(4f, 500f)]
    public void LongRecipesAtFullPowerKeepTheirCompletionTick(float duration, float frequency)
    {
        float step = (1f / frequency) / duration;
        float expected = 0f;
        double actual = 0d;
        double remainder = 0d;
        for (int i = 0; expected < 1f && i < 3000; i++)
        {
            expected += step;
            actual = PowerFrameUtility.AccumulateWork(actual, step, ref remainder, preserveCadence: true);
            Assert.AreEqual(expected >= 1f, actual >= 1d);
        }
        Assert.GreaterOrEqual(actual, 1d);
    }

    [Test]
    public void NegativeRemainderDoesNotCreditAnUnfinishedCycle()
    {
        double threshold = 0.2f;
        double previous = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(threshold) - 1);
        float gap = (float)(threshold - previous);
        double remainder = 0;
        double next = PowerFrameUtility.AccumulateWork(previous, gap * 0.75f, ref remainder, preserveCadence: false);
        Assert.Less(next, threshold);
        Assert.AreEqual(gap * 0.75d, remainder);
        Assert.AreEqual(threshold, PowerFrameUtility.AccumulateWork(next, gap * 0.25f, ref remainder, preserveCadence: false));
        Assert.AreEqual(0d, remainder);
    }

    [Test]
    public void MaskDoesNotWrapAtItsLastBit()
    {
        ItemMask mask = default;
        int last = ItemMask.Capacity - 1;
        Assert.Greater(last, ItemIndex.BuiltInCount + ContentPackSet.MaxDefinitions);
        mask.Set(-1, true);
        mask.Set(last + 1, true);
        Assert.IsTrue(mask.IsEmpty);
        mask.Set(last, true);
        Assert.IsTrue(mask.IsSet(last));
        Assert.IsFalse(mask.IsSet(-1));
        Assert.IsFalse(mask.IsSet(last + 1));
        Assert.IsFalse(mask.IsSet(0));
        mask.Set(last, false);
        Assert.IsTrue(mask.IsEmpty);
    }

    [Test]
    public void CountsRemainPositiveForLargeStackAndOverflowSlot()
    {
        using var world = new World("Multi-slot item");
        var manager = world.EntityManager;
        var owner = manager.CreateEntity(typeof(BuildingIdentity), typeof(GridPosition), typeof(GeneralItemStorage), typeof(Storage),
            typeof(StorageSlotElement), typeof(ProductSlotElement));
        manager.SetComponentData(owner, new Storage(2));
        var type = (ItemIndex)260;
        var storage = manager.GetBuffer<StorageSlotElement>(owner);
        storage.Add(new StorageSlotElement(type, int.MaxValue));
        storage.Add(new StorageSlotElement(type, 1));
        var products = manager.GetBuffer<ProductSlotElement>(owner);
        products.Add(new ProductSlotElement(0, type, int.MaxValue));
        products.Add(new ProductSlotElement(1, type, 1));
        Assert.AreEqual(int.MaxValue, InventorySlotUtility.Count(storage, type));
        Assert.AreEqual(int.MaxValue, DroneSchedulingUtility.CountInventory(manager, owner, type));
        Assert.AreEqual(int.MaxValue, DroneTransportEndpointUtility.CountSource(manager, owner, type, DroneTransportAreaEnum.GeneralStorage));
        Assert.AreEqual(int.MaxValue, DroneTransportEndpointUtility.CountSource(manager, owner, type, DroneTransportAreaEnum.Product));
        Assert.AreEqual(1, InventorySlotUtility.TakeProduct(products, 0, type, 1));
        Assert.AreEqual(int.MaxValue - 1, products[0].Quantity);
        Assert.AreEqual(1, products[1].Quantity);
    }

    [TestCase(0)]
    [TestCase(118)]
    [TestCase(245)]
    [TestCase(246)]
    [TestCase(509)]
    public void FilterAndDroneArchiveNeverAliasLowIndices(int padding)
    {
        Install(padding);
        var loaded = LocalContentLoader.Load(ContentCatalogLoader.ReadResource, _mods);
        var packs = loaded.Packs;
        int id = packs.Resolve(Key, ContentKindEnum.Item);
        var type = packs.ResolveItem(id);
        Assert.AreEqual(ItemIndex.BuiltInCount + 1 + padding, type.Value);
        Assert.AreEqual(type, loaded.Recipes.Outputs.Last().ItemType);
        Assert.AreEqual(12, loaded.Items.Last().Config.MaxStack);
        var filter = new StorageFilter(StorageFilterMode.Whitelist);
        filter.Mask.Set(type.Value, true);
        Assert.IsTrue(filter.IsItemAllowed(type));
        Assert.IsFalse(filter.IsItemAllowed(ItemIndex.Iron));
        if (type.Value >= 128)
        {
            Assert.IsFalse(filter.Mask.IsSet(type.Value % 128));
        }
        var copy = filter;
        filter.Mask.Set(type.Value, false);
        Assert.IsTrue(filter.Mask.IsEmpty);
        Assert.IsFalse(filter.Mask.Equals(copy.Mask));
        Assert.IsTrue(copy.IsItemAllowed(type));
        Assert.IsTrue(copy.Mask.IsSubsetOf(ItemMask.All()));
        var cargo = new DroneCargoState { ItemType = type, Quantity = 3, Origin = DroneCargoOriginEnum.Recovery };
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        var output = new GameSnapshotArchive(writer) { Packs = packs };
        GameDroneBinaryLayout.Fields(output, ref cargo);
        StringAssert.Contains(Key, Encoding.UTF8.GetString(data.ToArray()));
        data.Position = 0;
        using var reader = new BinaryReader(data);
        var input = new GameSnapshotArchive(reader) { Packs = packs };
        DroneCargoState restored = default;
        GameDroneBinaryLayout.Fields(input, ref restored);
        Assert.AreEqual(type, restored.ItemType);
        Assert.AreEqual(3, restored.Quantity);
        data.Position = 0;
        writer.Write(type.Value);
        data.Position = 0;
        Assert.Throws<InvalidDataException>(() => GameDroneBinaryLayout.Fields(input, ref restored));
    }

    [UnityTest]
    public IEnumerator DynamicItemSurvivesFilterWorldSwapAndFirstTick()
    {
        Install(250);
        using var source = CreateWorld("Pack item source");
        var catalog = source.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var manager = source.EntityManager;
        int id = catalog.Packs.Resolve(Key, ContentKindEnum.Item);
        ItemIndex type = catalog.Packs.ResolveItem(id);
        var cell = new int2(5, -3);
        SpawnBuilding(manager, 11000004, cell, DirectionEnum.Up);
        Tick(source);
        Tick(source);
        Entity storage = At<BuildingIdentity>(manager, cell);
        var filter = new StorageFilter(StorageFilterMode.Whitelist);
        filter.Mask.Set(type.Value, true);
        Entity request = manager.CreateEntity(typeof(ChangeStorageFilterRequest));
        manager.SetComponentData(request, new ChangeStorageFilterRequest { Target = storage, Filter = filter, Sequence = 1 });
        Tick(source);
        Assert.IsTrue(manager.GetComponentData<StorageFilter>(storage).IsItemAllowed(type));
        Assert.IsFalse(manager.GetComponentData<StorageFilter>(storage).IsItemAllowed(ItemIndex.Iron));
        PlanetMiner.Tests.InventoryTestUtility.Add(manager, storage, type, 0);
        var looseCell = new int2(7, -3);
        var loose = CreateLooseItem(source, looseCell, type);
        Assert.AreEqual(type, manager.GetComponentData<ItemIdentity>(loose).Type);
        AssertWorldIsValid(source);
        var slot = new GameSaveSlot(_root);
        var saved = GameWorldCapture.Capture(manager);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(saved).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        Assert.IsTrue(read.Snapshot.WorldItems.Any(item => item.ItemId == id));
        yield return RestoreAndCheck(source, read.Snapshot, restored =>
        {
            Assert.AreEqual("지르콘", BuildingInfoItemCatalog.GetName(type));
            Assert.IsNotNull(new BuildingInfoItemCatalog().GetTexture(type));
            Tick(restored);
            var current = restored.EntityManager;
            Entity currentStorage = At<BuildingIdentity>(current, cell);
            Assert.AreEqual(1, CountCargoTypeInStorage(current, currentStorage, type));
            var currentFilter = current.GetComponentData<StorageFilter>(currentStorage);
            Assert.IsTrue(currentFilter.IsItemAllowed(type));
            Assert.IsFalse(currentFilter.IsItemAllowed(ItemIndex.Iron));
            AssertWorldIsValid(restored);
        });
    }

    [UnityTest]
    public IEnumerator InFlightReservationAndUndergroundCargoKeepDistinctItemKeys()
    {
        Install(250);
        using var source = CreateWorld("Pack logistics");
        var catalog = source.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        yield return WaitForPrefabs(source);
        StartSimulation(source);
        var manager = source.EntityManager;
        int id = catalog.Packs.Resolve(Key, ContentKindEnum.Item);
        ItemIndex type = catalog.Packs.ResolveItem(id);
        var from = new int2(5, 1);
        var to = new int2(11, 1);
        var tunnel = new int2(6, 0);
        var exit = new int2(10, 0);
        PlaceTunnel(manager, 11000016, tunnel, exit);
        SpawnBuilding(manager, 11000004, from, DirectionEnum.Up);
        SpawnBuilding(manager, 11000004, to, DirectionEnum.Up);
        Tick(source);
        DeliverTunnelIron(manager, tunnel);
        DeliverTunnelIron(manager, exit);
        Tick(source);
        Entity storage = At<BuildingIdentity>(manager, from);
        Entity destination = At<BuildingIdentity>(manager, to);
        PlanetMiner.Tests.InventoryTestUtility.Add(manager, storage, type, 0);
        CreateWorker(source, new float3(5.5f, 1.5f, 0));
        var request = DroneTaskRequestUtility.SubmitCreate(manager, DroneLogisticsTaskKindEnum.StorageImport, destination, type, 1);
        TickUntil(source, () => manager.HasComponent<DroneTaskRequestResult>(request));
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(manager, request, out var result));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, result.Status);
        TickUntil(source, () => ReadSingleton<DroneCargoState>(manager).ItemType == type);
        Assert.AreEqual(0, CountCargoTypeInStorage(manager, storage, type));
        Assert.AreEqual(1, ReadSingleton<DroneTransportReservation>(manager).RemainingQuantity);

        Entity entrance = At<BeltComponent>(manager, tunnel);
        manager.GetBuffer<UndergroundBeltCargo>(entrance).Add(new UndergroundBeltCargo { Type = type, Distance = 0.5 });
        Tick(source);
        var slot = new GameSaveSlot(_root);
        var saved = GameWorldCapture.Capture(manager);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(saved).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        Assert.AreEqual(id, read.Snapshot.Underground.Single().Cargo.Single().ItemId);
        yield return RestoreAndCheck(source, read.Snapshot, restored =>
        {
            var current = restored.EntityManager;
            Entity target = At<BuildingIdentity>(current, to);
            Assert.AreEqual(type, ReadSingleton<DroneCargoState>(current).ItemType);
            Assert.AreEqual(type, ReadSingleton<DroneTaskAssignment>(current).ItemType);
            Assert.AreEqual(1, ReadSingleton<DroneTransportReservation>(current).RemainingQuantity);
            var restoredEntrance = At<BeltComponent>(current, tunnel);
            Assert.AreEqual(type, current.GetBuffer<UndergroundBeltCargo>(restoredEntrance)[0].Type);
            TickUntil(restored, () => CountCargoTypeInStorage(current, target, type) == 1 &&
                current.GetBuffer<UndergroundBeltCargo>(restoredEntrance).Length == 0);
            Assert.AreEqual(type, current.GetComponentData<ItemIdentity>(At<ItemIdentity>(current, exit)).Type);
            Assert.AreEqual(0, CountCargoTypeInStorage(current, At<BuildingIdentity>(current, from), type));
            AssertWorldIsValid(restored);
        });
    }

    private IEnumerator RestoreAndCheck(World source, GameWorldSnapshot snapshot, Action<World> check)
    {
        var scene = new Unity.Entities.Hash128(AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
        using var candidate = new GameLoadWorldPreparation(scene, _mods);
        double deadline = UnityEngine.Time.realtimeSinceStartupAsDouble + 45;
        while (!candidate.IsReady)
        {
            candidate.AdvanceInitialization();
            Assert.IsFalse(candidate.HasFailed, candidate.ContentError);
            Assert.Less(UnityEngine.Time.realtimeSinceStartupAsDouble, deadline);
            yield return null;
        }

        var loop = PlayerLoop.GetCurrentPlayerLoop();
        World previous = World.DefaultGameObjectInjectionWorld;
        World restored = null;
        try
        {
            World.DefaultGameObjectInjectionWorld = source;
            restored = candidate.RestoreAndActivate(snapshot, source);
            Assert.AreSame(restored, World.DefaultGameObjectInjectionWorld);
            check(restored);
        }
        finally
        {
            PlayerLoop.SetPlayerLoop(loop);
            World.DefaultGameObjectInjectionWorld = previous;
            restored?.Dispose();
        }
    }
}
