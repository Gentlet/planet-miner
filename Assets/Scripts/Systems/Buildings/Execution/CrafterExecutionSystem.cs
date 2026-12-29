using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: Execution에서 선택 레시피의 재료를 선소비하고 제작 진행과 생산 결과를 반영한다.
/// 입력·생성자: Command의 레시피 선택/중단 상태, CrafterDecisionSystem의 착수·진행·출력 결정과 RecipeRegistry.
/// 출력: 재료 수량을 차감하고 진행도와 이번 틱 생산 결과를 작성한다.
/// 착수 실패: 모든 요구 재료의 슬롯 수량을 먼저 검사하며 부족하면 아무 재료도 소비하지 않는다.
/// 이용·정리: ItemLifecycleApplySystem이 ProductResult와 FluidProductionResult의 출력 여유를 확인해 같은 Apply에서 반영하고 비운다. Status 반영은 CrafterStateApplySystem의 책임이다.
/// 가시화: 재료 수량과 진행은 Execution Job에서 반영한다. 레시피 변경과 잔여 재료 반환은 Command가 소유한다.
/// </summary>
[UpdateInGroup(typeof(BuildingExecutionGroup))]
[BurstCompile]
public partial struct CrafterExecutionSystem : ISystem
{
    private EntityQuery _crafterQuery;
    private CraftingRecipeLookup _recipes;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        state.RequireForUpdate<ResearchStatBonuses>();

        _recipes = new CraftingRecipeLookup(ref state);

        _crafterQuery = SystemAPI.QueryBuilder()
            .WithAllRW<CrafterState>()
            .WithAllRW<StorageSlotElement, ProductResult>()
            .WithAll<ProductSlotElement, CrafterDecision>()
            .Build();
    }

    public void OnUpdate(ref SystemState state)
    {
        if (!SystemAPI.HasSingleton<RecipeRegistry>())
        {
            return;
        }

        Entity recipeRegistryEntity = SystemAPI.GetSingletonEntity<RecipeRegistry>();
        if (!_recipes.UpdateAndCheckBuffers(ref state, recipeRegistryEntity))
        {
            return;
        }

        // 완료 묶음의 출력은 시간이 흐르지 않은 틱에도 처리한다.
        float dt = math.clamp(SystemAPI.Time.DeltaTime, 0f, GameConstants.MaxSimulationDeltaTime);

        var job = new CrafterExecutionJob
        {
            EntityHandle = SystemAPI.GetEntityTypeHandle(),
            CrafterStateHandle = SystemAPI.GetComponentTypeHandle<CrafterState>(false),
            StorageSlotElementHandle = SystemAPI.GetBufferTypeHandle<StorageSlotElement>(false),
            ProductResultHandle = SystemAPI.GetBufferTypeHandle<ProductResult>(false),
            CrafterDecisionHandle = SystemAPI.GetComponentTypeHandle<CrafterDecision>(true),
            FluidInventories = SystemAPI.GetBufferLookup<FluidInventoryElement>(),
            FluidResults = SystemAPI.GetComponentLookup<FluidProductionResult>(),
            DeltaTime = dt,
            SpeedBonus = SystemAPI.GetSingleton<ResearchStatBonuses>().CraftingSpeed,
            RecipeRegistryEntity = recipeRegistryEntity,
            RecipeLookup = _recipes
        };

        state.Dependency = job.Schedule(_crafterQuery, state.Dependency);
    }
}

/// <summary>
/// 각 제작기의 재료 선소비, 진행도 누적, 생산 결과 기록을 처리하는 단일 워커 Burst Job.
/// </summary>
[BurstCompile]
public partial struct CrafterExecutionJob : IJobChunk
{
    [ReadOnly] public EntityTypeHandle EntityHandle;
    public ComponentTypeHandle<CrafterState> CrafterStateHandle;
    public BufferTypeHandle<StorageSlotElement> StorageSlotElementHandle;
    public BufferTypeHandle<ProductResult> ProductResultHandle;
    [ReadOnly] public ComponentTypeHandle<CrafterDecision> CrafterDecisionHandle;
    public BufferLookup<FluidInventoryElement> FluidInventories;
    public ComponentLookup<FluidProductionResult> FluidResults;

    private struct RegistryReadContext
    {
        public RegistryBufferReadCache<RecipeConfigElement> Recipes;
        public RegistryBufferReadCache<RecipeIngredientElement> Ingredients;
        public RegistryBufferReadCache<RecipeOutputElement> Outputs;
    }

    public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
    {
        var entities = chunk.GetNativeArray(EntityHandle);
        var crafterStateValues = chunk.GetNativeArray(ref CrafterStateHandle);
        var storedItemElementValues = chunk.GetBufferAccessorRW(ref StorageSlotElementHandle);
        var productResultValues = chunk.GetBufferAccessorRW(ref ProductResultHandle);
        var crafterDecisionValues = chunk.GetNativeArray(ref CrafterDecisionHandle);
        var registryRead = new RegistryReadContext();
        var enumerator = new ChunkEntityEnumerator(useEnabledMask, chunkEnabledMask, chunk.Count);
        while (enumerator.NextEntityIndex(out int index))
        {
            var stateRef = new RefRW<CrafterState>(crafterStateValues, index);
            var storedItemsValue = storedItemElementValues[index];
            var productResultsValue = productResultValues[index];
            var decisionValue = crafterDecisionValues[index];
            ExecuteEntity(
                entities[index],
                ref stateRef.ValueRW,
                ref storedItemsValue,
                ref productResultsValue,
                in decisionValue, ref registryRead);
        }
    }

    public double SpeedBonus;
    public float DeltaTime;

    public Entity RecipeRegistryEntity;
    internal CraftingRecipeLookup RecipeLookup;

    private void ExecuteEntity(
        Entity building,
        ref CrafterState state,
        ref DynamicBuffer<StorageSlotElement> storedItems,
        ref DynamicBuffer<ProductResult> productResults,
        in CrafterDecision decision, ref RegistryReadContext registryRead)
    {
        var recipes = registryRead.Recipes.Read(RecipeLookup.Recipes, RecipeRegistryEntity);

        if (state.SelectedRecipeId <= 0)
        {
            return;
        }

        var recipe = recipes[decision.RecipeIndex];
        var ingredients = registryRead.Ingredients.Read(RecipeLookup.Ingredients, RecipeRegistryEntity);
        var outputs = registryRead.Outputs.Read(RecipeLookup.Outputs, RecipeRegistryEntity);

        // 착수 시 아이템과 유체의 전체 수량을 확인한 뒤 한 번만 선소비한다.
        float poweredDeltaTime = DeltaTime * decision.PowerTimeRatio;
        if (decision.CanStartCraft && !state.IsCraftingActive)
        {
            if (poweredDeltaTime <= 0f || !RecipeConfigLookupUtility.HasCraftInputs(
                    building, recipe, ingredients, storedItems, FluidInventories, out var fluidInventory))
            {
                return;
            }

            for (int i = 0; i < recipe.FluidIngredients.Length; i++)
            {
                var ingredient = recipe.FluidIngredients[i];
                FluidInventoryUtility.ApplyAmount(ref fluidInventory, ingredient.FluidId, FluidInventoryMode.Input, -ingredient.Amount);
            }
            for (int i = 0; i < recipe.IngredientCount; i++)
            {
                var ingredient = ingredients[recipe.IngredientStart + i];
                if (!ingredient.IsCatalyst)
                {
                    InventorySlotUtility.Consume(storedItems, ingredient.ItemType, ingredient.Amount);
                }
            }

            state.IsCraftingActive = true;
            state.Progress = 0.0f;
            state.WorkRemainder = 0d;
        }

        if (state.IsCraftingActive && decision.CanAdvance && poweredDeltaTime > 0f)
        {
            float craftTime = math.max(0.01f, recipe.CraftTime);
            float step = poweredDeltaTime * ResearchRewardUtility.EffectiveSpeed(state.Speed, SpeedBonus) / craftTime;
            state.Progress = math.min(1d, PowerFrameUtility.AccumulateWork(state.Progress, step, ref state.WorkRemainder,
                decision.PowerTimeRatio >= 1f));
            if (state.Progress >= 1d) state.WorkRemainder = 0d;
        }

        // 현재 Decision이 승인한 완료 묶음만 기록한다. 미정산 결과를 덮어쓰지 않는다.
        bool completed = state.IsCraftingActive && state.Progress >= 1f;
        if (!completed || !decision.CanProduceOutput || !productResults.IsEmpty)
        {
            return;
        }
        if (recipe.FluidOutputs.Length > 0)
        {
            if (!FluidResults.TryGetComponent(building, out var pending) || pending.Amounts.Length > 0)
            {
                return;
            }
            FluidResults[building] = new FluidProductionResult { Amounts = recipe.FluidOutputs };
        }

        for (int outIdx = 0; outIdx < recipe.OutputCount; outIdx++)
        {
            var output = outputs[recipe.OutputStart + outIdx];
            if (output.ItemType != ItemIndex.None && output.Amount > 0)
            {
                productResults.Add(new ProductResult(output.ItemType, output.Amount, slotIndex: outIdx));
            }
        }

        state.IsCraftingActive = false;
        state.Progress = 0.0f;
        state.WorkRemainder = 0d;
    }
}
