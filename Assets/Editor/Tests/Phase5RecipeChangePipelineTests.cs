using NUnit.Framework;
using PlanetMiner.Config;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: 레시피 변경의 잔여 재료 배출과 입고 차단/복귀에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: 제작기/벨트 재료를 준비해 Command/Decision/StateApply 및 ECB 전후의 필터·버퍼·WaitingForByproductOutput 상태를 검사한다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase5RecipeChangePipelineTests : EcsWorldTestFixture
{
    private SystemHandle _crafterCommandHandle;
    private SystemHandle _crafterDecisionHandle;
    private SystemHandle _crafterStateApplyHandle;
    private SystemHandle _inputDecisionHandle;
    private SystemHandle _buildingSpatialSyncHandle;
    private SystemHandle _beltSpatialSyncHandle;
    private EndCommandEntityCommandBufferSystem _endCommandEcb;
    private EndBuildingEntityCommandBufferSystem _endStateApplyEcb;

    [SetUp]
    public override void SetUp()
    {
        base.SetUp();

        // 1. 아이템 및 레시피 레지스트리 초기화
        ItemConfigInitSystem.InitializeItemRegistry(_entityManager);
        PrepareProductFluidDefinitions();
        Entities.PrepareBuildingConfiguration(TestBuildingIds.Crafter);
        RecipeInitSystem.InitializeRecipeRegistry(_entityManager);
        Entities.AllowAllConfiguredRecipes();

        // 2. 시스템 핸들 획득
        _crafterCommandHandle = _world.GetOrCreateSystem(typeof(CrafterRecipeCommandSystem));
        _crafterDecisionHandle = _world.GetOrCreateSystem(typeof(CrafterDecisionSystem));
        _crafterStateApplyHandle = _world.GetOrCreateSystem(typeof(CrafterStateApplySystem));
        _inputDecisionHandle = _world.GetOrCreateSystem(typeof(BuildingItemInputDecisionSystem));
        _buildingSpatialSyncHandle = _world.GetOrCreateSystem(typeof(BuildingSpatialSyncSystem));
        _beltSpatialSyncHandle = _world.GetOrCreateSystem(typeof(BeltSpatialSyncSystem));
        _endCommandEcb = _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
        _endStateApplyEcb = _world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
    }

    private Entity CreateCrafter(int2 position, int recipeId = 13000001)
    {
        return Entities.CreateCrafter(position, recipeId);
    }

    private Entity CreateBelt(int2 position, DirectionEnum direction)
        => Entities.CreateBelt(position, direction);

    private Entity CreateBeltItem(int2 position, DirectionEnum direction, float progress, ItemIndex itemType)
    {
        Entities.CreateBelt(position, direction);
        return Entities.CreateBeltItem(position, direction, progress, 0.0f, itemType);
    }

    private void SyncSpatialIndices()
    {
        // 변경 전/후 판단이 같은 건물/벨트 입력을 읽도록 Sync와 fence 완료를 명시한다.
        _buildingSpatialSyncHandle.Update(_world.Unmanaged);
        var buildingFence = _world.EntityManager.CreateEntityQuery(typeof(BuildingSpatialIndexFence)).GetSingletonRW<BuildingSpatialIndexFence>();
        buildingFence.ValueRW.State.Complete();

        _beltSpatialSyncHandle.Update(_world.Unmanaged);
        var beltFence = _world.EntityManager.CreateEntityQuery(typeof(BeltSpatialIndexFence)).GetSingletonRW<BeltSpatialIndexFence>();
        beltFence.ValueRW.State.Complete();
    }

    [Test]
    public void Test01_RecipeChange_EntersWaitingForByproductOutput_BlocksBeltDeposit()
    {
        // 두 전용 슬롯에 합법적으로 보관한 잔여 스택이 새 레시피에서 어떻게 이동하는지 검사한다.
        var crafter = CreateCrafter(new int2(1, 0), recipeId: 13000005);
        Entities.CreateStoredItem(crafter, ItemIndex.Iron_Stick, 0);
        Entities.CreateStoredItem(crafter, ItemIndex.Iron_Stick, 0);
        Entities.CreateStoredItem(crafter, ItemIndex.Copper_Stick, 1);
        Assert.AreEqual(2, InventoryTestUtility.Count(_entityManager, crafter, ItemIndex.Iron_Stick));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, crafter, ItemIndex.Copper_Stick));

        // (0, 0) 벨트에서 (1, 0) Crafter로 향하는 아이템(새 레시피 재료인 Copper_Ore) 배치 (Progress = 1.0f)
        var beltItem = CreateBeltItem(new int2(0, 0), DirectionEnum.Right, 1.0f, ItemIndex.Copper_Ore);

        SyncSpatialIndices();

        // Act: Recipe 13000002 (Copper)로 변경 요청 발행
        var reqEntity = _entityManager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        _entityManager.SetComponentData(reqEntity, new ChangeCrafterRecipeRequest(crafter, newRecipeId: 13000002));

        // Phase 1 CommandGroup 실행
        _crafterCommandHandle.Update(_world.Unmanaged);
        _endCommandEcb.Update();

        var storedBufferAfter = _entityManager.GetBuffer<StorageSlotElement>(crafter);
        Assert.AreEqual(1, storedBufferAfter.Length, "새 구리 레시피의 빈 입력 슬롯 하나를 유지한다.");
        Assert.AreEqual(0, storedBufferAfter[0].Quantity);
        Assert.AreEqual(ItemIndex.None, storedBufferAfter[0].ItemType);
        var productBuffer = _entityManager.GetBuffer<ProductSlotElement>(crafter);
        Assert.AreEqual(2, productBuffer.Length);
        Assert.AreEqual(1, productBuffer[0].SlotIndex);
        Assert.AreEqual(ItemIndex.Iron_Stick, productBuffer[0].ItemType);
        Assert.AreEqual(2, productBuffer[0].Quantity);
        Assert.AreEqual(2, productBuffer[1].SlotIndex);
        Assert.AreEqual(ItemIndex.Copper_Stick, productBuffer[1].ItemType);
        Assert.AreEqual(1, productBuffer[1].Quantity);

        var state = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.AreEqual(13000002, state.ActiveRecipeId);
        Assert.AreEqual(13000002, state.SelectedRecipeId);
        Assert.AreEqual(CrafterStatusEnum.WaitingForByproductOutput, state.Status);

        // Assert 2: StorageFilter는 Copper_Ore 허용으로 즉시 갱신되었는지 확인
        var filter = _entityManager.GetComponentData<StorageFilter>(crafter);
        Assert.AreEqual(StorageFilterMode.Whitelist, filter.Mode);
        Assert.IsTrue(filter.IsItemAllowed(ItemIndex.Copper_Ore));
        Assert.IsFalse(filter.IsItemAllowed(ItemIndex.Iron_Ore));
        Assert.IsFalse(_entityManager.Exists(reqEntity), "Recipe change request must be consumed.");

        // Act 2: Phase 2 BuildingDecisionGroup 실행 (BuildingItemInputDecisionSystem)
        _inputDecisionHandle.Update(_world.Unmanaged);

        // Assert 3: 새 레시피의 재료(Copper_Ore)이고 필터가 허용하더라도,
        // Crafter가 WaitingForByproductOutput 상태이므로 입고가 차단(CanDeposit == false)되어야 함!
        var inputDecision = _entityManager.GetComponentData<BuildingItemInputDecision>(beltItem);
        Assert.IsFalse(inputDecision.CanDeposit, "Input must be blocked while Crafter is WaitingForByproductOutput.");
        Assert.AreEqual(Entity.Null, inputDecision.TargetBuilding);

        _crafterCommandHandle.Update(_world.Unmanaged);
        _endCommandEcb.Update();
        Assert.IsFalse(_entityManager.HasComponent<CrafterRecipeInputHold>(crafter));
        _inputDecisionHandle.Update(_world.Unmanaged);
        Assert.IsFalse(_entityManager.GetComponentData<BuildingItemInputDecision>(beltItem).CanDeposit,
            "Residual output must still block belt input after the recipe hold expires.");
    }

    [Test]
    public void PastingCurrentRecipePreservesPaidCycleAndWaitingInputs()
    {
        CreateGameplayPrefabDatabases();
        var crafter = CreateCrafter(int2.zero);
        Entities.PrepareIsolatedPowerSupply(crafter);
        Entities.CreateStoredItem(crafter, ItemIndex.Iron_Ore, 0);
        Simulation.Update(_world.GetOrCreateSystem<CrafterWorkPreparationSystem>());
        Simulation.Update(_crafterDecisionHandle);
        Simulation.Update(_world.GetOrCreateSystem<CrafterExecutionSystem>(), 0.25f);
        _endStateApplyEcb.Update();
        Simulation.UpdateAndComplete(_crafterStateApplyHandle);
        _endStateApplyEcb.Update();
        var paid = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.IsTrue(paid.IsCraftingActive);
        Assert.Greater(paid.Progress, 0);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));

        Entities.CreateStoredItem(crafter, ItemIndex.Iron_Ore, 0);
        _entityManager.AddComponentData(crafter, new ProductOutputCursor(2) { NextSlot = 1 });
        Assert.IsTrue(BuildingToolWorld.TryCapture(_entityManager, crafter, out var copy));
        var request = BuildingSettingsUtility.Submit(_entityManager, crafter, copy.Settings);
        _entityManager.AddComponent<WorldUiRequestOwner>(request);
        Simulation.UpdateAndComplete(_crafterCommandHandle);
        _endCommandEcb.Update();

        Assert.IsFalse(_entityManager.HasComponent<ChangeCrafterRecipeRequest>(request));
        Assert.AreEqual(1, _entityManager.GetComponentData<WorldUiBuildingCommandResult>(request).AcceptedCount);
        Assert.AreEqual(1, _entityManager.GetComponentData<ProductOutputCursor>(crafter).NextSlot);
        Assert.AreEqual(paid, _entityManager.GetComponentData<CrafterState>(crafter));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, crafter, ItemIndex.Iron_Ore));
        Assert.IsTrue(_entityManager.GetBuffer<ProductSlotElement>(crafter).IsEmpty);
        Assert.IsFalse(_entityManager.HasComponent<CrafterRecipeInputHold>(crafter));
    }

    [TestCase(false, 13000002)]
    [TestCase(true, 13000002)]
    [TestCase(true, 0)]
    [TestCase(true, 13000001)]
    public void CompletionRecipePrecedesThePlayersChoiceRegardlessOfArchetypeOrder(bool uiArchetypeFirst, int chosen)
    {
        var crafter = CreateCrafter(int2.zero, 0);
        if (uiArchetypeFirst)
        {
            _entityManager.CreateArchetype(typeof(ChangeCrafterRecipeRequest), typeof(WorldUiRequestOwner));
        }
        var completion = _entityManager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        _entityManager.SetComponentData(completion, new ChangeCrafterRecipeRequest(crafter, 13000001,
            CrafterRecipeRequestSourceEnum.Construction));
        var request = BuildingSettingsUtility.Submit(_entityManager, crafter,
            new PlannedBuildingSettings { HasRecipe = true, RecipeId = chosen });
        Assert.AreNotEqual(Entity.Null, request);
        _entityManager.AddComponent<WorldUiRequestOwner>(request);

        Simulation.UpdateAndComplete(_crafterCommandHandle);
        Assert.IsFalse(_entityManager.HasComponent<CrafterRecipeInputHold>(crafter));
        _endCommandEcb.Update();

        Assert.IsFalse(_entityManager.Exists(completion));
        Assert.IsFalse(_entityManager.HasComponent<ChangeCrafterRecipeRequest>(request));
        Assert.AreEqual(1, _entityManager.GetComponentData<WorldUiBuildingCommandResult>(request).AcceptedCount);
        Assert.AreEqual(chosen, _entityManager.GetComponentData<CrafterState>(crafter).SelectedRecipeId);
        Assert.AreEqual(chosen == 0 ? 0 : 1, _entityManager.GetBuffer<BuildingInputSlotElement>(crafter).Length);
        Assert.IsTrue(_entityManager.HasComponent<CrafterRecipeInputHold>(crafter));
        Simulation.UpdateAndComplete(_crafterCommandHandle);
        _endCommandEcb.Update();
        Assert.IsFalse(_entityManager.HasComponent<CrafterRecipeInputHold>(crafter));
    }

    [TestCase(13000001, BuiltInItemEnum.Iron_Ore)]
    [TestCase(13000002, BuiltInItemEnum.Copper_Ore)]
    public void RecipeApplyWithEmptyInventoryHoldsBeltInputUntilNextCommand(int recipeId, BuiltInItemEnum ingredient)
    {
        var crafter = CreateCrafter(new int2(1, 0));
        var beltItem = CreateBeltItem(int2.zero, DirectionEnum.Right, 1, ingredient);
        SyncSpatialIndices();

        void ApplyRecipe()
        {
            var request = _entityManager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
            _entityManager.SetComponentData(request, new ChangeCrafterRecipeRequest(crafter, recipeId));
            _crafterCommandHandle.Update(_world.Unmanaged);
            _endCommandEcb.Update();
            Assert.AreEqual(CrafterStatusEnum.Idle, _entityManager.GetComponentData<CrafterState>(crafter).Status);
            Assert.IsTrue(_entityManager.HasComponent<CrafterRecipeInputHold>(crafter));
            _inputDecisionHandle.Update(_world.Unmanaged);
            Assert.IsFalse(_entityManager.GetComponentData<BuildingItemInputDecision>(beltItem).CanDeposit);
        }

        ApplyRecipe();
        ApplyRecipe();
        _crafterCommandHandle.Update(_world.Unmanaged);
        _endCommandEcb.Update();
        Assert.IsFalse(_entityManager.HasComponent<CrafterRecipeInputHold>(crafter));
        _inputDecisionHandle.Update(_world.Unmanaged);
        Assert.AreEqual(crafter, _entityManager.GetComponentData<BuildingItemInputDecision>(beltItem).TargetBuilding);
        Assert.IsTrue(_entityManager.GetComponentData<BuildingItemInputDecision>(beltItem).CanDeposit);
    }

    [Test]
    public void Test02_WhenProductBufferBecomesEmpty_CrafterReturnsToIdle_AndAcceptsNewIngredient()
    {
        // Arrange: (1, 0) Crafter에 WaitingForByproductOutput 상태 설정 및 ProductItem 1개 존재
        var crafter = CreateCrafter(new int2(1, 0), recipeId: 13000002);
        var state = _entityManager.GetComponentData<CrafterState>(crafter);
        state.SelectedRecipeId = 13000002;
        state.ActiveRecipeId = 13000002;
        state.Status = CrafterStatusEnum.WaitingForByproductOutput;
        _entityManager.SetComponentData(crafter, state);

        var filter = new StorageFilter(StorageFilterMode.Whitelist);
        filter.Mask.Set((int)ItemIndex.Copper_Ore, true);
        _entityManager.SetComponentData(crafter, filter);

        var productBuffer = _entityManager.GetBuffer<ProductSlotElement>(crafter);
        productBuffer.Add(new ProductSlotElement(1, ItemIndex.Iron_Ore, 1));

        var beltItem = CreateBeltItem(new int2(0, 0), DirectionEnum.Right, 1.0f, ItemIndex.Copper_Ore);
        SyncSpatialIndices();

        // 1. 출력 버퍼가 차 있는 동안 Decision은 WaitingForByproductOutput 유지를 결정
        _crafterDecisionHandle.Update(_world.Unmanaged);
        var stateDecision = _entityManager.GetComponentData<CrafterStateDecision>(crafter);
        Assert.AreEqual(CrafterStatusEnum.WaitingForByproductOutput, stateDecision.NextStatus);
        Assert.IsTrue(_entityManager.IsComponentEnabled<CrafterStateDecision>(crafter));

        _crafterStateApplyHandle.Update(_world.Unmanaged);
        _endStateApplyEcb.Update();
        state = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.AreEqual(CrafterStatusEnum.WaitingForByproductOutput, state.Status);

        // EndStateApply playback 이후 DynamicBuffer handle을 다시 획득.
        productBuffer = _entityManager.GetBuffer<ProductSlotElement>(crafter);

        // 2. 출력 버퍼가 완전히 비워짐
        productBuffer.Clear();

        // 3. Decision은 다음 상태를 WaitingForInput으로 계산하지만 Persistent State는 아직 변경하지 않음
        _crafterDecisionHandle.Update(_world.Unmanaged);
        stateDecision = _entityManager.GetComponentData<CrafterStateDecision>(crafter);
        state = _entityManager.GetComponentData<CrafterState>(crafter);

        Assert.AreEqual(CrafterStatusEnum.WaitingForInput, stateDecision.NextStatus);
        Assert.IsTrue(_entityManager.IsComponentEnabled<CrafterStateDecision>(crafter));
        Assert.AreEqual(
            CrafterStatusEnum.WaitingForByproductOutput,
            state.Status,
            "Decision phase must not mutate persistent CrafterState.Status.");

        // 4. 같은 프레임의 BuildingItemInputDecision은 기존 State를 읽으므로 입고가 한 프레임 더 차단됨
        _inputDecisionHandle.Update(_world.Unmanaged);
        var inputDecision = _entityManager.GetComponentData<BuildingItemInputDecision>(beltItem);
        Assert.IsFalse(inputDecision.CanDeposit, "Input remains blocked until StateApply commits the new Crafter status.");

        // 5. StateApply에서 WaitingForInput 반영
        _crafterStateApplyHandle.Update(_world.Unmanaged);
        _endStateApplyEcb.Update();
        state = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.AreEqual(CrafterStatusEnum.WaitingForInput, state.Status);
        Assert.IsFalse(_entityManager.IsComponentEnabled<CrafterStateDecision>(crafter));

        // 6. 다음 Decision 프레임부터 새 레시피 재료 입고 허용
        _inputDecisionHandle.Update(_world.Unmanaged);
        inputDecision = _entityManager.GetComponentData<BuildingItemInputDecision>(beltItem);
        Assert.IsTrue(inputDecision.CanDeposit, "Belt item should be accepted after the StateApply status transition.");
        Assert.AreEqual(crafter, inputDecision.TargetBuilding);
    }
    [Test]
    public void OtherCraftingBuildingCannotSelectRecipeByPasteOrDirectRequest()
    {
        var crafter = Entities.CreateCrafter(int2.zero, 13000001);
        _entityManager.AddComponentData(crafter, new ProductOutputCursor(2) { NextSlot = 1 });
        var before = _entityManager.GetComponentData<CrafterState>(crafter);
        before.Progress = .5f;
        before.IsCraftingActive = true;
        _entityManager.SetComponentData(crafter, before);
        Entities.CreateStoredItem(crafter, ItemIndex.Iron_Ore, 0);

        using var registry = _entityManager.CreateEntityQuery(typeof(RecipeRegistry));
        var recipes = _entityManager.GetBuffer<RecipeConfigElement>(registry.GetSingletonEntity());
        Assert.IsTrue(RecipeConfigLookupUtility.TryGetRecipeIndex(recipes, 13000002, out int index));
        var foreign = recipes[index];
        foreign.BuildingId = 11000999;
        recipes[index] = foreign;
        var settings = new PlannedBuildingSettings { HasRecipe = true, RecipeId = foreign.Id };
        Assert.AreEqual(Entity.Null, BuildingSettingsUtility.Submit(_entityManager, crafter, settings));
        using var buildingRegistry = _entityManager.CreateEntityQuery(typeof(BuildingConfig));
        var buildings = _entityManager.GetBuffer<BuildingConfigElement>(buildingRegistry.GetSingletonEntity(), true);
        Assert.IsTrue(BuildingConfigLookupUtility.TryGetConfig(buildings, TestBuildingIds.Crafter, out var planned));
        var read = new BuildingSettingsUtility.SettingsReadContext(_entityManager);
        Assert.IsFalse(BuildingSettingsUtility.IsAllowed(planned, settings, ref read));
        planned.BuildingId = foreign.BuildingId;
        Assert.IsTrue(BuildingSettingsUtility.IsAllowed(planned, settings, ref read));

        var request = _entityManager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        _entityManager.SetComponentData(request, new ChangeCrafterRecipeRequest(crafter, foreign.Id));
        Simulation.UpdateAndComplete(_crafterCommandHandle);
        _endCommandEcb.Update();
        Assert.IsFalse(_entityManager.Exists(request));
        Assert.AreEqual(1, _entityManager.GetComponentData<ProductOutputCursor>(crafter).NextSlot);
        Assert.AreEqual(before, _entityManager.GetComponentData<CrafterState>(crafter));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, crafter, ItemIndex.Iron_Ore));
        Assert.IsFalse(_entityManager.HasComponent<CrafterRecipeInputHold>(crafter));
    }

    [TestCase(-1, true)]
    [TestCase(int.MinValue, false)]
    [TestCase(int.MaxValue, true)]
    public void InvalidRecipePreservesPaidCycleAndAllInputs(int recipeId, bool uiOwned)
    {
        var crafter = CreateCrafter(int2.zero);
        var before = _entityManager.GetComponentData<CrafterState>(crafter);
        before.IsCraftingActive = true;
        before.Progress = .5f;
        before.WorkRemainder = .125d;
        _entityManager.SetComponentData(crafter, before);
        Entities.CreateStoredItem(crafter, ItemIndex.Iron_Ore, 0);
        var fluid = new FluidInventoryElement { FluidId = 16000001, Mode = FluidInventoryMode.Input, Amount = 3 };
        _entityManager.AddBuffer<FluidInventoryElement>(crafter).Add(fluid);
        var filter = _entityManager.GetComponentData<StorageFilter>(crafter);
        var input = _entityManager.GetBuffer<BuildingInputSlotElement>(crafter)[0];
        var request = _entityManager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        _entityManager.SetComponentData(request, new ChangeCrafterRecipeRequest(crafter, recipeId));
        if (uiOwned) _entityManager.AddComponent<WorldUiRequestOwner>(request);
        if (recipeId > 0)
        {
            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error,
                $"[CrafterRecipeCommandSystem] Unknown recipe {recipeId}. Recipe change rejected.");
        }

        Simulation.UpdateAndComplete(_crafterCommandHandle);
        _endCommandEcb.Update();

        Assert.AreEqual(uiOwned, _entityManager.Exists(request));
        if (uiOwned)
        {
            Assert.IsFalse(_entityManager.HasComponent<ChangeCrafterRecipeRequest>(request));
            Assert.AreEqual(0, _entityManager.GetComponentData<WorldUiBuildingCommandResult>(request).AcceptedCount);
        }
        Assert.AreEqual(before, _entityManager.GetComponentData<CrafterState>(crafter));
        Assert.AreEqual(filter, _entityManager.GetComponentData<StorageFilter>(crafter));
        Assert.AreEqual(input, _entityManager.GetBuffer<BuildingInputSlotElement>(crafter)[0]);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, crafter, ItemIndex.Iron_Ore));
        Assert.AreEqual(fluid, _entityManager.GetBuffer<FluidInventoryElement>(crafter)[0]);
        Assert.IsTrue(_entityManager.GetBuffer<ProductSlotElement>(crafter).IsEmpty);
        Assert.IsFalse(_entityManager.HasComponent<CrafterRecipeInputHold>(crafter));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DemolitionApprovalPrecedesSettingsRegardlessOfRequestOrder(bool demolitionFirst)
    {
        var commands = _world.GetOrCreateSystemManaged<CommandGroup>();
        commands.AddSystemToUpdateList(_crafterCommandHandle);
        commands.AddSystemToUpdateList(_world.GetOrCreateSystem<StorageFilterCommandSystem>());
        commands.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingDemolitionCommandSystem>());
        commands.AddSystemToUpdateList(_endCommandEcb);
        commands.SortSystems();

        var crafter = CreateCrafter(int2.zero);
        var before = _entityManager.GetComponentData<CrafterState>(crafter);
        before.IsCraftingActive = true;
        before.Progress = .5f;
        _entityManager.SetComponentData(crafter, before);
        Entities.CreateStoredItem(crafter, ItemIndex.Iron_Ore, 0);
        var warehouse = Entities.CreateStorage(new int2(2, 0), new int2(1, 1),
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        var protectedCrafter = CreateCrafter(new int2(4, 0));
        _entityManager.AddComponent<IndestructibleBuilding>(protectedCrafter);
        var completed = CreateCrafter(new int2(6, 0), 0);

        void RequestDemolition()
        {
            DroneTaskRequestUtility.SubmitBuildingDemolition(_entityManager, crafter);
            DroneTaskRequestUtility.SubmitBuildingDemolition(_entityManager, warehouse);
            DroneTaskRequestUtility.SubmitBuildingDemolition(_entityManager, protectedCrafter);
            DroneTaskRequestUtility.SubmitBuildingDemolition(_entityManager, completed);
        }

        if (demolitionFirst) RequestDemolition();
        var selection = new PlannedBuildingSettings { HasRecipe = true, RecipeId = 13000002 };
        var recipe = BuildingSettingsUtility.Submit(_entityManager, crafter, selection);
        var other = BuildingSettingsUtility.Submit(_entityManager, protectedCrafter, selection);
        var filter = BuildingSettingsUtility.Submit(_entityManager, warehouse, new PlannedBuildingSettings
        {
            HasStorageFilter = true, Filter = new StorageFilter(StorageFilterMode.Whitelist)
        });
        var completion = _entityManager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        _entityManager.SetComponentData(completion, new ChangeCrafterRecipeRequest(completed, 13000001,
            CrafterRecipeRequestSourceEnum.Construction));
        _entityManager.AddComponent<WorldUiRequestOwner>(recipe);
        _entityManager.AddComponent<WorldUiRequestOwner>(other);
        _entityManager.AddComponent<WorldUiRequestOwner>(filter);
        if (!demolitionFirst) RequestDemolition();
        commands.Update();

        Assert.IsTrue(_entityManager.HasComponent<PendingBuildingDemolition>(crafter));
        Assert.IsTrue(_entityManager.HasComponent<PendingBuildingDemolition>(warehouse));
        Assert.IsTrue(_entityManager.HasComponent<PendingBuildingDemolition>(completed));
        Assert.IsFalse(_entityManager.Exists(completion));
        Assert.AreEqual(0, _entityManager.GetComponentData<CrafterState>(completed).SelectedRecipeId);
        Assert.AreEqual(before, _entityManager.GetComponentData<CrafterState>(crafter));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, crafter, ItemIndex.Iron_Ore));
        Assert.IsTrue(_entityManager.GetBuffer<ProductSlotElement>(crafter).IsEmpty);
        Assert.IsFalse(_entityManager.HasComponent<CrafterRecipeInputHold>(crafter));
        Assert.AreEqual(StorageFilterMode.AllowAll, _entityManager.GetComponentData<StorageFilter>(warehouse).Mode);
        Assert.IsFalse(_entityManager.HasComponent<ChangeCrafterRecipeRequest>(recipe));
        Assert.IsFalse(_entityManager.HasComponent<ChangeStorageFilterRequest>(filter));
        Assert.AreEqual(0, _entityManager.GetComponentData<WorldUiBuildingCommandResult>(recipe).AcceptedCount);
        Assert.AreEqual(0, _entityManager.GetComponentData<WorldUiBuildingCommandResult>(filter).AcceptedCount);
        Assert.IsFalse(_entityManager.HasComponent<PendingBuildingDemolition>(protectedCrafter));
        Assert.AreEqual(1, _entityManager.GetComponentData<WorldUiBuildingCommandResult>(other).AcceptedCount);
        Assert.AreEqual(13000002, _entityManager.GetComponentData<CrafterState>(protectedCrafter).SelectedRecipeId);
    }

    [Test]
    public void PendingDemolitionCrafterPreservesCycleAndInventoryOnSettingsRequest()
    {
        var crafter = Entities.CreateCrafter(int2.zero, 13000001);
        var before = _entityManager.GetComponentData<CrafterState>(crafter);
        before.Progress = .5f;
        before.IsCraftingActive = true;
        _entityManager.SetComponentData(crafter, before);
        Entities.CreateStoredItem(crafter, ItemIndex.Iron_Ore, 0);
        _entityManager.AddComponent<PendingBuildingDemolition>(crafter);
        var request = _entityManager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
        _entityManager.SetComponentData(request, new ChangeCrafterRecipeRequest(crafter, 13000002));
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<CrafterRecipeCommandSystem>());
        _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>().Update();
        var state = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.AreEqual(before.Progress, state.Progress);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, crafter, ItemIndex.Iron_Ore));
        Assert.AreEqual(before.SelectedRecipeId, state.SelectedRecipeId,
            $"progress={state.Progress}, active={state.IsCraftingActive}, productSlots={_entityManager.GetBuffer<ProductSlotElement>(crafter).Length}");
        Assert.IsFalse(_entityManager.HasComponent<CrafterRecipeInputHold>(crafter));
    }

}
