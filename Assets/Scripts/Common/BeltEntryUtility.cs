using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 셀 인덱스에서 벨트를 찾고 EndCommand 이후의 방향을 읽는다. 벨트 이동과 건물 입출고·라우팅의 Decision, Execution, StateApply에서 사용한다.
/// 입구 여유와 출구 실물 후보는 아이템 인덱스에서 찾는다. 호출자가 인덱스의 Fence를 등록하고 Reservation이 경합을 중재한다.
/// </summary>
public static class BeltEntryUtility
{
    internal static bool HasBoundarySpacing(float exitProgress, float entryProgress) =>
        1f - exitProgress + entryProgress >= GameConstants.ItemSpacing - GameConstants.AlignmentEpsilon;

    /// <summary>인덱스에서 셀의 벨트를 찾고, EndCommand에서 회전했을 수 있는 방향은 현재 원본에서 읽는다.</summary>
    internal static bool TryGetDirectedBelt(int2 position, in NativeParallelHashMap<int2, BeltInfo> belts,
        in ComponentLookup<Direction> directions, out BeltInfo belt) =>
        TryGetPhysicalBelt(position, belts, directions, out belt) && !belt.IsInactive;

    // 간격 판단에는 운송이 중지된 끝에 남은 표면 실물도 참여한다.
    internal static bool TryGetPhysicalBelt(int2 position, in NativeParallelHashMap<int2, BeltInfo> belts,
        in ComponentLookup<Direction> directions, out BeltInfo belt)
    {
        if (!belts.TryGetValue(position, out belt))
        {
            return false;
        }
        if (!directions.TryGetComponent(belt.Entity, out var direction))
        {
            return false;
        }
        belt.Direction = direction.dir;
        return true;
    }

    internal static int FindStorageOutputSlot(in DynamicBuffer<StorageSlotElement> items, bool hasDroneStorage,
        in FuelStorageSlots fuel)
    {
        int end = fuel.Count > 0 && !fuel.BeltOutput ? fuel.Start : items.Length;
        for (int i = 0; i < end; i++)
        {
            var item = items[i];
            if (item.Quantity > 0 && (!hasDroneStorage || item.ItemType != ItemIndex.Drone))
            {
                return i;
            }
        }
        return -1;
    }

    // 파괴 예정이거나 이동이 꺼진 실물은 간격 계산과 라우팅 모두에서 제외한다.
    internal static bool TryGetActiveMovement(Entity item, in ComponentLookup<DestroyItemRequest> destroyLookup,
        in ComponentLookup<BeltMovementState> movementLookup, out BeltMovementState movement)
    {
        movement = default;
        return !(destroyLookup.HasComponent(item) && destroyLookup.IsComponentEnabled(item)) &&
            movementLookup.TryGetComponent(item, out movement) && movementLookup.IsComponentEnabled(item);
    }

    internal static Entity FindItemAtBeltEnd(
        int2 beltPosition,
        in NativeParallelMultiHashMap<int2, Entity> itemMap,
        in ComponentLookup<DestroyItemRequest> destroyLookup,
        in ComponentLookup<BeltMovementState> movementLookup)
    {
        if (!itemMap.TryGetFirstValue(beltPosition, out Entity item, out var iterator))
        {
            return Entity.Null;
        }

        Entity bestItem = Entity.Null;
        float maxProgress = 1f - GameConstants.AlignmentEpsilon;
        do
        {
            if (!TryGetActiveMovement(item, destroyLookup, movementLookup, out var movement))
            {
                continue;
            }

            if (movement.Progress >= maxProgress)
            {
                bestItem = item;
                maxProgress = movement.Progress;
            }
        }
        while (itemMap.TryGetNextValue(out item, ref iterator));

        return bestItem;
    }

    public static bool HasEntrySpace(
        int2 targetPosition,
        in NativeParallelMultiHashMap<int2, Entity> itemMap,
        in ComponentLookup<DestroyItemRequest> destroyLookup,
        in ComponentLookup<BeltMovementState> movementLookup)
    {
        if (!itemMap.TryGetFirstValue(targetPosition, out Entity item, out var iterator))
        {
            return true;
        }

        // 입구에서 가까운 이동품이 최소 간격을 확보하지 못하면 타일 전체 수용량에 여유가 있어도 진입을 거부한다.
        // 수납품/정지 월드 아이템은 활성 벨트 이동 점유로 계산하지 않는다.
        int occupyingItemCount = 0;
        float minimumGap = GameConstants.ItemSpacing - GameConstants.AlignmentEpsilon;

        do
        {
            if (!TryGetActiveMovement(item, destroyLookup, movementLookup, out var movement))
            {
                continue;
            }

            occupyingItemCount++;
            if (occupyingItemCount >= GameConstants.MaxItemsPerBeltTile)
            {
                return false;
            }

            if (movement.Progress < minimumGap)
            {
                return false;
            }
        }
        while (itemMap.TryGetNextValue(out item, ref iterator));

        return true;
    }
}

// 생산품과 보관품은 출발 슬롯 선택 후 같은 순서로 외향 벨트를 찾는다.
// 공간 인덱스의 Reader 등록과 결정 공개는 각 출고 시스템이 담당한다.
internal struct BuildingOutputBelts
{
    [ReadOnly] public NativeParallelHashMap<int2, BeltInfo> Belts;
    [ReadOnly] public NativeParallelMultiHashMap<int2, Entity> Items;
    [ReadOnly] public ComponentLookup<Direction> Directions;
    [ReadOnly] public ComponentLookup<PendingBuildingDemolition> PendingDemolitions;
    [ReadOnly] public ComponentLookup<PreparingStationDemolition> PreparingDemolition;
    [ReadOnly] public ComponentLookup<DestroyItemRequest> DestroyRequests;
    [ReadOnly] public ComponentLookup<BeltMovementState> Movements;

    public bool CanOutput(Entity building)
    {
        return !PendingDemolitions.HasComponent(building) && !PreparingDemolition.HasComponent(building);
    }

    public bool TryCreateDecision(Entity building, int2 anchor, in BuildingFootprint footprint, ItemIndex itemType,
        int slotIndex, bool fromProduct, out BuildingItemOutputDecision decision)
    {
        if (!TryFindOutput(building, anchor, footprint, out var position))
        {
            decision = default;
            return false;
        }
        decision = new BuildingItemOutputDecision(true, itemType, position)
        {
            SourceSlotIndex = slotIndex,
            FromProduct = fromProduct
        };
        return true;
    }

    private bool TryFindOutput(Entity building, int2 anchor, in BuildingFootprint footprint, out int2 position)
    {
        var direction = BuildingFootprintUtility.GetFootprintDirection(Directions, building);
        int2 size = footprint.GetEffectiveSize(direction);
        int2 horizontal = new int2(1, 0);
        int2 vertical = new int2(0, 1);

        // 하단, 우측, 상단, 좌측 순으로 각 변의 좌표가 작은 칸부터 확인한다.
        return TryFindOnEdge(anchor, size, anchor - vertical, horizontal, size.x, out position) ||
            TryFindOnEdge(anchor, size, anchor + new int2(size.x, 0), vertical, size.y, out position) ||
            TryFindOnEdge(anchor, size, anchor + new int2(0, size.y), horizontal, size.x, out position) ||
            TryFindOnEdge(anchor, size, anchor - horizontal, vertical, size.y, out position);
    }

    private bool TryFindOnEdge(int2 anchor, int2 size, int2 start, int2 step, int length, out int2 position)
    {
        for (int i = 0; i < length; i++)
        {
            int2 cell = start + step * i;
            if (!BeltEntryUtility.TryGetDirectedBelt(cell, Belts, Directions, out var belt) ||
                belt.UndergroundPort == UndergroundBeltPort.Exit || PendingDemolitions.HasComponent(belt.Entity))
            {
                continue;
            }

            // 벨트의 이전 칸이 건물 내부일 때만 외향 연결이다.
            int2 previous = cell - belt.Direction.ToInt2();
            if (previous.x < anchor.x || previous.x >= anchor.x + size.x ||
                previous.y < anchor.y || previous.y >= anchor.y + size.y)
            {
                continue;
            }
            if (BeltEntryUtility.HasEntrySpace(cell, Items, DestroyRequests, Movements))
            {
                position = cell;
                return true;
            }
        }
        position = default;
        return false;
    }
}
