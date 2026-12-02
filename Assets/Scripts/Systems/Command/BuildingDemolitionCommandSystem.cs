using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;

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

    public void OnCreate(ref SystemState state)
    {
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
            All = new[] { ComponentType.ReadOnly<GridPosition>(), ComponentType.ReadOnly<BuildingFootprint>(),
                ComponentType.ReadOnly<Direction>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
    }

    public void OnUpdate(ref SystemState state)
    {
        if (_requests.IsEmptyIgnoreFilter && _pending.IsEmptyIgnoreFilter && _preparing.IsEmptyIgnoreFilter) return;
        var end = state.World.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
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
            Released = released, Accepted = accepted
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
    public EntityCommandBuffer ECB;

    public void Execute(ref DroneTaskRequest request)
    {
        if (request.Kind != DroneLogisticsTaskKindEnum.BuildingDemolition ||
            request.Operation != DroneTaskRequestOperationEnum.Create || request.ItemType != ItemTypeEnum.None ||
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
        if (Ends.TryGetComponent(target, out var pair)) ECB.AddComponent<PendingBuildingDemolition>(pair.Partner);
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
