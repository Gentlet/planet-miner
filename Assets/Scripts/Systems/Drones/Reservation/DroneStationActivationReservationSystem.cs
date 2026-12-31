using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

/// <summary>자동 환급 출고가 사용할 수 있는 망별 창고의 현재 재고와 예약으로 환급 전량 수납을 확인한다.</summary>
internal struct DroneRefundActivationSpace
{
    private EntityQuery _demolitions, _automaticRequests, _storages, _networks, _config;

    internal DroneRefundActivationSpace(ref SystemState state)
    {
        _demolitions = state.GetEntityQuery(ComponentType.ReadOnly<DroneDemolitionProgress>());
        _automaticRequests = state.GetEntityQuery(ComponentType.ReadOnly<DroneStationRequest>(), ComponentType.ReadOnly<DroneAutomaticStationRequest>());
        _storages = state.GetEntityQuery(ComponentType.ReadOnly<BuildingIdentity>(), ComponentType.ReadOnly<Storage>(),
            ComponentType.ReadOnly<StorageSlotElement>(), ComponentType.ReadOnly<GridPosition>());
        _networks = state.GetEntityQuery(ComponentType.ReadOnly<DroneStation>(), ComponentType.ReadOnly<DroneStationNetworkDecision>());
        _config = state.GetEntityQuery(ComponentType.ReadOnly<BuildingConstructionMaterialElement>());
    }

    internal bool HasRequests => !_demolitions.IsEmptyIgnoreFilter && !_automaticRequests.IsEmptyIgnoreFilter;

    internal void CollectBlocked(EntityManager manager, Entity registry,
        DynamicBuffer<DroneTaskPendingPublicationElement> selected, NativeHashSet<Entity> blocked)
    {
        using var requests = _automaticRequests.ToEntityArray(Allocator.Temp);
        using var roots = new NativeHashSet<Entity>(4, Allocator.Temp);
        foreach (Entity request in requests)
        {
            if (!manager.HasBuffer<DroneStationActivationOption>(request)) continue;
            foreach (var option in manager.GetBuffer<DroneStationActivationOption>(request, true))
            {
                Entity root = option.Task;
                if (!manager.HasComponent<DroneDemolitionProgress>(root)) continue;
                var progress = manager.GetComponentData<DroneDemolitionProgress>(root);
                if (!progress.AwaitingSpace && progress.AssignedWorkers == 0 && progress.RequiredWorkers > 0)
                    roots.Add(root);
            }
        }
        if (roots.IsEmpty) return;
        // 이미 선택된 집결은 Activation Reservation에서 잔여 수요가 0으로 제한된다.
        foreach (var publication in selected)
        {
            if (publication.Quantity > 0) roots.Remove(publication.Candidate.Task);
        }
        if (roots.IsEmpty) return;
        using var stations = _networks.ToComponentDataArray<DroneStationNetworkDecision>(Allocator.Temp);
        using var stores = _storages.ToEntityArray(Allocator.Temp);
        using var storagesByNetwork = new StorageCandidatesByNetwork(manager, stores);
        using var bounds = new NativeParallelMultiHashMap<Entity, DroneStationActivityBounds>(math.max(1, stations.Length), Allocator.Temp);
        Entity config = _config.IsEmptyIgnoreFilter ? Entity.Null : _config.GetSingletonEntity();
        foreach (Entity root in roots)
        {
            if (!DroneDemolitionUtility.TryGetDemolitionWork(manager, root, out var task)) continue;
            using var costs = DroneDemolitionUtility.ReadRefunds(manager, root, task, config);
            if (costs.IsEmpty) continue;
            using var destinations = DroneTaskNetworkUtility.ReadDemolitionDestinations(manager, task, stations,
                storagesByNetwork, bounds, DroneStationRelocationUtility.IsStationDemolition(manager, task));
            if (!DroneDemolitionStorageUtility.CanFitRefund(manager, registry, destinations, costs, 0, costs[0].Quantity))
                blocked.Add(root);
        }
    }
}

/// <summary>실제 작업 선택 뒤 출고 후보별 잔여 수요 상한을 정한다. 소비는 기체와 재고를 중재하는 Lifecycle Reservation이 맡는다.</summary>
[UpdateInGroup(typeof(DroneReservationGroup))]
[UpdateAfter(typeof(DroneTaskReservationSystem))]
[UpdateBefore(typeof(DroneStationLifecycleReservationSystem))]
public partial struct DroneStationActivationReservationSystem : ISystem
{
    private EntityQuery _requests, _assignments;
    private Entity _candidates;
    public void OnCreate(ref SystemState state)
    {
        _candidates = DroneSchedulingUtility.GetOrCreateCandidates(state.EntityManager);
        _requests = SystemAPI.QueryBuilder().WithAll<DroneStationRequest, DroneAutomaticStationRequest>().WithAllRW<DroneStationActivationOption>().Build();
        _assignments = SystemAPI.QueryBuilder().WithAll<DroneTaskAssignment>().Build();
        state.RequireForUpdate(_requests);
    }
    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        var requests = _requests.ToEntityListAsync(Allocator.TempJob, state.Dependency, out var requestReady);
        var assignments = _assignments.ToEntityListAsync(Allocator.TempJob, state.Dependency, out var assignmentReady);
        var handle = new LimitActivationsJob {
            Requests = requests.AsDeferredJobArray(), AssignmentEntities = assignments.AsDeferredJobArray(), Candidates = _candidates,
            Options = SystemAPI.GetBufferLookup<DroneStationActivationOption>(false),
            Tasks = SystemAPI.GetComponentLookup<DroneLogisticsTask>(true),
            Assignments = SystemAPI.GetComponentLookup<DroneTaskAssignment>(true),
            Demolitions = SystemAPI.GetComponentLookup<DroneDemolitionProgress>(true),
            SpaceBlocks = SystemAPI.GetBufferLookup<DroneDemolitionActivationBlockElement>(true),
            Requirements = SystemAPI.GetComponentLookup<DroneTransportRequirement>(true),
            Progress = SystemAPI.GetComponentLookup<DroneTransportProgress>(true),
            Materials = SystemAPI.GetBufferLookup<ConstructionMaterialRequirementElement>(true),
            Pending = SystemAPI.GetBufferLookup<DroneTaskPendingPublicationElement>(true)
        }.Schedule(JobHandle.CombineDependencies(state.Dependency, JobHandle.CombineDependencies(requestReady, assignmentReady)));
        state.Dependency = JobHandle.CombineDependencies(requests.Dispose(handle), assignments.Dispose(handle));
    }

    [BurstCompile]
    private struct LimitActivationsJob : IJob
    {
        [ReadOnly] public NativeArray<Entity> Requests, AssignmentEntities;
        public Entity Candidates;
        public BufferLookup<DroneStationActivationOption> Options;
        [ReadOnly] public ComponentLookup<DroneLogisticsTask> Tasks;
        [ReadOnly] public ComponentLookup<DroneTaskAssignment> Assignments;
        [ReadOnly] public ComponentLookup<DroneDemolitionProgress> Demolitions;
        [ReadOnly] public BufferLookup<DroneDemolitionActivationBlockElement> SpaceBlocks;
        [ReadOnly] public ComponentLookup<DroneTransportRequirement> Requirements;
        [ReadOnly] public ComponentLookup<DroneTransportProgress> Progress;
        [ReadOnly] public BufferLookup<ConstructionMaterialRequirementElement> Materials;
        [ReadOnly] public BufferLookup<DroneTaskPendingPublicationElement> Pending;
        public void Execute()
        {
            using var demandByTask = new NativeHashMap<Entity, int>(math.max(1, Requests.Length), Allocator.Temp);
            DynamicBuffer<DroneTaskPendingPublicationElement> pending = default;
            foreach (Entity owner in Requests)
            {
                var options = Options[owner];
                for (int i = 0; i < options.Length; i++)
                {
                    var option = options[i];
                    if (!demandByTask.TryGetValue(option.Task, out int available))
                    {
                        available = ReadRemaining(option.Task, ref pending);
                        demandByTask.Add(option.Task, available);
                    }
                    option.DemandLimit = math.min(available, option.DemandLimit);
                    options[i] = option;
                }
            }
        }

        private int ReadRemaining(Entity taskEntity, ref DynamicBuffer<DroneTaskPendingPublicationElement> pending)
        {
            if (!Tasks.TryGetComponent(taskEntity, out var task))
            {
                return 0;
            }
            bool demolition = task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition;
            if (task.State != DroneLogisticsTaskStateEnum.Open &&
                !(demolition && task.Target == taskEntity && task.State == DroneLogisticsTaskStateEnum.ExecutionConfirmed)) return 0;
            if (DroneSchedulingUtility.IsTransportKind(task.Kind))
            {
                var requirement = Requirements[taskEntity];
                var progress = Progress[taskEntity];
                return (int)math.max(0L, (long)requirement.Quantity - progress.DeliveredQuantity - progress.ReservedQuantity);
            }
            if (task.Kind == DroneLogisticsTaskKindEnum.ConstructionSupply)
            {
                int amount = 0;
                foreach (var row in Materials[task.Target])
                    if (row.ItemType == task.ItemType) amount += row.RemainingToReserve;
                return amount;
            }
            foreach (Entity owner in AssignmentEntities)
            {
                var assignment = Assignments[owner];
                bool sameTarget = task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition
                    ? assignment.Task == taskEntity : assignment.Source == task.Target;
                if (sameTarget &&
                    !DroneSchedulingUtility.IsTerminal(assignment.State)) return 0;
            }
            if (!pending.IsCreated)
            {
                pending = Pending[Candidates];
            }
            foreach (var publication in pending)
            {
                bool sameTarget = task.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition
                    ? publication.Candidate.Task == taskEntity : publication.Candidate.Source == task.Target;
                if (sameTarget && (publication.Quantity > 0 || publication.PublicationQueued)) return 0;
            }
            if (!demolition) return 1;
            foreach (var block in SpaceBlocks[Candidates])
            {
                if (block.Task == taskEntity) return 0;
            }
            return Demolitions.TryGetComponent(taskEntity, out var demolitionProgress) && !demolitionProgress.AwaitingSpace
                ? demolitionProgress.RequiredWorkers : 0;
        }
    }
}
