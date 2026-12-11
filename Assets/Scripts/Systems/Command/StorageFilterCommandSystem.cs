using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;

[UpdateInGroup(typeof(CommandGroup))]
public partial struct StorageFilterCommandSystem : ISystem
{
    private EntityQuery _requests;

    public void OnCreate(ref SystemState state)
    {
        _requests = SystemAPI.QueryBuilder().WithAll<ChangeStorageFilterRequest>().Build();
        state.RequireForUpdate(_requests);
        state.RequireForUpdate<ItemRegistry>();
    }

    public void OnUpdate(ref SystemState state)
    {
        var end = state.World.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
        var entities = _requests.ToEntityListAsync(Allocator.TempJob, state.Dependency, out var ready);
        var handle = new ApplyStorageFiltersJob
        {
            Requests = entities.AsDeferredJobArray(),
            RequestLookup = SystemAPI.GetComponentLookup<ChangeStorageFilterRequest>(true),
            EditableFilters = SystemAPI.GetComponentLookup<EditableStorageFilter>(true),
            Filters = SystemAPI.GetComponentLookup<StorageFilter>(),
            Disabled = SystemAPI.GetComponentLookup<Disabled>(true),
            Prefabs = SystemAPI.GetComponentLookup<Prefab>(true),
            Demolition = SystemAPI.GetComponentLookup<PendingBuildingDemolition>(true),
            UiOwners = SystemAPI.GetComponentLookup<WorldUiRequestOwner>(true),
            RegisteredItems = BuildingSettingsUtility.RegisteredItems(SystemAPI.GetSingletonBuffer<ItemConfigElement>(true)),
            ECB = end.CreateCommandBuffer()
        }.Schedule(JobHandle.CombineDependencies(state.Dependency, ready));
        state.Dependency = entities.Dispose(handle);
        end.AddJobHandleForProducer(state.Dependency);
    }
}

[BurstCompile]
internal struct ApplyStorageFiltersJob : Unity.Jobs.IJob
{
    [ReadOnly] public NativeArray<Entity> Requests;
    [ReadOnly] public ComponentLookup<ChangeStorageFilterRequest> RequestLookup;
    [ReadOnly] public ComponentLookup<EditableStorageFilter> EditableFilters;
    public ComponentLookup<StorageFilter> Filters;
    [ReadOnly] public ComponentLookup<Disabled> Disabled;
    [ReadOnly] public ComponentLookup<Prefab> Prefabs;
    [ReadOnly] public ComponentLookup<PendingBuildingDemolition> Demolition;
    [ReadOnly] public ComponentLookup<WorldUiRequestOwner> UiOwners;
    public FixedBitSet RegisteredItems;
    public EntityCommandBuffer ECB;

    private struct Entry : System.IComparable<Entry>
    {
        public Entity Entity;
        public ChangeStorageFilterRequest Request;
        public int CompareTo(Entry other) => Request.Sequence.CompareTo(other.Request.Sequence);
    }

    public void Execute()
    {
        var ordered = new NativeList<Entry>(Requests.Length, Allocator.Temp);
        foreach (Entity entity in Requests)
        {
            ordered.Add(new Entry { Entity = entity, Request = RequestLookup[entity] });
        }
        ordered.AsArray().Sort();
        for (int i = 0; i < ordered.Length; i++)
        {
            var entry = ordered[i];
            var request = entry.Request;
            bool duplicate = (i > 0 && ordered[i - 1].Request.Sequence == request.Sequence) ||
                (i + 1 < ordered.Length && ordered[i + 1].Request.Sequence == request.Sequence);
            bool applied = request.Sequence != 0 && !duplicate && TryApply(request);
            WorldUiBuildingCommandResult.Finish<ChangeStorageFilterRequest>(ref ECB, entry.Entity,
                UiOwners.HasComponent(entry.Entity), WorldUiBuildingCommandKindEnum.ChangeStorageFilter, applied ? 1 : 0);
        }
        ordered.Dispose();
    }

    private bool TryApply(in ChangeStorageFilterRequest request)
    {
        var target = request.Target;
        if (!EditableFilters.HasComponent(target) || !Filters.HasComponent(target) ||
            Disabled.HasComponent(target) || Prefabs.HasComponent(target) || Demolition.HasComponent(target) ||
            !BuildingSettingsUtility.IsValidFilter(request.Filter, RegisteredItems))
        {
            return false;
        }

        Filters[target] = request.Filter;
        return true;
    }
}
