using Unity.Collections;
using Unity.Mathematics;

internal static partial class DroneFlightPlanningUtility
{
    private struct ReverseBounds
    {
        public DroneReverseRoutes Routes;
        public int Row;
        public double UpperDistance, BestBeforePickup;

        public bool Excludes(float prefix, int station) =>
            Routes.IsCreated && (double)prefix + Routes.Cost(Row, station).BeforePickup > UpperDistance;
    }

    private struct ForwardLabel
    {
        public float Distance;
        public int FirstStation;
        public bool Visited;
    }

    // 수집 전/후 각각 정거장 수 이하의 간선을 더한다. 역방향 double 합과 정방향 float 합이
    // 반올림으로 갈릴 수 있는 후보는 남겨 원래의 동거리 순서와 거리 비트를 보존한다.
    private static double UpperDistance(double shortest, int stationCount) =>
        shortest + math.max(1.0, shortest) * (8.0 * stationCount + 32.0) * 1.1920928955078125e-7;

    private static double ShortestAfterPickup(double charge, float direct, float rate, float returnCharge,
        int count, DroneReverseRoutes routes, int row)
    {
        double best = CoversCharge(charge, direct * rate, returnCharge) ? direct : double.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            var cost = routes.Cost(row, i);
            if (cost.ToPickup * rate <= charge) best = math.min(best, (double)cost.ToPickup + cost.AfterPickup);
        }
        return best;
    }

    private static bool TryGetReverseBounds(float2 origin, float2 pickup, float2 site, double charge, float maximum,
        float rate, NativeList<DroneFlightStation> stations, float returnCharge, DroneReverseRoutes routes, out ReverseBounds bounds)
    {
        bounds = default;
        if (!(maximum > 0f && rate > 0f && returnCharge > 0f && charge >= 0f) || !CoversCharge(maximum, returnCharge, returnCharge))
            return false;
        if (!routes.TryGetRow(pickup, site, maximum, rate, returnCharge, stations, out int row)) return false;
        double beforePickup = double.PositiveInfinity;
        for (int i = 0; i < stations.Length; i++)
        {
            if (!stations[i].CanDock) continue;
            float distance = math.distance(origin, stations[i].Position);
            if (distance * rate <= charge)
                beforePickup = math.min(beforePickup, (double)distance + routes.Cost(row, i).BeforePickup);
        }
        float toPickup = math.distance(origin, pickup);
        double atPickup = charge - toPickup * rate;
        double directPickup = atPickup >= 0d
            ? toPickup + ShortestAfterPickup(atPickup, math.distance(pickup, site), rate, returnCharge,
                stations.Length, routes, row)
            : double.PositiveInfinity;
        double shortest = math.min(beforePickup, directPickup);
        if (!math.isfinite(shortest)) return false;
        bounds = new ReverseBounds { Routes = routes, Row = row, UpperDistance = UpperDistance(shortest, stations.Length),
            BestBeforePickup = beforePickup };
        return true;
    }

    // 역방향 최단경로가 통과할 수 있는 정거장만 남긴 뒤, 원래 방문 순서로 첫 충전소와 마지막 잔량을 확정한다.
    private static DroneFlightPlan PlanFromPickup(float2 pickup, float2 site, double charge, float maximum, float rate,
        NativeList<DroneFlightStation> stations, float returnCharge, in ReverseBounds bounds)
    {
        var routes = bounds.Routes;
        int row = bounds.Row;
        float direct = math.distance(pickup, site);
        float directCost = direct * rate;
        if (CoversCharge(charge, directCost, returnCharge))
            return Reachable(direct, charge - directCost, site, default, returnCharge);
        double shortest = ShortestAfterPickup(charge, direct, rate, returnCharge, stations.Length, routes, row);
        if (!math.isfinite(shortest)) return PlanLeg(pickup, site, charge, maximum, rate, stations, returnCharge);
        double limit = UpperDistance(shortest, stations.Length);
        using var candidates = new NativeList<int>(stations.Length, Allocator.Temp);
        using var labelOwner = new NativeArray<ForwardLabel>(stations.Length, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
        var labels = labelOwner;
        for (int i = 0; i < stations.Length; i++)
        {
            var cost = routes.Cost(row, i);
            if ((double)cost.ToPickup + cost.AfterPickup > limit) continue;
            candidates.Add(i);
            labels[i] = new ForwardLabel { Distance = cost.ToPickup * rate <= charge ? cost.ToPickup : float.MaxValue,
                FirstStation = i };
        }
        float best = float.MaxValue;
        int first = -1, last = -1;
        for (int step = 0; step < candidates.Length; step++)
        {
            int current = -1;
            foreach (int index in candidates)
            {
                var label = labels[index];
                if (label.Visited || label.Distance >= best) continue;
                if (current < 0 || label.Distance < labels[current].Distance ||
                    (label.Distance == labels[current].Distance && Compare(stations[index], stations[current]) < 0))
                    current = index;
            }
            if (current < 0) break;
            var currentLabel = labels[current];
            currentLabel.Visited = true;
            labels[current] = currentLabel;
            float toSite = routes.Cost(row, current).ToSite;
            float total = currentLabel.Distance + toSite;
            if (CoversCharge(maximum, toSite * rate, returnCharge) && total < best)
            {
                best = total;
                first = currentLabel.FirstStation;
                last = current;
            }
            foreach (int index in candidates)
            {
                var next = labels[index];
                if (next.Visited) continue;
                float edge = routes.Edge(current, index);
                if (edge * rate > maximum) continue;
                float distance = currentLabel.Distance + edge;
                if (distance >= next.Distance || (double)distance + routes.Cost(row, index).AfterPickup > limit) continue;
                next.Distance = distance;
                next.FirstStation = currentLabel.FirstStation;
                labels[index] = next;
            }
        }
        if (last < 0 || best > limit) return PlanLeg(pickup, site, charge, maximum, rate, stations, returnCharge);
        return Reachable(best, (double)maximum - routes.Cost(row, last).ToSite * rate, stations[first].Position, stations[first].Entity);
    }
}
