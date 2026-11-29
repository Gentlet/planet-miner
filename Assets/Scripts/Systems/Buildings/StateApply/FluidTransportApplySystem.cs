using System.Collections.Generic;
using Unity.Entities;

/// <summary>이번 틱에 승인된 유체 이송 계획을 실제 재고에 반영한다.</summary>
[UpdateInGroup(typeof(BuildingStateApplyGroup))]
[UpdateBefore(typeof(ItemLifecycleApplySystem))]
[UpdateBefore(typeof(ConstructionLifecycleApplySystem))]
public partial class FluidTransportApplySystem : SystemBase
{
    private EntityQuery _configuration;

    protected override void OnCreate()
    {
        _configuration = GetEntityQuery(ComponentType.ReadOnly<FluidConfig>(), ComponentType.ReadOnly<FluidTransferApplyPlanElement>());
        RequireForUpdate(_configuration);
    }

    protected override void OnUpdate()
    {
        Entity owner = _configuration.GetSingletonEntity();
        var plan = EntityManager.GetBuffer<FluidTransferApplyPlanElement>(owner, true);
        if (plan.Length > 0)
        {
            ApplyTransfers(EntityManager.GetComponentObject<FluidNetworkWorldState>(owner), plan);
        }
    }

    private void ApplyTransfers(FluidNetworkWorldState state, in DynamicBuffer<FluidTransferApplyPlanElement> plan)
    {
        var blocked = new HashSet<int>();
        foreach (var row in plan)
        {
            if (!FluidTransferEndpointUtility.TryRead(EntityManager, state, row.Endpoint, out int fluidId, out double amount) ||
                fluidId != row.BeforeFluidId || amount != row.BeforeAmount)
            {
                blocked.Add(row.Group);
            }
        }

        // 공유 잔량을 쓰는 양쪽/이웃 경로를 모두 확인한 뒤 승인된 최종 수량만 게시한다.
        foreach (var row in plan)
        {
            if (blocked.Contains(row.Group) || row.BeforeAmount == row.AfterAmount)
            {
                continue;
            }
            var endpoint = row.Endpoint;
            if (endpoint.IsNetwork)
            {
                var network = state.Topology.NetworkByBuilding[endpoint.Building];
                network.Amount = row.AfterAmount;
                network.FluidId = row.AfterAmount > 0 ? row.AfterFluidId : 0;
            }
            else
            {
                var inventory = EntityManager.GetBuffer<FluidInventoryElement>(endpoint.Building);
                FluidInventoryUtility.SetAmount(ref inventory, endpoint.FluidId, endpoint.Mode, row.AfterAmount);
            }
        }
    }
}
