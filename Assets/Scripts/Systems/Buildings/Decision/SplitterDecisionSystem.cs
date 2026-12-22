using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: Decision에서 분배기의 입력 종단 실물을 가용 출력 포트로 전달할 후보를 판단한다.
/// 입력·생성자: RoutingApplySystem의 입력 기준선/출력 커서, Synchronization 인덱스와 벨트 PlacementStamp.
/// 출력·소유권: 분배기의 RoutingTransferDecision과 enable 상태만 갱신한다. 기준선·커서·실물은 변경하지 않는다.
/// 이용·정리: BeltDestinationReservationSystem이 목적지 경합을 중재하고 RoutingApplySystem이 인계 성공 시 상태/커서를 반영한다.
/// 기준 입력이 무효면 다시 찾고 커서부터 가능한 출력을 찾는다. 결정은 다음 틱 초기화하며 철거 대상은 후보에서 제외한다.
/// </summary>
[UpdateInGroup(typeof(BuildingDecisionGroup))]
[BurstCompile]
public partial struct SplitterDecisionSystem : ISystem
{
    private EntityQuery _splitterQuery;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        _splitterQuery = SystemAPI.QueryBuilder()
            .WithAllRW<RoutingTransferDecision>()
            .WithAll<SplitterRoutingState, GridPosition>()
            .WithOptions(EntityQueryOptions.IgnoreComponentEnabledState)
            .Build();
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        if (!SystemAPI.HasSingleton<BeltSpatialIndex>() ||
            !SystemAPI.HasSingleton<BeltSpatialIndexFence>() ||
            !SystemAPI.HasSingleton<ItemSpatialIndex>() ||
            !SystemAPI.HasSingleton<ItemSpatialIndexFence>())
        {
            return;
        }

        var beltIndex = SystemAPI.GetSingleton<BeltSpatialIndex>();
        ref var beltFence = ref SystemAPI.GetSingletonRW<BeltSpatialIndexFence>().ValueRW;

        var itemIndex = SystemAPI.GetSingleton<ItemSpatialIndex>();
        ref var itemFence = ref SystemAPI.GetSingletonRW<ItemSpatialIndexFence>().ValueRW;

        var decisionJob = new SplitterDecisionJob
        {
            RoutingBelts = new RuntimeRoutingBeltCells
            {
                Belts = beltIndex.Map,
                Directions = SystemAPI.GetComponentLookup<Direction>(true),
                PlacementStamps = SystemAPI.GetComponentLookup<PlacementStamp>(true),
                PendingDemolitions = SystemAPI.GetComponentLookup<PendingBuildingDemolition>(true)
            },
            GridPositionLookup = SystemAPI.GetComponentLookup<GridPosition>(true),
            ItemMap = itemIndex.Map,
            BeltMovementStateLookup = SystemAPI.GetComponentLookup<BeltMovementState>(true),
            DestroyItemRequestLookup = SystemAPI.GetComponentLookup<DestroyItemRequest>(true)
        };

        var jobDep = JobHandle.CombineDependencies(state.Dependency,
            beltFence.State.GetReaderDependency(), itemFence.State.GetReaderDependency());
        var jobHandle = decisionJob.ScheduleParallel(_splitterQuery, jobDep);

        beltFence.State.AddReader(jobHandle);
        itemFence.State.AddReader(jobHandle);

        state.Dependency = jobHandle;
    }
}

/// <summary>
/// 개별 Splitter의 분배 결정을 병렬 처리하는 Burst Job.
/// </summary>
[BurstCompile]
public partial struct SplitterDecisionJob : IJobEntity
{
    internal RuntimeRoutingBeltCells RoutingBelts;
    [ReadOnly] public ComponentLookup<GridPosition> GridPositionLookup;
    [ReadOnly] public NativeParallelMultiHashMap<int2, Entity> ItemMap;
    [ReadOnly] public ComponentLookup<BeltMovementState> BeltMovementStateLookup;
    [ReadOnly] public ComponentLookup<DestroyItemRequest> DestroyItemRequestLookup;

    public void Execute(
        Entity entity,
        ref RoutingTransferDecision decision,
        EnabledRefRW<RoutingTransferDecision> decisionEnabled,
        in SplitterRoutingState routingState,
        in GridPosition gridPos)
    {
        decision = default;
        decisionEnabled.ValueRW = false;
        if (RoutingBelts.PendingDemolitions.HasComponent(entity))
        {
            return;
        }

        int2 splitterPos = gridPos.Value;
        if (!TrySelectInput(splitterPos, routingState, out var inputBelt, out var inputPos, out var forward))
        {
            return;
        }

        Entity item = BeltEntryUtility.FindItemAtBeltEnd(
            inputPos, ItemMap, DestroyItemRequestLookup, BeltMovementStateLookup);
        if (item == Entity.Null)
        {
            return;
        }

        // 입력이 바뀌면 전방부터 우측, 좌측 순으로 찾는다. 커서는 인계에 성공한 Apply가 갱신한다.
        int startCursor = inputBelt == routingState.InputBelt ? routingState.OutputCursor : 0;
        for (int offset = 0; offset < RoutingDirectionUtility.RoutingPortCount; offset++)
        {
            byte portIndex = (byte)((startCursor + offset) % RoutingDirectionUtility.RoutingPortCount);
            int2 targetPos = splitterPos + RoutingDirectionUtility.GetSplitterOutput(forward, portIndex).ToInt2();
            if (!RoutingBelts.TryGetBelt(targetPos, out var target) ||
                target.UndergroundPort == UndergroundBeltPort.Exit ||
                RoutingBelts.PendingDemolitions.HasComponent(target.Entity) ||
                !RoutingDirectionUtility.IsOutgoingBelt(splitterPos, targetPos, target.Direction) ||
                !BeltEntryUtility.HasEntrySpace(targetPos, ItemMap, DestroyItemRequestLookup, BeltMovementStateLookup))
            {
                continue;
            }

            decision = new RoutingTransferDecision(item, inputBelt, target.Entity);
            decisionEnabled.ValueRW = true;
            return;
        }
    }

    private bool TrySelectInput(int2 splitterPos, in SplitterRoutingState state,
        out Entity input, out int2 position, out DirectionEnum forward)
    {
        // 유효한 기존 입력은 Apply가 기록한 기준 방향과 함께 유지한다.
        input = state.InputBelt;
        if (input != Entity.Null && !RoutingBelts.PendingDemolitions.HasComponent(input) &&
            GridPositionLookup.TryGetComponent(input, out var current) &&
            RoutingBelts.TryGetBelt(current.Value, out var belt) &&
            belt.UndergroundPort != UndergroundBeltPort.Entrance &&
            RoutingDirectionUtility.IsIncomingBelt(splitterPos, current.Value, belt.Direction))
        {
            position = current.Value;
            forward = state.ForwardDirection;
            return true;
        }

        input = Entity.Null;
        int2 bestCell = default;
        forward = DirectionEnum.Up;
        PlacementStamp bestStamp = default;
        bool hasBestStamp = false;
        for (int i = 0; i < (int)DirectionEnum.Count; i++)
        {
            int2 cell = splitterPos + ((DirectionEnum)i).ToInt2();
            if (!RoutingBelts.TryGetIncomingBelt(splitterPos, cell, out var candidate))
            {
                continue;
            }

            bool hasStamp = RoutingBelts.PlacementStamps.TryGetComponent(candidate.Entity, out var stamp);
            if (input != Entity.Null && PlacementStamp.Compare(hasStamp, stamp, cell,
                    hasBestStamp, bestStamp, bestCell) >= 0)
            {
                continue;
            }

            input = candidate.Entity;
            bestCell = cell;
            forward = candidate.Direction;
            bestStamp = stamp;
            hasBestStamp = hasStamp;
        }

        // 설치 순서 비교에는 인덱스 셀을, 종단 실물 조회에는 선택된 벨트의 원본 좌표를 쓴다.
        position = input == Entity.Null ? default : GridPositionLookup[input].Value;
        return input != Entity.Null;
    }
}
