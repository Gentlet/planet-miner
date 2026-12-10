using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>
/// 역할·목적: 남은 현장의 바닥 정리 상태와 실제 도착 자재로 완공 여부를 판단한다. 취소는 Command에서 먼저 확정된다.
/// 처리 단계: BuildingStateApply 마지막. 현장 도착량과 월드 아이템의 위치 및 삭제 예정 여부를 읽는다.
/// 출력·소유권: AwaitingItemClearance를 갱신하고 공통 SpawnBuilding으로 완공 건물을 직접 생성한다. 공급/예약 정산은 드론 관리 소유자에게 둔다.
/// 정리·가시화: 건물이 생성될 때만 도착 수량을 보유한 현장 삭제를 EndBuilding에 기록한다. 공간 인덱스는 Synchronization에서 갱신한다.
/// 현장 내부 새 World Spawn/드론 방출은 해당 생산 경계가 막으므로 예정 월드 위치를 별도 원본으로 보관하지 않는다.
/// </summary>
[UpdateInGroup(typeof(BuildingStateApplyGroup), OrderLast = true)]
public partial struct ConstructionLifecycleApplySystem : ISystem
{
    private EntityQuery _siteQuery;
    private EntityQuery _prefabDbQuery;
    private EntityQuery _buildingConfigQuery;
    private EntityQuery _worldItemQuery;
    private ComponentLookup<DestroyItemRequest> _destroyRequestLookup;

    private ComponentLookup<PlacementStamp> _stampLookup;
    private BufferLookup<BuildingPrefabElement> _prefabBufferLookup;
    private BufferLookup<BuildingConfigElement> _configBufferLookup;

    public void OnCreate(ref SystemState state)
    {
        _siteQuery = SystemAPI.QueryBuilder()
            .WithAllRW<ConstructionSite>()
            .WithAll<GridPosition, BuildingFootprint>()
            .WithAll<ConstructionMaterialRequirementElement>()
            .Build();

        _prefabDbQuery = SystemAPI.QueryBuilder()
            .WithAll<BuildingPrefabElement>()
            .Build();

        _buildingConfigQuery = SystemAPI.QueryBuilder()
            .WithAll<BuildingConfig, BuildingConfigElement>()
            .Build();

        _worldItemQuery = state.GetEntityQuery(ComponentType.ReadOnly<ItemIdentity>(),
            ComponentType.ReadOnly<GridPosition>());
        _destroyRequestLookup = state.GetComponentLookup<DestroyItemRequest>(true);

        _stampLookup = state.GetComponentLookup<PlacementStamp>(true);
        _prefabBufferLookup = state.GetBufferLookup<BuildingPrefabElement>(true);
        _configBufferLookup = state.GetBufferLookup<BuildingConfigElement>(true);
    }

    public void OnUpdate(ref SystemState state)
    {
        if (_siteQuery.IsEmptyIgnoreFilter)
        {
            return;
        }

        var ecbSystem = state.World.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
        var ecb = ecbSystem.CreateCommandBuffer();

        _stampLookup.Update(ref state);
        _prefabBufferLookup.Update(ref state);
        _configBufferLookup.Update(ref state);
        _destroyRequestLookup.Update(ref state);
        // 현재 월드 원본으로 이번 완공 검사 전용 점유 셀을 모은다. 직전 Synchronization 맵에는 이번 틱 이동이 없다.
        int itemCount = _worldItemQuery.CalculateEntityCount();
        var occupiedCells = new NativeParallelHashSet<int2>(math.max(1, itemCount), Allocator.TempJob);
        var cellsReady = new CollectConstructionObstaclesJob
        {
            OccupiedCells = occupiedCells.AsParallelWriter(),
            DestroyRequests = _destroyRequestLookup
        }.ScheduleParallel(_worldItemQuery, state.Dependency);

        Entity prefabDbEntity = _prefabDbQuery.IsEmptyIgnoreFilter ? Entity.Null : _prefabDbQuery.GetSingletonEntity();
        Entity configEntity = _buildingConfigQuery.IsEmptyIgnoreFilter ? Entity.Null : _buildingConfigQuery.GetSingletonEntity();

        var completionJob = new ConstructionCompletionApplyJob
        {
            EntityHandle = SystemAPI.GetEntityTypeHandle(),
            ConstructionSiteHandle = SystemAPI.GetComponentTypeHandle<ConstructionSite>(false),
            GridPositionHandle = SystemAPI.GetComponentTypeHandle<GridPosition>(true),
            Directions = SystemAPI.GetComponentLookup<Direction>(true),
            BuildingFootprintHandle = SystemAPI.GetComponentTypeHandle<BuildingFootprint>(true),
            ConstructionMaterialRequirementElementHandle = SystemAPI.GetBufferTypeHandle<ConstructionMaterialRequirementElement>(true),
            ECB = ecb,
            PrefabDbEntity = prefabDbEntity,
            ConfigEntity = configEntity,
            StampLookup = _stampLookup,
            PrefabBufferLookup = _prefabBufferLookup,
            ConfigBufferLookup = _configBufferLookup,
            PrefabPostTransforms = SystemAPI.GetComponentLookup<PostTransformMatrix>(true),
            PlannedSettings = SystemAPI.GetComponentLookup<PlannedBuildingSettings>(true),
            Ends = SystemAPI.GetComponentLookup<UndergroundEndpoint>(true),
            DisabledSites = SystemAPI.GetComponentLookup<Disabled>(true),
            Positions = SystemAPI.GetComponentLookup<GridPosition>(true),
            Materials = SystemAPI.GetBufferLookup<ConstructionMaterialRequirementElement>(true),
            OccupiedCells = occupiedCells,
            ItemCount = itemCount
        };
        var completionHandle = completionJob.Schedule(_siteQuery, cellsReady);
        state.Dependency = occupiedCells.Dispose(completionHandle);
        ecbSystem.AddJobHandleForProducer(completionHandle);
    }
}

[BurstCompile]
internal partial struct CollectConstructionObstaclesJob : IJobEntity
{
    public NativeParallelHashSet<int2>.ParallelWriter OccupiedCells;
    [ReadOnly] public ComponentLookup<DestroyItemRequest> DestroyRequests;

    public void Execute(Entity entity, in ItemIdentity item, in GridPosition position)
    {
        if (DestroyRequests.HasComponent(entity) && DestroyRequests.IsComponentEnabled(entity))
        {
            return;
        }
        OccupiedCells.Add(position.Value);
    }
}

/// <summary>
/// 완공 조건을 만족한 공사 현장을 감지하여 자재를 소비하고 완공 건물을 직접 생성하는 단일 워커 Burst Job.
/// </summary>
[BurstCompile]
public partial struct ConstructionCompletionApplyJob : IJobChunk
{
    [ReadOnly] public EntityTypeHandle EntityHandle;
    public ComponentTypeHandle<ConstructionSite> ConstructionSiteHandle;
    [ReadOnly] public ComponentTypeHandle<GridPosition> GridPositionHandle;
    [ReadOnly] public ComponentLookup<Direction> Directions;
    [ReadOnly] public ComponentTypeHandle<BuildingFootprint> BuildingFootprintHandle;
    [ReadOnly] public BufferTypeHandle<ConstructionMaterialRequirementElement> ConstructionMaterialRequirementElementHandle;

    public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
    {
        var entities = chunk.GetNativeArray(EntityHandle);
        var constructionSiteValues = chunk.GetNativeArray(ref ConstructionSiteHandle);
        var gridPositionValues = chunk.GetNativeArray(ref GridPositionHandle);
        var buildingFootprintValues = chunk.GetNativeArray(ref BuildingFootprintHandle);
        var constructionMaterialRequirementElementValues = chunk.GetBufferAccessorRO(ref ConstructionMaterialRequirementElementHandle);
        var registryRead = new BuildingLifecycleUtility.SpawnRegistryReadContext();
        var enumerator = new ChunkEntityEnumerator(useEnabledMask, chunkEnabledMask, chunk.Count);
        while (enumerator.NextEntityIndex(out int index))
        {
            var siteRef = new RefRW<ConstructionSite>(constructionSiteValues, index);
            var posValue = gridPositionValues[index];
            var footprintValue = buildingFootprintValues[index];
            var requirementsValue = constructionMaterialRequirementElementValues[index];
            ExecuteEntity(entities[index],
                ref siteRef.ValueRW,
                in posValue,
                in footprintValue,
                in requirementsValue, ref registryRead);
        }
    }

    [ReadOnly] public ComponentLookup<PlannedBuildingSettings> PlannedSettings;
    [ReadOnly] public ComponentLookup<UndergroundEndpoint> Ends;
    [ReadOnly] public ComponentLookup<Disabled> DisabledSites;
    [ReadOnly] public ComponentLookup<GridPosition> Positions;
    [ReadOnly] public BufferLookup<ConstructionMaterialRequirementElement> Materials;
    public EntityCommandBuffer ECB;
    public Entity PrefabDbEntity;
    public Entity ConfigEntity;

    [ReadOnly]
    public NativeParallelHashSet<int2> OccupiedCells;
    public int ItemCount;

    [ReadOnly]
    public ComponentLookup<PlacementStamp> StampLookup;

    [ReadOnly]
    public BufferLookup<BuildingPrefabElement> PrefabBufferLookup;

    [ReadOnly]
    public BufferLookup<BuildingConfigElement> ConfigBufferLookup;

    [ReadOnly] public ComponentLookup<PostTransformMatrix> PrefabPostTransforms;

    private void ExecuteEntity(
        Entity siteEntity,
        ref ConstructionSite site,
        in GridPosition pos,
        in BuildingFootprint footprint,
        in DynamicBuffer<ConstructionMaterialRequirementElement> requirements, ref BuildingLifecycleUtility.SpawnRegistryReadContext registryRead)
    {
        // 1. 현장 수명 동안 최신 월드 실물의 차단을 재검사한다.
        if ((site.Flags & ConstructionSiteFlags.Cancelled) != 0)
        {
            return;
        }

        // Count는 현장 방향 미부착을 나타낸다. 설정 크기로 바닥을 검사하고 생성 시 방향 필수 여부를 검증한다.
        var direction = Directions.TryGetComponent(siteEntity, out var placed) ? placed.dir : DirectionEnum.Count;
        int2 size = direction == DirectionEnum.Count ? footprint.Size : footprint.GetEffectiveSize(direction);
        bool hasWorldItem = ConstructionCompletionUtility.HasBlockingWorldItem(pos.Value, size, OccupiedCells, ItemCount);

        if (hasWorldItem)
        {
            site.Flags |= ConstructionSiteFlags.AwaitingItemClearance;
            return;
        }

        // 최신 바닥 차단을 다시 검사한다. 뒤의 드론 단계가 마지막 실물을 회수하면 다음 틱 완공 검사에 반영한다.
        site.Flags &= ~ConstructionSiteFlags.AwaitingItemClearance;

        // 예약량은 도착량이 아니다. 실제 인계 성공분으로 갱신된 DeliveredQuantity만 완공 조건으로 사용한다.
        if (!ConstructionCompletionUtility.AreMaterialsSatisfied(requirements))
        {
            return;
        }

        bool paired = Ends.TryGetComponent(siteEntity, out var entrance);
        int2 partnerPosition = default;
        if (paired)
        {
            if (!entrance.IsEntrance || DisabledSites.HasComponent(entrance.Partner) ||
                !Materials.TryGetBuffer(entrance.Partner, out var mateMaterials) ||
                !ConstructionCompletionUtility.AreMaterialsSatisfied(mateMaterials))
            {
                return;
            }
            if (!Positions.TryGetComponent(entrance.Partner, out var partner))
            {
                return;
            }
            partnerPosition = partner.Value;
            if (OccupiedCells.Contains(partnerPosition))
            {
                return;
            }
            var segment = new UndergroundSegment(pos.Value, partnerPosition);
            if (!segment.IsStraight)
            {
                return;
            }
            if (entrance.Transport.Kind == UndergroundTransportKind.Pipe)
            {
                direction = segment.Direction;
            }
            else if (direction != segment.Direction || !Directions.TryGetComponent(entrance.Partner, out var exitDirection) ||
                exitDirection.dir != direction)
            {
                return;
            }
        }

        // 4. 완공 건물 엔티티 인스턴스화 및 컴포넌트 초기화 (BuildingLifecycleUtility 활용)
        StampLookup.TryGetComponent(siteEntity, out var stamp);

        Entity building = BuildingLifecycleUtility.SpawnBuilding(
            ref ECB,
            site.TargetBuildingId,
            pos.Value,
            direction,
            footprint.Size,
            stamp,
            PrefabDbEntity,
            ConfigEntity,
            in PrefabBufferLookup,
            in ConfigBufferLookup,
            in PrefabPostTransforms,
            ref registryRead
        );

        if (building == Entity.Null)
        {
            // 건물 생성이 거부되면 자재와 현장을 보존한다.
            return;
        }

        if (paired)
        {
            // 같은 설정의 두 끝을 함께 생성한다. 지하벨트는 검증한 진행 방향을, 지하파이프는 쌍 좌표에서 얻은 표시 방향을 쓴다.
            Entity other = BuildingLifecycleUtility.SpawnBuilding(ref ECB, site.TargetBuildingId,
                partnerPosition, direction, footprint.Size, StampLookup[entrance.Partner],
                PrefabDbEntity, ConfigEntity, in PrefabBufferLookup, in ConfigBufferLookup, in PrefabPostTransforms, ref registryRead,
                rotateVisualHalfTurn: entrance.Transport.Kind == UndergroundTransportKind.Pipe);
            UndergroundBuildingUtility.Attach(ECB, building, other, entrance.Transport);
            ECB.DestroyEntity(entrance.Partner);
        }
        if (PlannedSettings.TryGetComponent(siteEntity, out var settings))
        {
            if (settings.InitialPipeFluidId != 0)
            {
                ECB.SetComponent(building, new FluidPipeState { PendingFluidId = settings.InitialPipeFluidId });
            }
            if (settings.HasStorageFilter)
            {
                // 일반 저장소는 생성과 같은 공개 경계에서 필터를 갖추어 이번 틱 드론 입고도 검사받는다.
                ECB.SetComponent(building, settings.Filter);
            }
            if (settings.HasRecipe)
            {
                // 새 제작기는 다음 Command에서 기존 레시피 검증/입력 구성 경로를 사용한다.
                Entity request = ECB.CreateEntity();
                ECB.AddComponent(request, new ChangeCrafterRecipeRequest(building, settings.RecipeId));
            }
        }

        ECB.DestroyEntity(siteEntity);
    }
}
