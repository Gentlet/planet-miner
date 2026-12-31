using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

/// <summary>전력 수요를 내기 전에 기존 바닥 실물과 재고로 수집 자격을 계산한다. 원본과 예약은 변경하지 않는다.</summary>
[UpdateInGroup(typeof(SimulationPreparationGroup))]
[UpdateBefore(typeof(BuildingPowerDemandPreparationSystem))]
public partial struct GroundCollectionPreparationSystem : ISystem
{
    public void OnCreate(ref SystemState state)
    {
        state.RequireForUpdate<GroundCollectionCandidate>();
        state.RequireForUpdate<ItemSpatialIndex>();
        state.RequireForUpdate<ItemSpatialIndexFence>();
        state.RequireForUpdate<BeltSpatialIndex>();
        state.RequireForUpdate<BeltSpatialIndexFence>();
        state.RequireForUpdate<ItemRegistry>();
    }

    public void OnUpdate(ref SystemState state)
    {
        var claimed = CollectDroneClaims(ref state);
        var disabledBelts = CollectDisabledBeltCells(ref state);
        ref var itemsFence = ref SystemAPI.GetSingletonRW<ItemSpatialIndexFence>().ValueRW;
        ref var beltsFence = ref SystemAPI.GetSingletonRW<BeltSpatialIndexFence>().ValueRW;
        var readers = JobHandle.CombineDependencies(itemsFence.State.GetReaderDependency(), beltsFence.State.GetReaderDependency());
        var scan = new ScanGroundItemsJob
        {
            Items = SystemAPI.GetSingleton<ItemSpatialIndex>().Map,
            Belts = SystemAPI.GetSingleton<BeltSpatialIndex>().Map,
            DisabledBelts = disabledBelts,
            Claimed = claimed,
            Registry = SystemAPI.GetSingletonBuffer<ItemConfigElement>(true),
            Identities = SystemAPI.GetComponentLookup<ItemIdentity>(true),
            Positions = SystemAPI.GetComponentLookup<GridPosition>(true),
            Moving = SystemAPI.GetComponentLookup<BeltMovementState>(true),
            Destroying = SystemAPI.GetComponentLookup<DestroyItemRequest>(true),
            DisabledItems = SystemAPI.GetComponentLookup<Disabled>(true),
            Demolition = SystemAPI.GetComponentLookup<PendingBuildingDemolition>(true),
            Filters = SystemAPI.GetComponentLookup<StorageFilter>(true)
        }.ScheduleParallel(JobHandle.CombineDependencies(state.Dependency, readers));
        itemsFence.State.AddReader(scan);
        beltsFence.State.AddReader(scan);
        state.Dependency = JobHandle.CombineDependencies(claimed.Dispose(scan), disabledBelts.Dispose(scan));
    }

    private NativeHashSet<Entity> CollectDroneClaims(ref SystemState state)
    {
        // EndSimulation에서 공개된 작업/배정과 아직 Drone이 읽지 않은 명시 회수 요청에 우선권을 준다.
        var claimed = new NativeHashSet<Entity>(32, Allocator.TempJob);
        foreach (var task in SystemAPI.Query<RefRO<DroneLogisticsTask>>())
        {
            if (task.ValueRO.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery &&
                task.ValueRO.State == DroneLogisticsTaskStateEnum.Open)
            {
                claimed.Add(task.ValueRO.Target);
            }
        }
        foreach (var assignment in SystemAPI.Query<RefRO<DroneTaskAssignment>>())
        {
            if (assignment.ValueRO.NextAction == DroneActionKindEnum.RecoverWorldItem)
                claimed.Add(assignment.ValueRO.Source);
        }
        foreach (var request in SystemAPI.Query<RefRO<DroneTaskRequest>>())
        {
            if (request.ValueRO.Operation == DroneTaskRequestOperationEnum.Create &&
                request.ValueRO.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery)
                claimed.Add(request.ValueRO.Target);
        }
        var publications = SystemAPI.QueryBuilder().WithAll<DroneTaskPendingPublicationElement>().Build();
        using var owners = publications.ToEntityArray(Allocator.Temp);
        foreach (var entity in owners)
        {
            var pending = state.EntityManager.GetBuffer<DroneTaskPendingPublicationElement>(entity, true);
            foreach (var row in pending)
            {
                if (!row.PublicationQueued && row.Candidate.NextAction == DroneActionKindEnum.RecoverWorldItem)
                    claimed.Add(row.Candidate.Source);
            }
        }
        return claimed;
    }

    private NativeHashSet<int2> CollectDisabledBeltCells(ref SystemState state)
    {
        // 꺼진 지상 벨트는 이동 맵에서 빠지더라도 그 위의 실물은 바닥 수집 대상이 아니다.
        var disabledBelts = new NativeHashSet<int2>(16, Allocator.TempJob);
        foreach (var cell in SystemAPI.Query<RefRO<GridPosition>>().WithAll<BeltComponent, Disabled>()
            .WithOptions(EntityQueryOptions.IncludeDisabledEntities))
        {
            disabledBelts.Add(cell.ValueRO.Value);
        }
        return disabledBelts;
    }
}

[BurstCompile]
internal partial struct ScanGroundItemsJob : IJobEntity
{
    [ReadOnly] public NativeParallelMultiHashMap<int2, Entity> Items;
    [ReadOnly] public NativeParallelHashMap<int2, BeltInfo> Belts;
    [ReadOnly] public NativeHashSet<int2> DisabledBelts;
    [ReadOnly] public NativeHashSet<Entity> Claimed;
    [ReadOnly] public DynamicBuffer<ItemConfigElement> Registry;
    [ReadOnly] public ComponentLookup<ItemIdentity> Identities;
    [ReadOnly] public ComponentLookup<GridPosition> Positions;
    [ReadOnly] public ComponentLookup<BeltMovementState> Moving;
    [ReadOnly] public ComponentLookup<DestroyItemRequest> Destroying;
    [ReadOnly] public ComponentLookup<Disabled> DisabledItems;
    [ReadOnly] public ComponentLookup<PendingBuildingDemolition> Demolition;
    [ReadOnly] public ComponentLookup<StorageFilter> Filters;

    private void Execute(Entity building, in GridPosition position, in BuildingFootprint footprint,
        in BuildingBehavior behavior, in DynamicBuffer<StorageSlotElement> stored,
        ref DynamicBuffer<GroundCollectionCandidate> candidates, ref WorkPowerPreparation power)
    {
        candidates.Clear();
        if (Demolition.HasComponent(building) || !behavior.Matches(stored, default))
        {
            power = WorkPowerPreparation.FromEligibility(prepared: true, canWork: false);
            return;
        }
        Filters.TryGetComponent(building, out var filter);
        int radius = behavior.Radius;
        int2 last = footprint.Size - 1;
        for (int y = -radius; y <= last.y + radius; y++)
        {
            for (int x = -radius; x <= last.x + radius; x++)
            {
                // 직사각형 건물에서 가장 가까운 점유 셀까지의 원형 거리다.
                int2 offset = new int2(x, y);
                int2 difference = offset - math.clamp(offset, int2.zero, last);
                int squaredDistance = math.dot(difference, difference);
                if (squaredDistance > radius * radius) continue;
                long cx = (long)position.Value.x + x;
                long cy = (long)position.Value.y + y;
                if (cx < int.MinValue || cx > int.MaxValue || cy < int.MinValue || cy > int.MaxValue) continue;
                var cell = new int2((int)cx, (int)cy);
                if (Belts.ContainsKey(cell) || DisabledBelts.Contains(cell) || !Items.TryGetFirstValue(cell, out var item, out var iterator))
                    continue;
                do
                {
                    if (Claimed.Contains(item) || !Identities.TryGetComponent(item, out var identity) ||
                        !Positions.TryGetComponent(item, out var actual) || !actual.Value.Equals(cell) ||
                        DisabledItems.HasComponent(item) || !Moving.HasComponent(item) || Moving.IsComponentEnabled(item) ||
                        !Destroying.HasComponent(item) || Destroying.IsComponentEnabled(item))
                        continue;
                    if (!behavior.Accepts(identity.Type) || !filter.IsItemAllowed(identity.Type)) continue;
                    int maximum = ItemRegistry.GetMaxStack(Registry, identity.Type);
                    foreach (var slot in stored)
                    {
                        if (InventorySlotUtility.FreeQuantity(slot, identity.Type, maximum) <= 0) continue;
                        candidates.Add(new GroundCollectionCandidate
                        {
                            Item = item, Type = identity.Type, Cell = cell,
                            DistanceOrder = behavior.FarthestFirst ? -squaredDistance : squaredDistance
                        });
                        break;
                    }
                } while (Items.TryGetNextValue(out item, ref iterator));
            }
        }
        power = WorkPowerPreparation.FromEligibility(prepared: true, canWork: !candidates.IsEmpty);
    }
}
