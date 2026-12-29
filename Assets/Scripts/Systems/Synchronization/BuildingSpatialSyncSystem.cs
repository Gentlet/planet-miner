using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: Synchronization에서 현장/완공 건물의 회전 footprint 전체 점유를 BuildingSpatialIndex로 재구축한다.
/// 입력·생성자: 배치/완공/철거가 반영한 BuildingIdentity, 방향 적용 전 BuildingFootprint, GridPosition 및 선택적 Direction.
/// 출력·소유권: 첫 게시, 점유 변경 감지 또는 원본 Writer 진행 중에는 맵을 재구축한다. 원본은 읽고 최종 Writer만 Fence에 게시한다.
/// 이용·가시화: 다음 배치 검증/건물 입고 판단이 Fence를 통해 현재 점유를 읽는다. Command 삭제 직후의 이전 점유는 이 재구축 전까지 남는다.
/// 정리: 갱신 시 대상이 없으면 Clear만 게시한다. 용량은 건물 수가 아닌 점유 면적 합으로 확보하고 재할당/종료 전 Fence를 완료한 뒤 종료 시 맵을 Dispose한다.
/// </summary>
[UpdateInGroup(typeof(SynchronizationGroup))]
[BurstCompile]
public partial struct BuildingSpatialSyncSystem : ISystem
{
    private int _mapCapacity;
    private EntityQuery _buildingQuery;
    private EntityQuery _allFootprints;
    private int _publishedBuildingOrderVersion;
    private int _publishedSiteOrderVersion;
    private bool _hasPublishedIndex;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        _mapCapacity = 1024;
        var map = new NativeParallelHashMap<int2, BuildingInfo>(_mapCapacity, Allocator.Persistent);

        var singletonEntity = state.EntityManager.CreateEntity();
        state.EntityManager.AddComponentData(singletonEntity, new BuildingSpatialIndex
        {
            Map = map
        });
        state.EntityManager.AddComponentData(singletonEntity, new BuildingSpatialIndexFence());
        state.EntityManager.AddBuffer<InactiveBuildingFootprint>(singletonEntity);

        _allFootprints = SystemAPI.QueryBuilder()
            .WithAny<BuildingIdentity, ConstructionSite>()
            .WithAll<BuildingFootprint, GridPosition>()
            .WithOptions(EntityQueryOptions.IncludeDisabledEntities).Build();
        _buildingQuery = SystemAPI.QueryBuilder()
            .WithAny<BuildingIdentity, ConstructionSite>()
            .WithAll<BuildingFootprint, GridPosition>()
            .AddAdditionalQuery()
            .WithAll<UndergroundEndpoint, Disabled, BuildingFootprint, GridPosition>()
            .WithAny<BuildingIdentity, ConstructionSite>()
            .WithOptions(EntityQueryOptions.IncludeDisabledEntities).Build();
    }

    [BurstCompile]
    public void OnDestroy(ref SystemState state)
    {
        if (SystemAPI.TryGetSingletonRW<BuildingSpatialIndexFence>(out var fence))
        {
            fence.ValueRW.State.Complete();
        }

        if (SystemAPI.TryGetSingleton<BuildingSpatialIndex>(out var index))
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
        if (!SystemAPI.HasSingleton<BuildingSpatialIndex>() || !SystemAPI.HasSingleton<BuildingSpatialIndexFence>())
        {
            _hasPublishedIndex = false;
            return;
        }

        // 순서 버전은 구성을, 청크 변경 버전은 점유 입력에 대한 쓰기를 보수적으로 감지한다.
        int buildingOrderVersion = state.EntityManager.GetComponentOrderVersion<BuildingIdentity>();
        int siteOrderVersion = state.EntityManager.GetComponentOrderVersion<ConstructionSite>();
        if (CanReuseIndex(ref state, buildingOrderVersion, siteOrderVersion))
        {
            return;
        }

        ref var fence = ref SystemAPI.GetSingletonRW<BuildingSpatialIndexFence>().ValueRW;
        var index = SystemAPI.GetSingleton<BuildingSpatialIndex>();

        // 물류 맵이 비어도 비활성 설비가 남아 있을 수 있다. 배치 전용 점유도 같은 원본 시점에 공개한다.
        RefreshInactiveFootprints(ref state);
        int count = _buildingQuery.CalculateEntityCount();
        if (count == 0)
        {
            // 건물이 없어도 맵은 비워져야 함 (비동기 ClearJob)
            var clearDep = fence.State.GetWriterDependency();
            var clearOnlyJob = new ClearSpatialMapJob<int2, BuildingInfo>
            {
                Map = index.Map
            };
            var clearOnlyHandle = clearOnlyJob.Schedule(clearDep);
            PublishIndex(ref state, ref fence.State, clearOnlyHandle, buildingOrderVersion, siteOrderVersion);
            return;
        }

        // 건물 점유 타일 수(Footprint 면적) 총합 기준 필요 용량 산출 및 안전 확장
        // 비활성 지하 끝도 지상 한 칸을 계속 점유한다. 활성 다칸 건물의 추가 면적만 더한다.
        int requiredCapacity = count;
        foreach (var footprint in SystemAPI.Query<RefRO<BuildingFootprint>>().WithAll<GridPosition>().WithAny<BuildingIdentity, ConstructionSite>())
        {
            int2 size = math.max(footprint.ValueRO.Size, new int2(1, 1));
            requiredCapacity += size.x * size.y - 1;
        }

        if (_mapCapacity < requiredCapacity)
        {
            fence.State.Complete();
            int newCapacity = math.max(1024, requiredCapacity * 2);
            index.Map.Capacity = newCapacity;
            _mapCapacity = newCapacity;
        }

        // 회전은 footprint 면적을 바꾸지 않는다. 등록은 회전된 셀을 사용하며 맵 Clear는 기존 Reader/Writer를 Fence로 기다린다.
        // Writer 의존성: 마지막 Writer와 이전 모든 Readers 완료 대기
        var writerDep = fence.State.GetWriterDependency();

        // 1. ClearJob 비동기 스케줄링
        var clearJob = new ClearSpatialMapJob<int2, BuildingInfo>
        {
            Map = index.Map
        };
        var clearHandle = clearJob.Schedule(writerDep);

        // 2. PopulateJob 스케줄링 (Clear 완료 및 state.Dependency 결합)
        var populateDep = JobHandle.CombineDependencies(clearHandle, state.Dependency);
        var populateJob = new PopulateBuildingSpatialIndexJob
        {
            Writer = index.Map.AsParallelWriter(),
            Directions = SystemAPI.GetComponentLookup<Direction>(true),
            Identities = SystemAPI.GetComponentLookup<BuildingIdentity>(true)
        };

        var populateHandle = populateJob.ScheduleParallel(_buildingQuery, populateDep);

        PublishIndex(ref state, ref fence.State, populateHandle, buildingOrderVersion, siteOrderVersion);
    }

    private void RefreshInactiveFootprints(ref SystemState state)
    {
        var inactive = SystemAPI.GetSingletonBuffer<InactiveBuildingFootprint>();
        inactive.Clear();
        var directions = SystemAPI.GetComponentLookup<Direction>(true);
        foreach (var (footprint, position, entity) in SystemAPI.Query<RefRO<BuildingFootprint>, RefRO<GridPosition>>()
                     .WithAll<Disabled>().WithAny<BuildingIdentity, ConstructionSite>()
                     .WithNone<UndergroundEndpoint>().WithOptions(EntityQueryOptions.IncludeDisabledEntities)
                     .WithEntityAccess())
        {
            var direction = BuildingFootprintUtility.GetFootprintDirection(directions, entity);
            inactive.Add(new InactiveBuildingFootprint
            {
                Origin = position.ValueRO.Value,
                Size = footprint.ValueRO.GetEffectiveSize(direction),
                IsSite = SystemAPI.HasComponent<ConstructionSite>(entity)
            });
        }
    }

    private bool CanReuseIndex(ref SystemState state, int buildingOrderVersion, int siteOrderVersion)
    {
        if (!_hasPublishedIndex || _publishedBuildingOrderVersion != buildingOrderVersion ||
            _publishedSiteOrderVersion != siteOrderVersion)
        {
            return false;
        }
        // 재사용 검사에서는 원본 Writer를 기다리지 않는다. 재구축 시 비활성 점유와 면적을
        // 메인 스레드에서 읽을 때는 해당 컴포넌트의 Writer 완료를 기다릴 수 있다.
        if (!state.Dependency.IsCompleted)
        {
            return false;
        }
        state.CompleteDependency();

        uint previousVersion = state.LastSystemVersion;
        var footprints = SystemAPI.GetComponentTypeHandle<BuildingFootprint>(true);
        var positions = SystemAPI.GetComponentTypeHandle<GridPosition>(true);
        var directions = SystemAPI.GetComponentTypeHandle<Direction>(true);
        var identities = SystemAPI.GetComponentTypeHandle<BuildingIdentity>(true);
        using var chunks = _allFootprints.ToArchetypeChunkArray(Allocator.Temp);
        foreach (var chunk in chunks)
        {
            if (chunk.DidChange(ref footprints, previousVersion) ||
                chunk.DidChange(ref positions, previousVersion) ||
                (chunk.Has(ref directions) && chunk.DidChange(ref directions, previousVersion)) ||
                (chunk.Has(ref identities) && chunk.DidChange(ref identities, previousVersion)))
            {
                return false;
            }
        }
        return true;
    }

    private void PublishIndex(ref SystemState state, ref NativeContainerFence fence, JobHandle writerHandle,
        int buildingOrderVersion, int siteOrderVersion)
    {
        fence.SetWriter(writerHandle);
        state.Dependency = writerHandle;
        _publishedBuildingOrderVersion = buildingOrderVersion;
        _publishedSiteOrderVersion = siteOrderVersion;
        _hasPublishedIndex = true;
    }
}

/// <summary>
/// 건물 엔티티들을 회전 스왑이 반영된 다중 타일 단위로 건물 공간 해시맵에 병렬 등록하는 Burst Job.
/// </summary>
[BurstCompile]
public partial struct PopulateBuildingSpatialIndexJob : IJobEntity
{
    public NativeParallelHashMap<int2, BuildingInfo>.ParallelWriter Writer;
    [ReadOnly] public ComponentLookup<BuildingIdentity> Identities;
    [ReadOnly] public ComponentLookup<Direction> Directions;

    public void Execute(
        Entity entity,
        in BuildingFootprint footprint,
        in GridPosition pos)
    {
        var direction = BuildingFootprintUtility.GetFootprintDirection(Directions, entity);
        int2 effectiveSize = footprint.GetEffectiveSize(direction);
        int buildingId = Identities.TryGetComponent(entity, out var identity) ? identity.BuildingId : 0;
        var info = new BuildingInfo(entity, direction, buildingId, pos.Value);

        for (int y = 0; y < effectiveSize.y; y++)
        {
            for (int x = 0; x < effectiveSize.x; x++)
            {
                Writer.TryAdd(pos.Value + new int2(x, y), info);
            }
        }
    }
}
