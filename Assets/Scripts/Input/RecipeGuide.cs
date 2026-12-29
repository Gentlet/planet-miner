using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Entities;

/// <summary>선택 화면과 전체 공정 검색이 동일하게 읽는 표시 자료다. 생성한 World 밖에서 번호와 이름을 재사용하지 않는다.</summary>
internal sealed class RecipeGuide
{
    internal sealed class Entry
    {
        internal int Id;
        internal string Key;
        internal string Title;
        internal string Building;
        internal string Research;
        internal int ResearchId;
        internal string Inputs;
        internal string Outputs;
        internal string Conditions;
        internal string Search;
        internal float Seconds;
        internal bool Unlocked;
        internal ItemIndex IconItem;
        internal int IconFluid;
        internal readonly List<(string Label, string Key)> Links = new();

        internal bool Matches(string[] words)
        {
            foreach (var word in words)
            {
                if (Search.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0) return false;
            }
            return true;
        }
    }

    private readonly Dictionary<int, Entry> _entries = new();
    private readonly Dictionary<int, string> _keys = new();
    private readonly Dictionary<int, string> _buildings = new();
    private readonly Dictionary<int, BuildingBehavior> _conditions = new();
    private readonly Dictionary<int, string> _fluids = new();
    private readonly Dictionary<int, (int Id, string Name)> _research = new();
    private readonly Dictionary<ItemIndex, int> _items = new();
    internal IEnumerable<Entry> Entries => _entries.Values;
    internal Entry Find(int recipeId) => _entries.GetValueOrDefault(recipeId);

    internal static string Name(EntityManager manager, int recipeId) =>
        manager.World.GetExistingSystemManaged<ContentCatalogInitializationSystem>()?.Recipes?.Names.GetValueOrDefault(recipeId);

    internal static string[] Words(string text) =>
        (text ?? string.Empty).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);

    internal static RecipeGuide Read(EntityManager manager)
    {
        using var query = manager.CreateEntityQuery(typeof(RecipeRegistry), typeof(RecipeConfigElement),
            typeof(RecipeIngredientElement), typeof(RecipeOutputElement));
        if (!query.HasSingleton<RecipeRegistry>()) return null;
        var guide = new RecipeGuide();
        var content = manager.World.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        guide.IndexContent(manager, content);
        var source = query.GetSingletonEntity();
        var ingredients = manager.GetBuffer<RecipeIngredientElement>(source, true);
        var outputs = manager.GetBuffer<RecipeOutputElement>(source, true);
        var checks = manager.HasBuffer<RecipeStartCheckElement>(source)
            ? manager.GetBuffer<RecipeStartCheckElement>(source, true) : default;
        foreach (var recipe in manager.GetBuffer<RecipeConfigElement>(source, true))
        {
            guide.Add(content, recipe, ingredients, outputs, checks);
        }
        return guide;
    }

    internal bool RefreshUnlocks(EntityManager manager)
    {
        using var query = manager.CreateEntityQuery(typeof(RecipeRegistry), typeof(RecipeConfigElement));
        if (!query.HasSingleton<RecipeRegistry>()) return false;
        bool changed = false;
        foreach (var recipe in query.GetSingletonBuffer<RecipeConfigElement>(true))
        {
            if (!_entries.TryGetValue(recipe.Id, out var entry) || entry.Unlocked == recipe.IsUnlocked) continue;
            entry.Unlocked = recipe.IsUnlocked;
            changed = true;
        }
        return changed;
    }

    private void IndexContent(EntityManager manager, ContentCatalogInitializationSystem content)
    {
        if (content?.Catalog != null)
        {
            for (int i = 1; i <= content.Catalog.Count; i++)
            {
                var definition = content.Catalog[i];
                int id = definition.LegacyId == 0 ? content.Packs.Resolve(definition.Key, definition.Kind) : definition.LegacyId;
                _keys.Add(id, definition.Key);
            }
        }
        using var items = manager.CreateEntityQuery(typeof(ItemRegistry), typeof(ItemConfigElement));
        if (items.HasSingleton<ItemRegistry>())
        {
            foreach (var row in items.GetSingletonBuffer<ItemConfigElement>(true)) _items[row.ItemType] = row.ItemId;
        }
        using var fluids = manager.CreateEntityQuery(typeof(FluidConfig), typeof(FluidDefinitionElement));
        if (fluids.HasSingleton<FluidConfig>())
        {
            foreach (var row in fluids.GetSingletonBuffer<FluidDefinitionElement>(true)) _fluids[row.FluidId] = row.DisplayName.ToString();
        }
        using var buildings = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        if (buildings.HasSingleton<BuildingConfig>())
        {
            foreach (var row in buildings.GetSingletonBuffer<BuildingConfigElement>(true))
            {
                _buildings[row.BuildingId] = PlanetMinerUiNames.Building(row.DisplayName.ToString());
                if (row.Behavior.Action == BuildingActionEnum.Produce) _conditions.Add(row.BuildingId, row.Behavior);
            }
        }
        using var research = manager.CreateEntityQuery(typeof(ResearchRegistry), typeof(ResearchDefinitionElement), typeof(ResearchRewardElement));
        if (!research.HasSingleton<ResearchRegistry>()) return;
        var rewards = research.GetSingletonBuffer<ResearchRewardElement>(true);
        foreach (var row in research.GetSingletonBuffer<ResearchDefinitionElement>(true))
        {
            for (int i = 0; i < row.RewardCount; i++)
            {
                var reward = rewards[row.RewardStart + i];
                if (reward.Type == ResearchRewardTypeEnum.RecipeUnlock)
                {
                    _research[reward.RecipeId] = (row.StableId, row.DisplayName.ToString());
                }
            }
        }
    }

    private void Add(ContentCatalogInitializationSystem content, RecipeConfigElement recipe,
        DynamicBuffer<RecipeIngredientElement> ingredients, DynamicBuffer<RecipeOutputElement> outputs,
        DynamicBuffer<RecipeStartCheckElement> checks)
    {
        var owner = _research.GetValueOrDefault(recipe.Id);
        var entry = new Entry
        {
            Id = recipe.Id, Key = _keys.GetValueOrDefault(recipe.Id, recipe.Id.ToString()),
            Building = _buildings.GetValueOrDefault(recipe.BuildingId, "제작 시설"),
            Title = content?.Recipes?.Names.GetValueOrDefault(recipe.Id),
            Research = owner.Name ?? "처음부터 해금", ResearchId = owner.Id,
            Seconds = recipe.CraftTime, Unlocked = recipe.IsUnlocked
        };
        var inputs = new List<string>();
        var products = new List<string>();
        var conditions = new List<string>();
        string ItemName(ItemIndex type) => content?.FindItem(type)?.DisplayName ?? BuildingInfoItemCatalog.GetName(type);
        string FluidName(int id) => _fluids.GetValueOrDefault(id, id.ToString());

        void AddMaterial(List<string> target, string name, int id, double amount, string role = "")
        {
            target.Add($"{name} × {BuildingInfoSlot.FormatAmount(amount)}{role}");
            if (_keys.TryGetValue(id, out var key) && !entry.Links.Any(link => link.Key == key))
            {
                entry.Links.Add((name, key));
            }
        }
        for (int i = 0; i < recipe.IngredientCount; i++)
        {
            var row = ingredients[recipe.IngredientStart + i];
            AddMaterial(inputs, ItemName(row.ItemType), _items.GetValueOrDefault(row.ItemType), row.Amount, row.IsCatalyst ? " (촉매 유지)" : "");
        }
        foreach (var fluid in recipe.FluidIngredients) AddMaterial(inputs, FluidName(fluid.FluidId), fluid.FluidId, fluid.Amount);
        for (int i = 0; i < recipe.OutputCount; i++)
        {
            var row = outputs[recipe.OutputStart + i];
            AddMaterial(products, ItemName(row.ItemType), _items.GetValueOrDefault(row.ItemType), row.Amount, row.IsByproduct ? " (부산물)" : "");
            if (i == 0)
            {
                entry.IconItem = row.ItemType;
                entry.Title ??= ItemName(row.ItemType);
            }
        }
        foreach (var fluid in recipe.FluidOutputs)
        {
            AddMaterial(products, FluidName(fluid.FluidId), fluid.FluidId, fluid.Amount);
            if (entry.IconItem == ItemIndex.None && entry.IconFluid == 0)
            {
                entry.IconFluid = fluid.FluidId;
                entry.Title ??= FluidName(fluid.FluidId);
            }
        }
        var behavior = _conditions.GetValueOrDefault(recipe.BuildingId);
        foreach (var check in behavior.Conditions)
        {
            conditions.Add($"건물 {(check.Output ? "산출" : "입력")} {ItemName(check.Item)} {check.Amount} {(check.Below ? "미만" : "이상")}");
        }
        for (int i = 0; i < recipe.CheckCount; i++)
        {
            var check = checks[recipe.CheckStart + i];
            string name = check.FluidId != 0 ? FluidName(check.FluidId) : ItemName(check.Item);
            conditions.Add(CheckText(check, name));
        }
        float ratio = Math.Max(behavior.MinimumPowerRatio, recipe.MinimumPowerRatio);
        if (ratio > 0) conditions.Add($"착수 전력 {ratio:P1} 이상");
        if (recipe.WaitForOutputs) conditions.Add("산출 공간 확보 후 착수");
        entry.Inputs = string.Join(" + ", inputs);
        entry.Outputs = string.Join(" + ", products);
        entry.Conditions = string.Join(" / ", conditions);
        entry.Search = string.Join("\n", entry.Key, entry.Title, entry.Inputs, entry.Outputs, entry.Building, entry.Research,
            entry.Conditions, _keys.GetValueOrDefault(recipe.BuildingId), _keys.GetValueOrDefault(owner.Id),
            string.Join("\n", entry.Links.Select(link => link.Key)));
        _entries.Add(entry.Id, entry);
    }

    internal static string CheckText(RecipeStartCheckElement check, string name) =>
        $"{(check.Output ? "산출" : "입력")} {name} {BuildingInfoSlot.FormatAmount(check.Amount)} {(check.Below ? "미만" : "이상")}";
}
