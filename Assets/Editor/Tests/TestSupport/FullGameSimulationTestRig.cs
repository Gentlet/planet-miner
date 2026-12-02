using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace PlanetMiner.Tests
{
    /// <summary>Fixture가 준비한 입력으로 제품 GameSimulation의 실제 시스템/정렬/공개 경계를 실행한다. 운송 시험값은 SeedTransport가 적용한다.</summary>
    public sealed class FullGameSimulationTestRig
    {
        private readonly World _world;
        private readonly EntityManager _manager;
        private readonly TestEntityFactory _entities;
        private readonly GameSimulationGroup _simulation;
        private readonly WorldInvariantValidationSystem _invariants;
        private double _elapsed;
        public int TickCount { get; private set; }
        public int SystemCount { get; }
        public double LastTickMilliseconds { get; private set; }
        public Entity MainStation { get; private set; }
        public Entity Source { get; private set; }
        public Entity Destination { get; private set; }
        public int InitialDroneCount { get; private set; }
        public Entity[] Drones
        {
            get
            {
                using var query = _manager.CreateEntityQuery(typeof(DroneWorker));
                using var entities = query.ToEntityArray(Allocator.Temp);
                return entities.ToArray();
            }
        }
        public List<Entity> Generators { get; } = new List<Entity>();

        public FullGameSimulationTestRig(World world, TestEntityFactory entities)
        {
            _world = world;
            _manager = world.EntityManager;
            _entities = entities;
            _simulation = new TestSimulationDriver(world).CreateFullPipeline(out int systemCount);
            SystemCount = systemCount;
            _invariants = world.GetExistingSystemManaged<WorldInvariantValidationSystem>();
            _invariants.SetLogDirectory(System.IO.Path.Combine("Logs", "Task920", Guid.NewGuid().ToString("N")));
            _invariants.CheckIntervalFrames = 1;
            Tick();
        }

        // 운송 시나리오 전용 시험값이다. 연구/시작 설정 등의 공통 준비에서는 기존 값을 덮어쓰지 않는다.
        private void ConfigureTransportScenario()
        {
            using (var query = _manager.CreateEntityQuery(typeof(ItemRegistry)))
            {
                var items = _manager.GetBuffer<ItemConfigElement>(query.GetSingletonEntity());
                for (int i = 0; i < items.Length; i++)
                {
                    if (items[i].ItemType == ItemTypeEnum.Drone)
                    {
                        items[i] = new ItemConfigElement(ItemTypeEnum.Drone, 50, items[i].ItemId);
                    }
                }
            }

            using (var query = _manager.CreateEntityQuery(typeof(BuildingConfig)))
            {
                var configs = _manager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity());
                for (int i = 0; i < configs.Length; i++)
                {
                    var config = configs[i];
                    if (config.DroneStation.IsPresent)
                    {
                        config.DroneStation.RangeInChunks = 2;
                    }

                    if (config.Placement.BootstrapOnly)
                    {
                        config.Power.Grid = TestEntityFactory.Power(connectionRange: 32).Grid;
                    }

                    if (config.Power.Grid.IsPresent)
                    {
                        config.Power.Grid = TestEntityFactory.Power(supplyRange: 32, connectionRange: 32).Grid;
                    }

                    configs[i] = config;
                }

                var materials = _manager.GetBuffer<BuildingConstructionMaterialElement>(query.GetSingletonEntity());
                bool hasStorageCost = false;
                foreach (var material in materials)
                {
                    if (material.BuildingId == TestBuildingIds.Storage && material.ItemType == ItemTypeEnum.Iron)
                    {
                        hasStorageCost = true;
                        break;
                    }
                }
                if (!hasStorageCost)
                {
                    materials.Add(new BuildingConstructionMaterialElement(TestBuildingIds.Storage, ItemTypeEnum.Iron, 3));
                }
            }
        }

        public void SeedTransport(int droneCount, int itemCount, bool sustainedLoad = false)
        {
            ConfigureTransportScenario();
            if (sustainedLoad)
            {
                using var query = _manager.CreateEntityQuery(typeof(BuildingConfig));
                var configs = _manager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity());
                for (int i = 0; i < configs.Length; i++)
                {
                    var config = configs[i];
                    if (!config.DroneStation.IsPresent)
                    {
                        continue;
                    }

                    config.Footprint = new int2(1, 1);
                    config.ItemStorage.Slots = droneCount;
                    configs[i] = config;
                }
            }

            MainStation = Spawn(TestBuildingIds.MainFacility, int2.zero);
            if (sustainedLoad)
            {
                Spawn(TestBuildingIds.DroneStation, new int2(4, -1));
                Spawn(TestBuildingIds.DroneStation, new int2(12, -1));
            }
            else
            {
                int stationCount = math.max(2, (droneCount + 19) / 20);
                for (int i = 1; i < stationCount; i++)
                {
                    int2 position = i % 2 == 0 ? new int2(0, i * 4) : new int2(11, (i - 1) * 4 + 1);
                    Spawn(TestBuildingIds.DroneStation, position);
                }
            }

            Spawn(TestBuildingIds.PowerPole, new int2(-2, 1));
            int generatorCount = (droneCount + 19) / 20;
            int fuelCount = droneCount;
            for (int i = 0; i < generatorCount; i++)
            {
                Entity generator = Spawn(TestBuildingIds.CoalGenerator, new int2(-6, i * 4));
                Generators.Add(generator);
                for (int fuel = i; fuel < fuelCount; fuel += generatorCount)
                {
                    _entities.CreateStoredItem(generator, ItemTypeEnum.Coal, 0);
                }
            }

            Source = Spawn(TestBuildingIds.Storage, new int2(4, 0));
            Destination = Spawn(TestBuildingIds.Storage, new int2(12, 0));
            InitialDroneCount = droneCount;
            int firstDroneSlot = _manager.GetComponentData<Storage>(MainStation).SlotCount - _manager.GetComponentData<DroneStationStorage>(MainStation).DedicatedSlotCount;
            for (int i = 0; i < droneCount; i++)
            {
                _entities.CreateStoredItem(MainStation, ItemTypeEnum.Drone, firstDroneSlot + i / 50);
            }

            int payloadCount = itemCount - droneCount - fuelCount;
            for (int i = 0; i < payloadCount; i++)
            {
                _entities.CreateStoredItem(Source, ItemTypeEnum.Iron, i / 100);
            }

            Tick();
        }

        public Entity Spawn(int type, int2 position, DirectionEnum direction = DirectionEnum.Up)
        {
            BuildingPlacementRequestUtility.SubmitSpawn(_manager, new SpawnBuildingRequest(type, position, direction));
            Tick();
            using var query = _manager.CreateEntityQuery(typeof(BuildingIdentity), typeof(GridPosition));
            using var buildings = query.ToEntityArray(Allocator.Temp);
            foreach (Entity building in buildings)
            {
                if (_manager.GetComponentData<BuildingIdentity>(building).BuildingId == type && _manager.GetComponentData<GridPosition>(building).Value.Equals(position))
                {
                    return building;
                }
            }

            Assert.Fail("Completed building was not created: " + type + " at " + position);
            return Entity.Null;
        }

        public void Tick()
        {
            _elapsed += 0.1;
            _world.SetTime(new Unity.Core.TimeData(_elapsed, 0.1f));
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            _simulation.Update();
            _manager.CompleteAllTrackedJobs();
            LastTickMilliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            using var fatal = _manager.CreateEntityQuery(typeof(SimulationFatalError));
            Assert.IsTrue(fatal.IsEmptyIgnoreFilter, "Simulation Fatal at tick " + TickCount);
            Assert.AreEqual(0, _invariants.TotalViolationCount, "World invariant at tick " + TickCount);
            DronePublishedInvariantAssertions.AssertValid(_manager);
            TickCount++;
        }

        public int StoredQuantity(Entity owner, ItemTypeEnum type) => InventoryTestUtility.Count(_manager, owner, type);

        public int ItemCount(ItemTypeEnum type)
        {
            int count = 0;
            using (var query = _manager.CreateEntityQuery(typeof(ItemIdentity)))
            using (var items = query.ToComponentDataArray<ItemIdentity>(Allocator.Temp))
            {
                foreach (var item in items) if (item.Type == type) count++;
            }
            using (var query = _manager.CreateEntityQuery(typeof(StorageSlotElement)))
            using (var owners = query.ToEntityArray(Allocator.Temp))
            {
                foreach (var owner in owners) count += StoredQuantity(owner, type);
            }
            using (var query = _manager.CreateEntityQuery(typeof(ProductSlotElement)))
            using (var owners = query.ToEntityArray(Allocator.Temp))
            {
                foreach (var owner in owners)
                    foreach (var output in _manager.GetBuffer<ProductSlotElement>(owner, true))
                        if (output.ItemType == type) count += output.Quantity;
            }
            using (var query = _manager.CreateEntityQuery(typeof(DroneCargoState)))
            using (var owners = query.ToEntityArray(Allocator.Temp))
            {
                foreach (var owner in owners) count += StoredQuantity(owner, type);
            }
            using (var query = _manager.CreateEntityQuery(typeof(ConstructionSite), typeof(ConstructionMaterialRequirementElement)))
            using (var owners = query.ToEntityArray(Allocator.Temp))
            {
                foreach (var owner in owners) count += StoredQuantity(owner, type);
            }
            return count;
        }

        public int ActiveDroneCount()
        {
            using var query = _manager.CreateEntityQuery(typeof(DroneWorker));
            return query.CalculateEntityCount();
        }

        public double AvailableFuelEnergy()
        {
            double energy = 0;
            using var query = _manager.CreateEntityQuery(typeof(BuildingConfig));
            var configs = _manager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity(), true);
            foreach (Entity generator in Generators)
            {
                var type = _manager.GetComponentData<BuildingIdentity>(generator);
                Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(configs, type.BuildingId, out var config));
                energy += _manager.GetComponentData<FuelEnergyState>(generator).RemainingEnergy;
                foreach (var fuel in config.Power.Generation.FuelStorage.Fuels)
                    energy += StoredQuantity(generator, fuel.ItemType) * fuel.EnergyPerItem;
            }

            return energy;
        }

        public double AllocatedFuelEnergyThisTick()
        {
            double energy = 0;
            foreach (Entity generator in Generators)
            {
                energy += _manager.GetComponentData<PowerGeneratorSupplyPlan>(generator).AllocatedEnergy;
            }

            return energy;
        }

        public Entity BuildingAt(int2 position, int type)
        {
            using var query = _manager.CreateEntityQuery(typeof(BuildingIdentity), typeof(GridPosition));
            using var entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity entity in entities)
            {
                if (_manager.GetComponentData<BuildingIdentity>(entity).BuildingId == type && _manager.GetComponentData<GridPosition>(entity).Value.Equals(position))
                {
                    return entity;
                }
            }

            return Entity.Null;
        }

        public Entity SiteAt(int2 position)
        {
            using var query = _manager.CreateEntityQuery(typeof(ConstructionSite), typeof(GridPosition));
            using var entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity entity in entities)
            {
                if (_manager.GetComponentData<GridPosition>(entity).Value.Equals(position))
                    return entity;
            }
            return Entity.Null;
        }

        public Entity PlaceSite(int2 position)
        {
            BuildingPlacementRequestUtility.Submit(_manager, new BuildingPlacementRequest(), new[] { new PlacementRequestCandidateElement(TestBuildingIds.Storage, new int2(1, 1), position) });
            Tick();
            Entity site = SiteAt(position);
            Assert.AreNotEqual(Entity.Null, site);
            return site;
        }

        public void SetStorageConstructionCost(int quantity)
        {
            using var query = _manager.CreateEntityQuery(typeof(BuildingConfig));
            var rows = _manager.GetBuffer<BuildingConstructionMaterialElement>(query.GetSingletonEntity());
            bool updated = false;
            for (int i = 0; i < rows.Length; i++)
            {
                if (rows[i].BuildingId == TestBuildingIds.Storage && rows[i].ItemType == ItemTypeEnum.Iron)
                {
                    var row = rows[i];
                    row.Quantity = quantity;
                    rows[i] = row;
                    updated = true;
                }
            }
            if (!updated)
            {
                rows.Add(new BuildingConstructionMaterialElement(TestBuildingIds.Storage, ItemTypeEnum.Iron, quantity));
            }
        }

        public void Until(Func<bool> condition, int maximumTicks = 3000)
        {
            for (int i = 0; i < maximumTicks; i++)
            {
                if (condition())
                {
                    return;
                }

                Tick();
            }

            Assert.IsTrue(condition(), "Integrated flow did not reach its completion condition");
        }

        public void AssertSettled()
        {
            Assert.AreEqual(0, ActiveDroneCount());
            Assert.AreEqual(InitialDroneCount, ItemCount(ItemTypeEnum.Drone));
            using var assignments = _manager.CreateEntityQuery(typeof(DroneTaskAssignment));
            using var transport = _manager.CreateEntityQuery(typeof(DroneTransportReservation));
            using var supply = _manager.CreateEntityQuery(typeof(ConstructionSupplyReservation));
            using var roots = _manager.CreateEntityQuery(typeof(DroneLogisticsTask));
            Assert.AreEqual(0, assignments.CalculateEntityCount(), "Assignment leak after drain");
            Assert.AreEqual(0, transport.CalculateEntityCount(), "Transport claim leak after drain");
            Assert.AreEqual(0, supply.CalculateEntityCount(), "Site claim leak after drain");
            Assert.AreEqual(0, roots.CalculateEntityCount(), "Task leak after drain");
        }
    }
}
