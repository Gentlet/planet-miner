using Unity.Collections;
using Unity.Entities;

/// <summary>
/// 역할·목적: 게시된 레시피의 ID 조회와 재료 전체의 소비 가능 여부 검사를 제공한다.
/// 입력·출력: ID에 해당하는 레시피 또는 원본 버퍼의 인덱스를 반환한다.
/// 이용·수명: 제작 레시피 요청/실행 경계에서 사용하는 읽기 계산이며 별도 캐시나 ECS 상태를 만들지 않는다.
/// </summary>
public static class RecipeConfigLookupUtility
{
    public static bool TryGetRecipe(DynamicBuffer<RecipeConfigElement> recipes, int recipeId, out RecipeConfigElement recipe)
    {
        if (!TryGetRecipeIndex(recipes, recipeId, out int recipeIndex))
        {
            recipe = default;
            return false;
        }

        recipe = recipes[recipeIndex];
        return true;
    }

    public static bool TryGetRecipeIndex(DynamicBuffer<RecipeConfigElement> recipes, int recipeId, out int recipeIndex)
    {
        for (int i = 0; i < recipes.Length; i++)
        {
            if (recipes[i].Id == recipeId)
            {
                recipeIndex = i;
                return true;
            }
        }

        recipeIndex = -1;
        return false;
    }

    /// <summary>
    /// 품목이 유일한 모든 재료 요구를 충족하는지 검사한다. 보관 버퍼와 삭제 요청은 변경하지 않는다.
    /// Decision의 착수 판단과 Execution의 최종 소비 확인이 같은 조건을 사용한다.
    /// </summary>
    public static bool HasRequiredIngredients(
        in RecipeConfigElement recipe,
        DynamicBuffer<RecipeIngredientElement> ingredients,
        DynamicBuffer<StorageSlotElement> storedItems)
    {
        for (int ingredientIndex = 0; ingredientIndex < recipe.IngredientCount; ingredientIndex++)
        {
            var ingredient = ingredients[recipe.IngredientStart + ingredientIndex];
            if (ingredient.Amount <= 0)
            {
                return false;
            }

            // 앞선 행에서 이미 이후 범위의 중복을 확인했으므로 현재 행 뒤만 검사한다.
            for (int laterIndex = ingredientIndex + 1; laterIndex < recipe.IngredientCount; laterIndex++)
            {
                if (ingredients[recipe.IngredientStart + laterIndex].ItemType == ingredient.ItemType)
                {
                    return false;
                }
            }

            int availableAmount = InventorySlotUtility.Count(storedItems, ingredient.ItemType);
            if (availableAmount < ingredient.Amount)
            {
                return false;
            }
        }

        return true;
    }

    // 준비 시점과 실제 선소비 직전에 아이템과 유체를 한 묶음으로 확인한다.
    // 유체 재료가 없으면 inventory는 기본값이다. Execution은 유체 재료가 있을 때만 반환 버퍼를 소비에 쓴다.
    internal static bool HasCraftInputs(Entity building, in RecipeConfigElement recipe,
        in DynamicBuffer<RecipeIngredientElement> ingredients, in DynamicBuffer<StorageSlotElement> stored,
        in BufferLookup<FluidInventoryElement> fluids, out DynamicBuffer<FluidInventoryElement> inventory)
    {
        inventory = default;
        if (!HasRequiredIngredients(recipe, ingredients, stored)) return false;
        return recipe.FluidIngredients.Length == 0 ||
            (fluids.TryGetBuffer(building, out inventory) && FluidInventoryUtility.HasIngredients(inventory, recipe.FluidIngredients));
    }

    internal static bool HasPendingOutput(Entity building, in DynamicBuffer<ProductResult> products,
        in ComponentLookup<FluidProductionResult> fluids)
    {
        return !products.IsEmpty ||
            (fluids.TryGetComponent(building, out var pending) && pending.Amounts.Length > 0);
    }

    // 외부 팩이 요청한 착수 전 검사와 실제 완료 시점의 판정에 같은 산출 슬롯 규칙을 사용한다.
    internal static bool HasOutputSpace(Entity building, in RecipeConfigElement recipe,
        in DynamicBuffer<RecipeOutputElement> outputs, in DynamicBuffer<ProductSlotElement> products,
        in DynamicBuffer<ItemConfigElement> items, in BufferLookup<FluidInventoryElement> inventories,
        in BufferLookup<FluidDefinitionElement> fluids, Entity fluidRegistry)
    {
        for (int i = 0; i < recipe.OutputCount; i++)
        {
            var output = outputs[recipe.OutputStart + i];
            int maximum = items.IsCreated ? ItemRegistry.GetMaxStack(items, output.ItemType) : 0;
            if (InventorySlotUtility.ProductFreeQuantity(products, i, output.ItemType, maximum) < output.Amount)
            {
                return false;
            }
        }
        return recipe.FluidOutputs.Length == 0 ||
            inventories.TryGetBuffer(building, out var inventory) &&
            fluids.TryGetBuffer(fluidRegistry, out var definitions) &&
            FluidInventoryUtility.CanApplyOutputs(inventory, recipe.FluidOutputs, definitions);
    }

    /// <summary>실물에 삭제 표식이 있고 비활성인지 검사한다. 제작 재료의 슬롯 수량은 검사하지 않는다.</summary>
    public static bool CanConsumeStoredItem(Entity item, in ComponentLookup<DestroyItemRequest> destroyRequests)
    {
        if (!destroyRequests.HasComponent(item))
        {
            return false;
        }

        return !destroyRequests.IsComponentEnabled(item);
    }
}

// Decision과 Execution은 세 버퍼가 모두 게시된 경우에만 실행한다.
// 각 시스템은 조회 핸들을 따로 소유하고, 실제 버퍼는 Job의 현재 청크에서만 읽는다.
internal struct CraftingRecipeLookup
{
    [ReadOnly] public BufferLookup<RecipeConfigElement> Recipes;
    [ReadOnly] public BufferLookup<RecipeIngredientElement> Ingredients;
    [ReadOnly] public BufferLookup<RecipeOutputElement> Outputs;

    public CraftingRecipeLookup(ref SystemState state)
    {
        Recipes = state.GetBufferLookup<RecipeConfigElement>(true);
        Ingredients = state.GetBufferLookup<RecipeIngredientElement>(true);
        Outputs = state.GetBufferLookup<RecipeOutputElement>(true);
    }

    public bool UpdateAndCheckBuffers(ref SystemState state, Entity registry)
    {
        Recipes.Update(ref state);
        Ingredients.Update(ref state);
        Outputs.Update(ref state);
        return Recipes.HasBuffer(registry) && Ingredients.HasBuffer(registry) && Outputs.HasBuffer(registry);
    }
}
