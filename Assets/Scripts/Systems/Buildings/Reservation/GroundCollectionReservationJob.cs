using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

/// <summary>같은 바닥 실물을 원하는 건물은 원점 셀 순서로 중재한다.</summary>
internal struct CollectorOrder : System.IComparable<CollectorOrder>
{
    internal Entity Building;
    internal int2 Origin;
    internal int Limit;

    public int CompareTo(CollectorOrder other)
    {
        int order = Origin.y.CompareTo(other.Origin.y);
        if (order == 0) order = Origin.x.CompareTo(other.Origin.x);
        return order != 0 ? order : Building.CompareTo(other.Building);
    }
}

[BurstCompile]
internal partial struct GatherCollectorOrderJob : IJobEntity
{
    public NativeList<CollectorOrder> Collectors;

    private void Execute(Entity building, in GridPosition position, in GroundCollectionDecision decision)
    {
        if (decision.Limit <= 0) return;
        Collectors.Add(new CollectorOrder { Building = building, Origin = position.Value, Limit = decision.Limit });
    }
}

/// <summary>Decision이 정렬한 후보 순서대로 실물과 남은 슬롯을 함께 배정한다.</summary>
[BurstCompile]
internal struct ReserveCollectedItemsJob : IJob
{
    public NativeList<CollectorOrder> Collectors;
    [ReadOnly] public BufferLookup<GroundCollectionCandidate> Candidates;
    public ComponentLookup<BuildingItemInputDecision> Decisions;
    public BuildingInputSlotReservations Slots;

    public void Execute()
    {
        if (Collectors.IsEmpty) return;
        Collectors.AsArray().Sort();
        var registry = new RegistryBufferReadCache<ItemConfigElement>();
        // 거절로 생긴 기회를 다른 수집기가 같은 틱에 다시 쓰지 않는다.
        using var rejected = new NativeHashSet<Entity>(Collectors.Length, Allocator.Temp);
        foreach (var collector in Collectors)
        {
            int remaining = collector.Limit;
            foreach (var candidate in Candidates[collector.Building])
            {
                Entity item = candidate.Item;
                if (!Decisions.HasComponent(item) || Decisions.IsComponentEnabled(item) || rejected.Contains(item))
                    continue;

                int slot = Slots.Reserve(collector.Building, candidate.Type, ref registry);
                if (slot >= 0)
                {
                    Decisions[item] = new BuildingItemInputDecision(collector.Building, true, slot);
                    Decisions.SetComponentEnabled(item, true);
                }
                else
                {
                    rejected.Add(item);
                }
                // 거절된 실물도 이번 틱에 시도한 수량에 포함한다.
                if (--remaining == 0) break;
            }
        }
    }
}
