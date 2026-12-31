using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>철거 화물의 슬롯별 확보량을 기존 정거장 슬롯 경합과 함께 계산한다.</summary>
internal static class DroneDemolitionStorageUtility
{
    internal static int FreeQuantity(DynamicBuffer<DroneStationReservedSlotElement> slots, int index,
        ItemIndex type, int free, Entity worker, Entity relocationTask = default, int memberIndex = -1)
    {
        bool hasClaim = false;
        int own = 0;
        foreach (var slot in slots)
        {
            bool owned = worker != Entity.Null && slot.TransportWorker == worker;
            hasClaim |= owned;
            if (slot.SlotIndex != index) continue;
            if (ReservedType(slot) != type) return 0;
            if (slot.TransportWorker == Entity.Null && relocationTask != Entity.Null &&
                slot.Task == relocationTask && slot.MemberIndex == memberIndex) continue;
            int reserved = ReservedQuantity(slot);
            if (owned) own += reserved;
            else free -= reserved;
        }
        return math.max(0, hasClaim ? math.min(free, own) : free);
    }

    internal static ItemIndex ReservedType(in DroneStationReservedSlotElement slot) =>
        slot.TransportWorker == Entity.Null ? ItemIndex.Drone : slot.ItemType;

    internal static int ReservedQuantity(in DroneStationReservedSlotElement slot) =>
        slot.TransportWorker == Entity.Null ? 1 : slot.Quantity;

    /// <summary>최종 공개된 슬롯을 기준으로 이관과 철거 화물의 예약 소유자, 품목, 누적 수량을 검사한다.</summary>
    internal static bool HasValidReservations(EntityManager manager, Entity owner, DynamicBuffer<ItemConfigElement> items)
    {
        var rows = manager.GetBuffer<DroneStationReservedSlotElement>(owner, true);
        if (rows.IsEmpty)
        {
            return true;
        }
        if (!manager.HasComponent<Storage>(owner) || !manager.HasBuffer<StorageSlotElement>(owner))
        {
            return false;
        }
        var slots = manager.GetBuffer<StorageSlotElement>(owner, true);
        int total = StationStorageUtility.NonFuelSlotCount(manager, owner, slots.Length);
        int dedicated = StationStorageUtility.ReadDedicatedCount(manager, owner);
        if (slots.Length != manager.GetComponentData<Storage>(owner).SlotCount || slots.Length > GameConstants.MaxStorageSlots ||
            total <= 0 || total > slots.Length || dedicated < 0 || dedicated > total)
        {
            return false;
        }

        using var owners = new NativeHashSet<int4>(rows.Length, Allocator.Temp);
        using var workerTotals = new NativeHashMap<Entity, int>(rows.Length, Allocator.Temp);
        using var slotTotals = new NativeArray<StorageSlotElement>(total, Allocator.Temp);
        var assigned = workerTotals;
        var reserved = slotTotals;
        foreach (var row in rows)
        {
            if ((uint)row.SlotIndex >= (uint)total || !manager.HasComponent<DroneLogisticsTask>(row.Task))
            {
                return false;
            }
            Entity worker = row.TransportWorker;
            if (worker == Entity.Null)
            {
                // 수납 실적을 다음 틱에 읽는 동안에는 미완료 멤버에 예약이 이미 없을 수 있다.
                if (!StationStorageUtility.IsDroneStorageSlot(row.SlotIndex, total, dedicated) ||
                    !owners.Add(new int4(0, row.Task.Index, row.Task.Version, row.MemberIndex)) ||
                    !MatchesRelocation(manager, owner, row))
                {
                    return false;
                }
            }
            else
            {
                if (row.SlotIndex >= total - dedicated || !StationStorageUtility.IsItemSlotAllowed(row.SlotIndex, total, dedicated, row.ItemType) ||
                    row.MemberIndex != -1 || row.Quantity <= 0 ||
                    row.ItemType == ItemIndex.None || !owners.Add(new int4(1, worker.Index, worker.Version, row.SlotIndex)) ||
                    !MatchesTransport(manager, owner, row, out int quantity))
                {
                    return false;
                }
                assigned.TryGetValue(worker, out int previous);
                if (quantity < previous || row.Quantity > quantity - previous)
                {
                    return false;
                }
                assigned[worker] = previous + row.Quantity;
            }
            var type = ReservedType(row);
            int amount = ReservedQuantity(row);
            int max = items.IsCreated ? ItemRegistry.GetMaxStack(items, type) : int.MaxValue;
            int free = InventorySlotUtility.FreeQuantity(slots[row.SlotIndex], type, max);
            var used = reserved[row.SlotIndex];
            if ((used.Quantity > 0 && used.ItemType != type) || amount > free - used.Quantity)
            {
                return false;
            }
            reserved[row.SlotIndex] = new StorageSlotElement(type, used.Quantity + amount);
        }
        return true;
    }

    private static bool MatchesRelocation(EntityManager manager, Entity station, in DroneStationReservedSlotElement row)
    {
        if (!manager.HasComponent<DroneStation>(station) || row.ItemType != ItemIndex.None || row.Quantity != 0 ||
            !manager.HasBuffer<DroneStationRelocationMemberElement>(row.Task))
        {
            return false;
        }
        var roster = manager.GetBuffer<DroneStationRelocationMemberElement>(row.Task, true);
        if ((uint)row.MemberIndex >= (uint)roster.Length)
        {
            return false;
        }
        var member = roster[row.MemberIndex];
        var task = manager.GetComponentData<DroneLogisticsTask>(row.Task);
        return task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition && member.Source == task.Target &&
            !member.Finished && member.Task == row.Task && member.Destination == station && member.SlotIndex == row.SlotIndex;
    }

    private static bool MatchesTransport(EntityManager manager, Entity destination,
        in DroneStationReservedSlotElement row, out int quantity)
    {
        quantity = 0;
        if (!manager.HasComponent<GeneralItemStorage>(destination) || !manager.HasComponent<DroneWorkerAssignment>(row.TransportWorker))
        {
            return false;
        }
        Entity link = manager.GetComponentData<DroneWorkerAssignment>(row.TransportWorker).Assignment;
        if (!manager.HasComponent<DroneTaskAssignment>(link))
        {
            return false;
        }
        var assignment = manager.GetComponentData<DroneTaskAssignment>(link);
        quantity = assignment.AssignedQuantity;
        if (manager.HasComponent<DroneTransportReservation>(link))
        {
            var delivery = manager.GetComponentData<DroneTransportReservation>(link);
            if (delivery.Task != row.Task)
            {
                return false;
            }
            quantity = math.min(quantity, delivery.RemainingQuantity);
        }
        return assignment.Worker == row.TransportWorker && assignment.Destination == destination &&
            assignment.Task == row.Task && assignment.ItemType == row.ItemType && !DroneSchedulingUtility.IsTerminal(assignment.State);
    }

    private struct RefundNeed
    {
        public ItemIndex Type;
        public int Remaining;
        public int MaxStack;
    }

    // 점유된 스택과 품목이 확정된 예약은 해당 품목만 받는다. 일반 빈 슬롯은 한 품목에만 배정한다.
    internal static bool CanFitRefund(EntityManager manager, Entity registry,
        NativeHashMap<Entity, ItemMask> destinations, NativeList<DroneDemolitionRefundElement> costs,
        int firstItem, int firstQuantity)
    {
        if (firstItem == costs.Length) return true;
        if (destinations.IsEmpty || !manager.HasBuffer<ItemConfigElement>(registry)) return false;
        if (firstItem + 1 == costs.Length)
        {
            var type = costs[firstItem].ItemType;
            int remaining = firstQuantity;
            foreach (var destination in destinations)
            {
                if (!destination.Value.IsSet((int)type)) continue;
                remaining -= DroneSchedulingUtility.CountStorageSpace(manager, destination.Key, type, registry, remaining,
                    generalOnly: true);
                if (remaining == 0) return true;
            }
            return false;
        }

        using var needs = new NativeList<RefundNeed>(costs.Length - firstItem, Allocator.Temp);
        var registeredItems = manager.GetBuffer<ItemConfigElement>(registry, true);
        ItemMask allTypes = default;
        for (int i = firstItem; i < costs.Length; i++)
        {
            var type = costs[i].ItemType;
            int maxStack = ItemRegistry.GetMaxStack(registeredItems, type);
            if (maxStack <= 0) return false;
            allTypes.Set((int)type, true);
            needs.Add(new RefundNeed
            {
                Type = type, Remaining = i == firstItem ? firstQuantity : costs[i].Quantity, MaxStack = maxStack
            });
        }

        using var emptySlots = new NativeList<ItemMask>(Allocator.Temp);
        int unrestricted = 0;
        foreach (var destination in destinations)
        {
            Entity storage = destination.Key;
            if (!DroneSchedulingUtility.IsStorage(manager, storage) || manager.HasComponent<PreparingStationDemolition>(storage))
                continue;

            var read = StationStorageUtility.StorageReadContext.Create(manager, storage);
            var reservations = manager.HasBuffer<DroneStationReservedSlotElement>(storage)
                ? manager.GetBuffer<DroneStationReservedSlotElement>(storage, true) : default;
            var filter = manager.HasComponent<StorageFilter>(storage) ? manager.GetComponentData<StorageFilter>(storage) : default;
            int general = GeneralSlotCount(ref read);
            var remaining = needs.AsArray();
            for (int slot = 0; slot < general; slot++)
            {
                bool typed = HasAssignedType(ref read, reservations, slot);
                ItemMask accepts = default;
                for (int n = 0; n < remaining.Length; n++)
                {
                    var need = remaining[n];
                    if (!destination.Value.IsSet((int)need.Type) || !filter.IsItemAllowed(need.Type)) continue;
                    int free = read.FreeQuantity(need.Type, slot, need.MaxStack);
                    if (free <= 0) continue;
                    if (typed)
                    {
                        need.Remaining = math.max(0, need.Remaining - free);
                        remaining[n] = need;
                    }
                    else
                    {
                        accepts.Set((int)need.Type, true);
                    }
                }
                if (!accepts.IsEmpty)
                {
                    emptySlots.Add(accepts);
                    if (accepts.Equals(allTypes)) unrestricted++;
                }
            }
            if (SlotsNeeded(needs) <= unrestricted) return true;
        }

        if (SlotsNeeded(needs) > emptySlots.Length) return false;
        var choices = emptySlots.AsArray();
        using var owners = new NativeArray<ItemIndex>(choices.Length, Allocator.Temp);
        foreach (var need in needs)
        {
            long slots = ((long)need.Remaining + need.MaxStack - 1) / need.MaxStack;
            for (long n = 0; n < slots; n++)
            {
                ItemMask visited = default;
                if (!DroneDemolitionUtility.TryMatchRefundUnit(need.Type, choices, owners, ref visited)) return false;
            }
        }
        return true;
    }

    private static long SlotsNeeded(NativeList<RefundNeed> needs)
    {
        long slots = 0;
        foreach (var need in needs)
        {
            slots += ((long)need.Remaining + need.MaxStack - 1) / need.MaxStack;
        }
        return slots;
    }

    // 환급 공간 검사와 실제 확보는 연료/전용 구간을 제외한 동일한 범위만 순회한다.
    private static int GeneralSlotCount(ref StationStorageUtility.StorageReadContext read)
    {
        int nonFuel = math.min(read.NonFuelSlotCount, GameConstants.MaxStorageSlots);
        return math.min(read.StoredItems.Length, nonFuel - read.DedicatedSlotCount);
    }

    private static bool HasAssignedType(ref StationStorageUtility.StorageReadContext read,
        DynamicBuffer<DroneStationReservedSlotElement> reservations, int slot)
    {
        if (read.StoredItems[slot].Quantity > 0 || read.HasInputSlots) return true;
        if (!reservations.IsCreated) return false;
        foreach (var row in reservations)
        {
            if (row.SlotIndex == slot && row.TransportWorker != Entity.Null) return true;
        }
        return false;
    }

    internal static bool TryReserveRefund(EntityManager manager, Entity storage, Entity registry, Entity task,
        Entity worker, ItemIndex type, int quantity, out int quantityWithoutLastEmptySlot) =>
        TryReserve(manager, storage, registry, task, worker, type, quantity, true, out quantityWithoutLastEmptySlot);

    private static bool TryReserve(EntityManager manager, Entity storage, Entity registry, Entity task,
        Entity worker, ItemIndex type, int quantity, bool matchingStacksFirst, out int quantityWithoutLastEmptySlot)
    {
        quantityWithoutLastEmptySlot = 0;
        if (!manager.HasBuffer<DroneStationReservedSlotElement>(storage) || !manager.HasBuffer<ItemConfigElement>(registry)) return false;
        if (quantity <= 0 || !DroneSchedulingUtility.IsStorage(manager, storage)) return false;
        if (manager.HasComponent<PreparingStationDemolition>(storage) ||
            (manager.HasComponent<StorageFilter>(storage) && !manager.GetComponentData<StorageFilter>(storage).IsItemAllowed(type)))
            return false;

        var reservations = manager.GetBuffer<DroneStationReservedSlotElement>(storage);
        var read = StationStorageUtility.StorageReadContext.Create(manager, storage);
        int max = ItemRegistry.GetMaxStack(manager.GetBuffer<ItemConfigElement>(registry, true), type);
        int general = GeneralSlotCount(ref read);
        int initialRows = reservations.Length;
        int remaining = quantity;
        int passes = matchingStacksFirst ? 2 : 1;
        for (int pass = 0; pass < passes && remaining > 0; pass++)
        {
            for (int slot = 0; slot < general && remaining > 0; slot++)
            {
                if (matchingStacksFirst && HasAssignedType(ref read, reservations, slot) != (pass == 0)) continue;
                int amount = math.min(remaining, read.FreeQuantity(type, slot, max));
                if (amount <= 0) continue;
                if (pass == 1) quantityWithoutLastEmptySlot = quantity - remaining;
                reservations.Add(new DroneStationReservedSlotElement
                {
                    Task = task, SlotIndex = slot, TransportWorker = worker, ItemType = type, Quantity = amount,
                    MemberIndex = -1
                });
                remaining -= amount;
            }
        }
        if (remaining == 0) return true;
        reservations.ResizeUninitialized(initialRows);
        return false;
    }

    internal static bool TryReserveTransport(EntityManager manager, Entity registry,
        in DroneTaskCandidateDecisionElement candidate, int quantity)
    {
        var flightReads = new DroneDemolitionUtility.RefundFlightReadContext();
        try
        {
            return TryReserveTransport(manager, registry, candidate, quantity, ref flightReads);
        }
        finally
        {
            flightReads.Dispose();
        }
    }

    internal static bool TryReserveTransport(EntityManager manager, Entity registry,
        in DroneTaskCandidateDecisionElement candidate, int quantity, ref DroneDemolitionUtility.RefundFlightReadContext flightReads)
    {
        Entity destination = candidate.Destination;
        if (!TryReserve(manager, destination, registry, candidate.Task, candidate.Worker, candidate.ItemType, quantity, false, out _))
            return false;
        if (!manager.HasComponent<DroneStation>(destination)) return true;

        // 정거장의 경유 충전 자격은 수납 여유와 별도로 확인한다. 경로가 무효라면 확보한 슬롯을 반환한다.
        flightReads.RefreshDockAvailability(manager, destination);
        if (DroneDemolitionUtility.CanReachRefundStorage(manager, candidate.Worker, candidate.Source, destination, ref flightReads))
            return true;

        ResizeClaim(manager, destination, candidate.Worker, 0);
        flightReads.RefreshDockAvailability(manager, destination);
        return false;
    }

    internal static bool CheckPickupRouteWithTemporarySlotClaim(EntityManager manager, Entity registry, in DroneLogisticsTask task,
        in DroneTaskCandidateDecisionElement candidate, int quantity, ref DroneDemolitionUtility.RefundFlightReadContext flightReads)
    {
        Entity destination = candidate.Destination;
        if (task.DemolitionRoot == Entity.Null || !manager.HasComponent<DroneStation>(destination))
            return true;
        if (!TryReserve(manager, destination, registry, candidate.Task, candidate.Worker, candidate.ItemType, quantity, false, out _))
            return false;

        // 집결 우선순위 검사에서는 수납과 정박 경로만 확인하고 임시 확보분은 반드시 반환한다.
        try
        {
            flightReads.RefreshDockAvailability(manager, destination);
            return DroneDemolitionUtility.CanReachRefundStorage(manager, candidate.Worker, candidate.Source, destination, ref flightReads);
        }
        finally
        {
            ResizeClaim(manager, destination, candidate.Worker, 0);
            flightReads.RefreshDockAvailability(manager, destination);
        }
    }

    internal static int AvailableTransportSpace(EntityManager manager, Entity storage, ItemIndex type,
        Entity registry, int wanted, Entity assignment = default) =>
        manager.HasComponent<PreparingStationDemolition>(storage) ? 0 :
            DroneSchedulingUtility.CountStorageSpace(manager, storage, type, registry, wanted,
                generalOnly: true, deliveryAssignment: assignment);

    // 공개 직전에는 각 승인 행의 몫만 줄인다. 비게 된 다른 칸으로 옮기거나 사라진 행을 복원하지 않는다.
    internal static int TrimPickupClaim(EntityManager manager, Entity registry,
        in DroneTaskCandidateDecisionElement candidate, int maximum, ref DroneDemolitionUtility.RefundFlightReadContext flights)
    {
        Entity storage = candidate.Destination;
        if (!manager.HasBuffer<DroneStationReservedSlotElement>(storage)) return 0;
        var claims = manager.GetBuffer<DroneStationReservedSlotElement>(storage);
        var read = StationStorageUtility.StorageReadContext.Create(manager, storage);
        int kept = 0;
        if (maximum > 0 && !manager.HasComponent<PreparingStationDemolition>(storage) &&
            read.TryGetLimits(candidate.ItemType, registry, candidate.DestinationArea, out int slots, out int stack))
        {
            int limit = math.min(slots, GeneralSlotCount(ref read));
            for (int i = 0; i < claims.Length; i++)
            {
                var row = claims[i];
                if (row.TransportWorker != candidate.Worker || row.Task != candidate.Task) continue;
                int free = row.ItemType == candidate.ItemType && (uint)row.SlotIndex < (uint)limit
                    ? read.FreeQuantity(row.ItemType, row.SlotIndex, stack, candidate.Worker, candidate.DestinationArea) : 0;
                row.Quantity = math.min(row.Quantity, math.min(maximum - kept, free));
                if (row.Quantity <= 0) claims.RemoveAt(i--);
                else
                {
                    claims[i] = row;
                    kept += row.Quantity;
                }
            }
        }
        if (kept == 0) ResizeClaim(claims, candidate.Worker, 0, candidate.Task);
        if (manager.HasComponent<DroneStation>(storage))
        {
            flights.RefreshDockAvailability(manager, storage);
            if (kept > 0 && !DroneDemolitionUtility.CanReachRefundStorage(manager, candidate.Worker, candidate.Source, storage, ref flights))
            {
                ResizeClaim(claims, candidate.Worker, 0, candidate.Task);
                flights.RefreshDockAvailability(manager, storage);
                return 0;
            }
        }
        return kept;
    }

    internal static void ResizeClaim(EntityManager manager, Entity storage, Entity worker, int quantity)
    {
        if (worker == Entity.Null || !manager.HasBuffer<DroneStationReservedSlotElement>(storage)) return;
        ResizeClaim(manager.GetBuffer<DroneStationReservedSlotElement>(storage), worker, quantity);
    }

    internal static void ResizeClaim(DynamicBuffer<DroneStationReservedSlotElement> reservations,
        Entity worker, int quantity, Entity task = default)
    {
        for (int i = 0; i < reservations.Length; i++)
        {
            var row = reservations[i];
            if (row.TransportWorker != worker || (task != Entity.Null && row.Task != task)) continue;
            row.Quantity = math.min(quantity, row.Quantity);
            quantity -= row.Quantity;
            if (row.Quantity == 0) reservations.RemoveAt(i--);
            else reservations[i] = row;
        }
    }

    internal static void Consume(EntityManager manager, Entity storage, Entity worker, int slot, int quantity)
    {
        if (worker == Entity.Null || !manager.HasBuffer<DroneStationReservedSlotElement>(storage)) return;
        var reservations = manager.GetBuffer<DroneStationReservedSlotElement>(storage);
        for (int i = 0; i < reservations.Length; i++)
        {
            var row = reservations[i];
            if (row.TransportWorker != worker || row.SlotIndex != slot) continue;
            row.Quantity -= quantity;
            if (row.Quantity <= 0) reservations.RemoveAt(i);
            else reservations[i] = row;
            return;
        }
    }

    internal static int Quantity(EntityManager manager, Entity storage, Entity worker)
    {
        if (worker == Entity.Null || !manager.HasBuffer<DroneStationReservedSlotElement>(storage)) return 0;
        int quantity = 0;
        foreach (var row in manager.GetBuffer<DroneStationReservedSlotElement>(storage, true))
            if (row.TransportWorker == worker) quantity += row.Quantity;
        return quantity;
    }
}
