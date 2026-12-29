using System.Collections.Generic;
using Unity.Entities;

internal static class FluidPumpConnectionUtility
{
    internal static bool TryGetNetworks(EntityManager manager, FluidNetworkWorldState state, Entity pump,
        out FluidNetwork source, out FluidNetwork target, out ulong outletOrder)
    {
        source = null;
        target = null;
        outletOrder = 0;
        if (!state.ConnectionsByBuilding.TryGetValue(pump, out var connections) ||
            !TryGetEnds(connections, out var input, out var output) ||
            !FluidTransferEndpointUtility.TryGetConnectedNetwork(manager, state, input.Storage, out source) ||
            !FluidTransferEndpointUtility.TryGetConnectedNetwork(manager, state, output.Storage, out target))
        {
            return false;
        }
        outletOrder = output.Order;
        return source != target && input.Allows(source.FluidId, FluidInventoryMode.Input) &&
            output.Allows(source.FluidId, FluidInventoryMode.Output);
    }

    internal static bool TryGetEnds(List<FluidBuildingConnection> connections, out FluidBuildingConnection input,
        out FluidBuildingConnection output)
    {
        input = default;
        output = default;
        foreach (var connection in connections)
        {
            if (connection.IsPumpInput)
            {
                input = connection;
            }
            else
            {
                output = connection;
            }
        }
        return input.Storage != Entity.Null && output.Storage != Entity.Null;
    }
}
