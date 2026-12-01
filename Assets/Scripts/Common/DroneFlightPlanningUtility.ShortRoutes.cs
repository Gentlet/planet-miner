using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

internal static partial class DroneFlightPlanningUtility
{
    private struct SingleStop
    {
        public int Station;
        public bool BeforePickup, CanReach;
        public float Distance, RunnerUp;
        public double Remaining;

        public static SingleStop Empty => new SingleStop {
            Station = -1, Distance = float.PositiveInfinity, RunnerUp = float.PositiveInfinity
        };

        public void Consider(int station, bool beforePickup, float distance, double remaining, bool canReach)
        {
            if (distance < Distance)
            {
                RunnerUp = Distance;
                Distance = distance;
                Remaining = remaining;
                Station = station;
                BeforePickup = beforePickup;
                CanReach = canReach;
            }
            else
            {
                RunnerUp = math.min(RunnerUp, distance);
            }
        }

        public bool IsUniqueAndReachable =>
            Station >= 0 && CanReach && RunnerUp - Distance > TieMargin(Distance);
    }

    private static float TieMargin(float distance) => math.max(1f, distance) * 0.000003f;

    private static DroneFlightPlan Reachable(float distance, double remaining, float2 next, Entity station, double requiredCharge = 0d) =>
        new DroneFlightPlan { Status = DroneRouteEvaluationStatusEnum.Reachable, Distance = distance,
            RemainingCharge = remaining, RequiredChargeAtTarget = requiredCharge, NextPosition = next, ChargingStation = station };

    // 같은 직선 위의 경유지는 거리가 같아도 첫 행동을 바꿀 수 있다.
    private static bool IsIntermediateStop(float2 from, float2 to, float2 station, float direct, float margin) =>
        direct > 0f && !math.all(from == station) && !math.all(to == station) &&
        math.distance(from, station) + math.distance(station, to) <= direct + margin;

    private static bool TrySingleStop(float2 origin, float2 site, double charge, float maximum, float rate,
        NativeList<DroneFlightStation> stations, float returnCharge, out DroneFlightPlan plan)
    {
        plan = default;
        var best = SingleStop.Empty;
        for (int i = 0; i < stations.Length; i++)
        {
            var station = stations[i];
            if (!station.CanDock) continue;
            float last = math.distance(station.Position, site);
            float lastCost = last * rate;
            if (!CoversCharge(maximum, lastCost, returnCharge)) continue;
            float first = math.distance(origin, station.Position);
            best.Consider(i, false, first + last, (double)maximum - lastCost, first * rate <= charge);
        }
        if (!best.IsUniqueAndReachable) return false;
        var charger = stations[best.Station];
        float toCharger = math.distance(origin, charger.Position);
        float margin = TieMargin(best.Distance);
        for (int i = 0; i < stations.Length; i++)
        {
            if (i != best.Station && stations[i].CanDock &&
                IsIntermediateStop(origin, charger.Position, stations[i].Position, toCharger, margin)) return false;
        }
        plan = Reachable(best.Distance, best.Remaining, charger.Position, charger.Entity);
        return true;
    }

    private static bool TryShortRouteViaSource(float2 origin, float2 pickup, float2 site, double charge,
        float maximum, float rate, NativeList<DroneFlightStation> stations, float returnCharge, out DroneFlightPlan plan)
    {
        plan = default;
        float toPickup = math.distance(origin, pickup);
        float toSite = math.distance(pickup, site);
        float pickupCost = toPickup * rate;
        float deliveryCost = toSite * rate;
        double directCost = (double)pickupCost + deliveryCost;
        if (CoversCharge(charge, directCost, returnCharge))
        {
            float margin = TieMargin(toPickup + toSite);
            for (int i = 0; i < stations.Length; i++)
            {
                var station = stations[i];
                if (station.CanDock && (IsIntermediateStop(origin, pickup, station.Position, toPickup, margin) ||
                    IsIntermediateStop(pickup, site, station.Position, toSite, margin))) return false;
            }
            plan = Reachable(toPickup + toSite, charge - directCost, pickup, Entity.Null, (double)deliveryCost + returnCharge);
            return true;
        }

        var best = SingleStop.Empty;
        for (int i = 0; i < stations.Length; i++)
        {
            var station = stations[i];
            if (!station.CanDock) continue;
            float pickupToStation = math.distance(pickup, station.Position);
            float stationToSite = math.distance(station.Position, site);
            float pickupToStationCost = pickupToStation * rate;
            double costViaPickup = (double)pickupToStationCost + deliveryCost;
            if (CoversCharge(maximum, costViaPickup, returnCharge))
            {
                float originToStation = math.distance(origin, station.Position);
                best.Consider(i, true, (originToStation + pickupToStation) + toSite, maximum - costViaPickup,
                    originToStation * rate <= charge);
            }
            float stationToSiteCost = stationToSite * rate;
            if (CoversCharge(maximum, stationToSiteCost, returnCharge))
            {
                best.Consider(i, false, toPickup + (pickupToStation + stationToSite), (double)maximum - stationToSiteCost,
                    CoversCharge(charge, (double)pickupCost + pickupToStationCost, 0f));
            }
        }
        if (!best.IsUniqueAndReachable) return false;
        var last = stations[best.Station];
        float2 start = best.BeforePickup ? origin : pickup;
        float length = math.distance(start, last.Position);
        float tieMargin = TieMargin(best.Distance);
        for (int i = 0; i < stations.Length; i++)
        {
            var station = stations[i];
            if (!station.CanDock || i == best.Station) continue;
            if (IsIntermediateStop(start, last.Position, station.Position, length, tieMargin) ||
                (!best.BeforePickup && IsIntermediateStop(origin, pickup, station.Position, toPickup, tieMargin))) return false;
        }
        Entity charger = best.BeforePickup || math.all(pickup == last.Position) ? last.Entity : Entity.Null;
        plan = Reachable(best.Distance, best.Remaining, best.BeforePickup ? last.Position : pickup, charger,
            best.BeforePickup ? 0f : length * rate);
        return true;
    }
}
