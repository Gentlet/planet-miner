using System;
using Unity.Entities;

public static class BuildingSettingsUtility
{
    public static bool IsValidFilter(in StorageFilter filter, in FixedBitSet registeredItems)
    {
        if (filter.Mode != StorageFilterMode.AllowAll && filter.Mode != StorageFilterMode.Whitelist &&
            filter.Mode != StorageFilterMode.Blacklist)
        {
            return false;
        }
        return (filter.Mask.Part0 & ~registeredItems.Part0) == 0 &&
            (filter.Mask.Part1 & ~registeredItems.Part1) == 0;
    }

    public static FixedBitSet RegisteredItems(DynamicBuffer<ItemConfigElement> items)
    {
        FixedBitSet mask = default;
        foreach (var item in items)
        {
            if (item.ItemType != ItemTypeEnum.None)
            {
                mask.Set((byte)item.ItemType, true);
            }
        }
        return mask;
    }

    internal static bool IsAllowed(in BuildingConfigElement config, in PlannedBuildingSettings settings, ref SettingsReadContext read)
    {
        if (settings.InitialPipeFluidId != 0 && (config.Fluid.Role != FluidBuildingRole.Pipe ||
                config.Underground.Kind != UndergroundTransportKind.None || settings.HasRecipe || settings.HasStorageFilter ||
                !read.HasFluid(settings.InitialPipeFluidId)))
        {
            return false;
        }
        return IsAllowed(config.BuildingId, config.Crafting.IsPresent, config.ItemStorage.FilterEditable, settings, ref read);
    }

    private static bool IsAllowed(int buildingId, bool supportsRecipe, bool supportsFilter, in PlannedBuildingSettings settings, ref SettingsReadContext read)
    {
        if (settings.HasRecipe)
        {
            if (!supportsRecipe || settings.RecipeId < 0)
            {
                return false;
            }
            if (settings.RecipeId > 0)
            {
                var entries = read.Recipes;
                if (!entries.IsCreated || !RecipeConfigLookupUtility.TryGetRecipe(entries, settings.RecipeId, out var recipe))
                {
                    return false;
                }
                if (!recipe.CanSelectAt(buildingId))
                {
                    return false;
                }
            }
        }
        if (settings.HasStorageFilter)
        {
            if (!supportsFilter)
            {
                return false;
            }
            if (!read.TryReadItemMask(out var mask) || !IsValidFilter(settings.Filter, mask))
            {
                return false;
            }
        }
        return true;
    }

    internal ref struct SettingsReadContext
    {
        private readonly EntityManager _manager;
        private bool _recipesRead;
        private DynamicBuffer<RecipeConfigElement> _recipes;
        private bool _fluidsRead;
        private DynamicBuffer<FluidDefinitionElement> _fluids;
        private bool _itemMaskRead;
        private bool _hasItemMask;
        private FixedBitSet _itemMask;

        internal SettingsReadContext(EntityManager manager)
        {
            this = default;
            _manager = manager;
        }

        internal DynamicBuffer<RecipeConfigElement> Recipes
        {
            get
            {
                if (!_recipesRead)
                {
                    using var query = _manager.CreateEntityQuery(typeof(RecipeRegistry), typeof(RecipeConfigElement));
                    if (query.CalculateEntityCount() == 1)
                    {
                        _recipes = _manager.GetBuffer<RecipeConfigElement>(query.GetSingletonEntity(), true);
                    }
                    _recipesRead = true;
                }
                return _recipes;
            }
        }

        internal bool HasFluid(int fluidId)
        {
            if (!_fluidsRead)
            {
                using var query = _manager.CreateEntityQuery(typeof(FluidConfig), typeof(FluidDefinitionElement));
                if (query.CalculateEntityCount() == 1)
                {
                    _fluids = _manager.GetBuffer<FluidDefinitionElement>(query.GetSingletonEntity(), true);
                }
                _fluidsRead = true;
            }
            return _fluids.IsCreated && FluidConfigLoader.TryGetDefinition(_fluids, fluidId, out _);
        }

        internal bool TryReadItemMask(out FixedBitSet mask)
        {
            if (!_itemMaskRead)
            {
                using var query = _manager.CreateEntityQuery(typeof(ItemRegistry), typeof(ItemConfigElement));
                if (query.CalculateEntityCount() == 1)
                {
                    _itemMask = RegisteredItems(_manager.GetBuffer<ItemConfigElement>(query.GetSingletonEntity(), true));
                    _hasItemMask = true;
                }
                _itemMaskRead = true;
            }
            mask = _itemMask;
            return _hasItemMask;
        }
    }

    public static bool IsEditableCrafter(EntityManager manager, Entity target) =>
        manager.HasComponent<CrafterState>(target) && manager.HasComponent<BuildingIdentity>(target) &&
        !manager.HasComponent<PendingBuildingDemolition>(target) &&
        !manager.HasComponent<Disabled>(target) && !manager.HasComponent<Prefab>(target);

    public static Entity Submit(EntityManager manager, Entity target, in PlannedBuildingSettings settings)
    {
        if (!manager.HasComponent<BuildingIdentity>(target))
        {
            return Entity.Null;
        }
        var read = new SettingsReadContext(manager);
        int buildingId = manager.GetComponentData<BuildingIdentity>(target).BuildingId;
        if (!settings.HasValues || settings.InitialPipeFluidId != 0 || !IsAllowed(buildingId, IsEditableCrafter(manager, target),
            manager.HasComponent<EditableStorageFilter>(target), settings, ref read))
        {
            return Entity.Null;
        }
        if (settings.HasRecipe)
        {
            Entity request = manager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
            manager.SetComponentData(request, new ChangeCrafterRecipeRequest(target, settings.RecipeId));
            return request;
        }
        using var query = manager.CreateEntityQuery(typeof(StorageFilterRequestSequence));
        Entity sequenceEntity = query.IsEmptyIgnoreFilter
            ? manager.CreateEntity(typeof(StorageFilterRequestSequence)) : query.GetSingletonEntity();
        var sequence = manager.GetComponentData<StorageFilterRequestSequence>(sequenceEntity);
        if (sequence.LastIssued == ulong.MaxValue)
        {
            throw new InvalidOperationException("Storage filter request sequence exhausted.");
        }
        sequence.LastIssued++;
        manager.SetComponentData(sequenceEntity, sequence);
        Entity filterRequest = manager.CreateEntity(typeof(ChangeStorageFilterRequest));
        manager.SetComponentData(filterRequest, new ChangeStorageFilterRequest
        {
            Target = target, Filter = settings.Filter, Sequence = sequence.LastIssued
        });
        return filterRequest;
    }
}
