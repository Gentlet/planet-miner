using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

public class SpatialIndexRefactorTests : EcsWorldTestFixture
{
    private struct WriteValueJob : IJob
    {
        public NativeArray<int> Values;
        public void Execute() => Values[0] = 7;
    }

    private struct ReadValueJob : IJob
    {
        public NativeArray<int> Values;
        public void Execute() => Values[1] = Values[0] + 1;
    }

    [Test]
    public void Fence_OrdersReadersAndWriter_AndKeepsIndependentState()
    {
        var values = new NativeArray<int>(2, Allocator.TempJob);
        NativeContainerFence first = default;
        NativeContainerFence second = default;
        try
        {
            var writer = new WriteValueJob { Values = values }.Schedule();
            first.SetWriter(writer);
            var reader = new ReadValueJob { Values = values }.Schedule(first.GetReaderDependency());
            first.AddReader(reader);
            first.GetWriterDependency().Complete();

            Assert.AreEqual(8, values[1]);
            Assert.AreEqual(writer, first.GetReaderDependency());
            Assert.AreEqual(default(JobHandle), second.GetWriterDependency());
            first.Complete();
            Assert.AreEqual(default(JobHandle), first.GetReaderDependency());
            Assert.AreEqual(default(JobHandle), first.GetWriterDependency());
        }
        finally
        {
            first.Complete();
            values.Dispose();
        }
    }

    [Test]
    public void EmptySyncQueries_ClearAllFiveClosedHashMapJobs()
    {
        var belt = _world.GetOrCreateSystem<BeltSpatialSyncSystem>();
        var building = _world.GetOrCreateSystem<BuildingSpatialSyncSystem>();
        var resource = _world.GetOrCreateSystem<ResourceSpatialSyncSystem>();
        var power = _world.GetOrCreateSystem<PowerGridConnectionSyncSystem>();
        var station = _world.GetOrCreateSystem<DroneStationSpatialSyncSystem>();
        Entity config = _entityManager.CreateEntity(typeof(BuildingConfig));
        _entityManager.AddBuffer<BuildingConfigElement>(config);
        Entity seed = _entityManager.CreateEntity();

        using var belts = _entityManager.CreateEntityQuery(typeof(BeltSpatialIndex), typeof(BeltSpatialIndexFence));
        using var buildings = _entityManager.CreateEntityQuery(typeof(BuildingSpatialIndex), typeof(BuildingSpatialIndexFence));
        using var resources = _entityManager.CreateEntityQuery(typeof(ResourceSpatialIndex), typeof(ResourceSpatialIndexFence));
        using var powers = _entityManager.CreateEntityQuery(typeof(PowerGridConnectionIndex), typeof(PowerGridConnectionIndexFence));
        using var stations = _entityManager.CreateEntityQuery(typeof(DroneStationSpatialIndex), typeof(DroneStationSpatialIndexFence));
        belts.GetSingleton<BeltSpatialIndex>().Map.Add(int2.zero, default);
        buildings.GetSingleton<BuildingSpatialIndex>().Map.Add(int2.zero, default);
        resources.GetSingleton<ResourceSpatialIndex>().Map.Add(int2.zero, seed);
        powers.GetSingleton<PowerGridConnectionIndex>().Map.Add(seed, default);
        stations.GetSingleton<DroneStationSpatialIndex>().Map.Add(seed, default);

        belt.Update(_world.Unmanaged);
        building.Update(_world.Unmanaged);
        resource.Update(_world.Unmanaged);
        power.Update(_world.Unmanaged);
        station.Update(_world.Unmanaged);
        belts.GetSingletonRW<BeltSpatialIndexFence>().ValueRW.State.Complete();
        buildings.GetSingletonRW<BuildingSpatialIndexFence>().ValueRW.State.Complete();
        resources.GetSingletonRW<ResourceSpatialIndexFence>().ValueRW.State.Complete();
        powers.GetSingletonRW<PowerGridConnectionIndexFence>().ValueRW.State.Complete();
        stations.GetSingletonRW<DroneStationSpatialIndexFence>().ValueRW.State.Complete();

        Assert.AreEqual(0, belts.GetSingleton<BeltSpatialIndex>().Map.Count());
        Assert.AreEqual(0, buildings.GetSingleton<BuildingSpatialIndex>().Map.Count());
        Assert.AreEqual(0, resources.GetSingleton<ResourceSpatialIndex>().Map.Count());
        Assert.AreEqual(0, powers.GetSingleton<PowerGridConnectionIndex>().Map.Count());
        Assert.AreEqual(0, stations.GetSingleton<DroneStationSpatialIndex>().Map.Count());
    }
    private struct SlowMapWriter : IJob
    {
        public NativeParallelHashMap<Entity, PowerGridConnection> Map;
        public void Execute()
        {
            System.Threading.Thread.Sleep(200);
            Map.Clear();
        }
    }

    [TestCase(1)]
    [TestCase(2048)]
    public void SyncHonorsAnOutstandingRegisteredMapWriter(int count)
    {
        var sync = _world.GetOrCreateSystem<PowerGridConnectionSyncSystem>();
        using var query = _entityManager.CreateEntityQuery(typeof(PowerGridConnectionIndex), typeof(PowerGridConnectionIndexFence));
        var prototype = _entityManager.CreateEntity(typeof(PowerGridConnection));
        _entityManager.SetComponentData(prototype, new PowerGridConnection { PowerPole = prototype, Grid = prototype });
        using var copies = _entityManager.Instantiate(prototype, count - 1, Allocator.Temp);
        var map = query.GetSingleton<PowerGridConnectionIndex>().Map;
        var fence = query.GetSingletonRW<PowerGridConnectionIndexFence>();
        var writer = new SlowMapWriter { Map = map }.Schedule();
        fence.ValueRW.State.SetWriter(writer);
        JobHandle.ScheduleBatchedJobs();
        try { Simulation.UpdateAndComplete(sync); }
        finally { writer.Complete(); }
        Assert.AreEqual(count, map.Count());
    }

}
