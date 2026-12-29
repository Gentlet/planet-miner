using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

/// <summary>
/// 생산 결과를 출력 슬롯에 더한 뒤 직접 생성 요청과 월드 아이템 삭제를 처리한다.
/// Storage/Product 요청은 지정 슬롯의 수량을 변경하고 World 요청의 실물은 EndBuilding에 공개한다.
/// </summary>
[UpdateInGroup(typeof(BuildingStateApplyGroup))]
[UpdateBefore(typeof(BuildingLifecycleApplySystem))]
public partial struct ItemLifecycleApplySystem : ISystem
{
    private EntityQuery _productResultQuery;
    private EntityQuery _spawnQuery;
    private EntityQuery _destroyQuery;
    private BufferLookup<StorageSlotElement> _storedBufferLookup;
    private BufferLookup<ProductSlotElement> _productBufferLookup;
    private BufferLookup<ItemPrefabElement> _itemPrefabBufferLookup;
    private EntityQuery _prefabDbQuery;

    public void OnCreate(ref SystemState state)
    {
        state.RequireForUpdate<ItemRegistry>();
        _storedBufferLookup = state.GetBufferLookup<StorageSlotElement>(false);
        _productBufferLookup = state.GetBufferLookup<ProductSlotElement>(false);
        _itemPrefabBufferLookup = state.GetBufferLookup<ItemPrefabElement>(true);

        _productResultQuery = SystemAPI.QueryBuilder()
            .WithAllRW<ProductResult>()
            .WithAll<ProductSlotElement>()
            .Build();

        _spawnQuery = SystemAPI.QueryBuilder()
            .WithAll<SpawnItemRequest>()
            .Build();

        _destroyQuery = SystemAPI.QueryBuilder()
            .WithAll<DestroyItemRequest>()
            .Build();

        _prefabDbQuery = SystemAPI.QueryBuilder()
            .WithAll<ItemPrefabDatabase, ItemPrefabElement>()
            .Build();

    }

    public void OnUpdate(ref SystemState state)
    {
        var ecbSystem = state.World.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
        var ecb = ecbSystem.CreateCommandBuffer();

        _storedBufferLookup.Update(ref state);
        _productBufferLookup.Update(ref state);
        _itemPrefabBufferLookup.Update(ref state);

        // 생산 결과를 먼저 반영해 직접 요청이 남은 슬롯 공간을 사용하게 한다.
        var items = SystemAPI.GetSingletonBuffer<ItemConfigElement>(true);
        var productResultJob = new ProductResultApplyJob
        {
            ECB = ecb,
            Items = items,
            FluidInventories = SystemAPI.GetBufferLookup<FluidInventoryElement>(),
            FluidResults = SystemAPI.GetComponentLookup<FluidProductionResult>(),
            FluidRegistry = SystemAPI.HasSingleton<FluidConfig>() ? SystemAPI.GetSingletonEntity<FluidConfig>() : Entity.Null,
            FluidDefinitions = SystemAPI.GetBufferLookup<FluidDefinitionElement>(true)
        };
        var productResultHandle = productResultJob.Schedule(_productResultQuery, state.Dependency);

        var spawnHandle = productResultHandle;
        var footprintsReleased = default(JobHandle);
        if (!_spawnQuery.IsEmptyIgnoreFilter)
        {
            // EndCommand 이후 현장 원본은 실제 스폰 요청이 있는 틱에만 복사한다.
            var constructionFootprints = ConstructionSiteWorldItemUtility.CaptureFootprints(state.EntityManager, Allocator.TempJob);
            Entity prefabDbEntity = _prefabDbQuery.IsEmptyIgnoreFilter ? Entity.Null : _prefabDbQuery.GetSingletonEntity();
            var spawnJob = new SpawnItemApplyJob
            {
                EntityHandle = SystemAPI.GetEntityTypeHandle(),
                SpawnItemRequestHandle = SystemAPI.GetComponentTypeHandle<SpawnItemRequest>(true),
                ECB = ecb,
                PrefabDbEntity = prefabDbEntity,
                ItemPrefabBufferLookup = _itemPrefabBufferLookup,
                Items = items,
                FuelSlots = SystemAPI.GetComponentLookup<FuelStorageSlots>(true),
                DedicatedSlots = SystemAPI.GetComponentLookup<DroneStationStorage>(true),
                InputSlots = SystemAPI.GetBufferLookup<BuildingInputSlotElement>(true),
                Reserved = SystemAPI.GetBufferLookup<DroneStationReservedSlotElement>(true),
                Demolition = SystemAPI.GetComponentLookup<PendingBuildingDemolition>(true),
                Preparing = SystemAPI.GetComponentLookup<PreparingStationDemolition>(true),
                StoredBufferLookup = _storedBufferLookup,
                ProductBufferLookup = _productBufferLookup,
                ConstructionFootprints = constructionFootprints
            };
            spawnHandle = spawnJob.Schedule(_spawnQuery, productResultHandle);
            footprintsReleased = constructionFootprints.Dispose(spawnHandle);
        }

        // 파괴 요청은 생성 기록 뒤에 같은 EndBuilding 버퍼에 기록한다.
        var destroyJob = new DestroyItemApplyJob
        {
            ECB = ecb
        };
        var destroyHandle = destroyJob.Schedule(_destroyQuery, spawnHandle);

        state.Dependency = JobHandle.CombineDependencies(destroyHandle, footprintsReleased);
        ecbSystem.AddJobHandleForProducer(destroyHandle);
    }
}

/// <summary>
/// CrafterExecution은 완성한 한 묶음을 출력 슬롯 순으로 기록한다. 여러 산출물은 전부 들어갈 때만 반영한다.
/// 복합 결과의 검증에 실패하면 원래 슬롯과 미반영 결과를 함께 보존하고 Fatal을 기록한다.
/// 단일 품목만 있는 경로는 추가 실패를 Fatal로 기록하고 처리한 결과 버퍼를 비운다.
/// </summary>
[BurstCompile]
public partial struct ProductResultApplyJob : IJobEntity
{
    public EntityCommandBuffer ECB;
    [ReadOnly] public DynamicBuffer<ItemConfigElement> Items;
    public BufferLookup<FluidInventoryElement> FluidInventories;
    public ComponentLookup<FluidProductionResult> FluidResults;
    public Entity FluidRegistry;
    [ReadOnly] public BufferLookup<FluidDefinitionElement> FluidDefinitions;

    public void Execute(Entity building, ref DynamicBuffer<ProductResult> results, ref DynamicBuffer<ProductSlotElement> slots)
    {
        bool hasFluidResult = FluidResults.TryGetComponent(building, out var fluidResult) && fluidResult.Amounts.Length > 0;
        DynamicBuffer<FluidInventoryElement> fluidInventory = default;
        FixedList512Bytes<FluidInventoryElement> fluidTotals = default;
        if (hasFluidResult)
        {
            if (!FluidInventories.TryGetBuffer(building, out fluidInventory) ||
                !FluidDefinitions.TryGetBuffer(FluidRegistry, out var fluidDefinitions) ||
                !FluidInventoryUtility.TryCalculateOutputs(fluidInventory, fluidResult.Amounts, fluidDefinitions, out fluidTotals))
            {
                SimulationFailureUtility.Record(ref ECB, "[ItemLifecycleApplySystem] Invalid fluid output definition, quantity or capacity.");
                return;
            }
        }
        if (hasFluidResult || results.Length > 1)
        {
            int previousSlot = -1;
            foreach (var result in results)
            {
                int maximum = ItemRegistry.GetMaxStack(Items, result.ItemType);
                if (result.SlotIndex <= previousSlot || result.Count <= 0 ||
                    InventorySlotUtility.ProductFreeQuantity(slots, result.SlotIndex, result.ItemType, maximum) < result.Count)
                {
                    SimulationFailureUtility.Record(ref ECB, "[ItemLifecycleApplySystem] Invalid production result order, item, quantity or capacity.");
                    return;
                }
                previousSlot = result.SlotIndex;
            }
        }

        foreach (var result in results)
        {
            int maximum = ItemRegistry.GetMaxStack(Items, result.ItemType);
            if (!InventorySlotUtility.TryAddProduct(slots, result.SlotIndex, result.ItemType, result.Count, maximum))
            {
                SimulationFailureUtility.Record(ref ECB, "[ItemLifecycleApplySystem] Production result exceeds the configured output slot.");
            }
        }
        if (hasFluidResult)
        {
            foreach (var total in fluidTotals)
            {
                FluidInventoryUtility.SetAmount(ref fluidInventory, total);
            }
            FluidResults[building] = default;
        }
        results.Clear();
    }
}

[BurstCompile]
public partial struct SpawnItemApplyJob : IJobChunk
{
    [ReadOnly] public EntityTypeHandle EntityHandle;
    [ReadOnly] public ComponentTypeHandle<SpawnItemRequest> SpawnItemRequestHandle;

    public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
    {
        var entities = chunk.GetNativeArray(EntityHandle);
        var spawnItemRequestValues = chunk.GetNativeArray(ref SpawnItemRequestHandle);
        var prefabBufferRead = new RegistryBufferReadCache<ItemPrefabElement>();
        var enumerator = new ChunkEntityEnumerator(useEnabledMask, chunkEnabledMask, chunk.Count);
        while (enumerator.NextEntityIndex(out int index))
        {
            var requestValue = spawnItemRequestValues[index];
            ExecuteEntity(entities[index],
                in requestValue, ref prefabBufferRead);
        }
    }

    public EntityCommandBuffer ECB;
    public Entity PrefabDbEntity;
    [ReadOnly] public NativeArray<ConstructionSiteWorldItemUtility.Footprint> ConstructionFootprints;
    [ReadOnly] public DynamicBuffer<ItemConfigElement> Items;
    [ReadOnly] public ComponentLookup<DroneStationStorage> DedicatedSlots;
    [ReadOnly] public ComponentLookup<FuelStorageSlots> FuelSlots;
    [ReadOnly] public BufferLookup<BuildingInputSlotElement> InputSlots;
    [ReadOnly] public BufferLookup<DroneStationReservedSlotElement> Reserved;
    [ReadOnly] public ComponentLookup<PendingBuildingDemolition> Demolition;
    [ReadOnly] public ComponentLookup<PreparingStationDemolition> Preparing;

    [ReadOnly]
    public BufferLookup<ItemPrefabElement> ItemPrefabBufferLookup;

    public BufferLookup<StorageSlotElement> StoredBufferLookup;

    public BufferLookup<ProductSlotElement> ProductBufferLookup;

    private void ExecuteEntity(Entity requestEntity, in SpawnItemRequest request,
        ref RegistryBufferReadCache<ItemPrefabElement> prefabBufferRead)
    {
        ECB.DestroyEntity(requestEntity);
        if (request.Destination == ItemSpawnDestination.World)
        {
            if (!ConstructionSiteWorldItemUtility.IsWorldPositionAllowed(ConstructionFootprints, request.Position)) return;
            if (PrefabDbEntity != Entity.Null && prefabBufferRead.TryRead(ItemPrefabBufferLookup, PrefabDbEntity, out var prefabs) &&
                PrefabLookupUtility.TryGetItemPrefab(prefabs, request.ItemType, out var prefab))
            {
                ItemLifecycleUtility.SpawnPrefabItem(ref ECB, prefab, request.ItemType, request.Position);
            }
            else
            {
                SimulationFailureUtility.Record(ref ECB, "[ItemLifecycleApplySystem] Missing prefab for world item.");
            }
            return;
        }

        Entity owner = request.TargetOwner;
        if (Demolition.HasComponent(owner)) return;
        int slot = request.TargetSlotIndex;
        var type = request.ItemType;
        int maximum = ItemRegistry.GetMaxStack(Items, type);
        if (maximum <= 0) return;
        if (request.Destination == ItemSpawnDestination.Product && ProductBufferLookup.TryGetBuffer(owner, out var output))
        {
            InventorySlotUtility.TryAddProduct(output, slot, type, 1, maximum);
            return;
        }

        if (request.Destination != ItemSpawnDestination.Storage ||
            !StoredBufferLookup.TryGetBuffer(owner, out var storage)) return;
        int dedicated = DedicatedSlots.TryGetComponent(owner, out var station) ? station.DedicatedSlotCount : 0;
        bool hasFuel = FuelSlots.TryGetComponent(owner, out var fuel);
        int nonFuelCount = hasFuel ? fuel.Start : storage.Length;
        if (slot >= nonFuelCount)
        {
            if (!fuel.Allows(type) || slot >= fuel.Start + fuel.Count) return;
        }
        else if (!StationStorageUtility.IsItemSlotAllowed(slot, nonFuelCount, dedicated, type))
        {
            return;
        }
        if (Preparing.HasComponent(owner)) return;
        if (InputSlots.TryGetBuffer(owner, out var inputs) &&
            ((uint)slot >= (uint)inputs.Length || inputs[slot].ItemType != type)) return;
        if ((uint)slot >= (uint)storage.Length) return;
        if (Reserved.TryGetBuffer(owner, out var claims) &&
            DroneDemolitionStorageUtility.FreeQuantity(claims, slot, type,
                InventorySlotUtility.FreeQuantity(storage[slot], type, maximum), Entity.Null) <= 0) return;
        InventorySlotUtility.TryAdd(storage, slot, type, 1, maximum);
    }
}

/// <summary>
/// DestroyItemRequest가 켜진 엔티티의 삭제를 전달받은 ECB에 기록하는 단일 워커 Burst Job.
/// </summary>
[BurstCompile]
public partial struct DestroyItemApplyJob : IJobEntity
{
    public EntityCommandBuffer ECB;

    public void Execute(Entity entity, in DestroyItemRequest request)
    {
        ECB.DestroyEntity(entity);
    }
}
