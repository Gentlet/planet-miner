using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using Unity.Transforms;

/// <summary>
/// 역할·목적: 철거 승인과 대기 생성/제작/채굴의 인계에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: 기존 실물/생산 결과/요청으로 앞단 생성 차단·반환/환급·선소비 전 재료 보존을 검사한다. 그룹 정렬과 Item/Building 상대 순서를 바꾼 직접 호출 사례를 구분한다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase7ItemCreationDemolitionTests : EcsWorldTestFixture
{
    [SetUp]
    public override void SetUp()
    {
        base.SetUp();
        CreateGameplayPrefabDatabases();
    }

    private EndCommandEntityCommandBufferSystem _endCommand;

    [TestCase(double.NaN, false)]
    [TestCase(1d, true)]
    public void InvalidMixedOutputRetainsTheUnappliedBatch(double amount, bool duplicate)
    {
        var pipeline = CreatePipeline(true);
        Entity building = CreateBufferedBuilding(TestBuildingIds.Crafter, int2.zero);
        _entityManager.GetBuffer<ProductResult>(building).Add(new ProductResult(ItemIndex.Copper, 3));
        PrepareProductFluidDefinitions();
        const int water = 16000001;
        var fluid = new FluidProductionResult();
        fluid.Amounts.Add(new FluidRecipeAmount { FluidId = water, Amount = amount });
        if (duplicate) fluid.Amounts.Add(new FluidRecipeAmount { FluidId = water, Amount = 2 });
        _entityManager.AddComponentData(building, fluid);
        _entityManager.AddBuffer<FluidInventoryElement>(building).Add(
            new FluidInventoryElement { FluidId = water, Mode = FluidInventoryMode.Output, Amount = 0.25 });
        Entities.PrepareSimulationConfiguration();
        UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error,
            "[ItemLifecycleApplySystem] Invalid fluid output definition, quantity or capacity.");
        pipeline.Update();
        Assert.AreEqual(0, _entityManager.GetBuffer<ProductSlotElement>(building).Length);
        Assert.AreEqual(0.25d, _entityManager.GetBuffer<FluidInventoryElement>(building)[0].Amount);
        Assert.AreEqual(1, _entityManager.GetBuffer<ProductResult>(building).Length);
        Assert.AreEqual(fluid.Amounts.Length, _entityManager.GetComponentData<FluidProductionResult>(building).Amounts.Length);
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void InvalidSecondProductPreservesAllSlotsAndResults(bool duplicateSlot)
    {
        var pipeline = CreatePipeline(true);
        Entity building = CreateBufferedBuilding(TestBuildingIds.Crafter, int2.zero);
        InventoryTestUtility.AddProduct(_entityManager, building, 1, ItemIndex.Iron);
        var results = _entityManager.GetBuffer<ProductResult>(building);
        results.Add(new ProductResult(ItemIndex.Copper, 3, 0));
        results.Add(new ProductResult(ItemIndex.Stone, 2, duplicateSlot ? 0 : 1));
        Entities.PrepareSimulationConfiguration();
        UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error,
            new System.Text.RegularExpressions.Regex(@"\[ItemLifecycleApplySystem\].*production result", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        pipeline.Update();
        Assert.IsTrue(SimulationFailureUtility.HasFatalError(_entityManager));
        var slots = _entityManager.GetBuffer<ProductSlotElement>(building);
        Assert.AreEqual(1, slots.Length);
        Assert.AreEqual(new ProductSlotElement(1, ItemIndex.Iron, 1), slots[0]);
        Assert.AreEqual(2, _entityManager.GetBuffer<ProductResult>(building).Length);
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void ApprovedDemolition_BlocksPendingCreationAndPreservesExistingStockAndWorldSpawn(
        bool createItemSystemFirst, bool useCustomPrefabDb)
    {
        var pipeline = CreatePipeline(createItemSystemFirst);
        int2 position = new int2(7, 9);
        Entity building = CreateBufferedBuilding(TestBuildingIds.Crafter, position);
        Entities.CreateStoredItem(building, ItemIndex.Iron_Ore);
        InventoryTestUtility.AddProduct(_entityManager, building, 0, ItemIndex.Copper_Ore);
        AddProductionResults(building);
        AddRefundConfig(TestBuildingIds.Crafter, 2);
        if (useCustomPrefabDb)
        {
            AddItemPrefabDb();
        }

        var command = _endCommand.CreateCommandBuffer();
        RequestDemolition(building);
        RequestDemolition(building); // 중복 요청도 승인/환급은 한 번만 수행한다.
        RecordStoredSpawns(command, building);
        Entity worldRequest = command.CreateEntity();
        int2 worldPosition = new int2(20, 30);
        command.AddComponent(worldRequest, new SpawnItemRequest(ItemIndex.Drone, worldPosition));

        Simulation.SetDeltaTime(0.1f);
        Entities.PrepareSimulationConfiguration();
        pipeline.Update();

        Assert.IsTrue(_entityManager.Exists(building));
        Assert.IsTrue(_entityManager.HasComponent<PendingBuildingDemolition>(building));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, building, ItemIndex.Iron_Ore));
        Assert.AreEqual(1, _entityManager.GetBuffer<ProductSlotElement>(building)[0].Quantity);
        AssertRequestsConsumed();
        using var query = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Entity item = query.GetSingletonEntity();
        AssertWorldItem(item);
        Assert.AreEqual(ItemIndex.Drone, _entityManager.GetComponentData<ItemIdentity>(item).Type);
        Assert.AreEqual(worldPosition, _entityManager.GetComponentData<GridPosition>(item).Value);
    }

    [Test]
    public void RejectedDemolition_AllowsNormalProductAndStoredSpawns()
    {
        var pipeline = CreatePipeline(true);
        Entity building = CreateBufferedBuilding(TestBuildingIds.Crafter, int2.zero);
        _entityManager.AddComponent<IndestructibleBuilding>(building);
        AddProductionResults(building);
        var command = _endCommand.CreateCommandBuffer();
        RequestDemolition(building);
        RecordStoredSpawns(command, building);

        Entities.PrepareSimulationConfiguration();
        pipeline.Update();

        Assert.IsTrue(_entityManager.Exists(building));
        Assert.AreEqual(0, _entityManager.GetBuffer<ProductResult>(building).Length);
        AssertGeneratedInventory(building);
        using var query = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Assert.AreEqual(0, query.CalculateEntityCount());
        AssertRequestsConsumed();
    }

    [Test]
    public void NextTickWithoutBuildingRequests_CreatesNormalItems()
    {
        var pipeline = CreatePipeline(false);
        Entity demolished = CreateBufferedBuilding(TestBuildingIds.Storage, int2.zero);
        RequestDemolition(demolished);
        Entities.PrepareSimulationConfiguration();
        pipeline.Update();
        Assert.IsFalse(_entityManager.Exists(demolished));
        AssertRequestsConsumed();

        Entity survivor = CreateBufferedBuilding(TestBuildingIds.Crafter, new int2(3, 4));
        AddProductionResults(survivor);
        RecordStoredSpawns(_endCommand.CreateCommandBuffer(), survivor);
        Entities.PrepareSimulationConfiguration();
        pipeline.Update();

        AssertGeneratedInventory(survivor);
        AssertRequestsConsumed();
    }

    [Test]
    public void EndCommand_RetainsRequestsForDroneProcessingAndPublishesOnlyApprovedBuildingState()
    {
        CreatePipeline(false);
        var buildingSystem = _world.GetExistingSystem<BuildingLifecycleApplySystem>();
        var endStateApply = _world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
        Entity approved = CreateBufferedBuilding(TestBuildingIds.Storage, int2.zero);
        Entity protectedBuilding = CreateBufferedBuilding(TestBuildingIds.Storage, new int2(1, 0));
        _entityManager.AddComponent<IndestructibleBuilding>(protectedBuilding);
        Entity mainFacility = CreateBufferedBuilding(TestBuildingIds.MainFacility, new int2(2, 0));
        Entity constructionSite = CreateBufferedBuilding(0, new int2(3, 0));
        Entity invalidType = CreateBufferedBuilding(0, new int2(4, 0));
        Entity buildingPrefab = CreateBufferedBuilding(TestBuildingIds.Storage, new int2(5, 0));
        _entityManager.AddComponent<Prefab>(buildingPrefab);
        Entity nonBuilding = _entityManager.CreateEntity();
        Entity destroyed = _entityManager.CreateEntity();
        _entityManager.DestroyEntity(destroyed);
        var targets = new[]
        {
            approved, approved, protectedBuilding, mainFacility, constructionSite,
            invalidType, buildingPrefab, nonBuilding, destroyed, Entity.Null
        };
        var requests = new Entity[targets.Length];
        for (int i = 0; i < targets.Length; i++)
        {
            requests[i] = DroneTaskRequestUtility.SubmitBuildingDemolition(_entityManager, targets[i]);
        }

        _world.GetExistingSystemManaged<CommandGroup>().Update();

        // Command 종료 시 승인된 건물의 중단 상태가 공개되고 요청은 드론 처리까지 유지된다.
        Assert.IsTrue(_entityManager.Exists(approved));
        Assert.AreEqual(TestBuildingIds.Storage, _entityManager.GetComponentData<BuildingIdentity>(approved).BuildingId);
        Assert.IsTrue(_entityManager.HasComponent<PendingBuildingDemolition>(approved));
        for (int i = 0; i < requests.Length; i++)
        {
            Assert.IsTrue(_entityManager.HasComponent<DroneTaskRequest>(requests[i]));
        }
        foreach (Entity rejectedTarget in new[]
                 { protectedBuilding, mainFacility, constructionSite, invalidType, buildingPrefab, nonBuilding })
        {
            Assert.IsFalse(_entityManager.HasComponent<PendingBuildingDemolition>(rejectedTarget));
        }

        ConfirmedBuildingDemolitionTestSystem.ConfirmApproved(_entityManager);
        Simulation.UpdateAndComplete(buildingSystem);
        Assert.IsTrue(_entityManager.Exists(approved), "실제 철거는 EndStateApply에서 확정된다.");
        Assert.IsTrue(_entityManager.HasComponent<PendingBuildingDemolition>(approved));
        Simulation.Playback(endStateApply);

        Assert.IsFalse(_entityManager.Exists(approved));
        Assert.IsTrue(_entityManager.Exists(protectedBuilding));
        Assert.IsTrue(_entityManager.Exists(mainFacility));
        Assert.IsTrue(_entityManager.Exists(constructionSite));
        Assert.IsTrue(_entityManager.Exists(invalidType));
        Assert.IsTrue(_entityManager.Exists(buildingPrefab));
        Assert.IsTrue(_entityManager.Exists(nonBuilding));
        AssertRequestsConsumed();
    }

    [TestCase(true, false)]
    [TestCase(true, true)]
    [TestCase(false, false)]
    public void ApprovedDemolition_StopsCrafting_PreservesUnconsumedIngredients(bool demolish, bool alreadyCrafting)
    {
        ItemConfigInitSystem.InitializeItemRegistry(_entityManager);
        PrepareProductFluidDefinitions();
        Entities.PrepareBuildingConfiguration(TestBuildingIds.Crafter);
        Entity recipeConfig = RecipeInitSystem.InitializeRecipeRegistry(_entityManager);
        // 제작 가능한 상태에서 철거 승인 전후의 선소비를 검사하도록 레시피 해금을 준비한다.
        Entities.AllowAllConfiguredRecipes();
        var pipeline = Simulation.CreateCrafterPipeline();
        _world.GetExistingSystemManaged<BuildingStateApplyGroup>().AddSystemToUpdateList(
            _world.GetOrCreateSystemManaged<ConfirmedBuildingDemolitionTestSystem>());
        _endCommand = _world.GetExistingSystemManaged<EndCommandEntityCommandBufferSystem>();
        var recipe = _entityManager.GetBuffer<RecipeConfigElement>(recipeConfig, true)[0];
        using var recipeIngredients = _entityManager.GetBuffer<RecipeIngredientElement>(recipeConfig, true)
            .ToNativeArray(Allocator.Temp);
        using var recipeOutputs = _entityManager.GetBuffer<RecipeOutputElement>(recipeConfig, true)
            .ToNativeArray(Allocator.Temp);
        Entity crafter = Entities.CreateCrafter(new int2(5, 5), recipe.Id,
            recipe.CraftTime / GameConstants.MaxSimulationDeltaTime * 2f);
        Entities.PrepareIsolatedPowerSupply(crafter);
        for (int i = 0; i < recipe.IngredientCount; i++)
        {
            var ingredient = recipeIngredients[recipe.IngredientStart + i];
            for (int count = 0; count < ingredient.Amount; count++)
            {
                Entities.CreateStoredItem(crafter, ingredient.ItemType, i);
            }
        }
        int initialMaterials = InventoryTestUtility.Count(_entityManager, crafter);
        Assert.Greater(initialMaterials, 0);
        using var itemQuery = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        // 정상 대조군과 진행 중 철거 사례만 먼저 착수한다. 승인 전 소비된 재료는 보상하지 않는다.
        if (!demolish || alreadyCrafting)
        {
            Simulation.SetDeltaTime(GameConstants.MaxSimulationDeltaTime);
            Entities.PrepareSimulationConfiguration();
            pipeline.Update();
            Assert.AreEqual(0, itemQuery.CalculateEntityCount());
            Assert.IsTrue(_entityManager.GetComponentData<CrafterState>(crafter).IsCraftingActive);
        }
        if (demolish)
        {
            RequestDemolition(crafter);
        }

        Simulation.SetDeltaTime(GameConstants.MaxSimulationDeltaTime, 0.2);
        Entities.PrepareSimulationConfiguration();
        pipeline.Update();

        Assert.AreEqual(!demolish || !alreadyCrafting, _entityManager.Exists(crafter));
        if (demolish)
        {
            Assert.AreEqual(0, itemQuery.CalculateEntityCount());
            if (!alreadyCrafting)
                Assert.AreEqual(initialMaterials, InventoryTestUtility.Count(_entityManager, crafter));
        }
        else
        {
            Assert.AreEqual(0, itemQuery.CalculateEntityCount());
            var products = _entityManager.GetBuffer<ProductSlotElement>(crafter);
            Assert.AreEqual(recipe.OutputCount, products.Length);
            for (int i = 0; i < recipe.OutputCount; i++)
            {
                var output = recipeOutputs[recipe.OutputStart + i];
                Assert.AreEqual(new ProductSlotElement(i, output.ItemType, output.Amount), products[i]);
            }
            Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));
        }
        AssertRequestsConsumed();
    }

    [TestCase(true, 1)]
    [TestCase(true, 2)]
    [TestCase(false, 1)]
    [TestCase(false, 2)]
    public void ApprovedDemolition_StopsMining_LeavesResourceUnconsumed(bool demolish, int amount)
    {
        var pipeline = CreatePipeline(false);
        var preparation = _world.GetExistingSystemManaged<SimulationPreparationGroup>();
        preparation.AddSystemToUpdateList(_world.GetOrCreateSystem<MinerWorkPreparationSystem>());
        var buildingDecision = _world.GetExistingSystemManaged<BuildingDecisionGroup>();
        buildingDecision.AddSystemToUpdateList(_world.GetOrCreateSystem<MinerDecisionSystem>());
        buildingDecision.SortSystems();
        preparation.SortSystems();
        var execution = _world.GetExistingSystemManaged<BuildingExecutionGroup>();
        execution.AddSystemToUpdateList(_world.GetOrCreateSystem<MinerExecutionSystem>());
        execution.SortSystems();
        Entity resource = Entities.CreateResourceNode(int2.zero, ItemIndex.Iron_Ore, amount);
        Entity miner = Entities.CreateMiner(int2.zero, new int2(1, 1), DirectionEnum.Up, progress: 1f);
        _entityManager.SetComponentData(miner, new MinerDecision(true, resource));
        _entityManager.SetComponentEnabled<MinerDecision>(miner, true);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ResourceSpatialSyncSystem>());
        if (demolish)
        {
            RequestDemolition(miner);
        }

        Simulation.SetDeltaTime(0.1f);
        Entities.PrepareSimulationConfiguration();
        pipeline.Update();

        Assert.AreEqual(!demolish, _entityManager.Exists(miner));
        bool resourceRemains = demolish || amount > 1;
        Assert.AreEqual(resourceRemains, _entityManager.Exists(resource));
        if (resourceRemains)
        {
            Assert.AreEqual(demolish ? amount : amount - 1,
                _entityManager.GetComponentData<ResourceNode>(resource).Amount);
        }
        using var query = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Assert.AreEqual(0, query.CalculateEntityCount());
        if (!demolish)
        {
            var products = _entityManager.GetBuffer<ProductSlotElement>(miner);
            Assert.AreEqual(1, products.Length);
            Assert.AreEqual(new ProductSlotElement(0, ItemIndex.Iron_Ore, 1), products[0]);
        }
        AssertRequestsConsumed();
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ValidatedDemolition_BlocksCreation_InEitherApplyOrder(bool itemFirst)
    {
        CreatePipeline(itemFirst);
        Entity building = CreateBufferedBuilding(TestBuildingIds.Crafter, int2.zero);
        AddProductionResults(building);
        RequestDemolition(building);
        RecordStoredSpawns(_endCommand.CreateCommandBuffer(), building);
        _world.GetExistingSystemManaged<CommandGroup>().Update();

        Assert.IsTrue(_entityManager.HasComponent<PendingBuildingDemolition>(building));
        Assert.AreEqual(0, _entityManager.GetBuffer<ProductResult>(building).Length,
            "승인 시 오래된 생산 결과를 Command에서 소비한다.");
        using (var spawns = _entityManager.CreateEntityQuery(new EntityQueryDesc
               {
                   All = new[] { ComponentType.ReadOnly<SpawnItemRequest>() },
                   Options = EntityQueryOptions.IgnoreComponentEnabledState
               }))
        {
            Assert.AreEqual(2, spawns.CalculateEntityCount(), "EndCommand에서 생성된 요청도 Decision이 검사해야 한다.");
            _world.GetExistingSystemManaged<BuildingDecisionGroup>().Update();
            _entityManager.CompleteAllTrackedJobs();
            using var pendingSpawns = spawns.ToEntityArray(Allocator.Temp);
            foreach (Entity spawn in pendingSpawns)
            {
                Assert.IsFalse(_entityManager.IsComponentEnabled<SpawnItemRequest>(spawn));
            }
        }

        var itemSystem = _world.GetExistingSystem<ItemLifecycleApplySystem>();
        var buildingSystem = _world.GetExistingSystem<BuildingLifecycleApplySystem>();
        // 중간 Job 완료 대기 없이 두 예약 순서와 ECB 생성 순서 모두 검증한다.
        ConfirmedBuildingDemolitionTestSystem.ConfirmApproved(_entityManager);
        Simulation.Update(itemFirst ? itemSystem : buildingSystem);
        Simulation.Update(itemFirst ? buildingSystem : itemSystem);
        Simulation.Playback(_world.GetExistingSystemManaged<EndBuildingEntityCommandBufferSystem>());

        Assert.IsFalse(_entityManager.Exists(building));
        using var items = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Assert.AreEqual(0, items.CalculateEntityCount());
        AssertRequestsConsumed();
    }

    private GameSimulationGroup CreatePipeline(bool createItemSystemFirst)
    {
        // Apply 생성 순서를 바꾸어 상대 실행 순서와 관계없이 앞단 철거 승인 차단 계약을 검사한다.
        var simulation = _world.GetOrCreateSystemManaged<GameSimulationGroup>();
        var command = _world.GetOrCreateSystemManaged<CommandGroup>();
        var preparation = _world.GetOrCreateSystemManaged<SimulationPreparationGroup>();
        var power = _world.GetOrCreateSystemManaged<PowerSimulationGroup>();
        var building = _world.GetOrCreateSystemManaged<BuildingSimulationGroup>();
        var decision = _world.GetOrCreateSystemManaged<BuildingDecisionGroup>();
        var reservation = _world.GetOrCreateSystemManaged<BuildingReservationGroup>();
        var execution = _world.GetOrCreateSystemManaged<BuildingExecutionGroup>();
        var apply = _world.GetOrCreateSystemManaged<BuildingStateApplyGroup>();
        apply.AddSystemToUpdateList(_world.GetOrCreateSystemManaged<ConfirmedBuildingDemolitionTestSystem>());
        var sync = _world.GetOrCreateSystemManaged<SynchronizationGroup>();
        simulation.AddSystemToUpdateList(sync);
        simulation.AddSystemToUpdateList(building);
        simulation.AddSystemToUpdateList(command);
        simulation.AddSystemToUpdateList(preparation);
        simulation.AddSystemToUpdateList(power);
        building.AddSystemToUpdateList(apply);
        building.AddSystemToUpdateList(execution);
        building.AddSystemToUpdateList(reservation);
        building.AddSystemToUpdateList(decision);
        _endCommand = _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
        command.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingDemolitionCommandSystem>());
        command.AddSystemToUpdateList(_endCommand);
        decision.AddSystemToUpdateList(_world.GetOrCreateSystem<ItemSpawnAdmissionDecisionSystem>());
        if (createItemSystemFirst)
        {
            apply.AddSystemToUpdateList(_world.GetOrCreateSystem<ItemLifecycleApplySystem>());
            apply.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingLifecycleApplySystem>());
        }
        else
        {
            apply.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingLifecycleApplySystem>());
            apply.AddSystemToUpdateList(_world.GetOrCreateSystem<ItemLifecycleApplySystem>());
        }
        building.AddSystemToUpdateList(_world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>());
        command.SortSystems();
        preparation.SortSystems();
        power.SortSystems();
        decision.SortSystems();
        apply.SortSystems();
        building.SortSystems();
        simulation.SortSystems();
        return simulation;
    }

    private Entity CreateBufferedBuilding(int type, int2 position)
    {
        Entity building = Entities.CreateBuilding(type, position, new int2(1, 1));
        // 격리된 생성·철거 파이프라인이 사용할 실제 재고 슬롯을 하나 구성한다.
        _entityManager.AddComponentData(building, new Storage(1));
        InventoryTestUtility.Initialize(_entityManager, building);
        _entityManager.AddBuffer<ProductSlotElement>(building);
        _entityManager.AddBuffer<ProductResult>(building);
        return building;
    }

    private void AddProductionResults(Entity building)
    {
        var results = _entityManager.GetBuffer<ProductResult>(building);
        results.Add(new ProductResult(ItemIndex.Copper, 3, 0));
        results.Add(new ProductResult(ItemIndex.Stone, 2, 1));
    }

    private void RequestDemolition(Entity building)
    {
        Entity request = DroneTaskRequestUtility.SubmitBuildingDemolition(_entityManager, building);
    }

    private static void RecordStoredSpawns(EntityCommandBuffer command, Entity building)
    {
        Entity storageRequest = command.CreateEntity();
        command.AddComponent(storageRequest, new SpawnItemRequest(ItemIndex.Iron, building, ItemSpawnDestination.Storage));
        Entity productRequest = command.CreateEntity();
        command.AddComponent(productRequest, new SpawnItemRequest(ItemIndex.Iron, building, ItemSpawnDestination.Product, targetSlotIndex: 2));
    }

    private void AddRefundConfig(int type, int quantity)
    {
        Entity config = _entityManager.CreateEntity(typeof(BuildingConfig));
        _entityManager.AddBuffer<BuildingConfigElement>(config);
        _entityManager.AddBuffer<BuildingConstructionMaterialElement>(config).Add(
            new BuildingConstructionMaterialElement(type, ItemIndex.Iron, quantity));
    }

    private void AddItemPrefabDb()
    {
        TestPrefabDatabaseFactory.RemoveDatabase<ItemPrefabDatabase>(_entityManager);
        Entity database = _entityManager.CreateEntity(typeof(ItemPrefabDatabase));
        _entityManager.AddBuffer<ItemPrefabElement>(database);
        foreach (var type in new[] { ItemIndex.Iron_Ore, ItemIndex.Copper_Ore, ItemIndex.Iron, ItemIndex.Copper, ItemIndex.Stone, ItemIndex.Drone })
        {
            Entity prefab = _entityManager.CreateEntity(typeof(Prefab), typeof(ItemIdentity), typeof(LocalTransform));
            _entityManager.SetComponentData(prefab, new ItemIdentity(type));
            _entityManager.GetBuffer<ItemPrefabElement>(database).Add(new ItemPrefabElement(type, prefab));
        }
    }

    private void AssertGeneratedInventory(Entity building)
    {
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, building, ItemIndex.Iron));
        var products = _entityManager.GetBuffer<ProductSlotElement>(building);
        Assert.AreEqual(3, products.Length);
        Assert.AreEqual(new ProductSlotElement(0, ItemIndex.Copper, 3), products[0]);
        Assert.AreEqual(new ProductSlotElement(1, ItemIndex.Stone, 2), products[1]);
        Assert.AreEqual(new ProductSlotElement(2, ItemIndex.Iron, 1), products[2]);
    }

    private void AssertRequestsConsumed()
    {
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(_entityManager));
        using var spawn = _entityManager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<SpawnItemRequest>() },
            Options = EntityQueryOptions.IgnoreComponentEnabledState
        });
        Assert.AreEqual(0, spawn.CalculateEntityCount());
    }

    private void AssertWorldItem(Entity item)
    {
        Assert.IsTrue(_entityManager.HasComponent<ItemIdentity>(item));
        Assert.IsFalse(_entityManager.HasComponent<DisableRendering>(item));
        int2 position = _entityManager.GetComponentData<GridPosition>(item).Value;
        Assert.AreEqual(new float3(position.x, position.y, 0f), _entityManager.GetComponentData<LocalTransform>(item).Position);
    }
}
