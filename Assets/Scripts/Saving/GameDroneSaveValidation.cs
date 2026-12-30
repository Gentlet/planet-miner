using System.Collections.Generic;
using System.IO;
using Unity.Collections;
using Unity.Entities;

/// <summary>저장 캡처 전과 복원 World 공개 전에 배정/화물, 정박 소유권과 예약 수량을 확인한다.</summary>
internal static class GameDroneSaveValidation
{
    public static void Validate(EntityManager manager)
    {
        ValidateWorkers(manager);
        ValidateDockOwnership(manager);
        ValidateStorageClaims(manager);
        ValidateRelocationRequests(manager);
        ValidateReservations(manager);
        ValidateTasks(manager);
    }

    private static void ValidateWorkers(EntityManager manager)
    {
        using var workers = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<DroneWorker>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        using var entities = workers.ToEntityArray(Allocator.Temp);
        using var batteries = manager.CreateEntityQuery(typeof(DroneBatteryConfig));
        using var capacities = manager.CreateEntityQuery(typeof(DroneCapacityState));
        float maximum = batteries.GetSingleton<DroneBatteryConfig>().MaximumCharge;
        int capacity = capacities.GetSingleton<DroneCapacityState>().CarryingCapacity;
        foreach (Entity entity in entities)
        {
            var battery = manager.GetComponentData<DroneBatteryState>(entity);
            var cargo = manager.GetComponentData<DroneCargoState>(entity);
            if (!DroneBatteryUtility.IsValid(battery, maximum) ||
                cargo.Quantity < 0 || cargo.Quantity > capacity ||
                (cargo.Quantity > 0 && (cargo.ItemType == ItemIndex.None || cargo.Origin == DroneCargoOriginEnum.None)) ||
                (cargo.Quantity == 0 && cargo.ItemType != ItemIndex.None))
            {
                throw new InvalidDataException("드론의 배터리 또는 화물 수량이 유효하지 않습니다.");
            }
            Entity assignment = manager.GetComponentData<DroneWorkerAssignment>(entity).Assignment;
            if (assignment != Entity.Null &&
                (!manager.HasComponent<DroneTaskAssignment>(assignment) ||
                 manager.GetComponentData<DroneTaskAssignment>(assignment).Worker != entity))
            {
                throw new InvalidDataException("드론과 활성 배정의 연결이 일치하지 않습니다.");
            }
            if (!manager.HasComponent<DroneStationRelocation>(entity)) continue;
            // 명부 확정 시 일반 배정과 화물이 없어야 한다. 이관 중에는 일반 배정을 받아 화물을 내릴 수 없다.
            if (assignment != Entity.Null || cargo.Quantity != 0 || cargo.Origin != DroneCargoOriginEnum.None)
            {
                throw new InvalidDataException("이관 중인 드론에 일반 배정 또는 화물이 남아 있습니다.");
            }
            if (!HasRelocationOwner(manager, entity, manager.GetComponentData<DroneStationRelocation>(entity)))
            {
                throw new InvalidDataException("드론 이관 요청 또는 멤버에 등록되지 않은 기체가 있습니다.");
            }
        }
    }

    private static bool HasRelocationOwner(EntityManager manager, Entity drone, in DroneStationRelocation relocation)
    {
        if (!manager.HasBuffer<DroneStationRelocationMemberElement>(relocation.Task)) return false;
        var roster = manager.GetBuffer<DroneStationRelocationMemberElement>(relocation.Task, true);
        if ((uint)relocation.MemberIndex >= (uint)roster.Length) return false;
        var member = roster[relocation.MemberIndex];
        if (member.Finished) return false;
        if (member.Drone != Entity.Null) return member.Drone == drone;
        // 출고 결과를 소비하기 전 한 틱 동안 새 기체는 결과에만 기록된다.
        if (!manager.HasComponent<DroneStationResult>(member.Request)) return false;
        var result = manager.GetComponentData<DroneStationResult>(member.Request);
        return result.Operation == DroneStationOperation.ActivateStored &&
            result.Status == DroneStationRequestStatus.Applied && result.Drone == drone;
    }

    private static void ValidateDockOwnership(EntityManager manager)
    {
        using var stations = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<DockedDroneElement>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        using var stationEntities = stations.ToEntityArray(Allocator.Temp);
        var registeredWorkers = new HashSet<Entity>();
        foreach (Entity station in stationEntities)
        {
            var docks = manager.GetBuffer<DockedDroneElement>(station, true);
            if (docks.IsEmpty)
            {
                continue;
            }
            if (!manager.HasComponent<DroneStation>(station) || !manager.HasComponent<DroneStationStorage>(station) ||
                !manager.HasComponent<Storage>(station) || !manager.HasBuffer<StorageSlotElement>(station))
            {
                throw new InvalidDataException("정박 기록에 유효한 정거장 보관 슬롯이 없습니다.");
            }
            foreach (var entry in docks)
            {
                if (!registeredWorkers.Add(entry.Drone))
                {
                    throw new InvalidDataException("드론이 둘 이상의 정박 관계에 등록되어 있습니다.");
                }
                if (!StationStorageUtility.MatchesDockedWorker(manager, station, entry.Drone))
                {
                    throw new InvalidDataException("정거장과 드론의 정박 관계가 일치하지 않습니다.");
                }
                if (entry.SlotIndex != -1 || manager.GetComponentData<DroneDocked>(entry.Drone).SlotIndex != -1)
                {
                    throw new InvalidDataException("정박 기록에는 수납 슬롯을 지정할 수 없습니다.");
                }
            }
        }
        using var dockedWorkers = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<DroneDocked>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        using var workers = dockedWorkers.ToEntityArray(Allocator.Temp);
        foreach (Entity worker in workers)
        {
            if (!registeredWorkers.Contains(worker))
            {
                throw new InvalidDataException("정박한 드론이 정거장에 등록되어 있지 않습니다.");
            }
        }
    }

    private static void ValidateStorageClaims(EntityManager manager)
    {
        using var query = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<DroneStationReservedSlotElement>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        if (query.IsEmptyIgnoreFilter)
        {
            return;
        }
        using var registry = manager.CreateEntityQuery(typeof(ItemRegistry), typeof(ItemConfigElement));
        DynamicBuffer<ItemConfigElement> items = default;
        using var owners = query.ToEntityArray(Allocator.Temp);
        foreach (var owner in owners)
        {
            if (manager.GetBuffer<DroneStationReservedSlotElement>(owner, true).IsEmpty)
            {
                continue;
            }
            if (!items.IsCreated && !registry.TryGetSingletonBuffer(out items, true))
            {
                throw new InvalidDataException("드론 슬롯 예약을 검증할 품목 설정이 없습니다.");
            }
            if (!DroneDemolitionStorageUtility.HasValidReservations(manager, owner, items))
            {
                throw new InvalidDataException("드론 이관 또는 철거 화물의 슬롯 예약이 유효하지 않습니다.");
            }
        }
    }

    private static void ValidateRelocationRequests(EntityManager manager)
    {
        // 명부를 순회할 때 보이지 않는 일반/자동 요청이 이관 예약을 사용할 수 없어야 한다.
        using var ordinary = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<DroneStationRequest>() },
            None = new[] { ComponentType.ReadOnly<DroneStationRelocationRequest>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        using var pending = ordinary.ToComponentDataArray<DroneStationRequest>(Allocator.Temp);
        foreach (var request in pending)
        {
            if (request.RelocationTask != Entity.Null)
                throw new InvalidDataException("일반 정거장 요청에 이관 작업이 지정되어 있습니다.");
        }
        using var query = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<DroneStationRelocationMemberElement>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        using var tasks = query.ToEntityArray(Allocator.Temp);
        using var requests = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<DroneStationRelocationRequest>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        var claimed = new HashSet<Entity>();
        var requiredStock = new Dictionary<(Entity Station, int Slot), long>();
        foreach (var task in tasks)
        {
            var roster = manager.GetBuffer<DroneStationRelocationMemberElement>(task, true);
            for (int i = 0; i < roster.Length; i++)
            {
                var member = roster[i];
                if (member.Finished && member.Request == Entity.Null) continue;
                // 결과는 다음 Decision에서 한 번만 소비한다. 다른 멤버와 공유하면 나머지 예약은 정산되지 않는다.
                if (member.Finished) throw new InvalidDataException($"완료한 멤버 {i}에 드론 이관 요청이 남았습니다.");
                if (member.Task != task) throw new InvalidDataException($"드론 이관 요청의 멤버 {i}가 다른 작업에 속합니다.");
                if (member.Stage <= DroneStationRelocationStageEnum.None || member.Stage >= DroneStationRelocationStageEnum.Count)
                    throw new InvalidDataException($"드론 이관 요청의 멤버 {i} 단계가 잘못되었습니다. {member.Stage}");
                if (member.Request != Entity.Null && !claimed.Add(member.Request))
                    throw new InvalidDataException($"드론 이관 요청 {member.Request}을 여러 멤버가 공유합니다.");
                ValidateRelocationRequest(manager, member, i, requiredStock);
            }
        }
        if (requests.CalculateEntityCount() != claimed.Count)
        {
            throw new InvalidDataException("담당 멤버가 없는 드론 이관 요청이 있습니다.");
        }
        // 같은 칸을 쓰는 미출고 수량과 수납 성공 수량은 각각 실물 한 기가 필요하다.
        foreach (var pair in requiredStock)
        {
            var (station, slot) = pair.Key;
            if (!manager.HasComponent<DroneStation>(station) || !manager.HasBuffer<StorageSlotElement>(station))
            {
                throw new InvalidDataException("드론 이관에 필요한 정거장 창고가 없습니다.");
            }
            var slots = manager.GetBuffer<StorageSlotElement>(station, true);
            if ((uint)slot >= (uint)slots.Length ||
                !StationStorageUtility.IsDroneStorageSlot(slot, StationStorageUtility.NonFuelSlotCount(manager, station, slots.Length),
                    StationStorageUtility.ReadDedicatedCount(manager, station)) ||
                slots[slot].Quantity < pair.Value || (pair.Value > 0 && slots[slot].ItemType != ItemIndex.Drone))
            {
                throw new InvalidDataException("드론 이관에 필요한 전용 슬롯 재고가 부족합니다.");
            }
        }
        ValidateStationPreparations(manager, requiredStock);
    }

    private static void ValidateRelocationRequest(EntityManager manager, DroneStationRelocationMemberElement member,
        int index, Dictionary<(Entity Station, int Slot), long> requiredStock)
    {
        Entity owner = member.Request;
        InvalidDataException Invalid(string reason) =>
            new($"드론 이관 요청 {owner}, 작업 {member.Task}, 멤버 {index} ({member.Stage}) 검사 실패. {reason}");

        bool waiting = member.Stage == DroneStationRelocationStageEnum.WaitingForActivation;
        bool stock = waiting && member.Drone == Entity.Null;
        if (member.Stage == DroneStationRelocationStageEnum.Charging && !member.DepartureCommitted)
            throw Invalid("출발이 확정되지 않은 기체가 충전 단계에 있습니다.");
        if (waiting)
        {
            if (member.HasDeparted) throw Invalid("출고 대기 중인 기체에 출발 기록이 있습니다.");
            if (stock ? member.SourceSlotIndex < 0 : member.SourceSlotIndex != -1)
                throw Invalid($"출고 방식과 원본 슬롯 {member.SourceSlotIndex}이 일치하지 않습니다.");
            if (!manager.HasComponent<DroneLogisticsTask>(member.Task)) throw Invalid("철거 작업이 없습니다.");
            if (manager.GetComponentData<DroneLogisticsTask>(member.Task).Target != member.Source)
                throw Invalid("철거 대상과 원본 정거장이 다릅니다.");
        }
        bool hasResult = manager.HasComponent<DroneStationResult>(owner);
        var result = hasResult ? manager.GetComponentData<DroneStationResult>(owner) : default;
        bool applied = hasResult && result.Status == DroneStationRequestStatus.Applied;
        if (stock)
        {
            // 출고 성공 시 원본 슬롯은 차감됐지만 전용 칸인지 확인한다. 대기/실패 시에는 재고도 필요하다.
            var source = (member.Source, member.SourceSlotIndex);
            requiredStock.TryGetValue(source, out long count);
            requiredStock[source] = applied ? count : count + 1;
        }
        if (owner == Entity.Null)
        {
            if (stock) return;
            if (!MatchesRelocationWorker(manager, member.Drone, member.Task, index))
                throw Invalid("명부의 기체와 이관 작업 또는 멤버 번호가 다릅니다.");
            if (waiting && manager.Exists(member.Source) && !StationStorageUtility.MatchesDockedWorker(manager, member.Source, member.Drone))
                throw Invalid("출고 대기 기체가 원본 정거장에 정박하지 않았습니다.");
            if (member.Stage == DroneStationRelocationStageEnum.Travelling && manager.HasComponent<DroneDocked>(member.Drone))
                throw Invalid("비행 중인 기체에 정박 기록이 있습니다.");
            return;
        }
        if (!manager.HasComponent<DroneStationRelocationRequest>(owner)) throw Invalid("이관 요청 표식이 없습니다.");
        if (manager.HasComponent<DroneAutomaticStationRequest>(owner)) throw Invalid("자동 정거장 요청 표식이 함께 있습니다.");
        bool pending = manager.HasComponent<DroneStationRequest>(owner);
        if (pending == hasResult) throw Invalid(pending ? "요청과 결과가 함께 있습니다." : "요청과 결과가 모두 없습니다.");
        if (pending)
        {
            // 비활성 요청은 Lifecycle 조회에서 빠져 다음 Decision이 결과를 받을 수 없다.
            if (manager.HasComponent<Disabled>(owner)) throw Invalid("미처리 요청이 비활성 상태입니다.");
            var request = manager.GetComponentData<DroneStationRequest>(owner);
            if (request.RelocationTask != member.Task) throw Invalid("요청의 작업이 다릅니다.");
            if (request.RelocationMemberIndex != index) throw Invalid("요청의 멤버 번호가 다릅니다.");
            if (request.Drone != member.Drone) throw Invalid("요청의 기체가 다릅니다.");
            if (request.Operation == DroneStationOperation.ActivateStored)
            {
                if (!stock) throw Invalid("보관 기체 출고 요청에 해당하는 재고 멤버가 아닙니다.");
                if (request.Station != member.Source) throw Invalid("출고 요청의 원본 정거장이 다릅니다.");
                if (request.SourceSlotIndex != member.SourceSlotIndex) throw Invalid("출고 요청의 원본 슬롯이 다릅니다.");
                return;
            }
            if (!MatchesRelocationWorker(manager, request.Drone, member.Task, index))
                throw Invalid("요청 기체의 이관 소유권이 다릅니다.");
            if (!MatchesStationTransition(manager, member, request.Operation, request.Station, resultStatus: null))
                throw Invalid($"{request.Operation} 요청의 단계 또는 정박 상태가 정거장 {request.Station}과 맞지 않습니다.");
            return;
        }
        // 출고 직후에는 원본 멤버가 아직 새 기체를 모른다. 반대로 수납 직후에는 같은 삭제 참조가 남는다.
        if (result.Status > DroneStationRequestStatus.Duplicate) throw Invalid($"알 수 없는 결과 상태입니다. {result.Status}");
        if (result.Station == Entity.Null) throw Invalid("결과에 정거장이 없습니다.");
        if (result.Operation == DroneStationOperation.ActivateStored)
        {
            if (!stock) throw Invalid("보관 기체 출고 결과에 해당하는 재고 멤버가 아닙니다.");
            if (result.Station != member.Source) throw Invalid("출고 결과의 원본 정거장이 다릅니다.");
            if (!applied && result.Drone != Entity.Null) throw Invalid("실패한 출고 결과에 기체가 있습니다.");
            if ((applied || result.SlotIndex != -1) && result.SlotIndex != member.SourceSlotIndex)
                throw Invalid("출고 결과의 원본 슬롯이 다릅니다.");
            if (!applied) return;
            if (!MatchesRelocationWorker(manager, result.Drone, member.Task, index))
                throw Invalid("출고된 기체의 이관 소유권이 다릅니다.");
            if (manager.HasComponent<DroneDocked>(result.Drone)) throw Invalid("출고된 기체에 정박 기록이 있습니다.");
            return;
        }
        if (result.Drone == Entity.Null || result.Drone != member.Drone) throw Invalid("결과의 기체가 없거나 명부와 다릅니다.");
        if (applied && result.Operation == DroneStationOperation.Store)
        {
            if (member.Stage != DroneStationRelocationStageEnum.Charging) throw Invalid("충전 단계가 아닌 멤버에 수납 성공 결과가 있습니다.");
            if (result.Station != member.Destination) throw Invalid("수납 정거장이 목적지와 다릅니다.");
            if (result.SlotIndex != member.SlotIndex) throw Invalid("수납 슬롯이 예약과 다릅니다.");
            if (manager.Exists(result.Drone)) throw Invalid("수납한 기체가 남아 있습니다.");
            if (DroneStationRelocationUtility.ReservedSlot(manager, result.Station, member.Task, index) != -1)
                throw Invalid("수납 완료 후 슬롯 예약이 남아 있습니다.");
            AddQuantity(requiredStock, (result.Station, result.SlotIndex), 1);
            return;
        }
        if (result.Operation != DroneStationOperation.Store && result.SlotIndex != -1)
            throw Invalid("수납 이외의 기체 전환 결과에 슬롯이 있습니다.");
        if (!MatchesRelocationWorker(manager, result.Drone, member.Task, index))
            throw Invalid("결과 기체의 이관 소유권이 다릅니다.");
        if (!MatchesStationTransition(manager, member, result.Operation, result.Station, result.Status))
            throw Invalid($"{result.Operation} 결과({result.Status})의 단계 또는 정박 상태가 정거장 {result.Station}과 맞지 않습니다.");
    }

    // 대기 및 실패는 전환 전 상태를 유지한다. 경유지 자체가 사라진 경우만 같은 EndSimulation에 정박을 해제한다.
    private static bool MatchesStationTransition(EntityManager manager, in DroneStationRelocationMemberElement member,
        DroneStationOperation operation, Entity station, DroneStationRequestStatus? resultStatus)
    {
        if (station == Entity.Null) return false;
        bool applied = resultStatus == DroneStationRequestStatus.Applied;
        bool docked = manager.HasComponent<DroneDocked>(member.Drone);
        switch (operation)
        {
            case DroneStationOperation.Store:
                if (member.Stage != DroneStationRelocationStageEnum.Charging || station != member.Destination) return false;
                break;
            case DroneStationOperation.Dock:
                // 같은 위치로 반올림된 목표에서 이동 없이 정박에 실패할 수 있다. 실패한 요청은 충전으로 전환되지 않는다.
                bool failed = resultStatus.HasValue && !applied;
                return member.Stage == DroneStationRelocationStageEnum.Travelling && (member.DepartureCommitted || failed) &&
                    (applied ? StationStorageUtility.MatchesDockedWorker(manager, station, member.Drone) : !docked);
            case DroneStationOperation.Activate:
                if (member.Stage is not (DroneStationRelocationStageEnum.WaitingForActivation or DroneStationRelocationStageEnum.Charging))
                    return false;
                if (member.Stage == DroneStationRelocationStageEnum.WaitingForActivation && station != member.Source) return false;
                if (applied) return !docked;
                break;
            default:
                return false;
        }
        return manager.Exists(station) ? StationStorageUtility.MatchesDockedWorker(manager, station, member.Drone) : !docked;
    }

    private static bool MatchesRelocationWorker(EntityManager manager, Entity worker, Entity task, int index)
    {
        if (!manager.HasComponent<DroneWorker>(worker) || !manager.HasComponent<DroneStationRelocation>(worker)) return false;
        var relocation = manager.GetComponentData<DroneStationRelocation>(worker);
        return relocation.Task == task && relocation.MemberIndex == index;
    }

    private static void ValidateReservations(EntityManager manager)
    {
        var siteTotals = new Dictionary<(Entity, ItemIndex), long>();
        var transportTotals = new Dictionary<Entity, long>();
        using (var query = manager.CreateEntityQuery(typeof(ConstructionSupplyReservation)))
        using (var assigned = query.ToComponentDataArray<ConstructionSupplyReservation>(Allocator.Temp))
        {
            foreach (var reservation in assigned)
            {
                AddQuantity(siteTotals, (reservation.Site, reservation.ItemType), reservation.RemainingQuantity);
            }
        }
        using (var query = manager.CreateEntityQuery(typeof(DroneTransportReservation)))
        using (var assigned = query.ToComponentDataArray<DroneTransportReservation>(Allocator.Temp))
        {
            foreach (var reservation in assigned)
            {
                AddQuantity(transportTotals, reservation.Task, reservation.RemainingQuantity);
            }
        }
        using (var scheduler = manager.CreateEntityQuery(typeof(DroneTaskPendingPublicationElement), typeof(DroneTransportPendingReservationElement)))
        {
            Entity owner = scheduler.GetSingletonEntity();
            foreach (var pending in manager.GetBuffer<DroneTaskPendingPublicationElement>(owner, true))
            {
                if (!pending.PublicationQueued)
                {
                    AddQuantity(siteTotals, (pending.Candidate.Destination, pending.Candidate.ItemType), pending.CommittedQuantity);
                }
            }
            foreach (var pending in manager.GetBuffer<DroneTransportPendingReservationElement>(owner, true))
            {
                AddQuantity(transportTotals, pending.Reservation.Task, pending.Reservation.RemainingQuantity);
            }
        }
        ValidateConstructionReservations(manager, siteTotals);
        ValidateTransportReservations(manager, transportTotals);
    }

    private static void ValidateConstructionReservations(EntityManager manager, Dictionary<(Entity, ItemIndex), long> totals)
    {
        using var query = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<ConstructionMaterialRequirementElement>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        using var sites = query.ToEntityArray(Allocator.Temp);
        foreach (Entity site in sites)
        {
            foreach (var material in manager.GetBuffer<ConstructionMaterialRequirementElement>(site, true))
            {
                var key = (site, material.ItemType);
                totals.TryGetValue(key, out long total);
                if (material.ReservedQuantity != total)
                {
                    throw new InvalidDataException("공사 현장의 공급 예약 합계가 개별 확보량과 일치하지 않습니다.");
                }
                totals.Remove(key);
            }
        }
        foreach (var remainder in totals)
        {
            if (remainder.Value > 0 && manager.Exists(remainder.Key.Item1))
            {
                throw new InvalidDataException("공사 자재 예약의 살아 있는 현장 또는 품목이 올바르지 않습니다.");
            }
        }
    }

    private static void ValidateTransportReservations(EntityManager manager, Dictionary<Entity, long> totals)
    {
        using var query = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<DroneLogisticsTask>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        using var tasks = query.ToEntityArray(Allocator.Temp);
        foreach (Entity task in tasks)
        {
            if (!DroneSchedulingUtility.IsTransportKind(manager.GetComponentData<DroneLogisticsTask>(task).Kind))
            {
                continue;
            }
            if (!manager.HasComponent<DroneTransportRequirement>(task) || !manager.HasComponent<DroneTransportProgress>(task))
            {
                throw new InvalidDataException("반입/반출 작업에 운반 요구량 또는 진행량이 없습니다.");
            }
            var progress = manager.GetComponentData<DroneTransportProgress>(task);
            totals.TryGetValue(task, out long total);
            if (progress.DeliveredQuantity < 0 || progress.ReservedQuantity != total ||
                (long)progress.DeliveredQuantity + total > manager.GetComponentData<DroneTransportRequirement>(task).Quantity)
            {
                throw new InvalidDataException("운반 작업의 완료량 또는 예약 합계가 개별 확보량과 일치하지 않습니다.");
            }
            totals.Remove(task);
        }
        foreach (var remainder in totals)
        {
            if (remainder.Value > 0 && manager.Exists(remainder.Key))
            {
                throw new InvalidDataException("운반 예약의 살아 있는 대상에 수량 기록이 없습니다.");
            }
        }
    }

    private static void AddQuantity<TKey>(Dictionary<TKey, long> totals, TKey owner, int quantity)
    {
        if (quantity < 0)
        {
            throw new InvalidDataException("드론 예약의 남은 수량이 음수입니다.");
        }
        if (quantity != 0)
        {
            totals.TryGetValue(owner, out long total);
            totals[owner] = total + quantity;
        }
    }

    private static void ValidateStationPreparations(EntityManager manager,
        Dictionary<(Entity Station, int Slot), long> requiredStock)
    {
        using var query = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<PreparingStationDemolition>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        }, new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<DroneStation>(), ComponentType.ReadOnly<PendingBuildingDemolition>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        using var sources = query.ToEntityArray(Allocator.Temp);
        foreach (var source in sources)
        {
            if (!manager.HasComponent<DroneStation>(source) || manager.HasComponent<IndestructibleBuilding>(source) ||
                !manager.HasComponent<PreparingStationDemolition>(source))
            {
                throw new InvalidDataException("철거할 수 없는 정거장이거나 이관 준비 표식이 없습니다.");
            }
            var preparation = manager.GetComponentData<PreparingStationDemolition>(source);
            var root = preparation.Task;
            bool pending = manager.HasComponent<PendingBuildingDemolition>(source);
            // EndCommand의 빈 표식에는 EndSimulation까지 작업이 연결된다. 삭제된 취소 작업의 참조는 다음 Command가 해제한다.
            if (root == Entity.Null || (pending && manager.GetComponentData<PendingBuildingDemolition>(source).Task != root))
                throw new InvalidDataException("정거장 철거 표식에 일치하는 작업 참조가 없습니다.");
            if (!manager.Exists(root)) continue;
            if (!manager.HasComponent<DroneLogisticsTask>(root))
                throw new InvalidDataException("정거장 철거 준비가 드론 작업을 가리키지 않습니다.");
            var task = manager.GetComponentData<DroneLogisticsTask>(root);
            if (task.Kind != DroneLogisticsTaskKindEnum.BuildingDemolition || task.Target != source)
                throw new InvalidDataException("정거장 철거 준비의 작업과 대상이 일치하지 않습니다.");
            bool confirmed = task.State == DroneLogisticsTaskStateEnum.ExecutionConfirmed;
            if (manager.HasComponent<BuildingDemolitionExecutionRequest>(root) != confirmed)
                throw new InvalidDataException("정거장 철거 작업과 실행 요청이 일치하지 않습니다.");
            if (task.State is DroneLogisticsTaskStateEnum.Cancelled or DroneLogisticsTaskStateEnum.Closed) continue;
            if ((!confirmed && task.State != DroneLogisticsTaskStateEnum.Open) ||
                !manager.HasBuffer<DroneStationRelocationMemberElement>(root))
            {
                throw new InvalidDataException("정거장 철거 준비와 이관 명부의 소유자가 일치하지 않습니다.");
            }

            var roster = manager.GetBuffer<DroneStationRelocationMemberElement>(root, true);
            int finished = 0;
            foreach (var member in roster)
            {
                if (member.Task != root || member.Source != source)
                {
                    throw new InvalidDataException("정거장 이관 명부에 다른 작업 또는 원본의 멤버가 있습니다.");
                }
                if (member.Finished) finished++;
            }
            // Store 결과가 공개된 틱에는 실물만 수납됐다. 다음 Apply가 명부와 완료 수를 함께 갱신한다.
            if (preparation.TotalCount != roster.Length || preparation.CompletedCount != finished ||
                (!preparation.Started && !roster.IsEmpty))
            {
                throw new InvalidDataException("정거장 이관 명부와 철거 준비 진행량이 일치하지 않습니다.");
            }
            if (preparation.Started)
            {
                ValidateOriginOccupants(manager, source, requiredStock);
            }

            if (pending != confirmed || (confirmed && (!preparation.Started || finished != roster.Length)))
            {
                throw new InvalidDataException("정거장 이관과 철거 실행 확정 상태가 일치하지 않습니다.");
            }
        }
    }

    private static void ValidateOriginOccupants(EntityManager manager, Entity source,
        Dictionary<(Entity Station, int Slot), long> requiredStock)
    {
        // 명부를 확정한 원본은 신규 입고를 받지 않는다. 출고 성공 결과는 이미 전용 칸에서 빠진 수량이다.
        var slots = manager.GetBuffer<StorageSlotElement>(source, true);
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i].ItemType != ItemIndex.Drone) continue;
            requiredStock.TryGetValue((source, i), out long remaining);
            if (slots[i].Quantity != remaining)
            {
                throw new InvalidDataException("정거장 이관 명부와 원본의 출고 대기 수량이 일치하지 않습니다.");
            }
        }
        // 이전에 취소된 작업에서 출발한 기체도 자기 원본으로 돌아와 충전할 수 있다.
        foreach (var dock in manager.GetBuffer<DockedDroneElement>(source, true))
        {
            if (!manager.HasComponent<DroneStationRelocation>(dock.Drone))
            {
                throw new InvalidDataException("이관 중인 정거장에 이관 명부가 없는 드론이 정박해 있습니다.");
            }
        }
    }

    private static void ValidateTasks(EntityManager manager)
    {
        using var sequence = manager.CreateEntityQuery(typeof(DroneTaskSequence));
        ulong next = sequence.GetSingleton<DroneTaskSequence>().NextValue;
        using var query = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<DroneLogisticsTask>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        using var tasks = query.ToEntityArray(Allocator.Temp);
        var seen = new HashSet<ulong>();
        foreach (var entity in tasks)
        {
            var task = manager.GetComponentData<DroneLogisticsTask>(entity);
            // 살아 있는 정거장을 철거하는 작업에는 해당 작업의 준비 표식이 필요하다. 삭제 후의 환급은 별개다.
            if (task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition &&
                (task.State is DroneLogisticsTaskStateEnum.Open or DroneLogisticsTaskStateEnum.ExecutionConfirmed) &&
                manager.HasComponent<DroneStation>(task.Target) &&
                (!manager.HasComponent<PreparingStationDemolition>(task.Target) ||
                    manager.GetComponentData<PreparingStationDemolition>(task.Target).Task != entity))
            {
                throw new InvalidDataException("활성 정거장 철거 작업에 일치하는 이관 준비 표식이 없습니다.");
            }
            if (task.RecoveryReason == DroneRecoveryReasonEnum.StationDemolition)
            {
                // 철거 완료 후 미인계 환급이 남은 작업은 자기 자신을 다시 집결할 장소로 사용한다.
                bool refund = task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition && task.Target == entity &&
                    manager.HasComponent<BuildingDemolitionResult>(entity) &&
                    manager.GetComponentData<BuildingDemolitionResult>(entity).Status == BuildingDemolitionResultStatus.Completed;
                if (!refund && manager.Exists(task.Target) && !manager.HasComponent<DroneStation>(task.Target))
                    throw new InvalidDataException("철거 반출의 원본이 정거장이 아닙니다.");
                if (manager.Exists(task.DemolitionRoot))
                {
                    if (!manager.HasComponent<DroneLogisticsTask>(task.DemolitionRoot))
                        throw new InvalidDataException("정거장 반출에 연결된 철거 작업이 없습니다.");
                    var root = manager.GetComponentData<DroneLogisticsTask>(task.DemolitionRoot);
                    if (root.Kind != DroneLogisticsTaskKindEnum.BuildingDemolition ||
                        (root.Target != task.Target && root.Target != task.DemolitionRoot))
                        throw new InvalidDataException("정거장 반출과 철거 대상이 다릅니다.");
                }
            }
            if (task.CreationSequence == 0 || task.CreationSequence >= next)
            {
                throw new InvalidDataException("드론 작업 생성 순번이 유효하지 않습니다.");
            }
            if (!seen.Add(task.CreationSequence))
            {
                throw new InvalidDataException("드론 작업 생성 순번이 중복됩니다.");
            }
        }
    }
}
