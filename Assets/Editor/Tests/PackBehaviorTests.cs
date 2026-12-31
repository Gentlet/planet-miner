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

    private void InstallStationRoles()
    {
        Change(pack =>
        {
            var stations = new JArray();
            foreach (bool charging in new[] { false, true })
            {
                var station = (JObject)pack["buildings"][0].DeepClone();
                station.Remove("behavior");
                station["id"] = charging ? "automation:building/charger" : "automation:building/depot";
                var features = new JObject
                {
                    ["droneStation"] = new JObject { ["droneSlots"] = 1, ["rangeInChunks"] = 1 }
                };
                if (charging) features["droneCharging"] = new JObject();
                else features["itemStorage"] = new JObject { ["slots"] = 1, ["filterEditable"] = false };
                station["features"] = features;
                stations.Add(station);
            }
            pack["buildings"] = stations;
            pack["recipes"] = new JArray();
            pack["researches"] = new JArray();
        });
    }

    [UnityTest]
    public IEnumerator EvacuationUsesDedicatedChargerInsteadOfCloserNonChargingDepot()
    {
        InstallStationRoles();
        using var world = CreateWorld("Independent station roles");
        var packs = Initialize(world);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        int depot = packs.Resolve("automation:building/depot", ContentKindEnum.Building);
        int chargerId = packs.Resolve("automation:building/charger", ContentKindEnum.Building);
        var cell = new int2(14, 0);
        SpawnBuilding(manager, 11000005, new int2(4, 0), DirectionEnum.Up);
        SpawnBuilding(manager, chargerId, new int2(6, 0), DirectionEnum.Up);
        SpawnBuilding(manager, depot, new int2(10, 0), DirectionEnum.Up);
        SpawnBuilding(manager, depot, cell, DirectionEnum.Up);
        Tick(world);
        var source = At<DroneStation>(manager, cell);
        var charger = At<DroneStation>(manager, new int2(6, 0));
        var closer = At<DroneStation>(manager, new int2(10, 0));
        Assert.IsFalse(manager.HasComponent<GeneralItemStorage>(charger));
        Assert.IsFalse(manager.HasBuffer<DroneChargingPreparationElement>(closer));
        InventoryTestUtility.Add(manager, source, ItemIndex.Drone, 1);
        BuildingToolWorld.RequestBuildingRemoval(manager, cell, cell);
        TickUntil(world, () => manager.GetBuffer<DroneStationReservedSlotElement>(charger).Length == 1);
        Assert.IsTrue(manager.GetBuffer<DroneStationReservedSlotElement>(closer).IsEmpty);
        TickUntil(world, () => CountCargoTypeInStorage(manager, charger, ItemIndex.Drone) == 1);
        Assert.IsTrue(manager.GetBuffer<DroneStationReservedSlotElement>(charger).IsEmpty);
        TickUntil(world, () => !manager.Exists(source));
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator DemolishingOnlyRelayBeforeLaunch_RestoresUnlaunchedStockAndDockAfterCancellation()
    {
        InstallStationRoles();
        using var world = CreateWorld("Relay demolition before departure");
        var packs = Initialize(world);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        Entity main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var origin = manager.GetComponentData<GridPosition>(main).Value;
        var depotCell = origin + new int2(105, 0);
        var relayCell = origin + new int2(94, 0);
        for (int x = 7; x <= 94; x += 7)
            SpawnBuilding(manager, TestBuildingIds.PowerPole, origin + new int2(x, 1), DirectionEnum.Up);
        SpawnBuilding(manager, packs.Resolve("automation:building/depot", ContentKindEnum.Building), depotCell, DirectionEnum.Up);
        SpawnBuilding(manager, packs.Resolve("automation:building/charger", ContentKindEnum.Building), relayCell, DirectionEnum.Up);
        Tick(world);
        Entity depot = At<DroneStation>(manager, depotCell);
        Entity relay = At<DroneStation>(manager, relayCell);
        using var registry = manager.CreateEntityQuery(typeof(ItemRegistry));
        int capacity = ItemRegistry.GetMaxStack(manager.GetBuffer<ItemConfigElement>(registry.GetSingletonEntity(), true), ItemIndex.Drone);
        InventoryTestUtility.Add(manager, relay, ItemIndex.Drone, 0, capacity);
        InventoryTestUtility.Add(manager, depot, ItemIndex.Drone, 1);
        CreateWorker(world, new float3(depotCell.x + .5f, depotCell.y + .5f, 0));
        using var workers = manager.CreateEntityQuery(typeof(DroneWorker));
        Entity worker = workers.GetSingletonEntity();
        manager.SetComponentData(worker, new DroneBatteryState { CurrentCharge = 15f });
        Entity dock = DroneStationRequestUtility.Submit(manager, worker, depot, DroneStationOperation.Dock);
        Tick(world);
        Assert.IsTrue(DroneStationRequestUtility.TryConsumeResult(manager, dock, out var dockResult));
        Assert.AreEqual(DroneStationRequestStatus.Applied, dockResult.Status);

        Entity DemolishStation(Entity station)
        {
            Entity request = DroneTaskRequestUtility.SubmitCreate(manager, DroneLogisticsTaskKindEnum.BuildingDemolition,
                station, ItemIndex.None);
            Tick(world);
            Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(
                manager, request, out var result));
            Assert.AreEqual(DroneTaskRequestStatusEnum.Created, result.Status);
            return result.Task;
        }

        Entity task = DemolishStation(depot);
        TickUntil(world, () => manager.GetBuffer<DroneStationReservedSlotElement>(main).Length == 2);
        Assert.AreEqual(depot, manager.GetComponentData<DroneDocked>(worker).Station);
        Assert.AreEqual(1, CountCargoTypeInStorage(manager, depot, ItemIndex.Drone));
        DemolishStation(relay);
        for (int tick = 0; tick < 4; tick++) Tick(world, .2f);
        Assert.AreEqual(1, CountCargoTypeInStorage(manager, depot, ItemIndex.Drone));
        Assert.AreEqual(depot, manager.GetComponentData<DroneDocked>(worker).Station);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(manager, task);
        Tick(world);
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(
            manager, cancel, out var cancelled));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, cancelled.Status);
        Tick(world);
        Assert.IsFalse(manager.HasComponent<PreparingStationDemolition>(depot));
        AssertWorldIsValid(world);

        var slot = new GameSaveSlot(_root);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(GameWorldCapture.Capture(manager)).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        yield return VerifyRestoredWorld(world, read.Snapshot, _mods, restored =>
        {
            var current = restored.EntityManager;
            Entity source = At<DroneStation>(current, depotCell);
            Entity destination = ReadSingleton<GameBootstrapState>(current).MainFacility;
            for (int tick = 0; tick < 4; tick++) Tick(restored, .2f);
            Assert.AreEqual(1, CountCargoTypeInStorage(current, source, ItemIndex.Drone));
            var docked = current.GetBuffer<DockedDroneElement>(source, true);
            Assert.AreEqual(1, docked.Length);
            Assert.AreEqual(15f, current.GetComponentData<DroneBatteryState>(docked[0].Drone).CurrentCharge);
            foreach (var claim in current.GetBuffer<DroneStationReservedSlotElement>(destination, true))
            {
                if (claim.TransportWorker != Entity.Null) continue;
                var member = current.GetBuffer<DroneStationRelocationMemberElement>(claim.Task, true)[claim.MemberIndex];
                Assert.AreNotEqual(source, member.Source);
            }
        });
    }

    [UnityTest]
    public IEnumerator FullWorkerLaunchedAtNonChargingDepot_StoresLocallyBeforeReturning() =>
        CheckFullWorkerAtDepot(false);

    [UnityTest]
    public IEnumerator FullWorkerLaunchedAtNonChargingDepot_ReturnsToMainWhenRestocked() =>
        CheckFullWorkerAtDepot(true);

    private IEnumerator CheckFullWorkerAtDepot(bool restock)
    {
        InstallStationRoles();
        using var world = CreateWorld("Full worker at depot");
        var packs = Initialize(world);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        Entity main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var cell = new int2(10, 0);
        SpawnBuilding(manager, packs.Resolve("automation:building/depot", ContentKindEnum.Building), cell, DirectionEnum.Up);
        Tick(world);
        Entity depot = At<DroneStation>(manager, cell);
        Assert.IsFalse(manager.HasBuffer<DroneChargingPreparationElement>(depot));
        int slot = manager.GetComponentData<Storage>(depot).SlotCount - 1;
        InventoryTestUtility.Add(manager, depot, ItemIndex.Drone, slot);
        Entity request = DroneStationRequestUtility.Submit(manager, Entity.Null, depot, DroneStationOperation.ActivateStored, slot);
        Tick(world);
        Assert.IsTrue(DroneStationRequestUtility.TryConsumeResult(manager, request, out var receipt));
        Assert.AreEqual(DroneStationRequestStatus.Applied, receipt.Status);
        Assert.AreEqual(0, CountCargoTypeInStorage(manager, depot, ItemIndex.Drone));
        Entity worker = receipt.Drone;
        float maximum = ReadSingleton<DroneBatteryConfig>(manager).MaximumCharge;
        Assert.AreEqual(maximum, manager.GetComponentData<DroneBatteryState>(worker).CurrentCharge);

        using var registry = manager.CreateEntityQuery(typeof(ItemRegistry));
        int capacity = ItemRegistry.GetMaxStack(manager.GetBuffer<ItemConfigElement>(registry.GetSingletonEntity(), true), ItemIndex.Drone);
        if (restock) InventoryTestUtility.Add(manager, depot, ItemIndex.Drone, slot, capacity);
        Tick(world, .5f);
        if (restock)
        {
            Assert.IsTrue(manager.Exists(worker));
            Assert.Less(manager.GetComponentData<DroneBatteryState>(worker).CurrentCharge, maximum);
            TickUntil(world, () => !manager.Exists(worker));
        }
        Assert.IsFalse(manager.Exists(worker));
        Assert.AreEqual(restock ? capacity : 1, CountCargoTypeInStorage(manager, depot, ItemIndex.Drone));
        Assert.AreEqual(restock ? 1 : 0, CountCargoTypeInStorage(manager, main, ItemIndex.Drone));
        Assert.IsTrue(manager.GetBuffer<DockedDroneElement>(depot).IsEmpty);
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator IdleWorkerAvoidsDockingAtAStationThatCannotRechargeIt() => CheckDepotReturn(false);

    [UnityTest]
    public IEnumerator AlreadyDockedWorkerResumesFromAStationThatCannotRechargeIt() => CheckDepotReturn(true);

    private IEnumerator CheckDepotReturn(bool docked)
    {
        InstallStationRoles();
        using var world = CreateWorld("Automatic return and charging");
        var packs = Initialize(world);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var cell = new int2(10, 0);
        SpawnBuilding(manager, packs.Resolve("automation:building/depot", ContentKindEnum.Building), cell, DirectionEnum.Up);
        Tick(world);
        var depot = At<DroneStation>(manager, cell);
        Assert.IsFalse(manager.HasBuffer<DroneChargingPreparationElement>(depot));
        CreateWorker(world, new float3(10.5f, 0.5f, 0));
        using var workers = manager.CreateEntityQuery(typeof(DroneWorker));
        var drone = workers.GetSingletonEntity();
        manager.SetComponentData(drone, new DroneBatteryState { CurrentCharge = 40 });
        if (docked)
        {
            manager.AddComponentData(drone, new DroneDocked { Station = depot, SlotIndex = -1 });
            manager.GetBuffer<DockedDroneElement>(depot).Add(new DockedDroneElement { Drone = drone, SlotIndex = -1 });
        }
        for (int tick = 0; tick < 100 && manager.Exists(drone); tick++) Tick(world, 0.2f);
        Assert.IsTrue(manager.GetBuffer<DockedDroneElement>(depot).IsEmpty);
        Assert.AreEqual(0, CountCargoTypeInStorage(manager, depot, ItemIndex.Drone));
        Assert.AreEqual(1, CountCargoTypeInStorage(manager, main, ItemIndex.Drone));
        Assert.IsFalse(manager.Exists(drone));
        AssertWorldIsValid(world);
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
    public IEnumerator CollectorHonorsRangeFiltersOrderAndPerTickLimit() => CheckCollection(false);

    [UnityTest]
    public IEnumerator ClosedTransportDoesNotDisableGroundCollection() => CheckCollection(true);

    private IEnumerator CheckCollection(bool closed)
    {
        if (closed)
        {
            Change(data => data["buildings"][0]["features"]["itemIO"] =
                JObject.Parse("{input:{belt:false,drone:false},output:{belt:false,drone:false}}"));
        }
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
        Assert.AreEqual(closed, manager.HasComponent<BeltInputDisabled>(collector));
        Assert.AreEqual(!closed, manager.HasComponent<BuildingItemOutputDecision>(collector));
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
    public IEnumerator OpenOutletKeepsRearEntryAfterRestore() => CheckBeltEntry(true);

    [UnityTest]
    public IEnumerator ClosedOutletAcceptsSideEntryAfterRestore() => CheckBeltEntry(false);

    private IEnumerator CheckBeltEntry(bool outlet)
    {
        Change(pack => pack["buildings"][0]["features"]["itemIO"] = JObject.FromObject(new
        {
            input = new { belt = false, drone = false },
            output = new { belt = outlet, drone = true }
        }));
        using var world = CreateWorld("Storage and side belt");
        var packs = Initialize(world);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var storage = new int2(5, 1);
        var straight = storage + DirectionEnum.Right.ToInt2();
        var side = straight - DirectionEnum.Up.ToInt2();
        SpawnBuilding(manager, packs.Resolve(Collector, ContentKindEnum.Building), storage, DirectionEnum.Up);
        SpawnBuilding(manager, TestBuildingIds.Belt, straight, DirectionEnum.Right);
        SpawnBuilding(manager, TestBuildingIds.Belt, side, DirectionEnum.Up);
        Tick(world);
        Tick(world);
        SpawnBeltItem(manager, side, 1f, DirectionEnum.Up);
        Tick(world);
        var expected = outlet ? DirectionEnum.Right : DirectionEnum.Up;
        void Check(World current)
        {
            var em = current.EntityManager;
            var building = At<BuildingIdentity>(em, storage);
            Assert.IsTrue(em.HasComponent<BeltInputDisabled>(building));
            Assert.IsTrue(em.HasComponent<DroneInputDisabled>(building));
            Assert.IsFalse(em.HasComponent<DroneOutputDisabled>(building));
            Assert.AreEqual(outlet, em.HasComponent<BuildingItemOutputDecision>(building));
            var item = At<ItemIdentity>(em, outlet ? side : straight);
            Assert.AreEqual(DirectionEnum.Up, em.GetComponentData<BeltMovementState>(item).EntryDirection);
            AssertWorldIsValid(current);
        }
        Check(world);
        var snapshot = GameWorldCapture.Capture(manager);
        var cells = SavedBeltPathCells.FromSnapshot(manager, snapshot);
        Assert.AreEqual(expected, cells.ResolveEntryDirection(straight, null));
        var pair = new System.Collections.Generic.List<SavedWorldItem>
        {
            new SavedWorldItem { Cell = GameWorldSnapshot.WriteCell(side), BeltProgress = 1f },
            new SavedWorldItem { Cell = GameWorldSnapshot.WriteCell(straight), BeltProgress = 0.1f }
        };
        if (outlet) GameWorldSnapshot.ValidateBeltSpacing(cells, pair);
        else Assert.Throws<InvalidDataException>(() => GameWorldSnapshot.ValidateBeltSpacing(cells, pair));
        var slot = new GameSaveSlot(_root);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var saved = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, saved.Status);
        yield return VerifyRestoredWorld(world, saved.Snapshot, _mods, restored =>
        {
            Check(restored);
            Tick(restored);
            Check(restored);
        });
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
