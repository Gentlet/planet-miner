using System;
using System.Threading;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using Unity.Profiling;

/// <summary>한 Job의 정거장 스냅샷에서만 충전 후 구간과 역방향 거리를 공유한다.</summary>
internal struct DroneFlightSearchCache : IDisposable
{
    internal static readonly ProfilerMarker AllocationMarker = new ProfilerMarker("DroneFlightSearchCache.Allocate");

    private struct SegmentKey
    {
        public uint4 Endpoints;
        public uint3 Battery;

        public bool Equals(in SegmentKey other) =>
            math.all(Endpoints == other.Endpoints) && math.all(Battery == other.Battery);

        // XXH32의 두 블록으로 격자 좌표의 상위 비트도 슬롯 선택에 반영한다.
        public uint Hash()
        {
            const uint prime1 = 2654435761u, prime2 = 2246822519u, prime3 = 3266489917u;
            var lanes = new uint4(unchecked(prime1 + prime2), prime2, 0u, unchecked(0u - prime1));
            lanes += Endpoints * prime2;
            lanes = ((lanes << 13) | (lanes >> 19)) * prime1;
            lanes += new uint4(Battery, 0u) * prime2;
            lanes = ((lanes << 13) | (lanes >> 19)) * prime1;
            uint hash = RotateLeft(lanes.x, 1) + RotateLeft(lanes.y, 7) +
                RotateLeft(lanes.z, 12) + RotateLeft(lanes.w, 18) + 32u;
            hash = (hash ^ (hash >> 15)) * prime2;
            hash = (hash ^ (hash >> 13)) * prime3;
            return hash ^ (hash >> 16);
        }

        private static uint RotateLeft(uint value, int bits) => (value << bits) | (value >> (32 - bits));
    }

    internal readonly struct SegmentResult
    {
        public readonly DroneRouteEvaluationStatusEnum Status;
        public readonly float Distance;
        public readonly double RemainingCharge;

        public SegmentResult(in DroneFlightPlan plan)
        {
            Status = plan.Status;
            Distance = plan.Distance;
            RemainingCharge = plan.RemainingCharge;
        }
    }

    private struct SegmentSlot
    {
        // 0은 빈 슬롯, 양수는 작성 중, 음수는 키와 결과를 모두 게시한 상태다.
        public int State;
        public SegmentKey Key;
        public SegmentResult Result;
    }

    // 스케줄 전에 크기를 고정한다. 각 슬롯의 작성권은 State로 얻으며 배치가 끝난 후에만 해제한다.
    private UnsafeList<SegmentSlot> _segments;
    internal DroneReverseRoutes Reverse;
    private readonly float _maximum, _rate;

    public DroneFlightSearchCache(int stationCount, int siteCount, float maximum, float rate, Allocator allocator)
    {
        this = default;
        if (stationCount <= 0 || siteCount <= 0) return;
        _maximum = maximum;
        _rate = rate;
        using var sample = AllocationMarker.Auto();
        long expected = 2L * stationCount * (1 + math.min(siteCount, 64));
        int capacity = math.ceilpow2((int)Math.Min(65536L, Math.Max(64L, expected)));
        _segments = Allocate<SegmentSlot>(capacity, allocator, NativeArrayOptions.ClearMemory);
        Reverse = new DroneReverseRoutes(stationCount, siteCount, allocator);
    }

    internal static UnsafeList<T> Allocate<T>(int count, Allocator allocator, NativeArrayOptions options) where T : unmanaged
    {
        var values = new UnsafeList<T>(count, allocator);
        values.Resize(count, options);
        return values;
    }

    internal SegmentResult PlanSegment(float2 origin, float2 goal, double charge, float maximum,
        float rate, NativeList<DroneFlightStation> stations, float returnCharge = 0f)
    {
        if (_segments.IsCreated && maximum == _maximum && rate == _rate)
        {
            // 최대 용량과 소모율은 배치가 공유한다. 서로 다른 창고 도착 잔량은 모든 비트로 구분한다.
            ulong chargeBits = (ulong)BitConverter.DoubleToInt64Bits(charge);
            var key = new SegmentKey {
                Endpoints = new uint4(math.asuint(origin), math.asuint(goal)),
                Battery = new uint3((uint)chargeBits, (uint)(chargeBits >> 32), math.asuint(returnCharge))
            };
            uint hash = key.Hash();
            int tag = (int)(hash & 0x3fffffffu) + 1;
            int mask = _segments.Length - 1;
            int probes = math.min(24, _segments.Length);
            for (int probe = 0; probe < probes; probe++)
            {
                ref SegmentSlot slot = ref _segments.ElementAt((int)((hash + (uint)probe) & (uint)mask));
                int state = Volatile.Read(ref slot.State);
                if (state == 0)
                {
                    state = Interlocked.CompareExchange(ref slot.State, tag, 0);
                    if (state == 0)
                    {
                        var plan = new SegmentResult(DroneFlightPlanningUtility.PlanLeg(origin, goal, charge, maximum, rate, stations, returnCharge));
                        slot.Key = key;
                        slot.Result = plan;
                        Volatile.Write(ref slot.State, -tag);
                        return plan;
                    }
                }
                if (state == -tag && slot.Key.Equals(key)) return slot.Result;
                if (state == tag) break;
            }
        }
        // 동일 구간을 계산 중인 워커를 기다리거나 아직 게시되지 않은 값을 읽지 않는다.
        return new SegmentResult(DroneFlightPlanningUtility.PlanLeg(origin, goal, charge, maximum, rate, stations, returnCharge));
    }

    public void Dispose()
    {
        if (!_segments.IsCreated) return;
        Reverse.Dispose();
        _segments.Dispose();
    }
}
