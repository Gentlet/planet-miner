using Unity.Collections;
using Unity.Entities;

/// <summary>정거장 이주의 자격/예약 조회와 지정 드론의 슬롯 반환을 공유한다. 반환 시점과 완료 정산은 각 호출자가 소유한다.</summary>
public static class DroneStationRelocationUtility
{
    // 비행으로 소모한 전력을 충전한 뒤에만 수납할 수 있다. 현재 공급량과 일반 창고 유무는 자격과 무관하다.
    internal static EntityQuery ChargingStations(ref SystemState state)
    {
        using var query = new EntityQueryBuilder(Allocator.Temp)
            .WithAll<DroneStation, DroneStationStorage, Storage, GridPosition, BuildingFootprint>()
            .WithAll<DroneStationNetworkDecision, StorageSlotElement, DockedDroneElement, DroneStationReservedSlotElement>()
            .WithAll<DroneChargingPreparationElement, PowerSupplyResult>()
            .WithNone<Disabled, Prefab, PendingBuildingDemolition>();
        return query.Build(ref state);
    }

    /// <summary>재계획 또는 종료 소유자가 지정한 드론의 예약 행을 모두 제거한다.</summary>
    internal static void ReleaseSlots(DynamicBuffer<DroneStationReservedSlotElement> reservations, Entity task, int memberIndex)
    {
        for (int i = reservations.Length - 1; i >= 0; i--)
        {
            if (reservations[i].TransportWorker == Entity.Null && reservations[i].Task == task &&
                reservations[i].MemberIndex == memberIndex)
            {
                reservations.RemoveAt(i);
            }
        }
    }

    /// <summary>철거 준비 중 일반품과 철거 화물의 입고를 차단한다. 드론 품목은 CanReceiveCommittedDroneCargo가 기존 운송 자격을 별도로 대조한다.</summary>
    internal static bool BlocksCargoDelivery(EntityManager manager, in DroneTaskAssignment assignment)
    {
        if (!manager.HasComponent<PreparingStationDemolition>(assignment.Destination)) return false;
        return assignment.ItemType != ItemIndex.Drone ||
            manager.GetComponentData<DroneCargoState>(assignment.Worker).Origin == DroneCargoOriginEnum.DemolitionRecovery;
    }

    /// <summary>준비 전에 이미 수집한 운송만 마무리한다. 이관 대상 확정 뒤 새 드론을 추가하지 않는다.</summary>
    public static bool CanReceiveCommittedDroneCargo(EntityManager manager, Entity station, Entity assignmentEntity,
        Entity worker = default)
    {
        if (!manager.HasComponent<PreparingStationDemolition>(station)) return false;
        if (!manager.HasComponent<DroneTaskAssignment>(assignmentEntity)) return false;
        var preparation = manager.GetComponentData<PreparingStationDemolition>(station);
        if (preparation.Started) return false;
        var assignment = manager.GetComponentData<DroneTaskAssignment>(assignmentEntity);
        if (assignment.Destination != station || assignment.ItemType != ItemIndex.Drone ||
            assignment.NextAction != DroneActionKindEnum.StoreCargo || DroneSchedulingUtility.IsTerminal(assignment.State)) return false;
        if (worker != Entity.Null && assignment.Worker != worker) return false;
        if (DroneSchedulingUtility.ReadAssignmentCargoQuantity(manager, assignment) <= 0) return false;
        if (!manager.HasComponent<DroneLogisticsTask>(assignment.Task)) return false;
        var task = manager.GetComponentData<DroneLogisticsTask>(assignment.Task);
        if (task.State == DroneLogisticsTaskStateEnum.Cancelled) return false;
        if (preparation.Task == Entity.Null) return true;
        if (!manager.HasComponent<DroneLogisticsTask>(preparation.Task)) return false;
        return task.CreationSequence < manager.GetComponentData<DroneLogisticsTask>(preparation.Task).CreationSequence;
    }

    public static int ReservedSlot(EntityManager manager, Entity station, Entity task, int memberIndex)
    {
        if (!manager.HasBuffer<DroneStationReservedSlotElement>(station)) return -1;
        return ReservedSlot(manager.GetBuffer<DroneStationReservedSlotElement>(station, true), task, memberIndex);
    }

    public static int ReservedSlot(BufferLookup<DroneStationReservedSlotElement> reservations, Entity station, Entity task, int memberIndex)
    {
        if (!reservations.TryGetBuffer(station, out var buffer))
        {
            return -1;
        }
        return ReservedSlot(buffer, task, memberIndex);
    }

    internal static int CountReservedDrones(DynamicBuffer<DroneStationReservedSlotElement> reservations, int slot)
    {
        int count = 0;
        foreach (var row in reservations)
        {
            if (row.TransportWorker == Entity.Null && row.SlotIndex == slot) count++;
        }
        return count;
    }

    internal static int ReservedSlot(DynamicBuffer<DroneStationReservedSlotElement> reservations, Entity task, int memberIndex)
    {
        foreach (var row in reservations)
        {
            if (task != Entity.Null && row.TransportWorker == Entity.Null && row.Task == task && row.MemberIndex == memberIndex)
                return row.SlotIndex;
        }
        return -1;
    }

    public static bool IsComplete(EntityManager manager, Entity station)
    {
        if (!manager.HasComponent<PreparingStationDemolition>(station)) return false;
        var preparation = manager.GetComponentData<PreparingStationDemolition>(station);
        if (!preparation.Started || preparation.CompletedCount != preparation.TotalCount) return false;
        if (manager.HasBuffer<DockedDroneElement>(station) && !manager.GetBuffer<DockedDroneElement>(station, true).IsEmpty) return false;
        if (manager.HasBuffer<DroneStationReservedSlotElement>(station) && !manager.GetBuffer<DroneStationReservedSlotElement>(station, true).IsEmpty) return false;
        foreach (var item in manager.GetBuffer<StorageSlotElement>(station, true))
        {
            if (item.ItemType == ItemIndex.Drone) return false;
        }
        if (manager.HasBuffer<DroneStationRelocationMemberElement>(preparation.Task))
        {
            foreach (var member in manager.GetBuffer<DroneStationRelocationMemberElement>(preparation.Task, true))
                if (!member.Finished) return false;
        }
        return true;
    }

    public static bool IsStationDemolition(EntityManager manager, in DroneLogisticsTask task) =>
        task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition &&
        (task.RecoveryReason == DroneRecoveryReasonEnum.StationDemolition ||
         manager.HasComponent<PreparingStationDemolition>(task.Target));

    // 취소/원본 삭제 후에도 실은 재고의 반출 작업은 남는다. 새 수집은 추가로 현 철거의 소유권을 검사한다.
    internal static bool IsStationRecovery(EntityManager manager, in DroneLogisticsTask task) =>
        task.Kind == DroneLogisticsTaskKindEnum.StorageExport &&
        task.Purpose == DroneTransportPurposeEnum.DemolitionRecovery && task.DemolitionRoot != Entity.Null &&
        (manager.HasComponent<DroneStation>(task.Target) ||
         (task.RecoveryReason == DroneRecoveryReasonEnum.StationDemolition && !manager.Exists(task.Target)));

    internal static bool CanUseOtherNetworks(EntityManager manager, in DroneLogisticsTask task) =>
        IsStationDemolition(manager, task) ||
        (IsStationRecovery(manager, task) && manager.HasComponent<PreparingStationDemolition>(task.Target) &&
         manager.GetComponentData<PreparingStationDemolition>(task.Target).Task == task.DemolitionRoot);

    public static bool ShouldStopUnstartedRelocation(EntityManager manager, in DroneStationRelocationMemberElement relocation, Entity candidates)
    {
        if (!manager.HasComponent<DroneLogisticsTask>(relocation.Task)) return true;
        var task = manager.GetComponentData<DroneLogisticsTask>(relocation.Task);
        return task.State == DroneLogisticsTaskStateEnum.Cancelled || task.State == DroneLogisticsTaskStateEnum.Closed ||
            DroneTaskRequestDecisionUtility.IsCancellationPlanned(manager, candidates, relocation.Task);
    }
}
