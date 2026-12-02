using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: Decision에서 활성 월드 아이템이 벨트 위에서 전진할 거리와 정체 여부를 계산한다.
/// 입력·생성자: Synchronization의 벨트/건물/아이템 인덱스, 이동 상태, 소유권과 Command의 철거 승인 상태.
/// 출력·소유권: 아이템의 BeltMovementDecision.PlannedProgress/IsBlocked만 갱신한다. 위치·진행도 원본은 쓰지 않는다.
/// 이용·정리: BeltMovementExecutionSystem이 계획을 적용하고 PlannedProgress를 소비한다. 결정 컴포넌트는 실물에 남는다.
/// 공간 인덱스 Reader를 Fence에 등록하며 연결되지 않은 벨트에는 진입하지 않는다. ECB 구조 변경은 없다.
/// </summary>
[UpdateInGroup(typeof(BuildingDecisionGroup))]
[BurstCompile]
public partial struct BeltMovementDecisionSystem : ISystem
{
    private ComponentLookup<BeltMovementState> _beltMovementStateLookup;
    private ComponentLookup<DestroyItemRequest> _destroyRequestLookup;
    private ComponentLookup<PendingBuildingDemolition> _pendingBuildingDemolitionLookup;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        state.RequireForUpdate<ResearchStatBonuses>();
        _beltMovementStateLookup = state.GetComponentLookup<BeltMovementState>(true);
        _destroyRequestLookup = state.GetComponentLookup<DestroyItemRequest>(true);
        _pendingBuildingDemolitionLookup = state.GetComponentLookup<PendingBuildingDemolition>(true);
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        if (!SystemAPI.HasSingleton<BeltSpatialIndex>() || 
            !SystemAPI.HasSingleton<BeltSpatialIndexFence>() || 
            !SystemAPI.HasSingleton<BuildingSpatialIndex>() ||
            !SystemAPI.HasSingleton<BuildingSpatialIndexFence>() ||
            !SystemAPI.HasSingleton<ItemSpatialIndex>() ||
            !SystemAPI.HasSingleton<ItemSpatialIndexFence>())
        {
            return;
        }

        float dt = math.min(SystemAPI.Time.DeltaTime, GameConstants.MaxSimulationDeltaTime);
        if (dt <= 0.0f)
        {
            return;
        }

        var beltIndex = SystemAPI.GetSingleton<BeltSpatialIndex>();
        ref var beltFence = ref SystemAPI.GetSingletonRW<BeltSpatialIndexFence>().ValueRW;
        var buildingIndex = SystemAPI.GetSingleton<BuildingSpatialIndex>();
        ref var buildingFence = ref SystemAPI.GetSingletonRW<BuildingSpatialIndexFence>().ValueRW;
        var itemIndex = SystemAPI.GetSingleton<ItemSpatialIndex>();
        ref var itemFence = ref SystemAPI.GetSingletonRW<ItemSpatialIndexFence>().ValueRW;

        _beltMovementStateLookup.Update(ref state);
        _destroyRequestLookup.Update(ref state);
        _pendingBuildingDemolitionLookup.Update(ref state);

        var job = new BeltMovementDecisionJob
        {
            DeltaTime = dt,
            SpeedBonus = SystemAPI.GetSingleton<ResearchStatBonuses>().BeltSpeed,
            TunnelCargo = SystemAPI.GetBufferLookup<UndergroundBeltCargo>(true),
            UndergroundBonus = SystemAPI.GetSingleton<ResearchStatBonuses>().UndergroundBeltSpeed,
            Cells = new RuntimeBeltPathCells
            {
                RoutingBelts = new RuntimeRoutingBeltCells
                {
                    Belts = beltIndex.Map,
                    Directions = SystemAPI.GetComponentLookup<Direction>(true),
                    PlacementStamps = SystemAPI.GetComponentLookup<PlacementStamp>(true),
                    PendingDemolitions = SystemAPI.GetComponentLookup<PendingBuildingDemolition>(true)
                },
                Buildings = buildingIndex.Map,
                OutputDecisions = SystemAPI.GetComponentLookup<BuildingItemOutputDecision>(true),
                Splitters = SystemAPI.GetComponentLookup<SplitterRoutingState>(true),
                Mergers = SystemAPI.GetComponentLookup<MergerRoutingState>(true)
            },
            ItemMap = itemIndex.Map,
            BeltMovementStateLookup = _beltMovementStateLookup,
            DestroyItemRequestLookup = _destroyRequestLookup,
            PendingBuildingDemolitionLookup = _pendingBuildingDemolitionLookup
        };

        // Reader 의존성: Belt, Building, Item의 마지막 Writer가 끝난 뒤 읽기 실행
        var readersDep = JobHandle.CombineDependencies(beltFence.State.GetReaderDependency(),
            buildingFence.State.GetReaderDependency(), itemFence.State.GetReaderDependency());
        var jobDep = JobHandle.CombineDependencies(state.Dependency, readersDep);
        var jobHandle = job.ScheduleParallel(jobDep);

        // Fence에 Reader Handle 등록
        beltFence.State.AddReader(jobHandle);
        buildingFence.State.AddReader(jobHandle);
        itemFence.State.AddReader(jobHandle);

        state.Dependency = jobHandle;
    }
}

/// <summary>
/// 벨트 위 활성화된 각 아이템의 이동 가능 거리를 병렬로 계산하는 Safe Burst Job.
/// </summary>
[BurstCompile]
[WithNone(typeof(DestroyItemRequest))]
public partial struct BeltMovementDecisionJob : IJobEntity
{
    public float DeltaTime;
    public double SpeedBonus;
    public double UndergroundBonus;
    [ReadOnly] public BufferLookup<UndergroundBeltCargo> TunnelCargo;

    internal RuntimeBeltPathCells Cells;

    [ReadOnly]
    public NativeParallelMultiHashMap<int2, Entity> ItemMap;

    [ReadOnly]
    public ComponentLookup<BeltMovementState> BeltMovementStateLookup;

    [ReadOnly]
    public ComponentLookup<DestroyItemRequest> DestroyItemRequestLookup;

    [ReadOnly]
    public ComponentLookup<PendingBuildingDemolition> PendingBuildingDemolitionLookup;

    public void Execute(
        Entity entity,
        ref BeltMovementDecision decision,
        in BeltMovementState state,
        in GridPosition gridPos)
    {
        // 2. 현재 타일에 벨트가 존재하지 않으면 이동 불가 (바닥에 멈춤)
        if (!Cells.TryGetBelt(gridPos.Value, out BeltInfo currentBelt))
        {
            decision.PlannedProgress = 0.0f;
            decision.IsBlocked = true;
            return;
        }

        // Command에서 철거가 승인된 벨트는 공간 인덱스에 남아 있어도 동작하지 않는다.
        if (PendingBuildingDemolitionLookup.HasComponent(currentBelt.Entity))
        {
            decision.PlannedProgress = 0.0f;
            decision.IsBlocked = true;
            return;
        }

        float speed = currentBelt.UndergroundPort == UndergroundBeltPort.None
            ? ResearchRewardUtility.EffectiveSpeed(currentBelt.Speed, SpeedBonus)
            : math.min(GameConstants.MaxBeltSpeed, ResearchRewardUtility.EffectiveSpeed(currentBelt.Speed, UndergroundBonus));
        float desiredMove = speed * DeltaTime;
        if (desiredMove <= 0.0f)
        {
            decision.PlannedProgress = 0.0f;
            decision.IsBlocked = false;
            return;
        }

        // 3. 같은 타일 내 앞선 아이템 검사
        float minAheadProgress = float.MaxValue;
        bool hasAheadItem = false;

        if (ItemMap.TryGetFirstValue(gridPos.Value, out Entity otherItem, out var it))
        {
            do
            {
                if (otherItem != entity &&
                    !(DestroyItemRequestLookup.HasComponent(otherItem) && DestroyItemRequestLookup.IsComponentEnabled(otherItem)) &&
                    BeltMovementStateLookup.TryGetComponent(otherItem, out var otherState) &&
                    BeltMovementStateLookup.IsComponentEnabled(otherItem))
                {
                    float otherProg = otherState.Progress;
                    if (otherProg > state.Progress + GameConstants.AlignmentEpsilon)
                    {
                        minAheadProgress = math.min(minAheadProgress, otherProg);
                        hasAheadItem = true;
                    }
                }
            } while (ItemMap.TryGetNextValue(out otherItem, ref it));
        }

        if (hasAheadItem)
        {
            float headway = minAheadProgress - state.Progress;
            float availableDistance = math.max(0.0f, headway - GameConstants.ItemSpacing);
            float planned = math.min(desiredMove, availableDistance);
            decision.PlannedProgress = planned;
            decision.IsBlocked = (planned < desiredMove - GameConstants.AlignmentEpsilon);
            return;
        }

        if (currentBelt.UndergroundPort == UndergroundBeltPort.Entrance)
        {
            float stop = 0.5f;
            var queue = TunnelCargo[currentBelt.Entity];
            if (queue.Length > 0)
                stop -= math.max(0f, GameConstants.ItemSpacing - (float)queue[queue.Length - 1].Distance);
            PlanStop(ref decision, state.Progress, desiredMove, stop);
            return;
        }
        int2 nextPos = gridPos.Value + currentBelt.Direction.ToInt2();
        if (!Cells.TryGetPhysicalBelt(nextPos, out BeltInfo nextBelt))
        {
            PlanStop(ref decision, state.Progress, desiredMove, 1f);
            return;
        }

        if (!nextBelt.IsInactive && (nextBelt.UndergroundPort == UndergroundBeltPort.Exit ||
            nextBelt.UndergroundPort == UndergroundBeltPort.Entrance && nextBelt.Direction != currentBelt.Direction))
        {
            PlanStop(ref decision, state.Progress, desiredMove, 1f - GameConstants.ItemSpacing);
            return;
        }
        bool headOn = BeltPathUtility.IsHeadOn(currentBelt.Direction, nextBelt.Direction);
        bool entryClosed = nextBelt.IsInactive || PendingBuildingDemolitionLookup.HasComponent(nextBelt.Entity);
        if (nextBelt.UndergroundPort == UndergroundBeltPort.None && !headOn && !entryClosed &&
            BeltPathUtility.GetEntryDirection(nextPos, nextBelt.Direction, Cells) != currentBelt.Direction)
        {
            // 이 입구가 다음 틱에 열려도 이미 진입한 아이템과 간격을 확보한다.
            PlanStop(ref decision, state.Progress, desiredMove, 1f - GameConstants.ItemSpacing);
            return;
        }

        // 5. 다음 타일에 벨트가 있는 경우, 다음 타일 내 선행 아이템들 검사
        float minNextProgress = float.MaxValue;
        float opposingFront = 0f;
        bool hasNextItem = false;
        int nextItemCount = 0;

        if (ItemMap.TryGetFirstValue(nextPos, out Entity nextItem, out var nextIt))
        {
            do
            {
                if (nextItem != entity &&
                    !(DestroyItemRequestLookup.HasComponent(nextItem) && DestroyItemRequestLookup.IsComponentEnabled(nextItem)) &&
                    BeltMovementStateLookup.TryGetComponent(nextItem, out var nextState) &&
                    BeltMovementStateLookup.IsComponentEnabled(nextItem))
                {
                    float nextProg = nextState.Progress;
                    minNextProgress = math.min(minNextProgress, nextProg);
                    opposingFront = math.max(opposingFront, nextProg);
                    hasNextItem = true;
                    nextItemCount++;
                }
            } while (ItemMap.TryGetNextValue(out nextItem, ref nextIt));
        }

        if (headOn)
        {
            // 연결되기 전에 종단까지 도달한 아이템이 있으면 반대편이 그만큼 더 일찍 멈춘다.
            PlanStop(ref decision, state.Progress, desiredMove, BeltPathUtility.GetHeadOnStopProgress(opposingFront));
            return;
        }

        // 이동 계획의 범위를 제한한다. 다다음 셀과의 간격은 GameConstants.MaxBeltSpeed가 보장한다.
        float availableDistanceNext = 1f;
        if (hasNextItem)
        {
            float distanceToNext = (1f - state.Progress) + minNextProgress;
            float distanceKeepingSpacing = math.max(0f, distanceToNext - GameConstants.ItemSpacing);
            availableDistanceNext = math.min(availableDistanceNext, distanceKeepingSpacing);
        }

        // 철거 대기 중에도 실물이 남으므로 아이템 간격과 경계 제한을 함께 적용한다.
        if (entryClosed || nextItemCount >= GameConstants.MaxItemsPerBeltTile)
        {
            float maxMoveBeforeBoundary = math.max(0f, (1f - GameConstants.AlignmentEpsilon) - state.Progress);
            availableDistanceNext = math.min(availableDistanceNext, maxMoveBeforeBoundary);
        }

        if (!entryClosed && nextBelt.UndergroundPort == UndergroundBeltPort.Entrance)
        {
            var queue = TunnelCargo[nextBelt.Entity];
            float centre = 0.5f;
            if (queue.Length > 0) centre -= math.max(0f, GameConstants.ItemSpacing - (float)queue[queue.Length - 1].Distance);
            availableDistanceNext = math.min(availableDistanceNext, 1f - state.Progress + centre);
        }
        float plannedNext = math.min(desiredMove, availableDistanceNext);
        decision.PlannedProgress = plannedNext;
        decision.IsBlocked = plannedNext < desiredMove - GameConstants.AlignmentEpsilon ||
            (entryClosed && availableDistanceNext <= GameConstants.AlignmentEpsilon);
    }

    private static void PlanStop(ref BeltMovementDecision decision, float progress, float desiredMove, float stopProgress)
    {
        float distanceToStop = math.max(0f, stopProgress - progress);
        decision.PlannedProgress = math.min(desiredMove, distanceToStop);
        decision.IsBlocked = decision.PlannedProgress < desiredMove - GameConstants.AlignmentEpsilon ||
            distanceToStop <= GameConstants.AlignmentEpsilon;
    }
}
