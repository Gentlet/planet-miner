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
    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        state.RequireForUpdate<ResearchStatBonuses>();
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

        var bonuses = SystemAPI.GetSingleton<ResearchStatBonuses>();
        var job = new BeltMovementDecisionJob
        {
            DeltaTime = dt,
            SpeedBonus = bonuses.BeltSpeed,
            TunnelCargo = SystemAPI.GetBufferLookup<UndergroundBeltCargo>(true),
            UndergroundBonus = bonuses.UndergroundBeltSpeed,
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
            BeltMovementStateLookup = SystemAPI.GetComponentLookup<BeltMovementState>(true),
            DestroyItemRequestLookup = SystemAPI.GetComponentLookup<DestroyItemRequest>(true)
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

    public void Execute(
        Entity entity,
        ref BeltMovementDecision decision,
        in BeltMovementState state,
        in GridPosition gridPos)
    {
        // 현재 칸에 활성 벨트가 없거나 인덱스에 남은 벨트의 철거가 승인되면 실물을 제자리에 둔다.
        if (!Cells.TryGetBelt(gridPos.Value, out var currentBelt) ||
            Cells.RoutingBelts.PendingDemolitions.HasComponent(currentBelt.Entity))
        {
            decision.PlannedProgress = 0f;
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

        // 같은 칸에서 바로 앞선 아이템과의 간격이 이동량을 결정한다.
        float minAheadProgress = float.MaxValue;
        bool hasAheadItem = false;
        if (ItemMap.TryGetFirstValue(gridPos.Value, out Entity otherItem, out var it))
        {
            do
            {
                if (otherItem != entity &&
                    BeltEntryUtility.TryGetActiveMovement(otherItem, DestroyItemRequestLookup, BeltMovementStateLookup, out var other) &&
                    other.Progress > state.Progress + GameConstants.AlignmentEpsilon)
                {
                    minAheadProgress = math.min(minAheadProgress, other.Progress);
                    hasAheadItem = true;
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
            PlanStop(ref decision, state.Progress, desiredMove, GetTunnelStopProgress(currentBelt.Entity));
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
        bool entryClosed = nextBelt.IsInactive || Cells.RoutingBelts.PendingDemolitions.HasComponent(nextBelt.Entity);
        if (nextBelt.UndergroundPort == UndergroundBeltPort.None && !headOn && !entryClosed &&
            BeltPathUtility.GetEntryDirection(nextPos, nextBelt.Direction, Cells) != currentBelt.Direction)
        {
            // 이 입구가 다음 틱에 열려도 이미 진입한 아이템과 간격을 확보한다.
            PlanStop(ref decision, state.Progress, desiredMove, 1f - GameConstants.ItemSpacing);
            return;
        }

        // 다음 칸의 입구 간격은 최소 진행도, 정면 충돌 정지선은 최대 진행도로 정한다.
        float minNextProgress = float.MaxValue;
        float opposingFront = 0f;
        int nextItemCount = 0;
        if (ItemMap.TryGetFirstValue(nextPos, out Entity nextItem, out var nextIt))
        {
            do
            {
                if (nextItem != entity &&
                    BeltEntryUtility.TryGetActiveMovement(nextItem, DestroyItemRequestLookup, BeltMovementStateLookup, out var next))
                {
                    minNextProgress = math.min(minNextProgress, next.Progress);
                    opposingFront = math.max(opposingFront, next.Progress);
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
        if (nextItemCount > 0)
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
            float stop = GetTunnelStopProgress(nextBelt.Entity);
            availableDistanceNext = math.min(availableDistanceNext, 1f - state.Progress + stop);
        }
        float plannedNext = math.min(desiredMove, availableDistanceNext);
        decision.PlannedProgress = plannedNext;
        decision.IsBlocked = plannedNext < desiredMove - GameConstants.AlignmentEpsilon ||
            (entryClosed && availableDistanceNext <= GameConstants.AlignmentEpsilon);
    }

    private float GetTunnelStopProgress(Entity entrance)
    {
        var queue = TunnelCargo[entrance];
        if (queue.Length == 0)
        {
            return 0.5f;
        }

        // 입구 중심에서 터널의 마지막 화물까지 부족한 간격만큼 앞당겨 멈춘다.
        float distance = (float)queue[queue.Length - 1].Distance;
        return 0.5f - math.max(0f, GameConstants.ItemSpacing - distance);
    }

    private static void PlanStop(ref BeltMovementDecision decision, float progress, float desiredMove, float stopProgress)
    {
        float distanceToStop = math.max(0f, stopProgress - progress);
        decision.PlannedProgress = math.min(desiredMove, distanceToStop);
        decision.IsBlocked = decision.PlannedProgress < desiredMove - GameConstants.AlignmentEpsilon ||
            distanceToStop <= GameConstants.AlignmentEpsilon;
    }
}
