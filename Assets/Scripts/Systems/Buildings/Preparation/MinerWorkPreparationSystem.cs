using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: Preparation에서 채굴 대상과 생산 버퍼 여유를 검사한다.
/// 입력·생성자: Synchronization의 자원 인덱스, ResourceNode, 기존 생산품/미소비 결과와 ItemRegistry의 스택 한도.
/// 채굴 자격과 이번 틱의 작업 전력 요청 여부를 함께 기록한다. 회전 footprint에서 처음 유효한 자원을 선택한다.
/// 이용: MinerExecutionSystem이 진행도·자원량·ProductResult를 반영하고 ItemLifecycleApplySystem이 실물을 생성한다.
/// 정리·가시화: 결정은 다음 Preparation에서 갱신한다. 철거 승인/미소비 생산 결과/품목 불일치는 새 생산을 차단하며 ECB 기록은 없다.
/// </summary>
[UpdateInGroup(typeof(SimulationPreparationGroup))]
[UpdateBefore(typeof(BuildingPowerDemandPreparationSystem))]
[BurstCompile]
public partial struct MinerWorkPreparationSystem : ISystem
{
    private ComponentLookup<ResourceNode> _resourceNodeLookup;
    private ComponentLookup<PendingBuildingDemolition> _pendingDemolitionLookup;
    private BufferLookup<ItemConfigElement> _itemConfigLookup;
    private EntityQuery _minerQuery;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        _resourceNodeLookup = state.GetComponentLookup<ResourceNode>(true);
        _pendingDemolitionLookup = state.GetComponentLookup<PendingBuildingDemolition>(true);
        _itemConfigLookup = state.GetBufferLookup<ItemConfigElement>(true);

        _minerQuery = SystemAPI.QueryBuilder()
            .WithAllRW<MinerWorkPreparation>()
            .WithAll<MinerState, BuildingFootprint, GridPosition, ProductSlotElement, ProductResult>()
            .WithOptions(EntityQueryOptions.IgnoreComponentEnabledState)
            .Build();
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        state.Dependency = new ResetMinerWorkPreparationJob().ScheduleParallel(state.Dependency);
        if (!SystemAPI.HasSingleton<ResourceSpatialIndex>() ||
            !SystemAPI.HasSingleton<ResourceSpatialIndexFence>())
        {
            return;
        }

        var resIndex = SystemAPI.GetSingleton<ResourceSpatialIndex>();
        ref var resFence = ref SystemAPI.GetSingletonRW<ResourceSpatialIndexFence>().ValueRW;

        _resourceNodeLookup.Update(ref state);
        _pendingDemolitionLookup.Update(ref state);
        _itemConfigLookup.Update(ref state);

        Entity itemRegistryEntity = Entity.Null;
        if (SystemAPI.HasSingleton<ItemRegistry>())
        {
            itemRegistryEntity = SystemAPI.GetSingletonEntity<ItemRegistry>();
        }

        var job = new MinerWorkPreparationJob
        {
            EntityHandle = SystemAPI.GetEntityTypeHandle(),
            MinerWorkPreparationHandle = SystemAPI.GetComponentTypeHandle<MinerWorkPreparation>(false),
            WorkPowerHandle = SystemAPI.GetComponentTypeHandle<WorkPowerPreparation>(false),
            ProductSlotElementHandle = SystemAPI.GetBufferTypeHandle<ProductSlotElement>(true),
            ProductResultHandle = SystemAPI.GetBufferTypeHandle<ProductResult>(true),
            FilterHandle = SystemAPI.GetComponentTypeHandle<MiningResourceFilter>(true),
            DirectionHandle = SystemAPI.GetComponentTypeHandle<Direction>(true),
            BuildingFootprintHandle = SystemAPI.GetComponentTypeHandle<BuildingFootprint>(true),
            GridPositionHandle = SystemAPI.GetComponentTypeHandle<GridPosition>(true),
            ResourceMap = resIndex.Map,
            ResourceNodeLookup = _resourceNodeLookup,
            PendingDemolitionLookup = _pendingDemolitionLookup,
            ItemRegistryEntity = itemRegistryEntity,
            ItemConfigLookup = _itemConfigLookup
        };

        var jobDep = Unity.Jobs.JobHandle.CombineDependencies(state.Dependency, resFence.State.GetReaderDependency());
        var jobHandle = job.ScheduleParallel(_minerQuery, jobDep);

        resFence.State.AddReader(jobHandle);

        state.Dependency = jobHandle;
    }
}

/// <summary>
/// 각 채굴기의 채굴 조건을 병렬로 판정하는 Burst Job.
/// </summary>
[BurstCompile]
public partial struct MinerWorkPreparationJob : IJobChunk
{
    [ReadOnly] public EntityTypeHandle EntityHandle;
    public ComponentTypeHandle<MinerWorkPreparation> MinerWorkPreparationHandle;
    internal ComponentTypeHandle<WorkPowerPreparation> WorkPowerHandle;
    [ReadOnly] public BufferTypeHandle<ProductSlotElement> ProductSlotElementHandle;
    [ReadOnly] public BufferTypeHandle<ProductResult> ProductResultHandle;
    [ReadOnly] public ComponentTypeHandle<MiningResourceFilter> FilterHandle;
    [ReadOnly] public ComponentTypeHandle<Direction> DirectionHandle;
    [ReadOnly] public ComponentTypeHandle<BuildingFootprint> BuildingFootprintHandle;
    [ReadOnly] public ComponentTypeHandle<GridPosition> GridPositionHandle;

    private struct RegistryReadContext
    {
        public RegistryBufferReadCache<ItemConfigElement> ItemConfigLookup;
    }

    public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
    {
        var entities = chunk.GetNativeArray(EntityHandle);
        var minerWorkPreparationValues = chunk.GetNativeArray(ref MinerWorkPreparationHandle);
        var minerWorkPreparationEnabled = chunk.GetEnabledMask(ref MinerWorkPreparationHandle);
        var workPower = chunk.GetNativeArray(ref WorkPowerHandle);
        var productItemElementValues = chunk.GetBufferAccessorRO(ref ProductSlotElementHandle);
        var productResultValues = chunk.GetBufferAccessorRO(ref ProductResultHandle);
        var filters = chunk.GetNativeArray(ref FilterHandle);
        var directions = chunk.GetNativeArray(ref DirectionHandle);
        var buildingFootprintValues = chunk.GetNativeArray(ref BuildingFootprintHandle);
        var gridPositionValues = chunk.GetNativeArray(ref GridPositionHandle);
        var registryRead = new RegistryReadContext();
        var enumerator = new ChunkEntityEnumerator(useEnabledMask, chunkEnabledMask, chunk.Count);
        while (enumerator.NextEntityIndex(out int index))
        {
            var preparationRef = new RefRW<MinerWorkPreparation>(minerWorkPreparationValues, index);
            var productItemsValue = productItemElementValues[index];
            var productResultsValue = productResultValues[index];
            var direction = directions.Length == 0 ? DirectionEnum.Up : directions[index].dir;
            var footprintValue = buildingFootprintValues[index];
            var gridPosValue = gridPositionValues[index];
            var prepared = minerWorkPreparationEnabled.GetEnabledRefRW<MinerWorkPreparation>(index);
            ExecuteEntity(entities[index],
                ref preparationRef.ValueRW,
                prepared,
                in productItemsValue,
                in productResultsValue,
                filters.Length == 0 ? default : filters[index],
                footprintValue.GetEffectiveSize(direction),
                in gridPosValue, ref registryRead);
            if (workPower.Length > 0)
            {
                var work = preparationRef.ValueRO;
                workPower[index] = WorkPowerPreparation.FromEligibility(prepared.ValueRO, work.CanMine);
            }
        }
    }

    [ReadOnly]
    public NativeParallelHashMap<int2, Entity> ResourceMap;

    [ReadOnly]
    public ComponentLookup<ResourceNode> ResourceNodeLookup;

    [ReadOnly]
    public ComponentLookup<PendingBuildingDemolition> PendingDemolitionLookup;

    public Entity ItemRegistryEntity;

    [ReadOnly]
    public BufferLookup<ItemConfigElement> ItemConfigLookup;

    private void ExecuteEntity(
        Entity building,
        ref MinerWorkPreparation decision,
        EnabledRefRW<MinerWorkPreparation> decisionEnabled,
        in DynamicBuffer<ProductSlotElement> productItems,
        in DynamicBuffer<ProductResult> productResults,
        in MiningResourceFilter filter,
        int2 effectiveSize,
        in GridPosition gridPos, ref RegistryReadContext registryRead)
    {
        if (PendingDemolitionLookup.HasComponent(building))
        {
            decision.CanMine = false;
            decision.TargetResource = Entity.Null;
            decisionEnabled.ValueRW = true;
            return;
        }

        int2 anchor = gridPos.Value;

        // 1. 하부 자원 탐색 (다중 타일 시 좌하단 (0,0)부터 순회하여 첫 번째 유효 자원 선택)
        Entity targetResource = Entity.Null;
        ItemIndex resourceType = ItemIndex.None;
        bool foundResource = false;

        for (int y = 0; y < effectiveSize.y && !foundResource; y++)
        {
            for (int x = 0; x < effectiveSize.x && !foundResource; x++)
            {
                int2 cell = anchor + new int2(x, y);
                if (ResourceMap.TryGetValue(cell, out Entity resEntity) && resEntity != Entity.Null)
                {
                    if (ResourceNodeLookup.TryGetComponent(resEntity, out var resource) && filter.CanMine(resource))
                    {
                        targetResource = resEntity;
                        resourceType = resource.ResourceType;
                        foundResource = true;
                    }
                }
            }
        }

        // 2. 내부 출력 버퍼(ProductSlotElement) 여유 공간 확인 (1스택 한도)
        int maxStack = 0;
        if (resourceType != ItemIndex.None && registryRead.ItemConfigLookup.TryRead(ItemConfigLookup, ItemRegistryEntity, out var itemConfigs))
        {
            maxStack = ItemRegistry.GetMaxStack(itemConfigs, resourceType);
        }

        bool sameItemType = true;
        for (int i = 0; i < productItems.Length; i++)
        {
            if (productItems[i].ItemType != resourceType)
            {
                sameItemType = false;
                break;
            }
        }

        // 결과가 실물로 바뀌기 전에는 출력 버퍼에 아직 보이지 않는다. 미소비 결과를 별도로 막아 중복 생산을 방지한다.
        bool hasPendingProduction = productResults.Length > 0;
        bool hasSpace = !hasPendingProduction && sameItemType &&
            InventorySlotUtility.ProductFreeQuantity(productItems, 0, resourceType, maxStack) > 0;

        // 3. 의사결정 기록 (자원이 있고, 동일 타입 1스택에 여유가 있으며, 미소비 생산 결과가 없을 때만 채굴 가능)
        if (foundResource && hasSpace)
        {
            decision.CanMine = true;
            decision.TargetResource = targetResource;
            decisionEnabled.ValueRW = true;
        }
        else
        {
            decision.CanMine = false;
            decision.TargetResource = foundResource ? targetResource : Entity.Null;
            decisionEnabled.ValueRW = true;
        }
    }
}
