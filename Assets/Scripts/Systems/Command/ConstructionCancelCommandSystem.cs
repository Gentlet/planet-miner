using Unity.Burst;
using Unity.Collections;
using Unity.Entities;

/// <summary>EndCommand에서 도착한 자재를 현장별로 반환한다. 지하 설비는 두 현장의 반환을 함께 검증한 뒤 둘 다 제거한다.</summary>
[UpdateInGroup(typeof(CommandGroup))]
public partial struct ConstructionCancelCommandSystem : ISystem
{
    public void OnCreate(ref SystemState state) => state.RequireForUpdate<CancelConstructionRequest>();

    public void OnUpdate(ref SystemState state)
    {
        var boundary = state.World.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
        state.Dependency = new CancelConstructionCommandJob
        {
            ECB = boundary.CreateCommandBuffer(),
            Ends = SystemAPI.GetComponentLookup<UndergroundEndpoint>(true),
            Sites = SystemAPI.GetComponentLookup<ConstructionSite>(),
            Materials = SystemAPI.GetBufferLookup<ConstructionMaterialRequirementElement>(true),
            Positions = SystemAPI.GetComponentLookup<GridPosition>(true),
            Prefabs = SystemAPI.GetBufferLookup<ItemPrefabElement>(true),
            UiOwners = SystemAPI.GetComponentLookup<WorldUiRequestOwner>(true),
            PrefabDatabase = SystemAPI.TryGetSingletonEntity<ItemPrefabDatabase>(out var database) ? database : Entity.Null
        }.Schedule(state.Dependency);
        boundary.AddJobHandleForProducer(state.Dependency);
    }
}

[BurstCompile]
public partial struct CancelConstructionCommandJob : IJobEntity
{
    public EntityCommandBuffer ECB;
    [ReadOnly] public ComponentLookup<UndergroundEndpoint> Ends;
    public ComponentLookup<ConstructionSite> Sites;
    [ReadOnly] public BufferLookup<ConstructionMaterialRequirementElement> Materials;
    [ReadOnly] public ComponentLookup<GridPosition> Positions;
    [ReadOnly] public BufferLookup<ItemPrefabElement> Prefabs;
    [ReadOnly] public ComponentLookup<WorldUiRequestOwner> UiOwners;
    public Entity PrefabDatabase;

    public void Execute(Entity requestEntity, in CancelConstructionRequest request)
    {
        bool applied = TryCancelRequest(request.TargetSite);
        WorldUiBuildingCommandResult.Finish<CancelConstructionRequest>(ref ECB, requestEntity,
            UiOwners.HasComponent(requestEntity), WorldUiBuildingCommandKindEnum.CancelConstruction, applied ? 1 : 0);
    }

    private bool TryCancelRequest(Entity target)
    {
        if (Ends.TryGetComponent(target, out var end))
        {
            if (!Sites.HasComponent(target) || !Sites.HasComponent(end.Partner) ||
                (Sites[target].Flags & ConstructionSiteFlags.Cancelled) != 0) return false;
            if (!CanReturn(target) || !CanReturn(end.Partner))
            {
                SimulationFailureUtility.Record(ref ECB, "[ConstructionCancel] Invalid underground pair inventory.");
                return false;
            }
            bool partnerCancelled = TryCancel(end.Partner);
            bool targetCancelled = TryCancel(target);
            return partnerCancelled && targetCancelled;
        }
        return TryCancel(target);
    }

    private bool CanReturn(Entity target)
    {
        if (!Positions.HasComponent(target) || !Materials.TryGetBuffer(target, out var materials)) return false;
        foreach (var material in materials)
            if (material.DeliveredQuantity > 0 && (!Prefabs.TryGetBuffer(PrefabDatabase, out var entries) ||
                !PrefabLookupUtility.TryGetItemPrefab(entries, material.ItemType, out _))) return false;
        return true;
    }

    private bool TryCancel(Entity target)
    {
        if (!Sites.TryGetComponent(target, out var site) || (site.Flags & ConstructionSiteFlags.Cancelled) != 0) return false;
        if (!Materials.TryGetBuffer(target, out var materials) || !Positions.TryGetComponent(target, out var position)) return false;

        using var returns = new NativeList<InventoryReturn>(Allocator.Temp);
        foreach (var material in materials)
        {
            if (material.DeliveredQuantity > 0)
                returns.Add(new InventoryReturn(material.ItemType, material.DeliveredQuantity));
        }
        if (!ItemLifecycleUtility.TryReturnInventory(ref ECB, Prefabs, PrefabDatabase, returns, position.Value,
            DroneRecoveryReasonEnum.ConstructionCancellation))
        {
            return false;
        }

        site.Flags |= ConstructionSiteFlags.Cancelled;
        Sites[target] = site;
        ECB.DestroyEntity(target);
        return true;
    }
}
