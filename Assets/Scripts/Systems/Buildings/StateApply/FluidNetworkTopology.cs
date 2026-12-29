using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;

internal readonly struct FluidStorageMember
{
    public readonly Entity Building;
    public readonly int2 Origin;
    public readonly int2 Footprint;
    public readonly double Capacity;
    public readonly int PendingFluidId;

    public FluidStorageMember(Entity building, int2 origin, int2 footprint, double capacity, int pendingFluidId = 0)
    {
        Building = building;
        Origin = origin;
        Footprint = footprint;
        Capacity = capacity;
        PendingFluidId = pendingFluidId;
    }
}

internal readonly struct FluidStorageConnection
{
    public readonly int First;
    public readonly int Second;
    public readonly int2 FirstCell;
    public readonly DirectionEnum FirstFace;

    public FluidStorageConnection(int first, int second, int2 firstCell, DirectionEnum firstFace)
    {
        First = first;
        Second = second;
        FirstCell = firstCell;
        FirstFace = firstFace;
    }
}

internal sealed class FluidNetwork
{
    public int FluidId;
    public double Amount;
    public double Capacity;
    public ulong FirstConnectionOrder;
    public bool ExceedsSpan;
    public readonly List<FluidStorageMember> Members = new();
}

internal sealed class FluidTopologyResult
{
    public readonly List<FluidNetwork> Networks = new();
    public readonly List<FluidStorageConnection> ConnectedFaces = new();
    public readonly List<FluidStorageConnection> BlockedConnections = new();
    public readonly List<(int Waiting, int Neighbor)> WaitingConnections = new();
    public readonly Dictionary<Entity, FluidNetwork> NetworkByBuilding = new();
}

/// <summary>완공/철거로 달라진 연결에서 공동 잔량을 한 번 정산한다. 입력 목록의 순서는 설치 기록과 좌표로 고정한다.</summary>
internal static class FluidNetworkTopology
{
    private struct MemberStock
    {
        public FluidNetwork PreviousNetwork;
        public int FluidId;
        public double Amount;
        public ulong FirstConnectionOrder;
        public ulong FirstSupplyConnectionOrder;
    }

    internal static FluidTopologyResult Rebuild(IReadOnlyList<FluidStorageMember> members,
        IReadOnlyList<FluidStorageConnection> connections, IReadOnlyList<FluidNetwork> previous,
        IReadOnlyDictionary<(Entity Member, int FluidId), ulong> supplyOrders, int maximumSpan, ref ulong nextConnectionOrder) =>
        Rebuild(members, connections, previous, _ => supplyOrders, maximumSpan, ref nextConnectionOrder);

    // 새 빈 관을 배속하기 전에 잔량이 남아 있고 길이 제한 안인 구간의 대표와 유체만 공급 판정에 넘긴다.
    internal delegate IReadOnlyDictionary<(Entity Member, int FluidId), ulong> SupplyOrderReader(
        IReadOnlyDictionary<Entity, (int Root, int FluidId)> eligibleSegments);

    internal static FluidTopologyResult Rebuild(IReadOnlyList<FluidStorageMember> members,
        IReadOnlyList<FluidStorageConnection> connections, IReadOnlyList<FluidNetwork> previous,
        SupplyOrderReader readSupplyOrders, int maximumSpan, ref ulong nextConnectionOrder)
    {
        var indices = new Dictionary<Entity, int>(members.Count);
        var adjacency = new List<int>[members.Count];
        for (int i = 0; i < members.Count; i++)
        {
            indices.Add(members[i].Building, i);
            adjacency[i] = new List<int>();
        }
        foreach (var link in connections)
        {
            adjacency[link.First].Add(link.Second);
            adjacency[link.Second].Add(link.First);
        }

        var stock = DividePreviousStock(previous, indices, ref nextConnectionOrder);
        // 빈 관의 소속을 정하기 전에 이번 물리 연결에 실제로 남은 유체 구간으로만 공급 자격을 정한다.
        var segments = ResolveStoredFluidComponents(members, adjacency, stock, maximumSpan);
        foreach (var (key, order) in readSupplyOrders(segments))
        {
            if (segments.TryGetValue(key.Member, out var segment) && segment.FluidId == key.FluidId)
            {
                ref var source = ref stock[segment.Root];
                source.FirstSupplyConnectionOrder = Earliest(source.FirstSupplyConnectionOrder, order);
            }
        }
        foreach (var (member, segment) in segments)
        {
            stock[indices[member]].FirstSupplyConnectionOrder = stock[segment.Root].FirstSupplyConnectionOrder;
        }
        var kinds = AssignFluidTypes(members, stock, adjacency);
        return AssembleNetworks(members, connections, adjacency, stock, kinds, maximumSpan, ref nextConnectionOrder);
    }

    private static MemberStock[] DividePreviousStock(IReadOnlyList<FluidNetwork> previous,
        Dictionary<Entity, int> indices, ref ulong nextConnectionOrder)
    {
        var stock = new MemberStock[indices.Count];
        foreach (var network in previous)
        {
            nextConnectionOrder = Math.Max(nextConnectionOrder, network.FirstConnectionOrder);
            double remainingAmount = network.Amount;
            double remainingCapacity = network.Capacity;
            bool stockFitsCapacity = network.Amount <= network.Capacity;
            for (int i = 0; i < network.Members.Count; i++)
            {
                var member = network.Members[i];
                double desiredShare = i == network.Members.Count - 1 || remainingCapacity <= member.Capacity
                    ? remainingAmount
                    : remainingAmount * (member.Capacity / remainingCapacity);
                if (stockFitsCapacity)
                {
                    // 합산 용량의 반올림 잔차가 작은 구성원의 수납 한도를 넘기지 않게 한다.
                    desiredShare = Math.Min(desiredShare, member.Capacity);
                }
                double share = TakeShare(ref remainingAmount, desiredShare);
                remainingCapacity -= member.Capacity;
                // 실제로 삭제된 파이프/탱크 몫도 먼저 계산한다. 살아 있는 구성원의 몫만 새 망으로 옮긴다.
                if (indices.TryGetValue(member.Building, out int index))
                {
                    stock[index] = new MemberStock
                    {
                        PreviousNetwork = network,
                        FluidId = network.FluidId,
                        Amount = share,
                        FirstConnectionOrder = network.FirstConnectionOrder
                    };
                }
            }
        }
        return stock;
    }

    private static double TakeShare(ref double remainingAmount, double desiredShare)
    {
        // 표현 가능한 차감으로만 분리/철거 몫을 정한다. 작은 몫을 차감할 수 없으면 기존 잔량에 남긴다.
        double remainingAfter = remainingAmount - desiredShare;
        if (FluidQuantityMath.AdditionRoundoff(remainingAmount, -desiredShare, remainingAfter) > 0)
        {
            remainingAfter = FluidQuantityMath.AdjacentAmount(remainingAfter, 1);
        }
        double share = FluidQuantityMath.AddWithoutRoundingUp(remainingAmount, -remainingAfter);
        remainingAmount = remainingAfter;
        return share;
    }

    private static Dictionary<Entity, (int Root, int FluidId)> ResolveStoredFluidComponents(
        IReadOnlyList<FluidStorageMember> members, List<int>[] adjacency, MemberStock[] stock, int maximumSpan)
    {
        var segments = new Dictionary<Entity, (int Root, int FluidId)>(members.Count);
        var visited = new bool[stock.Length];
        var component = new List<int>();
        for (int start = 0; start < stock.Length; start++)
        {
            int fluidId = stock[start].FluidId;
            if (visited[start] || fluidId == 0)
            {
                continue;
            }
            visited[start] = true;
            component.Clear();
            component.Add(start);
            bool hasStock = false;
            int2 minimumCell = members[start].Origin;
            int2 maximumCell = minimumCell;
            for (int index = 0; index < component.Count; index++)
            {
                int current = component[index];
                IncludeCellRange(members[current], ref minimumCell, ref maximumCell);
                hasStock |= stock[current].Amount > 0;
                foreach (int neighbor in adjacency[current])
                {
                    if (!visited[neighbor] && stock[neighbor].FluidId == fluidId)
                    {
                        visited[neighbor] = true;
                        component.Add(neighbor);
                    }
                }
            }
            // 개별 몫이 0이어도 유체가 남은 같은 종류의 연결 구간은 실제 공급 포트를 유지한다.
            // 완전히 비어 분리된 구간은 새 연결에 어느 종류로든 참여할 수 있다.
            bool exceedsSpan = ExceedsSpan(minimumCell, maximumCell, maximumSpan);
            foreach (int index in component)
            {
                if (!hasStock)
                {
                    stock[index].FluidId = 0;
                }
                else if (!exceedsSpan)
                {
                    segments.Add(members[index].Building, (start, fluidId));
                }
            }
        }
        return segments;
    }

    private static void IncludeCellRange(in FluidStorageMember member, ref int2 minimum, ref int2 maximum)
    {
        minimum = math.min(minimum, member.Origin);
        maximum = math.max(maximum, member.Origin + (member.Footprint - new int2(1)));
    }

    private static bool ExceedsSpan(int2 minimum, int2 maximum, int maximumSpan) =>
        (long)maximum.x - minimum.x + 1 > maximumSpan || (long)maximum.y - minimum.y + 1 > maximumSpan;

    private static int[] AssignFluidTypes(IReadOnlyList<FluidStorageMember> members, MemberStock[] stock, List<int>[] adjacency)
    {
        var kinds = new int[stock.Length];
        var occupied = new List<int>();
        for (int i = 0; i < stock.Length; i++)
        {
            kinds[i] = stock[i].FluidId;
            if (kinds[i] != 0)
            {
                occupied.Add(i);
            }
        }
        occupied.Sort((left, right) => CompareOccupied(left, right, stock));

        var visited = new bool[stock.Length];
        var pending = new Queue<int>();
        foreach (int start in occupied)
        {
            if (visited[start])
            {
                continue;
            }
            int fluidId = kinds[start];
            visited[start] = true;
            pending.Enqueue(start);
            while (pending.TryDequeue(out int current))
            {
                foreach (int neighbor in adjacency[current])
                {
                    int preferred = members[neighbor].PendingFluidId;
                    if (visited[neighbor] || (preferred != 0 && preferred != fluidId) ||
                        (kinds[neighbor] != 0 && kinds[neighbor] != fluidId))
                    {
                        continue;
                    }
                    visited[neighbor] = true;
                    kinds[neighbor] = fluidId;
                    pending.Enqueue(neighbor);
                }
            }
        }
        return kinds;
    }

    private static int CompareOccupied(int left, int right, MemberStock[] stock)
    {
        int comparison = Earliest(stock[left].FirstSupplyConnectionOrder, ulong.MaxValue)
            .CompareTo(Earliest(stock[right].FirstSupplyConnectionOrder, ulong.MaxValue));
        if (comparison != 0)
        {
            return comparison;
        }
        comparison = stock[left].FirstConnectionOrder.CompareTo(stock[right].FirstConnectionOrder);
        return comparison != 0 ? comparison : left.CompareTo(right);
    }

    private static FluidTopologyResult AssembleNetworks(IReadOnlyList<FluidStorageMember> members,
        IReadOnlyList<FluidStorageConnection> connections, List<int>[] adjacency, MemberStock[] stock, int[] kinds,
        int maximumSpan, ref ulong nextConnectionOrder)
    {
        var result = new FluidTopologyResult();
        var visited = new bool[members.Count];
        var pending = new Queue<int>();
        var component = new List<int>();
        var previousMemberCounts = new Dictionary<FluidNetwork, int>();
        for (int start = 0; start < members.Count; start++)
        {
            if (visited[start])
            {
                continue;
            }

            var network = new FluidNetwork { FluidId = kinds[start] };
            component.Clear();
            previousMemberCounts.Clear();
            double capacity = 0;
            double capacityRoundoff = 0;
            int2 minimumCell = members[start].Origin;
            int2 maximumCell = minimumCell;
            visited[start] = true;
            pending.Enqueue(start);
            while (pending.TryDequeue(out int current))
            {
                var member = members[current];
                network.Members.Add(member);
                component.Add(current);
                var previous = stock[current].PreviousNetwork;
                if (previous != null)
                {
                    previousMemberCounts.TryGetValue(previous, out int count);
                    previousMemberCounts[previous] = count + 1;
                }
                FluidQuantityMath.Accumulate(ref capacity, ref capacityRoundoff, member.Capacity);
                network.FirstConnectionOrder = Earliest(network.FirstConnectionOrder, stock[current].FirstConnectionOrder);
                result.NetworkByBuilding.Add(member.Building, network);
                IncludeCellRange(member, ref minimumCell, ref maximumCell);
                foreach (int neighbor in adjacency[current])
                {
                    if (!visited[neighbor] && CanJoin(members, kinds, current, neighbor))
                    {
                        visited[neighbor] = true;
                        pending.Enqueue(neighbor);
                    }
                }
            }

            network.Capacity = FluidQuantityMath.AddWithoutRoundingUp(capacity, capacityRoundoff);
            network.Amount = SumNetworkStock(component, stock, previousMemberCounts);
            if (network.FirstConnectionOrder == 0)
            {
                network.FirstConnectionOrder = ++nextConnectionOrder;
            }
            network.ExceedsSpan = ExceedsSpan(minimumCell, maximumCell, maximumSpan);
            result.Networks.Add(network);
        }

        foreach (var link in connections)
        {
            bool firstWaiting = IsWaiting(members, kinds, link.First);
            bool secondWaiting = IsWaiting(members, kinds, link.Second);
            if (firstWaiting)
            {
                result.WaitingConnections.Add((link.First, link.Second));
            }
            if (secondWaiting)
            {
                result.WaitingConnections.Add((link.Second, link.First));
            }

            if (firstWaiting || secondWaiting)
            {
                continue;
            }

            if (kinds[link.First] == kinds[link.Second])
            {
                result.ConnectedFaces.Add(link);
            }
            else
            {
                result.BlockedConnections.Add(link);
            }
        }
        return result;
    }

    private static bool CanJoin(IReadOnlyList<FluidStorageMember> members, int[] kinds, int first, int second) =>
        kinds[first] == kinds[second] && !IsWaiting(members, kinds, first) && !IsWaiting(members, kinds, second);

    private static bool IsWaiting(IReadOnlyList<FluidStorageMember> members, int[] kinds, int index) =>
        kinds[index] == 0 && members[index].PendingFluidId != 0;

    private static double SumNetworkStock(List<int> component, MemberStock[] stock,
        Dictionary<FluidNetwork, int> previousMemberCounts)
    {
        double amount = 0;
        double roundoff = 0;
        foreach (int index in component)
        {
            var memberStock = stock[index];
            var previous = memberStock.PreviousNetwork;
            if (previous == null || !previousMemberCounts.TryGetValue(previous, out int count))
            {
                continue;
            }

            double contribution = memberStock.Amount;
            if (count == previous.Members.Count)
            {
                // 구성원이 하나도 갈라지거나 사라지지 않았다면 분배 오차 없이 공동 잔량을 한 번 더한다.
                contribution = previous.Amount;
                previousMemberCounts.Remove(previous);
            }
            FluidQuantityMath.Accumulate(ref amount, ref roundoff, contribution);
        }
        return FluidQuantityMath.AddWithoutRoundingUp(amount, roundoff);
    }

    private static ulong Earliest(ulong first, ulong second)
    {
        if (first == 0 || (second > 0 && second < first))
        {
            return second;
        }
        return first;
    }
}
