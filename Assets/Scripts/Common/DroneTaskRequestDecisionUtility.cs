using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;

/// <summary>기존 Task Decision의 요청 판단/제어 의도를 준비한다. 작업/예약/실물은 변경하지 않는다.</summary>
internal static class DroneTaskRequestDecisionUtility
{
    /// <summary>호출자가 정규화한 작업 생성 키의 존재 여부를 판정한다.</summary>
    internal static bool ContainsGenerationKey(NativeList<DroneTaskGenerationKey> keys, in DroneTaskGenerationKey candidate)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            if (keys[i].Equals(candidate))
            {
                return true;
            }
        }
        return false;
    }

    internal struct Record
    {
        public Entity Entity;
        public DroneTaskRequest Request;
    }

    private struct Comparer : IComparer<Record>
    {
        public int Compare(Record left, Record right) => left.Request.Sequence.CompareTo(right.Request.Sequence);
    }

    public static NativeList<Record> ReadRequests(EntityManager manager, EntityQuery query)
    {
        using var entities = query.ToEntityArray(Allocator.Temp);
        var records = new NativeList<Record>(entities.Length, Allocator.Temp);
        foreach (Entity entity in entities)
        {
            records.Add(new Record { Entity = entity, Request = manager.GetComponentData<DroneTaskRequest>(entity) });
        }

        records.AsArray().Sort(new Comparer());
        return records;
    }

    public static void Prepare(EntityManager manager, Entity candidates, EntityQuery requests, NativeArray<Entity> tasks, NativeArray<Entity> sites, NativeArray<Entity> assignments)
    {
        var controls = manager.GetBuffer<DroneTaskGenerationDecisionElement>(candidates);
        controls.Clear();
        using var records = ReadRequests(manager, requests);
        if (records.IsEmpty) return;

        using var existingTasks = new NativeParallelMultiHashMap<DroneTaskGenerationKey, int>(tasks.Length, Allocator.Temp);
        using var creatingRequests = new NativeHashMap<DroneTaskGenerationKey, Entity>(records.Length, Allocator.Temp);
        using var cancelledTasks = new NativeHashSet<Entity>(records.Length, Allocator.Temp);
        bool indexedExistingTasks = false;
        foreach (var record in records)
        {
            var request = record.Request;
            var decision = new DroneTaskRequestDecision
            {
                Status = DroneTaskRequestStatusEnum.Rejected
            };
            if (request.Operation == DroneTaskRequestOperationEnum.Create)
            {
                decision.Status = ValidateCreation(manager, request, sites, out var reason, out bool validatedRecoverySource);
                decision.RecoveryReason = reason;
                if (decision.Status == DroneTaskRequestStatusEnum.Created)
                {
                    var key = Key(request);
                    if (!indexedExistingTasks)
                    {
                        IndexExistingTasks(manager, tasks, existingTasks);
                        indexedExistingTasks = true;
                    }
                    decision.Task = FindExistingTask(manager, tasks, sites, key, existingTasks, cancelledTasks);
                    if (decision.Task != Entity.Null)
                    {
                        decision.Status = DroneTaskRequestStatusEnum.Existing;
                    }
                    else if (creatingRequests.TryGetValue(key, out Entity earlier))
                    {
                        decision.Status = DroneTaskRequestStatusEnum.Existing;
                        decision.CreatingRequest = earlier;
                    }

                    // 유효한 기존/선행 root의 최초 목표량은 유지한다. 현재 회수 재고 상한은 새 root에만 적용한다.
                    bool newResearchReturn = decision.Task == Entity.Null && decision.CreatingRequest == Entity.Null &&
                        request.Purpose == DroneTransportPurposeEnum.ResearchRecovery;
                    if (newResearchReturn)
                    {
                        int quantity = validatedRecoverySource
                            ? ResearchRecoveryUtility.CountValidatedSource(manager, request.Target, request.ItemType)
                            : ResearchRecoveryUtility.Count(manager, request.Target, request.ItemType);
                        if (request.Quantity > quantity)
                        {
                            decision.Status = DroneTaskRequestStatusEnum.Rejected;
                        }
                    }
                    // 아직 생성되지 않은 root의 첫 승인만 보관한다. 기존 root를 참조한 요청은 취소 뒤 재사용할 수 없다.
                    if (decision.Status == DroneTaskRequestStatusEnum.Created)
                        creatingRequests.Add(key, record.Entity);
                    if (decision.Status == DroneTaskRequestStatusEnum.Created || decision.Status == DroneTaskRequestStatusEnum.Existing)
                    {
                        controls.Add(new DroneTaskGenerationDecisionElement { Key = key, Blocked = false });
                    }
                }
            }
            else if (request.Operation == DroneTaskRequestOperationEnum.Cancel)
            {
                decision.Status = ValidateCancellation(manager, candidates, request.Task, assignments);
                if (decision.Status == DroneTaskRequestStatusEnum.Cancelled)
                {
                    cancelledTasks.Add(request.Task);
                    controls.Add(new DroneTaskGenerationDecisionElement { Key = Key(manager.GetComponentData<DroneLogisticsTask>(request.Task)), Blocked = true, CancelledTask = request.Task });
                }
            }
            else
            {
                decision.Status = DroneTaskRequestStatusEnum.Unsupported;
            }

            manager.SetComponentData(record.Entity, decision);
        }
    }

    private static void IndexExistingTasks(EntityManager manager, NativeArray<Entity> tasks,
        NativeParallelMultiHashMap<DroneTaskGenerationKey, int> existingTasks)
    {
        for (int i = 0; i < tasks.Length; i++)
            existingTasks.Add(Key(manager.GetComponentData<DroneLogisticsTask>(tasks[i])), i);
    }

    private static Entity FindExistingTask(EntityManager manager, NativeArray<Entity> tasks, NativeArray<Entity> sites,
        in DroneTaskGenerationKey key, NativeParallelMultiHashMap<DroneTaskGenerationKey, int> existingTasks,
        NativeHashSet<Entity> cancelledTasks)
    {
        // 해시 버퍼의 순회 순서와 관계없이 기존 작업 배열에서 처음 발견되는 유효한 작업을 고른다.
        int earliest = tasks.Length;
        foreach (int index in existingTasks.GetValuesForKey(key))
        {
            if (index >= earliest || cancelledTasks.Contains(tasks[index])) continue;
            var task = manager.GetComponentData<DroneLogisticsTask>(tasks[index]);
            if (DroneSchedulingUtility.IsTaskValid(manager, task, sites)) earliest = index;
        }
        return earliest < tasks.Length ? tasks[earliest] : Entity.Null;
    }

    public static DroneTaskGenerationKey Key(in DroneLogisticsTask task) => DroneTaskGenerationKey.From(task.Kind, task.Target, task.ItemType, task.Area, task.Purpose);
    public static DroneTaskGenerationKey Key(in DroneTaskRequest request) => DroneTaskGenerationKey.From(request.Kind, request.Target, request.ItemType, request.Area, request.Purpose);
    public static bool IsCancellationPlanned(EntityManager manager, Entity candidates, Entity task)
    {
        if (task == Entity.Null) return false;
        return ContainsCancellation(manager.GetBuffer<DroneTaskGenerationDecisionElement>(candidates, true), task);
    }

    internal ref struct CancellationReadContext
    {
        private readonly EntityManager _manager;
        private readonly Entity _candidates;
        private DynamicBuffer<DroneTaskGenerationDecisionElement> _controls;

        internal CancellationReadContext(EntityManager manager, Entity candidates)
        {
            _manager = manager;
            _candidates = candidates;
            _controls = default;
        }

        internal bool IsPlanned(Entity task)
        {
            if (task == Entity.Null)
            {
                return false;
            }
            if (!_controls.IsCreated)
            {
                _controls = _manager.GetBuffer<DroneTaskGenerationDecisionElement>(_candidates, true);
            }
            return ContainsCancellation(_controls, task);
        }
    }

    private static bool ContainsCancellation(DynamicBuffer<DroneTaskGenerationDecisionElement> controls, Entity task)
    {
        foreach (var decision in controls)
        {
            if (decision.CancelledTask == task)
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsBlocked(EntityManager manager, Entity candidates, DroneTaskGenerationKey key)
    {
        var controls = manager.GetBuffer<DroneTaskGenerationDecisionElement>(candidates, true);
        for (int i = controls.Length - 1; i >= 0; i--)
        {
            if (controls[i].Key.Equals(key))
            {
                return controls[i].Blocked;
            }
        }

        foreach (var block in manager.GetBuffer<DroneTaskGenerationBlockElement>(candidates, true))
        {
            if (block.Key.Equals(key))
            {
                return true;
            }
        }

        return false;
    }

    private static DroneTaskRequestStatusEnum ValidateCreation(EntityManager manager, in DroneTaskRequest request,
        NativeArray<Entity> sites, out DroneRecoveryReasonEnum reason, out bool validatedRecoverySource)
    {
        reason = DroneRecoveryReasonEnum.None;
        validatedRecoverySource = false;
        if (request.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition)
            return request.ItemType == ItemIndex.None && request.Quantity == 0 &&
                DroneDemolitionUtility.IsApprovedTarget(manager, request.Target)
                ? DroneTaskRequestStatusEnum.Created : DroneTaskRequestStatusEnum.Rejected;
        if (request.Kind != DroneLogisticsTaskKindEnum.ConstructionSupply && request.Kind != DroneLogisticsTaskKindEnum.WorldItemRecovery &&
            !DroneSchedulingUtility.IsTransportKind(request.Kind))
        {
            return DroneTaskRequestStatusEnum.Unsupported;
        }

        if (request.ItemType == ItemIndex.None)
        {
            return DroneTaskRequestStatusEnum.Rejected;
        }

        if (DroneSchedulingUtility.IsTransportKind(request.Kind))
        {
            if (!request.ItemType.IsBuiltIn && !ItemConfigInitSystem.IsRegistered(manager, request.ItemType))
            {
                return DroneTaskRequestStatusEnum.Rejected;
            }
            if (request.Quantity <= 0)
            {
                return DroneTaskRequestStatusEnum.Rejected;
            }
            if (!DroneTransportEndpointUtility.IsArea(manager, request.Target, request.Area))
            {
                return DroneTaskRequestStatusEnum.Rejected;
            }
            // 기존 root 검색 전에 생성 순번/이동 화물 수명을 검사하지 않는다. 새 회수 목표의 재고 상한은 이후에만 적용한다.
            if (request.Purpose == DroneTransportPurposeEnum.ResearchRecovery)
            {
                validatedRecoverySource = request.Kind == DroneLogisticsTaskKindEnum.StorageExport &&
                    request.Area == DroneTransportAreaEnum.Input && ResearchRecoveryUtility.IsSource(manager, request.Target);
                return validatedRecoverySource ? DroneTaskRequestStatusEnum.Created : DroneTaskRequestStatusEnum.Rejected;
            }
            if (request.Purpose != DroneTransportPurposeEnum.Explicit ||
                !DroneTransportEndpointUtility.AllowsExplicitTarget(manager, request.Kind, request.Target))
            {
                return DroneTaskRequestStatusEnum.Rejected;
            }
            if (request.Kind == DroneLogisticsTaskKindEnum.StorageImport && request.Area == DroneTransportAreaEnum.Product)
            {
                return DroneTaskRequestStatusEnum.Rejected;
            }
            return DroneTaskRequestStatusEnum.Created;
        }

        if (request.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply)
        {
            if (!DroneSchedulingUtility.IsSite(manager, request.Target))
            {
                return DroneTaskRequestStatusEnum.Rejected;
            }

            foreach (var requirement in manager.GetBuffer<ConstructionMaterialRequirementElement>(request.Target, true))
            {
                if (requirement.ItemType == request.ItemType && !requirement.IsSatisfied)
                {
                    return DroneTaskRequestStatusEnum.Created;
                }
            }

            return DroneTaskRequestStatusEnum.Rejected;
        }

        if (!DroneWorldItemRecoveryUtility.IsFloorItem(manager, request.Target, request.ItemType))
        {
            return DroneTaskRequestStatusEnum.Rejected;
        }

        if (manager.HasComponent<DroneRecoveryPending>(request.Target))
        {
            reason = manager.GetComponentData<DroneRecoveryPending>(request.Target).Reason;
            if (reason == DroneRecoveryReasonEnum.None) reason = DroneRecoveryReasonEnum.DroneDrop;
        }
        else if (DroneSchedulingUtility.IsUnderSite(manager, request.Target, sites))
        {
            reason = DroneRecoveryReasonEnum.SiteClearance;
        }

        if (reason == DroneRecoveryReasonEnum.None)
        {
            reason = DroneRecoveryReasonEnum.UserRequested;
        }
        return DroneTaskRequestStatusEnum.Created;
    }

    public static DroneTaskRequestStatusEnum ValidateCancellation(EntityManager manager, Entity candidates, Entity taskEntity, NativeArray<Entity> assignments)
    {
        if (!DroneSchedulingUtility.IsActiveEntity(manager, taskEntity))
        {
            return DroneTaskRequestStatusEnum.Rejected;
        }

        if (!manager.HasComponent<DroneLogisticsTask>(taskEntity))
        {
            return DroneTaskRequestStatusEnum.Rejected;
        }

        var task = manager.GetComponentData<DroneLogisticsTask>(taskEntity);
        if (task.Kind != DroneLogisticsTaskKindEnum.BuildingDemolition &&
            task.Kind != DroneLogisticsTaskKindEnum.ConstructionSupply && task.Kind != DroneLogisticsTaskKindEnum.WorldItemRecovery &&
            !DroneSchedulingUtility.IsTransportKind(task.Kind))
        {
            return DroneTaskRequestStatusEnum.Unsupported;
        }

        if (task.DemolitionRoot != Entity.Null ||
            (task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition && task.State != DroneLogisticsTaskStateEnum.Open) ||
            (task.State != DroneLogisticsTaskStateEnum.Open && task.State != DroneLogisticsTaskStateEnum.Closed))
        {
            return DroneTaskRequestStatusEnum.Rejected;
        }

        if (IsCancellationPlanned(manager, candidates, taskEntity))
        {
            return DroneTaskRequestStatusEnum.Rejected;
        }

        bool hasActiveAssignment = false;
        foreach (Entity assignment in assignments)
        {
            var current = manager.GetComponentData<DroneTaskAssignment>(assignment);
            if (current.Task == taskEntity && !DroneSchedulingUtility.IsTerminal(current.State))
            {
                hasActiveAssignment = true;
            }
        }
        // Closed는 신규 이용의 종료다. 픽업 후 회수처럼 실제 운반이 남으면 취소할 수 있다.
        if (task.State != DroneLogisticsTaskStateEnum.Open && !hasActiveAssignment)
        {
            return DroneTaskRequestStatusEnum.Rejected;
        }
        if (DroneSchedulingUtility.IsTransportKind(task.Kind))
        {
            var progress = manager.GetComponentData<DroneTransportProgress>(taskEntity);
            if (!hasActiveAssignment && DroneTransportReservationUtility.IsCompleted(
                manager.GetComponentData<DroneTransportRequirement>(taskEntity), progress))
            {
                return DroneTaskRequestStatusEnum.Rejected;
            }
        }
        return DroneTaskRequestStatusEnum.Cancelled;
    }
}
