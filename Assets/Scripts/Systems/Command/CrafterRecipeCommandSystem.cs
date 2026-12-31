using Unity.Collections;
using Unity.Entities;

/// <summary>
/// 역할/목적: Command에서 완공 예정값과 사용자 선택을 검증한다. 실제 변경과 직접 재적용은 기존 제작을 중단한다.
/// 입력·생성자: 외부 ChangeCrafterRecipeRequest, RecipeRegistry/ItemRegistry와 제작기의 입력 구성·재료/생산 버퍼.
/// 출력/소유권: 같은 설정은 성공만 알린다. 입력 재구성 시 상태/진행도/선택/슬롯/필터/용량을 갱신하고 잔여 재료를 같은 제작기의 생산 버퍼로 옮긴다.
/// 이용·정리: 이번 틱 입력을 재구성한 제작기는 EndCommand에 입고 보류를 게시한다. 다음 틱 Command가 이전 보류를 해제한다.
/// 설정 미게시의 선택 요청은 대기하고 검증 실패/처리 요청 삭제는 EndCommand에 기록한다.
/// 가시화: 정상 게임의 구조 변경은 EndCommand에 재생한다. ECB 시스템이 없는 호출 환경은 임시 ECB를 즉시 재생 후 해제한다.
/// </summary>
[UpdateInGroup(typeof(CommandGroup))]
[UpdateAfter(typeof(BuildingDemolitionCommandSystem))]
public partial struct CrafterRecipeCommandSystem : ISystem
{
    private EntityQuery _requestQuery;
    private EntityQuery _inputHoldQuery;
    private ComponentLookup<CrafterState> _crafterStateLookup;
    private ComponentLookup<Storage> _storageLookup;
    private ComponentLookup<StorageFilter> _filterLookup;
    private BufferLookup<BuildingInputSlotElement> _inputSlotLookup;
    private BufferLookup<StorageSlotElement> _storedBufferLookup;
    private BufferLookup<ProductSlotElement> _productBufferLookup;
    private BufferLookup<RecipeConfigElement> _recipeConfigLookup;
    private BufferLookup<RecipeIngredientElement> _recipeIngredientLookup;
    private BufferLookup<ItemConfigElement> _itemConfigLookup;

    public void OnCreate(ref SystemState state)
    {
        _requestQuery = SystemAPI.QueryBuilder()
            .WithAll<ChangeCrafterRecipeRequest>()
            .Build();
        _inputHoldQuery = SystemAPI.QueryBuilder().WithAll<CrafterRecipeInputHold>().Build();

        _crafterStateLookup = state.GetComponentLookup<CrafterState>(false);
        _storageLookup = state.GetComponentLookup<Storage>(false);
        _filterLookup = state.GetComponentLookup<StorageFilter>(false);
        _inputSlotLookup = state.GetBufferLookup<BuildingInputSlotElement>(false);
        _storedBufferLookup = state.GetBufferLookup<StorageSlotElement>(false);
        _productBufferLookup = state.GetBufferLookup<ProductSlotElement>(false);
        _recipeConfigLookup = state.GetBufferLookup<RecipeConfigElement>(true);
        _recipeIngredientLookup = state.GetBufferLookup<RecipeIngredientElement>(true);
        _itemConfigLookup = state.GetBufferLookup<ItemConfigElement>(true);
    }

    public void OnUpdate(ref SystemState state)
    {
        if (_requestQuery.IsEmptyIgnoreFilter && _inputHoldQuery.IsEmptyIgnoreFilter)
        {
            return;
        }

        state.Dependency.Complete();
        var approvals = SystemAPI.TryGetSingletonEntity<ApprovedDemolitionTarget>(out var owner)
            ? state.EntityManager.GetBuffer<ApprovedDemolitionTarget>(owner, true)
            : default;
        bool hasRecipeRegistry = SystemAPI.TryGetSingletonEntity<RecipeRegistry>(out var recipeRegistryEntity);
        bool hasItemRegistry = SystemAPI.TryGetSingletonEntity<ItemRegistry>(out var itemRegistryEntity);

        var ecbSystem = state.World.GetExistingSystemManaged<EndCommandEntityCommandBufferSystem>();
        EntityCommandBuffer ecb;
        bool fallbackPlayback = false;
        if (ecbSystem != null)
        {
            ecb = ecbSystem.CreateCommandBuffer();
        }
        else
        {
            ecb = new EntityCommandBuffer(Allocator.Temp);
            fallbackPlayback = true;
        }

        using (var previousHolds = _inputHoldQuery.ToEntityArray(Allocator.Temp))
        {
            foreach (Entity crafter in previousHolds)
            {
                ecb.RemoveComponent<CrafterRecipeInputHold>(crafter);
            }
        }

        _crafterStateLookup.Update(ref state);
        _storageLookup.Update(ref state);
        _filterLookup.Update(ref state);
        _inputSlotLookup.Update(ref state);
        _storedBufferLookup.Update(ref state);
        _productBufferLookup.Update(ref state);
        _recipeConfigLookup.Update(ref state);
        _recipeIngredientLookup.Update(ref state);
        _itemConfigLookup.Update(ref state);

        bool hasRecipeConfig = hasRecipeRegistry && _recipeConfigLookup.HasBuffer(recipeRegistryEntity) &&
                               _recipeIngredientLookup.HasBuffer(recipeRegistryEntity);
        bool hasItemConfig = hasItemRegistry && _itemConfigLookup.HasBuffer(itemRegistryEntity);
        DynamicBuffer<RecipeConfigElement> recipes = default;
        DynamicBuffer<RecipeIngredientElement> ingredients = default;
        DynamicBuffer<ItemConfigElement> itemConfigs = default;

        using var requestEntities = _requestQuery.ToEntityArray(Allocator.Temp);
        using var requests = _requestQuery.ToComponentDataArray<ChangeCrafterRecipeRequest>(Allocator.Temp);
        using var order = RequestOrder(requests);
        foreach (int i in order)
        {
            var req = requests[i];
            var reqEntity = requestEntities[i];
            Entity crafter = req.TargetCrafter;
            int newRecipeId = req.NewRecipeId;
            bool uiOwned = state.EntityManager.HasComponent<WorldUiRequestOwner>(reqEntity);
            if (newRecipeId < 0 || ApprovedDemolitionTarget.Contains(approvals, crafter))
            {
                Finish(ref ecb, reqEntity, uiOwned, false);
                continue;
            }

            bool applied = false;

            if (BuildingSettingsUtility.IsEditableCrafter(state.EntityManager, crafter))
            {
                var crafterState = _crafterStateLookup[crafter];
                if (!TryGetInputConfiguration(crafter, out var inputSlots, out var storedItems, out var productItems))
                {
                    UnityEngine.Debug.LogError("[CrafterRecipeCommandSystem] Missing Crafter input configuration. Recipe change rejected.");
                    Finish(ref ecb, reqEntity, uiOwned, false);
                    continue;
                }

                // 계산/검증 실패 시 기존 진행도, 슬롯, 필터, 소유 버퍼를 모두 보존한다.
                FixedList512Bytes<BuildingInputSlotElement> slots = default;
                int outputCount = 0;
                if (newRecipeId > 0)
                {
                    if (!hasRecipeConfig || !hasItemConfig)
                    {
                        // 설정 게시를 기다리는 요청은 소비하지 않는다. 해제는 설정 없이도 처리한다.
                        continue;
                    }

                    if (!recipes.IsCreated)
                    {
                        recipes = _recipeConfigLookup[recipeRegistryEntity];
                    }
                    if (!RecipeConfigLookupUtility.TryGetRecipe(recipes, newRecipeId, out var recipe))
                    {
                        UnityEngine.Debug.LogError($"[CrafterRecipeCommandSystem] Unknown recipe {newRecipeId}. Recipe change rejected.");
                        Finish(ref ecb, reqEntity, uiOwned, false);
                        continue;
                    }

                    int buildingId = state.EntityManager.GetComponentData<BuildingIdentity>(crafter).BuildingId;
                    if (!recipe.CanSelectAt(buildingId))
                    {
                        // 잠긴 레시피와 다른 건물의 레시피는 기존 주기와 재고를 건드리기 전에 거부한다.
                        Finish(ref ecb, reqEntity, uiOwned, false);
                        continue;
                    }
                    if (recipe.FluidIngredients.Length + recipe.FluidOutputs.Length > 0 &&
                        !CanSelectFluidRecipe(state.EntityManager, crafter))
                    {
                        Finish(ref ecb, reqEntity, uiOwned, false);
                        continue;
                    }
                    if (!ingredients.IsCreated)
                    {
                        ingredients = _recipeIngredientLookup[recipeRegistryEntity];
                        itemConfigs = _itemConfigLookup[itemRegistryEntity];
                    }
                    outputCount = recipe.OutputCount;
                    if (!BuildingInputSlotUtility.TryCalculate(
                            ingredients, recipe.IngredientStart,
                            recipe.IngredientCount, itemConfigs,
                            out slots, out var error))
                    {
                        UnityEngine.Debug.LogError($"[CrafterRecipeCommandSystem] Invalid input slots for recipe {newRecipeId}: {error}. Recipe change rejected.");
                        Finish(ref ecb, reqEntity, uiOwned, false);
                        continue;
                    }
                }

                // 설정은 앞선 명령까지 적용된 값과 비교한다. 동일한 설정은 선소비한 주기와 입력을 그대로 둔다.
                if (req.Source == CrafterRecipeRequestSourceEnum.BuildingSettings && crafterState.SelectedRecipeId == newRecipeId)
                {
                    Finish(ref ecb, reqEntity, uiOwned, true);
                    continue;
                }

                if (crafterState.SelectedRecipeId != newRecipeId && state.EntityManager.HasBuffer<FluidInventoryElement>(crafter))
                {
                    state.EntityManager.GetBuffer<FluidInventoryElement>(crafter).Clear();
                }

                crafterState.Progress = 0.0f;
                crafterState.WorkRemainder = 0d;
                crafterState.IsCraftingActive = false;

                int nextOutputSlot = productItems.IsEmpty ? 1 : productItems[productItems.Length - 1].SlotIndex + 1;
                foreach (var item in storedItems)
                {
                    if (item.Quantity > 0)
                    {
                        productItems.Add(new ProductSlotElement(nextOutputSlot++, item.ItemType, item.Quantity));
                    }
                }
                storedItems.Clear();
                storedItems.Resize(slots.Length, NativeArrayOptions.ClearMemory);

                // 부산물이 남아 있으면 배출 후에만 다음 제작을 시작한다.
                if (productItems.Length > 0)
                {
                    crafterState.Status = CrafterStatusEnum.WaitingForByproductOutput;
                }
                else
                {
                    crafterState.Status = newRecipeId > 0 ? CrafterStatusEnum.Idle : CrafterStatusEnum.NoRecipe;
                }

                // 입력 용량/품목별 슬롯/필터를 같은 Command 경계에서 갱신한다.
                inputSlots.Clear();
                var filter = new StorageFilter(StorageFilterMode.Whitelist);
                for (int slot = 0; slot < slots.Length; slot++)
                {
                    inputSlots.Add(slots[slot]);
                    filter.Mask.Set((int)slots[slot].ItemType, true);
                }
                _storageLookup[crafter] = new Storage(slots.Length);
                _filterLookup[crafter] = filter;

                if (state.EntityManager.HasComponent<ProductOutputCursor>(crafter))
                {
                    state.EntityManager.SetComponentData(crafter, new ProductOutputCursor(outputCount));
                }
                crafterState.SelectedRecipeId = newRecipeId;
                crafterState.ActiveRecipeId = newRecipeId;
                _crafterStateLookup[crafter] = crafterState;
                // 같은 레시피의 재적용도 입력을 다시 구성했으므로 이 틱에는 입고 후보를 만들지 않는다.
                ecb.AddComponent<CrafterRecipeInputHold>(crafter);
                applied = true;
            }

            Finish(ref ecb, reqEntity, uiOwned, applied);
        }

        if (fallbackPlayback)
        {
            ecb.Playback(state.EntityManager);
            ecb.Dispose();
        }
    }

    private static NativeList<int> RequestOrder(NativeArray<ChangeCrafterRecipeRequest> requests)
    {
        // 직전 완공의 예정값부터 적용한다. UI 소유자 유무에 따른 청크 순서가 이후 선택을 덮어쓰지 않게 한다.
        var order = new NativeList<int>(requests.Length, Allocator.Temp);
        for (int i = 0; i < requests.Length; i++)
        {
            if (requests[i].Source == CrafterRecipeRequestSourceEnum.Construction) order.Add(i);
        }
        for (int i = 0; i < requests.Length; i++)
        {
            if (requests[i].Source != CrafterRecipeRequestSourceEnum.Construction) order.Add(i);
        }
        return order;
    }

    private static void Finish(ref EntityCommandBuffer ecb, Entity request, bool uiOwned, bool applied)
    {
        WorldUiBuildingCommandResult.Finish<ChangeCrafterRecipeRequest>(ref ecb, request, uiOwned,
            WorldUiBuildingCommandKindEnum.ChangeRecipe, applied ? 1 : 0);
    }

    private static bool CanSelectFluidRecipe(EntityManager manager, Entity crafter)
    {
        if (!manager.HasComponent<FluidBuilding>(crafter) || !manager.HasBuffer<FluidInventoryElement>(crafter) ||
            !manager.HasComponent<FluidProductionResult>(crafter))
        {
            return false;
        }
        return manager.GetComponentData<FluidBuilding>(crafter).Config.Role == FluidBuildingRole.Crafter;
    }

    private bool TryGetInputConfiguration(Entity crafter,
        out DynamicBuffer<BuildingInputSlotElement> inputSlots,
        out DynamicBuffer<StorageSlotElement> storedItems,
        out DynamicBuffer<ProductSlotElement> productItems)
    {
        inputSlots = default;
        storedItems = default;
        productItems = default;
        return _storageLookup.HasComponent(crafter) && _filterLookup.HasComponent(crafter) &&
               _inputSlotLookup.TryGetBuffer(crafter, out inputSlots) &&
               _storedBufferLookup.TryGetBuffer(crafter, out storedItems) &&
               _productBufferLookup.TryGetBuffer(crafter, out productItems);
    }
}
