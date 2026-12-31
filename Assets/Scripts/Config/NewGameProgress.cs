using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Entities;

/// <summary>
/// 실제 후보 설정으로 새 게임의 한 가지 건설/연구 순서를 찾는다. 기존 저장과 틱의 재고/해금은 읽거나 수정하지 않는다.
/// 무한대는 반복 조달 경로가 있다는 표시다. 매장량, 수송 시간과 동시 전력 수요는 추정하지 않는다.
/// </summary>
internal sealed class NewGameProgress
{
    private sealed class Step
    {
        internal int Id;
        internal readonly List<int> Gates = new();
        internal readonly Dictionary<int, double> Needs = new();
        internal readonly Dictionary<int, double> Consume = new();
        internal readonly Dictionary<int, double> Products = new();
        internal bool NeedsLab;
        internal int Crafter;
        internal bool NeedsPower => NeedsLab || Crafter != 0;
        internal double StartPower;
        internal string Blocked;
        internal string Action;

        internal void Require(int id, double quantity, bool consume = true)
        {
            Needs[id] = Math.Max(Needs.GetValueOrDefault(id), quantity);
            if (consume) Consume[id] = quantity;
        }
    }

    private readonly Dictionary<int, string> _keys = new();
    private readonly HashSet<int> _packResources = new();
    private readonly Dictionary<int, double> _available = new();
    private readonly HashSet<int> _completed = new();
    private readonly HashSet<int> _repeating = new();
    private readonly List<ItemIndex> _minerals = new();
    private readonly HashSet<int> _sources = new();
    private readonly Dictionary<int, BuildingConfigElement> _buildings = new();
    private readonly Dictionary<int, Step> _costs = new();
    private readonly Dictionary<int, int> _recipeOwners = new();
    private readonly List<Step> _projects = new();
    private readonly List<Step> _recipes = new();
    private readonly List<Step> _goals = new();
    private readonly PackGoals _goalDefinitions;
    private readonly ItemConfigElement[] _items;
    private bool _hasLab;
    private double _capacity;

    internal NewGameProgress(EntityManager manager, ContentCatalogInitializationSystem content, IReadOnlyList<ResourcePreviewRow> terrain)
    {
        _items = Read<ItemConfigElement>(manager);
        var natural = new HashSet<string>(terrain.Where(t => t.CanGenerate).Select(t => t.Key), StringComparer.Ordinal);
        for (int i = 1; i <= content.Catalog.Count; i++)
        {
            var entry = content.Catalog[i];
            int id = entry.LegacyId != 0 ? entry.LegacyId : content.Packs.Resolve(entry.Key, entry.Kind);
            _keys.Add(id, entry.Key);
            if (entry.Kind is not (ContentKindEnum.Item or ContentKindEnum.Fluid)) continue;
            if (entry.LegacyId == 0) _packResources.Add(id);
            if (!natural.Contains(entry.Key)) continue;
            if (entry.Kind == ContentKindEnum.Fluid) _sources.Add(id);
        }
        foreach (var item in _items)
        {
            if (item.ItemType != ItemIndex.None && _keys.TryGetValue(item.ItemId, out var key) && natural.Contains(key))
                _minerals.Add(item.ItemType);
        }
        foreach (var stock in Read<StartingItemConfigElement>(manager))
        {
            _available[Item(stock.ItemType)] = stock.Quantity;
        }
        ReadBuildings(manager);
        ReadResearch(manager);
        ReadRecipes(manager);
        _goalDefinitions = content.Goals;
    }

    private static T[] Read<T>(EntityManager manager) where T : unmanaged, IBufferElementData
    {
        using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<T>());
        return query.GetSingletonBuffer<T>(true).AsNativeArray().ToArray();
    }

    private int Item(ItemIndex index) => _items[index.Value].ItemId;

    private void ReadBuildings(EntityManager manager)
    {
        foreach (var building in Read<BuildingConfigElement>(manager))
        {
            var step = new Step { Id = building.BuildingId, Action = "건설" };
            if (!building.IsUnlocked && building.RequiredResearch > 0)
            {
                step.Gates.Add(building.RequiredResearch);
            }
            if (building.Mining.IsPresent && !_minerals.Exists(building.MiningTargets.Allows))
            {
                step.Blocked = "채굴기를 배치할 광맥의 생성 조건을 확인하세요.";
            }
            if (building.Fluid.Role == FluidBuildingRole.WaterIntake && !_sources.Contains(building.Fluid.ProducedFluidId))
            {
                step.Blocked = $"취수기 배치에 필요한 자연 유체원 없음 / {_keys[building.Fluid.ProducedFluidId]}";
            }
            _buildings.Add(step.Id, building);
            _costs.Add(step.Id, step);
            _projects.Add(step);
        }
        foreach (var cost in Read<BuildingConstructionMaterialElement>(manager))
        {
            if (!_buildings[cost.BuildingId].Placement.BootstrapOnly)
            {
                _costs[cost.BuildingId].Require(Item(cost.ItemType), cost.Quantity);
            }
        }
    }

    private void ReadResearch(EntityManager manager)
    {
        var parents = Read<ResearchPrerequisiteElement>(manager);
        var costs = Read<ResearchIngredientElement>(manager);
        var rewards = Read<ResearchRewardElement>(manager);
        foreach (var row in Read<ResearchDefinitionElement>(manager))
        {
            double cycles = Math.Ceiling((double)row.RequiredProgress / row.ProgressPerCycle);
            var step = new Step { Id = row.StableId, Action = $"연구 {cycles:N0}주기", NeedsLab = true };
            for (int i = 0; i < row.PrerequisiteCount; i++)
            {
                step.Gates.Add(parents[row.PrerequisiteStart + i].ResearchId);
            }
            for (int i = 0; i < row.IngredientCount; i++)
            {
                var amount = costs[row.IngredientStart + i];
                step.Require(Item(amount.ItemType), amount.Amount * cycles);
            }
            for (int i = 0; i < row.RewardCount; i++)
            {
                var reward = rewards[row.RewardStart + i];
                if (reward.Type == ResearchRewardTypeEnum.RecipeUnlock) _recipeOwners.Add(reward.RecipeId, row.StableId);
            }
            _projects.Add(step);
        }
    }

    private void ReadRecipes(EntityManager manager)
    {
        var ingredients = Read<RecipeIngredientElement>(manager);
        var outputs = Read<RecipeOutputElement>(manager);
        // 구형 사전 등록 레지스트리는 조건이 없으면 기존 세 버퍼만으로 유효하다.
        using var registry = manager.CreateEntityQuery(ComponentType.ReadOnly<RecipeRegistry>());
        Entity source = registry.GetSingletonEntity();
        var checks = manager.HasBuffer<RecipeStartCheckElement>(source)
            ? manager.GetBuffer<RecipeStartCheckElement>(source, true).AsNativeArray().ToArray()
            : Array.Empty<RecipeStartCheckElement>();
        var capacity = Read<FluidDefinitionElement>(manager).ToDictionary(f => f.FluidId, f => f.MaxStack);
        foreach (var recipe in Read<RecipeConfigElement>(manager))
        {
            var step = new Step { Id = recipe.Id, Action = "제작", Crafter = recipe.BuildingId };
            step.Gates.Add(recipe.BuildingId);
            if (!recipe.IsUnlocked && _recipeOwners.TryGetValue(recipe.Id, out int owner)) step.Gates.Add(owner);
            var storage = new Dictionary<int, long>();
            long slots = 0;
            for (int i = 0; i < recipe.IngredientCount; i++)
            {
                var amount = ingredients[recipe.IngredientStart + i];
                int id = Item(amount.ItemType);
                step.Require(id, amount.Amount, !amount.IsCatalyst);
                // 사전 등록 공정은 같은 품목에 여러 칸을 배정할 수 있다. 실제 공정 선택과 같은 올림을 쓴다.
                int stack = _items[amount.ItemType.Value].MaxStack;
                long required = BuildingInputSlotUtility.RequiredSlotCount(amount.Amount, stack);
                slots += required;
                storage[id] = required * stack;
            }
            if (slots > GameConstants.MaxStorageSlots) step.Blocked = $"입력 슬롯 초과 / {slots}/{GameConstants.MaxStorageSlots}";
            foreach (var input in recipe.FluidIngredients) step.Require(input.FluidId, input.Amount);
            for (int i = 0; i < recipe.OutputCount; i++)
            {
                var output = outputs[recipe.OutputStart + i];
                step.Products[Item(output.ItemType)] = output.Amount;
            }
            foreach (var output in recipe.FluidOutputs) step.Products[output.FluidId] = output.Amount;
            var building = _buildings[recipe.BuildingId];
            ApplyConditions(step, building.Behavior, building.Power.Work.MaximumConsumption, storage);
            step.StartPower = Math.Max(step.StartPower, recipe.MinimumPowerRatio * building.Power.Work.MaximumConsumption);
            for (int i = 0; i < recipe.CheckCount; i++)
            {
                var check = checks[recipe.CheckStart + i];
                int id = check.FluidId != 0 ? check.FluidId : Item(check.Item);
                if (check.Output)
                {
                    if (!check.Matches(0)) step.Blocked = $"첫 묶음 이전에 산출 재고 필요 / {_keys[id]}";
                    continue;
                }
                if (!check.Below)
                {
                    double limit = check.FluidId != 0
                        ? FluidInventoryUtility.InputCapacity(FluidInventoryUtility.GetRecipeAmount(recipe.FluidIngredients, id),
                            capacity[id], step.Products.ContainsKey(id))
                        : storage.GetValueOrDefault(id);
                    if (check.Amount > limit) step.Blocked = $"입력 용량 초과 / {_keys[id]} / 최대 {limit}";
                    step.Require(id, check.Amount, false);
                }
            }
            for (int i = 0; i < recipe.CheckCount; i++)
            {
                var check = checks[recipe.CheckStart + i];
                int id = check.FluidId != 0 ? check.FluidId : Item(check.Item);
                if (!check.Output && check.Below && !check.Matches(step.Needs[id]))
                {
                    step.Blocked = $"재료 또는 건물 조건과 공정 재고 상한 충돌 / {_keys[id]}";
                }
            }
            CheckUpperBounds(step, building.Behavior);
            _recipes.Add(step);
        }
    }

    private void PlanGoals(ModInspectionReport report)
    {
        if (_goalDefinitions == null) return;
        // 건물은 앞 목표에서 완공한 수량을 재사용한다. 납품만 매번 주 시설에서 차감한다.
        var built = new Dictionary<int, int>();
        foreach (var goal in _goalDefinitions.Definitions)
        {
            var step = new Step { Id = goal.Id, Action = "목표 / " + goal.DisplayName };
            step.Gates.AddRange(goal.Prerequisites);
            foreach (var row in goal.Buildings)
            {
                step.Gates.Add(row.BuildingId);
                string operation = row.Powered ? " 전력 가동" : "";
                step.Action += $" / {row.DisplayName} {row.Count}대{operation}";
                if (row.Powered && _capacity <= 0)
                {
                    step.Blocked = $"작업 전력 공급 불가 / {_keys[row.BuildingId]}";
                }
                else if (row.Powered && _buildings[row.BuildingId].Crafting.IsPresent &&
                    !_recipes.Any(recipe => recipe.Crafter == row.BuildingId && _completed.Contains(recipe.Id)))
                {
                    step.Blocked = $"전력 가동에 필요한 제작 공정 미도달 / {_keys[row.BuildingId]}";
                }
                // 건설 단계에서 첫 한 대의 비용을 이미 지불했다.
                int additional = row.Count - built.GetValueOrDefault(row.BuildingId, 1);
                if (additional <= 0) continue;
                foreach (var amount in _costs[row.BuildingId].Consume)
                {
                    step.Require(amount.Key, step.Needs.GetValueOrDefault(amount.Key) + amount.Value * additional);
                }
            }
            foreach (var row in goal.Deliveries)
            {
                step.Require(row.ItemId, step.Needs.GetValueOrDefault(row.ItemId) + row.Amount);
            }
            _goals.Add(step);
            if (!CanRun(step, false)) continue;
            Complete(step, report);
            foreach (var row in goal.Buildings)
            {
                built[row.BuildingId] = Math.Max(built.GetValueOrDefault(row.BuildingId), row.Count);
            }
        }
    }

    private void ApplyConditions(Step step, BuildingBehavior behavior, float consumption, Dictionary<int, long> storage)
    {
        step.StartPower = Math.Max(step.StartPower, behavior.MinimumPowerRatio * consumption);
        foreach (var rule in behavior.Conditions)
        {
            int id = Item(rule.Item);
            if (rule.Output)
            {
                if (!rule.Matches(0)) step.Blocked = $"첫 묶음 이전에 산출 재고 필요 / {_keys[id]}";
                continue;
            }
            if (rule.Below) continue;
            if (storage.GetValueOrDefault(id) < rule.Amount)
            {
                step.Blocked = $"입력 전용 슬롯 또는 용량 부족 / {_keys[id]}";
                continue;
            }
            step.Require(id, rule.Amount, false);
        }
    }

    private void CheckUpperBounds(Step step, BuildingBehavior behavior)
    {
        foreach (var rule in behavior.Conditions)
        {
            if (rule.Below && !rule.Output && step.Needs.GetValueOrDefault(Item(rule.Item)) >= rule.Amount)
            {
                step.Blocked = $"착수 재료와 재고 상한 충돌 / {_keys[Item(rule.Item)]}";
            }
        }
    }

    internal void Analyze(ModInspectionReport report)
    {
        report.Route.Add("지급품으로 기본 설비를 한 대씩 짓고 연구와 생산을 순차 실행하는 예시입니다. 반복 조달은 고갈 전 재채굴과 추가 건설을 가정합니다. 실제 배치, 동시 전력과 운송은 확인이 필요합니다.");
        report.Route.Add("시작 지급 / " + Amounts(_available));
        foreach (var building in _buildings.Values)
        {
            if (building.Placement.BootstrapOnly) Complete(_costs[building.BuildingId], report);
        }
        BuildFirst(b => b.Power.Grid.IsPresent, report);
        BuildFirst(b => b.BeltTransport.IsPresent, report);
        BuildFirst(b => b.Mining.IsPresent, report);
        BuildFirst(b => b.Crafting.IsPresent, report);
        BuildFirst(b => b.Research.IsPresent, report);
        report.Route.Add("기본 설비 차감 뒤 / " + Amounts(_available));

        // 반복 조달이 가능한 경로를 먼저 확장한다. 더는 늘지 않을 때만 유한 재고로 한 단계 전진한다.
        // 각 단계는 한 번만 완료하고 제한된 제작은 반복 경로로 바뀔 때 한 번 더 처리한다.
        bool changed;
        do
        {
            changed = UpdateSupply();
            foreach (var step in _recipes)
            {
                if (_repeating.Contains(step.Id) || !CanRun(step, true)) continue;
                _repeating.Add(step.Id);
                Complete(step, report);
                changed = true;
            }
            foreach (var step in _projects)
            {
                if (_completed.Contains(step.Id) || !CanRun(step, true)) continue;
                Complete(step, report);
                changed = true;
            }
            if (!changed)
            {
                var next = _projects.Concat(_recipes).FirstOrDefault(s => !_completed.Contains(s.Id) && CanRun(s, false));
                if (next != null)
                {
                    Complete(next, report);
                    changed = true;
                }
            }
        }
        while (changed);
        PlanGoals(report);
        DescribeLimits(report);
    }

    private void BuildFirst(Func<BuildingConfigElement, bool> matches, ModInspectionReport report)
    {
        foreach (var row in _buildings.Values)
        {
            if (_completed.Contains(row.BuildingId) || !matches(row)) continue;
            var cost = _costs[row.BuildingId];
            if (!CanRun(cost, false)) continue;
            Complete(cost, report);
            return;
        }
    }

    private bool UpdateSupply()
    {
        bool changed = false;
        double capacity = 0;
        foreach (var row in _buildings.Values)
        {
            if (!_completed.Contains(row.BuildingId)) continue;
            var generator = row.Power.Generation;
            if (generator.IsPresent)
            {
                bool fueled = !generator.FuelStorage.IsPresent;
                foreach (var fuel in generator.FuelStorage.Fuels)
                {
                    fueled |= double.IsPositiveInfinity(_available.GetValueOrDefault(Item(fuel.ItemType)));
                }
                if (fueled)
                {
                    bool repeatable = !row.Placement.BootstrapOnly && CanRun(_costs[row.BuildingId], true);
                    capacity += repeatable ? double.PositiveInfinity : generator.MaximumGeneration;
                }
            }
            // 새로 확보한 발전량은 다음 반복에서 읽어 설비를 순회하는 순서와 무관하게 채굴을 연다.
            if (row.Mining.IsPresent && _capacity > 0)
            {
                foreach (var item in _minerals)
                {
                    if (row.MiningTargets.Allows(item)) changed |= Provide(Item(item));
                }
            }
            if (row.Fluid.Role == FluidBuildingRole.WaterIntake) changed |= Provide(row.Fluid.ProducedFluidId);
            if (row.Research.IsPresent) _hasLab = true;
        }
        changed |= _capacity != capacity;
        _capacity = capacity;
        return changed;
    }

    private bool Provide(int id)
    {
        if (double.IsPositiveInfinity(_available.GetValueOrDefault(id))) return false;
        _available[id] = double.PositiveInfinity;
        return true;
    }

    private bool CanRun(Step step, bool requireRecurring)
    {
        if (step.Blocked != null || step.StartPower > _capacity || step.NeedsLab && !_hasLab) return false;
        if (step.NeedsPower && _capacity <= 0) return false;
        foreach (int gate in step.Gates)
        {
            if (!_completed.Contains(gate)) return false;
        }
        foreach (var need in step.Needs)
        {
            double supply = _available.GetValueOrDefault(need.Key);
            if (supply < need.Value) return false;
            // 촉매는 착수할 만큼만 확보하면 같은 설비에서 다음 묶음에도 사용할 수 있다.
            if (requireRecurring && step.Consume.ContainsKey(need.Key) && !double.IsPositiveInfinity(supply)) return false;
        }
        return true;
    }

    private void Complete(Step step, ModInspectionReport report)
    {
        _completed.Add(step.Id);
        foreach (var cost in step.Consume) _available[cost.Key] -= cost.Value;
        bool recurring = _repeating.Contains(step.Id);
        foreach (var product in step.Products)
        {
            if (recurring) Provide(product.Key);
            else _available[product.Key] = _available.GetValueOrDefault(product.Key) + product.Value;
        }
        string output = step.Products.Count == 0 ? "" : $" → {Amounts(step.Products)} / {(recurring ? "반복" : "한 묶음")}";
        string costText = step.Consume.Count == 0 ? "추가 소비 없음" : Amounts(step.Consume);
        if (step.Needs.Any(need => need.Value != step.Consume.GetValueOrDefault(need.Key)))
        {
            costText = $"착수 시 보유 {Amounts(step.Needs)} / 소비 {costText}";
        }
        report.Route.Add($"{step.Action} / {_keys[step.Id]}\n{costText}{output}");
    }

    private string Amounts(Dictionary<int, double> amounts) => string.Join(", ", amounts.Select(amount =>
        $"{_keys[amount.Key]} × {amount.Value:0.###}"));

    private void DescribeLimits(ModInspectionReport report)
    {
        var unused = new HashSet<int>(_packResources);
        foreach (var step in _projects.Concat(_recipes).Concat(_goals))
        {
            unused.ExceptWith(step.Needs.Keys);
            if (_completed.Contains(step.Id))
            {
                if (step.Products.Count > 0 && !_repeating.Contains(step.Id))
                {
                    report.Issues.Add($"{_keys[step.Id]} / 한 묶음 뒤 반복 조달 경로를 확인하지 못했습니다.");
                }
                continue;
            }
            var missing = new List<string>();
            if (step.Blocked != null) missing.Add(step.Blocked);
            if (step.NeedsLab && !_hasLab) missing.Add("연구 시설");
            if (step.NeedsPower && _capacity <= 0) missing.Add("작업 전력 공급 불가");
            else if (_capacity < step.StartPower) missing.Add($"발전 상한 {_capacity:G6} / 단독 착수 {step.StartPower:G6} 필요");
            foreach (int gate in step.Gates)
            {
                if (!_completed.Contains(gate)) missing.Add(_keys[gate]);
            }
            foreach (var need in step.Needs)
            {
                double supply = _available.GetValueOrDefault(need.Key);
                if (supply < need.Value) missing.Add($"{_keys[need.Key]} / 필요 {need.Value:0.###}, 확보 {supply:0.###}");
            }
            report.Issues.Add($"{_keys[step.Id]} / 예시 경로에서 미도달\n{string.Join(", ", missing)}");
        }
        foreach (var building in _buildings.Values)
        {
            foreach (var fuel in building.Power.Generation.FuelStorage.Fuels) unused.Remove(Item(fuel.ItemType));
        }
        foreach (var id in _packResources.OrderBy(id => _keys[id], StringComparer.Ordinal))
        {
            if (!_available.ContainsKey(id)) report.Issues.Add($"{_keys[id]} / 조달 경로 미확인");
            else if (unused.Contains(id)) report.Issues.Add($"{_keys[id]} / 소비처 미확인 / 의도한 최종 산출물인지 확인하세요.");
        }
    }
}
