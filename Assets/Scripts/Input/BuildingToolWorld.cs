using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

internal enum BuildingToolRangeRequestKind : byte
{
    CancelSite,
    Demolition,
    Recovery,
    Excluded
}

internal readonly struct BuildingToolRangeTarget
{
    public readonly Entity Target;
    public readonly BuildingToolRangeRequestKind Kind;
    public readonly int2 Position;
    public readonly int2 Size;
    public readonly string Exclusion;
    public readonly bool HasStock;
    public readonly bool HasNetworkFluid;
    public readonly bool IsPartner;

    public BuildingToolRangeTarget(Entity target, BuildingToolRangeRequestKind kind, int2 position, int2 size,
        string exclusion = null, bool hasStock = false, bool isPartner = false, bool hasNetworkFluid = false)
    {
        Target = target;
        Kind = kind;
        Position = position;
        Size = size;
        Exclusion = exclusion;
        HasStock = hasStock;
        HasNetworkFluid = hasNetworkFluid;
        IsPartner = isPartner;
    }
}

public readonly struct BuildingToolCatalogEntry
{
    public readonly BuildingConfigElement Config;
    public BuildingToolCatalogEntry(BuildingConfigElement config)
    {
        Config = config;
    }
}

public readonly struct BuildingToolPreviewItem
{
    public readonly PlacementRequestCandidateElement Candidate;
    public readonly PlacementValidationResult Validation;
    public readonly bool ShowDirection;

    public BuildingToolPreviewItem(PlacementRequestCandidateElement candidate, PlacementValidationResult validation, bool showDirection)
    {
        Candidate = candidate;
        Validation = validation;
        ShowDirection = showDirection;
    }

    internal bool MatchesPlacement(in BuildingToolPreviewItem other) =>
        Candidate.BuildingId == other.Candidate.BuildingId &&
        Candidate.OriginPosition.Equals(other.Candidate.OriginPosition) &&
        Candidate.FootprintSize.Equals(other.Candidate.FootprintSize) &&
        Candidate.Direction == other.Candidate.Direction && Validation.IsValid == other.Validation.IsValid;
}

/// <summary>입력/표시용 읽기와 공개 요청 접수만 담당한다. UI는 점유나 소유권 원본을 쓰지 않는다.</summary>
public static class BuildingToolWorld
{
    // 드론은 유효한 배치만, 전력은 전력 관련 건물의 무효 배치까지 전달한다. 표시 순서와 변경 여부는 여기서 관리한다.
    internal static bool CapturePlacements(IReadOnlyList<BuildingToolPreviewItem> preview,
        List<BuildingToolPreviewItem> placements, System.Predicate<BuildingToolPreviewItem> include)
    {
        int count = 0;
        bool changed = false;
        for (int i = 0; i < preview.Count; i++)
        {
            var item = preview[i];
            if (!include(item)) continue;
            if (count == placements.Count)
            {
                placements.Add(item);
                changed = true;
            }
            else if (!placements[count].MatchesPlacement(item))
            {
                placements[count] = item;
                changed = true;
            }
            count++;
        }
        if (count < placements.Count)
        {
            placements.RemoveRange(count, placements.Count - count);
            changed = true;
        }
        return changed;
    }

    internal static void ReadAdjacentPipeFluids(EntityManager manager,
        List<PlacementRequestCandidateElement> candidates, SortedSet<int> options)
    {
        options.Clear();
        using var query = manager.CreateEntityQuery(typeof(FluidConfig), typeof(FluidNetworkWorldState));
        if (query.IsEmptyIgnoreFilter)
        {
            return;
        }

        var state = manager.GetComponentObject<FluidNetworkWorldState>(query.GetSingletonEntity());
        foreach (var candidate in candidates)
        {
            for (int i = 0; i < (int)DirectionEnum.Count; i++)
            {
                var face = (DirectionEnum)i;
                if (!FluidConnectionGeometry.TryGetAdjacentCell(candidate.OriginPosition, face, out int2 adjacent) ||
                    !state.StorageByFace.TryGetValue((adjacent, FluidConnectionGeometry.OppositeFace(face)), out int index))
                {
                    continue;
                }

                var network = state.Topology.NetworkByBuilding[state.Members[index].Building];
                if (network.Amount > 0)
                {
                    options.Add(network.FluidId);
                }
            }
        }
    }

    public static bool IsAvailable(World world)
    {
        if (world == null)
        {
            return false;
        }
        return world.IsCreated;
    }

    public static List<BuildingToolCatalogEntry> ReadCatalog(EntityManager manager)
    {
        TryReadDefinitions(manager, out var definitions);
        return BuildCatalog(definitions);
    }

    public static bool TryReadChangedCatalog(EntityManager manager, IReadOnlyList<BuildingToolCatalogEntry> current,
        out List<BuildingToolCatalogEntry> updated) => TryReadChangedCatalog(manager, current, out updated, false);

    internal static bool TryReadChangedCatalog(EntityManager manager, IReadOnlyList<BuildingToolCatalogEntry> current,
        out List<BuildingToolCatalogEntry> updated, bool includeLocked)
    {
        TryReadDefinitions(manager, out var definitions);
        if (CatalogMatches(definitions, current, includeLocked))
        {
            updated = null;
            return false;
        }

        updated = BuildCatalog(definitions, includeLocked);
        return true;
    }

    private static bool CatalogMatches(in DynamicBuffer<BuildingConfigElement> definitions,
        IReadOnlyList<BuildingToolCatalogEntry> current, bool includeLocked)
    {
        if (!definitions.IsCreated)
        {
            return current.Count == 0;
        }

        int index = 0;
        foreach (var config in definitions)
        {
            if (!IsCatalogEntry(config, includeLocked))
            {
                continue;
            }
            if (index >= current.Count || !MatchesPublishedEntry(config, current[index].Config))
            {
                return false;
            }
            index++;
        }
        return index == current.Count;
    }

    // 카탈로그 소비자가 사용하는 필드가 바뀌면 목록을 다시 게시한다.
    private static bool MatchesPublishedEntry(in BuildingConfigElement config, in BuildingConfigElement published)
    {
        return config.BuildingId == published.BuildingId && config.DisplayName == published.DisplayName &&
            config.IsUnlocked == published.IsUnlocked && config.RequiredResearch == published.RequiredResearch &&
            BuildingToolbarContent.GetCategory(config) == BuildingToolbarContent.GetCategory(published) &&
            config.Footprint.Equals(published.Footprint) && config.UsesDirection == published.UsesDirection &&
            config.Fluid.Role == published.Fluid.Role && config.Underground.Kind == published.Underground.Kind &&
            config.Underground.MaximumGap == published.Underground.MaximumGap;
    }

    private static List<BuildingToolCatalogEntry> BuildCatalog(in DynamicBuffer<BuildingConfigElement> definitions, bool includeLocked = false)
    {
        var result = new List<BuildingToolCatalogEntry>();
        if (!definitions.IsCreated)
        {
            return result;
        }

        foreach (var config in definitions)
        {
            if (IsCatalogEntry(config, includeLocked))
            {
                result.Add(new BuildingToolCatalogEntry(config));
            }
        }
        return result;
    }

    private static bool IsCatalogEntry(in BuildingConfigElement config, bool includeLocked) =>
        config.BuildingId > 0 && (includeLocked || config.IsUnlocked) && !config.Placement.BootstrapOnly;

    public static bool TryCapture(EntityManager manager, Entity entity, out PlacementRequestCandidateElement candidate)
    {
        if (!TryReadDefinitions(manager, out var definitions))
        {
            candidate = default;
            return false;
        }
        return TryCapture(manager, entity, definitions, out candidate, out _,
            completionRecipes: ReadCompletionRecipes(manager));
    }

    // 완공과 첫 Command 사이의 복사에는 현장의 예정값을 유지한다. 실제 선택값과 사용자 요청은 건드리지 않는다.
    private static Dictionary<Entity, int> ReadCompletionRecipes(EntityManager manager)
    {
        using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<ChangeCrafterRecipeRequest>());
        if (query.IsEmptyIgnoreFilter)
        {
            return null;
        }
        using var requests = query.ToComponentDataArray<ChangeCrafterRecipeRequest>(Allocator.Temp);
        var recipes = new Dictionary<Entity, int>();
        foreach (var request in requests)
        {
            if (request.Source == CrafterRecipeRequestSourceEnum.Construction)
            {
                recipes[request.TargetCrafter] = request.NewRecipeId;
            }
        }
        return recipes;
    }

    private static bool TryReadDefinitions(EntityManager manager, out DynamicBuffer<BuildingConfigElement> definitions)
    {
        using var query = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        if (query.CalculateEntityCount() != 1)
        {
            definitions = default;
            return false;
        }
        definitions = manager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity(), true);
        return true;
    }

    private static bool TryCapture(EntityManager manager, Entity entity, in DynamicBuffer<BuildingConfigElement> definitions,
        out PlacementRequestCandidateElement candidate, out BuildingConfigElement definition, bool forRemoval = false,
        Dictionary<Entity, int> completionRecipes = null)
    {
        candidate = default;
        definition = default;
        if (!manager.Exists(entity))
        {
            return false;
        }
        if (!manager.HasComponent<BuildingFootprint>(entity) ||
            !manager.HasComponent<GridPosition>(entity))
        {
            return false;
        }
        if (manager.HasComponent<Disabled>(entity) && !(forRemoval && manager.HasComponent<UndergroundEndpoint>(entity)))
            return false;
        if (manager.HasComponent<Prefab>(entity) ||
            manager.HasComponent<PendingBuildingDemolition>(entity) || manager.HasComponent<PreparingStationDemolition>(entity))
        {
            return false;
        }
        int buildingId;
        PlannedBuildingSettings settings = default;
        if (manager.HasComponent<ConstructionSite>(entity))
        {
            var site = manager.GetComponentData<ConstructionSite>(entity);
            if ((site.Flags & ConstructionSiteFlags.Cancelled) != 0)
            {
                return false;
            }
            buildingId = site.TargetBuildingId;
            if (manager.HasComponent<PlannedBuildingSettings>(entity))
            {
                settings = manager.GetComponentData<PlannedBuildingSettings>(entity);
            }
        }
        else
        {
            if (!manager.HasComponent<BuildingIdentity>(entity))
                return false;
            buildingId = manager.GetComponentData<BuildingIdentity>(entity).BuildingId;
            if (manager.HasComponent<FluidPipeState>(entity))
            {
                settings.InitialPipeFluidId = manager.GetComponentData<FluidPipeState>(entity).PendingFluidId;
            }
            if (manager.HasComponent<CrafterState>(entity))
            {
                settings.HasRecipe = true;
                settings.RecipeId = manager.GetComponentData<CrafterState>(entity).SelectedRecipeId;
                if (settings.RecipeId == 0 && completionRecipes != null && completionRecipes.TryGetValue(entity, out int recipe))
                {
                    settings.RecipeId = recipe;
                }
            }
            if (manager.HasComponent<EditableStorageFilter>(entity) && manager.HasComponent<StorageFilter>(entity))
            {
                settings.HasStorageFilter = true;
                settings.Filter = manager.GetComponentData<StorageFilter>(entity);
            }
        }

        if (!BuildingConfigLookupUtility.TryGetConfig(definitions, buildingId, out definition) || definition.Placement.BootstrapOnly)
        {
            return false;
        }

        int2 origin = manager.GetComponentData<GridPosition>(entity).Value;
        DirectionEnum direction = DirectionEnum.Up;
        if (definition.UsesDirection)
        {
            if (!manager.HasComponent<Direction>(entity))
            {
                return false;
            }
            direction = manager.GetComponentData<Direction>(entity).dir;
        }
        else if (definition.Underground.Kind == UndergroundTransportKind.Pipe)
        {
            if (!manager.HasComponent<UndergroundEndpoint>(entity))
            {
                return false;
            }
            var end = manager.GetComponentData<UndergroundEndpoint>(entity);
            if (!UndergroundBuildingUtility.TryGetSegment(manager, end, origin, out var segment))
            {
                return false;
            }
            direction = segment.Direction;
        }

        candidate = new PlacementRequestCandidateElement(buildingId,
            manager.GetComponentData<BuildingFootprint>(entity).Size, origin, direction) { Settings = settings };
        return true;
    }

    public static List<Entity> Select(EntityManager manager, int2 first, int2 last)
    {
        return TryReadDefinitions(manager, out var definitions)
            ? Select(manager, first, last, definitions)
            : new List<Entity>();
    }

    private static List<Entity> Select(EntityManager manager, int2 first, int2 last, in DynamicBuffer<BuildingConfigElement> definitions, bool forRemoval = false)
    {
        var result = new List<Entity>();
        using var query = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<GridPosition>(), ComponentType.ReadOnly<BuildingFootprint>() },
            Any = new[] { ComponentType.ReadOnly<BuildingIdentity>(), ComponentType.ReadOnly<ConstructionSite>() },
            Options = forRemoval ? EntityQueryOptions.IncludeDisabledEntities : EntityQueryOptions.Default
        });
        using var entities = query.ToEntityArray(Allocator.Temp);
        foreach (Entity entity in entities)
        {
            if (!TryCapture(manager, entity, definitions, out var candidate, out _, forRemoval))
            {
                continue;
            }
            if (BuildingToolGeometry.Overlaps(candidate.OriginPosition, candidate.FootprintSize, candidate.Direction, first, last))
            {
                result.Add(entity);
            }
        }
        result.Sort((left, right) =>
        {
            int2 a = manager.GetComponentData<GridPosition>(left).Value;
            int2 b = manager.GetComponentData<GridPosition>(right).Value;
            int order = a.y.CompareTo(b.y);
            return order != 0 ? order : a.x.CompareTo(b.x);
        });
        return result;
    }

    public static List<BuildingBlueprintElement> Copy(EntityManager manager, int2 first, int2 last)
    {
        var result = new List<BuildingBlueprintElement>();
        if (!TryReadDefinitions(manager, out var definitions))
        {
            return result;
        }
        int2 pivot = math.min(first, last);
        var selected = Select(manager, first, last, definitions);
        var copied = new List<Entity>();
        var completionRecipes = ReadCompletionRecipes(manager);
        foreach (Entity entity in selected)
        {
            if (!TryCapture(manager, entity, definitions, out var candidate, out var definition,
                completionRecipes: completionRecipes))
            {
                continue;
            }
            if (!BuildingToolGeometry.TryPosition((long)candidate.OriginPosition.x - pivot.x,
                (long)candidate.OriginPosition.y - pivot.y, out int2 offset))
            {
                return new List<BuildingBlueprintElement>();
            }
            if (manager.HasComponent<UndergroundEndpoint>(entity))
            {
                var end = manager.GetComponentData<UndergroundEndpoint>(entity);
                if (!selected.Contains(end.Partner)) continue;
                candidate.IsEntrance = end.IsEntrance;
            }
            copied.Add(entity);
            candidate.OriginPosition = int2.zero;
            result.Add(new BuildingBlueprintElement
            {
                Candidate = candidate,
                Offset = offset,
                RotatesDirection = definition.HasPlacementDirection
            });
        }
        for (int i = 0; i < copied.Count; i++)
        {
            if (!manager.HasComponent<UndergroundEndpoint>(copied[i])) continue;
            var value = result[i];
            value.Candidate.PartnerIndexPlusOne = copied.IndexOf(manager.GetComponentData<UndergroundEndpoint>(copied[i]).Partner) + 1;
            result[i] = value;
        }
        return result;
    }

    public static Entity TargetAt(EntityManager manager, int2 cell)
    {
        var selected = Select(manager, cell, cell);
        return selected.Count > 0 ? selected[0] : Entity.Null;
    }

    public static void RequestTarget(EntityManager manager, Entity target)
    {
        if (TryReadDefinitions(manager, out var definitions) &&
            TryCapture(manager, target, definitions, out _, out _, forRemoval: true))
            SubmitRemoval(manager, target);
    }

    private static void SubmitRemoval(EntityManager manager, Entity target,
        System.Action<Entity, BuildingToolRangeRequestKind> onSubmitted = null)
    {
        if (manager.HasComponent<ConstructionSite>(target))
        {
            Entity request = manager.CreateEntity(typeof(CancelConstructionRequest));
            manager.SetComponentData(request, new CancelConstructionRequest(target));
            onSubmitted?.Invoke(request, BuildingToolRangeRequestKind.CancelSite);
        }
        else
        {
            Entity request = DroneTaskRequestUtility.SubmitBuildingDemolition(manager, target);
            TrackDroneRequest(manager, request, BuildingToolRangeRequestKind.Demolition, onSubmitted);
        }
    }

    public static void RequestBuildingRemoval(EntityManager manager, int2 first, int2 last) =>
        RequestBuildingRemoval(manager, first, last, null);

    internal static void RequestBuildingRemoval(EntityManager manager, int2 first, int2 last,
        System.Action<Entity, BuildingToolRangeRequestKind> onSubmitted)
    {
        if (!TryReadDefinitions(manager, out var definitions)) return;
        var selected = Select(manager, first, last, definitions, forRemoval: true);
        var submitted = new HashSet<Entity>();
        foreach (Entity entity in selected)
        {
            Entity target = entity;
            if (manager.HasComponent<UndergroundEndpoint>(entity))
            {
                var end = manager.GetComponentData<UndergroundEndpoint>(entity);
                if (!end.IsEntrance) target = end.Partner;
            }
            if (submitted.Add(target)) SubmitRemoval(manager, target, onSubmitted);
        }
    }

    public static void RequestRange(EntityManager manager, int2 first, int2 last) =>
        RequestRange(manager, first, last, null);

    internal static void RequestRange(EntityManager manager, int2 first, int2 last,
        System.Action<Entity, BuildingToolRangeRequestKind> onSubmitted)
    {
        RequestBuildingRemoval(manager, first, last, onSubmitted);
        foreach (Entity request in DroneTaskRequestUtility.SubmitRecoveryRange(manager, first, last))
        {
            TrackDroneRequest(manager, request, BuildingToolRangeRequestKind.Recovery, onSubmitted);
        }
    }

    private static void TrackDroneRequest(EntityManager manager, Entity request, BuildingToolRangeRequestKind kind,
        System.Action<Entity, BuildingToolRangeRequestKind> onSubmitted)
    {
        if (onSubmitted == null)
        {
            manager.AddComponent<WorldUiRequestOwner>(request);
            return;
        }

        onSubmitted(request, kind);
    }

    internal static void ReadRangeTargets(EntityManager manager, int2 first, int2 last, List<BuildingToolRangeTarget> targets)
    {
        targets.Clear();
        if (!TryReadDefinitions(manager, out var definitions))
        {
            return;
        }

        using var buildings = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<GridPosition>(), ComponentType.ReadOnly<BuildingFootprint>() },
            Any = new[] { ComponentType.ReadOnly<BuildingIdentity>(), ComponentType.ReadOnly<ConstructionSite>() },
            None = new[] { ComponentType.ReadOnly<Prefab>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        using var entities = buildings.ToEntityArray(Allocator.Temp);
        using var fluidQuery = manager.CreateEntityQuery(typeof(FluidConfig), typeof(FluidNetworkWorldState));
        var fluidState = fluidQuery.TryGetSingletonEntity<FluidConfig>(out var fluidConfig)
            ? manager.GetComponentObject<FluidNetworkWorldState>(fluidConfig) : null;
        var seen = new HashSet<Entity>();
        foreach (Entity entity in entities)
        {
            if (manager.HasComponent<Disabled>(entity) && !manager.HasComponent<UndergroundEndpoint>(entity))
            {
                continue;
            }
            int2 position = manager.GetComponentData<GridPosition>(entity).Value;
            var direction = BuildingFootprintUtility.GetFootprintDirection(manager, entity);
            var footprint = manager.GetComponentData<BuildingFootprint>(entity);
            bool captured = TryCapture(manager, entity, definitions, out var candidate, out _, forRemoval: true);
            if (captured)
            {
                direction = candidate.Direction;
            }
            if (!BuildingToolGeometry.Overlaps(position, footprint.Size, direction, first, last))
            {
                continue;
            }

            Entity target = entity;
            if (manager.HasComponent<UndergroundEndpoint>(entity))
            {
                var end = manager.GetComponentData<UndergroundEndpoint>(entity);
                target = end.IsEntrance ? entity : end.Partner;
            }
            Entity key = target == Entity.Null ? entity : target;
            if (!seen.Add(key))
            {
                continue;
            }
            string exclusion = DescribeRemovalExclusion(manager, target, captured);
            if (exclusion != null)
            {
                const BuildingToolRangeRequestKind excludedKind = BuildingToolRangeRequestKind.Excluded;
                if (manager.HasComponent<GridPosition>(target) && manager.HasComponent<BuildingFootprint>(target) &&
                    manager.HasComponent<UndergroundEndpoint>(target))
                {
                    var end = manager.GetComponentData<UndergroundEndpoint>(target);
                    AddBuildingRangeTarget(manager, targets, target, excludedKind, null, isPartner: false, exclusion: exclusion);
                    if (end.Partner != target)
                        AddBuildingRangeTarget(manager, targets, end.Partner, excludedKind, null, isPartner: true, exclusion: exclusion);
                }
                else
                {
                    targets.Add(new BuildingToolRangeTarget(entity, excludedKind, position, footprint.GetEffectiveSize(direction), exclusion));
                }
                continue;
            }

            bool isSite = manager.HasComponent<ConstructionSite>(target);
            var kind = isSite ? BuildingToolRangeRequestKind.CancelSite : BuildingToolRangeRequestKind.Demolition;
            AddBuildingRangeTarget(manager, targets, target, kind, fluidState, isPartner: false);
            if (manager.HasComponent<UndergroundEndpoint>(target))
            {
                var end = manager.GetComponentData<UndergroundEndpoint>(target);
                AddBuildingRangeTarget(manager, targets, end.Partner, kind, fluidState, isPartner: true);
            }
        }

        using var itemQuery = manager.CreateEntityQuery(typeof(ItemIdentity), typeof(GridPosition));
        using var items = itemQuery.ToEntityArray(Allocator.Temp);
        using var belts = DroneWorldItemRecoveryUtility.ReadBeltPositions(manager);
        var beltTargets = new Dictionary<int2, int>();
        for (int i = 0; i < targets.Count; i++)
        {
            if (targets[i].Kind == BuildingToolRangeRequestKind.Demolition && manager.HasComponent<BeltComponent>(targets[i].Target))
                beltTargets[targets[i].Position] = i;
        }
        int2 min = math.min(first, last);
        int2 max = math.max(first, last);
        foreach (Entity item in items)
        {
            int2 position = manager.GetComponentData<GridPosition>(item).Value;
            bool inRange = math.all(position >= min) && math.all(position <= max);
            bool onTargetBelt = beltTargets.TryGetValue(position, out int beltIndex);
            if ((!inRange && !onTargetBelt) ||
                !DroneSchedulingUtility.IsWorldItem(manager, item, manager.GetComponentData<ItemIdentity>(item).Type))
            {
                continue;
            }
            if (onTargetBelt && DroneDemolitionUtility.IsStoppedBeltItem(manager, targets[beltIndex].Target, item))
            {
                var belt = targets[beltIndex];
                targets[beltIndex] = new BuildingToolRangeTarget(belt.Target, belt.Kind, belt.Position, belt.Size,
                    hasStock: true, isPartner: belt.IsPartner, hasNetworkFluid: belt.HasNetworkFluid);
            }
            if (!inRange) continue;
            bool onBelt = DroneWorldItemRecoveryUtility.ContainsBelt(belts, position);
            targets.Add(new BuildingToolRangeTarget(item,
                onBelt ? BuildingToolRangeRequestKind.Excluded : BuildingToolRangeRequestKind.Recovery, position,
                new int2(1), onBelt ? "벨트 칸의 아이템" : null));
        }
        targets.Sort((a, b) =>
        {
            bool aItem = a.Kind == BuildingToolRangeRequestKind.Recovery;
            bool bItem = b.Kind == BuildingToolRangeRequestKind.Recovery;
            int order = aItem.CompareTo(bItem);
            if (order != 0) return order;
            if (!aItem)
            {
                order = a.Position.y.CompareTo(b.Position.y);
                if (order != 0) return order;
                order = a.Position.x.CompareTo(b.Position.x);
                if (order != 0) return order;
            }
            int index = a.Target.Index.CompareTo(b.Target.Index);
            return index != 0 ? index : a.Target.Version.CompareTo(b.Target.Version);
        });
    }

    private static string DescribeRemovalExclusion(EntityManager manager, Entity target, bool captured)
    {
        if (!manager.Exists(target)) return "연결된 끝점 없음";
        if (manager.HasComponent<IndestructibleBuilding>(target)) return "보호된 시설";
        if (manager.HasComponent<PendingBuildingDemolition>(target) || manager.HasComponent<PreparingStationDemolition>(target))
            return "철거 요청이 진행 중";
        if (manager.HasComponent<ConstructionSite>(target) &&
            (manager.GetComponentData<ConstructionSite>(target).Flags & ConstructionSiteFlags.Cancelled) != 0)
            return "취소된 현장";
        return captured ? null : "요청할 수 없는 대상";
    }

    private static void AddBuildingRangeTarget(EntityManager manager, List<BuildingToolRangeTarget> targets, Entity entity,
        BuildingToolRangeRequestKind kind, FluidNetworkWorldState fluidState, bool isPartner, string exclusion = null)
    {
        if (!manager.HasComponent<GridPosition>(entity) || !manager.HasComponent<BuildingFootprint>(entity))
        {
            return;
        }
        int2 position = manager.GetComponentData<GridPosition>(entity).Value;
        var direction = BuildingFootprintUtility.GetFootprintDirection(manager, entity);
        var footprint = manager.GetComponentData<BuildingFootprint>(entity);
        bool hasNetworkFluid = fluidState != null && fluidState.Topology.NetworkByBuilding.TryGetValue(entity, out var network) &&
            network.Amount > 0;
        targets.Add(new BuildingToolRangeTarget(entity, kind, position, footprint.GetEffectiveSize(direction),
            exclusion, hasStock: exclusion == null && HasRangeTargetStock(manager, entity), isPartner: isPartner,
            hasNetworkFluid: hasNetworkFluid));
    }

    private static bool HasRangeTargetStock(EntityManager manager, Entity target)
    {
        if (manager.HasBuffer<StorageSlotElement>(target))
            foreach (var slot in manager.GetBuffer<StorageSlotElement>(target, true))
                if (slot.Quantity > 0) return true;
        if (manager.HasBuffer<ProductSlotElement>(target))
            foreach (var slot in manager.GetBuffer<ProductSlotElement>(target, true))
                if (slot.Quantity > 0) return true;
        if (manager.HasBuffer<ConstructionMaterialRequirementElement>(target))
            foreach (var slot in manager.GetBuffer<ConstructionMaterialRequirementElement>(target, true))
                if (slot.DeliveredQuantity > 0) return true;
        if (manager.HasBuffer<DockedDroneElement>(target) && manager.GetBuffer<DockedDroneElement>(target, true).Length > 0)
            return true;
        if (manager.HasBuffer<UndergroundBeltCargo>(target) && manager.GetBuffer<UndergroundBeltCargo>(target, true).Length > 0)
            return true;
        if (manager.HasBuffer<FluidInventoryElement>(target))
            foreach (var slot in manager.GetBuffer<FluidInventoryElement>(target, true))
                if (slot.Amount > 0) return true;
        return false;
    }

    internal static bool SubmitRangeTargets(EntityManager manager, List<BuildingToolRangeTarget> targets,
        System.Action<Entity, BuildingToolRangeRequestKind> onSubmitted)
    {
        ulong droneRequests = 0;
        foreach (var target in targets)
        {
            if (!target.IsPartner && target.Kind is BuildingToolRangeRequestKind.Demolition or BuildingToolRangeRequestKind.Recovery)
                droneRequests++;
        }
        if (droneRequests > DroneTaskRequestUtility.ReadAvailableRequestSequenceCount(manager))
        {
            return false;
        }
        foreach (var target in targets)
        {
            if (target.IsPartner || target.Kind == BuildingToolRangeRequestKind.Excluded) continue;
            if (target.Kind == BuildingToolRangeRequestKind.Recovery)
            {
                var type = manager.GetComponentData<ItemIdentity>(target.Target).Type;
                Entity request = DroneTaskRequestUtility.SubmitCreate(manager, DroneLogisticsTaskKindEnum.WorldItemRecovery,
                    target.Target, type);
                TrackDroneRequest(manager, request, target.Kind, onSubmitted);
            }
            else
            {
                SubmitRemoval(manager, target.Target, onSubmitted);
            }
        }
        return true;
    }

    public static bool Preview(EntityManager manager, IReadOnlyList<PlacementRequestCandidateElement> candidates,
        List<BuildingToolPreviewItem> preview) => ReadPreview(manager, candidates, preview, firstEndOnly: false);

    internal static void PreviewUndergroundEntrance(EntityManager manager, IReadOnlyList<PlacementRequestCandidateElement> candidates,
        List<BuildingToolPreviewItem> preview) => ReadPreview(manager, candidates, preview, firstEndOnly: true);

    private static bool ReadPreview(EntityManager manager, IReadOnlyList<PlacementRequestCandidateElement> candidates,
        List<BuildingToolPreviewItem> preview, bool firstEndOnly)
    {
        preview.Clear();
        using var buildings = manager.CreateEntityQuery(typeof(BuildingSpatialIndex), typeof(BuildingSpatialIndexFence));
        using var resources = manager.CreateEntityQuery(typeof(ResourceSpatialIndex), typeof(ResourceSpatialIndexFence));
        using var items = manager.CreateEntityQuery(typeof(ItemSpatialIndex), typeof(ItemSpatialIndexFence));
        using var configs = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        if (buildings.CalculateEntityCount() != 1 || resources.CalculateEntityCount() != 1 ||
            items.CalculateEntityCount() != 1 || configs.CalculateEntityCount() != 1)
        {
            return false;
        }
        buildings.GetSingleton<BuildingSpatialIndexFence>().State.GetReaderDependency().Complete();
        resources.GetSingleton<ResourceSpatialIndexFence>().State.GetReaderDependency().Complete();
        items.GetSingleton<ItemSpatialIndexFence>().State.GetReaderDependency().Complete();
        var definitions = manager.GetBuffer<BuildingConfigElement>(configs.GetSingletonEntity(), true).AsNativeArray();
        if (firstEndOnly)
        {
            // 첫 클릭은 지상 셀 자격만 표시한다. 쌍의 최종 승인에는 기존 묶음 검사를 사용한다.
            PlacementCandidate first = candidates[0];
            if (!BuildingConfigLookupUtility.TryGetConfig(definitions, first.BuildingId, out var config)) return false;
            using var sources = manager.CreateEntityQuery(ComponentType.ReadOnly<FluidSourceElement>());
            sources.TryGetSingletonBuffer<FluidSourceElement>(out var fluidSources, true);
            using var inactiveQuery = manager.CreateEntityQuery(ComponentType.ReadOnly<InactiveBuildingFootprint>());
            inactiveQuery.TryGetSingletonBuffer<InactiveBuildingFootprint>(out var inactive, true);
            var cell = BuildingPlacementValidationUtility.ValidateSinglePlacement(manager, first,
                buildings.GetSingleton<BuildingSpatialIndex>().Map.AsReadOnly(),
                resources.GetSingleton<ResourceSpatialIndex>().Map.AsReadOnly(), items.GetSingleton<ItemSpatialIndex>().Map.AsReadOnly(),
                config, default, default, fluidSources, inactive: inactive);
            preview.Add(new BuildingToolPreviewItem(candidates[0], cell, showDirection: false));
            return cell.IsValid;
        }
        var native = new NativeArray<PlacementCandidate>(candidates.Count, Allocator.Temp);
        var validation = new NativeArray<PlacementValidationResult>(candidates.Count, Allocator.Temp);
        var settings = new NativeArray<PlacementValidationCode>(candidates.Count, Allocator.Temp);
        try
        {
            var settingsRead = new BuildingSettingsUtility.SettingsReadContext(manager);
            for (int i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                native[i] = candidate;
                if (candidate.Settings.HasValues &&
                    BuildingConfigLookupUtility.TryGetConfig(definitions, candidate.BuildingId, out var config) &&
                    !BuildingSettingsUtility.IsAllowed(config, candidate.Settings, ref settingsRead))
                {
                    settings[i] = PlacementValidationCode.InvalidBuildingSettings;
                }
            }
            BuildingPlacementValidationUtility.ValidateBatchPlacement(manager, native, PlacementFlags.StrictAllOrNothing,
                buildings.GetSingleton<BuildingSpatialIndex>().Map.AsReadOnly(),
                resources.GetSingleton<ResourceSpatialIndex>().Map.AsReadOnly(),
                items.GetSingleton<ItemSpatialIndex>().Map.AsReadOnly(), validation,
                definitions, settingsRejections: settings);
            bool allowed = true;
            for (int i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                bool showDirection = BuildingConfigLookupUtility.TryGetConfig(definitions, candidate.BuildingId, out var config) &&
                    config.HasPlacementDirection;
                preview.Add(new BuildingToolPreviewItem(candidate, validation[i], showDirection));
                allowed &= validation[i].IsValid;
            }
            return allowed;
        }
        finally
        {
            native.Dispose();
            validation.Dispose();
            settings.Dispose();
        }
    }
}
