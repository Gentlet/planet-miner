using System.Collections.Generic;
using NUnit.Framework;
using Unity.Entities;

namespace PlanetMiner.Tests
{
    /// <summary>
    /// 역할·목적: NUnit ECS 사례마다 독립 World와 EntityManager/엔티티 Factory/실행 Driver를 제공한다.
    /// 준비·수명: NUnit SetUp이 World를 생성하고 TearDown이 Dispose하여 시스템·엔티티·NativeContainer 수명을 종료한다.
    /// 이용: 하위 사례가 시스템/입력만 추가한다. Ready helper는 선택 phase의 전제이며 제품 DB 시작 검증 통과를 뜻하지 않는다.
    /// </summary>
    public abstract class EcsWorldTestFixture
    {
        protected World _world;
        protected EntityManager _entityManager;
        protected TestEntityFactory Entities;
        protected TestSimulationDriver Simulation;

        protected void EnsureItemConfig()
        {
            using var query = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
            if (query.IsEmptyIgnoreFilter)
            {
                Assert.AreNotEqual(Entity.Null, ItemConfigInitSystem.InitializeItemRegistry(_entityManager));
            }
        }

        protected void SetItemStackLimits(int maximum)
        {
            EnsureItemConfig();
            using var query = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
            var items = _entityManager.GetBuffer<ItemConfigElement>(query.GetSingletonEntity());
            for (int i = 1; i < items.Length; i++)
            {
                var item = items[i];
                item.MaxStack = maximum;
                items[i] = item;
            }
        }

        protected IReadOnlyDictionary<int, ItemTypeEnum> RegisteredItemIds()
        {
            EnsureItemConfig();
            return ItemConfigInitSystem.ReadRegisteredItemIds(_entityManager);
        }

        protected void PrepareProductFluidDefinitions()
        {
            _world.GetOrCreateSystemManaged<FluidConfigInitializationSystem>().Update();
        }

        protected void CreateGameplayPrefabDatabases()
        {
            // 선택 phase의 Instantiate에 필요한 DB/Ready 전제만 준비하며 제품 시작 검증을 실행하지 않는다.
            TestPrefabDatabaseFactory.CreateBuildings(_entityManager);
            TestPrefabDatabaseFactory.CreateItems(_entityManager);
            // 선택한 Phase만 실행하는 격리 테스트의 입력 전제. 시작 검증은 별도 통합 테스트에서 실행한다.
            _entityManager.CreateEntity(typeof(PrefabDatabaseReady));
        }

        /// <summary>
        /// 전체 흐름 검증의 명시적 입력을 준비한다. SetUp에서 자동 호출하지 않아 준비 실패를 검사하는 격리 사례는 빈 World를 유지한다.
        /// 기존 설정값은 Factory 계약대로 보존하고, 운송용 용량/범위 덮어쓰기는 SeedTransport에 한정한다.
        /// </summary>
        protected FullGameSimulationTestRig CreateFullGameSimulation(params int[] additionalBuildingTypes)
        {
            using (var buildings = _entityManager.CreateEntityQuery(typeof(BuildingPrefabDatabase)))
            {
                if (buildings.IsEmptyIgnoreFilter)
                {
                    TestPrefabDatabaseFactory.CreateBuildings(_entityManager);
                }
            }
            using (var items = _entityManager.CreateEntityQuery(typeof(ItemPrefabDatabase)))
            {
                if (items.IsEmptyIgnoreFilter)
                {
                    TestPrefabDatabaseFactory.CreateItems(_entityManager);
                }
            }
            using (var resources = _entityManager.CreateEntityQuery(typeof(ResourcePrefabDatabase)))
            {
                if (resources.IsEmptyIgnoreFilter)
                {
                    TestPrefabDatabaseFactory.CreateResources(_entityManager);
                }
            }
            using (var drones = _entityManager.CreateEntityQuery(typeof(DronePrefabDatabase)))
            {
                if (drones.IsEmptyIgnoreFilter)
                {
                    TestPrefabDatabaseFactory.CreateDrones(_entityManager);
                }
            }
            using (var ready = _entityManager.CreateEntityQuery(typeof(PrefabDatabaseReady)))
            {
                if (ready.IsEmptyIgnoreFilter)
                {
                    _entityManager.CreateEntity(typeof(PrefabDatabaseReady));
                }
            }
            Entities.PrepareSimulationConfiguration();
            Entities.PrepareBuildingConfiguration(TestBuildingIds.MainFacility, TestBuildingIds.DroneStation,
                TestBuildingIds.PowerPole, TestBuildingIds.CoalGenerator, TestBuildingIds.Splitter, TestBuildingIds.Merger);
            Entities.PrepareBuildingConfiguration(additionalBuildingTypes);
            Assert.IsTrue(DroneConfigInitializationSystem.Initialize(_entityManager));
            return new FullGameSimulationTestRig(_world, Entities);
        }

        [SetUp]
        public virtual void SetUp()
        {
            _world = new World(GetType().Name);
            _entityManager = _world.EntityManager;
            Entities = new TestEntityFactory(_entityManager);
            Simulation = new TestSimulationDriver(_world);
        }

        [TearDown]
        public virtual void TearDown()
        {
            if (_world != null && _world.IsCreated)
            {
                _world.Dispose();
                _world = null;
                _entityManager = default;
                Entities = null;
                Simulation = null;
            }
        }
    }
}
