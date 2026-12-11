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
        public readonly ulong Sequence;
        public readonly DroneLogisticsTaskKindEnum Kind;
        public readonly DroneLogisticsTaskStateEnum State;
        public readonly ItemTypeEnum Item;
        public readonly int WorkerCount;
        public readonly bool Settling;
        public readonly string Progress;
        public readonly string Target;
        public readonly bool CanSelectTarget;

        public Row(Entity entity, in DroneLogisticsTask task, int workerCount, string progress, string target, bool selectable)
        {
            Task = entity;
            Sequence = task.CreationSequence;
            Kind = task.Kind;
            State = task.State;
            Item = task.ItemType;
            WorkerCount = workerCount;
            Settling = workerCount > 0 && (task.State == DroneLogisticsTaskStateEnum.Closed ||
                task.State == DroneLogisticsTaskStateEnum.Cancelled);
            Progress = progress;
            Target = target;
            CanSelectTarget = selectable;
        }
    }

    private static readonly Comparison<Row> CompareCreationOrder = (left, right) => left.Sequence.CompareTo(right.Sequence);
    private readonly Dictionary<Entity, int> _workerCounts = new();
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
        _world = null;
        Rows.Clear();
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
            _world = null;
            Rows.Clear();
        }
    }

    public override void Refresh()
    {
        Rows.Clear();
        _world = World.DefaultGameObjectInjectionWorld;
        if (HasWorld)
        {
            ReadRows(_world.EntityManager);
        }
        Changed?.Invoke();
    }

    private void ReadRows(EntityManager manager)
    {
        using var tasks = manager.CreateEntityQuery(ComponentType.ReadOnly<DroneLogisticsTask>());
        if (tasks.IsEmpty)
        {
            return;
        }

        _workerCounts.Clear();
        using var assignments = manager.CreateEntityQuery(ComponentType.ReadOnly<DroneTaskAssignment>());
        using var workers = assignments.ToComponentDataArray<DroneTaskAssignment>(Allocator.Temp);
        foreach (var assignment in workers)
        {
            if (DroneSchedulingUtility.IsTerminal(assignment.State))
            {
                continue;
            }
            _workerCounts.TryGetValue(assignment.Task, out int count);
            _workerCounts[assignment.Task] = count + 1;
        }

        using var buildings = manager.CreateEntityQuery(
            ComponentType.ReadOnly<BuildingConfig>(), ComponentType.ReadOnly<BuildingConfigElement>());
        var configs = buildings.HasSingleton<BuildingConfig>()
            ? manager.GetBuffer<BuildingConfigElement>(buildings.GetSingletonEntity(), true) : default;
        using var roots = tasks.ToEntityArray(Allocator.Temp);
        foreach (Entity root in roots)
        {
            var task = manager.GetComponentData<DroneLogisticsTask>(root);
            _workerCounts.TryGetValue(root, out int count);
            string target = ReadTarget(manager, root, task, configs, out bool selectable);
            Rows.Add(new Row(root, task, count, ReadProgress(manager, root, task), target, selectable));
        }
        Rows.Sort(CompareCreationOrder);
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
            return $"운반 완료 {delivered:N0} / {required:N0}개";
        }
        if (task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition && task.Target == root &&
            manager.HasBuffer<DroneDemolitionRefundElement>(root) &&
            !manager.GetBuffer<DroneDemolitionRefundElement>(root, true).IsEmpty)
        {
            return "철거 환급품 인계 대기";
        }
        return string.Empty;
    }

    private static string ReadTarget(EntityManager manager, Entity root, in DroneLogisticsTask task,
        DynamicBuffer<BuildingConfigElement> buildings, out bool selectable)
    {
        Entity target = task.Target;
        selectable = CanSelect(manager, target);
        if (!DroneSchedulingUtility.IsActiveEntity(manager, target))
        {
            return "대상 없음";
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

        if (!manager.HasComponent<GridPosition>(target))
        {
            return name;
        }
        var cell = manager.GetComponentData<GridPosition>(target).Value;
        return $"{name} / 셀 ({cell.x}, {cell.y})";
    }

    private static string BuildingName(DynamicBuffer<BuildingConfigElement> buildings, int id)
    {
        return buildings.IsCreated && BuildingConfigLookupUtility.TryGetConfig(buildings, id, out var building)
            ? PlanetMinerUiNames.Building(building.DisplayName.ToString()) : "건물";
    }

    private static bool CanSelect(EntityManager manager, Entity target)
    {
        if (!DroneSchedulingUtility.IsActiveEntity(manager, target))
        {
            return false;
        }
        if (manager.HasComponent<ConstructionSite>(target))
        {
            return manager.HasComponent<GridPosition>(target) && manager.HasComponent<PlacementStamp>(target) &&
                (manager.GetComponentData<ConstructionSite>(target).Flags & ConstructionSiteFlags.Cancelled) == 0;
        }
        return manager.HasComponent<BuildingIdentity>(target) ||
            (manager.HasComponent<ItemIdentity>(target) && !DroneSchedulingUtility.HasDestroy(manager, target));
    }

    public bool SelectTarget(Entity task)
    {
        if (!isActiveAndEnabled || !HasWorld || !ReferenceEquals(_world, World.DefaultGameObjectInjectionWorld))
        {
            return false;
        }

        var manager = _world.EntityManager;
        if (!DroneSchedulingUtility.IsActiveEntity(manager, task) || !manager.HasComponent<DroneLogisticsTask>(task))
        {
            return false;
        }

        Entity target = manager.GetComponentData<DroneLogisticsTask>(task).Target;
        return _selection != null && CanSelect(manager, target) && _selection.SelectEntity(_world, target);
    }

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
        DroneLogisticsTaskStateEnum.Open => "진행 가능",
        DroneLogisticsTaskStateEnum.Closed => "종료",
        DroneLogisticsTaskStateEnum.Cancelled => "취소",
        DroneLogisticsTaskStateEnum.ExecutionConfirmed => "실행 확정",
        _ => "알 수 없는 상태"
    };
}
