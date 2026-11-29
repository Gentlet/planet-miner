using System.Collections.Generic;
using Unity.Entities;

internal static class FluidPumpConnectionUtility
{
    internal static bool TryGetNetworks(FluidNetworkWorldState state, Entity pump,
        out FluidNetwork source, out FluidNetwork target, out ulong outletOrder)
    {
        source = null;
        target = null;
        outletOrder = 0;
        if (!state.ConnectionsByBuilding.TryGetValue(pump, out var connections) ||
            !TryGetEnds(connections, out var input, out var output) ||
            !state.Topology.NetworkByBuilding.TryGetValue(input.Storage, out source) ||
            !state.Topology.NetworkByBuilding.TryGetValue(output.Storage, out target))
        {
            return false;
        }
        outletOrder = output.Order;
        return source != target && !source.ExceedsSpan && !target.ExceedsSpan;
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
