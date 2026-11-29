using Unity.Entities;

internal static class FluidTransferEndpointUtility
{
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
