using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;

/// <summary>
/// 역할·목적: Decision에서 생산 건물이 외향 벨트로 내보낼 실물 하나를 선택한다.
/// 입력·생성자: 생산품 버퍼, 복합 채굴기의 보관 버퍼, 회전 footprint와 최종 공간 인덱스.
/// 출력·소유권: 생산품 버퍼가 있는 건물의 BuildingItemOutputDecision을 단독 작성한다. 생산품이 없으면 채굴기의 보관 구간을 확인한다.
/// 이용·정리: BeltDestinationReservationSystem이 목적지 경합을 중재하고 BuildingItemStorageApplySystem이 인계/결정 소비를 수행한다.
/// 철거 승인 건물/벨트는 제외한다. 생산 버퍼·소유권 원본 및 ECB는 변경하지 않는다.
/// </summary>
[UpdateInGroup(typeof(BuildingDecisionGroup))]
[BurstCompile]
public partial struct ProductItemOutputDecisionSystem : ISystem
{
    private EntityQuery _buildingQuery;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        _buildingQuery = SystemAPI.QueryBuilder()
            .WithAllRW<BuildingItemOutputDecision>()
            .WithAll<ProductSlotElement, BuildingFootprint, GridPosition>()
            .WithOptions(EntityQueryOptions.IgnoreComponentEnabledState)
            .Build();
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        if (!SystemAPI.HasSingleton<BeltSpatialIndex>() ||
            !SystemAPI.HasSingleton<BeltSpatialIndexFence>() ||
            !SystemAPI.HasSingleton<ItemSpatialIndex>() ||
            !SystemAPI.HasSingleton<ItemSpatialIndexFence>())
        {
            return;
        }

        var beltIndex = SystemAPI.GetSingleton<BeltSpatialIndex>();
        ref var beltFence = ref SystemAPI.GetSingletonRW<BeltSpatialIndexFence>().ValueRW;

        var itemIndex = SystemAPI.GetSingleton<ItemSpatialIndex>();
        ref var itemFence = ref SystemAPI.GetSingletonRW<ItemSpatialIndexFence>().ValueRW;

        var job = new ProductItemOutputDecisionJob
        {
            OutputBelts = new BuildingOutputBelts
            {
                Belts = beltIndex.Map,
                Items = itemIndex.Map,
                Directions = SystemAPI.GetComponentLookup<Direction>(true),
                PreparingDemolition = SystemAPI.GetComponentLookup<PreparingStationDemolition>(true),
                PendingDemolitions = SystemAPI.GetComponentLookup<PendingBuildingDemolition>(true),
                DestroyRequests = SystemAPI.GetComponentLookup<DestroyItemRequest>(true),
                Movements = SystemAPI.GetComponentLookup<BeltMovementState>(true)
            },
            StationStorage = SystemAPI.GetComponentLookup<DroneStationStorage>(true),
            FuelSlots = SystemAPI.GetComponentLookup<FuelStorageSlots>(true),
            Cursors = SystemAPI.GetComponentLookup<ProductOutputCursor>(true),
            Crafters = SystemAPI.GetComponentLookup<CrafterState>(true),
            Miners = SystemAPI.GetComponentLookup<MinerState>(true),
            StoredItems = SystemAPI.GetBufferLookup<StorageSlotElement>(true)
        };

        var jobDep = JobHandle.CombineDependencies(state.Dependency,
            beltFence.State.GetReaderDependency(), itemFence.State.GetReaderDependency());
        var jobHandle = job.ScheduleParallel(_buildingQuery, jobDep);

        beltFence.State.AddReader(jobHandle);
        itemFence.State.AddReader(jobHandle);

        state.Dependency = jobHandle;
    }
}

/// <summary>
/// 생산 건물의 외부 벨트 방출 의사결정을 병렬로 계산하는 Burst Job.
/// </summary>
[BurstCompile]
public partial struct ProductItemOutputDecisionJob : IJobEntity
{
    internal BuildingOutputBelts OutputBelts;
    [ReadOnly] public ComponentLookup<DroneStationStorage> StationStorage;
    [ReadOnly] public ComponentLookup<FuelStorageSlots> FuelSlots;
    [ReadOnly] public ComponentLookup<ProductOutputCursor> Cursors;
    [ReadOnly] public ComponentLookup<CrafterState> Crafters;
    [ReadOnly] public ComponentLookup<MinerState> Miners;
    [ReadOnly] public BufferLookup<StorageSlotElement> StoredItems;

    public void Execute(
        Entity building,
        ref BuildingItemOutputDecision outputDecision,
        EnabledRefRW<BuildingItemOutputDecision> outputDecisionEnabled,
        in DynamicBuffer<ProductSlotElement> productItems,
        in BuildingFootprint footprint,
        in GridPosition gridPos)
    {
        outputDecision = default;
        outputDecisionEnabled.ValueRW = false;
        if (!OutputBelts.CanOutput(building))
        {
            return;
        }

        bool rotate = false;
        bool fromProduct = !productItems.IsEmpty;
        ItemIndex itemType;
        int slotIndex;
        if (fromProduct)
        {
            // 레시피 교체 잔량에는 이전 생산품과 반납 재료가 섞여 있으므로 앞에서부터 비운다.
            rotate = Cursors.TryGetComponent(building, out var cursor) && cursor.SlotCount > 1 &&
                Crafters.TryGetComponent(building, out var crafter) && crafter.Status != CrafterStatusEnum.WaitingForByproductOutput;
            int index = rotate ? InventorySlotUtility.FindProductInsertionIndex(productItems, cursor.NextSlot) : 0;
            var product = productItems[index < productItems.Length ? index : 0];
            itemType = product.ItemType;
            slotIndex = product.SlotIndex;
        }
        else
        {
            // 제작기의 보관 버퍼는 레시피 입력이다. 채굴기의 별도 보관 구간만 출고 후보로 쓴다.
            if (!Miners.HasComponent(building) || !StoredItems.TryGetBuffer(building, out var storedItems))
            {
                return;
            }

            FuelSlots.TryGetComponent(building, out var fuel);
            slotIndex = BeltEntryUtility.FindStorageOutputSlot(storedItems, StationStorage.HasComponent(building), fuel);
            if (slotIndex < 0)
            {
                return;
            }
            itemType = storedItems[slotIndex].ItemType;
        }

        if (OutputBelts.TryCreateDecision(building, gridPos.Value, footprint,
                itemType, slotIndex, fromProduct, out outputDecision))
        {
            outputDecision.AdvancesProductCursor = rotate;
            outputDecisionEnabled.ValueRW = true;
        }
    }
}
