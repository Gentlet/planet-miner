using System;
using System.Collections.Generic;
using System.Text;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

/// <summary>표시 루트와 조회할 연구만 소유한다. 활성 연구와 진척은 Registry에서 읽는다.</summary>
public sealed class ResearchPanelController : PeriodicWorldView
{
    internal readonly struct ChangeImpact
    {
        public readonly World World;
        public readonly Entity Registry;
        public readonly int FromId;
        public readonly int ToId;
        public readonly int FacilityCount;

        public ChangeImpact(World world, Entity registry, int fromId, int toId, int facilityCount)
        {
            World = world;
            Registry = registry;
            FromId = fromId;
            ToId = toId;
            FacilityCount = facilityCount;
        }

        public bool Matches(in ChangeImpact current) => ReferenceEquals(World, current.World) && Registry == current.Registry &&
            FromId == current.FromId && ToId == current.ToId && FacilityCount == current.FacilityCount;
    }

    private readonly Dictionary<int, ResearchUiNode> _nodesById = new();
    private readonly Dictionary<int, int> _buildingRewards = new();
    private World _world;
    private Entity _registry;
    private ulong _feedbackToken;
    private Entity _latestRequest;
    private string _announcement;
    private double _announcementUntil;
    public readonly List<ResearchUiNode> Nodes = new();
    public readonly List<ResearchUiNode> VisibleNodes = new();
    public int RootId { get; private set; }
    public int ViewedId { get; private set; }
    public int ActiveId { get; private set; }
    public string ActiveText { get; private set; }
    internal string FacilityText { get; private set; }
    internal int FacilityCount { get; private set; }
    internal string FacilityAdvice { get; private set; }
    internal int FeedbackResearchId { get; private set; }
    internal WorldUiRequestDispositionEnum FeedbackDisposition { get; private set; }
    internal string Announcement => Time.unscaledTimeAsDouble < _announcementUntil ? _announcement : null;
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
        FacilityCount = 0;
        FacilityAdvice = null;
        Feedback = string.Empty;
        FeedbackResearchId = 0;
        FeedbackDisposition = default;
        _announcement = null;
        _announcementUntil = 0;
        Ready = false;
        _nodesById.Clear();
        _buildingRewards.Clear();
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
                Description = definition.Description.ToString().Replace("철봉과 구리봉",
                    $"{BuildingInfoItemCatalog.GetName(ItemIndex.Iron_Stick)}와 {BuildingInfoItemCatalog.GetName(ItemIndex.Copper_Stick)}"),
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
            for (int i = 0; i < definition.RewardCount; i++)
            {
                var reward = rewards[definition.RewardStart + i];
                if (reward.Type == ResearchRewardTypeEnum.BuildingUnlock)
                {
                    _buildingRewards.TryAdd(reward.BuildingId, node.Id);
                }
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
        if (RecipeGuide.Name(manager, id) is string title) return title;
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
            : $"연구 중 / {active.Name}";
        FacilityText = ReadFacilityStatus(manager, active);
    }

    private string ReadFacilityStatus(EntityManager manager, ResearchUiNode active)
    {
        using var facilities = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<BuildingIdentity>(), ComponentType.ReadOnly<ResearchCycleState>() },
            None = new[] { ComponentType.ReadOnly<ConstructionSite>(), ComponentType.ReadOnly<PendingBuildingDemolition>() }
        });
        using var buildings = facilities.ToEntityArray(Allocator.Temp);
        FacilityCount = buildings.Length;
        int progressing = 0;
        int waitingForRecovery = 0;
        int waitingForMaterials = 0;
        int waitingForPower = 0;
        var shortages = new Dictionary<ItemIndex, long>();
        foreach (Entity building in buildings)
        {
            bool recovering = ResearchRecoveryUtility.Count(manager, building, ItemIndex.None) > 0;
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
                if (TryReadPowerSupply(manager, building, out bool hasPowerDuringCycle))
                {
                    if (hasPowerDuringCycle)
                    {
                        progressing++;
                    }
                    else
                    {
                        waitingForPower++;
                    }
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
                int missing = material.PerCycle - InventorySlotUtility.Count(stored, material.Type);
                if (missing > 0)
                {
                    materialsReady = false;
                    shortages.TryGetValue(material.Type, out long quantity);
                    shortages[material.Type] = quantity + missing;
                }
            }
            if (!materialsReady)
            {
                waitingForMaterials++;
            }
            else if (TryReadPowerSupply(manager, building, out bool hasPowerToBegin) && !hasPowerToBegin)
            {
                waitingForPower++;
            }
        }
        var status = new StringBuilder($"연구 시설 {buildings.Length:N0}곳");
        if (active != null) status.Append($" / 진행 중 {progressing:N0}곳");
        if (waitingForMaterials > 0) status.Append($" / 재료 대기 {waitingForMaterials:N0}곳");
        if (waitingForPower > 0) status.Append($" / 전력 대기 {waitingForPower:N0}곳");
        if (waitingForRecovery > 0) status.Append($" / 회수 대기 {waitingForRecovery:N0}곳");
        var advice = new List<string>();
        if (waitingForMaterials > 0)
        {
            var needed = new List<string>();
            foreach (var material in active.Materials)
            {
                if (shortages.TryGetValue(material.Type, out long missing))
                {
                    needed.Add($"{BuildingInfoItemCatalog.GetName(material.Type)} {missing:N0}개");
                }
            }
            advice.Add($"부족한 재료 {string.Join(", ", needed)} / {ResearchStatusTextUtility.MaterialAdvice}");
        }
        if (waitingForPower > 0) advice.Add("전력망 연결과 발전량을 확인하세요.");
        if (waitingForRecovery > 0) advice.Add("시설에 남은 재료를 회수할 드론과 보관 공간을 확보하세요.");
        FacilityAdvice = advice.Count == 0 ? null : string.Join("\n", advice);
        return status.ToString();
    }

    private static bool TryReadPowerSupply(EntityManager manager, Entity building, out bool powered)
    {
        powered = false;
        if (!manager.HasComponent<PowerDemand>(building) || !manager.IsComponentEnabled<PowerDemand>(building) ||
            !manager.HasComponent<PowerSupplyResult>(building))
        {
            return false;
        }
        var demand = manager.GetComponentData<PowerDemand>(building);
        var supply = manager.GetComponentData<PowerSupplyResult>(building);
        powered = supply.AllocatedEnergy > 0f && supply.SupplyRatio > 0f;
        return demand.RequestedEnergy > 0f;
    }

    public ResearchUiNode Find(int id) => _nodesById.TryGetValue(id, out var node) ? node : null;

    internal int FindBuildingResearch(int buildingId)
    {
        if (!HasCurrentRegistry())
        {
            return 0;
        }
        var configs = ReadBuildingConfigs();
        if (configs.IsCreated && BuildingConfigLookupUtility.TryGetConfig(configs, buildingId, out var building) &&
            building.RequiredResearch != 0 && Find(building.RequiredResearch) != null)
        {
            return building.RequiredResearch;
        }
        return _buildingRewards.TryGetValue(buildingId, out int research) ? research : 0;
    }

    internal int FindResearchFacilityToBuild()
    {
        if (!HasCurrentRegistry())
        {
            return 0;
        }
        var configs = ReadBuildingConfigs();
        if (!configs.IsCreated)
        {
            return 0;
        }
        foreach (var building in configs)
        {
            if (building.Research.IsPresent && building.IsUnlocked && !building.Placement.BootstrapOnly)
            {
                return building.BuildingId;
            }
        }
        return 0;
    }

    private DynamicBuffer<BuildingConfigElement> ReadBuildingConfigs()
    {
        var manager = _world.EntityManager;
        using var buildings = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        return buildings.HasSingleton<BuildingConfig>()
            ? manager.GetBuffer<BuildingConfigElement>(buildings.GetSingletonEntity(), true) : default;
    }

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
            SetViewedNode(id);
        }
        Changed?.Invoke();
    }

    public void ViewNode(int id)
    {
        if (!isActiveAndEnabled || Find(id) == null)
        {
            return;
        }

        SetViewedNode(id);
        Changed?.Invoke();
    }

    private void SetViewedNode(int id)
    {
        // 요청 중인 연구 ID는 결과가 도착할 때까지 보존한다.
        if (id != ViewedId && !HasPendingSelection)
        {
            Feedback = string.Empty;
            FeedbackResearchId = 0;
        }
        ViewedId = id;
    }

    private bool HasCurrentRegistry() => isActiveAndEnabled && Ready && _world != null && _world.IsCreated &&
        ReferenceEquals(_world, World.DefaultGameObjectInjectionWorld) &&
        _world.EntityManager.HasComponent<ResearchState>(_registry);

    internal bool TryReadChangeImpact(out ChangeImpact impact)
    {
        impact = default;
        if (!HasCurrentRegistry() || HasPendingSelection)
        {
            return false;
        }
        var node = Find(ViewedId);
        if (node == null || !node.Available || node.Active)
        {
            return false;
        }
        var manager = _world.EntityManager;
        if (manager.GetComponentData<ResearchState>(_registry).ActiveResearchId != ActiveId)
        {
            Refresh();
            return false;
        }
        int count = 0;
        var active = Find(ActiveId);
        if (active != null && active.Materials.Count > 0)
        {
            // 셀 안에 보관 중인 재료와 달리 시작한 주기의 묶음은 Execution이 이미 소비했다.
            using var query = manager.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<ResearchCycleState>() },
                Options = EntityQueryOptions.IncludeDisabledEntities
            });
            using var cycles = query.ToComponentDataArray<ResearchCycleState>(Allocator.Temp);
            foreach (var cycle in cycles)
            {
                if (cycle.ResearchId == ActiveId) count++;
            }
        }
        impact = new ChangeImpact(_world, _registry, ActiveId, node.Id, count);
        return true;
    }

    internal string DescribeChangeImpact(in ChangeImpact impact)
    {
        if (impact.FacilityCount == 0)
        {
            return "초기화로 잃을 재료가 없습니다. 완료한 주기의 연구 진행도는 유지됩니다.";
        }
        var amounts = new List<string>();
        foreach (var material in Find(impact.FromId).Materials)
        {
            amounts.Add($"{BuildingInfoItemCatalog.GetName(material.Type)} {(long)material.PerCycle * impact.FacilityCount:N0}개");
        }
        return $"시설 {impact.FacilityCount:N0}곳의 연구 주기가 초기화됩니다. 이미 사용한 {string.Join(", ", amounts)}는 돌려받을 수 없습니다. 완료한 주기의 연구 진행도는 유지됩니다.";
    }

    public Entity StartViewed() => StartViewed(null);

    internal Entity StartViewed(ChangeImpact? confirmed)
    {
        if (!TryReadChangeImpact(out var impact) ||
            (confirmed.HasValue && !confirmed.Value.Matches(impact)) ||
            (impact.FacilityCount > 0 && !confirmed.HasValue))
        {
            return Entity.Null;
        }
        var manager = _world.EntityManager;
        Entity request = ResearchSelectionRequestUtility.Submit(manager, impact.ToId);
        WorldUiRequestFeedbackRelay.Track(manager, _feedbackToken, request);
        _latestRequest = request;
        FeedbackResearchId = impact.ToId;
        FeedbackDisposition = default;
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
        FeedbackDisposition = feedback.Disposition;
        if (feedback.Disposition == WorldUiRequestDispositionEnum.Accepted && Find(FeedbackResearchId) is ResearchUiNode node)
        {
            _announcement = $"{node.Name} 연구 시작";
            _announcementUntil = Time.unscaledTimeAsDouble + 4d;
        }
        Refresh();
    }
}
