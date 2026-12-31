using NUnit.Framework;
using PlanetMiner.Config;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// 역할·목적: 제작기 생성→레시피/슬롯→입고/생산→레시피 변경에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: ECS 프리팹/요청으로 생성한 제작기의 슬롯/필터·Owner·실패 보존을 검사한다. 개별 호출과 정렬 그룹 사례 및 실제 장면 베이킹을 구분한다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase5CrafterInputPipelineTests : EcsWorldTestFixture
{
    private Entity _recipes;
    private Entity _items;
    private EndCommandEntityCommandBufferSystem _commandEcb;
    private EndBuildingEntityCommandBufferSystem _applyEcb;

    [SetUp]
    public override void SetUp()
    {
        base.SetUp();
        CreateGameplayPrefabDatabases();
        PrepareProductFluidDefinitions();
        Entities.PrepareBuildingConfiguration(TestBuildingIds.Crafter);
        _recipes = Entity.Null;
        _items = ItemConfigInitSystem.InitializeItemRegistry(_entityManager);
        _commandEcb = _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
        _applyEcb = _world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void ActualCreation_InitializesEmptyInputAndDisabledDecisions(bool withCustomPrefab, bool fromConstruction)
    {
        Entity crafter = SpawnCrafter(withCustomPrefab, fromConstruction);

        Assert.AreEqual(CrafterStatusEnum.NoRecipe, _entityManager.GetComponentData<CrafterState>(crafter).Status);
        Assert.AreEqual(0, _entityManager.GetComponentData<CrafterState>(crafter).SelectedRecipeId);
        Assert.AreEqual(0, _entityManager.GetComponentData<Storage>(crafter).SlotCount);
        Assert.AreEqual(0, _entityManager.GetBuffer<BuildingInputSlotElement>(crafter).Length);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));
        Assert.AreEqual(0, _entityManager.GetBuffer<ProductSlotElement>(crafter).Length);
        Assert.AreEqual(0, _entityManager.GetBuffer<ProductResult>(crafter).Length);
        Assert.IsFalse(_entityManager.IsComponentEnabled<CrafterDecision>(crafter));
        Assert.IsFalse(_entityManager.IsComponentEnabled<CrafterStateDecision>(crafter));
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemOutputDecision>(crafter));
        Assert.IsFalse(_entityManager.GetComponentData<StorageFilter>(crafter).IsItemAllowed(ItemIndex.Iron_Ore));

        Entity item = CreateBeltInput(ItemIndex.Iron_Ore);
        RunInputDecision();
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(item));
    }

    [Test]
    public void RecipeSelection_CreatesDedicatedSlotsAndWhitelist()
    {
        Entity crafter = SpawnCrafter();
        Entity request = ChangeRecipe(crafter, 13000005);

        Assert.IsFalse(_entityManager.Exists(request));
        Assert.AreEqual(2, _entityManager.GetComponentData<Storage>(crafter).SlotCount);
        var slots = _entityManager.GetBuffer<BuildingInputSlotElement>(crafter);
        Assert.AreEqual(ItemIndex.Iron_Stick, slots[0].ItemType);
        Assert.AreEqual(ItemIndex.Copper_Stick, slots[1].ItemType);
        var filter = _entityManager.GetComponentData<StorageFilter>(crafter);
        Assert.IsTrue(filter.IsItemAllowed(ItemIndex.Iron_Stick));
        Assert.IsTrue(filter.IsItemAllowed(ItemIndex.Copper_Stick));
        Assert.IsFalse(filter.IsItemAllowed(ItemIndex.Iron_Ore));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RecipeChange_InvalidTarget_IsConsumedWithoutChangingOtherCrafters(bool destroyed)
    {
        Entity crafter = SpawnCrafter();
        ChangeRecipe(crafter, 13000005);
        var stateBefore = _entityManager.GetComponentData<CrafterState>(crafter);
        int slotsBefore = _entityManager.GetBuffer<BuildingInputSlotElement>(crafter).Length;
        Entity invalid = _entityManager.CreateEntity();
        if (destroyed)
        {
            _entityManager.DestroyEntity(invalid);
        }

        Entity request = ChangeRecipe(invalid, 0);

        Assert.IsFalse(_entityManager.Exists(request));
        Assert.AreEqual(stateBefore, _entityManager.GetComponentData<CrafterState>(crafter));
        Assert.AreEqual(slotsBefore, _entityManager.GetBuffer<BuildingInputSlotElement>(crafter).Length);
    }

    [Test]
    public void Reservation_PreservesOtherIngredientsSpace_AndMergesPendingItems()
    {
        Entity crafter = SpawnCrafter();
        ChangeRecipe(crafter, 13000005);
        int maxStack = GetMaxStack(ItemIndex.Iron_Stick);
        for (int i = 0; i < maxStack; i++)
        {
            Entities.CreateStoredItem(crafter, ItemIndex.Iron_Stick, 0);
        }

        Entity excessIron = CreateReservationCandidate(crafter, ItemIndex.Iron_Stick);
        Entity copperA = CreateReservationCandidate(crafter, ItemIndex.Copper_Stick);
        Entity copperB = CreateReservationCandidate(crafter, ItemIndex.Copper_Stick);
        Run<BuildingStorageInputReservationSystem>();

        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(excessIron));
        Assert.AreEqual(1, _entityManager.GetComponentData<BuildingItemInputDecision>(copperA).TargetSlotIndex);
        Assert.AreEqual(1, _entityManager.GetComponentData<BuildingItemInputDecision>(copperB).TargetSlotIndex);
        Run<BeltSpatialSyncSystem>();
        ApplyInput();
        Assert.Greater(InventoryTestUtility.Count(_entityManager, crafter), 0);
        Assert.Greater(InventoryTestUtility.Count(_entityManager, crafter), 0);
        Assert.AreEqual(maxStack + 2, InventoryTestUtility.Count(_entityManager, crafter));
        Assert.IsTrue(_entityManager.HasComponent<ItemIdentity>(excessIron));
    }

    [Test]
    public void Reservation_RejectsUnassignedMaterialAndMismatchedLayout()
    {
        Entity crafter = SpawnCrafter();
        ChangeRecipe(crafter, 13000005);
        Entity unassigned = CreateReservationCandidate(crafter, ItemIndex.Iron_Ore);
        Run<BuildingStorageInputReservationSystem>();
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(unassigned));

        _entityManager.SetComponentData(crafter, new Storage(3));
        Entity assigned = CreateReservationCandidate(crafter, ItemIndex.Iron_Stick);
        Run<BuildingStorageInputReservationSystem>();
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(assigned));
    }

    [Test]
    public void RecipeChange_ShrinksLayout_MovesRemainingInputs_AndBlocksInputUntilDrained()
    {
        Entity crafter = SpawnCrafter();
        ChangeRecipe(crafter, 13000005);
        Entities.CreateStoredItem(crafter, ItemIndex.Copper_Stick, 1);
        var state = _entityManager.GetComponentData<CrafterState>(crafter);
        state.Progress = 0.5f;
        state.IsCraftingActive = true;
        _entityManager.SetComponentData(crafter, state);
        var previousDecision = new CrafterDecision(true, 5, 4);
        var previousStateDecision = new CrafterStateDecision(CrafterStatusEnum.Crafting);
        _entityManager.SetComponentData(crafter, previousDecision);
        _entityManager.SetComponentData(crafter, previousStateDecision);
        _entityManager.SetComponentEnabled<CrafterDecision>(crafter, true);
        _entityManager.SetComponentEnabled<CrafterStateDecision>(crafter, true);

        ChangeRecipe(crafter, 13000001);

        state = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.AreEqual(0f, state.Progress);
        Assert.IsFalse(state.IsCraftingActive);
        Assert.AreEqual(CrafterStatusEnum.WaitingForByproductOutput, state.Status);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));
        Assert.AreEqual(1, _entityManager.GetComponentData<Storage>(crafter).SlotCount);
        Assert.AreEqual(ItemIndex.Iron_Ore, _entityManager.GetBuffer<BuildingInputSlotElement>(crafter)[0].ItemType);
        Assert.AreEqual(1, _entityManager.GetBuffer<ProductSlotElement>(crafter)[0].Quantity);
        Assert.GreaterOrEqual(_entityManager.GetBuffer<ProductSlotElement>(crafter)[0].SlotIndex, 1);
        // Command는 Decision 데이터와 활성 상태를 소유하지 않는다.
        Assert.AreEqual(previousDecision, _entityManager.GetComponentData<CrafterDecision>(crafter));
        Assert.AreEqual(previousStateDecision, _entityManager.GetComponentData<CrafterStateDecision>(crafter));
        Assert.IsTrue(_entityManager.IsComponentEnabled<CrafterDecision>(crafter));
        Assert.IsTrue(_entityManager.IsComponentEnabled<CrafterStateDecision>(crafter));

        // 다음 Decision 단계가 변경된 레시피와 잔여물 대기를 기준으로 다시 판단한다.
        Run<CrafterWorkPreparationSystem>();
        Run<CrafterDecisionSystem>();
        Assert.AreEqual(13000001, _entityManager.GetComponentData<CrafterDecision>(crafter).RecipeId);
        Assert.IsFalse(_entityManager.IsComponentEnabled<CrafterDecision>(crafter));
        Assert.AreEqual(CrafterStatusEnum.WaitingForByproductOutput,
            _entityManager.GetComponentData<CrafterStateDecision>(crafter).NextStatus);
        Assert.IsTrue(_entityManager.IsComponentEnabled<CrafterStateDecision>(crafter));

        Entity incoming = CreateBeltInput(ItemIndex.Iron_Ore);
        RunInputDecision();
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(incoming));
        // 기존 배출 동작의 완료 상태를 구성한다. 살아 있는 아이템 참조를 남기지 않는다.
        _entityManager.GetBuffer<ProductSlotElement>(crafter).Clear();
        Run<CrafterWorkPreparationSystem>();
        Run<CrafterDecisionSystem>();
        Run<CrafterStateApplySystem>();
        RunInputDecision();
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(incoming),
            "The recipe apply tick stays blocked even when byproducts have cleared.");
        Run<CrafterRecipeCommandSystem>();
        Simulation.Playback(_commandEcb);
        RunInputDecision();
        Assert.IsTrue(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(incoming));
    }

    [Test]
    public void RecipeChange_PreservesMultipleStacks_WhenMovingRemainingInputs()
    {
        int maxStack = GetMaxStack(ItemIndex.Iron_Ore);
        _recipes = RecipeConfigLoader.PublishConfig(_entityManager, RecipeConfigLoader.ParseJson(
            "{\"recipes\":[{\"id\":99,\"buildingId\":11000003,\"outputItemId\":12000005,\"craftTime\":1," +
            "\"ingredients\":[{\"itemId\":12000001,\"amount\":" + (maxStack + 1) + "}]}]}", RegisteredItemIds()));
        Entities.AllowAllConfiguredRecipes();

        Entity crafter = SpawnCrafter();
        ChangeRecipe(crafter, 99);
        Assert.AreEqual(2, _entityManager.GetComponentData<Storage>(crafter).SlotCount);
        for (int i = 0; i < maxStack; i++)
        {
            Entities.CreateStoredItem(crafter, ItemIndex.Iron_Ore, 0);
        }

        Entity pending = CreateReservationCandidate(crafter, ItemIndex.Iron_Ore);
        Run<BuildingStorageInputReservationSystem>();
        Assert.AreEqual(1, _entityManager.GetComponentData<BuildingItemInputDecision>(pending).TargetSlotIndex);
        Run<BeltSpatialSyncSystem>();
        ApplyInput();
        Assert.Greater(InventoryTestUtility.Count(_entityManager, crafter), 0);

        ChangeRecipe(crafter, 0);

        var products = _entityManager.GetBuffer<ProductSlotElement>(crafter);
        Assert.AreEqual(2, products.Length);
        Assert.AreEqual(1, products[0].SlotIndex);
        Assert.AreEqual(ItemIndex.Iron_Ore, products[0].ItemType);
        Assert.AreEqual(maxStack, products[0].Quantity);
        Assert.AreEqual(2, products[1].SlotIndex);
        Assert.AreEqual(ItemIndex.Iron_Ore, products[1].ItemType);
        Assert.AreEqual(1, products[1].Quantity);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));
        Assert.AreEqual(0, _entityManager.GetComponentData<Storage>(crafter).SlotCount);
    }

    [Test]
    public void ClearRecipe_WorksWithoutRegistries_AndRetainsRemainingItemOwnership()
    {
        Entity crafter = SpawnCrafter();
        ChangeRecipe(crafter, 13000001);
        Entities.CreateStoredItem(crafter, ItemIndex.Iron_Ore, 0);
        Entity incoming = CreateBeltInput(ItemIndex.Iron_Ore);
        RunInputDecision();
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(incoming));
        Run<CrafterRecipeCommandSystem>();
        Simulation.Playback(_commandEcb);
        RunInputDecision();
        Assert.IsTrue(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(incoming));
        DestroyRegistryEntities();

        Entity request = ChangeRecipe(crafter, 0);

        Assert.IsFalse(_entityManager.Exists(request));
        Assert.AreEqual(0, _entityManager.GetComponentData<CrafterState>(crafter).SelectedRecipeId);
        Assert.AreEqual(0, _entityManager.GetComponentData<Storage>(crafter).SlotCount);
        Assert.AreEqual(0, _entityManager.GetBuffer<BuildingInputSlotElement>(crafter).Length);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));
        Assert.AreEqual(1, _entityManager.GetBuffer<ProductSlotElement>(crafter)[0].Quantity);
        Assert.IsFalse(_entityManager.GetComponentData<StorageFilter>(crafter).IsItemAllowed(ItemIndex.Iron_Ore));
        RunInputDecision();
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(incoming));
    }

    [Test]
    public void Selection_WaitsForItemRegistry_ThenAppliesTheSameRequest()
    {
        Entity crafter = SpawnCrafter();
        // The missing-registry state is injected only to exercise request deferral.
        _entityManager.CompleteAllTrackedJobs();
        using (var query = _entityManager.CreateEntityQuery(typeof(ItemRegistry)))
        {
            _entityManager.DestroyEntity(query.GetSingletonEntity());
        }

        Entity request = ChangeRecipe(crafter, 13000005);
        Assert.IsTrue(_entityManager.Exists(request));
        Assert.AreEqual(0, _entityManager.GetComponentData<Storage>(crafter).SlotCount);

        _items = ItemConfigInitSystem.InitializeItemRegistry(_entityManager);
        Run<CrafterRecipeCommandSystem>();
        Simulation.Playback(_commandEcb);
        Assert.IsFalse(_entityManager.Exists(request));
        Assert.AreEqual(2, _entityManager.GetComponentData<Storage>(crafter).SlotCount);
    }

    private RecipeConfigData WithInputRecipe(int amount, out int ingredientIndex)
    {
        var config = RecipeConfigLoader.LoadFromResources(itemIds: RegisteredItemIds());
        ingredientIndex = config.Ingredients.Count;
        config.Recipes.Add(new RecipeConfigElement
        {
            Id = 99, BuildingId = TestBuildingIds.Crafter, CraftTime = 1,
            IngredientStart = ingredientIndex, IngredientCount = 1, OutputStart = config.Outputs.Count, OutputCount = 1
        });
        config.Ingredients.Add(new RecipeIngredientElement(ItemIndex.Iron_Ore, amount));
        config.Outputs.Add(new RecipeOutputElement(ItemIndex.Iron, 1));
        return config;
    }

    [Test]
    public void InvalidSlotCalculation_RejectsWholeRegistryBeforePublication()
    {
        var config = WithInputRecipe(100000, out _);
        var error = Assert.Throws<System.ArgumentException>(() => RecipeConfigLoader.PublishConfig(_entityManager, config));
        StringAssert.Contains("Recipe 99 requires", error.Message);
        using var query = _entityManager.CreateEntityQuery(typeof(RecipeRegistry));
        Assert.IsTrue(query.IsEmptyIgnoreFilter);
    }

    [Test]
    public void InvalidSlotCalculation_LeavesRecipeProgressBuffersAndFilterUnchanged()
    {
        var config = WithInputRecipe(1, out int ingredientIndex);
        _recipes = RecipeConfigLoader.PublishConfig(_entityManager, config);
        Entities.AllowAllConfiguredRecipes();

        Entity crafter = SpawnCrafter();
        ChangeRecipe(crafter, 13000001);
        Entities.CreateStoredItem(crafter, ItemIndex.Iron_Ore, 0);
        var state = _entityManager.GetComponentData<CrafterState>(crafter);
        state.Progress = 0.5f;
        state.IsCraftingActive = true;
        _entityManager.SetComponentData(crafter, state);
        var before = _entityManager.GetComponentData<StorageFilter>(crafter);
        Assert.AreEqual(StorageFilterMode.Whitelist, before.Mode);
        var previousSlots = _entityManager.GetBuffer<BuildingInputSlotElement>(crafter, true);
        Assert.AreEqual(1, previousSlots.Length);
        Assert.AreEqual(ItemIndex.Iron_Ore, previousSlots[0].ItemType);

        // 정상 게시 후 시험 World의 대상 행에만 잘못된 수량을 주입해 Command의 상태 보존을 검사한다.
        var ingredients = _entityManager.GetBuffer<RecipeIngredientElement>(_recipes);
        ingredients[ingredientIndex] = new RecipeIngredientElement(ItemIndex.Iron_Ore, 100000);
        LogAssert.Expect(LogType.Error,
            "[CrafterRecipeCommandSystem] Invalid input slots for recipe 99: SlotLimitExceeded. Recipe change rejected.");

        Entity request = ChangeRecipe(crafter, 99);

        Assert.IsFalse(_entityManager.Exists(request));
        Assert.AreEqual(13000001, _entityManager.GetComponentData<CrafterState>(crafter).SelectedRecipeId);
        Assert.AreEqual(0.5f, _entityManager.GetComponentData<CrafterState>(crafter).Progress);
        Assert.IsTrue(_entityManager.GetComponentData<CrafterState>(crafter).IsCraftingActive);
        Assert.AreEqual(1, _entityManager.GetComponentData<Storage>(crafter).SlotCount);
        Assert.AreEqual(1, _entityManager.GetBuffer<StorageSlotElement>(crafter)[0].Quantity);
        Assert.Greater(InventoryTestUtility.Count(_entityManager, crafter), 0);
        Assert.AreEqual(0, _entityManager.GetBuffer<ProductSlotElement>(crafter).Length);
        var currentSlots = _entityManager.GetBuffer<BuildingInputSlotElement>(crafter, true);
        Assert.AreEqual(1, currentSlots.Length);
        Assert.AreEqual(ItemIndex.Iron_Ore, currentSlots[0].ItemType);
        var after = _entityManager.GetComponentData<StorageFilter>(crafter);
        Assert.AreEqual(before.Mode, after.Mode);
        Assert.AreEqual(before.Mask, after.Mask);
        Assert.IsTrue(after.IsItemAllowed(ItemIndex.Iron_Ore));
        Assert.IsFalse(after.IsItemAllowed(ItemIndex.Copper_Ore));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ActualSpawn_RecipeSelection_BeltInput_Consumption_AndProductionConnect(bool closedOutputs)
    {
        if (closedOutputs)
        {
            using var owner = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
            var configs = _entityManager.GetBuffer<BuildingConfigElement>(owner.GetSingletonEntity());
            for (int index = 0; index < configs.Length; index++)
            {
                var row = configs[index];
                if (row.BuildingId != TestBuildingIds.Crafter) continue;
                row.ItemIO = new BuildingItemIOConfig { IsPresent = true, BeltInput = true, DroneInput = true };
                configs[index] = row;
            }
        }
        Entity crafter = SpawnCrafter();
        Assert.AreEqual(!closedOutputs, _entityManager.HasComponent<ProductOutputCursor>(crafter));
        Assert.AreEqual(!closedOutputs, _entityManager.HasComponent<BuildingItemOutputDecision>(crafter));
        Assert.AreEqual(closedOutputs, _entityManager.HasComponent<DroneOutputDisabled>(crafter));
        ChangeRecipe(crafter, 13000001);
        Entity ore = CreateBeltInput(ItemIndex.Iron_Ore);
        RunInputDecision();
        Assert.IsFalse(_entityManager.IsComponentEnabled<BuildingItemInputDecision>(ore));
        Run<CrafterRecipeCommandSystem>();
        Simulation.Playback(_commandEcb);
        RunInputDecision();
        Run<BuildingStorageInputReservationSystem>();
        ApplyInput();
        Assert.IsFalse(_entityManager.Exists(ore), "입고된 벨트 실물은 EndBuilding에서 소비된다.");
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, crafter, ItemIndex.Iron_Ore));

        Simulation.SetDeltaTime(GameConstants.MaxSimulationDeltaTime);
        Run<CrafterWorkPreparationSystem>();
        Run<CrafterDecisionSystem>();
        Run<CrafterExecutionSystem>();
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));
        Run<CrafterStateApplySystem>();
        Run<ItemLifecycleApplySystem>();
        Simulation.Playback(_applyEcb);

        float craftTime = GetCraftTime(13000001);
        int ticks = (int)math.ceil(craftTime / GameConstants.MaxSimulationDeltaTime) + 2;
        for (int i = 0; i < ticks && _entityManager.GetBuffer<ProductSlotElement>(crafter).Length == 0; i++)
        {
            Run<CrafterWorkPreparationSystem>();
            Run<CrafterDecisionSystem>();
            Run<CrafterExecutionSystem>();
            Run<CrafterStateApplySystem>();
            Run<ItemLifecycleApplySystem>();
            Simulation.Playback(_applyEcb);
        }

        Assert.AreEqual(1, _entityManager.GetBuffer<ProductSlotElement>(crafter).Length);
        var product = _entityManager.GetBuffer<ProductSlotElement>(crafter)[0];
        Assert.AreEqual(ItemIndex.Iron, product.ItemType);
        Assert.AreEqual(0, product.SlotIndex);
        Assert.AreEqual(1, product.Quantity);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));

        if (!closedOutputs) return;
        Entities.CreateStoredItem(crafter, ItemIndex.Iron_Ore, 0);
        ChangeRecipe(crafter, 13000002);
        Run<CrafterWorkPreparationSystem>();
        Run<CrafterDecisionSystem>();
        Assert.IsFalse(_entityManager.IsComponentEnabled<CrafterDecision>(crafter));
        Assert.AreEqual(CrafterStatusEnum.WaitingForByproductOutput,
            _entityManager.GetComponentData<CrafterStateDecision>(crafter).NextStatus);
        var retained = _entityManager.GetBuffer<ProductSlotElement>(crafter);
        Assert.AreEqual(2, retained.Length);
        Assert.AreEqual(ItemIndex.Iron, retained[0].ItemType);
        Assert.AreEqual(1, retained[0].Quantity);
        Assert.AreEqual(ItemIndex.Iron_Ore, retained[1].ItemType);
        Assert.AreEqual(1, retained[1].Quantity);
    }

    [Test]
    public void Invariant_AllowsEmptyUnselectedCrafter_ButRejectsZeroCapacityStorage()
    {
        SpawnCrafter();
        var validation = _world.GetOrCreateSystemManaged<WorldInvariantValidationSystem>();
        validation.Update();
        Assert.AreEqual(0, validation.TotalViolationCount);

        Entities.CreateStorage(new int2(10, 10), new int2(1, 1), DirectionEnum.Up, slotCount: 0);
        validation.Update();
        Assert.AreEqual(1, validation.TotalViolationCount);
    }

    [Test]
    public void Invariant_ZeroCrafterSlotsDependOnSelectedRecipeIngredients()
    {
        var config = RecipeConfigLoader.CreateDefaultConfig();
        var noMaterials = config.Recipes[0];
        noMaterials.Id = 99;
        noMaterials.IngredientCount = 0;
        noMaterials.OutputStart = config.Outputs.Count;
        config.Outputs.Add(config.Outputs[0]);
        config.Recipes.Add(noMaterials);
        _recipes = RecipeConfigLoader.PublishConfig(_entityManager, config);
        Entities.AllowAllConfiguredRecipes();
        Entity crafter = SpawnCrafter();
        ChangeRecipe(crafter, noMaterials.Id);
        Assert.AreEqual(noMaterials.Id, _entityManager.GetComponentData<CrafterState>(crafter).SelectedRecipeId);
        Assert.AreEqual(0, _entityManager.GetComponentData<Storage>(crafter).SlotCount);
        var validation = _world.GetOrCreateSystemManaged<WorldInvariantValidationSystem>();
        validation.Update();
        Assert.AreEqual(0, validation.TotalViolationCount);

        // 손상 상태 주입: 재료가 필요한 레시피를 선택했지만 이전의 빈 입력 레이아웃이 남았다.
        var state = _entityManager.GetComponentData<CrafterState>(crafter);
        state.SelectedRecipeId = config.Recipes[0].Id;
        _entityManager.SetComponentData(crafter, state);
        validation.Update();
        Assert.AreEqual(1, validation.TotalViolationCount);
    }

    [Test]
    public void Invariant_ZeroResearchSlotsDependOnPreparationAndConfiguredIngredients()
    {
        Entities.PrepareBuildingConfiguration(TestBuildingIds.ResearchBuilding);
        var spawn = _entityManager.CreateEntity(typeof(SpawnBuildingRequest));
        _entityManager.SetComponentData(spawn, new SpawnBuildingRequest(TestBuildingIds.ResearchBuilding, int2.zero));
        Run<BuildingLifecycleApplySystem>();
        Simulation.Playback(_applyEcb);
        using var buildings = _entityManager.CreateEntityQuery(typeof(ResearchCycleState));
        Entity building = buildings.GetSingletonEntity();
        Assert.IsFalse(_entityManager.IsComponentEnabled<ResearchInputConfigured>(building));
        var validation = _world.GetOrCreateSystemManaged<WorldInvariantValidationSystem>();
        validation.Update();
        Assert.AreEqual(0, validation.TotalViolationCount);

        Entity registry = _entityManager.CreateEntity(typeof(ResearchRegistry), typeof(ResearchIngredientElement));
        _entityManager.SetComponentEnabled<ResearchInputConfigured>(building, true);
        validation.Update();
        Assert.AreEqual(0, validation.TotalViolationCount);

        _entityManager.GetBuffer<ResearchIngredientElement>(registry).Add(new ResearchIngredientElement
        {
            ItemType = ItemIndex.Iron, Amount = 1
        });
        validation.Update();
        Assert.AreEqual(1, validation.TotalViolationCount);
    }

    [Test]
    public void Invariant_RejectsWrongMaterialInDedicatedSlot()
    {
        Entity crafter = SpawnCrafter();
        ChangeRecipe(crafter, 13000005);
        Entities.CreateStoredItem(crafter, ItemIndex.Iron_Stick, 1);
        var validation = _world.GetOrCreateSystemManaged<WorldInvariantValidationSystem>();
        validation.Update();
        Assert.Greater(validation.TotalViolationCount, 0);
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void SortedGroups_ActualCreation_Transport_Production_RecipeChange_AndClear(
        bool withCustomPrefab, bool fromConstruction)
    {
        var pipeline = Simulation.CreateCrafterPipeline();
        var validation = _world.GetExistingSystemManaged<WorldInvariantValidationSystem>();
        double elapsed = 0;
        System.Action step = () =>
        {
            elapsed += GameConstants.MaxSimulationDeltaTime;
            Simulation.SetDeltaTime(GameConstants.MaxSimulationDeltaTime, elapsed);
            Entities.PrepareSimulationConfiguration();
            pipeline.Update();
            _entityManager.CompleteAllTrackedJobs();
            Assert.AreEqual(0, validation.TotalViolationCount, "Every completed frame must preserve world invariants.");
        };

        Entity source = CreateCrafterSource(withCustomPrefab, fromConstruction);
        Entity feeder = Entities.CreateStorage(new int2(-1, 0), new int2(1, 1));
        Entity receiver = Entities.CreateStorage(new int2(4, 0), new int2(1, 1));
        Entity inputBelt = Entities.CreateBelt(int2.zero, DirectionEnum.Right);
        Entities.CreateBelt(new int2(3, 0), DirectionEnum.Right);
        step();
        Assert.IsFalse(_entityManager.Exists(source));
        using var crafterQuery = _entityManager.CreateEntityQuery(typeof(CrafterState));
        Entity crafter = crafterQuery.GetSingletonEntity();
        Assert.AreEqual(0, _entityManager.GetComponentData<Storage>(crafter).SlotCount);

        Entity spawn = _entityManager.CreateEntity(typeof(SpawnItemRequest));
        _entityManager.SetComponentData(spawn,
            new SpawnItemRequest(ItemIndex.Iron_Ore, feeder, ItemSpawnDestination.Storage));
        step();
        Assert.IsFalse(_entityManager.Exists(spawn));
        float beltSpeed = _entityManager.GetComponentData<BeltComponent>(inputBelt).Speed;
        int transportTicks = (int)math.ceil(1f / (beltSpeed * GameConstants.MaxSimulationDeltaTime)) + 5;
        StepUntil(step, () => TryFindWorldItem(ItemIndex.Iron_Ore, out var beltOre) &&
                            _entityManager.GetComponentData<BeltMovementState>(beltOre).Progress >= 1f,
            transportTicks);
        step();
        Assert.IsTrue(TryFindWorldItem(ItemIndex.Iron_Ore, out var ore));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));

        Entity recipeRequest = QueueRecipe(crafter, 13000001);
        step();
        Assert.IsFalse(_entityManager.Exists(recipeRequest));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));
        Assert.IsTrue(_entityManager.Exists(ore), "The ore must stay on its belt during the recipe apply tick.");
        step();
        Assert.Greater(InventoryTestUtility.Count(_entityManager, crafter), 0);
        Assert.AreEqual(1, _entityManager.GetBuffer<StorageSlotElement>(crafter)[0].Quantity);
        Assert.IsFalse(_entityManager.GetComponentData<CrafterState>(crafter).IsCraftingActive);
        step();
        Assert.IsFalse(_entityManager.Exists(ore), "Consumption must finish at the normal EndStateApply boundary.");
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));
        Assert.IsTrue(_entityManager.GetComponentData<CrafterState>(crafter).IsCraftingActive);

        float craftTime = GetCraftTime(13000001);
        float speed = _entityManager.GetComponentData<CrafterState>(crafter).Speed;
        int craftingTicks = (int)math.ceil(craftTime /
                                         (speed * GameConstants.MaxSimulationDeltaTime)) + 3;
        StepUntil(step, () => _entityManager.GetBuffer<ProductSlotElement>(crafter).Length == 1, craftingTicks);
        var product = _entityManager.GetBuffer<ProductSlotElement>(crafter)[0];
        Assert.AreEqual(ItemIndex.Iron, product.ItemType);
        Assert.AreEqual(0, product.SlotIndex);
        step();
        Assert.AreEqual(0, _entityManager.GetBuffer<ProductSlotElement>(crafter).Length);
        StepUntil(step, () => InventoryTestUtility.Count(_entityManager, receiver, ItemIndex.Iron) > 0,
            transportTicks);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, receiver, ItemIndex.Iron));

        // 다음 입고가 끝난 직후 레시피를 바꿔, 선소비 전 잔여물이 정상 출력 경로로 배출되는지 확인한다.
        Entity secondSpawn = _entityManager.CreateEntity(typeof(SpawnItemRequest));
        _entityManager.SetComponentData(secondSpawn,
            new SpawnItemRequest(ItemIndex.Iron_Ore, feeder, ItemSpawnDestination.Storage));
        step();
        
        StepUntil(step, () => InventoryTestUtility.Count(_entityManager, crafter, ItemIndex.Iron_Ore) > 0,
            transportTicks);
        Entity change = QueueRecipe(crafter, 13000002);
        step();
        Assert.IsFalse(_entityManager.Exists(change));
        Assert.AreEqual(CrafterStatusEnum.WaitingForByproductOutput,
            _entityManager.GetComponentData<CrafterState>(crafter).Status);
        Assert.IsFalse(_entityManager.GetComponentData<CrafterState>(crafter).IsCraftingActive);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));
        Assert.AreEqual(ItemIndex.Copper_Ore, _entityManager.GetBuffer<BuildingInputSlotElement>(crafter)[0].ItemType);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));
        StepUntil(step, () => InventoryTestUtility.Count(_entityManager, receiver, ItemIndex.Iron_Ore) > 0,
            transportTicks);
        Assert.AreEqual(CrafterStatusEnum.WaitingForInput, _entityManager.GetComponentData<CrafterState>(crafter).Status);
        Assert.AreEqual(2, InventoryTestUtility.Count(_entityManager, receiver));

        Entity clear = QueueRecipe(crafter, 0);
        step();
        Assert.IsFalse(_entityManager.Exists(clear));
        Assert.AreEqual(0, _entityManager.GetComponentData<Storage>(crafter).SlotCount);
        Assert.AreEqual(0, _entityManager.GetBuffer<BuildingInputSlotElement>(crafter).Length);
        Assert.AreEqual(CrafterStatusEnum.NoRecipe, _entityManager.GetComponentData<CrafterState>(crafter).Status);
        Assert.IsFalse(_entityManager.IsComponentEnabled<CrafterDecision>(crafter));
        Assert.IsFalse(_entityManager.IsComponentEnabled<CrafterStateDecision>(crafter));
    }

    private static void StepUntil(System.Action step, System.Func<bool> condition, int maximumTicks)
    {
        for (int tick = 0; tick < maximumTicks && !condition(); tick++)
        {
            step();
        }

        Assert.IsTrue(condition(), $"Pipeline did not reach the expected state within {maximumTicks} ticks.");
    }

    private Entity QueueRecipe(Entity crafter, int recipeId)
    {
        Entity request = _entityManager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        _entityManager.SetComponentData(request, new ChangeCrafterRecipeRequest(crafter, recipeId));
        return request;
    }

    private Entity SpawnCrafter(bool withCustomPrefab = false, bool fromConstruction = false)
    {
        // 직접 스폰과 현장 완공 경로를 분리 호출하여 ECB 이후 생성물의 런타임 초기화를 확인한다.
        Entity source = CreateCrafterSource(withCustomPrefab, fromConstruction);
        if (fromConstruction)
        {
            Run<ConstructionLifecycleApplySystem>();
        }
        else
        {
            Run<BuildingLifecycleApplySystem>();
        }

        Simulation.Playback(_applyEcb);
        Assert.IsFalse(_entityManager.Exists(source));
        using var query = _entityManager.CreateEntityQuery(typeof(CrafterState));
        Entity crafter = query.GetSingletonEntity();
        Entities.PrepareIsolatedPowerSupply(crafter);
        return crafter;
    }

    private Entity CreateCrafterSource(bool withCustomPrefab, bool fromConstruction)
    {
        Entities.PrepareBuildingConfiguration(TestBuildingIds.Crafter);
        if (_recipes == Entity.Null)
        {
            _recipes = RecipeInitSystem.InitializeRecipeRegistry(_entityManager);
            Entities.AllowAllConfiguredRecipes();
        }

        if (withCustomPrefab)
        {
            // ECS 모의 prefab: 기존 상태를 스폰 시 올바르게 초기화하는지도 확인한다.
            Entity prefab = _entityManager.CreateEntity(typeof(Prefab), typeof(LocalTransform), typeof(CrafterState),
                typeof(CrafterDecision), typeof(CrafterStateDecision), typeof(BuildingItemOutputDecision),
                typeof(Storage), typeof(StorageFilter));
            _entityManager.SetComponentData(prefab, new CrafterState(13000005));
            _entityManager.SetComponentData(prefab, new Storage(9));
            _entityManager.AddBuffer<BuildingInputSlotElement>(prefab).Add(new BuildingInputSlotElement(ItemIndex.Coal));
            TestPrefabDatabaseFactory.RemoveDatabase<BuildingPrefabDatabase>(_entityManager);
            Entity database = _entityManager.CreateEntity(typeof(BuildingPrefabDatabase));
            _entityManager.AddBuffer<BuildingPrefabElement>(database)
                .Add(new BuildingPrefabElement(prefab, TestBuildingIds.Crafter));
        }

        Entity source = _entityManager.CreateEntity();
        if (fromConstruction)
        {

            _entityManager.AddComponentData(source, new ConstructionSite(targetBuildingId: TestBuildingIds.Crafter));
            _entityManager.AddComponentData(source, new GridPosition(new int2(1, 0)));
            _entityManager.AddComponentData(source, new Direction(DirectionEnum.Up));
            _entityManager.AddComponentData(source, new BuildingFootprint(new int2(2, 2)));
            _entityManager.AddComponentData(source, default(PlacementStamp));
            _entityManager.AddBuffer<ConstructionMaterialRequirementElement>(source);
            InventoryTestUtility.Initialize(_entityManager, source);
        }
        else
        {
            _entityManager.AddComponentData(source, new SpawnBuildingRequest(TestBuildingIds.Crafter, new int2(1, 0)));
        }

        return source;
    }

    private Entity ChangeRecipe(Entity crafter, int recipeId)
    {
        Entity request = _entityManager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        _entityManager.SetComponentData(request, new ChangeCrafterRecipeRequest(crafter, recipeId));
        Run<CrafterRecipeCommandSystem>();
        Simulation.Playback(_commandEcb);
        return request;
    }

    private bool TryFindWorldItem(ItemIndex type, out Entity found)
    {
        using var query = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        using var items = query.ToEntityArray(Allocator.Temp);
        foreach (var item in items)
        {
            if (_entityManager.GetComponentData<ItemIdentity>(item).Type != type) continue;
            found = item;
            return true;
        }
        found = Entity.Null;
        return false;
    }

    private Entity CreateBeltInput(ItemIndex type)
    {
        Entities.CreateBelt(int2.zero, DirectionEnum.Right);
        Entity request = _entityManager.CreateEntity(typeof(SpawnItemRequest));
        _entityManager.SetComponentData(request, new SpawnItemRequest(type, int2.zero));
        Run<ItemLifecycleApplySystem>();
        Simulation.Playback(_applyEcb);

        using var query = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        using var items = query.ToEntityArray(Allocator.Temp);
        foreach (Entity item in items)
        {

            _entityManager.SetComponentData(item, new BeltMovementState(1f));
            _entityManager.SetComponentEnabled<BeltMovementState>(item, true);
            return item;
        }

        Assert.Fail("World item spawn did not produce a belt input candidate.");
        return Entity.Null;
    }

    private Entity CreateReservationCandidate(Entity crafter, ItemIndex type)
    {
        Entity item = Entities.CreateBeltItem(int2.zero, DirectionEnum.Right, 1f, 0f, type);
        _entityManager.SetComponentData(item, new BuildingItemInputDecision
        {
            CanDeposit = true,
            TargetBuilding = crafter,
            TargetSlotIndex = -1
        });
        _entityManager.SetComponentEnabled<BuildingItemInputDecision>(item, true);
        return item;
    }

    private void RunInputDecision()
    {
        Run<BuildingSpatialSyncSystem>();
        Run<BeltSpatialSyncSystem>();
        Run<BuildingItemInputDecisionSystem>();
    }

    private void ApplyInput()
    {
        Run<BuildingItemStorageApplySystem>();
        Run<ItemLifecycleApplySystem>();
        Simulation.Playback(_applyEcb);
    }

    private void Run<T>() where T : unmanaged, ISystem
    {
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<T>());
    }

    private void DestroyRegistryEntities()
    {
        _entityManager.CompleteAllTrackedJobs();
        using var recipes = _entityManager.CreateEntityQuery(typeof(RecipeRegistry));
        using var items = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        _entityManager.DestroyEntity(recipes.GetSingletonEntity());
        _entityManager.DestroyEntity(items.GetSingletonEntity());
    }

    private int GetMaxStack(ItemIndex itemType)
    {
        return ItemRegistry.GetMaxStack(_entityManager.GetBuffer<ItemConfigElement>(_items, true), itemType);
    }

    private float GetCraftTime(int recipeId)
    {
        var recipes = _entityManager.GetBuffer<RecipeConfigElement>(_recipes, true);
        Assert.IsTrue(RecipeConfigLookupUtility.TryGetRecipeIndex(recipes, recipeId, out int recipeIndex));
        return recipes[recipeIndex].CraftTime;
    }
}
