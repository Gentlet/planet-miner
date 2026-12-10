using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>World가 공동 잔량을 소유한다. 망 관계는 EndBuilding에서, 이송 수량은 건물 StateApply에서 확정한다.</summary>
internal sealed class FluidNetworkWorldState : IComponentData
{
    public FluidTopologyResult Topology = new();
    public List<FluidStorageMember> Members = new();
    public List<FluidStorageConnection> Connections = new();
    public ulong NextConnectionOrder;
    public int MaximumSpan;
    public Dictionary<(Entity Building, Entity Storage), ulong> ConnectionOrders = new();
    public Dictionary<Entity, List<FluidBuildingConnection>> ConnectionsByBuilding = new();
    public Dictionary<(int2 Cell, DirectionEnum Face), int> StorageByFace = new();
}

internal readonly struct FluidBuildingConnection
{
    public readonly Entity Storage;
    public readonly bool IsPumpInput;
    public readonly ulong Order;

    public FluidBuildingConnection(Entity storage, bool isPumpInput, ulong order)
    {
        Storage = storage;
        IsPumpInput = isPumpInput;
        Order = order;
    }
}

internal static class FluidNetworkPublication
{
    private readonly struct PlacedFluidBuilding
    {
        public readonly Entity Entity;
        public readonly int2 Origin;
        public readonly int2 Footprint;
        public readonly DirectionEnum Direction;
        public readonly BuildingFluidConfig Config;
        public readonly PlacementStamp Stamp;

        public PlacedFluidBuilding(Entity entity, int2 origin, int2 footprint, DirectionEnum direction,
            in BuildingFluidConfig config, in PlacementStamp stamp)
        {
            Entity = entity;
            Origin = origin;
            Footprint = footprint;
            Direction = direction;
            Config = config;
            Stamp = stamp;
        }
    }

    internal static void Publish(EntityManager manager, EntityQuery configQuery)
    {
        if (configQuery.IsEmptyIgnoreFilter)
        {
            return;
        }
        Entity configEntity = configQuery.GetSingletonEntity();
        int maximumSpan = manager.GetComponentData<FluidConfig>(configEntity).MaximumNetworkSpan;
        if (!manager.HasComponent<FluidNetworkWorldState>(configEntity))
        {
            manager.AddComponentObject(configEntity, new FluidNetworkWorldState());
        }
        var state = manager.GetComponentObject<FluidNetworkWorldState>(configEntity);
        var buildings = ReadBuildings(manager);
        var members = new List<FluidStorageMember>();
        var faces = new Dictionary<(int2 Cell, DirectionEnum Face), int>();
        var undergroundIndices = new Dictionary<Entity, int>();
        foreach (var building in buildings)
        {
            if (building.Config.Role is not (FluidBuildingRole.Pipe or FluidBuildingRole.Tank))
            {
                continue;
            }
            double capacity = building.Config.NetworkCapacity;
            bool isUnderground = manager.HasComponent<UndergroundEndpoint>(building.Entity);
            if (isUnderground)
            {
                var end = manager.GetComponentData<UndergroundEndpoint>(building.Entity);
                var segment = new UndergroundSegment(building.Origin, manager.GetComponentData<GridPosition>(end.Partner).Value);
                capacity = UndergroundSegment.CapacityPerEndpoint(capacity, segment.Distance);
                undergroundIndices.Add(building.Entity, members.Count);
                // 거리 초과 또는 한쪽 비활성은 지상 접속만 닫고, 두 끝이 소유한 유체를 같은 독립 망에 보존한다.
                if (segment.Distance - 1 <= end.Transport.MaximumGap &&
                    !manager.HasComponent<Disabled>(building.Entity) && !manager.HasComponent<Disabled>(end.Partner))
                {
                    faces.Add((building.Origin, FluidConnectionGeometry.OppositeFace(segment.Direction)), members.Count);
                }
            }
            int2 size = BuildingFootprintUtility.GetEffectiveSize(building.Footprint, building.Direction);
            int preferredFluid = 0;
            if (!isUnderground)
            {
                foreach (var face in FluidConnectionGeometry.EnumerateOuterFaces(building.Origin, size))
                {
                    faces.Add(face, members.Count);
                }
                if (manager.HasComponent<FluidPipeState>(building.Entity))
                {
                    preferredFluid = manager.GetComponentData<FluidPipeState>(building.Entity).PendingFluidId;
                }
            }
            members.Add(new FluidStorageMember(building.Entity, building.Origin, size, capacity, preferredFluid));
        }
        var connections = FindConnections(faces);
        foreach (var entry in undergroundIndices)
        {
            var end = manager.GetComponentData<UndergroundEndpoint>(entry.Key);
            if (!end.IsEntrance) continue;
            int mate = undergroundIndices[end.Partner];
            var segment = new UndergroundSegment(members[entry.Value].Origin, members[mate].Origin);
            connections.Add(new FluidStorageConnection(entry.Value, mate, segment.Start, segment.Direction));
        }
        var connectedFaces = new byte[members.Count];
        PublishBuildingConnections(state, buildings, members, faces, connectedFaces);
        if (!MatchesTopology(state, members, connections, maximumSpan) || HasRecoveredFace(state))
        {
            var supplyOrders = ReadSupplyOrders(manager, state, buildings, BuildStorageAdjacency(members, connections));
            state.Topology = FluidNetworkTopology.Rebuild(members, connections, state.Topology.Networks,
                supplyOrders, maximumSpan, ref state.NextConnectionOrder);
            if (ResolveInitialConnections(state.Topology, members))
            {
                PublishBuildingConnections(state, buildings, members, faces, connectedFaces);
            }

            state.Members = members;
            state.Connections = connections;
            state.MaximumSpan = maximumSpan;
        }
        state.StorageByFace = faces;
        PublishPipeFaces(manager, state.Topology, members, connectedFaces);
    }

    private static bool ResolveInitialConnections(FluidTopologyResult topology, List<FluidStorageMember> members)
    {
        bool changed = false;
        for (int i = 0; i < members.Count; i++)
        {
            var member = members[i];
            if (member.PendingFluidId == 0 || topology.NetworkByBuilding[member.Building].FluidId != member.PendingFluidId)
            {
                continue;
            }

            members[i] = new FluidStorageMember(member.Building, member.Origin, member.Footprint, member.Capacity);
            changed = true;
        }
        return changed;
    }

    private static void PublishPipeFaces(EntityManager manager, FluidTopologyResult topology,
        List<FluidStorageMember> members, byte[] connectedFaces)
    {
        foreach (var link in topology.ConnectedFaces)
        {
            connectedFaces[link.First] |= (byte)(1 << (int)link.FirstFace);
            connectedFaces[link.Second] |= (byte)(1 << (int)FluidConnectionGeometry.OppositeFace(link.FirstFace));
        }
        for (int i = 0; i < members.Count; i++)
        {
            var member = members[i];
            if (!manager.HasComponent<FluidPipeState>(member.Building))
            {
                continue;
            }

            var pipe = manager.GetComponentData<FluidPipeState>(member.Building);
            if (pipe.PendingFluidId != member.PendingFluidId || pipe.ConnectedFaces != connectedFaces[i])
            {
                manager.SetComponentData(member.Building, new FluidPipeState
                {
                    PendingFluidId = member.PendingFluidId,
                    ConnectedFaces = connectedFaces[i]
                });
            }
        }
    }

    private static List<PlacedFluidBuilding> ReadBuildings(EntityManager manager)
    {
        using var query = new EntityQueryBuilder(Allocator.Temp)
            .WithAll<FluidBuilding, GridPosition, BuildingFootprint, PlacementStamp>()
            .AddAdditionalQuery()
            .WithAll<FluidBuilding, GridPosition, BuildingFootprint, PlacementStamp, UndergroundEndpoint, Disabled>()
            .WithOptions(EntityQueryOptions.IncludeDisabledEntities).Build(manager);
        using var buildings = query.ToEntityArray(Allocator.Temp);
        var buildingsSnapshot = new List<PlacedFluidBuilding>();
        foreach (Entity entity in buildings)
        {
            var config = manager.GetComponentData<FluidBuilding>(entity).Config;
            var direction = config.Role == FluidBuildingRole.Pump
                ? manager.GetComponentData<Direction>(entity).dir
                : BuildingFootprintUtility.GetFootprintDirection(manager, entity);
            buildingsSnapshot.Add(new PlacedFluidBuilding(entity, manager.GetComponentData<GridPosition>(entity).Value,
                manager.GetComponentData<BuildingFootprint>(entity).Size,
                direction, config, manager.GetComponentData<PlacementStamp>(entity)));
        }
        buildingsSnapshot.Sort((left, right) => PlacementStamp.Compare(!left.Stamp.IsDefault, left.Stamp, left.Origin,
            !right.Stamp.IsDefault, right.Stamp, right.Origin));
        return buildingsSnapshot;
    }

    private static void PublishBuildingConnections(FluidNetworkWorldState state, List<PlacedFluidBuilding> buildings,
        List<FluidStorageMember> members, Dictionary<(int2 Cell, DirectionEnum Face), int> faces, byte[] connectedFaces)
    {
        var orders = new Dictionary<(Entity Building, Entity Storage), ulong>();
        state.ConnectionsByBuilding.Clear();
        foreach (var building in buildings)
        {
            if (building.Config.Role is FluidBuildingRole.Pipe or FluidBuildingRole.Tank)
            {
                continue;
            }
            var connections = new List<FluidBuildingConnection>();
            bool isPump = building.Config.Role == FluidBuildingRole.Pump;
            DirectionEnum inputFace = FluidConnectionGeometry.OppositeFace(building.Direction);
            int2 size = BuildingFootprintUtility.GetEffectiveSize(building.Footprint, building.Direction);
            foreach (var (cell, face) in FluidConnectionGeometry.EnumerateOuterFaces(building.Origin, size))
            {
                if ((isPump && face != building.Direction && face != inputFace) ||
                    !FluidConnectionGeometry.TryGetAdjacentCell(cell, face, out int2 adjacent) ||
                    !faces.TryGetValue((adjacent, FluidConnectionGeometry.OppositeFace(face)), out int storageIndex) ||
                    members[storageIndex].PendingFluidId != 0)
                {
                    continue;
                }
                connectedFaces[storageIndex] |= (byte)(1 << (int)FluidConnectionGeometry.OppositeFace(face));
                Entity storage = members[storageIndex].Building;
                var key = (building.Entity, storage);
                if (orders.ContainsKey(key))
                {
                    continue;
                }
                if (!state.ConnectionOrders.TryGetValue(key, out ulong order))
                {
                    order = ++state.NextConnectionOrder;
                }
                orders.Add(key, order);
                connections.Add(new FluidBuildingConnection(storage, isPump && face == inputFace, order));
            }
            // 실제 접속과 순번은 철거 대기 중에도 보존한다. 이송 준비와 적용은 이번 틱 철거 상태를 읽는다.
            if (connections.Count > 0)
            {
                state.ConnectionsByBuilding.Add(building.Entity, connections);
            }
        }
        state.ConnectionOrders = orders;
    }

    private static Dictionary<(Entity Member, int FluidId), ulong> ReadSupplyOrders(EntityManager manager,
        FluidNetworkWorldState state, List<PlacedFluidBuilding> buildings, Dictionary<Entity, List<FluidStorageMember>> adjacency)
    {
        using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<RecipeRegistry>(), ComponentType.ReadOnly<RecipeConfigElement>());
        DynamicBuffer<RecipeConfigElement> recipes = query.CalculateEntityCount() == 1
            ? manager.GetBuffer<RecipeConfigElement>(query.GetSingletonEntity(), true) : default;
        var orders = new Dictionary<(Entity Member, int FluidId), ulong>();
        foreach (var building in buildings)
        {
            if (manager.HasComponent<PendingBuildingDemolition>(building.Entity))
            {
                continue;
            }
            if (!state.ConnectionsByBuilding.TryGetValue(building.Entity, out var connected))
            {
                continue;
            }
            if (building.Config.Role == FluidBuildingRole.WaterIntake)
            {
                foreach (var connection in connected)
                {
                    RecordOutputOrder(orders, connection, building.Config.ProducedFluidId);
                }
            }
            else if (building.Config.Role == FluidBuildingRole.Crafter && recipes.IsCreated &&
                RecipeConfigLookupUtility.TryGetRecipe(recipes, manager.GetComponentData<CrafterState>(building.Entity).SelectedRecipeId, out var recipe) &&
                recipe.IsUnlocked)
            {
                var inventory = manager.GetBuffer<FluidInventoryElement>(building.Entity, true);
                for (int i = 0; i < recipe.FluidOutputs.Length; i++)
                {
                    int fluidId = recipe.FluidOutputs[i].FluidId;
                    double required = FluidInventoryUtility.GetRecipeAmount(recipe.FluidIngredients, fluidId);
                    bool needsInput = required > FluidInventoryUtility.GetAmount(inventory, fluidId, FluidInventoryMode.Input);
                    foreach (var connection in connected)
                    {
                        if (!needsInput || !state.Topology.NetworkByBuilding.TryGetValue(connection.Storage, out var current) || current.Amount == 0)
                        {
                            RecordOutputOrder(orders, connection, fluidId);
                        }
                    }
                }
            }
            else if (building.Config.Role == FluidBuildingRole.Pump)
            {
                if (FluidPumpConnectionUtility.TryGetEnds(connected, out var input, out var output) &&
                    state.Topology.NetworkByBuilding.TryGetValue(input.Storage, out var source) && source.Amount > 0 &&
                    !HasStorageBypass(input.Storage, output.Storage, source.FluidId, adjacency, state.Topology.NetworkByBuilding))
                {
                    RecordOutputOrder(orders, output, source.FluidId);
                }
            }
        }
        return orders;
    }

    private static Dictionary<Entity, List<FluidStorageMember>> BuildStorageAdjacency(List<FluidStorageMember> members,
        List<FluidStorageConnection> connections)
    {
        var adjacency = new Dictionary<Entity, List<FluidStorageMember>>(members.Count);
        foreach (var member in members)
        {
            adjacency.Add(member.Building, new List<FluidStorageMember>());
        }
        foreach (var edge in connections)
        {
            var first = members[edge.First];
            var second = members[edge.Second];
            adjacency[first.Building].Add(second);
            adjacency[second.Building].Add(first);
        }
        return adjacency;
    }

    private static bool HasStorageBypass(Entity input, Entity output, int fluidId, Dictionary<Entity, List<FluidStorageMember>> adjacency,
        Dictionary<Entity, FluidNetwork> previousNetworks)
    {
        // 우회된 펌프는 공급원이 아니다. 이번에 실제 완공 또는 철거된 저장 설비 연결을 사용한다.
        var visited = new HashSet<Entity> { input };
        var pending = new Queue<Entity>();
        pending.Enqueue(input);
        while (pending.TryDequeue(out Entity current))
        {
            if (current == output)
            {
                return true;
            }
            foreach (var neighbor in adjacency[current])
            {
                if ((neighbor.PendingFluidId != 0 && neighbor.PendingFluidId != fluidId) ||
                    (previousNetworks.TryGetValue(neighbor.Building, out var existing) && existing.Amount > 0 && existing.FluidId != fluidId))
                {
                    continue;
                }
                if (visited.Add(neighbor.Building))
                {
                    pending.Enqueue(neighbor.Building);
                }
            }
        }
        return false;
    }

    private static void RecordOutputOrder(Dictionary<(Entity Member, int FluidId), ulong> orders,
        in FluidBuildingConnection connection, int fluidId)
    {
        var key = (connection.Storage, fluidId);
        if (!orders.TryGetValue(key, out ulong order) || connection.Order < order)
        {
            orders[key] = connection.Order;
        }
    }

    private static List<FluidStorageConnection> FindConnections(Dictionary<(int2 Cell, DirectionEnum Face), int> faces)
    {
        var connections = new List<FluidStorageConnection>();
        foreach (var entry in faces)
        {
            var address = entry.Key;
            if (FluidConnectionGeometry.TryGetAdjacentCell(address.Cell, address.Face, out int2 adjacent) &&
                faces.TryGetValue((adjacent, FluidConnectionGeometry.OppositeFace(address.Face)), out int other) &&
                entry.Value < other)
            {
                connections.Add(new FluidStorageConnection(entry.Value, other, address.Cell, address.Face));
            }
        }
        return connections;
    }

    private static bool MatchesTopology(FluidNetworkWorldState state, List<FluidStorageMember> members,
        List<FluidStorageConnection> connections, int span)
    {
        if (state.MaximumSpan != span || state.Members.Count != members.Count || state.Connections.Count != connections.Count)
        {
            return false;
        }
        for (int i = 0; i < members.Count; i++)
        {
            var current = members[i];
            var previous = state.Members[i];
            if (current.Building != previous.Building || current.Capacity != previous.Capacity ||
                current.PendingFluidId != previous.PendingFluidId ||
                math.any(current.Origin != previous.Origin) || math.any(current.Footprint != previous.Footprint))
            {
                return false;
            }
        }
        for (int i = 0; i < connections.Count; i++)
        {
            var current = connections[i];
            var previous = state.Connections[i];
            if (current.First != previous.First || current.Second != previous.Second || current.FirstFace != previous.FirstFace ||
                math.any(current.FirstCell != previous.FirstCell))
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasRecoveredFace(FluidNetworkWorldState state)
    {
        foreach (var (waiting, neighbor) in state.Topology.WaitingConnections)
        {
            var attached = state.Topology.NetworkByBuilding[state.Members[neighbor].Building];
            if (attached.Amount > 0 && attached.FluidId == state.Members[waiting].PendingFluidId)
            {
                return true;
            }
        }
        foreach (var blocked in state.Topology.BlockedConnections)
        {
            var first = state.Topology.NetworkByBuilding[state.Members[blocked.First].Building];
            var second = state.Topology.NetworkByBuilding[state.Members[blocked.Second].Building];
            if (first.Amount == 0 || second.Amount == 0 || first.FluidId == second.FluidId)
            {
                return true;
            }
        }
        return false;
    }
}
