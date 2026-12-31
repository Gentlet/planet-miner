using NUnit.Framework;
using PlanetMiner.Config;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: 제작 판단/진행·다중 부산물·출력 정체에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: 레시피/아이템 설정·재료/출력 슬롯을 준비해 비활성 Decision·진행/생산 결과·슬롯별 실물과 차단을 검사한다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class Phase5CrafterExecutionTests : EcsWorldTestFixture
{
    private Entity _itemConfig;
    private SystemHandle _crafterDecisionHandle;
    private SystemHandle _crafterExecutionHandle;
    private SystemHandle _crafterStateApplyHandle;
    private SystemHandle _lifecycleHandle;
    private EndBuildingEntityCommandBufferSystem _endStateApplyEcb;

    [SetUp]
    public override void SetUp()
    {
        base.SetUp();
        CreateGameplayPrefabDatabases();
        PrepareProductFluidDefinitions();
        Entities.PrepareBuildingConfiguration(TestBuildingIds.Crafter);

        // 레시피 설정은 각 테스트가 처음 게시할 때 선택한다.
        _itemConfig = ItemConfigInitSystem.InitializeItemRegistry(_entityManager);

        // 2. 시스템 핸들 획득
        _crafterDecisionHandle = _world.GetOrCreateSystem(typeof(CrafterDecisionSystem));
        _crafterExecutionHandle = _world.GetOrCreateSystem(typeof(CrafterExecutionSystem));
        _crafterStateApplyHandle = _world.GetOrCreateSystem(typeof(CrafterStateApplySystem));
        _lifecycleHandle = _world.GetOrCreateSystem(typeof(ItemLifecycleApplySystem));
        _endStateApplyEcb = _world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
    }

    private Entity CreateCrafter(int recipeId = 13000001, float speed = 1.0f)
    {
        Entities.AllowAllConfiguredRecipes();
        Entity crafter = Entities.CreateCrafter(int2.zero, recipeId, speed);
        Entities.PrepareIsolatedPowerSupply(crafter);
        return crafter;
    }

    private void CreateStoredItem(Entity owner, ItemIndex itemType, int slotIndex = 0)
        => Entities.CreateStoredItem(owner, itemType, slotIndex);

    private void RunDecisionPhase()
    {
        Simulation.Update(_world.GetOrCreateSystem<CrafterWorkPreparationSystem>());
        Simulation.Update(_crafterDecisionHandle);
    }

    private void RunExecutionPhase(float deltaTime)
    {
        // 재료 소비/결과 기록의 ECB 경계를 진행한다. 생산 실물 생성은 뒤의 Lifecycle 호출과 구분한다.
        Simulation.Update(_crafterExecutionHandle, deltaTime);
        Simulation.Playback(_endStateApplyEcb);
    }

    private void RunStatusApplyPhase()
    {
        Simulation.Update(_crafterStateApplyHandle);
        Simulation.Playback(_endStateApplyEcb);
    }

    private void RunStateApplyPhase()
    {
        Simulation.Update(_crafterStateApplyHandle);
        Simulation.Update(_lifecycleHandle);
        Simulation.Playback(_endStateApplyEcb);
    }

    private void StepSimulation(float totalDuration, float stepDt = 0.1f)
    {
        float elapsed = 0.0f;
        while (elapsed < totalDuration - 0.0001f)
        {
            float currentDt = math.min(stepDt, totalDuration - elapsed);
            RunDecisionPhase();
            RunExecutionPhase(currentDt);
            RunStatusApplyPhase();
            elapsed += currentDt;
        }
    }

    [Test]
    public void SmallPowerShareAdvancesAnAlreadyPaidSlowRecipe()
    {
        var registry = RecipeInitSystem.InitializeRecipeRegistry(_entityManager);
        var crafter = CreateCrafter(speed: 0.001f);
        var recipes = _entityManager.GetBuffer<RecipeConfigElement>(registry);
        var recipe = recipes[0];
        Assert.AreEqual(13000001, recipe.Id);
        recipe.CraftTime = 60;
        recipes[0] = recipe;
        var state = _entityManager.GetComponentData<CrafterState>(crafter);
        state.IsCraftingActive = true;
        state.Progress = 0.5d;
        _entityManager.SetComponentData(crafter, state);
        _entityManager.SetComponentData(crafter, new PowerDemand { RequestedEnergy = 1 });
        _entityManager.SetComponentData(crafter, new PowerSupplyResult { SupplyRatio = 0.001f, AllocatedEnergy = 0.001f });
        RunDecisionPhase();
        RunExecutionPhase(1f / 240f);
        var after = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.Greater(after.Progress, 0.5d);
        Assert.Less(after.Progress, 0.500000001d);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, crafter));
    }

    [Test]
    public void Test02_DisabledCrafterDecision_IsExcludedFromExecution()
    {
        RecipeInitSystem.InitializeRecipeRegistry(_entityManager);
        var crafter = CreateCrafter(recipeId: 13000001);
        CreateStoredItem(crafter, ItemIndex.Iron_Ore);

        RunDecisionPhase();

        Assert.IsTrue(_entityManager.IsComponentEnabled<CrafterDecision>(crafter));
        _entityManager.SetComponentEnabled<CrafterDecision>(crafter, false);

        RunExecutionPhase(deltaTime: 0.1f);

        var state = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.IsFalse(state.IsCraftingActive);
        Assert.AreEqual(0.0f, state.Progress, 0.0001f);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, crafter));
    }

    [TestCase(-1, false, 0)]
    [TestCase(99999999, false, 99999999)]
    [TestCase(13000001, true, 13000001)]
    public void StoppedCrafterClearsPreviousDecision(int selectedId, bool demolishing, int expectedId)
    {
        RecipeInitSystem.InitializeRecipeRegistry(_entityManager);
        Entity crafter = CreateCrafter();
        var state = new CrafterState(selectedId) { Status = CrafterStatusEnum.Crafting };
        _entityManager.SetComponentData(crafter, state);
        _entityManager.SetComponentData(crafter, new CrafterDecision(true, 13000001, 0)
        {
            CanProduceOutput = true,
            PowerTimeRatio = 1f
        });
        _entityManager.SetComponentEnabled<CrafterDecision>(crafter, true);
        _entityManager.SetComponentEnabled<CrafterStateDecision>(crafter, true);
        if (demolishing)
        {
            _entityManager.AddComponent<PendingBuildingDemolition>(crafter);
        }

        RunDecisionPhase();

        Assert.IsFalse(_entityManager.IsComponentEnabled<CrafterDecision>(crafter));
        Assert.AreEqual(new CrafterDecision(false, expectedId), _entityManager.GetComponentData<CrafterDecision>(crafter));
        Assert.AreEqual(!demolishing, _entityManager.IsComponentEnabled<CrafterStateDecision>(crafter));
        Assert.AreEqual(demolishing ? state.Status : CrafterStatusEnum.NoRecipe,
            _entityManager.GetComponentData<CrafterStateDecision>(crafter).NextStatus);
        Assert.AreEqual(state, _entityManager.GetComponentData<CrafterState>(crafter));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PendingOutputBlocksAnotherBatchWithoutLosingRecipeIndex(bool fluid)
    {
        RecipeInitSystem.InitializeRecipeRegistry(_entityManager);
        Entity crafter = CreateCrafter();
        CreateStoredItem(crafter, ItemIndex.Iron_Ore);
        RunDecisionPhase();
        var previous = _entityManager.GetComponentData<CrafterDecision>(crafter);
        Assert.IsTrue(previous.CanStartCraft);
        if (fluid)
        {
            var pending = new FluidProductionResult();
            pending.Amounts.Add(new FluidRecipeAmount { FluidId = 1, Amount = 1 });
            _entityManager.AddComponentData(crafter, pending);
        }
        else
        {
            _entityManager.GetBuffer<ProductResult>(crafter).Add(new ProductResult(ItemIndex.Iron));
        }

        RunDecisionPhase();

        Assert.IsFalse(_entityManager.IsComponentEnabled<CrafterDecision>(crafter));
        Assert.AreEqual(new CrafterDecision(false, previous.RecipeId, previous.RecipeIndex),
            _entityManager.GetComponentData<CrafterDecision>(crafter));
        Assert.IsTrue(_entityManager.IsComponentEnabled<CrafterStateDecision>(crafter));
        Assert.AreEqual(CrafterStatusEnum.WaitingForOutput, _entityManager.GetComponentData<CrafterStateDecision>(crafter).NextStatus);
        RunExecutionPhase(0.1f);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, crafter));
    }

    [TestCase(1, false, 3)]
    [TestCase(2, true, 0)]
    [TestCase(3, true, 1)]
    public void AllIngredientsAreCheckedBeforeConsumption(int copperAmount, bool canStart, int remainingAmount)
    {
        // 기본 드론 레시피: Iron_Stick 2 + Copper_Stick 2. 뒤 재료 부족 시 앞 재료도 보존한다.
        RecipeInitSystem.InitializeRecipeRegistry(_entityManager);
        Entity crafter = CreateCrafter(recipeId: 13000005);
        CreateStoredItem(crafter, ItemIndex.Iron_Stick);
        CreateStoredItem(crafter, ItemIndex.Iron_Stick);
        for (int i = 0; i < copperAmount; i++)
        {
            CreateStoredItem(crafter, ItemIndex.Copper_Stick, 1);
        }

        RunDecisionPhase();
        var decision = _entityManager.GetComponentData<CrafterDecision>(crafter);
        Assert.AreEqual(canStart, decision.CanStartCraft);
        Assert.AreEqual(canStart, _entityManager.IsComponentEnabled<CrafterDecision>(crafter));
        Assert.IsTrue(_entityManager.IsComponentEnabled<CrafterStateDecision>(crafter));
        if (!canStart)
        {
            // 승인 뒤 재고가 부족해진 경우에도 Execution 자체가 부분 소비를 막아야 한다.
            _entityManager.SetComponentData(crafter, new CrafterDecision(true, recipeId: 13000005, recipeIndex: decision.RecipeIndex)
            {
                PowerTimeRatio = decision.PowerTimeRatio
            });
            _entityManager.SetComponentEnabled<CrafterDecision>(crafter, true);
        }

        RunExecutionPhase(deltaTime: 0.1f);

        var state = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.AreEqual(canStart, state.IsCraftingActive);
        Assert.AreEqual(canStart ? 0.025f : 0.0f, state.Progress, 0.0001f);
        Assert.AreEqual(remainingAmount, InventoryTestUtility.Count(_entityManager, crafter));

        Assert.AreEqual(canStart ? 0 : 2, InventoryTestUtility.Count(_entityManager, crafter, ItemIndex.Iron_Stick));
        Assert.AreEqual(canStart ? copperAmount - 2 : copperAmount,
            InventoryTestUtility.Count(_entityManager, crafter, ItemIndex.Copper_Stick));
        RunStateApplyPhase();
        Assert.AreEqual(canStart ? CrafterStatusEnum.Crafting : CrafterStatusEnum.WaitingForInput,
            _entityManager.GetComponentData<CrafterState>(crafter).Status);
        Assert.AreEqual(0, _entityManager.GetBuffer<ProductResult>(crafter).Length);
    }

    private Entity CreateCrafterWithByproducts()
    {
        string customJson = @"
        {
          ""recipes"": [
            {
              ""id"": 10,
              ""buildingId"": 11000003,
              ""outputItemId"": 12000005,
              ""outputAmount"": 1,
              ""craftTime"": 1.0,
              ""ingredients"": [
                { ""itemId"": 12000001, ""amount"": 2 }
              ],
              ""byproducts"": [
                { ""itemId"": 12000004, ""amount"": 1 },
                { ""itemId"": 12000006, ""amount"": 1 }
              ]
            }
          ]
        }";

        RecipeConfigLoader.PublishConfig(_entityManager, RecipeConfigLoader.ParseJson(customJson, RegisteredItemIds()));

        var crafter = CreateCrafter(recipeId: 10);
        CreateStoredItem(crafter, ItemIndex.Iron_Ore);
        CreateStoredItem(crafter, ItemIndex.Iron_Ore);
        return crafter;
    }

    [Test]
    public void FullSupplyAtSixtyHertzPreservesTheExistingCompletionTick()
    {
        var crafter = CreateCrafterWithByproducts();
        const float delta = 1f / 60f;
        float expected = 0f;
        for (int i = 0; i < 60; i++)
        {
            RunDecisionPhase();
            RunExecutionPhase(delta);
            RunStatusApplyPhase();
            expected += delta;
        }
        Assert.Less(expected, 1f);
        var state = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.AreEqual((double)expected, state.Progress);
        Assert.Greater(state.WorkRemainder, 0d);
        Assert.AreEqual(expected, GameWorldCapture.ToStoredWork(state.Progress, state.WorkRemainder));
        RunDecisionPhase();
        Assert.IsFalse(_entityManager.GetComponentData<CrafterDecision>(crafter).CanProduceOutput);
        RunExecutionPhase(delta);
        RunStatusApplyPhase();
        RunDecisionPhase();
        Assert.IsTrue(_entityManager.GetComponentData<CrafterDecision>(crafter).CanProduceOutput);
    }

    [Test]
    public void TransitionToPartialPowerAccountsForEarlierFullPowerRounding()
    {
        var crafter = CreateCrafterWithByproducts();
        double budget = 0;
        for (int i = 0; i < 10; i++)
        {
            float delta = i == 9 ? 0.09999985f : 0.1f;
            RunDecisionPhase();
            RunExecutionPhase(delta);
            RunStatusApplyPhase();
            budget += delta;
        }
        var before = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.Greater(before.Progress, budget);
        Assert.LessOrEqual(GameWorldCapture.ToStoredWork(before.Progress, before.WorkRemainder), budget);
        const float share = 1f / (1 << 20);
        _entityManager.SetComponentData(crafter, new PowerDemand { RequestedEnergy = 1f });
        _entityManager.SetComponentData(crafter, new PowerSupplyResult { SupplyRatio = share, AllocatedEnergy = share });
        RunDecisionPhase();
        RunExecutionPhase(1f / 16f);
        RunStatusApplyPhase();
        budget += share / 16f;
        Assert.Less(budget, 1d);
        Assert.AreEqual(budget, _entityManager.GetComponentData<CrafterState>(crafter).Progress);
        RunDecisionPhase();
        Assert.IsFalse(_entityManager.GetComponentData<CrafterDecision>(crafter).CanProduceOutput);
    }

    [Test]
    public void ReapplyingTableRecipeResetsCursorAndRebuildsItsRangeBeforeDrainingInputs()
    {
        var crafter = CreateCrafterWithByproducts();
        _entityManager.AddComponentData(crafter, new ProductOutputCursor(3) { NextSlot = 2 });
        _entityManager.SetComponentData(_entityManager.CreateEntity(typeof(ChangeCrafterRecipeRequest)),
            new ChangeCrafterRecipeRequest(crafter, 10));
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<CrafterRecipeCommandSystem>());
        Simulation.Playback(_world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>());
        Assert.AreEqual(new ProductOutputCursor(3), _entityManager.GetComponentData<ProductOutputCursor>(crafter));
        Assert.AreEqual(CrafterStatusEnum.WaitingForByproductOutput, _entityManager.GetComponentData<CrafterState>(crafter).Status);
    }

    [Test]
    public void Test07_MultipleByproducts_SpawnsAllOutputsToRespectiveSlots()
    {
        var crafter = CreateCrafterWithByproducts();

        // 1. 제작 착수 및 1.0s 경과 (진행도 1.0f 도달)
        StepSimulation(1.0f, stepDt: 0.1f);

        // 2. 완료 감지 및 배출 (Decision -> Execution -> StateApply)
        RunDecisionPhase();
        var decisionComp = _entityManager.GetComponentData<CrafterDecision>(crafter);
        Assert.IsTrue(decisionComp.CanProduceOutput, "CanProduceOutput must be true when progress reaches 1.0f.");

        RunExecutionPhase(deltaTime: 0.05f);
        RunStateApplyPhase();

        // 2. 검증: ProductBuffer에 주생산품 1개 + 부산품 2개 = 총 3개 생성
        var productBuffer = _entityManager.GetBuffer<ProductSlotElement>(crafter);
        Assert.AreEqual(3, productBuffer.Length, "ProductBuffer must contain 3 outputs (1 primary + 2 byproducts).");

        // Slot 0: Iron (Primary)
        Assert.AreEqual(ItemIndex.Iron, productBuffer[0].ItemType);
        Assert.AreEqual(0, productBuffer[0].SlotIndex);

        // Slot 1: Stone (Byproduct 1)
        Assert.AreEqual(ItemIndex.Stone, productBuffer[1].ItemType);
        Assert.AreEqual(1, productBuffer[1].SlotIndex);

        // Slot 2: Copper (Byproduct 2)
        Assert.AreEqual(ItemIndex.Copper, productBuffer[2].ItemType);
        Assert.AreEqual(2, productBuffer[2].SlotIndex);

        // 상태 리셋 확인
        var state = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.IsFalse(state.IsCraftingActive);
        Assert.AreEqual(0.0f, state.Progress, 0.0001f);
    }

    [Test]
    public void Test08_MultipleByproducts_Backpressure_AllOrNothing_WaitsIfAnySlotFull()
    {
        var crafter = CreateCrafterWithByproducts();

        // 1. 착수 및 1.0s까지 진행 완료
        StepSimulation(1.0f, stepDt: 0.1f);

        var stateMid = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.AreEqual(1.0f, stateMid.Progress, 0.0001f);

        int maxStack = ItemRegistry.GetMaxStack(
            _entityManager.GetBuffer<ItemConfigElement>(_itemConfig, true), ItemIndex.Copper);
        // 2. 부산품2(Slot 2: Copper)만 MaxStack만큼 채움 (Slot 0, 1은 여유 공간 있음)
        InventoryTestUtility.AddProduct(_entityManager, crafter, 2, ItemIndex.Copper, maxStack);

        // 3. Decision Phase 실행: All-or-Nothing 정책에 의해 Slot 2 만석으로 인해 배출 거부 확인
        RunDecisionPhase();

        var decisionWaiting = _entityManager.GetComponentData<CrafterDecision>(crafter);
        var stateDecisionWaiting = _entityManager.GetComponentData<CrafterStateDecision>(crafter);

        Assert.AreEqual(CrafterStatusEnum.WaitingForOutput, stateDecisionWaiting.NextStatus);
        Assert.IsTrue(_entityManager.IsComponentEnabled<CrafterDecision>(crafter));
        Assert.IsTrue(_entityManager.IsComponentEnabled<CrafterStateDecision>(crafter));
        Assert.IsFalse(decisionWaiting.CanProduceOutput, "CanProduceOutput must be false when any byproduct slot is full (All-or-Nothing).");

        RunStatusApplyPhase();

        var stateWaiting = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.AreEqual(CrafterStatusEnum.WaitingForOutput, stateWaiting.Status, "Status must be applied during StateApply when any byproduct slot is full.");

        // Execution 실행해도 추가 생산 없어야 함
        RunExecutionPhase(deltaTime: 0.1f);
        var stateAfterExec = _entityManager.GetComponentData<CrafterState>(crafter);
        Assert.AreEqual(1.0f, stateAfterExec.Progress, 0.0001f);
        var productBuffer = _entityManager.GetBuffer<ProductSlotElement>(crafter);
        Assert.AreEqual(maxStack, productBuffer[0].Quantity);

        // 4. Slot 2에서 1개 제거하여 공간 확보 후 재검사
        productBuffer[0] = new ProductSlotElement(2, ItemIndex.Copper, maxStack - 1);

        RunDecisionPhase();
        var decisionResume = _entityManager.GetComponentData<CrafterDecision>(crafter);
        Assert.IsTrue(decisionResume.CanProduceOutput, "CanProduceOutput must become true once all output slots have space.");

        RunExecutionPhase(deltaTime: 0.05f);
        RunStateApplyPhase();

        // 5. 제작 완료되어 Iron(Slot 0), Stone(Slot 1), Copper(Slot 2)가 각각 추가됨 (기존 적재량 - 1 + 3개)
        productBuffer = _entityManager.GetBuffer<ProductSlotElement>(crafter);
        Assert.AreEqual(3, productBuffer.Length);
        Assert.AreEqual(maxStack, productBuffer[2].Quantity);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void AlreadyCompletedBatchProducesExactlyOnceWithZeroDeltaTime(bool initiallyFull)
    {
        RecipeInitSystem.InitializeRecipeRegistry(_entityManager);
        Entity crafter = CreateCrafter();
        var state = _entityManager.GetComponentData<CrafterState>(crafter);
        state.Progress = 1f;
        state.IsCraftingActive = true;
        _entityManager.SetComponentData(crafter, state);
        Simulation.SetDeltaTime(0f);
        if (initiallyFull)
        {
            _entityManager.GetBuffer<ProductSlotElement>(crafter).Add(new ProductSlotElement(0, ItemIndex.Iron, 100));
            RunDecisionPhase();
            RunExecutionPhase(0f);
            RunStateApplyPhase();
            var blocked = _entityManager.GetComponentData<CrafterState>(crafter);
            Assert.IsTrue(blocked.IsCraftingActive);
            Assert.AreEqual(1f, blocked.Progress);
            Assert.AreEqual(CrafterStatusEnum.WaitingForOutput, blocked.Status);
            Assert.AreEqual(100, _entityManager.GetBuffer<ProductSlotElement>(crafter)[0].Quantity);
            _entityManager.GetBuffer<ProductSlotElement>(crafter).Clear();
        }
        for (int tick = 0; tick < 2; tick++)
        {
            RunDecisionPhase();
            RunExecutionPhase(0f);
            RunStateApplyPhase();
        }
        Assert.IsFalse(_entityManager.GetComponentData<CrafterState>(crafter).IsCraftingActive);
        Assert.AreEqual(1, _entityManager.GetBuffer<ProductSlotElement>(crafter)[0].Quantity);
    }

}
