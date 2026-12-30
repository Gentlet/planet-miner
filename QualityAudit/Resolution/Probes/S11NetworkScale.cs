using System;
using System.Collections.Generic;
using System.Diagnostics;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

public sealed class S11NetworkScale
{
    [TestCase(false)]
    [TestCase(true)]
    public void AlternatingNetworkOrderPreservesMembership(bool empty)
    {
        const int networks = 64, width = 32, size = networks * width;
        using var world = new World("Station network index");
        var manager = world.EntityManager;
        using var sites = new NativeArray<Entity>(size, Allocator.Temp);
        using var reps = new NativeArray<Entity>(networks, Allocator.Temp);
        using var bounds = new NativeParallelMultiHashMap<Entity, DroneStationActivityBounds>(networks, Allocator.Temp);
        using var stations = new NativeArray<DroneStationNetworkDecision>(networks, Allocator.Temp);
        manager.CreateEntity(manager.CreateArchetype(typeof(GridPosition)), sites);
        manager.CreateEntity(manager.CreateArchetype(typeof(DroneStation)), reps);
        var index = new Dictionary<Entity, int>();
        for (int i = 0; i < size; ++i)
        {
            manager.SetComponentData(sites[i], new GridPosition(new int2(i, empty ? 2 : 0)));
            index.Add(sites[i], i);
        }
        var rows = stations;
        for (int n = 0; n < networks; ++n)
        {
            // 인접한 두 망 사이에 한 칸이 겹치며 마지막 망은 끝에서 잘린다.
            rows[n] = new DroneStationNetworkDecision
            {
                RepresentativeStation = reps[n],
                ActivityBounds = new DroneStationActivityBounds { MinX = n * width, MaxX = (n + 1) * width, MinY = 0, MaxY = 0 }
            };
        }
        DroneTaskNetworkUtility.CollectNetworkBoundsIfNeeded(stations, bounds);
        var demolition = new DroneLogisticsTask
        {
            Kind = DroneLogisticsTaskKindEnum.BuildingDemolition,
            RecoveryReason = DroneRecoveryReasonEnum.StationDemolition,
            Target = reps[0]
        };
        var ordinary = new DroneLogisticsTask { Kind = DroneLogisticsTaskKindEnum.StorageExport, Target = reps[0] };
        using var storage = new StorageCandidatesByNetwork(manager, sites);
        int[] lastSeen = new int[size];
        var timer = Stopwatch.StartNew();
        var union = storage.GetNetworkUnion(stations, bounds.AsReadOnly());
        timer.Stop();
        double build = timer.Elapsed.TotalMilliseconds;
        Assert.AreEqual(empty ? 0 : size, union.Length);
        var samples = new double[networks * 4];
        var same = new double[samples.Length];
        for (int iteration = 1; iteration <= samples.Length; ++iteration)
        {
            int n = iteration * 31 % networks;
            timer.Restart();
            var all = storage.GetTaskStorages(reps[n], demolition, stations, bounds.AsReadOnly(), out int local);
            timer.Stop();
            samples[iteration - 1] = timer.Elapsed.TotalMilliseconds;
            Assert.AreEqual(empty ? 0 : size, all.Length);
            Assert.AreEqual(empty ? 0 : n == networks - 1 ? width : width + 1, local);
            for (int i = 0; i < all.Length; ++i)
            {
                int x = index[all[i]];
                if (lastSeen[x] == iteration || (i < local) != (x >= n * width && x <= (n + 1) * width))
                    Assert.Fail($"Union mismatch network={n}, index={i}, x={x}");
                lastSeen[x] = iteration;
            }
            timer.Restart();
            var repeat = storage.GetTaskStorages(reps[n], demolition, stations, bounds.AsReadOnly(), out int again);
            timer.Stop();
            same[iteration - 1] = timer.Elapsed.TotalMilliseconds;
            Assert.AreEqual(local, again);
            Assert.AreEqual(empty ? 0 : size, repeat.Length);
            var general = storage.GetTaskStorages(reps[n], ordinary, stations, bounds.AsReadOnly(), out int only);
            Assert.AreEqual(local, only);
            Assert.AreEqual(local, general.Length);
        }
        string Stats(double[] values)
        {
            Array.Sort(values);
            double Percentile(double p) => values[(int)Math.Ceiling(values.Length * p) - 1];
            return $"{Percentile(.5):F5}/{Percentile(.95):F5}/{Percentile(.99):F5}/{values[values.Length-1]:F5}";
        }
        TestContext.WriteLine($"networks={networks}, positions={size}, empty={empty}, calls={samples.Length} per order, build={build:F5} ms, query p50/p95/p99/max ms alternating={Stats(samples)}, same={Stats(same)}");
    }
}
