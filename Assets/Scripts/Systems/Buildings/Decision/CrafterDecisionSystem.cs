using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;

/// <summary>
/// 역할·목적: Decision에서 제작 착수·진행·출력 가능 여부와 다음 제작 상태를 판단한다.
/// 입력·생성자: Command가 확정한 선택 레시피, RecipeRegistry, 기존 재료/생산품과 Execution의 미소비 ProductResult.
/// 출력·소유권: 제작기의 CrafterDecision/CrafterStateDecision과 enable 상태만 갱신한다. 재료·진행도 원본은 쓰지 않는다.
/// 이용: CrafterExecutionSystem이 선소비/진행/생산 결과를, CrafterStateApplySystem이 NextStatus를 반영한다.
/// 정리·가시화: 제작 결정은 다음 틱 갱신하고 상태 결정은 Apply 후 비활성화한다. 미소비 결과와 잔여 부산품은 중복 생산을 차단한다.
/// </summary>
[UpdateInGroup(typeof(BuildingDecisionGroup))]
[BurstCompile]
public partial struct CrafterDecisionSystem : ISystem
{
    private EntityQuery _crafterQuery;
    private CraftingRecipeLookup _recipes;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        _recipes = new CraftingRecipeLookup(ref state);

        _crafterQuery = SystemAPI.QueryBuilder()
            .WithAllRW<CrafterDecision, CrafterStateDecision>()
            .WithAll<CrafterState, StorageSlotElement, ProductSlotElement, ProductResult>()
            .WithOptions(EntityQueryOptions.IgnoreComponentEnabledState)
            .Build();
    }

    [BurstCompile]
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

        Entity itemRegistryEntity = Entity.Null;
        if (SystemAPI.HasSingleton<ItemRegistry>())
        {
            itemRegistryEntity = SystemAPI.GetSingletonEntity<ItemRegistry>();
        }

        var job = new CrafterDecisionJob
        {
            EntityHandle = SystemAPI.GetEntityTypeHandle(),
            CrafterDecisionHandle = SystemAPI.GetComponentTypeHandle<CrafterDecision>(false),
            CrafterStateDecisionHandle = SystemAPI.GetComponentTypeHandle<CrafterStateDecision>(false),
            CrafterStateHandle = SystemAPI.GetComponentTypeHandle<CrafterState>(true),
            ProductSlotElementHandle = SystemAPI.GetBufferTypeHandle<ProductSlotElement>(true),
            ProductResultHandle = SystemAPI.GetBufferTypeHandle<ProductResult>(true),
            RecipeRegistryEntity = recipeRegistryEntity,
            RecipeLookup = _recipes,
            PendingDemolitionLookup = SystemAPI.GetComponentLookup<PendingBuildingDemolition>(true),
            ItemRegistryEntity = itemRegistryEntity,
            ItemConfigLookup = SystemAPI.GetBufferLookup<ItemConfigElement>(true),
            Behaviors = SystemAPI.GetComponentLookup<BuildingBehavior>(true),
            Preparations = SystemAPI.GetComponentLookup<CrafterWorkPreparation>(true),
            Demands = SystemAPI.GetComponentLookup<PowerDemand>(true),
            Supplies = SystemAPI.GetComponentLookup<PowerSupplyResult>(true),
            FluidInventories = SystemAPI.GetBufferLookup<FluidInventoryElement>(true),
            FluidResults = SystemAPI.GetComponentLookup<FluidProductionResult>(true),
            FluidRegistry = SystemAPI.HasSingleton<FluidConfig>() ? SystemAPI.GetSingletonEntity<FluidConfig>() : Entity.Null,
            FluidDefinitions = SystemAPI.GetBufferLookup<FluidDefinitionElement>(true)
        };

        state.Dependency = job.ScheduleParallel(_crafterQuery, state.Dependency);
    }
}

/// <summary>
/// 각 제작기의 제작 조건을 병렬로 판정하는 Safe Burst Job.
/// </summary>
[BurstCompile]
public partial struct CrafterDecisionJob : IJobChunk
{
    [ReadOnly] public EntityTypeHandle EntityHandle;
    public ComponentTypeHandle<CrafterDecision> CrafterDecisionHandle;
    public ComponentTypeHandle<CrafterStateDecision> CrafterStateDecisionHandle;
    [ReadOnly] public ComponentTypeHandle<CrafterState> CrafterStateHandle;
    [ReadOnly] public BufferTypeHandle<ProductSlotElement> ProductSlotElementHandle;
    [ReadOnly] public BufferTypeHandle<ProductResult> ProductResultHandle;

    private struct RegistryReadContext
    {
        public RegistryBufferReadCache<RecipeConfigElement> Recipes;
        public RegistryBufferReadCache<RecipeOutputElement> Outputs;
        public RegistryBufferReadCache<ItemConfigElement> Items;
    }

    public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
    {
        var entities = chunk.GetNativeArray(EntityHandle);
        var crafterDecisionValues = chunk.GetNativeArray(ref CrafterDecisionHandle);
        var crafterDecisionEnabled = chunk.GetEnabledMask(ref CrafterDecisionHandle);
        var crafterStateDecisionValues = chunk.GetNativeArray(ref CrafterStateDecisionHandle);
        var crafterStateDecisionEnabled = chunk.GetEnabledMask(ref CrafterStateDecisionHandle);
        var crafterStateValues = chunk.GetNativeArray(ref CrafterStateHandle);
        var productItemElementValues = chunk.GetBufferAccessorRO(ref ProductSlotElementHandle);
        var productResultValues = chunk.GetBufferAccessorRO(ref ProductResultHandle);
        var registryRead = new RegistryReadContext();
        var enumerator = new ChunkEntityEnumerator(useEnabledMask, chunkEnabledMask, chunk.Count);
        while (enumerator.NextEntityIndex(out int index))
        {
            var decisionRef = new RefRW<CrafterDecision>(crafterDecisionValues, index);
            var stateDecisionRef = new RefRW<CrafterStateDecision>(crafterStateDecisionValues, index);
            var stateValue = crafterStateValues[index];
            var productItemsValue = productItemElementValues[index];
            var productResultsValue = productResultValues[index];
            ExecuteEntity(entities[index],
                ref decisionRef.ValueRW,
                crafterDecisionEnabled.GetEnabledRefRW<CrafterDecision>(index),
                ref stateDecisionRef.ValueRW,
                crafterStateDecisionEnabled.GetEnabledRefRW<CrafterStateDecision>(index),
                in stateValue,
                in productItemsValue,
                in productResultsValue, ref registryRead);
        }
    }

    [ReadOnly] internal ComponentLookup<BuildingBehavior> Behaviors;
    [ReadOnly] public ComponentLookup<CrafterWorkPreparation> Preparations;
    [ReadOnly] public ComponentLookup<PowerDemand> Demands;
    [ReadOnly] public ComponentLookup<PowerSupplyResult> Supplies;
    [ReadOnly] public BufferLookup<FluidInventoryElement> FluidInventories;
    [ReadOnly] public ComponentLookup<FluidProductionResult> FluidResults;
    public Entity FluidRegistry;
    [ReadOnly] public BufferLookup<FluidDefinitionElement> FluidDefinitions;
    public Entity RecipeRegistryEntity;
    internal CraftingRecipeLookup RecipeLookup;
    [ReadOnly] public ComponentLookup<PendingBuildingDemolition> PendingDemolitionLookup;
    public Entity ItemRegistryEntity;
    [ReadOnly] public BufferLookup<ItemConfigElement> ItemConfigLookup;

    private void ExecuteEntity(
        Entity building,
        ref CrafterDecision decision,
        EnabledRefRW<CrafterDecision> decisionEnabled,
        ref CrafterStateDecision stateDecision,
        EnabledRefRW<CrafterStateDecision> stateDecisionEnabled,
        in CrafterState state,
        in DynamicBuffer<ProductSlotElement> productItems,
        in DynamicBuffer<ProductResult> productResults, ref RegistryReadContext registryRead)
    {
        decision = new CrafterDecision(false, state.SelectedRecipeId);
        stateDecision.NextStatus = state.Status;
        // 철거 중에는 다음 상태도 게시하지 않는다.
        bool demolishing = PendingDemolitionLookup.HasComponent(building);
        stateDecisionEnabled.ValueRW = !demolishing;

        // 잔여 부산물이 있으면 대기 상태를 유지한다. 대기 해제는 StateApply에서 확정되므로 같은 틱의 입고 판단은 기존 상태를 읽는다.
        if (demolishing || (state.Status == CrafterStatusEnum.WaitingForByproductOutput && !productItems.IsEmpty))
        {
            decisionEnabled.ValueRW = false;
            return;
        }

        if (state.SelectedRecipeId <= 0)
        {
            decision.RecipeId = 0;
            stateDecision.NextStatus = CrafterStatusEnum.NoRecipe;
            decisionEnabled.ValueRW = false;
            return;
        }

        var recipes = registryRead.Recipes.Read(RecipeLookup.Recipes, RecipeRegistryEntity);
        if (!RecipeConfigLookupUtility.TryGetRecipeIndex(recipes, state.SelectedRecipeId, out int recipeIndex))
        {
            stateDecision.NextStatus = CrafterStatusEnum.NoRecipe;
            decisionEnabled.ValueRW = false;
            return;
        }

        decision.RecipeIndex = recipeIndex;
        if (RecipeConfigLookupUtility.HasPendingOutput(building, productResults, FluidResults))
        {
            stateDecision.NextStatus = CrafterStatusEnum.WaitingForOutput;
            decisionEnabled.ValueRW = false;
            return;
        }

        var recipe = recipes[recipeIndex];
        var outputs = registryRead.Outputs.Read(RecipeLookup.Outputs, RecipeRegistryEntity);
        // 주생산품과 모든 부산물, 유체가 한 번에 들어갈 때만 완료 묶음을 출력한다.
        bool canProduceOutput = true;
        bool hasItemRegistry = registryRead.Items.TryRead(ItemConfigLookup, ItemRegistryEntity, out var itemConfigs);

        for (int outIdx = 0; outIdx < recipe.OutputCount; outIdx++)
        {
            var output = outputs[recipe.OutputStart + outIdx];
            if (output.ItemType == ItemIndex.None || output.Amount <= 0)
            {
                continue;
            }

            int maxStack = hasItemRegistry ? ItemRegistry.GetMaxStack(itemConfigs, output.ItemType) : 0;
            if (InventorySlotUtility.ProductFreeQuantity(productItems, outIdx, output.ItemType, maxStack) < output.Amount)
            {
                canProduceOutput = false;
                break;
            }
        }
        if (canProduceOutput && recipe.FluidOutputs.Length > 0)
        {
            canProduceOutput = FluidInventories.TryGetBuffer(building, out var fluidInventory) &&
                FluidDefinitions.TryGetBuffer(FluidRegistry, out var fluidDefinitions) &&
                FluidInventoryUtility.CanApplyOutputs(fluidInventory, recipe.FluidOutputs, fluidDefinitions);
        }

        if (!Preparations.TryGetComponent(building, out var preparation) || !Preparations.IsComponentEnabled(building))
        {
            preparation = default;
        }
        bool powered = PowerFrameUtility.TryGetAllocatedPower(building, Demands, Supplies,
            out var supply, out decision.PowerTimeRatio);
        if (!state.IsCraftingActive)
        {
            // 재료가 준비되면 무전력이어도 실행 결정을 게시한다. 실제 착수는 전력이 있어야 한다.
            decisionEnabled.ValueRW = preparation.CanStartCraft;
            // 실제 전력 배정과 별도로, 새 묶음을 시작할 때만 모드의 공급률 하한을 적용한다.
            bool meetsStartRatio = !Behaviors.TryGetComponent(building, out var behavior) ||
                behavior.MinimumPowerRatio <= 0f || supply.MeetsStartPower(behavior.MinimumPowerRatio);
            decision.CanCraft = preparation.CanStartCraft && powered && meetsStartRatio;
            decision.CanStartCraft = decision.CanCraft;
            decision.CanAdvance = decision.CanCraft;
            stateDecision.NextStatus = preparation.CanStartCraft ? CrafterStatusEnum.Idle : CrafterStatusEnum.WaitingForInput;
            return;
        }

        // 진행 중인 묶음은 출력 대기 중에도 실행 결정을 유지한다. 이번 틱에 완료되면 다음 판단에서 출력한다.
        decisionEnabled.ValueRW = true;
        if (state.Progress < 1f)
        {
            decision.CanCraft = preparation.CanAdvance && powered;
            decision.CanAdvance = decision.CanCraft;
            stateDecision.NextStatus = CrafterStatusEnum.Crafting;
            return;
        }

        decision.CanCraft = canProduceOutput;
        decision.CanProduceOutput = canProduceOutput;
        stateDecision.NextStatus = canProduceOutput ? CrafterStatusEnum.Idle : CrafterStatusEnum.WaitingForOutput;
    }
}
