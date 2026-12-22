using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: Decision에서 합류기의 가용 입력 실물을 기준 출력 벨트로 전달할 후보를 판단한다.
/// 입력·생성자: RoutingApplySystem의 출력 기준선/입력 커서, Synchronization 인덱스와 벨트 PlacementStamp.
/// 출력·소유권: 합류기의 RoutingTransferDecision과 enable 상태만 갱신한다. 기준선·커서·실물은 변경하지 않는다.
/// 이용·정리: BeltDestinationReservationSystem이 목적지 경합을 중재하고 RoutingApplySystem이 인계 성공 시 상태/커서를 반영한다.
/// 기준 출력이 무효면 다시 찾고 커서부터 가능한 입력을 찾는다. 결정은 다음 틱 초기화하며 철거 대상은 후보에서 제외한다.
/// </summary>
[UpdateInGroup(typeof(BuildingDecisionGroup))]
[BurstCompile]
public partial struct MergerDecisionSystem : ISystem
{
    private EntityQuery _mergerQuery;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        _mergerQuery = SystemAPI.QueryBuilder()
            .WithAllRW<RoutingTransferDecision>()
            .WithAll<MergerRoutingState, GridPosition>()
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

        var decisionJob = new MergerDecisionJob
        {
            RoutingBelts = new RuntimeRoutingBeltCells
            {
                Belts = beltIndex.Map,
                Directions = SystemAPI.GetComponentLookup<Direction>(true),
                PlacementStamps = SystemAPI.GetComponentLookup<PlacementStamp>(true),
                PendingDemolitions = SystemAPI.GetComponentLookup<PendingBuildingDemolition>(true)
            },
            ItemMap = itemIndex.Map,
            BeltMovementStateLookup = SystemAPI.GetComponentLookup<BeltMovementState>(true),
            DestroyItemRequestLookup = SystemAPI.GetComponentLookup<DestroyItemRequest>(true)
        };

        var jobDep = JobHandle.CombineDependencies(state.Dependency,
            beltFence.State.GetReaderDependency(), itemFence.State.GetReaderDependency());
        var jobHandle = decisionJob.ScheduleParallel(_mergerQuery, jobDep);

        beltFence.State.AddReader(jobHandle);
        itemFence.State.AddReader(jobHandle);

        state.Dependency = jobHandle;
    }
}

/// <summary>
/// 개별 Merger의 합류 결정을 병렬 처리하는 Burst Job.
/// </summary>
[BurstCompile]
public partial struct MergerDecisionJob : IJobEntity
{
    internal RuntimeRoutingBeltCells RoutingBelts;
    [ReadOnly] public NativeParallelMultiHashMap<int2, Entity> ItemMap;
    [ReadOnly] public ComponentLookup<BeltMovementState> BeltMovementStateLookup;
    [ReadOnly] public ComponentLookup<DestroyItemRequest> DestroyItemRequestLookup;

    public void Execute(
        Entity entity,
        ref RoutingTransferDecision decision,
        EnabledRefRW<RoutingTransferDecision> decisionEnabled,
        in MergerRoutingState routingState,
        in GridPosition gridPos)
    {
        decision = default;
        decisionEnabled.ValueRW = false;
        if (RoutingBelts.PendingDemolitions.HasComponent(entity))
        {
            return;
        }

        int2 mergerPos = gridPos.Value;
        if (!RoutingBelts.TrySelectMergerOutput(mergerPos, routingState, out var outputPos, out var output) ||
            !BeltEntryUtility.HasEntrySpace(outputPos, ItemMap, DestroyItemRequestLookup, BeltMovementStateLookup))
        {
            return;
        }

        // 출력이 바뀌면 후방부터 좌측, 우측 순으로 찾는다. 커서는 인계에 성공한 Apply가 갱신한다.
        int startCursor = output.Entity == routingState.OutputBelt ? routingState.InputCursor : 0;
        for (int offset = 0; offset < RoutingDirectionUtility.RoutingPortCount; offset++)
        {
            byte portIndex = (byte)((startCursor + offset) % RoutingDirectionUtility.RoutingPortCount);
            int2 inputPos = mergerPos + RoutingDirectionUtility.GetMergerInput(output.Direction, portIndex).ToInt2();
            if (!RoutingBelts.TryGetIncomingBelt(mergerPos, inputPos, out var input))
            {
                continue;
            }

            Entity item = BeltEntryUtility.FindItemAtBeltEnd(
                inputPos, ItemMap, DestroyItemRequestLookup, BeltMovementStateLookup);
            if (item == Entity.Null)
            {
                continue;
            }

            decision = new RoutingTransferDecision(item, input.Entity, output.Entity);
            decisionEnabled.ValueRW = true;
            return;
        }
    }
}
