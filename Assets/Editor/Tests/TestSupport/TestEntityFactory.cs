using Unity.Entities;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Transforms;

namespace PlanetMiner.Tests
{
    public static class TestBuildingIds
    {
        public const int Belt = 11000001;
        public const int Miner = 11000002;
        public const int Crafter = 11000003;
        public const int Storage = 11000004;
        public const int PowerPole = 11000005;
        public const int Splitter = 11000006;
        public const int Merger = 11000007;
        public const int CoalGenerator = 11000008;
        public const int DroneStation = 11000009;
        public const int ResearchBuilding = 11000010;
        public const int MainFacility = 11000011;

        public const int AlternateBelt = 11002001;
        public const int EfficientMiner = 11001002;
        public const int AlternateStorage = 11001004;
        public const int WideSupplyPole = 11001005;
        public const int AlternateSplitter = 11001006;
        public const int HighOutputGenerator = 11001008;
        public const int Unregistered = 11009999;

        public static readonly int[] FixtureBuildingIds =
        {
            TestBuildingIds.Storage, TestBuildingIds.Miner, TestBuildingIds.Crafter, TestBuildingIds.PowerPole,
            TestBuildingIds.CoalGenerator, TestBuildingIds.ResearchBuilding, TestBuildingIds.MainFacility,
            TestBuildingIds.DroneStation, TestBuildingIds.Splitter, TestBuildingIds.Merger, TestBuildingIds.Belt
        };
    }

    /// <summary>
    /// 역할·목적: 테스트 자원/벨트/보관품/건물의 공통 컴포넌트 구성을 직접 준비한다.
    /// 호출·입출력: 테스트 EntityManager와 위치/종류/수량으로 엔티티를 즉시 생성하여 반환하고 Owner/버퍼·enable 상태를 맞춘다.
    /// 수명·범위: 엔티티는 호출 테스트 World가 해제한다. 제품 Authoring/요청/생성 phase를 실행하는 Factory는 아니다.
    /// </summary>
    public sealed class TestEntityFactory
    {
        private readonly EntityManager _entityManager;

        public TestEntityFactory(EntityManager entityManager)
        {
            _entityManager = entityManager;
        }

        /// <summary>레시피/입출고만 다루는 격리 사례의 명시적 해금 입력이다. 연구 보상/잠금 검증에서는 호출하지 않는다.</summary>
        public void AllowAllConfiguredRecipes()
        {
            using var query = _entityManager.CreateEntityQuery(typeof(RecipeRegistry));
            var recipes = _entityManager.GetBuffer<RecipeConfigElement>(query.GetSingletonEntity());
            for (int i = 0; i < recipes.Length; i++)
            {
                var recipe = recipes[i];
                recipe.IsUnlocked = true;
                recipes[i] = recipe;
            }
        }

        /// <summary>격리 사례가 지정한 종류의 최소 생성 설정을 준비한다. 제품 전체 파일 검증을 실행하지 않는다.</summary>
        public void PrepareBuildingConfiguration(params int[] types)
        {
            using var query = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
            Entity entity = query.IsEmptyIgnoreFilter
                ? _entityManager.CreateEntity(typeof(BuildingConfig))
                : query.GetSingletonEntity();
            if (!_entityManager.HasComponent<ResearchStatBonuses>(entity))
            {
                _entityManager.AddComponent<ResearchStatBonuses>(entity);
            }
            if (!_entityManager.HasBuffer<BuildingConfigElement>(entity))
                _entityManager.AddBuffer<BuildingConfigElement>(entity);
            if (!_entityManager.HasBuffer<BuildingConstructionMaterialElement>(entity))
                _entityManager.AddBuffer<BuildingConstructionMaterialElement>(entity);

            var configs = _entityManager.GetBuffer<BuildingConfigElement>(entity);
            foreach (int buildingId in types)
            {
                if (BuildingConfigLookupUtility.TryGetConfig(configs, buildingId, out _))
                    continue;
                configs.Add(BuildingDefinition(buildingId, buildingId.ToString(), buildingId == TestBuildingIds.Belt ? 2f : 1f, 20, true,
                    footprint: GetFixtureBuildingFootprint(buildingId), power: GetFixtureBuildingPower(buildingId),
                    droneStationStorageCapacity: buildingId is TestBuildingIds.MainFacility or TestBuildingIds.DroneStation ? 5 : 0));
            }
        }

        public static BuildingConfigElement BuildingDefinition(int fixtureId, FixedString128Bytes displayName,
            float speed, int storageCapacity, bool isUnlocked, int requiredResearch = 0, int2 footprint = default,
            BuildingPowerConfig power = default, int droneStationRangeInChunks = 0, int droneStationStorageCapacity = 0,
            int buildingId = 0)
        {
            var config = new BuildingConfigElement
            {
                BuildingId = buildingId == 0 ? fixtureId : buildingId,
                DisplayName = displayName, IsUnlocked = isUnlocked,
                RequiredResearch = requiredResearch, Footprint = footprint, Power = power
            };
            switch (fixtureId)
            {
                case TestBuildingIds.Belt: config.BeltTransport = new BuildingSpeedConfig(speed); break;
                case TestBuildingIds.Miner: config.Mining = new BuildingSpeedConfig(speed); break;
                case TestBuildingIds.Crafter:
                    config.Crafting = new BuildingSpeedConfig(speed);
                    config.Fluid = new BuildingFluidConfig { Role = FluidBuildingRole.Crafter, InputPerSecond = 4, OutputPerSecond = 4 };
                    break;
                case TestBuildingIds.ResearchBuilding: config.Research = new BuildingSpeedConfig(speed); break;
                case TestBuildingIds.Splitter: config.BeltRouting = BeltRoutingMode.Split; break;
                case TestBuildingIds.Merger: config.BeltRouting = BeltRoutingMode.Merge; break;
                case TestBuildingIds.MainFacility:
                    config.Placement = new BuildingPlacementConfig { BootstrapOnly = true, Indestructible = true };
                    break;
            }
            if (fixtureId is TestBuildingIds.Storage or TestBuildingIds.MainFacility or TestBuildingIds.DroneStation)
            {
                config.ItemStorage = new BuildingItemStorageConfig
                {
                    IsPresent = true, Slots = storageCapacity, FilterEditable = fixtureId == TestBuildingIds.Storage
                };
            }
            if (fixtureId is TestBuildingIds.MainFacility or TestBuildingIds.DroneStation)
            {
                config.DroneStation = new BuildingDroneStationConfig
                {
                    IsPresent = true, RangeInChunks = math.max(0, droneStationRangeInChunks), DroneSlots = droneStationStorageCapacity
                };
                config.DroneCharging = true;
            }
            if (config.Power.Generation.FuelStorage.IsPresent)
                config.Power.Generation.FuelStorage.Slots = storageCapacity;
            return config;
        }

        public static BuildingPowerConfig Power(int? supplyRange = null, int? connectionRange = null,
            float? maximumGeneration = null, float? maximumConsumption = null, float? coalEnergyPerItem = null)
        {
            var power = new BuildingPowerConfig
            {
                Grid = new BuildingPowerGridConfig { IsPresent = supplyRange.HasValue || connectionRange.HasValue,
                    SupplyRange = supplyRange ?? 0, ConnectionRange = connectionRange ?? 0 },
                Work = new BuildingWorkPowerConfig { IsPresent = maximumConsumption.HasValue, MaximumConsumption = maximumConsumption ?? 0 },
                Generation = new BuildingGenerationConfig { IsPresent = maximumGeneration.HasValue, MaximumGeneration = maximumGeneration ?? 0 }
            };
            if (coalEnergyPerItem.HasValue)
            {
                power.Generation.FuelStorage.IsPresent = true;
                power.Generation.FuelStorage.BeltOutput = true;
                power.Generation.FuelStorage.Fuels.Add(new BuildingFuelConfig(ItemIndex.Coal, coalEnergyPerItem.Value));
            }
            return power;
        }

        /// <summary>격리 픽스처의 식별과 범용 보관/정박 자격을 구성한다. 실물 버퍼와 생산 상태는 사례가 준비한다.</summary>
        public static void SetBuildingIdentity(EntityManager manager, Entity entity, int buildingId)
        {
            if (buildingId <= 0)
            {
                if (manager.HasComponent<BuildingIdentity>(entity))
                    manager.RemoveComponent<BuildingIdentity>(entity);
                return;
            }
            if (manager.HasComponent<BuildingIdentity>(entity))
                manager.SetComponentData(entity, new BuildingIdentity(buildingId));
            else
                manager.AddComponentData(entity, new BuildingIdentity(buildingId));
            if (buildingId is TestBuildingIds.Storage or TestBuildingIds.MainFacility or TestBuildingIds.DroneStation)
                manager.AddComponent<GeneralItemStorage>(entity);
            if (buildingId == TestBuildingIds.Storage)
                manager.AddComponent<EditableStorageFilter>(entity);
            if (buildingId is TestBuildingIds.MainFacility or TestBuildingIds.DroneStation)
                manager.AddComponent<DroneStation>(entity);
            if (buildingId == TestBuildingIds.MainFacility)
                manager.AddComponent<IndestructibleBuilding>(entity);
        }

        /// <summary>격리 fixture의 명시적 전력 능력. 제품 로더의 값 보충 경로가 아니다.</summary>
        public static BuildingPowerConfig GetFixtureBuildingPower(int type)
        {
            return type switch
            {
                TestBuildingIds.PowerPole => TestEntityFactory.Power(supplyRange: 5, connectionRange: 8),
                TestBuildingIds.MainFacility => TestEntityFactory.Power(supplyRange: 0, connectionRange: 8, maximumGeneration: 40f),
                TestBuildingIds.CoalGenerator => TestEntityFactory.Power(maximumGeneration: 100f, coalEnergyPerItem: 600f),
                TestBuildingIds.Miner => TestEntityFactory.Power(maximumConsumption: 10f),
                TestBuildingIds.Crafter or TestBuildingIds.ResearchBuilding => TestEntityFactory.Power(maximumConsumption: 20f),
                _ => default
            };
        }

        /// <summary>격리 fixture의 명시적 크기다. 제품 Spawn/Init의 기본값 경로가 아니다.</summary>
        public static int2 GetFixtureBuildingFootprint(int type)
        {
            return type switch
            {
                TestBuildingIds.Belt or TestBuildingIds.Splitter or TestBuildingIds.Merger or
                TestBuildingIds.PowerPole or TestBuildingIds.Storage => new int2(1, 1),
                TestBuildingIds.Miner or TestBuildingIds.Crafter => new int2(2, 2),
                TestBuildingIds.CoalGenerator or TestBuildingIds.DroneStation or TestBuildingIds.ResearchBuilding or
                TestBuildingIds.MainFacility => new int2(3, 3),
                _ => throw new System.ArgumentOutOfRangeException(nameof(type))
            };
        }

        /// <summary>비정사각형 사례가 요청/현장과 같은 설정 크기를 명시한다.</summary>
        public void SetBuildingFootprint(int type, int2 footprint)
        {
            PrepareBuildingConfiguration(type);
            using var query = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
            var configs = _entityManager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity());
            for (int i = 0; i < configs.Length; i++)
            {
                if (configs[i].BuildingId != type)
                    continue;
                var config = configs[i];
                config.Footprint = footprint;
                configs[i] = config;
                return;
            }
        }

        /// <summary>선택 시스템 그룹의 공개 설정 전제만 직접 준비한다. DB Ready와 제품 Init 검증은 대신하지 않는다.</summary>
        public void PrepareSimulationConfiguration()
        {
            PrepareBuildingConfiguration(TestBuildingIds.Belt, TestBuildingIds.Miner,
                TestBuildingIds.Crafter, TestBuildingIds.Storage);

            using var items = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
            if (items.IsEmptyIgnoreFilter)
            {
                Entity entity = _entityManager.CreateEntity(typeof(ItemRegistry), typeof(ItemConfigElement));
                var buffer = _entityManager.GetBuffer<ItemConfigElement>(entity);
                // 격리 구성의 명시적 데이터다. 제품 Init의 기본값/파일 로드를 대신 호출하지 않는다.
                buffer.Add(new ItemConfigElement(ItemIndex.None, 0, 0));
                buffer.Add(new ItemConfigElement(ItemIndex.Iron_Ore, 50, 12000001));
                buffer.Add(new ItemConfigElement(ItemIndex.Copper_Ore, 50, 12000002));
                buffer.Add(new ItemConfigElement(ItemIndex.Coal, 50, 12000003));
                buffer.Add(new ItemConfigElement(ItemIndex.Stone, 50, 12000004));
                buffer.Add(new ItemConfigElement(ItemIndex.Iron, 100, 12000005));
                buffer.Add(new ItemConfigElement(ItemIndex.Copper, 100, 12000006));
                buffer.Add(new ItemConfigElement(ItemIndex.Iron_Stick, 100, 12000007));
                buffer.Add(new ItemConfigElement(ItemIndex.Copper_Stick, 100, 12000008));
                buffer.Add(new ItemConfigElement(ItemIndex.Drone, 1, 12000009));
            }

            using var recipes = _entityManager.CreateEntityQuery(typeof(RecipeRegistry));
            if (recipes.IsEmptyIgnoreFilter)
            {
                Entity entity = _entityManager.CreateEntity(typeof(RecipeRegistry), typeof(RecipeConfigElement),
                    typeof(RecipeIngredientElement), typeof(RecipeOutputElement));
                _entityManager.GetBuffer<RecipeConfigElement>(entity).Add(new RecipeConfigElement
                {
                    Id = 1, BuildingId = TestBuildingIds.Crafter, CraftTime = 1f, IngredientCount = 1, OutputCount = 1, IsUnlocked = true
                });
                _entityManager.GetBuffer<RecipeIngredientElement>(entity).Add(new RecipeIngredientElement(ItemIndex.Iron_Ore, 1));
                _entityManager.GetBuffer<RecipeOutputElement>(entity).Add(new RecipeOutputElement(ItemIndex.Iron, 1));
            }

            using var world = _entityManager.CreateEntityQuery(typeof(ResourceGenerationSettings));
            Entity worldEntity = world.IsEmptyIgnoreFilter
                ? _entityManager.CreateEntity(typeof(ResourceGenerationSettings))
                : world.GetSingletonEntity();
            if (!_entityManager.HasBuffer<ResourceGenerationConfigElement>(worldEntity))
                _entityManager.AddBuffer<ResourceGenerationConfigElement>(worldEntity).Add(
                    new ResourceGenerationConfigElement(ItemIndex.Iron_Ore, 1f, 1, 1, 1f, 1, 1));
            if (!_entityManager.HasComponent<FloorGenerationSettings>(worldEntity))
                _entityManager.AddComponentData(worldEntity, new FloorGenerationSettings
                {
                    GeneratorVersion = WorldGeneratorVersions.Current,
                    BiomeRegionSizeInChunks = 1, TransitionWidthInChunks = 1,
                    BoundaryNoiseScaleInCells = 1f, NearBiomePreferenceExponent = 1f, TransitionVariantCount = 1
                });
            if (!_entityManager.HasBuffer<FloorBiomeElement>(worldEntity))
                _entityManager.AddBuffer<FloorBiomeElement>(worldEntity).Add(new FloorBiomeElement
                {
                    Id = 15000001, SelectionWeight = 1f, VariantStart = 1, VariantCount = 1
                });
            if (!_entityManager.HasBuffer<FloorVariantElement>(worldEntity))
            {
                var variants = _entityManager.AddBuffer<FloorVariantElement>(worldEntity);
                variants.Add(new FloorVariantElement { SpriteResourcePath = "fixture", Weight = 1f });
                variants.Add(new FloorVariantElement { SpriteResourcePath = "fixture", Weight = 1f });
            }
        }

        public void PrepareConstructionConfiguration()
        {
            using var query = _entityManager.CreateEntityQuery(typeof(ConstructionSite));
            using var sites = query.ToComponentDataArray<ConstructionSite>(Allocator.Temp);
            var buildingIds = new System.Collections.Generic.HashSet<int>();
            foreach (var site in sites)
            {
                if (System.Array.IndexOf(TestBuildingIds.FixtureBuildingIds, site.TargetBuildingId) >= 0)
                    buildingIds.Add(site.TargetBuildingId);
            }
            var required = new int[buildingIds.Count];
            buildingIds.CopyTo(required);
            PrepareBuildingConfiguration(required);
        }

        public Entity CreateResourceNode(
            int2 position,
            ItemIndex resourceType,
            int amount)
        {
            var entity = _entityManager.CreateEntity(
                typeof(ResourceNode),
                typeof(GridPosition));

            _entityManager.SetComponentData(entity, new ResourceNode(resourceType, amount));
            _entityManager.SetComponentData(entity, new GridPosition(position));
            return entity;
        }

        public Entity CreateBelt(
            int2 position,
            DirectionEnum direction,
            float speed = 2.0f)
        {
            PrepareBuildingConfiguration(TestBuildingIds.Belt);
            var entity = _entityManager.CreateEntity(
                typeof(GridPosition),
                typeof(Direction),
                typeof(BeltComponent));

            _entityManager.SetComponentData(entity, new GridPosition(position));
            _entityManager.SetComponentData(entity, new Direction(direction));
            _entityManager.SetComponentData(entity, new BeltComponent(speed));
            return entity;
        }

        /// <summary>
        /// 벨트 위 WorldItem의 공통 테스트 구성을 생성.
        /// 실제 Item lifecycle에 가까운 이동/입고/소유권 관련 컴포넌트를 함께 보유하며,
        /// 이동 상태만 활성화하고 일회성 요청/입고 Decision은 비활성 상태로 시작.
        /// </summary>
        public Entity CreateBeltItem(
            int2 position,
            DirectionEnum direction,
            float progress,
            float plannedProgress = 0.0f,
            ItemIndex? itemType = null)
        {
            var actualType = itemType ?? ItemIndex.Iron_Ore;
            var entity = _entityManager.CreateEntity(
                typeof(ItemIdentity),

                typeof(GridPosition),
                typeof(Direction),
                typeof(LocalTransform),
                typeof(BeltMovementState),
                typeof(BeltMovementDecision),
                typeof(BuildingItemInputDecision),
                typeof(DestroyItemRequest));

            _entityManager.SetComponentData(entity, new ItemIdentity(actualType));

            _entityManager.SetComponentData(entity, new GridPosition(position));
            _entityManager.SetComponentData(entity, new Direction(direction));
            _entityManager.SetComponentData(
                entity,
                LocalTransform.FromPosition(new float3(position.x, position.y, 0f)));
            _entityManager.SetComponentData(entity, new BeltMovementState(progress));
            _entityManager.SetComponentData(entity, new BeltMovementDecision(plannedProgress, false));
            _entityManager.SetComponentData(
                entity,
                new BuildingItemInputDecision(Entity.Null, false, -1));
            _entityManager.SetComponentEnabled<DestroyItemRequest>(entity, false);

            _entityManager.SetComponentEnabled<BeltMovementState>(entity, true);
            _entityManager.SetComponentEnabled<BuildingItemInputDecision>(entity, false);


            return entity;
        }

        public Entity CreateStorage(
            int2 position,
            int2 size,
            DirectionEnum direction = DirectionEnum.Up,
            int slotCount = 8,
            StorageFilter? filter = null)
        {
            var entity = _entityManager.CreateEntity(
                typeof(BuildingIdentity),
                typeof(BuildingFootprint),
                typeof(GridPosition),
                typeof(Direction),
                typeof(Storage),
                typeof(BuildingItemOutputDecision));

            TestEntityFactory.SetBuildingIdentity(_entityManager, entity, TestBuildingIds.Storage);
            _entityManager.SetComponentData(entity, new BuildingFootprint(size));
            _entityManager.SetComponentData(entity, new GridPosition(position));
            _entityManager.SetComponentData(entity, new Direction(direction));
            _entityManager.SetComponentData(entity, new Storage(slotCount));
            _entityManager.SetComponentData(
                entity,
                new BuildingItemOutputDecision(false, ItemIndex.None, int2.zero));
            _entityManager.SetComponentEnabled<BuildingItemOutputDecision>(entity, false);

            InventoryTestUtility.Initialize(_entityManager, entity);

            if (filter.HasValue)
            {
                _entityManager.AddComponentData(entity, filter.Value);
            }

            return entity;
        }

        /// <summary>전력 도메인을 실행하지 않는 생산 전용 fixture에만 명시적으로 공급한다.</summary>
        public void PrepareIsolatedPowerSupply(Entity building)
        {
            if (!_entityManager.HasComponent<PowerDemand>(building))
            {
                _entityManager.AddComponent<PowerDemand>(building);
            }
            if (!_entityManager.HasComponent<PowerSupplyResult>(building))
            {
                _entityManager.AddComponent<PowerSupplyResult>(building);
            }
            _entityManager.SetComponentData(building, new PowerDemand { RequestedEnergy = 1f });
            _entityManager.SetComponentEnabled<PowerDemand>(building, true);
            _entityManager.SetComponentData(building, new PowerSupplyResult { SupplyRatio = 1f, AllocatedEnergy = 1f });
        }

        public Entity CreateMiner(
            int2 position,
            int2 size,
            DirectionEnum direction,
            float miningSpeed = 1.0f,
            float progress = 0.0f)
        {
            PrepareBuildingConfiguration(TestBuildingIds.Miner);
            var entity = _entityManager.CreateEntity(
                typeof(BuildingIdentity),
                typeof(BuildingFootprint),
                typeof(GridPosition),
                typeof(Direction),
                typeof(BuildingItemOutputDecision),
                typeof(MinerState),
                typeof(MinerWorkPreparation),
                typeof(MinerDecision));

            TestEntityFactory.SetBuildingIdentity(_entityManager, entity, TestBuildingIds.Miner);
            _entityManager.SetComponentData(entity, new BuildingFootprint(size));
            _entityManager.SetComponentData(entity, new GridPosition(position));
            _entityManager.SetComponentData(entity, new Direction(direction));
            _entityManager.SetComponentData(
                entity,
                new BuildingItemOutputDecision(false, ItemIndex.None, int2.zero));
            _entityManager.SetComponentEnabled<BuildingItemOutputDecision>(entity, false);
            _entityManager.SetComponentData(entity, new MinerState(miningSpeed, progress));
            _entityManager.SetComponentData(entity, new MinerDecision(false, Entity.Null));
            _entityManager.SetComponentEnabled<MinerWorkPreparation>(entity, false);
            _entityManager.SetComponentEnabled<MinerDecision>(entity, false);

            _entityManager.AddBuffer<ProductSlotElement>(entity);
            _entityManager.AddBuffer<ProductResult>(entity);

            return entity;
        }

        public Entity CreateCrafter(
            int2 position,
            int recipeId = 1,
            float speed = 1.0f,
            StorageFilter? filter = null)
        {
            PrepareBuildingConfiguration(TestBuildingIds.Crafter);
            // 선택 레시피의 슬롯/Whitelist fixture다. 실제 신규 제작기의 0슬롯·미선택 초기화 경로와 구분한다.
            var slots = CalculateCrafterInputSlots(recipeId);
            var entity = _entityManager.CreateEntity(
                typeof(BuildingIdentity),
                typeof(BuildingFootprint),
                typeof(GridPosition),
                typeof(Direction),
                typeof(CrafterState),
                typeof(CrafterWorkPreparation),
                typeof(CrafterDecision),
                typeof(CrafterStateDecision),
                typeof(BuildingItemOutputDecision),
                typeof(Storage),
                typeof(StorageFilter));

            TestEntityFactory.SetBuildingIdentity(_entityManager, entity, TestBuildingIds.Crafter);
            _entityManager.SetComponentData(entity, new BuildingFootprint(new int2(1, 1)));
            _entityManager.SetComponentData(entity, new GridPosition(position));
            _entityManager.SetComponentData(entity, new Direction(DirectionEnum.Up));
            _entityManager.SetComponentData(entity, new CrafterState(recipeId, speed));
            _entityManager.SetComponentData(entity, new CrafterDecision(false, recipeId));
            _entityManager.SetComponentEnabled<CrafterWorkPreparation>(entity, false);
            _entityManager.SetComponentEnabled<CrafterDecision>(entity, false);
            _entityManager.SetComponentData(
                entity,
                new CrafterStateDecision(
                    recipeId > 0 ? CrafterStatusEnum.Idle : CrafterStatusEnum.NoRecipe));
            _entityManager.SetComponentEnabled<CrafterStateDecision>(entity, false);
            _entityManager.SetComponentEnabled<BuildingItemOutputDecision>(entity, false);
            _entityManager.SetComponentData(entity, new Storage(slots.Length));
            var recipeFilter = new StorageFilter(StorageFilterMode.Whitelist);
            for (int i = 0; i < slots.Length; i++)
            {
                recipeFilter.Mask.Set((int)slots[i].ItemType, true);
            }
            _entityManager.SetComponentData(entity, filter ?? recipeFilter);

            InventoryTestUtility.Initialize(_entityManager, entity);
            _entityManager.AddBuffer<ProductSlotElement>(entity);
            _entityManager.AddBuffer<ProductResult>(entity);
            var inputSlots = _entityManager.AddBuffer<BuildingInputSlotElement>(entity);
            for (int i = 0; i < slots.Length; i++)
            {
                inputSlots.Add(slots[i]);
            }

            return entity;
        }

        private FixedList512Bytes<BuildingInputSlotElement> CalculateCrafterInputSlots(int recipeId)
        {
            if (recipeId <= 0)
            {
                return default;
            }

            using var recipeQuery = _entityManager.CreateEntityQuery(typeof(RecipeRegistry));
            using var itemQuery = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
            if (recipeQuery.IsEmptyIgnoreFilter || itemQuery.IsEmptyIgnoreFilter)
            {
                throw new System.InvalidOperationException("Crafter fixtures require RecipeRegistry and ItemRegistry.");
            }

            Entity recipeEntity = recipeQuery.GetSingletonEntity();
            Entity itemEntity = itemQuery.GetSingletonEntity();
            var recipes = _entityManager.GetBuffer<RecipeConfigElement>(recipeEntity, true);
            var ingredients = _entityManager.GetBuffer<RecipeIngredientElement>(recipeEntity, true);
            var items = _entityManager.GetBuffer<ItemConfigElement>(itemEntity, true);
            if (!RecipeConfigLookupUtility.TryGetRecipeIndex(recipes, recipeId, out int recipeIndex) &&
                (recipeId < 1 || recipeId > 5 ||
                    !RecipeConfigLookupUtility.TryGetRecipeIndex(recipes, 13000000 + recipeId, out recipeIndex)))
            {
                throw new System.InvalidOperationException($"Unknown fixture recipe {recipeId}.");
            }

            var recipe = recipes[recipeIndex];
            if (!BuildingInputSlotUtility.TryCalculate(ingredients, recipe.IngredientStart, recipe.IngredientCount,
                    items, out var slots, out var error))
            {
                throw new System.InvalidOperationException($"Invalid fixture input slots: {error}.");
            }

            return slots;
        }

        /// <summary>
        /// 창고, 투입부 또는 수행자에 초기 수량을 준비한다.
        /// </summary>
        public void CreateStoredItem(Entity owner, ItemIndex itemType, int slotIndex = 0)
        {
            InventoryTestUtility.Add(_entityManager, owner, itemType, slotIndex);
        }

        public Entity CreateBuilding(
            int type,
            int2 position,
            int2 size,
            DirectionEnum direction = DirectionEnum.Up)
        {
            var entity = _entityManager.CreateEntity(
                typeof(BuildingIdentity),
                typeof(BuildingFootprint),
                typeof(GridPosition),
                typeof(Direction));

            TestEntityFactory.SetBuildingIdentity(_entityManager, entity, type);
            _entityManager.SetComponentData(entity, new BuildingFootprint(size));
            _entityManager.SetComponentData(entity, new GridPosition(position));
            _entityManager.SetComponentData(entity, new Direction(direction));

            return entity;
        }
    }
}
