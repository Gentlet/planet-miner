using Unity.Entities;

internal static class FluidTransferEndpointUtility
{
    internal static bool TryGetConnectedNetwork(EntityManager manager, FluidNetworkWorldState state, Entity storage,
        out FluidNetwork network)
    {
        // 철거 대기 여부는 실제로 맞닿은 설비의 자격이다. 같은 망의 다른 접속과 공동 잔량은 그대로 유지한다.
        network = null;
        return !manager.HasComponent<PendingBuildingDemolition>(storage) &&
            state.Topology.NetworkByBuilding.TryGetValue(storage, out network) && !network.ExceedsSpan;
    }

    internal static bool TryRead(EntityManager manager, FluidNetworkWorldState state, in FluidTransferEndpoint endpoint,
        out int fluidId, out double amount)
    {
        fluidId = 0;
        amount = 0;
        if (endpoint.IsNetwork)
        {
            if (!state.Topology.NetworkByBuilding.TryGetValue(endpoint.Building, out var network) || network.ExceedsSpan)
            {
                return false;
            }
            fluidId = network.Amount > 0 ? network.FluidId : 0;
            amount = network.Amount;
            return true;
        }
        if (!manager.HasBuffer<FluidInventoryElement>(endpoint.Building) ||
            manager.HasComponent<PendingBuildingDemolition>(endpoint.Building))
        {
            return false;
        }
        var inventory = manager.GetBuffer<FluidInventoryElement>(endpoint.Building, true);
        fluidId = endpoint.FluidId;
        amount = FluidInventoryUtility.GetAmount(inventory, fluidId, endpoint.Mode);
        return true;
    }
}
