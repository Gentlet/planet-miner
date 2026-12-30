using System;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using Unity.Entities;
using Unity.Mathematics;
using PlanetMiner.Tests;

// 경로가 막힌 상태를 그대로 유지하고 격리된 Decision 갱신 시간만 측정한다.
public static class BlockedRelocation
{
    public static string Main()
    {
        var report = new StringBuilder();
        foreach (int stations in new[] { 8, 64 })
        foreach (int count in new[] { 1, 8, 32 })
        {
            var fixture = new DroneStationDemolitionTests();
            fixture.SetUp();
            try
            {
                const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
                var type = fixture.GetType();
                object Call(string name, params object[] args) => type.GetMethod(name, flags).Invoke(fixture, args);
                var world = (World)type.GetField("_world", flags).GetValue(fixture);
                var driver = (TestSimulationDriver)type.GetField("Simulation", flags).GetValue(fixture);
                var manager = world.EntityManager;
                Call("SetDroneMaximumStack", count);
                var source = (Entity)Call("Station", int2.zero, 1, 1);
                var target = (Entity)Call("Station", new int2(10, 0), 1, 1);
                for (int i = 0; i < count; i++) Call("AddStationDrone", source);
                var task = (Entity)Call("Demolish", source);
                Call("Tick", 0f);
                if (manager.GetBuffer<DroneStationReservedSlotElement>(target).Length != count)
                    throw new Exception("Missing claims");
                manager.SetComponentData(target, new GridPosition { Value = new int2(5000, 0) });
                for (int i = 2; i < stations; i++) Call("Station", new int2(-i, 0), 1, 1);
                var system = world.GetExistingSystem<DroneStationRelocationDecisionSystem>();
                using var query = manager.CreateEntityQuery(typeof(DroneStationRelocationCandidateElement));
                var holder = query.GetSingletonEntity();
                var times = new double[31];
                for (int i = -5; i < times.Length; i++)
                {
                    long start = Stopwatch.GetTimestamp();
                    driver.UpdateAndComplete(system);
                    long elapsed = Stopwatch.GetTimestamp() - start;
                    if (i >= 0) times[i] = 1000d * elapsed / Stopwatch.Frequency;
                    var rows = manager.GetBuffer<DroneStationRelocationCandidateElement>(holder, true);
                    if (rows.Length != count || manager.GetBuffer<DroneStationRelocationIntentElement>(holder, true).Length != 0)
                        throw new Exception("Unexpected replan or launch count");
                    for (int j = 0; j < count; j++)
                        if (!rows[j].Replan || rows[j].Task != task || rows[j].MemberIndex != j)
                            throw new Exception("Changed order");
                }
                Array.Sort(times);
                report.AppendLine($"{stations} stations, {count} drones, median={times[15]:F4}, max={times[30]:F4} ms");
            }
            finally { fixture.TearDown(); }
        }
        return report.ToString();
    }
}
