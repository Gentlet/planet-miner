using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>제품 실행 계층의 자동 배차/이동/인계/실제 전력 충전과 최종 동기화를 함께 검증한다.</summary>
public class DroneFullPipelineTests : EcsWorldTestFixture
{
    private FullGameSimulationTestRig _rig;
    public override void SetUp()
    {
        base.SetUp();
        _rig = CreateFullGameSimulation();
    }

    [Serializable]
    private sealed class LoadReport
    {
        public int Drones;
        public int InitialItems;
        public int Ticks;
        public int PeakActiveDrones;
        public int CompletedWaves;
        public int CoalConsumed;
        public int Systems;
        public double MedianTickMilliseconds;
        public double P95TickMilliseconds;
        public double MaximumTickMilliseconds;
        public long ManagedMemoryBefore;
        public long ManagedMemoryAfter;
        public long EditorAllocatedBefore;
        public long EditorAllocatedAfter;
        public string UnityVersion;
        public string Processor;
        public int ProcessorCount;
        public int SystemMemoryMegabytes;
        public string OperatingSystem;
        public string MeasurementScope;
    }

    [UnityTest, Timeout(1800000)]
    public IEnumerator Load_RepeatedAutomaticTransport_SettlesWithoutLosingItemsOrClaims([Values(10, 50, 100)] int droneCount)
    {
        int initialItems = droneCount * 20;
        _rig.SeedTransport(droneCount, initialItems, sustainedLoad: true);
        int payload = _rig.StoredQuantity(_rig.Source, ItemTypeEnum.Iron);
        int fuelBefore = _rig.ItemCount(ItemTypeEnum.Coal);
        double fuelEnergyBefore = _rig.AvailableFuelEnergy();
        double allocatedFuelEnergy = 0;
        Assert.AreEqual(initialItems, payload + fuelBefore + _rig.InitialDroneCount);
        var times = new List<double>(2000);
        var report = new LoadReport
        {
            Drones = droneCount,
            InitialItems = initialItems,
            Ticks = 2000,
            Systems = _rig.SystemCount,
            ManagedMemoryBefore = GC.GetTotalMemory(false),
            EditorAllocatedBefore = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong(),
            UnityVersion = Application.unityVersion,
            Processor = SystemInfo.processorType,
            ProcessorCount = SystemInfo.processorCount,
            SystemMemoryMegabytes = SystemInfo.systemMemorySize,
            OperatingSystem = SystemInfo.operatingSystem,
            MeasurementScope = "one isolated ECS tick per EditMode Editor update, including jobs and per-tick runtime invariants; assertions/Editor yield excluded; PeakActiveDrones is the maximum observed after a tick, CompletedWaves counts payload arrivals, final root/claim cleanup is checked separately; Editor memory diagnostic only; stations footprint1/general slots=N/dedicated5, charge one cell from payload endpoints; 1000 active-generation ticks plus1000 drain; timeout is an operational hang guard, not a performance budget"
        };
        Entity target = _rig.Destination;
        Entity request = SubmitTaskRequest(DroneLogisticsTaskKindEnum.StorageImport, target, payload);
        bool payloadArrivalCounted = false;
        for (int tick = 0; tick < 2000; tick++)
        {
            _rig.Tick();
            allocatedFuelEnergy += _rig.AllocatedFuelEnergyThisTick();
            times.Add(_rig.LastTickMilliseconds);
            report.PeakActiveDrones = math.max(report.PeakActiveDrones, _rig.ActiveDroneCount());
            ConsumeCreated(ref request);
            Assert.AreEqual(payload, _rig.ItemCount(ItemTypeEnum.Iron), "Transport changed the physical payload total");
            if (!payloadArrivalCounted && _rig.StoredQuantity(target, ItemTypeEnum.Iron) == payload)
            {
                report.CompletedWaves++;
                payloadArrivalCounted = true;
            }

            if (tick < 1000 && payloadArrivalCounted && request == Entity.Null)
            {
                target = target == _rig.Destination ? _rig.Source : _rig.Destination;
                request = SubmitTaskRequest(DroneLogisticsTaskKindEnum.StorageImport, target, payload);
                payloadArrivalCounted = false;
            }

            if (tick % 200 == 0)
            {
                Directory.CreateDirectory("Logs/Task920");
                File.WriteAllText("Logs/Task920/load-progress.json", "{\"drones\":" + droneCount + ",\"tick\":" + tick + ",\"waves\":" + report.CompletedWaves + ",\"peakActive\":" + report.PeakActiveDrones + "}");
            }

            // Temp 할당이 실제 Editor 프레임 경계에서 정리되도록 시뮬레이션 틱마다 제어를 반환한다.
            yield return null;
        }

        Assert.AreEqual(Entity.Null, request);
        Assert.IsTrue(payloadArrivalCounted);
        Assert.Greater(report.CompletedWaves, 1);
        Assert.AreEqual(droneCount, report.PeakActiveDrones);
        Assert.AreEqual(payload, _rig.StoredQuantity(target, ItemTypeEnum.Iron));
        report.CoalConsumed = fuelBefore - _rig.ItemCount(ItemTypeEnum.Coal);
        Assert.Greater(report.CoalConsumed, 0);
        Assert.AreEqual(fuelEnergyBefore, _rig.AvailableFuelEnergy() + allocatedFuelEnergy, 0.1 * _rig.Generators.Count, "Fuel items, burning remainder and allocated consumption do not balance");
        _rig.AssertSettled();
        times.Sort();
        report.MedianTickMilliseconds = times[times.Count / 2];
        report.P95TickMilliseconds = times[(int)(times.Count * 0.95)];
        report.MaximumTickMilliseconds = times[times.Count - 1];
        report.ManagedMemoryAfter = GC.GetTotalMemory(false);
        report.EditorAllocatedAfter = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong();
        Directory.CreateDirectory("Logs/Task920");
        File.WriteAllText("Logs/Task920/load-" + droneCount + ".json", JsonUtility.ToJson(report, true));
    }

    [Test]
    public void DuplicateMaterialRows_ReserveAndDeliverTheirCombinedQuantity_WithoutFalseInvariantFailure()
    {
        _rig.SeedTransport(1, 30);
        int initialIron = _rig.ItemCount(ItemTypeEnum.Iron);
        using (var config = _entityManager.CreateEntityQuery(typeof(BuildingConfig)))
        {
            var materials = _entityManager.GetBuffer<BuildingConstructionMaterialElement>(config.GetSingletonEntity());
            materials.Add(new BuildingConstructionMaterialElement(TestBuildingIds.Storage, ItemTypeEnum.Iron, 5));
        }

        int2 position = new int2(20, 0);
        Entity site = _rig.PlaceSite(position);
        _rig.Until(() => !_entityManager.Exists(site));
        Assert.AreNotEqual(Entity.Null, _rig.BuildingAt(position, TestBuildingIds.Storage));
        Assert.AreEqual(initialIron - 8, _rig.ItemCount(ItemTypeEnum.Iron));
    }

    [Test]
    public void PowerInterruption_PreservesRealDockAndBattery_AndResumesWhenTheGeneratorReturns()
    {
        _rig.SeedTransport(1, 20);
        Entity request = SubmitTaskRequest(DroneLogisticsTaskKindEnum.StorageImport, _rig.Destination, 18);
        _rig.Until(() => _rig.ActiveDroneCount() > 0);
        Entity drone = _rig.Drones[0];
        _rig.Until(() => _entityManager.HasComponent<DroneDocked>(drone) && _entityManager.GetComponentData<DroneBatteryState>(drone).CurrentCharge < 100f);
        ConsumeCreated(ref request);
        Entity station = _entityManager.GetComponentData<DroneDocked>(drone).Station;
        float charge = _entityManager.GetComponentData<DroneBatteryState>(drone).CurrentCharge;
        using var generatorQuery = _entityManager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<PowerGenerator>() },
            Options = EntityQueryOptions.IgnoreComponentEnabledState
        });
        using var generators = generatorQuery.ToEntityArray(Unity.Collections.Allocator.Temp);
        foreach (Entity generator in generators)
        {
            _entityManager.AddComponent<Disabled>(generator);
        }

        for (int tick = 0; tick < 20; tick++)
        {
            _rig.Tick();
            Assert.AreEqual(station, _entityManager.GetComponentData<DroneDocked>(drone).Station);
            Assert.AreEqual(charge, _entityManager.GetComponentData<DroneBatteryState>(drone).CurrentCharge);
            Assert.AreEqual(0f, _entityManager.GetComponentData<PowerSupplyResult>(station).AllocatedEnergy);
        }

        foreach (Entity generator in generators)
        {
            _entityManager.RemoveComponent<Disabled>(generator);
        }

        _rig.Until(() => _entityManager.HasComponent<DroneBatteryState>(drone) &&
            _entityManager.GetComponentData<DroneBatteryState>(drone).CurrentCharge > charge);
        _rig.Until(() => !_entityManager.Exists(drone));
        Assert.AreEqual(18, _rig.StoredQuantity(_rig.Destination, ItemTypeEnum.Iron));
    }

    [Test]
    public void CancelWithDeliveredMaterialAndActualCargo_RetargetsWithoutDuplicatingEither()
    {
        int otherBuildingRow;
        using (var config = _entityManager.CreateEntityQuery(typeof(BuildingConfig)))
        {
            var materials = _entityManager.GetBuffer<BuildingConstructionMaterialElement>(config.GetSingletonEntity());
            otherBuildingRow = materials.Length;
            materials.Add(new BuildingConstructionMaterialElement(TestBuildingIds.AlternateStorage, ItemTypeEnum.Iron, 11));
        }
        _rig.SetStorageConstructionCost(6);
        using (var config = _entityManager.CreateEntityQuery(typeof(BuildingConfig)))
        {
            var materials = _entityManager.GetBuffer<BuildingConstructionMaterialElement>(config.GetSingletonEntity());
            Assert.AreEqual(11, materials[otherBuildingRow].Quantity, "다른 건물 ID의 비용도 독립적으로 조회할 수 있다.");
            // 운송 대상 건물의 자재만 남긴다.
            materials.RemoveAt(otherBuildingRow);
        }
        _rig.SeedTransport(1, 30);
        int initialIron = _rig.ItemCount(ItemTypeEnum.Iron);
        Entity first = _rig.PlaceSite(new int2(20, 0));
        _rig.Until(() => _rig.ActiveDroneCount() > 0);
        Entity drone = _rig.Drones[0];
        _rig.Until(() => FirstRequirementDelivered(first) == 3 && Cargo(drone).Length == 3);
        int delivered = FirstRequirementDelivered(first);
        int cargo = Cargo(drone).Length;
        BuildingToolWorld.RequestRange(_entityManager, new int2(20, 0), new int2(20, 0));
        Entity second = _rig.PlaceSite(new int2(24, 0));
        Assert.IsFalse(_entityManager.Exists(first));
        Assert.AreEqual(delivered, WorldItemsAt(new int2(20, 0)).Length);

        Assert.AreEqual(cargo, Cargo(drone).Length);
        bool transferredOriginalCargo = false;
        for (int tick = 0; tick < 3000 && _entityManager.Exists(second); tick++)
        {
            _rig.Tick();
            if (_entityManager.Exists(second))
            {
                transferredOriginalCargo |= FirstRequirementDelivered(second) >= cargo;
            }
        }

        Assert.IsTrue(transferredOriginalCargo);
        Assert.IsFalse(_entityManager.Exists(second));
        Assert.AreNotEqual(Entity.Null, _rig.BuildingAt(new int2(24, 0), TestBuildingIds.Storage));
        _rig.Until(() => WorldItemsAt(new int2(20, 0)).Length == 0);

        Assert.AreEqual(initialIron - 6, _rig.ItemCount(ItemTypeEnum.Iron));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CancelAfterFinalDelivery_AutomaticallyRecoversEachReturnedItem(bool alsoRequestRecovery)
    {
        _rig.SeedTransport(1, 20);
        int initialIron = _rig.ItemCount(ItemTypeEnum.Iron);
        int2 position = new int2(20, 0);
        Entity site = _rig.PlaceSite(position);
        _rig.Until(() => FirstRequirementDelivered(site) == 3);
        Entity cancel = _entityManager.CreateEntity();
        _entityManager.AddComponentData(cancel, new CancelConstructionRequest(site));
        _rig.Tick();
        Assert.IsFalse(_entityManager.Exists(site));
        Assert.AreEqual(Entity.Null, _rig.BuildingAt(position, TestBuildingIds.Storage));
        Entity[] arrived = WorldItemsAt(position);
        Assert.AreEqual(3, arrived.Length);
        using (var tasks = _entityManager.CreateEntityQuery(typeof(DroneLogisticsTask)))
        using (var values = tasks.ToComponentDataArray<DroneLogisticsTask>(Allocator.Temp))
        {
            var recoveries = values.Where(task => task.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery).ToArray();
            CollectionAssert.AreEquivalent(arrived, recoveries.Select(task => task.Target).ToArray());
            Assert.IsTrue(recoveries.All(task => task.RecoveryReason == DroneRecoveryReasonEnum.ConstructionCancellation));
        }

        if (alsoRequestRecovery)
        {
            Entity request = DroneTaskRequestUtility.SubmitCreate(_entityManager,
                DroneLogisticsTaskKindEnum.WorldItemRecovery, arrived[0], ItemTypeEnum.Iron);
            _rig.Tick();
            Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(
                _entityManager, request, out var result));
            Assert.AreEqual(DroneTaskRequestStatusEnum.Existing, result.Status);
            Assert.AreEqual(arrived[0], _entityManager.GetComponentData<DroneLogisticsTask>(result.Task).Target);
        }

        _rig.Until(() => arrived.All(item => !_entityManager.Exists(item)) && _rig.ActiveDroneCount() == 0);
        using var storageQuery = _entityManager.CreateEntityQuery(typeof(StorageSlotElement));
        using var storages = storageQuery.ToEntityArray(Allocator.Temp);
        Assert.AreEqual(initialIron, storages.Sum(storage => _rig.StoredQuantity(storage, ItemTypeEnum.Iron)));
        Assert.AreEqual(initialIron, _rig.ItemCount(ItemTypeEnum.Iron));
    }

    [Test]
    public void LastStorageSpaceCompetition_RespectsCapacity_AndResumesAfterRealExport()
    {
        _rig.SeedTransport(2, 40);
        _entityManager.SetComponentData(_rig.Destination, new Storage(1));
        _entityManager.GetBuffer<StorageSlotElement>(_rig.Destination).Resize(1, NativeArrayOptions.ClearMemory);
        for (int i = 0; i < 95; i++)
        {
            Entities.CreateStoredItem(_rig.Destination, ItemTypeEnum.Iron);
        }

        int total = _rig.ItemCount(ItemTypeEnum.Iron);
        Entity import = SubmitTaskRequest(DroneLogisticsTaskKindEnum.StorageImport, _rig.Destination, 12);
        _rig.Until(() => _rig.StoredQuantity(_rig.Destination, ItemTypeEnum.Iron) == 100);
        Entity importRoot = ConsumeCreated(ref import);
        for (int i = 0; i < 20; i++)
        {
            _rig.Tick();
            Assert.AreEqual(100, _rig.StoredQuantity(_rig.Destination, ItemTypeEnum.Iron));
        }

        Entity export = SubmitTaskRequest(DroneLogisticsTaskKindEnum.StorageExport, _rig.Destination, 10);
        Entity exportRoot = Entity.Null;
        bool imported = false;
        bool exported = false;
        for (int tick = 0; tick < 3000; tick++)
        {
            _rig.Tick();
            Entity created = ConsumeCreated(ref export);
            if (created != Entity.Null)
            {
                exportRoot = created;
            }

            if (_entityManager.HasComponent<DroneTransportProgress>(importRoot))
            {
                imported |= _entityManager.GetComponentData<DroneTransportProgress>(importRoot).DeliveredQuantity == 12;
            }

            if (_entityManager.HasComponent<DroneTransportProgress>(exportRoot))
            {
                exported |= _entityManager.GetComponentData<DroneTransportProgress>(exportRoot).DeliveredQuantity == 10;
            }

            Assert.LessOrEqual(_rig.StoredQuantity(_rig.Destination, ItemTypeEnum.Iron), 100);
            Assert.AreEqual(total, _rig.ItemCount(ItemTypeEnum.Iron));
            if (imported && exported)
            {
                break;
            }
        }

        Assert.IsTrue(imported);
        Assert.IsTrue(exported);
        Assert.AreEqual(97, _rig.StoredQuantity(_rig.Destination, ItemTypeEnum.Iron));
    }

    [Test]
    public void TargetDemolitionDuringLoadedFlight_PreservesCargoAndUsesRealDemolitionConfirmation()
    {
        _rig.SeedTransport(2, 40);
        Entity import = SubmitTaskRequest(DroneLogisticsTaskKindEnum.StorageImport, _rig.Destination, 12);
        int initialIron = _rig.ItemCount(ItemTypeEnum.Iron);
        _rig.Until(() => _rig.Drones.Any(drone => Cargo(drone).Length > 0));
        ConsumeCreated(ref import);
        Entity carrier = _rig.Drones.First(drone => Cargo(drone).Length > 0);
        int cargo = Cargo(carrier).Length;
        float3 pickupPosition = _entityManager.GetComponentData<LocalTransform>(carrier).Position;
        _rig.Until(() => Cargo(carrier).Length > 0 && math.distance(pickupPosition, _entityManager.GetComponentData<LocalTransform>(carrier).Position) > 0.1f);
        Assert.Greater(math.distance(_entityManager.GetComponentData<LocalTransform>(carrier).Position, _entityManager.GetComponentData<LocalTransform>(_rig.Destination).Position), 0.1f);
        Entity demolish = SubmitTaskRequest(DroneLogisticsTaskKindEnum.BuildingDemolition, _rig.Destination, 0);
        for (int tick = 0; tick < 3000 && _entityManager.Exists(_rig.Destination); tick++)
        {
            _rig.Tick();
            ConsumeCreated(ref demolish);
            Assert.GreaterOrEqual(_rig.ItemCount(ItemTypeEnum.Iron), initialIron);
        }

        Assert.IsFalse(_entityManager.Exists(_rig.Destination));
        _rig.Until(() => Cargo(carrier).Length == 0);
        Assert.AreEqual(initialIron + 3, _rig.ItemCount(ItemTypeEnum.Iron));
    }

    [Test]
    public void ActualCraftingBeltDepositAndDroneTransport_AccountForConsumedOreAndProducedIron()
    {
        _rig.SeedTransport(1, 2);
        Entity crafter = _rig.Spawn(TestBuildingIds.Crafter, new int2(4, 4));
        _rig.Spawn(TestBuildingIds.Belt, new int2(4, 3), DirectionEnum.Down);
        _rig.Spawn(TestBuildingIds.Belt, new int2(4, 2), DirectionEnum.Down);
        _rig.Spawn(TestBuildingIds.Belt, new int2(4, 1), DirectionEnum.Down);
        Entity recipe = _entityManager.CreateEntity();
        _entityManager.AddComponentData(recipe, new ChangeCrafterRecipeRequest(crafter, 1));
        _rig.Tick();
        for (int i = 0; i < 8; i++)
        {
            Entities.CreateStoredItem(crafter, ItemTypeEnum.Iron_Ore);
        }

        Entity request = SubmitTaskRequest(DroneLogisticsTaskKindEnum.StorageImport, _rig.Destination, 8);
        bool sawBeltIron = false;
        for (int tick = 0; tick < 2000; tick++)
        {
            _rig.Tick();
            ConsumeCreated(ref request);
            using var moving = _entityManager.CreateEntityQuery(typeof(ItemIdentity), typeof(BeltMovementState));
            using var identities = moving.ToComponentDataArray<ItemIdentity>(Allocator.Temp);
            foreach (var identity in identities)
            {
                sawBeltIron |= identity.Type == ItemTypeEnum.Iron;
            }

            if (_rig.StoredQuantity(_rig.Destination, ItemTypeEnum.Iron) == 8)
            {
                break;
            }
        }

        Assert.IsTrue(sawBeltIron);
        Assert.AreEqual(0, _rig.ItemCount(ItemTypeEnum.Iron_Ore));
        Assert.AreEqual(8, _rig.ItemCount(ItemTypeEnum.Iron));
        Assert.AreEqual(8, _rig.StoredQuantity(_rig.Destination, ItemTypeEnum.Iron));
    }

    [Test]
    public void StationDemolition_RelocatesRealStoredActorsBeforeRemovingThePoweredStation()
    {
        _rig.SeedTransport(2, 40);
        Entity station = _rig.Spawn(TestBuildingIds.DroneStation, new int2(0, 4));
        int slot = _entityManager.GetComponentData<Storage>(station).SlotCount - 5;
        Entities.CreateStoredItem(station, ItemTypeEnum.Drone, slot);
        Entities.CreateStoredItem(station, ItemTypeEnum.Drone, slot);
        Entity request = SubmitTaskRequest(DroneLogisticsTaskKindEnum.BuildingDemolition, station, 0);
        for (int tick = 0; tick < 3000 && _entityManager.Exists(station); tick++)
        {
            _rig.Tick();
            ConsumeCreated(ref request);
        }
        Assert.IsFalse(_entityManager.Exists(station));
        Assert.AreEqual(4, _rig.ItemCount(ItemTypeEnum.Drone) + _rig.ActiveDroneCount());
        Assert.AreEqual(4, _rig.StoredQuantity(_rig.MainStation, ItemTypeEnum.Drone) + _rig.ActiveDroneCount());
    }

    private Entity[] WorldItemsAt(int2 position)
    {
        using var query = _entityManager.CreateEntityQuery(typeof(ItemIdentity), typeof(GridPosition));
        using var items = query.ToEntityArray(Allocator.Temp);
        return items.ToArray().Where(item => _entityManager.GetComponentData<GridPosition>(item).Value.Equals(position)).ToArray();
    }

    private Entity SubmitTaskRequest(DroneLogisticsTaskKindEnum kind, Entity target, int quantity) => DroneTaskRequestUtility.SubmitCreate(_entityManager, kind, target, kind == DroneLogisticsTaskKindEnum.BuildingDemolition ? ItemTypeEnum.None : ItemTypeEnum.Iron, quantity);
    private Entity ConsumeCreated(ref Entity request)
    {
        if (request == Entity.Null)
        {
            return Entity.Null;
        }

        if (!RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, request, out var result))
        {
            return Entity.Null;
        }

        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, result.Status);
        request = Entity.Null;
        return result.Task;
    }

    private int FirstRequirementDelivered(Entity site) => _entityManager.Exists(site) ? _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(site)[0].DeliveredQuantity : -1;
    private ItemTypeEnum[] Cargo(Entity drone) => InventoryTestUtility.Types(_entityManager, drone);
    private ItemTypeEnum[] Stored(Entity owner) => InventoryTestUtility.Types(_entityManager, owner);
}
