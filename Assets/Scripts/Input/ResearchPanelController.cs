using System;
using System.Collections.Generic;
using System.Text;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

/// <summary>표시 루트와 조회할 연구만 소유한다. 활성 연구와 진척은 Registry에서 읽는다.</summary>
public sealed class ResearchPanelController : PeriodicWorldView
{
    private readonly Dictionary<int, ResearchUiNode> _nodesById = new();
    private World _world;
    private Entity _registry;
    private ulong _feedbackToken;
    private Entity _latestRequest;
    public readonly List<ResearchUiNode> Nodes = new();
    public readonly List<ResearchUiNode> VisibleNodes = new();
    public int RootId { get; private set; }
    public int ViewedId { get; private set; }
    public int ActiveId { get; private set; }
    public string ActiveText { get; private set; }
    internal string FacilityText { get; private set; }
    internal bool HasPendingSelection => _latestRequest != Entity.Null;
    public string Feedback { get; private set; }
    public bool Ready { get; private set; }
    public int LayoutVersion { get; private set; }
    internal bool RefreshPeriodically { get; set; } = true;
    public event Action Changed;

    private void OnEnable()
    {
        Refresh();
    }

    private void OnDisable()
    {
        Disconnect();
        Changed?.Invoke();
    }

    private new void LateUpdate()
    {
        if (RefreshPeriodically)
        {
            base.LateUpdate();
        }
        else if (_world != null && (!_world.IsCreated || !ReferenceEquals(_world, World.DefaultGameObjectInjectionWorld)))
        {
            Disconnect();
        }
    }

    private void Disconnect()
    {
        WorldUiRequestFeedbackRelay.Unregister(_feedbackToken);
        _feedbackToken = 0;
        _world = null;
        ClearRegistry();
    }

    private void ClearRegistry()
    {
        WorldUiRequestFeedbackRelay.ClearPending(_feedbackToken);
        _registry = Entity.Null;
        _latestRequest = Entity.Null;
        RootId = 0;
        ViewedId = 0;
        ActiveId = 0;
        ActiveText = string.Empty;
        FacilityText = string.Empty;
        Feedback = string.Empty;
        Ready = false;
        _nodesById.Clear();
        Nodes.Clear();
        VisibleNodes.Clear();
        LayoutVersion++;
    }

    public override void Refresh()
    {
        World current = World.DefaultGameObjectInjectionWorld;
        if (!ReferenceEquals(current, _world))
        {
            Disconnect();
            _world = current;
            _feedbackToken = WorldUiRequestFeedbackRelay.Register(_world, ReceiveFeedback);
        }

        if (_world == null || !_world.IsCreated)
        {
            if (_registry != Entity.Null)
            {
                Disconnect();
            }
            Changed?.Invoke();
            return;
        }

        var manager = _world.EntityManager;
        using var query = manager.CreateEntityQuery(
            ComponentType.ReadOnly<ResearchRegistry>(), ComponentType.ReadOnly<ResearchState>(),
            ComponentType.ReadOnly<ResearchDefinitionElement>(), ComponentType.ReadOnly<ResearchPrerequisiteElement>(),
            ComponentType.ReadOnly<ResearchProgressElement>(), ComponentType.ReadOnly<ResearchIngredientElement>(),
            ComponentType.ReadOnly<ResearchRewardElement>());
        if (!query.HasSingleton<ResearchRegistry>())
        {
            if (_registry != Entity.Null)
            {
                ClearRegistry();
            }
            Changed?.Invoke();
            return;
        }

        Entity registry = query.GetSingletonEntity();
        if (registry != _registry)
        {
            ClearRegistry();
            _registry = registry;
            ReadDefinitions(manager);
        }
        ReadProgress(manager);
        Changed?.Invoke();
    }

    private void ReadDefinitions(EntityManager manager)
    {
        // 설정 초기화가 World의 읽기 전용 정의를 게시하므로 같은 Registry의 주기 갱신은 진척만 읽는다.
        var definitions = manager.GetBuffer<ResearchDefinitionElement>(_registry, true);
        var prerequisites = manager.GetBuffer<ResearchPrerequisiteElement>(_registry, true);
        var ingredients = manager.GetBuffer<ResearchIngredientElement>(_registry, true);
        var rewards = manager.GetBuffer<ResearchRewardElement>(_registry, true);
        using var buildings = manager.CreateEntityQuery(
            ComponentType.ReadOnly<BuildingConfig>(), ComponentType.ReadOnly<BuildingConfigElement>());
        var buildingConfigs = buildings.HasSingleton<BuildingConfig>()
            ? manager.GetBuffer<BuildingConfigElement>(buildings.GetSingletonEntity(), true) : default;
        using var recipes = manager.CreateEntityQuery(
            ComponentType.ReadOnly<RecipeRegistry>(), ComponentType.ReadOnly<RecipeConfigElement>(),
            ComponentType.ReadOnly<RecipeOutputElement>());
        Entity recipeRegistry = recipes.HasSingleton<RecipeRegistry>() ? recipes.GetSingletonEntity() : Entity.Null;
        var recipeConfigs = recipeRegistry != Entity.Null
            ? manager.GetBuffer<RecipeConfigElement>(recipeRegistry, true) : default;
        var recipeOutputs = recipeRegistry != Entity.Null
            ? manager.GetBuffer<RecipeOutputElement>(recipeRegistry, true) : default;

        foreach (var definition in definitions)
        {
            var node = new ResearchUiNode
            {
                Id = definition.StableId,
                Name = definition.DisplayName.ToString(),
                Description = definition.Description.ToString(),
                RequiredProgress = definition.RequiredProgress,
                Rewards = ReadRewards(manager, definition, rewards, buildingConfigs, recipeConfigs, recipeOutputs)
            };
            double cycleCount = Math.Ceiling((double)definition.RequiredProgress / definition.ProgressPerCycle);
            for (int i = 0; i < definition.IngredientCount; i++)
            {
                var ingredient = ingredients[definition.IngredientStart + i];
                node.Materials.Add(new ResearchUiMaterial(ingredient.ItemType, ingredient.Amount, cycleCount * ingredient.Amount));
            }
            for (int i = 0; i < definition.PrerequisiteCount; i++)
            {
                node.Parents.Add(prerequisites[definition.PrerequisiteStart + i].ResearchId);
            }
            Nodes.Add(node);
            _nodesById.Add(node.Id, node);
        }

        int activeId = manager.GetComponentData<ResearchState>(_registry).ActiveResearchId;
        ViewedId = Find(activeId) != null ? activeId : Nodes.Count > 0 ? Nodes[0].Id : 0;
        Ready = ResearchTreeLayoutUtility.TryArrangeAll(Nodes, VisibleNodes);
    }

    private static string ReadRewards(EntityManager manager, in ResearchDefinitionElement definition,
        DynamicBuffer<ResearchRewardElement> rewards, DynamicBuffer<BuildingConfigElement> buildings,
        DynamicBuffer<RecipeConfigElement> recipes, DynamicBuffer<RecipeOutputElement> outputs)
    {
        var text = new StringBuilder();
        for (int i = 0; i < definition.RewardCount; i++)
        {
            var reward = rewards[definition.RewardStart + i];
            switch (reward.Type)
            {
                case ResearchRewardTypeEnum.BuildingUnlock:
                    string buildingName = buildings.IsCreated &&
                        BuildingConfigLookupUtility.TryGetConfig(buildings, reward.BuildingId, out var building)
                        ? PlanetMinerUiNames.Building(building.DisplayName.ToString()) : $"건물 {reward.BuildingId}";
                    text.AppendLine($"건물 해금 / {buildingName}");
                    break;
                case ResearchRewardTypeEnum.RecipeUnlock:
                    text.AppendLine($"레시피 해금 / {ReadRecipeName(manager, recipes, outputs, reward.RecipeId)}");
                    break;
                case ResearchRewardTypeEnum.StatModifier:
                    text.AppendLine($"{StatName(reward.StatKey)} {reward.Bonus:+0.#%;-0.#%;0%}");
                    break;
            }
        }
        return text.Length == 0 ? "보상 없음" : text.ToString().TrimEnd();
    }

    private static string ReadRecipeName(EntityManager manager, DynamicBuffer<RecipeConfigElement> recipes,
        DynamicBuffer<RecipeOutputElement> outputs, int id)
    {
        if (recipes.IsCreated && RecipeConfigLookupUtility.TryGetRecipe(recipes, id, out var recipe))
        {
            if (recipe.TryGetPrimaryOutput(outputs, out var item))
            {
                return BuildingInfoItemCatalog.GetName(item.ItemType);
            }
            if (recipe.FluidOutputs.Length > 0 &&
                FluidConfigLoader.TryGetDefinition(manager, recipe.FluidOutputs[0].FluidId, out var fluid))
            {
                return fluid.DisplayName.ToString();
            }
        }
        return $"레시피 {id}";
    }

    private static string StatName(ResearchStatKeyEnum key) => key switch
    {
        ResearchStatKeyEnum.MiningSpeed => "채굴 속도",
        ResearchStatKeyEnum.CraftingSpeed => "제작 속도",
        ResearchStatKeyEnum.BeltSpeed => "벨트 속도",
        ResearchStatKeyEnum.ResearchSpeed => "연구 속도",
        ResearchStatKeyEnum.UndergroundBeltSpeed => "지하벨트 속도",
        _ => "능력치 보너스"
    };

    private void ReadProgress(EntityManager manager)
    {
        ActiveId = manager.GetComponentData<ResearchState>(_registry).ActiveResearchId;
        foreach (var node in Nodes)
        {
            node.Progress = 0d;
            node.Completed = false;
            node.Active = node.Id == ActiveId;
        }
        foreach (var progress in manager.GetBuffer<ResearchProgressElement>(_registry, true))
        {
            if (_nodesById.TryGetValue(progress.ResearchId, out var node))
            {
                node.Progress = progress.Progress;
                node.Completed = progress.IsCompleted;
            }
        }
        foreach (var node in Nodes)
        {
            node.Available = !node.Completed;
            foreach (int parentId in node.Parents)
            {
                node.Available &= Find(parentId)?.Completed == true;
            }
        }

        var active = Find(ActiveId);
        ActiveText = active == null
            ? "활성 연구 없음"
            : $"전역 연구 {active.Name} / {active.Progress:0.##} / {active.RequiredProgress:0.##}점";
        FacilityText = ReadFacilityStatus(manager, active);
    }

    private static string ReadFacilityStatus(EntityManager manager, ResearchUiNode active)
    {
        using var facilities = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<BuildingIdentity>(), ComponentType.ReadOnly<ResearchCycleState>() },
            None = new[] { ComponentType.ReadOnly<ConstructionSite>(), ComponentType.ReadOnly<PendingBuildingDemolition>() }
        });
        using var buildings = facilities.ToEntityArray(Allocator.Temp);
        int cycling = 0;
        int waitingForRecovery = 0;
        int waitingForMaterials = 0;
        int waitingForPower = 0;
        foreach (Entity building in buildings)
        {
            bool recovering = ResearchRecoveryUtility.Count(manager, building, ItemTypeEnum.None) > 0;
            if (recovering)
            {
                waitingForRecovery++;
            }
            if (active == null)
            {
                continue;
            }
            var cycle = manager.GetComponentData<ResearchCycleState>(building);
            if (cycle.ResearchId == active.Id)
            {
                cycling++;
                if (HasUnpoweredDemand(manager, building))
                {
                    waitingForPower++;
                }
                continue;
            }

            if (recovering || cycle.ResearchId != 0 || !manager.HasComponent<ResearchInputConfigured>(building) ||
                !manager.IsComponentEnabled<ResearchInputConfigured>(building) || !manager.HasBuffer<StorageSlotElement>(building))
            {
                continue;
            }

            var stored = manager.GetBuffer<StorageSlotElement>(building, true);
            bool materialsReady = true;
            foreach (var material in active.Materials)
            {
                materialsReady &= InventorySlotUtility.Count(stored, material.Type) >= material.PerCycle;
            }
            if (!materialsReady)
            {
                waitingForMaterials++;
            }
            else if (HasUnpoweredDemand(manager, building))
            {
                waitingForPower++;
            }
        }
        var status = new StringBuilder($"연구 시설 {buildings.Length:N0}곳");
        if (active != null) status.Append($" / 주기 착수 {cycling:N0}곳");
        if (waitingForMaterials > 0) status.Append($" / 재료 대기 {waitingForMaterials:N0}곳");
        if (waitingForPower > 0) status.Append($" / 전력 대기 {waitingForPower:N0}곳");
        if (waitingForRecovery > 0) status.Append($" / 회수 대기 {waitingForRecovery:N0}곳");
        return status.ToString();
    }

    private static bool HasUnpoweredDemand(EntityManager manager, Entity building)
    {
        if (!manager.HasComponent<PowerDemand>(building) || !manager.IsComponentEnabled<PowerDemand>(building) ||
            !manager.HasComponent<PowerSupplyResult>(building))
        {
            return false;
        }
        var demand = manager.GetComponentData<PowerDemand>(building);
        var supply = manager.GetComponentData<PowerSupplyResult>(building);
        return demand.RequestedEnergy > 0f && (supply.AllocatedEnergy <= 0f || supply.SupplyRatio <= 0f);
    }

    public ResearchUiNode Find(int id) => _nodesById.TryGetValue(id, out var node) ? node : null;

    public void SelectRoot(int id)
    {
        if (!isActiveAndEnabled || !Ready || (id != 0 && Find(id) == null) || RootId == id)
        {
            return;
        }

        RootId = id;
        LayoutVersion++;
        Ready = RootId == 0
            ? ResearchTreeLayoutUtility.TryArrangeAll(Nodes, VisibleNodes)
            : ResearchTreeLayoutUtility.TryArrange(Nodes, RootId, VisibleNodes);
        if (!VisibleNodes.Exists(node => node.Id == ViewedId))
        {
            ViewedId = id;
        }
        Changed?.Invoke();
    }

    public void ViewNode(int id)
    {
        if (!isActiveAndEnabled || Find(id) == null)
        {
            return;
        }

        ViewedId = id;
        Changed?.Invoke();
    }

    public Entity StartViewed()
    {
        if (!isActiveAndEnabled || !Ready || HasPendingSelection || _world == null || !_world.IsCreated ||
            !ReferenceEquals(_world, World.DefaultGameObjectInjectionWorld) ||
            !_world.EntityManager.HasComponent<ResearchRegistry>(_registry))
        {
            return Entity.Null;
        }

        var node = Find(ViewedId);
        if (node == null || !node.Available || node.Active)
        {
            return Entity.Null;
        }

        var manager = _world.EntityManager;
        if (manager.GetComponentData<ResearchState>(_registry).ActiveResearchId != ActiveId)
        {
            Refresh();
            return Entity.Null;
        }
        Entity request = ResearchSelectionRequestUtility.Submit(manager, node.Id);
        WorldUiRequestFeedbackRelay.Track(manager, _feedbackToken, request);
        _latestRequest = request;
        Feedback = "연구 시작 요청 대기 중";
        Changed?.Invoke();
        return request;
    }

    private void ReceiveFeedback(WorldUiRequestFeedback feedback)
    {
        if (!isActiveAndEnabled || feedback.Request != _latestRequest ||
            !ReferenceEquals(_world, World.DefaultGameObjectInjectionWorld))
        {
            return;
        }

        _latestRequest = Entity.Null;
        Feedback = feedback.Message;
        Refresh();
    }
}
