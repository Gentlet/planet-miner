using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: Synchronization에서 살아 있는 자원 노드의 셀→엔티티 인덱스를 재구축한다.
/// 입력·생성자: ResourceGenerationCommandSystem의 생성과 MinerExecutionSystem의 고갈 삭제가 반영된 ResourceNode·GridPosition.
/// 출력·소유권: 첫 실행 또는 자원 구성/위치 변경 시 맵을 Clear→병렬 등록하고 Fence에 최종 Writer를 게시한다.
/// 이용·가시화: 배치 검증, 채굴 준비, 타일 Presentation과 개발 검증이 최종 Writer에 의존해 읽는다.
/// 정리: 첫 게시 또는 변경 감지 후 자원이 0개면 Clear만 게시한다. 재할당/종료 전 Fence를 완료하고 종료 시 맵을 Dispose한다. ECB 기록은 없다.
/// </summary>
[UpdateInGroup(typeof(SynchronizationGroup))]
[BurstCompile]
public partial struct ResourceSpatialSyncSystem : ISystem
{
    private int _mapCapacity;
    private EntityQuery _resourceQuery;
    private int _publishedResourceOrderVersion;
    private bool _hasPublishedIndex;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        _mapCapacity = 1024;
        var map = new NativeParallelHashMap<int2, Entity>(_mapCapacity, Allocator.Persistent);

        var singletonEntity = state.EntityManager.CreateEntity();
        state.EntityManager.AddComponentData(singletonEntity, new ResourceSpatialIndex
        {
            Map = map
        });
        state.EntityManager.AddComponentData(singletonEntity, new ResourceSpatialIndexFence());

        _resourceQuery = SystemAPI.QueryBuilder()
            .WithAll<ResourceNode, GridPosition>()
            .Build();
    }

    [BurstCompile]
    public void OnDestroy(ref SystemState state)
    {
        if (SystemAPI.TryGetSingletonRW<ResourceSpatialIndexFence>(out var fence))
        {
            fence.ValueRW.State.Complete();
        }

        if (SystemAPI.TryGetSingleton<ResourceSpatialIndex>(out var index))
        {
            if (index.Map.IsCreated)
            {
                index.Map.Dispose();
            }
        }
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        if (!SystemAPI.HasSingleton<ResourceSpatialIndex>() || !SystemAPI.HasSingleton<ResourceSpatialIndexFence>())
        {
            _hasPublishedIndex = false;
            return;
        }

        // 노드 구성은 순서 버전으로 확인한다. 위치 쓰기는 청크의 변경 버전으로 보수적으로 감지한다.
        int orderVersion = state.EntityManager.GetComponentOrderVersion<ResourceNode>();
        if (_hasPublishedIndex && _publishedResourceOrderVersion == orderVersion && !HasPositionChanges())
        {
            return;
        }

        ref var fence = ref SystemAPI.GetSingletonRW<ResourceSpatialIndexFence>().ValueRW;
        var index = SystemAPI.GetSingleton<ResourceSpatialIndex>();

        int count = _resourceQuery.CalculateEntityCount();
        if (_mapCapacity < count)
        {
            fence.State.Complete();
            int newCapacity = math.max(1024, count * 2);
            index.Map.Capacity = newCapacity;
            _mapCapacity = newCapacity;
        }

        // Native 맵 Clear는 ECS 값 의존성만으로 보호되지 않는다. 기존 Reader/Writer를 Fence로 함께 기다린다.
        // Writer 의존성: 마지막 Writer와 이전 모든 Readers 완료 대기
        var writerDep = fence.State.GetWriterDependency();

        // 1. ClearJob 비동기 스케줄링
        var clearJob = new ClearSpatialMapJob<int2, Entity>
        {
            Map = index.Map
        };
        var clearHandle = clearJob.Schedule(writerDep);

        JobHandle writerHandle = clearHandle;
        if (count > 0)
        {
            var populateDep = JobHandle.CombineDependencies(clearHandle, state.Dependency);
            var populateJob = new PopulateResourceSpatialIndexJob
            {
                Writer = index.Map.AsParallelWriter()
            };
            writerHandle = populateJob.ScheduleParallel(_resourceQuery, populateDep);
        }

        fence.State.SetWriter(writerHandle);
        state.Dependency = writerHandle;
        _publishedResourceOrderVersion = orderVersion;
        _hasPublishedIndex = true;
    }

    private bool HasPositionChanges()
    {
        _resourceQuery.SetChangedVersionFilter(ComponentType.ReadOnly<GridPosition>());
        bool changed = !_resourceQuery.IsEmpty;
        _resourceQuery.ResetFilter();
        return changed;
    }
}

/// <summary>
/// 자원 노드 엔티티들을 자원 공간 해시맵에 병렬 등록하는 Burst Job.
/// </summary>
[BurstCompile]
public partial struct PopulateResourceSpatialIndexJob : IJobEntity
{
    public NativeParallelHashMap<int2, Entity>.ParallelWriter Writer;

    public void Execute(Entity entity, in GridPosition gridPos, in ResourceNode resourceNode)
    {
        Writer.TryAdd(gridPos.Value, entity);
    }
}
