using Unity.Burst;
using Unity.Collections;
using Unity.Entities;

[UpdateInGroup(typeof(BuildingStateApplyGroup))]
[UpdateBefore(typeof(ItemLifecycleApplySystem))]
public partial struct UndergroundBeltApplySystem : ISystem
{
    public void OnCreate(ref SystemState state) => state.RequireForUpdate(
        SystemAPI.QueryBuilder().WithAll<UndergroundBeltDecision>().WithOptions(EntityQueryOptions.IncludeDisabledEntities).Build());

    public void OnUpdate(ref SystemState state)
    {
        var boundary = state.World.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>();
        var job = new ApplyUndergroundBeltJob
        {
            Positions = SystemAPI.GetComponentLookup<GridPosition>(true),
            Directions = SystemAPI.GetComponentLookup<Direction>(true),
            Types = SystemAPI.GetComponentLookup<ItemIdentity>(true),
            Movement = SystemAPI.GetComponentLookup<BeltMovementState>(),
            Destroy = SystemAPI.GetComponentLookup<DestroyItemRequest>(),
            Cargo = SystemAPI.GetBufferLookup<UndergroundBeltCargo>(true),
            Prefabs = SystemAPI.GetBufferLookup<ItemPrefabElement>(true),
            Database = SystemAPI.GetSingletonEntity<ItemPrefabDatabase>(),
            ECB = boundary.CreateCommandBuffer()
        };
        state.Dependency = job.Schedule(state.Dependency);
        boundary.AddJobHandleForProducer(state.Dependency);
    }
}

[BurstCompile]
[WithOptions(EntityQueryOptions.IncludeDisabledEntities)]
internal partial struct ApplyUndergroundBeltJob : IJobEntity
{
    [ReadOnly] public ComponentLookup<GridPosition> Positions;
    [ReadOnly] public ComponentLookup<Direction> Directions;
    [ReadOnly] public ComponentLookup<ItemIdentity> Types;
    [ReadOnly] public BufferLookup<ItemPrefabElement> Prefabs;
    public ComponentLookup<BeltMovementState> Movement;
    public ComponentLookup<DestroyItemRequest> Destroy;
    [ReadOnly] public BufferLookup<UndergroundBeltCargo> Cargo;
    public Entity Database;
    public EntityCommandBuffer ECB;

    public void Execute(Entity entrance, in UndergroundEndpoint end, in UndergroundBeltDecision plan)
    {
        var queue = Cargo[entrance];
        if ((plan.RecoverAtEntrance || plan.Release) && queue.Length > 0)
        {
            var head = queue[0];
            if (!PrefabLookupUtility.TryGetItemPrefab(Prefabs[Database], head.Type, out var prefab))
            {
                SimulationFailureUtility.Record(ref ECB, "[UndergroundBelt] Missing cargo item prefab.");
                return;
            }
            Entity target = plan.RecoverAtEntrance ? entrance : end.Partner;
            var position = Positions[target].Value;
            var direction = Directions[target].dir;
            Entity item = ItemLifecycleUtility.SpawnPrefabItem(ref ECB, prefab, head.Type, position);
            ECB.AddComponent(item, new Direction(direction));
            ECB.SetComponent(item, new BeltMovementState(0.5f, direction));
            ECB.SetComponentEnabled<BeltMovementState>(item, true);
            // 표면 실물을 게시할 때까지 기존 FIFO를 유지해 철거 최종 검사가 선회수 중인 물건을 포함한다.
            var remaining = ECB.SetBuffer<UndergroundBeltCargo>(entrance);
            remaining.AddRange(queue.AsNativeArray().GetSubArray(1, queue.Length - 1));
        }

        Entity incoming = plan.Incoming;
        if (incoming == Entity.Null) return;
        if (!Types.TryGetComponent(incoming, out var identity) ||
            Destroy.IsComponentEnabled(incoming) || !Movement.IsComponentEnabled(incoming) ||
            !Positions[incoming].Value.Equals(Positions[entrance].Value)) return;
        ECB.AppendToBuffer(entrance, new UndergroundBeltCargo { Type = identity.Type, Distance = 0 });
        Movement.SetComponentEnabled(incoming, false);
        Destroy.SetComponentEnabled(incoming, true);
    }
}
