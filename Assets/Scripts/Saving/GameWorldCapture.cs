using System;
using System.Collections.Generic;
using System.Globalization;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>완료 틱의 원본을 파일용 값으로 복사한다.</summary>
internal static class GameWorldCapture
{
    public static GameWorldSnapshot Capture(EntityManager manager)
    {
        manager.CompleteAllTrackedJobs();
        ValidateSupportedState(manager);

        using var itemRegistry = manager.CreateEntityQuery(typeof(ItemRegistry), typeof(ItemConfigElement));
        var items = manager.GetBuffer<ItemConfigElement>(itemRegistry.GetSingletonEntity(), true);
        using var configQuery = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        var configs = manager.GetBuffer<BuildingConfigElement>(configQuery.GetSingletonEntity(), true);
        var snapshot = new GameWorldSnapshot
        {
            Packs = manager.World.GetExistingSystemManaged<ContentCatalogInitializationSystem>()?.Packs
        };
        CaptureWorld(manager, snapshot, items);
        snapshot.Research = CaptureResearch(manager);

        using var occupiedQuery = new EntityQueryBuilder(Allocator.Temp);
        using var buildings = occupiedQuery.WithAny<BuildingIdentity, ConstructionSite>()
            .WithOptions(EntityQueryOptions.IncludeDisabledEntities).Build(manager);
        using var buildingEntities = buildings.ToEntityArray(Allocator.Temp);
        var savedIds = new Dictionary<Entity, string>(buildingEntities.Length);
        int buildingOrdinal = 0;
        int siteOrdinal = 0;
        foreach (Entity entity in buildingEntities)
        {
            if (manager.HasComponent<ConstructionSite>(entity))
            {
                savedIds.Add(entity, SaveId("site-", siteOrdinal++));
                continue;
            }
            savedIds.Add(entity, SaveId("building-", buildingOrdinal++));
        }

        using var bootstrap = manager.CreateEntityQuery(typeof(GameBootstrapState));
        if (!bootstrap.TryGetSingleton(out GameBootstrapState start) ||
            !savedIds.TryGetValue(start.MainFacility, out snapshot.World.MainFacilityId))
        {
            throw new InvalidOperationException("주 시설 초기화가 끝난 뒤 저장할 수 있습니다.");
        }

        var occupied = new HashSet<int2>();
        foreach (Entity entity in buildingEntities)
        {
            if (manager.HasComponent<ConstructionSite>(entity))
            {
                snapshot.ConstructionSites.Add(GameConstructionSave.Capture(manager, entity, savedIds[entity], items, configs, occupied));
            }
            else
            {
                snapshot.Buildings.Add(CaptureBuilding(manager, entity, savedIds, items, configs, occupied));
            }
        }

        CaptureCompletionRecipes(manager, snapshot, savedIds, configs);
        using var worldItems = RuntimeQuery<ItemIdentity>(manager);
        using var worldItemEntities = worldItems.ToEntityArray(Allocator.Temp);
        foreach (Entity entity in worldItemEntities)
        {
            if (manager.HasComponent<Disabled>(entity) || manager.IsComponentEnabled<DestroyItemRequest>(entity))
            {
                throw new InvalidOperationException("비활성 또는 삭제 대기 중인 아이템이 있어 저장할 수 없습니다.");
            }
            var movement = manager.GetComponentData<BeltMovementState>(entity);
            int2 cell = manager.GetComponentData<GridPosition>(entity).Value;
            bool isOnBelt = manager.IsComponentEnabled<BeltMovementState>(entity);
            string id = SaveId("item-", snapshot.WorldItems.Count);
            savedIds.Add(entity, id);
            snapshot.WorldItems.Add(new SavedWorldItem
            {
                Id = id,
                Cell = GameWorldSnapshot.WriteCell(cell),
                ItemId = ReadItemId(items, manager.GetComponentData<ItemIdentity>(entity).Type),
                BeltProgress = isOnBelt ? movement.Progress : null,
                Direction = isOnBelt
                    ? movement.EntryDirection == DirectionEnum.Count ? null : movement.EntryDirection
                    : manager.HasComponent<Direction>(entity) ? manager.GetComponentData<Direction>(entity).dir : null
            });
        }
        snapshot.DroneLogistics = GameDroneSave.Capture(manager, savedIds);
        snapshot.Fluids = GameFluidSave.Capture(manager, savedIds);
        snapshot.Underground = GameUndergroundSave.Capture(manager, savedIds, items);
        var beltCells = SavedBeltPathCells.FromSnapshot(manager, snapshot);
        GameWorldSnapshot.ValidateBeltSpacing(beltCells, snapshot.WorldItems);
        if (snapshot.Packs?.HasGoals == true)
        {
            snapshot.Goals = GameModGoalSave.Capture(manager);
        }
        return snapshot;
    }

    private static void CaptureWorld(EntityManager manager, GameWorldSnapshot snapshot, DynamicBuffer<ItemConfigElement> items)
    {
        var world = snapshot.World;
        using var generation = manager.CreateEntityQuery(typeof(ResourceGenerationSettings));
        Entity config = generation.GetSingletonEntity();
        world.Seed = manager.GetComponentData<ResourceGenerationSettings>(config).WorldSeed;
        snapshot.GeneratorVersion = manager.GetComponentData<FloorGenerationSettings>(config).GeneratorVersion;
        using var placementSequence = manager.CreateEntityQuery(typeof(BuildingPlacementReceiptSequence));
        var sequence = placementSequence.GetSingleton<BuildingPlacementReceiptSequence>();
        world.PlacementTick = sequence.CurrentTick;
        world.NextPlacementReceipt = sequence.NextValue;
        using var taskSequence = manager.CreateEntityQuery(typeof(DroneTaskSequence));
        world.NextDroneTaskSequence = taskSequence.GetSingleton<DroneTaskSequence>().NextValue;

        using var chunks = manager.CreateEntityQuery(typeof(GeneratedChunkTracker));
        Entity trackerEntity = chunks.GetSingletonEntity();
        var tracker = manager.GetComponentData<GeneratedChunkTracker>(trackerEntity);
        var generated = new HashSet<int2>();
        foreach (int2 coordinate in tracker.Map)
        {
            generated.Add(coordinate);
        }
        // 자원과 같은 EndCommand에서 공개된 완료 알림은 Tracker Map에 반영되기 전에도 완료다.
        foreach (var completed in manager.GetBuffer<GeneratedChunkCompletedElement>(trackerEntity, true))
        {
            generated.Add(completed.ChunkCoord);
        }
        foreach (int2 coordinate in generated)
        {
            world.GeneratedChunks.Add(GameWorldSnapshot.WriteCell(coordinate));
        }

        var pending = new HashSet<int2>();
        foreach (int2 coordinate in tracker.Pending)
        {
            if (!generated.Contains(coordinate))
            {
                pending.Add(coordinate);
            }
        }
        using var queue = manager.CreateEntityQuery(typeof(ChunkLoadRequestQueue));
        if (queue.TryGetSingletonEntity<ChunkLoadRequestQueue>(out Entity queueEntity))
        {
            foreach (var request in manager.GetBuffer<ChunkLoadRequestElement>(queueEntity, true))
            {
                if (!generated.Contains(request.ChunkCoord))
                {
                    pending.Add(request.ChunkCoord);
                }
            }
        }
        foreach (int2 coordinate in pending)
        {
            world.PendingChunks.Add(GameWorldSnapshot.WriteCell(coordinate));
        }

        using var resources = RuntimeQuery<ResourceNode>(manager);
        using var resourceEntities = resources.ToEntityArray(Allocator.Temp);
        foreach (Entity entity in resourceEntities)
        {
            var resource = manager.GetComponentData<ResourceNode>(entity);
            if (resource.IsFluidSource)
            {
                // 유체원은 기존 Fluids 섹션의 수원 좌표와 유체 ID로 저장한다.
                continue;
            }
            if (manager.HasComponent<Disabled>(entity))
            {
                throw new InvalidOperationException("비활성 자원 노드가 있어 저장할 수 없습니다.");
            }
            world.ResourceNodes.Add(new SavedResourceNode
            {
                Cell = GameWorldSnapshot.WriteCell(manager.GetComponentData<GridPosition>(entity).Value),
                ItemId = ReadItemId(items, resource.ResourceType),
                RemainingAmount = resource.Amount
            });
        }
    }

    private static SavedBuilding CaptureBuilding(EntityManager manager, Entity entity,
        Dictionary<Entity, string> savedIds, DynamicBuffer<ItemConfigElement> items, DynamicBuffer<BuildingConfigElement> configs,
        HashSet<int2> occupied)
    {
        var stamp = manager.GetComponentData<PlacementStamp>(entity);
        int buildingId = manager.GetComponentData<BuildingIdentity>(entity).BuildingId;
        int2 origin = manager.GetComponentData<GridPosition>(entity).Value;
        var building = new SavedBuilding
        {
            Id = savedIds[entity],
            BuildingTypeId = buildingId,
            Origin = GameWorldSnapshot.WriteCell(origin),
            Direction = CapturePlacement(manager, entity, buildingId, origin, configs, occupied),
            Stamp = new SavedPlacementStamp { Tick = stamp.Tick, Receipt = stamp.ReceiptSequence, Order = stamp.Order },
            Disabled = manager.HasComponent<Disabled>(entity),
            Production = CaptureProduction(manager, entity, items)
        };
        if (manager.HasComponent<Storage>(entity))
        {
            building.Storage = CaptureStorage(manager, entity, items);
        }
        if (manager.HasComponent<SplitterRoutingState>(entity))
        {
            var state = manager.GetComponentData<SplitterRoutingState>(entity);
            savedIds.TryGetValue(state.InputBelt, out string beltId);
            building.Routing = new SavedRouting { BeltId = beltId, ForwardDirection = state.ForwardDirection, Cursor = state.OutputCursor };
        }
        if (manager.HasComponent<MergerRoutingState>(entity))
        {
            var state = manager.GetComponentData<MergerRoutingState>(entity);
            savedIds.TryGetValue(state.OutputBelt, out string beltId);
            building.Routing = new SavedRouting { BeltId = beltId, ForwardDirection = state.ForwardDirection, Cursor = state.InputCursor };
        }
        return building;
    }

    private static SavedStorage CaptureStorage(EntityManager manager, Entity entity, DynamicBuffer<ItemConfigElement> items)
    {
        var storage = new SavedStorage();
        CaptureFilter(manager.GetComponentData<StorageFilter>(entity), storage, items);
        var slots = manager.GetBuffer<StorageSlotElement>(entity, true);
        for (int index = 0; index < slots.Length; index++)
        {
            var slot = slots[index];
            if (slot.Quantity == 0)
            {
                continue;
            }
            storage.Slots.Add(new SavedStorageSlot
            {
                Slot = index,
                ItemId = ReadItemId(items, slot.ItemType),
                Quantity = slot.Quantity
            });
        }
        return storage;
    }

    internal static void CaptureFilter(StorageFilter filter, SavedStorageFilter saved, DynamicBuffer<ItemConfigElement> items)
    {
        saved.FilterMode = filter.Mode;
        for (int index = 0; index < ItemMask.Capacity; index++)
        {
            if (filter.Mask.IsSet((int)index))
            {
                saved.FilterItemIds.Add(ReadItemId(items, (ItemIndex)index));
            }
        }
    }

    private static SavedProduction CaptureProduction(EntityManager manager, Entity entity, DynamicBuffer<ItemConfigElement> items)
    {
        var production = new SavedProduction();
        if (manager.HasComponent<MinerState>(entity))
        {
            var miner = manager.GetComponentData<MinerState>(entity);
            production.MiningProgress = ToStoredWork(miner.Progress, miner.WorkRemainder);
        }
        if (manager.HasComponent<CrafterState>(entity))
        {
            var state = manager.GetComponentData<CrafterState>(entity);
            production.Crafting = new SavedCrafting
            {
                RecipeId = state.SelectedRecipeId, Progress = ToStoredWork(state.Progress, state.WorkRemainder),
                NextOutputSlot = manager.HasComponent<ProductOutputCursor>(entity)
                    ? manager.GetComponentData<ProductOutputCursor>(entity).NextSlot : 0,
                IsActive = state.IsCraftingActive, Status = state.Status
            };
        }
        if (manager.HasComponent<FuelEnergyState>(entity))
        {
            var fuel = manager.GetComponentData<FuelEnergyState>(entity);
            production.RemainingFuelEnergy = ToStoredFloat(fuel.RemainingEnergy, fuel.EnergyRemainder);
            production.ActiveFuelCapacity = fuel.ActiveFuelCapacity;
        }
        if (manager.HasComponent<ResearchCycleState>(entity))
        {
            var cycle = manager.GetComponentData<ResearchCycleState>(entity);
            var savedCycle = new SavedResearchCycle
            {
                ResearchId = cycle.ResearchId, ElapsedTime = ToStoredWork(cycle.ElapsedTime, cycle.WorkRemainder),
                InputConfigured = manager.IsComponentEnabled<ResearchInputConfigured>(entity)
            };
            foreach (var recovery in manager.GetBuffer<ResearchRecoveryElement>(entity, true))
            {
                savedCycle.Recovery.Add(new SavedStorageSlot
                {
                    Slot = recovery.SlotIndex, ItemId = ReadItemId(items, recovery.ItemType), Quantity = recovery.Quantity
                });
            }
            production.ResearchCycle = savedCycle;
        }
        if (manager.HasBuffer<ProductSlotElement>(entity))
        {
            production.Products = new List<SavedStorageSlot>();
            foreach (var product in manager.GetBuffer<ProductSlotElement>(entity, true))
            {
                production.Products.Add(new SavedStorageSlot
                {
                    Slot = product.SlotIndex, ItemId = ReadItemId(items, product.ItemType), Quantity = product.Quantity
                });
            }
        }
        return production.MiningProgress.HasValue || production.Crafting != null || production.RemainingFuelEnergy.HasValue ||
            production.ResearchCycle != null || production.Products != null ? production : null;
    }

    private static SavedResearch CaptureResearch(EntityManager manager)
    {
        using var research = manager.CreateEntityQuery(typeof(ResearchState), typeof(ResearchProgressElement));
        Entity registry = research.GetSingletonEntity();
        var saved = new SavedResearch { ActiveResearchId = manager.GetComponentData<ResearchState>(registry).ActiveResearchId };
        foreach (var entry in manager.GetBuffer<ResearchProgressElement>(registry, true))
        {
            saved.Progress.Add(new SavedResearchProgress
            {
                ResearchId = entry.ResearchId, Progress = entry.Progress, IsCompleted = entry.IsCompleted
            });
        }
        return saved;
    }

    internal static DirectionEnum CapturePlacement(EntityManager manager, Entity entity, int buildingId,
        int2 origin, DynamicBuffer<BuildingConfigElement> configs, HashSet<int2> occupied)
    {
        if (!BuildingConfigLookupUtility.TryGetConfig(configs, buildingId, out var config))
        {
            throw new InvalidOperationException("저장할 건물의 정의가 없습니다.");
        }
        var direction = DirectionEnum.Up;
        if (config.UsesDirection)
        {
            if (!manager.HasComponent<Direction>(entity))
            {
                throw new InvalidOperationException("저장할 방향 설비에 방향이 없습니다.");
            }
            direction = manager.GetComponentData<Direction>(entity).dir;
        }
        else if (config.Underground.Kind == UndergroundTransportKind.Pipe)
        {
            direction = GameUndergroundSave.CapturePipeDirection(manager, entity, origin);
        }
        GameWorldSnapshot.AddFootprint(occupied, origin, config, direction);
        return direction;
    }

    // 표시 진행도와 보정한 실제 작업량 중 작은 값을 써서 미완료 작업이 저장으로 완료되지 않게 한다.
    internal static float ToStoredWork(double progress, double remainder) =>
        ToStoredFloat(progress, Math.Min(remainder, 0d));

    // 진행도와 연료의 단정밀도 필드는 캡처 시 한 번만 내림한다. 완료 직전의 연구가 완료 시간으로 저장되지 않는다.
    internal static float ToStoredFloat(double amount, double remainder)
    {
        double value = PowerFrameUtility.AvailableAmount(amount, remainder);
        if (!double.IsFinite(value) || value < 0d || value > float.MaxValue)
        {
            throw new InvalidOperationException("저장할 진행도 또는 연료 잔량이 유효하지 않습니다.");
        }
        return PowerFrameUtility.RoundEnergyDown(value, float.MaxValue);
    }

    private static void CaptureCompletionRecipes(EntityManager manager, GameWorldSnapshot snapshot,
        Dictionary<Entity, string> savedIds, DynamicBuffer<BuildingConfigElement> configs)
    {
        using var query = manager.CreateEntityQuery(typeof(ChangeCrafterRecipeRequest));
        if (query.IsEmptyIgnoreFilter)
        {
            return;
        }
        using var requests = query.ToComponentDataArray<ChangeCrafterRecipeRequest>(Allocator.Temp);
        var targets = new HashSet<Entity>();
        var read = new BuildingSettingsUtility.SettingsReadContext(manager);
        foreach (var request in requests)
        {
            if (request.Source != CrafterRecipeRequestSourceEnum.Construction)
            {
                throw new InvalidOperationException("설정 변경이 적용된 뒤 저장할 수 있습니다.");
            }
            Entity target = request.TargetCrafter;
            if (!savedIds.TryGetValue(target, out string id) || !targets.Add(target) ||
                !GameConstructionSave.IsCompletionRecipe(manager, target, request.NewRecipeId, configs, ref read))
            {
                throw new InvalidOperationException("완공 레시피 요청과 제작기 상태가 일치하지 않습니다.");
            }
            snapshot.CompletionRecipes.Add(new SavedCompletionRecipe { BuildingId = id, RecipeId = request.NewRecipeId });
        }
    }

    private static void ValidateSupportedState(EntityManager manager)
    {
        if (SimulationFailureUtility.HasFatalError(manager))
        {
            throw new InvalidOperationException("게임 틱이 중단되어 저장할 수 없습니다.");
        }
        RejectNonemptyBuffer<ProductResult>(manager);
        RejectNonemptyBuffer<ResearchContributionElement>(manager);

        using var pendingSettings = manager.CreateEntityQuery(new EntityQueryDesc
        {
            Any = new ComponentType[] { typeof(ChangeStorageFilterRequest), typeof(ResearchSelectionRequest) }
        });
        if (!pendingSettings.IsEmptyIgnoreFilter)
        {
            throw new InvalidOperationException("설정 변경이 적용된 뒤 저장할 수 있습니다.");
        }
    }

    private static void RejectNonemptyBuffer<T>(EntityManager manager) where T : unmanaged, IBufferElementData
    {
        using var query = RuntimeQuery<T>(manager);
        using var entities = query.ToEntityArray(Allocator.Temp);
        foreach (Entity entity in entities)
        {
            if (manager.GetBuffer<T>(entity, true).Length != 0)
            {
                throw new InvalidOperationException("정산 또는 생산 상태가 남아 있어 현재 저장 범위에서 저장할 수 없습니다.");
            }
        }
    }

    private static EntityQuery RuntimeQuery<T>(EntityManager manager) where T : unmanaged
    {
        using var builder = new EntityQueryBuilder(Allocator.Temp);
        return builder.WithAll<T>().WithOptions(EntityQueryOptions.IncludeDisabledEntities).Build(manager);
    }

    internal static int ReadItemId(DynamicBuffer<ItemConfigElement> items, ItemIndex itemType)
    {
        if (ItemRegistry.GetMaxStack(items, itemType) <= 0)
        {
            throw new InvalidOperationException("등록되지 않은 품목을 저장할 수 없습니다.");
        }
        return items[(int)itemType].ItemId;
    }

    private static string SaveId(string prefix, int ordinal) => prefix + (ordinal + 1).ToString(CultureInfo.InvariantCulture);
}
