using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

internal struct DroneFlightStation
{
    public Entity Entity;
    public Entity Network;
    public DroneStationActivityBounds Bounds;
    public float2 Position;
    public int2 Anchor;
    public PlacementStamp Stamp;
    public bool HasStamp;
    public bool CanDock;
    public bool CanStore;
}

internal struct DroneFlightSite
{
    public int2 Anchor;
    public int2 Size;
}

internal struct DroneFlightPlan
{
    public DroneRouteEvaluationStatusEnum Status;
    public float Distance;
    public double RemainingCharge;
    // 다음 목표에서 남겨야 할 전력이다. 수집 후 바로 건설지에 납품하면 납품 비행과 현장에서의 귀환 비용을 포함한다.
    public double RequiredChargeAtTarget;
    public float2 NextPosition;
    public Entity ChargingStation;

    // 첫 충전 경유가 실제 출발 위치이면 운반 전에 이 정거장에서 충전해야 한다.
    public Entity GetChargingStationAtOrigin(float2 origin)
    {
        return math.all(NextPosition == origin) ? ChargingStation : Entity.Null;
    }
}

/// <summary>직선 자유 비행/충전 경유 거리와 필요 에너지를 같은 규칙으로 계획한다. 계획의 최대 충전량을 실물 배터리에 쓰지 않는다.</summary>
internal static partial class DroneFlightPlanningUtility
{
    // 한 구간의 비용은 거리와 소모율로 정한다. 창고에서는 충전하지 않으므로 다음 구간과 복귀 예비량까지 double로 합산한다.
    internal static bool CoversCharge(double available, double flightCost, float returnCharge) =>
        flightCost + returnCharge <= available;

    public static float ConstructionReturnCharge(float2 site, NativeList<DroneFlightStation> stations, float rate)
    {
        float nearestSquared = float.PositiveInfinity;
        for (int i = 0; i < stations.Length; i++)
        {
            if (stations[i].CanDock) nearestSquared = math.min(nearestSquared, math.distancesq(site, stations[i].Position));
        }
        return math.isfinite(nearestSquared) ? math.sqrt(nearestSquared) * rate : float.PositiveInfinity;
    }

    public static DroneFlightPlan Plan(float2 origin, float2 goal, double charge, float maximum,
        float rate, NativeList<DroneFlightStation> stations, float returnCharge = 0f)
    {
        return PlanLeg(origin, goal, charge, maximum, rate, stations, returnCharge, trySingleStop: returnCharge > 0f);
    }

    internal static DroneFlightPlan PlanLeg(float2 origin, float2 goal, double charge, float maximum,
        float rate, NativeList<DroneFlightStation> stations, float returnCharge = 0f, bool trySingleStop = false)
    {
        var result = new DroneFlightPlan
        {
            Status = DroneRouteEvaluationStatusEnum.WaitingForEnergy,
            NextPosition = goal,
            RemainingCharge = charge
        };
        float direct = math.distance(origin, goal);
        float directCost = direct * rate;
        if (CoversCharge(charge, directCost, returnCharge))
        {
            result.Status = DroneRouteEvaluationStatusEnum.Reachable;
            result.Distance = direct;
            result.RemainingCharge = charge - directCost;
            result.RequiredChargeAtTarget = returnCharge;
            return result;
        }

        // 마지막 충전소에서 현장까지 가는 데도 최소한 복귀 예비량만큼의 전력이 든다.
        if (!CoversCharge(maximum, returnCharge, returnCharge))
        {
            result.Status = DroneRouteEvaluationStatusEnum.Unreachable;
            return result;
        }
        if (trySingleStop && TrySingleStop(origin, goal, charge, maximum, rate, stations, returnCharge, out var shortRoute))
            return shortRoute;

        int count = stations.Length + 2;
        using var distances = new NativeArray<float>(count, Allocator.Temp);
        using var previous = new NativeArray<int>(count, Allocator.Temp);
        using var visited = new NativeArray<byte>(count, Allocator.Temp);
        SearchRoutes(origin, goal, true, charge, maximum, rate, stations, float.PositiveInfinity, distances, previous, visited, returnCharge);
        if (previous[1] < 0) return result;
        int first = FindFirstHop(1, previous);
        int last = previous[1];
        double lastCharge = last == 0 ? charge : maximum;
        float lastDistance = math.distance(Position(last, origin, goal, stations), goal);
        result.Status = DroneRouteEvaluationStatusEnum.Reachable;
        result.Distance = distances[1];
        result.RemainingCharge = lastCharge - lastDistance * rate;
        result.NextPosition = Position(first, origin, goal, stations);
        result.ChargingStation = first >= 2 ? stations[first - 2].Entity : Entity.Null;
        return result;
    }

    // 목표 노드를 생략하면 한도보다 짧은 정거장별 최단 구간을 구한다.
    private static void SearchRoutes(float2 origin, float2 goal, bool includeGoal, double charge, float maximum,
        float rate, NativeList<DroneFlightStation> stations, float exclusiveDistanceLimit,
        NativeArray<float> distances, NativeArray<int> previous, NativeArray<byte> visited, float returnCharge = 0f)
    {
        int count = distances.Length;
        for (int i = 0; i < count; i++)
        {
            distances[i] = float.MaxValue;
            previous[i] = -1;
        }
        distances[0] = 0f;
        int firstDestination = includeGoal ? 1 : 2;
        for (int step = 0; step < count; step++)
        {
            int node = -1;
            for (int i = 0; i < count; i++)
            {
                if (visited[i] != 0 || distances[i] == float.MaxValue) continue;
                if (node < 0 || distances[i] < distances[node] ||
                    (distances[i] == distances[node] && EarlierNode(i, node, stations)))
                {
                    node = i;
                }
            }
            if (node < 0 || node == 1) return;
            visited[node] = 1;
            float2 position = Position(node, origin, goal, stations);
            double available = node == 0 ? charge : maximum;
            for (int next = firstDestination; next < count; next++)
            {
                if (visited[next] != 0 || next == node) continue;
                if (next >= 2 && !stations[next - 2].CanDock) continue;
                float distance = math.distance(position, Position(next, origin, goal, stations));
                if (!CoversCharge(available, distance * rate, next == 1 ? returnCharge : 0f)) continue;
                float total = distances[node] + distance;
                if (total < exclusiveDistanceLimit && total < distances[next])
                {
                    distances[next] = total;
                    previous[next] = node;
                }
            }
        }
    }

    private static int FindFirstHop(int destination, NativeArray<int> previous)
    {
        int first = destination;
        while (previous[first] > 0)
        {
            first = previous[first];
        }
        return first;
    }

    public static DroneFlightPlan PlanViaSource(float2 origin, float2 source, float2 destination,
        double charge, float maximum, float rate, NativeList<DroneFlightStation> stations,
        float returnCharge = 0f, DroneFlightSearchCache cache = default)
    {
        if (returnCharge <= 0f)
            return SearchViaSource(origin, source, destination, charge, maximum, rate, stations, 0f, default, default);
        if (TryShortRouteViaSource(origin, source, destination, charge, maximum, rate, stations, returnCharge, out var shortRoute))
            return shortRoute;
        if (TryGetReverseBounds(origin, source, destination, charge, maximum, rate, stations, returnCharge,
                cache.Reverse, out var bounds))
        {
            var plan = SearchViaSource(origin, source, destination, charge, maximum, rate, stations, returnCharge, cache, bounds);
            if (plan.Status == DroneRouteEvaluationStatusEnum.Reachable && plan.Distance <= bounds.UpperDistance) return plan;
        }
        return SearchViaSource(origin, source, destination, charge, maximum, rate, stations, returnCharge, cache, default);
    }

    private static DroneFlightPlan SearchViaSource(float2 origin, float2 source, float2 destination,
        double charge, float maximum, float rate, NativeList<DroneFlightStation> stations,
        float returnCharge, DroneFlightSearchCache cache, in ReverseBounds bounds)
    {
        var first = PlanLeg(origin, source, charge, maximum, rate, stations);
        var best = new DroneFlightPlan { Status = DroneRouteEvaluationStatusEnum.WaitingForEnergy };
        if (first.Status == DroneRouteEvaluationStatusEnum.Reachable)
        {
            var second = bounds.Routes.IsCreated
                ? PlanFromPickup(source, destination, first.RemainingCharge, maximum, rate, stations, returnCharge, bounds)
                : PlanLeg(source, destination, first.RemainingCharge, maximum, rate, stations, returnCharge);
            if (second.Status == DroneRouteEvaluationStatusEnum.Reachable)
            {
                best = first;
                best.Distance += second.Distance;
                best.RemainingCharge = second.RemainingCharge;
                if (first.ChargingStation == Entity.Null)
                {
                    best.RequiredChargeAtTarget = (double)(math.distance(source, second.NextPosition) * rate) + second.RequiredChargeAtTarget;
                }
                if (best.ChargingStation == Entity.Null && second.ChargingStation != Entity.Null &&
                    math.all(second.NextPosition == source))
                {
                    // 수집점 자체에서 다음 구간을 위한 충전이 필요하면 그 도착부터 충전 경유로 유지한다.
                    best.ChargingStation = second.ChargingStation;
                }
            }
        }
        if (!CoversCharge(maximum, returnCharge, returnCharge))
        {
            if (best.Status != DroneRouteEvaluationStatusEnum.Reachable) best.Status = DroneRouteEvaluationStatusEnum.Unreachable;
            return best;
        }
        if (bounds.Routes.IsCreated && best.Status == DroneRouteEvaluationStatusEnum.Reachable &&
            best.Distance <= bounds.UpperDistance && bounds.BestBeforePickup > bounds.UpperDistance) return best;

        bool canPruneUnfundedPrefix = returnCharge == 0f && stations.Length <= MaxBoundedPrefixStations &&
            math.all(math.abs(origin) <= MaxBoundedPrefixMagnitude);
        NativeArray<float> prefixDistances = default;
        NativeArray<int> prefixPrevious = default;
        try
        {
            // 수집점에 직접 도달할 수 있어도 납품에 필요한 첫 충전을 앞당기는 경유가 가능하다.
            for (int i = 0; i < stations.Length; i++)
            {
                var station = stations[i];
                if (!station.CanDock) continue;
                float limit = best.Status == DroneRouteEvaluationStatusEnum.Reachable ? best.Distance : float.PositiveInfinity;
                float prefixDistance = math.distance(origin, station.Position);
                if (bounds.Excludes(prefixDistance, i)) continue;
                var firstStation = station;
                if (!(prefixDistance * rate <= charge))
                {
                    if (!prefixDistances.IsCreated)
                    {
                        if (canPruneUnfundedPrefix && CannotBeatPrefixLimit(origin, station.Position, limit))
                            continue;

                        int count = stations.Length + 2;
                        prefixDistances = new NativeArray<float>(count, Allocator.Temp);
                        prefixPrevious = new NativeArray<int>(count, Allocator.Temp);
                        using var visited = new NativeArray<byte>(count, Allocator.Temp);
                        // 첫 탐색 뒤 최선의 거리는 줄어들기만 하므로 이후에도 같은 결과에서 후보를 읽을 수 있다.
                        SearchRoutes(origin, default, false, charge, maximum, rate, stations, limit,
                            prefixDistances, prefixPrevious, visited);
                    }
                    int node = i + 2;
                    if (prefixPrevious[node] < 0) continue;
                    prefixDistance = prefixDistances[node];
                    if (bounds.Excludes(prefixDistance, i)) continue;
                    firstStation = stations[FindFirstHop(node, prefixPrevious) - 2];
                }
                if (prefixDistance >= limit) continue;
                var toSource = cache.PlanSegment(station.Position, source, maximum, maximum, rate, stations);
                if (toSource.Status != DroneRouteEvaluationStatusEnum.Reachable) continue;
                float throughSourceDistance = prefixDistance + toSource.Distance;
                if (throughSourceDistance >= limit) continue;
                var toDestination = cache.PlanSegment(source, destination, toSource.RemainingCharge, maximum, rate, stations, returnCharge);
                if (toDestination.Status != DroneRouteEvaluationStatusEnum.Reachable) continue;
                float distance = throughSourceDistance + toDestination.Distance;
                if (best.Status == DroneRouteEvaluationStatusEnum.Reachable && !(distance < best.Distance)) continue;

                if (firstStation.Entity == Entity.Null) firstStation = station;
                best = new DroneFlightPlan
                {
                    Status = DroneRouteEvaluationStatusEnum.Reachable,
                    Distance = distance,
                    RemainingCharge = toDestination.RemainingCharge,
                    ChargingStation = firstStation.Entity,
                    NextPosition = firstStation.Position
                };
            }
        }
        finally
        {
            if (prefixDistances.IsCreated) prefixDistances.Dispose();
            if (prefixPrevious.IsCreated) prefixPrevious.Dispose();
        }
        return best;
    }

    private const int MaxBoundedPrefixStations = 1024;
    private const float MaxBoundedPrefixMagnitude = 1 << 20;

    private static bool CannotBeatPrefixLimit(float2 origin, float2 station, float limit)
    {
        if (!(limit >= 1f && limit <= MaxBoundedPrefixMagnitude) ||
            !math.all(math.abs(station) <= MaxBoundedPrefixMagnitude))
        {
            return false;
        }

        // 최대 1024구간에서 1/1024 미만인 축 이동의 합은 1 미만이다.
        // 나머지 축 이동은 float 거리의 반올림과 누적 오차를 포함해도 prefix 거리의 두 배 이하다.
        double axisDistance = math.max(math.abs((double)station.x - origin.x), math.abs((double)station.y - origin.y));
        return axisDistance > 2d * limit + 1d;
    }

    public static int FindReturnStation(float2 origin, NativeList<DroneFlightStation> stations,
        Entity previousStation = default)
    {
        if (previousStation != Entity.Null)
        {
            for (int index = 0; index < stations.Length; index++)
            {
                if (stations[index].Entity == previousStation && stations[index].CanDock)
                {
                    return index;
                }
            }
        }
        return SelectReturnStation(origin, stations, false, false, Entity.Null, 0f, 0f, 0f, out _);
    }

    internal static int PlanChargingReturn(float2 origin, NativeList<DroneFlightStation> stations,
        double charge, float maximum, float energyPerDistance, out DroneFlightPlan plan) =>
        SelectReturnStation(origin, stations, true, false, Entity.Null, charge, maximum, energyPerDistance, out plan);

    public static int PlanReturn(float2 origin, NativeList<DroneFlightStation> stations,
        double flightCharge, float maximum, float energyPerDistance, out DroneFlightPlan plan,
        bool allowChargingOnlyFallback, Entity excludedDestination = default)
    {
        int destination = SelectReturnStation(origin, stations, true, true, excludedDestination,
            flightCharge, maximum, energyPerDistance, out plan);
        if (destination < 0 && allowChargingOnlyFallback)
        {
            destination = SelectReturnStation(origin, stations, true, false, excludedDestination,
                flightCharge, maximum, energyPerDistance, out plan);
        }
        return destination;
    }

    private static int SelectReturnStation(float2 origin, NativeList<DroneFlightStation> stations,
        bool evaluateEnergy, bool requireStorage, Entity excludedDestination, double charge, float maximum,
        float energyPerDistance, out DroneFlightPlan selectedPlan)
    {
        Entity network = Entity.Null;
        int2 cell = (int2)math.floor(origin);
        for (int i = 0; i < stations.Length; i++)
        {
            if (stations[i].Bounds.Contains(cell))
            {
                network = stations[i].Network;
                break;
            }
        }
        // 도달 가능한 같은 망 정거장이 있으면 거리와 관계없이 그 망에서 귀환점을 고른다.
        if (network != Entity.Null)
        {
            int sameNetworkStation = SelectReturnCandidate(origin, stations, network, selectSameNetwork: true, evaluateEnergy,
                requireStorage, excludedDestination, charge, maximum, energyPerDistance, out selectedPlan);
            if (sameNetworkStation >= 0)
            {
                return sameNetworkStation;
            }
        }
        return SelectReturnCandidate(origin, stations, network, selectSameNetwork: false, evaluateEnergy,
            requireStorage, excludedDestination, charge, maximum, energyPerDistance, out selectedPlan);
    }

    private static int SelectReturnCandidate(float2 origin, NativeList<DroneFlightStation> stations,
        Entity network, bool selectSameNetwork, bool evaluateEnergy, bool requireStorage, Entity excludedDestination,
        double charge, float maximum, float energyPerDistance, out DroneFlightPlan selectedPlan)
    {
        selectedPlan = default;
        int selected = -1;
        float distance = float.MaxValue;
        for (int i = 0; i < stations.Length; i++)
        {
            var station = stations[i];
            bool sameNetwork = network != Entity.Null && station.Network == network;
            if (!station.CanDock || (requireStorage && !station.CanStore) || station.Entity == excludedDestination ||
                sameNetwork != selectSameNetwork)
            {
                continue;
            }
            var candidatePlan = evaluateEnergy
                ? Plan(origin, station.Position, charge, maximum, energyPerDistance, stations)
                : new DroneFlightPlan { Status = DroneRouteEvaluationStatusEnum.Reachable,
                    Distance = math.distance(origin, station.Position), NextPosition = station.Position };
            if (candidatePlan.Status != DroneRouteEvaluationStatusEnum.Reachable)
            {
                continue;
            }
            float candidateDistance = candidatePlan.Distance;
            if (selected < 0 || candidateDistance < distance ||
                (candidateDistance == distance && Compare(station, stations[selected]) < 0))
            {
                selected = i;
                distance = candidateDistance;
                selectedPlan = candidatePlan;
            }
        }
        return selected;
    }

    public static bool TryFindDrop(float2 origin, NativeList<DroneFlightStation> stations,
        NativeList<DroneFlightSite> sites, out int2 drop)
    {
        drop = default;
        Entity network = Entity.Null;
        int2 current = (int2)math.floor(origin);
        for (int i = 0; i < stations.Length; i++)
        {
            if (stations[i].Bounds.Contains(current))
            {
                network = stations[i].Network;
                break;
            }
        }
        if (network == Entity.Null)
        {
            return false;
        }
        using var xs = new NativeList<long>(Allocator.Temp);
        using var ys = new NativeList<long>(Allocator.Temp);
        xs.Add((long)math.floor(origin.x));
        xs.Add((long)math.ceil(origin.x));
        ys.Add((long)math.floor(origin.y));
        ys.Add((long)math.ceil(origin.y));
        for (int i = 0; i < stations.Length; i++)
        {
            if (stations[i].Network == network)
            {
                xs.Add(stations[i].Bounds.MinX);
                xs.Add(stations[i].Bounds.MaxX);
                ys.Add(stations[i].Bounds.MinY);
                ys.Add(stations[i].Bounds.MaxY);
            }
        }
        for (int i = 0; i < sites.Length; i++)
        {
            xs.Add((long)sites[i].Anchor.x - 1);
            xs.Add((long)sites[i].Anchor.x + sites[i].Size.x);
            ys.Add((long)sites[i].Anchor.y - 1);
            ys.Add((long)sites[i].Anchor.y + sites[i].Size.y);
        }
        bool found = false;
        float bestDistance = float.MaxValue;
        for (int x = 0; x < xs.Length; x++)
        {
            for (int y = 0; y < ys.Length; y++)
            {
                if (xs[x] < int.MinValue || xs[x] > int.MaxValue || ys[y] < int.MinValue || ys[y] > int.MaxValue)
                {
                    continue;
                }
                int2 cell = new int2((int)xs[x], (int)ys[y]);
                if (!ContainsNetwork(stations, network, cell) || IsInsideSite(sites, cell))
                {
                    continue;
                }
                float distance = math.distancesq(origin, (float2)cell);
                if (!found || distance < bestDistance || (distance == bestDistance &&
                    (cell.x < drop.x || (cell.x == drop.x && cell.y < drop.y))))
                {
                    found = true;
                    bestDistance = distance;
                    drop = cell;
                }
            }
        }
        return found;
    }

    public static bool IsInsideSite(NativeList<DroneFlightSite> sites, int2 cell)
    {
        for (int i = 0; i < sites.Length; i++)
        {
            var site = sites[i];
            if (BuildingFootprintUtility.Contains(site.Anchor, site.Size, cell))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ContainsNetwork(NativeList<DroneFlightStation> stations, Entity network, int2 cell)
    {
        for (int i = 0; i < stations.Length; i++)
        {
            if (stations[i].Network == network && stations[i].Bounds.Contains(cell))
            {
                return true;
            }
        }
        return false;
    }

    public static int Compare(in DroneFlightStation left, in DroneFlightStation right)
    {
        return PlacementStamp.Compare(left.HasStamp, left.Stamp, left.Anchor, right.HasStamp, right.Stamp, right.Anchor);
    }

    private static bool EarlierNode(int left, int right, NativeList<DroneFlightStation> stations)
    {
        if (left < 2 || right < 2)
        {
            return left < right;
        }
        return Compare(stations[left - 2], stations[right - 2]) < 0;
    }

    private static float2 Position(int node, float2 origin, float2 goal, NativeList<DroneFlightStation> stations)
    {
        switch (node)
        {
            case 0:
                return origin;
            case 1:
                return goal;
            default:
                return stations[node - 2].Position;
        }
    }
}
