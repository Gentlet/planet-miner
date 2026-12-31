using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;

[UpdateInGroup(typeof(SimulationPreparationGroup))]
[UpdateBefore(typeof(BuildingPowerDemandPreparationSystem))]
public partial struct CrafterWorkPreparationSystem : ISystem
{
    private EntityQuery _workQuery;

    public void OnCreate(ref SystemState state)
    {
        _workQuery = SystemAPI.QueryBuilder()
            .WithAllRW<CrafterWorkPreparation>()
            .WithAll<CrafterState, StorageSlotElement, ProductSlotElement, ProductResult>()
            .WithOptions(EntityQueryOptions.IgnoreComponentEnabledState)
            .Build();
    }

    public void OnUpdate(ref SystemState state)
    {
        state.Dependency = new ResetCrafterWorkPreparationJob().ScheduleParallel(state.Dependency);
        Entity registry = SystemAPI.TryGetSingletonEntity<RecipeRegistry>(out var entity) ? entity : Entity.Null;
        state.Dependency = new PrepareCrafterWorkJob
        {
            EntityHandle = SystemAPI.GetEntityTypeHandle(),
            CrafterWorkPreparationHandle = SystemAPI.GetComponentTypeHandle<CrafterWorkPreparation>(false),
            WorkPowerHandle = SystemAPI.GetComponentTypeHandle<WorkPowerPreparation>(false),
            CrafterStateHandle = SystemAPI.GetComponentTypeHandle<CrafterState>(true),
            StorageSlotElementHandle = SystemAPI.GetBufferTypeHandle<StorageSlotElement>(true),
            ProductSlotElementHandle = SystemAPI.GetBufferTypeHandle<ProductSlotElement>(true),
            ProductResultHandle = SystemAPI.GetBufferTypeHandle<ProductResult>(true),
            Behaviors = SystemAPI.GetComponentLookup<BuildingBehavior>(true),
            Registry = registry,
            Recipes = SystemAPI.GetBufferLookup<RecipeConfigElement>(true),
            Ingredients = SystemAPI.GetBufferLookup<RecipeIngredientElement>(true),
            Checks = SystemAPI.GetBufferLookup<RecipeStartCheckElement>(true),
            Outputs = SystemAPI.GetBufferLookup<RecipeOutputElement>(true),
            ItemRegistryEntity = SystemAPI.TryGetSingletonEntity<ItemRegistry>(out var items) ? items : Entity.Null,
            Items = SystemAPI.GetBufferLookup<ItemConfigElement>(true),
            FluidRegistry = SystemAPI.TryGetSingletonEntity<FluidConfig>(out var fluids) ? fluids : Entity.Null,
            FluidDefinitions = SystemAPI.GetBufferLookup<FluidDefinitionElement>(true),
            FluidInventories = SystemAPI.GetBufferLookup<FluidInventoryElement>(true),
            FluidResults = SystemAPI.GetComponentLookup<FluidProductionResult>(true),
            Demolition = SystemAPI.GetComponentLookup<PendingBuildingDemolition>(true)
        }.ScheduleParallel(_workQuery, state.Dependency);
    }
}

[BurstCompile]
internal partial struct PrepareCrafterWorkJob : IJobChunk
{
    [ReadOnly] public EntityTypeHandle EntityHandle;
    public ComponentTypeHandle<CrafterWorkPreparation> CrafterWorkPreparationHandle;
    internal ComponentTypeHandle<WorkPowerPreparation> WorkPowerHandle;
    [ReadOnly] public ComponentTypeHandle<CrafterState> CrafterStateHandle;
    [ReadOnly] public BufferTypeHandle<StorageSlotElement> StorageSlotElementHandle;
    [ReadOnly] public BufferTypeHandle<ProductSlotElement> ProductSlotElementHandle;
    [ReadOnly] public BufferTypeHandle<ProductResult> ProductResultHandle;

    private struct RegistryReadContext
    {
        public RegistryBufferReadCache<RecipeConfigElement> Recipes;
        public RegistryBufferReadCache<RecipeIngredientElement> Ingredients;
        public RegistryBufferReadCache<RecipeStartCheckElement> Checks;
        public RegistryBufferReadCache<RecipeOutputElement> Outputs;
        public RegistryBufferReadCache<ItemConfigElement> Items;
    }

    public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
    {
        var entities = chunk.GetNativeArray(EntityHandle);
        var crafterWorkPreparationValues = chunk.GetNativeArray(ref CrafterWorkPreparationHandle);
        var crafterWorkPreparationEnabled = chunk.GetEnabledMask(ref CrafterWorkPreparationHandle);
        var workPower = chunk.GetNativeArray(ref WorkPowerHandle);
        var crafterStateValues = chunk.GetNativeArray(ref CrafterStateHandle);
        var storedItemElementValues = chunk.GetBufferAccessorRO(ref StorageSlotElementHandle);
        var productItemElementValues = chunk.GetBufferAccessorRO(ref ProductSlotElementHandle);
        var productResultValues = chunk.GetBufferAccessorRO(ref ProductResultHandle);
        var registryRead = new RegistryReadContext();
        var enumerator = new ChunkEntityEnumerator(useEnabledMask, chunkEnabledMask, chunk.Count);
        while (enumerator.NextEntityIndex(out int index))
        {
            var preparationRef = new RefRW<CrafterWorkPreparation>(crafterWorkPreparationValues, index);
            var stateValue = crafterStateValues[index];
            var storedValue = storedItemElementValues[index];
            var productsValue = productItemElementValues[index];
            var resultsValue = productResultValues[index];
            var prepared = crafterWorkPreparationEnabled.GetEnabledRefRW<CrafterWorkPreparation>(index);
            ExecuteEntity(entities[index],
                ref preparationRef.ValueRW,
                prepared,
                in stateValue,
                in storedValue,
                in productsValue,
                in resultsValue, ref registryRead);
            if (workPower.Length > 0)
            {
                var work = preparationRef.ValueRO;
                workPower[index] = WorkPowerPreparation.FromEligibility(prepared.ValueRO, work.CanStartCraft || work.CanAdvance);
            }
        }
    }

    [ReadOnly] public ComponentLookup<BuildingBehavior> Behaviors;
    public Entity Registry;
    [ReadOnly] public BufferLookup<RecipeConfigElement> Recipes;
    [ReadOnly] public BufferLookup<RecipeIngredientElement> Ingredients;
    [ReadOnly] public BufferLookup<RecipeStartCheckElement> Checks;
    [ReadOnly] public BufferLookup<RecipeOutputElement> Outputs;
    public Entity ItemRegistryEntity;
    [ReadOnly] public BufferLookup<ItemConfigElement> Items;
    public Entity FluidRegistry;
    [ReadOnly] public BufferLookup<FluidDefinitionElement> FluidDefinitions;
    [ReadOnly] public BufferLookup<FluidInventoryElement> FluidInventories;
    [ReadOnly] public ComponentLookup<FluidProductionResult> FluidResults;

    [ReadOnly] public ComponentLookup<PendingBuildingDemolition> Demolition;

    private void ExecuteEntity(Entity entity, ref CrafterWorkPreparation preparation,
        EnabledRefRW<CrafterWorkPreparation> prepared, in CrafterState state,
        in DynamicBuffer<StorageSlotElement> stored, in DynamicBuffer<ProductSlotElement> products,
        in DynamicBuffer<ProductResult> results, ref RegistryReadContext registryRead)
    {
        preparation = default;
        prepared.ValueRW = true;
        if (Demolition.HasComponent(entity))
        {
            return;
        }
        if (state.Status == CrafterStatusEnum.WaitingForByproductOutput && products.Length > 0)
        {
            return;
        }
        // 설정이 없으면 준비 자체가 불가하다. 정상적인 재료 부족은 준비가 끝난 상태로 남긴다.
        if (Registry == Entity.Null ||
            !registryRead.Recipes.TryRead(Recipes, Registry, out var recipes) ||
            !registryRead.Ingredients.TryRead(Ingredients, Registry, out var ingredients))
        {
            prepared.ValueRW = false;
            return;
        }
        if (RecipeConfigLookupUtility.HasPendingOutput(entity, results, FluidResults) ||
            !RecipeConfigLookupUtility.TryGetRecipe(recipes, state.SelectedRecipeId, out var recipe) ||
            !recipe.IsUnlocked)
        {
            return;
        }
        if (state.IsCraftingActive)
        {
            preparation.CanAdvance = state.Progress < 1f;
            return;
        }
        if (Behaviors.TryGetComponent(entity, out var behavior) && !behavior.Matches(stored, products))
        {
            return;
        }
        if (recipe.CheckCount > 0)
        {
            if (!registryRead.Checks.TryRead(Checks, Registry, out var checks)) return;
            FluidInventories.TryGetBuffer(entity, out var fluids);
            for (int i = 0; i < recipe.CheckCount; i++)
            {
                var check = checks[recipe.CheckStart + i];
                if (!check.Matches(check.Count(stored, products, fluids))) return;
            }
        }
        if (recipe.WaitForOutputs)
        {
            // 이 틱의 출고로 새로 생길 여유는 다음 Preparation이 읽는다. 막힌 제작기는 작업 전력도 요청하지 않는다.
            registryRead.Items.TryRead(Items, ItemRegistryEntity, out var items);
            if (!registryRead.Outputs.TryRead(Outputs, Registry, out var outputs) ||
                !RecipeConfigLookupUtility.HasOutputSpace(entity, recipe, outputs, products, items,
                    FluidInventories, FluidDefinitions, FluidRegistry))
            {
                preparation.WaitingForOutput = true;
                return;
            }
        }
        preparation.CanStartCraft = RecipeConfigLookupUtility.HasCraftInputs(
            entity, recipe, ingredients, stored, FluidInventories, out _);
        preparation.CanAdvance = preparation.CanStartCraft;
    }
}
