using System;
using System.Collections.Generic;
using System.Diagnostics;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Burst;
using Unity.Entities;
using Unity.Mathematics;

public sealed class ModScaleTests : EcsWorldTestFixture
{
    // 컴파일과 최초 할당을 제외하고 완료까지 측정한다. 시간은 환경별 관측값으로만 남긴다.
    internal static void Measure(string workload, Action run)
    {
        for (int i = 0; i < 5; i++) run();
        var milliseconds = new double[51];
        var timer = new Stopwatch();
        for (int i = 0; i < milliseconds.Length; i++)
        {
            timer.Restart();
            run();
            timer.Stop();
            milliseconds[i] = timer.Elapsed.TotalMilliseconds;
        }
        Array.Sort(milliseconds);
        UnityEngine.Debug.Log($"ModScale / {workload} / Burst enabled={BurstCompiler.IsEnabled} / 51 runs ms " +
            $"median={milliseconds[25]:F4} p95={milliseconds[48]:F4} max={milliseconds[50]:F4}");
    }

    [Test]
    public void GoalCountsOnlyIncludeCurrentEligibleBuildings()
    {
        var conditions = new List<PackGoals.Building>
        {
            new(3, "powered", 1, true),
            new(1, "plain", 1, false),
            new(2, "powered", 1, true)
        };
        var row = new JObject { ["displayName"] = "goal", ["description"] = "mixed buildings" };
        var goal = new PackGoals.Goal(1, 0, "goal", row, new List<int>(), conditions, new List<PackGoals.Delivery>());

        // 전력 조건 3번은 한 채, 2번은 두 채만 유효하고 4번은 조건 밖이다.
        var first = AddBuilding(3);
        AddBuilding(2);
        AddBuilding(2);
        AddBuilding(4);

        // 각 행은 서로 다른 건물에서 집계 자격 하나만 없앤다.
        _entityManager.AddComponent<PendingBuildingDemolition>(AddBuilding(3));
        _entityManager.SetEnabled(AddBuilding(3), false);
        _entityManager.SetComponentEnabled<PowerDemand>(AddBuilding(3), false);
        _entityManager.SetComponentEnabled<PowerConsumer>(AddBuilding(3), false);
        _entityManager.RemoveComponent<PowerConsumer>(AddBuilding(3));
        _entityManager.RemoveComponent<PowerDemand>(AddBuilding(3));
        _entityManager.RemoveComponent<PowerSupplyResult>(AddBuilding(3));
        // 구조체를 교체하면 지정하지 않은 작업 요청 또는 배정 필드는 0이다.
        _entityManager.SetComponentData(AddBuilding(3), new PowerDemand { RequestedEnergy = 1 });
        _entityManager.SetComponentData(AddBuilding(3), new PowerDemand { RequestedWorkPower = 1 });
        _entityManager.SetComponentData(AddBuilding(3), new PowerSupplyResult { SupplyRatio = 1 });
        _entityManager.SetComponentData(AddBuilding(3), new PowerSupplyResult { AllocatedEnergy = 1 });

        // 일반 조건은 소비자가 꺼져 있거나 전력 컴포넌트가 없어도 센다.
        _entityManager.SetComponentEnabled<PowerConsumer>(AddBuilding(1), false);
        _entityManager.AddComponent<PendingBuildingDemolition>(AddBuilding(1));
        _entityManager.SetEnabled(AddBuilding(1), false);
        var plain = _entityManager.CreateEntity(typeof(BuildingIdentity));
        _entityManager.SetComponentData(plain, new BuildingIdentity(1));

        CollectionAssert.AreEqual(new[] { 1, 2, 2 }, ModGoalConditions.BuildingCounts(_entityManager, goal));
        _entityManager.SetComponentEnabled<PowerDemand>(first, false);
        CollectionAssert.AreEqual(new[] { 0, 2, 2 }, ModGoalConditions.BuildingCounts(_entityManager, goal));
        _entityManager.AddComponent<PendingBuildingDemolition>(first);
        CollectionAssert.AreEqual(new[] { 0, 2, 2 }, ModGoalConditions.BuildingCounts(_entityManager, goal));
        _entityManager.SetComponentEnabled<PowerDemand>(first, true);
        CollectionAssert.AreEqual(new[] { 0, 2, 2 }, ModGoalConditions.BuildingCounts(_entityManager, goal));
        _entityManager.RemoveComponent<PendingBuildingDemolition>(first);
        CollectionAssert.AreEqual(new[] { 1, 2, 2 }, ModGoalConditions.BuildingCounts(_entityManager, goal));

        Entity AddBuilding(int id)
        {
            var entity = _entityManager.CreateEntity(typeof(BuildingIdentity), typeof(PowerDemand),
                typeof(PowerConsumer), typeof(PowerSupplyResult));
            _entityManager.SetComponentData(entity, new BuildingIdentity(id));
            _entityManager.SetComponentData(entity, new PowerDemand { RequestedWorkPower = 10, RequestedEnergy = 1 });
            _entityManager.SetComponentData(entity, new PowerSupplyResult { AllocatedEnergy = 0.5f, SupplyRatio = 0.5f });
            return entity;
        }
    }

    [Test]
    public void MeasureSpatialRebuildAndGoalCounts()
    {
        var sync = _world.GetOrCreateSystem<BuildingSpatialSyncSystem>();
        var archetype = _entityManager.CreateArchetype(typeof(BuildingIdentity), typeof(GridPosition),
            typeof(BuildingFootprint), typeof(PowerDemand), typeof(PowerConsumer), typeof(PowerSupplyResult));
        Entity first = Entity.Null;
        for (int i = 0; i < 4096; i++)
        {
            var entity = _entityManager.CreateEntity(archetype);
            if (i == 0) first = entity;
            _entityManager.SetComponentData(entity, new BuildingIdentity(1 + i % 16));
            _entityManager.SetComponentData(entity, new GridPosition(new int2(i * 2, 0)));
            _entityManager.SetComponentData(entity, new BuildingFootprint(2, 1));
            _entityManager.SetComponentData(entity, new PowerDemand { RequestedWorkPower = 10, RequestedEnergy = 1 });
            _entityManager.SetComponentData(entity, new PowerSupplyResult { AllocatedEnergy = 1, SupplyRatio = 1 });
            if (i >= 3840) _entityManager.SetEnabled(entity, false);
        }
        int y = 0;
        Measure("index / 3840 active x 2 cells + 256 inactive", () =>
        {
            y ^= 1;
            _entityManager.SetComponentData(first, new GridPosition(new int2(0, y)));
            Simulation.UpdateAndComplete(sync);
        });
        using var indexes = _entityManager.CreateEntityQuery(typeof(BuildingSpatialIndex));
        var map = indexes.GetSingleton<BuildingSpatialIndex>().Map;
        Assert.AreEqual(7680, map.Count());
        Assert.AreEqual(first, map[new int2(0, y)].Entity);
        Assert.AreEqual(256, _entityManager.GetBuffer<InactiveBuildingFootprint>(indexes.GetSingletonEntity()).Length);

        var conditions = new List<PackGoals.Building>();
        for (int id = 1; id <= 16; id++) conditions.Add(new PackGoals.Building(id, "building", 1, true));
        var row = new JObject { ["displayName"] = "goal", ["description"] = "powered buildings" };
        var goal = new PackGoals.Goal(1, 0, "goal", row, new List<int>(), conditions, new List<PackGoals.Delivery>());
        int[] counts = null;
        Measure("goal / managed / 3840 active x 16 powered conditions",
            () => counts = ModGoalConditions.BuildingCounts(_entityManager, goal));
        Assert.AreEqual(16, counts.Length);
        foreach (int count in counts) Assert.AreEqual(240, count);
    }
}
