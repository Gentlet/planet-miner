using System;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 역할/목적: 드론 수집 상한과 현장 도착/개별 예약 수량 정산을 공유한다.
/// 이용: DroneExecution은 출고 예산을 캡처한다. 화물 인계와 정거장 출고는 StateApply에서 같은 예산을 실제 성공량만큼 줄인다.
/// 수명·경계: 출고 수량은 예산 버퍼에만 기록하며 임시 행 인덱스는 각 순회에서 해제한다. 현장 도착량에는 예약량이 아닌 실제 성공량을 반영한다.
/// </summary>
public static class DroneItemTransferUtility
{
    public static int CollectionLimit(EntityManager manager, Entity entity, in DroneTaskAssignment assignment) =>
        CollectionLimit(manager, entity, assignment, default);

    internal static int CollectionLimit(EntityManager manager, Entity entity, in DroneTaskAssignment assignment,
        NativeHashMap<int3, bool> areaChecks)
    {
        if (!manager.HasComponent<DroneLogisticsTask>(assignment.Task)) return 0;
        var sourceTask = manager.GetComponentData<DroneLogisticsTask>(assignment.Task);
        if (!DroneTransportEndpointUtility.CanCollectFrom(manager, sourceTask, assignment.Source, assignment.SourceArea, areaChecks))
        {
            return 0;
        }
        if (manager.HasComponent<DroneTransportReservation>(entity))
        {
            if (!DroneTransportEndpointUtility.IsArea(manager, assignment.Destination, assignment.DestinationArea, areaChecks) ||
                !DroneTransportEndpointUtility.AllowsDestination(manager, sourceTask, assignment.Destination))
            {
                return 0;
            }
            return math.min(assignment.AssignedQuantity,
                manager.GetComponentData<DroneTransportReservation>(entity).RemainingQuantity);
        }
        if (!DroneSchedulingUtility.IsSite(manager, assignment.Destination))
        {
            return 0;
        }
        var reservation = manager.GetComponentData<ConstructionSupplyReservation>(entity);
        int limit = math.min(assignment.AssignedQuantity, reservation.RemainingQuantity);
        return math.min(limit, ConstructionSupplyReservationUtility.RemainingIncludingOwn(manager,
            assignment.Destination, assignment.ItemType, reservation.RemainingQuantity));
    }

    public static void ReduceReservation(EntityManager manager, Entity assignmentEntity,
        ref ConstructionSupplyReservation reservation, int remaining)
    {
        // 실물 수집 부족/공급 성공으로 줄어드는 양만 정산한다. 개별 잔량을 늘리거나 합계만 줄여 기록을 분리하지 않는다.
        int next = math.max(0, math.min(reservation.RemainingQuantity, remaining));
        ConstructionSupplyReservationUtility.Release(manager, reservation.Site, reservation.ItemType,
            reservation.RemainingQuantity - next);
        reservation.RemainingQuantity = next;
        manager.SetComponentData(assignmentEntity, reservation);
    }

    public static void RecordDelivered(EntityManager manager, Entity site, ItemIndex type, int quantity)
    {
        var rows = manager.GetBuffer<ConstructionMaterialRequirementElement>(site);
        int remaining = quantity;
        for (int i = 0; i < rows.Length && remaining > 0; i++)
        {
            var row = rows[i];
            if (row.ItemType != type) continue;
            int amount = math.min(remaining, row.RemainingRequired);
            row.DeliveredQuantity += amount;
            rows[i] = row;
            remaining -= amount;
        }
    }

    // StateApply는 행 순서를 유지하면서 Remaining만 변경한다. 호출자가 순회가 끝나면 인덱스를 해제한다.
    internal static NativeHashMap<DroneInventoryWithdrawalKey, int> IndexWithdrawals(
        in DynamicBuffer<DroneInventoryWithdrawalElement> budget)
    {
        if (budget.Length == 0) return default;

        var rows = new NativeHashMap<DroneInventoryWithdrawalKey, int>(budget.Length, Allocator.Temp);
        for (int index = 0; index < budget.Length; index++)
        {
            var row = budget[index];
            rows.TryAdd(new DroneInventoryWithdrawalKey(row.Owner, row.Product, row.SlotIndex, row.ItemType), index);
        }
        return rows;
    }

    internal static int FindWithdrawal(NativeHashMap<DroneInventoryWithdrawalKey, int> rows, Entity owner,
        bool product, int slot, ItemIndex type) =>
        rows.IsCreated && rows.TryGetValue(new DroneInventoryWithdrawalKey(owner, product, slot, type), out int index)
            ? index : -1;

    internal static void CaptureWithdrawal(DynamicBuffer<DroneInventoryWithdrawalElement> budget,
        NativeHashMap<DroneInventoryWithdrawalKey, int> rows, Entity owner, bool product, int slot,
        ItemIndex type, int quantity)
    {
        if (quantity <= 0 || !rows.TryAdd(new DroneInventoryWithdrawalKey(owner, product, slot, type), budget.Length)) return;
        budget.Add(new DroneInventoryWithdrawalElement
        {
            Owner = owner,
            Product = product,
            SlotIndex = slot,
            ItemType = type,
            Remaining = quantity
        });
    }
}

// Input과 Storage의 공용 물리 슬롯은 같은 예산을 쓰고, 별도 Product 버퍼만 구분한다.
internal readonly struct DroneInventoryWithdrawalKey : IEquatable<DroneInventoryWithdrawalKey>
{
    private readonly Entity _owner;
    private readonly bool _product;
    private readonly int _slot;
    private readonly ItemIndex _itemType;

    public DroneInventoryWithdrawalKey(Entity owner, bool product, int slot, ItemIndex itemType)
    {
        _owner = owner;
        _product = product;
        _slot = slot;
        _itemType = itemType;
    }

    public bool Equals(DroneInventoryWithdrawalKey other) =>
        _owner == other._owner && _product == other._product && _slot == other._slot && _itemType == other._itemType;

    public override int GetHashCode() =>
        unchecked((int)(math.hash(new int4(_owner.Index, _owner.Version, _slot, (int)_itemType)) + (_product ? 1u : 0u)));
}
