using System;
using System.Threading;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

/// <summary>도킹 가능한 정거장의 연결과, 창고를 방문하기 전/후의 건설지까지 남은 최단거리다.</summary>
internal struct DroneReverseRoutes : IDisposable
{
    internal struct StationCost
    {
        public double BeforePickup, AfterPickup;
        public float ToPickup, ToSite;
    }

    private struct RowKey
    {
        public uint4 Endpoints;
        public uint3 Battery;

        public bool Equals(in RowKey other) =>
            math.all(Endpoints == other.Endpoints) && math.all(Battery == other.Battery);
    }

    private struct Header
    {
        public int State;
        public RowKey Key;
    }

    // 헤더 0은 정거장 거리표, 나머지는 창고/현장별 행을 소유한다. 게시된 행은 배치가 끝날 때까지 불변이다.
    private UnsafeList<Header> _headers;
    private UnsafeList<float> _edges;
    private UnsafeList<StationCost> _costs;
    private int _stationCapacity;

    public DroneReverseRoutes(int stationCount, int siteCount, Allocator allocator)
    {
        // 큰 네트워크에서도 제곱 크기의 임시 메모리는 제한하고, 초과분에는 구간 재사용 탐색을 사용한다.
        this = default;
        if (stationCount <= 0 || stationCount > 512 || siteCount <= 0) return;
        _stationCapacity = stationCount;
        int rows = math.clamp(math.ceilpow2(2 * math.min(siteCount, 32)), 4, 64);
        _headers = DroneFlightSearchCache.Allocate<Header>(rows + 1, allocator, NativeArrayOptions.ClearMemory);
        _edges = DroneFlightSearchCache.Allocate<float>(_stationCapacity * _stationCapacity, allocator, NativeArrayOptions.UninitializedMemory);
        _costs = DroneFlightSearchCache.Allocate<StationCost>(rows * _stationCapacity, allocator, NativeArrayOptions.UninitializedMemory);
    }

    public bool IsCreated => _stationCapacity > 0;
    public StationCost Cost(int row, int station) => _costs[row + station];
    public float Edge(int from, int to) => _edges[from * _stationCapacity + to];

    public bool TryGetRow(float2 pickup, float2 site, float maximum, float rate, float returnCharge,
        NativeList<DroneFlightStation> stations, out int row)
    {
        row = -1;
        if (stations.Length == 0 || stations.Length > _stationCapacity || !TryPrepareEdges(stations)) return false;
        var key = new RowKey {
            Endpoints = new uint4(math.asuint(pickup), math.asuint(site)),
            Battery = math.asuint(new float3(maximum, rate, returnCharge))
        };
        uint hash = math.hash(new uint2(math.hash(key.Endpoints), math.hash(key.Battery)));
        hash ^= hash >> 16;
        hash *= 0x85ebca6bu;
        hash ^= hash >> 13;
        int tag = (int)(hash & 0x3fffffffu) + 1;
        int rowCount = _headers.Length - 1;
        for (int probe = 0; probe < rowCount; probe++)
        {
            int index = (int)((hash + (uint)probe) & (uint)(rowCount - 1));
            ref Header header = ref _headers.ElementAt(index + 1);
            int state = Volatile.Read(ref header.State);
            if (state == 0)
            {
                state = Interlocked.CompareExchange(ref header.State, tag, 0);
                if (state == 0)
                {
                    row = index * _stationCapacity;
                    BuildRow(row, pickup, site, maximum, rate, returnCharge, stations);
                    header.Key = key;
                    Volatile.Write(ref header.State, -tag);
                    return true;
                }
            }
            if (state == -tag && header.Key.Equals(key))
            {
                row = index * _stationCapacity;
                return true;
            }
            if (state == tag) return false;
        }
        return false;
    }

    private bool TryPrepareEdges(NativeList<DroneFlightStation> stations)
    {
        ref int state = ref _headers.ElementAt(0).State;
        int observed = Volatile.Read(ref state);
        if (observed == 2) return true;
        if (observed != 0 || Interlocked.CompareExchange(ref state, 1, 0) != 0) return false;
        for (int i = 0; i < stations.Length; i++)
        {
            for (int j = 0; j <= i; j++)
            {
                float distance = math.distance(stations[i].Position, stations[j].Position);
                _edges[i * _stationCapacity + j] = distance;
                _edges[j * _stationCapacity + i] = distance;
            }
        }
        Volatile.Write(ref state, 2);
        return true;
    }

    private void BuildRow(int row, float2 pickup, float2 site, float maximum, float rate,
        float returnCharge, NativeList<DroneFlightStation> stations)
    {
        float pickupToSite = math.distance(pickup, site);
        float deliveryCost = pickupToSite * rate;
        for (int i = 0; i < stations.Length; i++)
        {
            var station = stations[i];
            float toPickup = math.distance(station.Position, pickup);
            float toSite = math.distance(station.Position, site);
            double costViaPickup = (double)(toPickup * rate) + deliveryCost;
            _costs[row + i] = new StationCost {
                ToPickup = toPickup,
                ToSite = toSite,
                AfterPickup = station.CanDock && DroneFlightPlanningUtility.CoversCharge(maximum, toSite * rate, returnCharge)
                    ? toSite : double.PositiveInfinity,
                BeforePickup = station.CanDock && DroneFlightPlanningUtility.CoversCharge(maximum, costViaPickup, returnCharge)
                    ? (double)toPickup + pickupToSite : double.PositiveInfinity
            };
        }

        using var visitedOwner = new NativeArray<byte>(stations.Length, Allocator.Temp);
        var visited = visitedOwner;
        RelaxStationEdges(row, maximum, rate, stations, visited, beforePickup: false);
        // 창고에서 재충전하지 않으므로 창고 도착 잔량으로 다음 정거장까지 갈 수 있어야 한다.
        for (int i = 0; i < stations.Length; i++)
        {
            var current = Cost(row, i);
            double available = (double)maximum - current.ToPickup * rate;
            if (!stations[i].CanDock || available < 0f) continue;
            for (int j = 0; j < stations.Length; j++)
            {
                var next = Cost(row, j);
                if (!stations[j].CanDock || next.ToPickup * rate > available) continue;
                current.BeforePickup = math.min(current.BeforePickup,
                    (double)current.ToPickup + next.ToPickup + next.AfterPickup);
            }
            _costs[row + i] = current;
        }
        for (int i = 0; i < visited.Length; i++) visited[i] = 0;
        RelaxStationEdges(row, maximum, rate, stations, visited, beforePickup: true);
    }

    private void RelaxStationEdges(int row, float maximum, float rate, NativeList<DroneFlightStation> stations,
        NativeArray<byte> visited, bool beforePickup)
    {
        for (int step = 0; step < stations.Length; step++)
        {
            int nearest = -1;
            double shortest = double.PositiveInfinity;
            for (int i = 0; i < stations.Length; i++)
            {
                if (visited[i] != 0) continue;
                var cost = Cost(row, i);
                double distance = beforePickup ? cost.BeforePickup : cost.AfterPickup;
                if (distance < shortest)
                {
                    nearest = i;
                    shortest = distance;
                }
            }
            if (nearest < 0) return;
            visited[nearest] = 1;
            for (int i = 0; i < stations.Length; i++)
            {
                if (visited[i] != 0 || !stations[i].CanDock) continue;
                float edge = Edge(nearest, i);
                if (edge * rate > maximum) continue;
                var cost = Cost(row, i);
                double distance = shortest + edge;
                double previous = beforePickup ? cost.BeforePickup : cost.AfterPickup;
                if (distance >= previous) continue;
                if (beforePickup) cost.BeforePickup = distance;
                else cost.AfterPickup = distance;
                _costs[row + i] = cost;
            }
        }
    }

    public void Dispose()
    {
        if (!IsCreated) return;
        _costs.Dispose();
        _edges.Dispose();
        _headers.Dispose();
    }
}
