using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;

/// <summary>EndCommand 전까지 설정 명령이 참조하는 이번 Command의 철거 승인 대상이다.</summary>
internal struct ApprovedDemolitionTarget : IBufferElementData
{
    public Entity Target;

    public static bool Contains(in DynamicBuffer<ApprovedDemolitionTarget> approvals, Entity target)
    {
        if (!approvals.IsCreated) return false;
        for (int i = 0; i < approvals.Length; i++)
        {
            if (approvals[i].Target == target) return true;
        }
        return false;
    }
}

/// <summary>
/// Command가 완공 건물 철거를 승인한다. 일반 건물은 즉시 중단하고 정거장은 충전을 유지하는 준비 상태로 시작한다.
/// 드론 확인 전에는 건물을 보존하며 취소된 root의 중단 상태도 이 소유자가 다음 EndCommand에 해제한다.
/// </summary>
[UpdateInGroup(typeof(CommandGroup))]
public partial struct BuildingDemolitionCommandSystem : ISystem
{
    private EntityQuery _requests;
    private EntityQuery _pending;
    private EntityQuery _preparing;
    private EntityQuery _targetsWithGeometry;
    private EntityQuery _stationTargets;
    private Entity _approvalOwner;

    public void OnCreate(ref SystemState state)
    {
        _approvalOwner = state.EntityManager.CreateEntity(typeof(ApprovedDemolitionTarget));
        _requests = SystemAPI.QueryBuilder().WithAllRW<DroneTaskRequest>().Build();
        _pending = SystemAPI.QueryBuilder().WithAll<PendingBuildingDemolition>()
            .WithOptions(EntityQueryOptions.IncludeDisabledEntities).Build();
        _preparing = state.GetEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<PreparingStationDemolition>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        _stationTargets = state.GetEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<DroneStation>(), ComponentType.ReadOnly<DroneStationStorage>(),
                ComponentType.ReadOnly<Storage>(), ComponentType.ReadOnly<StorageSlotElement>(),
                ComponentType.ReadOnly<DockedDroneElement>(), ComponentType.ReadOnly<DroneStationNetworkDecision>(),
                ComponentType.ReadOnly<DroneStationReservedSlotElement>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        _targetsWithGeometry = state.GetEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<GridPosition>(), ComponentType.ReadOnly<BuildingFootprint>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
    }

    public void OnDestroy(ref SystemState state)
    {
        state.EntityManager.DestroyEntity(_approvalOwner);
    }

    public void OnUpdate(ref SystemState state)
    {
        // 독립 World에서 EndCommand를 처음 만들면 구조가 바뀔 수 있으므로 버퍼보다 먼저 확보한다.
        var end = state.World.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
        // 요청이 없는 틱에도 이전 승인으로 설정 변경을 막지 않는다.
        var approvals = SystemAPI.GetBuffer<ApprovedDemolitionTarget>(_approvalOwner);
        approvals.Clear();
        if (_requests.IsEmptyIgnoreFilter && _pending.IsEmptyIgnoreFilter && _preparing.IsEmptyIgnoreFilter) return;
        var ecb = end.CreateCommandBuffer();
        var released = new NativeParallelHashSet<Entity>(System.Math.Max(1, _pending.CalculateEntityCount() + _preparing.CalculateEntityCount()), Allocator.TempJob);
        var accepted = new NativeParallelHashSet<Entity>(System.Math.Max(1, _requests.CalculateEntityCount()), Allocator.TempJob);
        var tasks = SystemAPI.GetComponentLookup<DroneLogisticsTask>(true);
        var confirmations = SystemAPI.GetComponentLookup<BuildingDemolitionExecutionRequest>(true);
        var release = new ReleaseEndedBuildingDemolitionJob
        {
            Tasks = tasks,
            Ends = SystemAPI.GetComponentLookup<UndergroundEndpoint>(true),
            Confirmations = confirmations,
            Released = released, ECB = ecb
        }.Schedule(_pending, state.Dependency);
        release = new ReleaseEndedStationDemolitionJob
        {
            Tasks = tasks,
            Confirmations = confirmations,
            Released = released, ECB = ecb
        }.Schedule(_preparing, release);
        // 같은 승인 버퍼와 중복 검사 집합에 쓰므로 요청을 순차 처리한다.
        var handle = new ValidateBuildingDemolitionJob
        {
            ECB = ecb,
            Ends = SystemAPI.GetComponentLookup<UndergroundEndpoint>(true),
            Buildings = SystemAPI.GetComponentLookup<BuildingIdentity>(true),
            Stations = SystemAPI.GetComponentLookup<DroneStation>(true),
            Indestructible = SystemAPI.GetComponentLookup<IndestructibleBuilding>(true),
            Prefabs = SystemAPI.GetComponentLookup<Prefab>(true),
            Pending = SystemAPI.GetComponentLookup<PendingBuildingDemolition>(true),
            Preparing = SystemAPI.GetComponentLookup<PreparingStationDemolition>(true),
            Results = SystemAPI.GetBufferLookup<ProductResult>(),
            TargetShape = _targetsWithGeometry.GetEntityQueryMask(),
            StationShape = _stationTargets.GetEntityQueryMask(),
            Released = released, Accepted = accepted, Approvals = approvals
        }.Schedule(_requests, release);
        end.AddJobHandleForProducer(handle);
        state.Dependency = JobHandle.CombineDependencies(released.Dispose(handle), accepted.Dispose(handle));
    }
}

[BurstCompile]
public partial struct ReleaseEndedBuildingDemolitionJob : IJobEntity
{
    [ReadOnly] public ComponentLookup<UndergroundEndpoint> Ends;
    [ReadOnly] public ComponentLookup<DroneLogisticsTask> Tasks;
    [ReadOnly] public ComponentLookup<BuildingDemolitionExecutionRequest> Confirmations;
    public NativeParallelHashSet<Entity> Released;
    public EntityCommandBuffer ECB;

    public void Execute(Entity entity, in PendingBuildingDemolition pending)
    {
        if (pending.Task == Entity.Null || Confirmations.HasComponent(pending.Task)) return;
        if (Tasks.TryGetComponent(pending.Task, out var task))
        {
            var state = task.State;
            if (state != DroneLogisticsTaskStateEnum.Cancelled && state != DroneLogisticsTaskStateEnum.Closed) return;
        }
        Released.Add(entity);
        ECB.RemoveComponent<PendingBuildingDemolition>(entity);
        if (Ends.TryGetComponent(entity, out var end) && end.IsEntrance) ECB.RemoveComponent<PendingBuildingDemolition>(end.Partner);
    }
}

[BurstCompile]
public partial struct ValidateBuildingDemolitionJob : IJobEntity
{
    public EntityQueryMask TargetShape;
    public EntityQueryMask StationShape;
    [ReadOnly] public ComponentLookup<UndergroundEndpoint> Ends;
    [ReadOnly] public ComponentLookup<BuildingIdentity> Buildings;
    [ReadOnly] public ComponentLookup<DroneStation> Stations;
    [ReadOnly] public ComponentLookup<IndestructibleBuilding> Indestructible;
    [ReadOnly] public ComponentLookup<Prefab> Prefabs;
    [ReadOnly] public ComponentLookup<PendingBuildingDemolition> Pending;
    [ReadOnly] public ComponentLookup<PreparingStationDemolition> Preparing;
    public BufferLookup<ProductResult> Results;
    [ReadOnly] public NativeParallelHashSet<Entity> Released;
    public NativeParallelHashSet<Entity> Accepted;
    internal DynamicBuffer<ApprovedDemolitionTarget> Approvals;
    public EntityCommandBuffer ECB;

    public void Execute(ref DroneTaskRequest request)
    {
        if (request.Kind != DroneLogisticsTaskKindEnum.BuildingDemolition ||
            request.Operation != DroneTaskRequestOperationEnum.Create || request.ItemType != ItemIndex.None ||
            request.Quantity != 0) return;
        Entity target = request.Target;
        if (Ends.TryGetComponent(target, out var end) && !end.IsEntrance)
        {
            target = end.Partner;
            request.Target = target;
        }
        if (target == Entity.Null)
        {
            return;
        }
        if (!Buildings.HasComponent(target))
        {
            return;
        }
        if (!TargetShape.MatchesIgnoreFilter(target)) return;
        if (Prefabs.HasComponent(target) || Indestructible.HasComponent(target)) return;
        bool station = Stations.HasComponent(target);
        if (station && !StationShape.MatchesIgnoreFilter(target)) return;
        if (Pending.HasComponent(target) && !Released.Contains(target)) return;
        if (Preparing.HasComponent(target) && !Released.Contains(target)) return;
        if (!Accepted.Add(target)) return;
        Approvals.Add(new ApprovedDemolitionTarget { Target = target });
        if (station)
        {
            ECB.AddComponent<PreparingStationDemolition>(target);
            return;
        }
        if (Results.TryGetBuffer(target, out var results))
        {
            results.Clear();
        }
        ECB.AddComponent<PendingBuildingDemolition>(target);
        if (Ends.TryGetComponent(target, out var pair))
        {
            Approvals.Add(new ApprovedDemolitionTarget { Target = pair.Partner });
            ECB.AddComponent<PendingBuildingDemolition>(pair.Partner);
        }
    }


}

[BurstCompile]
public partial struct ReleaseEndedStationDemolitionJob : IJobEntity
{
    [ReadOnly] public ComponentLookup<DroneLogisticsTask> Tasks;
    [ReadOnly] public ComponentLookup<BuildingDemolitionExecutionRequest> Confirmations;
    public NativeParallelHashSet<Entity> Released;
    public EntityCommandBuffer ECB;

    public void Execute(Entity entity, in PreparingStationDemolition preparing)
    {
        if (preparing.Task == Entity.Null || Confirmations.HasComponent(preparing.Task)) return;
        if (Tasks.TryGetComponent(preparing.Task, out var task))
        {
            var state = task.State;
            if (state != DroneLogisticsTaskStateEnum.Cancelled && state != DroneLogisticsTaskStateEnum.Closed) return;
        }
        Released.Add(entity);
        ECB.RemoveComponent<PreparingStationDemolition>(entity);
    }
}
