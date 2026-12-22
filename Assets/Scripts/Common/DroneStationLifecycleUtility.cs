using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;

internal struct DroneStationRequestRecord
{
    public Entity Entity;
    public DroneStationRequest Request;
    public DroneStationDecision Decision;
}

internal struct DroneStationSlotRange
{
    public int Start;
    public int Count;
    public int Dedicated;
}

/// <summary>접수 순서를 정하고 이미 작업이 있는 수행자를 찾는다.</summary>
internal static class DroneStationLifecycleUtility
{
    private struct RequestComparer : IComparer<DroneStationRequestRecord>
    {
        public int Compare(DroneStationRequestRecord left, DroneStationRequestRecord right)
        {
            return left.Request.Sequence.CompareTo(right.Request.Sequence);
        }
    }

    public static void ReadSortedRequests(NativeArray<Entity> entities, ComponentLookup<DroneStationRequest> requests,
        ComponentLookup<DroneStationDecision> decisions, NativeList<DroneStationRequestRecord> records)
    {
        foreach (Entity entity in entities)
        {
            records.Add(new DroneStationRequestRecord { Entity = entity, Request = requests[entity], Decision = decisions[entity] });
        }
        records.AsArray().Sort(new RequestComparer());
    }

    public static void GatherBusyWorkers(NativeArray<Entity> pendingOwners, BufferLookup<DroneTaskPendingPublicationElement> pending,
        BufferLookup<DroneTransportPendingReservationElement> transportPending,
        NativeArray<Entity> actionEntities, ComponentLookup<DroneActionReadyRequest> actions, NativeHashSet<Entity> busy)
    {
        foreach (Entity owner in pendingOwners)
        {
            foreach (var entry in pending[owner])
            {
                if (entry.Quantity > 0 || entry.PublicationQueued)
                {
                    busy.Add(entry.Candidate.Worker);
                }
            }
            if (!transportPending.TryGetBuffer(owner, out var transportEntries))
            {
                continue;
            }
            foreach (var entry in transportEntries)
            {
                // Take는 원본 확보 기록을 비운다. ECB 기록 뒤에도 수행자 연결이 공개될 때까지 Busy를 유지한다.
                if (entry.Reservation.RemainingQuantity > 0 || entry.PublicationQueued)
                {
                    busy.Add(entry.Candidate.Worker);
                }
            }
        }
        foreach (Entity entity in actionEntities)
        {
            busy.Add(actions[entity].Action.Worker);
        }
    }
}

// 정거장 출고 자격과 수납 후보가 동일한 슬롯 배치를 읽는다. 예약 원본은 변경하지 않는다.
internal struct DroneStationSlotLookup
{
    [ReadOnly] public ComponentLookup<Storage> Storages;
    [ReadOnly] public ComponentLookup<DroneStationStorage> Dedicated;
    [ReadOnly] public ComponentLookup<FuelStorageSlots> FuelSlots;
    [ReadOnly] public BufferLookup<DroneStationReservedSlotElement> Reserved;

    public int NonFuelSlotCount(Entity station)
    {
        return FuelSlots.TryGetComponent(station, out var fuel) ? fuel.Start : Storages[station].SlotCount;
    }

    // 호출 단계별 임시 슬롯에만 반영한다. 자동 전환 판단은 요청마다, 중재와 최종 적용은 각 단계마다 새로 시작한다.
    public int ReserveSlot(in DroneStationRequest request, int preferred, int maxStack,
        in BufferLookup<StorageSlotElement> items, NativeParallelHashMap<Entity, DroneStationSlotRange> ranges,
        NativeList<StorageSlotElement> slots)
    {
        Entity station = request.Station;
        if (!ranges.TryGetValue(station, out var range))
        {
            range = new DroneStationSlotRange
            {
                Start = slots.Length,
                Count = NonFuelSlotCount(station),
                Dedicated = Dedicated[station].DedicatedSlotCount
            };
            var inventory = items[station];
            for (int index = 0; index < range.Count; index++)
            {
                slots.Add(inventory[index]);
            }
            ranges.Add(station, range);
        }
        bool hasReservations = Reserved.TryGetBuffer(station, out var reservations);
        int promised = hasReservations ? DroneStationRelocationUtility.ReservedSlot(reservations, request.RelocationTask, request.RelocationMemberIndex) : -1;
        if (request.RelocationTask != Entity.Null && promised < 0) return -1;
        if (promised >= 0) preferred = promised;
        int first = preferred >= 0 ? preferred : range.Count - range.Dedicated;
        int end = preferred >= 0 ? preferred + 1 : range.Count;
        for (int candidate = first; candidate < end; candidate++)
        {
            if (!StationStorageUtility.IsDroneStorageSlot(candidate, range.Count, range.Dedicated))
                return -1;
            var slot = slots[range.Start + candidate];
            int free = StationStorageUtility.FreeDroneQuantity(slot,
                reservations, candidate, maxStack, request.RelocationTask, request.RelocationMemberIndex);
            if (free <= 0) continue;
            // 이관 Store는 이미 차감한 예약 한 개분을 사용한다. 일반 Store만 임시 점유량을 늘린다.
            if (promised < 0)
            {
                slot.ItemType = ItemTypeEnum.Drone;
                slot.Quantity++;
                slots[range.Start + candidate] = slot;
            }
            return candidate;
        }
        return -1;
    }
}
