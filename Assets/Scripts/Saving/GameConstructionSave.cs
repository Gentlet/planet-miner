using System;
using System.Collections.Generic;
using System.IO;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>현장의 승인된 배치, 실제 납품량과 공급 예약의 합계를 보존한다.</summary>
internal static class GameConstructionSave
{
    public static SavedConstructionSite Capture(EntityManager manager, Entity entity, string id,
        DynamicBuffer<ItemConfigElement> items, DynamicBuffer<BuildingConfigElement> configs, HashSet<int2> occupied)
    {
        var state = manager.GetComponentData<ConstructionSite>(entity);
        if ((state.Flags & ConstructionSiteFlags.Cancelled) != 0)
        {
            throw new InvalidOperationException("공사 취소가 정산된 뒤 저장할 수 있습니다.");
        }
        var stamp = manager.GetComponentData<PlacementStamp>(entity);
        int2 origin = manager.GetComponentData<GridPosition>(entity).Value;
        var site = new SavedConstructionSite
        {
            Id = id,
            TargetBuildingId = state.TargetBuildingId,
            Origin = GameWorldSnapshot.WriteCell(origin),
            Direction = GameWorldCapture.CapturePlacement(manager, entity, state.TargetBuildingId, origin, configs, occupied),
            Stamp = new SavedPlacementStamp { Tick = stamp.Tick, Receipt = stamp.ReceiptSequence, Order = stamp.Order },
            Disabled = manager.HasComponent<Disabled>(entity),
            AwaitingItemClearance = (state.Flags & ConstructionSiteFlags.AwaitingItemClearance) != 0
        };
        if (manager.HasComponent<PlannedBuildingSettings>(entity))
        {
            var settings = manager.GetComponentData<PlannedBuildingSettings>(entity);
            if (settings.HasRecipe)
            {
                site.PlannedRecipeId = settings.RecipeId;
            }
            if (settings.HasStorageFilter)
            {
                site.PlannedStorageFilter = new SavedStorageFilter();
                GameWorldCapture.CaptureFilter(settings.Filter, site.PlannedStorageFilter, items);
            }
        }
        foreach (var requirement in manager.GetBuffer<ConstructionMaterialRequirementElement>(entity, true))
        {
            site.Materials.Add(new SavedConstructionMaterial
            {
                ItemId = GameWorldCapture.ReadItemId(items, requirement.ItemType),
                RequiredQuantity = requirement.RequiredQuantity, DeliveredQuantity = requirement.DeliveredQuantity,
                ReservedQuantity = requirement.ReservedQuantity
            });
        }
        return site;
    }

    internal static bool IsCompletionRecipe(EntityManager manager, Entity target, int recipeId,
        DynamicBuffer<BuildingConfigElement> configs, ref BuildingSettingsUtility.SettingsReadContext read)
    {
        if (!BuildingSettingsUtility.IsEditableCrafter(manager, target))
        {
            return false;
        }
        // 완공 직후에는 아직 유체를 받을 레시피가 없다. 첫 Command의 초기화로 재고가 사라지지 않게 한다.
        if (manager.HasBuffer<FluidInventoryElement>(target) && !manager.GetBuffer<FluidInventoryElement>(target, true).IsEmpty)
        {
            return false;
        }
        var state = manager.GetComponentData<CrafterState>(target);
        int buildingId = manager.GetComponentData<BuildingIdentity>(target).BuildingId;
        var settings = new PlannedBuildingSettings { HasRecipe = true, RecipeId = recipeId };
        return state.SelectedRecipeId == 0 && !state.IsCraftingActive &&
            BuildingConfigLookupUtility.TryGetConfig(configs, buildingId, out var config) &&
            config.IsUnlocked && !config.Placement.BootstrapOnly &&
            BuildingSettingsUtility.IsAllowed(config, settings, ref read);
    }

    internal static void RestoreCompletionRecipes(EntityManager manager,
        List<SavedCompletionRecipe> recipes, IReadOnlyDictionary<string, Entity> restoredTargets)
    {
        if (recipes.Count == 0)
        {
            return;
        }
        using var query = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        var configs = manager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity(), true);
        var read = new BuildingSettingsUtility.SettingsReadContext(manager);
        var targets = new HashSet<Entity>();
        using var ecb = new EntityCommandBuffer(Allocator.Temp);
        foreach (var recipe in recipes)
        {
            if (string.IsNullOrEmpty(recipe.BuildingId) || !restoredTargets.TryGetValue(recipe.BuildingId, out var target) ||
                !targets.Add(target) || !IsCompletionRecipe(manager, target, recipe.RecipeId, configs, ref read))
            {
                throw new InvalidDataException("완공 레시피 요청과 제작기 상태가 일치하지 않습니다.");
            }
            // 원본과 같이 복원 후 첫 Command에서 입력 슬롯과 입고 보류를 함께 적용한다.
            ecb.AddComponent(ecb.CreateEntity(), new ChangeCrafterRecipeRequest(target, recipe.RecipeId,
                CrafterRecipeRequestSourceEnum.Construction));
        }
        ecb.Playback(manager);
    }

    public static void Record(ref EntityCommandBuffer ecb, EntityManager manager, List<SavedConstructionSite> sites,
        HashSet<int2> occupied, IReadOnlyDictionary<int, ItemIndex> itemTypes, Dictionary<string, int> taskTargets)
    {
        using var configQuery = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement),
            typeof(BuildingConstructionMaterialElement));
        Entity configEntity = configQuery.GetSingletonEntity();
        var configs = manager.GetBuffer<BuildingConfigElement>(configEntity, true);
        var materialConfigs = manager.GetBuffer<BuildingConstructionMaterialElement>(configEntity, true);
        var settingsRead = new BuildingSettingsUtility.SettingsReadContext(manager);

        foreach (var saved in sites)
        {
            if (saved == null)
            {
                throw new InvalidDataException("공사 현장 기록이 비어 있습니다.");
            }
            if (string.IsNullOrEmpty(saved.Id))
            {
                throw new InvalidDataException("공사 현장 저장 ID가 없습니다.");
            }
            if (!BuildingConfigLookupUtility.TryGetConfig(configs, saved.TargetBuildingId, out var config) ||
                config.Placement.BootstrapOnly ||
                !config.IsUnlocked)
            {
                throw new InvalidDataException("저장한 공사 현장의 건물 정의가 유효하지 않습니다.");
            }
            int2 origin = GameWorldSnapshot.ReadCell(saved.Origin);
            GameWorldSnapshot.AddFootprint(occupied, origin, config, saved.Direction);
            var flags = saved.AwaitingItemClearance ? ConstructionSiteFlags.AwaitingItemClearance : ConstructionSiteFlags.None;
            var state = new ConstructionSite(config.BuildingId, flags);
            var stamp = new PlacementStamp(saved.Stamp.Tick, saved.Stamp.Order, saved.Stamp.Receipt);
            var settings = new PlannedBuildingSettings
            {
                HasRecipe = saved.PlannedRecipeId.HasValue,
                RecipeId = saved.PlannedRecipeId.GetValueOrDefault()
            };
            if (saved.PlannedStorageFilter != null)
            {
                settings.HasStorageFilter = true;
                settings.Filter = GameWorldRestore.ReadFilter(saved.PlannedStorageFilter, itemTypes);
            }
            if (!BuildingSettingsUtility.IsAllowed(config, settings, ref settingsRead))
            {
                throw new InvalidDataException("공사 현장의 예정 건물 설정이 유효하지 않습니다.");
            }

            Entity entity = BuildingLifecycleUtility.CreateConstructionSite(ref ecb, origin, config,
                saved.Direction, state, stamp, settings);
            if (!GameWorldRestore.TryRecordTarget(ecb, taskTargets, saved.Id, entity))
            {
                throw new InvalidDataException("공사 현장 저장 ID가 중복됩니다.");
            }
            if (saved.Disabled)
            {
                ecb.AddComponent<Disabled>(entity);
            }
            var requirements = ecb.AddBuffer<ConstructionMaterialRequirementElement>(entity);
            BuildingConfigLookupUtility.PopulateRequirements(materialConfigs, config.BuildingId, ref requirements);
            RestoreDeliveries(saved.Materials, requirements, itemTypes);
        }
    }

    private static void RestoreDeliveries(List<SavedConstructionMaterial> materials,
        DynamicBuffer<ConstructionMaterialRequirementElement> requirements, IReadOnlyDictionary<int, ItemIndex> itemTypes)
    {
        var byType = new Dictionary<ItemIndex, SavedConstructionMaterial>();
        foreach (var material in materials)
        {
            if (material == null)
            {
                throw new InvalidDataException("공사 자재 기록이 비어 있습니다.");
            }
            if (!byType.TryAdd(GameWorldRestore.ResolveItem(material.ItemId, itemTypes), material))
            {
                throw new InvalidDataException("공사 자재 품목이 중복됩니다.");
            }
        }
        if (byType.Count != requirements.Length)
        {
            throw new InvalidDataException("공사 자재 목록이 현재 정의와 일치하지 않습니다.");
        }
        for (int index = 0; index < requirements.Length; index++)
        {
            var requirement = requirements[index];
            if (!byType.TryGetValue(requirement.ItemType, out var material) || material.RequiredQuantity != requirement.RequiredQuantity ||
                material.DeliveredQuantity < 0 || material.ReservedQuantity < 0 ||
                (long)material.DeliveredQuantity + material.ReservedQuantity > requirement.RequiredQuantity)
            {
                throw new InvalidDataException("공사 자재의 요구량 또는 실제 납품량이 유효하지 않습니다.");
            }
            requirement.DeliveredQuantity = material.DeliveredQuantity;
            requirement.ReservedQuantity = material.ReservedQuantity;
            requirements[index] = requirement;
        }
    }
}
