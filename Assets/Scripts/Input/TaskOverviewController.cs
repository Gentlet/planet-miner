using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

/// <summary>작업의 공개 원본을 화면용으로 읽는다. 작업 상태 변경은 기존 시스템이 소유한다.</summary>
[RequireComponent(typeof(WorldSelectionController))]
public sealed class TaskOverviewController : PeriodicWorldView
{
    internal readonly struct Row
    {
        public readonly Entity Task;
        public readonly World World;
        public readonly Entity Group;
        public readonly Entity TargetEntity;
        public readonly ulong Sequence;
        public readonly DroneLogisticsTaskKindEnum Kind;
        public readonly DroneLogisticsTaskStateEnum State;
        public readonly ItemTypeEnum Item;
        public readonly bool Settling;
        public readonly string Progress;
        public readonly string Target;
        public readonly string Status;
        public readonly string Feedback;
        public readonly bool CanSelectTarget;
        public readonly bool CanCancel;

        public Row(World world, Entity entity, in DroneLogisticsTask task, Entity group, bool settling,
            string progress, string target, string status, string feedback, bool selectable, bool canCancel)
        {
            World = world;
            Task = entity;
            Group = group;
            TargetEntity = task.Target;
            Sequence = task.CreationSequence;
            Kind = task.Kind;
            State = task.State;
            Item = task.ItemType;
            Settling = settling;
            Progress = progress;
            Target = target;
            Status = status;
            Feedback = feedback;
            CanSelectTarget = selectable;
            CanCancel = canCancel;
        }

        public bool IsOngoing => Settling || State == DroneLogisticsTaskStateEnum.Open ||
            State == DroneLogisticsTaskStateEnum.ExecutionConfirmed;
    }

    private struct AssignmentSummary
    {
        public int ActiveCount;
        public int WaitingForRoute;
        public int RecoveringCargo;
    }

    private readonly Dictionary<Entity, AssignmentSummary> _assignments = new();
    private readonly Dictionary<Entity, ulong> _groupSequences = new();
    private readonly Dictionary<Entity, Entity> _pendingCancellations = new();
    private readonly Dictionary<Entity, string> _feedback = new();
    private readonly List<Entity> _expiredFeedback = new();
    private ulong _feedbackToken;
    private World _world;
    private WorldSelectionController _selection;
    internal readonly List<Row> Rows = new();
    internal bool RefreshPeriodically { get; set; } = true;
    internal bool HasWorld => _world != null && _world.IsCreated;
    public event Action Changed;

    private void OnEnable()
    {
        _selection = GetComponent<WorldSelectionController>();
        Refresh();
    }

    private void OnDisable()
    {
        BindWorld(null);
        Changed?.Invoke();
    }

    private new void LateUpdate()
    {
        if (RefreshPeriodically)
        {
            base.LateUpdate();
        }
        else if (_world != null && (!HasWorld || !ReferenceEquals(_world, World.DefaultGameObjectInjectionWorld)))
        {
            BindWorld(null);
        }
    }

    public override void Refresh()
    {
        World current = World.DefaultGameObjectInjectionWorld;
        BindWorld(current != null && current.IsCreated ? current : null);
        Rows.Clear();
        if (HasWorld)
        {
            ReadRows(_world.EntityManager);
        }
        Changed?.Invoke();
    }

    private void BindWorld(World world)
    {
        if (ReferenceEquals(_world, world))
        {
            return;
        }
        WorldUiRequestFeedbackRelay.Unregister(_feedbackToken);
        _world = world;
        _feedbackToken = WorldUiRequestFeedbackRelay.Register(world, ReceiveCancellation);
        _pendingCancellations.Clear();
        _feedback.Clear();
        LastMessage = null;
        Rows.Clear();
    }

    private void ReadRows(EntityManager manager)
    {
        using var tasks = manager.CreateEntityQuery(ComponentType.ReadOnly<DroneLogisticsTask>());
        RemoveExpiredFeedback(manager);
        if (tasks.IsEmpty)
        {
            return;
        }

        _assignments.Clear();
        _groupSequences.Clear();
        using var assignments = manager.CreateEntityQuery(ComponentType.ReadOnly<DroneTaskAssignment>());
        using var workers = assignments.ToComponentDataArray<DroneTaskAssignment>(Allocator.Temp);
        foreach (var assignment in workers)
        {
            if (DroneSchedulingUtility.IsTerminal(assignment.State))
            {
                continue;
            }
            _assignments.TryGetValue(assignment.Task, out var summary);
            summary.ActiveCount++;
            if (assignment.State == DroneTaskAssignmentStateEnum.AwaitingRoute)
            {
                summary.WaitingForRoute++;
            }
            if (assignment.State == DroneTaskAssignmentStateEnum.Retargeting)
            {
                summary.RecoveringCargo++;
            }
            _assignments[assignment.Task] = summary;
        }

        using var buildings = manager.CreateEntityQuery(
            ComponentType.ReadOnly<BuildingConfig>(), ComponentType.ReadOnly<BuildingConfigElement>());
        var configs = buildings.HasSingleton<BuildingConfig>()
            ? manager.GetBuffer<BuildingConfigElement>(buildings.GetSingletonEntity(), true) : default;
        using var roots = tasks.ToEntityArray(Allocator.Temp);
        foreach (Entity root in roots)
        {
            var task = manager.GetComponentData<DroneLogisticsTask>(root);
            _assignments.TryGetValue(root, out var summary);
            Entity group = ReadGroup(manager, root, task);
            if (!_groupSequences.TryGetValue(group, out ulong sequence) || task.CreationSequence < sequence)
            {
                _groupSequences[group] = task.CreationSequence;
            }
            bool settling = summary.ActiveCount > 0 &&
                (task.State == DroneLogisticsTaskStateEnum.Closed || task.State == DroneLogisticsTaskStateEnum.Cancelled);
            string target = ReadTarget(manager, root, task, configs, out bool selectable);
            _feedback.TryGetValue(root, out string feedback);
            bool pending = _pendingCancellations.ContainsKey(root);
            Rows.Add(new Row(_world, root, task, group, settling, ReadProgress(manager, root, task), target,
                ReadStatus(manager, root, task, summary, settling), pending ? "취소 요청 대기 중" : feedback,
                selectable, !pending && CanCancelPublishedTask(manager, root, task, summary.ActiveCount > 0)));
        }
        Rows.Sort(CompareRows);
    }

    private void RemoveExpiredFeedback(EntityManager manager)
    {
        _expiredFeedback.Clear();
        foreach (var entry in _feedback)
        {
            if (!manager.HasComponent<DroneLogisticsTask>(entry.Key))
            {
                _expiredFeedback.Add(entry.Key);
            }
        }
        foreach (Entity task in _expiredFeedback)
        {
            _feedback.Remove(task);
        }
    }

    private int CompareRows(Row left, Row right)
    {
        int groups = _groupSequences[left.Group].CompareTo(_groupSequences[right.Group]);
        return groups != 0 ? groups : left.Sequence.CompareTo(right.Sequence);
    }

    private static Entity ReadGroup(EntityManager manager, Entity root, in DroneLogisticsTask task)
    {
        if (DroneSchedulingUtility.IsActiveEntity(manager, task.DemolitionRoot) &&
            manager.HasComponent<DroneLogisticsTask>(task.DemolitionRoot))
        {
            Entity demolitionTarget = manager.GetComponentData<DroneLogisticsTask>(task.DemolitionRoot).Target;
            return demolitionTarget != Entity.Null ? demolitionTarget : task.DemolitionRoot;
        }
        return task.Target != Entity.Null ? task.Target : root;
    }

    private static string ReadStatus(EntityManager manager, Entity root, in DroneLogisticsTask task,
        in AssignmentSummary assignments, bool settling)
    {
        if (settling)
        {
            return task.State == DroneLogisticsTaskStateEnum.Cancelled ? "취소됨 / 화물 복구 또는 정산 중" : "작업 종료 / 화물 인계 또는 정산 중";
        }
        if (task.State != DroneLogisticsTaskStateEnum.Open)
        {
            return StateName(task.State);
        }
        if (task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition && task.Target != root &&
            manager.HasComponent<DroneDemolitionProgress>(root))
        {
            var demolition = manager.GetComponentData<DroneDemolitionProgress>(root);
            if (demolition.AwaitingRelocation) return "정거장 드론 이전 중";
            if (demolition.AwaitingSpace)
            {
                return demolition.RemainingStock > 0 ? $"창고 공간 대기 / 재고 {demolition.RemainingStock:N0}개 남음" : "창고 공간 대기";
            }
            if (demolition.RemainingStock > 0) return $"재고 반출 뒤 철거 / {demolition.RemainingStock:N0}개 남음";
            if (demolition.AssignedWorkers > 0)
            {
                return $"철거 드론 도착 {demolition.ArrivedWorkers:N0} / {demolition.AssignedWorkers:N0}기";
            }
            if (demolition.RequiredWorkers > 0)
            {
                return $"드론 배정 대기 / {demolition.RequiredWorkers:N0}기 필요";
            }
        }
        if (assignments.ActiveCount == 0)
        {
            return "드론 배정 대기";
        }
        if (assignments.WaitingForRoute == assignments.ActiveCount)
        {
            return $"경로 대기 / 드론 {assignments.ActiveCount:N0}기";
        }
        if (assignments.RecoveringCargo == assignments.ActiveCount)
        {
            return $"화물 재배정 중 / 드론 {assignments.ActiveCount:N0}기";
        }
        return $"드론 배정 {assignments.ActiveCount:N0}기";
    }

    private static string ReadProgress(EntityManager manager, Entity root, in DroneLogisticsTask task)
    {
        if (task.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply &&
            manager.HasBuffer<ConstructionMaterialRequirementElement>(task.Target))
        {
            foreach (var material in manager.GetBuffer<ConstructionMaterialRequirementElement>(task.Target, true))
            {
                if (material.ItemType == task.ItemType)
                {
                    return $"현장 도착 {material.DeliveredQuantity:N0} / {material.RequiredQuantity:N0}개";
                }
            }
        }

        if (manager.HasComponent<DroneTransportRequirement>(root) && manager.HasComponent<DroneTransportProgress>(root))
        {
            int required = manager.GetComponentData<DroneTransportRequirement>(root).Quantity;
            int delivered = manager.GetComponentData<DroneTransportProgress>(root).DeliveredQuantity;
            string prefix = task.DemolitionRoot != Entity.Null ? "철거 전 반출 / " :
                task.Purpose == DroneTransportPurposeEnum.ResearchRecovery ? "연구 재료 회수 / " : string.Empty;
            return $"{prefix}운반 완료 {delivered:N0} / {required:N0}개";
        }
        if (task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition && task.Target == root &&
            manager.HasBuffer<DroneDemolitionRefundElement>(root) &&
            !manager.GetBuffer<DroneDemolitionRefundElement>(root, true).IsEmpty)
        {
            return "철거 환급품 인계 대기";
        }
        return task.DemolitionRoot == Entity.Null ? string.Empty : "철거 전 회수";
    }

    private static string ReadTarget(EntityManager manager, Entity root, in DroneLogisticsTask task,
        DynamicBuffer<BuildingConfigElement> buildings, out bool selectable)
    {
        Entity target = task.Target;
        selectable = CanViewTarget(manager, root, task);
        if (!DroneSchedulingUtility.IsActiveEntity(manager, target))
        {
            return "대상이 사라졌습니다.";
        }

        string name;
        if (manager.HasComponent<ConstructionSite>(target))
        {
            int id = manager.GetComponentData<ConstructionSite>(target).TargetBuildingId;
            name = $"{BuildingName(buildings, id)} 공사 현장";
        }
        else if (manager.HasComponent<BuildingIdentity>(target))
        {
            name = BuildingName(buildings, manager.GetComponentData<BuildingIdentity>(target).BuildingId);
        }
        else if (manager.HasComponent<ItemIdentity>(target) && !DroneSchedulingUtility.HasDestroy(manager, target))
        {
            var item = manager.GetComponentData<ItemIdentity>(target);
            name = $"{BuildingInfoItemCatalog.GetName(item.Type)} 회수 지점";
        }
        else if (task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition && target == root)
        {
            name = "철거 위치";
        }
        else
        {
            return "대상 없음";
        }

        if (!selectable)
        {
            return $"{name} / 현재 위치를 볼 수 없습니다.";
        }
        var cell = manager.GetComponentData<GridPosition>(target).Value;
        return $"{name} / 셀 ({cell.x}, {cell.y})";
    }

    private static string BuildingName(DynamicBuffer<BuildingConfigElement> buildings, int id)
    {
        return buildings.IsCreated && BuildingConfigLookupUtility.TryGetConfig(buildings, id, out var building)
            ? PlanetMinerUiNames.Building(building.DisplayName.ToString()) : "건물";
    }

    private static bool CanViewTarget(EntityManager manager, Entity root, in DroneLogisticsTask task)
    {
        Entity target = task.Target;
        if (!DroneSchedulingUtility.IsActiveEntity(manager, target))
        {
            return false;
        }
        if (!manager.HasComponent<GridPosition>(target))
        {
            return false;
        }
        if (manager.HasComponent<ConstructionSite>(target))
        {
            return manager.HasComponent<PlacementStamp>(target) &&
                (manager.GetComponentData<ConstructionSite>(target).Flags & ConstructionSiteFlags.Cancelled) == 0;
        }
        return manager.HasComponent<BuildingIdentity>(target) ||
            (task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition && target == root &&
                manager.HasBuffer<DroneDemolitionRefundElement>(root) &&
                !manager.GetBuffer<DroneDemolitionRefundElement>(root, true).IsEmpty) ||
            (task.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery &&
                DroneSchedulingUtility.IsWorldItem(manager, target, task.ItemType));
    }

    public bool SelectTarget(Entity task) => TrySelectTarget(_world, task, Entity.Null, out _);

    internal bool TrySelectTarget(World world, Entity task, Entity expectedTarget, out Entity target)
    {
        if (!TryReadCurrentTarget(world, task, expectedTarget, out target))
        {
            return false;
        }
        bool refundPosition = target == task;
        return refundPosition || (_selection != null && _selection.SelectEntity(world, target));
    }

    internal bool IsTargetCurrent(World world, Entity task, Entity target) => TryReadCurrentTarget(world, task, target, out _);

    private bool TryReadCurrentTarget(World world, Entity task, Entity expectedTarget, out Entity target)
    {
        target = Entity.Null;
        if (!CanUseWorld(world))
        {
            return false;
        }

        var manager = world.EntityManager;
        if (!DroneSchedulingUtility.IsActiveEntity(manager, task) || !manager.HasComponent<DroneLogisticsTask>(task))
        {
            return false;
        }

        var published = manager.GetComponentData<DroneLogisticsTask>(task);
        if ((expectedTarget != Entity.Null && published.Target != expectedTarget) || !CanViewTarget(manager, task, published))
        {
            return false;
        }
        target = published.Target;
        return true;
    }

    internal void ReportUnavailable(World world, Entity task, string message)
    {
        if (CanUseWorld(world) && world.EntityManager.HasComponent<DroneLogisticsTask>(task))
        {
            _feedback[task] = message;
        }
        else if (CanUseWorld(world))
        {
            LastMessage = message;
        }
        Refresh();
    }

    internal Entity Cancel(World world, Entity task)
    {
        if (!CanUseWorld(world) || _pendingCancellations.ContainsKey(task))
        {
            return Entity.Null;
        }
        var manager = world.EntityManager;
        using var candidates = manager.CreateEntityQuery(ComponentType.ReadOnly<DroneTaskGenerationDecisionElement>());
        using var assignmentQuery = manager.CreateEntityQuery(ComponentType.ReadOnly<DroneTaskAssignment>());
        using var assignments = assignmentQuery.ToEntityArray(Allocator.Temp);
        if (candidates.CalculateEntityCount() != 1 ||
            !manager.HasComponent<DroneLogisticsTask>(task) ||
            !HasCancellationData(manager, task, manager.GetComponentData<DroneLogisticsTask>(task)) ||
            DroneTaskRequestDecisionUtility.ValidateCancellation(manager, candidates.GetSingletonEntity(), task, assignments) != DroneTaskRequestStatusEnum.Cancelled)
        {
            ReportUnavailable(world, task, "현재 상태에서 취소할 수 없습니다.");
            return Entity.Null;
        }
        Entity request = DroneTaskRequestUtility.SubmitCancel(manager, task);
        WorldUiRequestFeedbackRelay.Track(manager, _feedbackToken, request);
        _pendingCancellations.Add(task, request);
        LastMessage = null;
        Refresh();
        return request;
    }

    private static bool HasCancellationData(EntityManager manager, Entity root, in DroneLogisticsTask task) =>
        !DroneSchedulingUtility.IsTransportKind(task.Kind) ||
        (manager.HasComponent<DroneTransportRequirement>(root) && manager.HasComponent<DroneTransportProgress>(root));

    private static bool CanCancelPublishedTask(EntityManager manager, Entity root, in DroneLogisticsTask task, bool hasAssignment)
    {
        if (task.DemolitionRoot != Entity.Null ||
            (task.State != DroneLogisticsTaskStateEnum.Open && !(task.State == DroneLogisticsTaskStateEnum.Closed && hasAssignment)))
        {
            return false;
        }
        if (task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition)
        {
            return task.State == DroneLogisticsTaskStateEnum.Open;
        }
        if (DroneSchedulingUtility.IsTransportKind(task.Kind) && HasCancellationData(manager, root, task))
        {
            return hasAssignment || !DroneTransportReservationUtility.IsCompleted(
                manager.GetComponentData<DroneTransportRequirement>(root), manager.GetComponentData<DroneTransportProgress>(root));
        }
        return task.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply || task.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery;
    }

    private bool CanUseWorld(World world) => isActiveAndEnabled && HasWorld && ReferenceEquals(world, _world) &&
        ReferenceEquals(world, World.DefaultGameObjectInjectionWorld);

    private void ReceiveCancellation(WorldUiRequestFeedback feedback)
    {
        if (!CanUseWorld(_world))
        {
            return;
        }
        foreach (var pending in _pendingCancellations)
        {
            if (pending.Value != feedback.Request)
            {
                continue;
            }
            _pendingCancellations.Remove(pending.Key);
            _feedback[pending.Key] = feedback.Message;
            LastMessage = feedback.Message;
            Refresh();
            return;
        }
    }

    internal string LastMessage { get; private set; }

    internal static string KindName(DroneLogisticsTaskKindEnum kind) => kind switch
    {
        DroneLogisticsTaskKindEnum.ConstructionSupply => "공사 자재 공급",
        DroneLogisticsTaskKindEnum.WorldItemRecovery => "바닥 아이템 회수",
        DroneLogisticsTaskKindEnum.StorageImport => "반입 운반",
        DroneLogisticsTaskKindEnum.StorageExport => "반출 운반",
        DroneLogisticsTaskKindEnum.BuildingDemolition => "건물 철거",
        _ => "알 수 없는 작업"
    };

    internal static string StateName(DroneLogisticsTaskStateEnum state) => state switch
    {
        DroneLogisticsTaskStateEnum.Open => "진행 대기",
        DroneLogisticsTaskStateEnum.Closed => "종료됨",
        DroneLogisticsTaskStateEnum.Cancelled => "취소됨",
        DroneLogisticsTaskStateEnum.ExecutionConfirmed => "드론 도착 / 철거 처리 대기",
        _ => "알 수 없는 상태"
    };
}
