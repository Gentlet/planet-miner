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
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void ResourceInvariantValidation_DiagnosesBadIndexEntries(int fault)
    {
        _world.GetOrCreateSystem<ResourceSpatialSyncSystem>();
        var validator = _world.GetOrCreateSystemManaged<WorldInvariantValidationSystem>();
        string reports = System.IO.Path.Combine("Logs", "ResourceValidationTests", System.Guid.NewGuid().ToString("N"));
        validator.SetLogDirectory(reports);
        using var resources = _entityManager.CreateEntityQuery(typeof(ResourceSpatialIndex));
        var map = resources.GetSingleton<ResourceSpatialIndex>().Map;
        var resource = _entityManager.CreateEntity(typeof(ResourceNode), typeof(GridPosition));
        _entityManager.SetComponentData(resource, new ResourceNode(ItemIndex.Iron, 1));
        _entityManager.SetComponentData(resource, new GridPosition(int2.zero));
        map.Add(int2.zero, resource);

        var otherCell = new int2(1, 0);
        if (fault == 1)
        {
            var destroyed = _entityManager.CreateEntity();
            _entityManager.DestroyEntity(destroyed);
            map.Add(otherCell, destroyed);
        }
        else if (fault == 2)
        {
            var nonResource = _entityManager.CreateEntity(typeof(GridPosition));
            _entityManager.SetComponentData(nonResource, new GridPosition(otherCell));
            map.Add(otherCell, nonResource);
        }
        else if (fault == 3)
        {
            map.Add(otherCell, resource);
        }

        validator.Update();

        Assert.AreEqual(fault == 0 ? 0 : 1, validator.TotalViolationCount);
        if (fault == 0) return;

        var reportFiles = System.IO.Directory.GetFiles(reports);
        Assert.AreEqual(1, reportFiles.Length);
        string expected = fault switch
        {
            1 => "contains non-existent or destroyed Entity",
            2 => "lacks ResourceNode or GridPosition component",
            _ => "Position mismatch: ResourceNode"
        };
        StringAssert.Contains(expected, System.IO.File.ReadAllText(reportFiles[0]));
    }

    [Test]
    public void ResourceInvariantValidation_ReportsWrongPositionAtMatchingCount()
    {
        _world.GetOrCreateSystem<ResourceSpatialSyncSystem>();
        var validator = _world.GetOrCreateSystemManaged<WorldInvariantValidationSystem>();
        string reports = System.IO.Path.Combine("Logs", "ResourceValidationTests", System.Guid.NewGuid().ToString("N"));
        validator.SetLogDirectory(reports);
        using var resources = _entityManager.CreateEntityQuery(typeof(ResourceSpatialIndex));
        var map = resources.GetSingleton<ResourceSpatialIndex>().Map;
        var resource = _entityManager.CreateEntity(typeof(ResourceNode), typeof(GridPosition));
        _entityManager.SetComponentData(resource, new ResourceNode(ItemIndex.Iron, 1));
        _entityManager.SetComponentData(resource, new GridPosition(int2.zero));
        map.Add(new int2(1, 0), resource);

        validator.Update();

        Assert.AreEqual(2, validator.TotalViolationCount);
        var reportFiles = System.IO.Directory.GetFiles(reports);
        Assert.AreEqual(2, reportFiles.Length);
        System.Array.Sort(reportFiles);
        StringAssert.Contains("is NOT registered in ResourceSpatialIndex", System.IO.File.ReadAllText(reportFiles[0]));
        StringAssert.Contains("Position mismatch: ResourceNode", System.IO.File.ReadAllText(reportFiles[1]));
    }

    [Test]
    public void ResourceIndex_ReusesWriterUntilMembershipOrPositionChanges()
    {
        var sync = _world.GetOrCreateSystem<ResourceSpatialSyncSystem>();
        using var indexes = _entityManager.CreateEntityQuery(typeof(ResourceSpatialIndex), typeof(ResourceSpatialIndexFence));
        Entity resource = _entityManager.CreateEntity(typeof(ResourceNode), typeof(GridPosition));
        int2 original = new int2(3, 7);
        int2 moved = new int2(4, 7);
        _entityManager.SetComponentData(resource, new GridPosition(original));
        Simulation.UpdateAndComplete(sync);

        var map = indexes.GetSingleton<ResourceSpatialIndex>().Map;
        Assert.IsTrue(map.TryGetValue(original, out var found));
        Assert.AreEqual(resource, found);
        var indexWriter = indexes.GetSingleton<ResourceSpatialIndexFence>().State.GetReaderDependency();

        _entityManager.SetComponentData(resource, new ResourceNode(ItemIndex.Stone, 3));
        Simulation.UpdateAndComplete(sync);
        Assert.AreEqual(indexWriter, indexes.GetSingleton<ResourceSpatialIndexFence>().State.GetReaderDependency());

        _entityManager.SetComponentData(resource, new GridPosition(moved));
        Simulation.UpdateAndComplete(sync);
        Assert.IsFalse(map.ContainsKey(original));
        Assert.IsTrue(map.TryGetValue(moved, out found));
        Assert.AreEqual(resource, found);

        _entityManager.SetEnabled(resource, false);
        Simulation.UpdateAndComplete(sync);
        Assert.AreEqual(0, map.Count());
        _entityManager.SetEnabled(resource, true);
        Simulation.UpdateAndComplete(sync);
        Assert.IsTrue(map.TryGetValue(moved, out found));
        Assert.AreEqual(resource, found);

        _entityManager.DestroyEntity(resource);
        Entity replacement = _entityManager.CreateEntity(typeof(ResourceNode), typeof(GridPosition));
        _entityManager.SetComponentData(replacement, new GridPosition(moved));
        Simulation.UpdateAndComplete(sync);
        Assert.IsTrue(map.TryGetValue(moved, out found));
        Assert.AreEqual(replacement, found);

        _entityManager.DestroyEntity(replacement);
        Simulation.UpdateAndComplete(sync);
        Assert.AreEqual(0, map.Count());
    }

    [Test]
    public void ResourceIndex_RefreshesPositionAfterFenceIsRestored()
    {
        var sync = _world.GetOrCreateSystem<ResourceSpatialSyncSystem>();
        using var indexes = _entityManager.CreateEntityQuery(typeof(ResourceSpatialIndex), typeof(ResourceSpatialIndexFence));
        var origin = new int2(3, 7);
        var moved = new int2(9, 7);
        Entity resource = _entityManager.CreateEntity(typeof(ResourceNode), typeof(GridPosition));
        _entityManager.SetComponentData(resource, new GridPosition(origin));
        Simulation.UpdateAndComplete(sync);

        Entity indexOwner = indexes.GetSingletonEntity();
        var map = indexes.GetSingleton<ResourceSpatialIndex>().Map;
        Assert.AreEqual(resource, map[origin]);

        _entityManager.RemoveComponent<ResourceSpatialIndexFence>(indexOwner);
        _entityManager.SetComponentData(resource, new GridPosition(moved));
        Simulation.UpdateAndComplete(sync);
        Assert.AreEqual(resource, map[origin]);

        _entityManager.AddComponent<ResourceSpatialIndexFence>(indexOwner);
        Simulation.UpdateAndComplete(sync);
        Assert.IsFalse(map.ContainsKey(origin));
        Assert.AreEqual(resource, map[moved]);
    }

    [Test]
    public void BuildingIndex_ReusesOnlyUnchangedOccupancyAndRefreshesDisabledEndpoint()
    {
        var sync = _world.GetOrCreateSystem<BuildingSpatialSyncSystem>();
        using var indexes = _entityManager.CreateEntityQuery(typeof(BuildingSpatialIndex), typeof(BuildingSpatialIndexFence));
        Entity building = _entityManager.CreateEntity(typeof(BuildingIdentity), typeof(BuildingFootprint), typeof(GridPosition), typeof(Direction));
        var origin = new int2(3, 7);
        var relocated = new int2(9, 7);
        _entityManager.SetComponentData(building, new BuildingIdentity(1));
        _entityManager.SetComponentData(building, new BuildingFootprint(2, 1));
        _entityManager.SetComponentData(building, new GridPosition(origin));
        _entityManager.SetComponentData(building, new Direction(DirectionEnum.Up));
        Simulation.UpdateAndComplete(sync);

        var map = indexes.GetSingleton<BuildingSpatialIndex>().Map;
        Assert.AreEqual(building, map[origin + new int2(1, 0)].Entity);
        var writer = indexes.GetSingleton<BuildingSpatialIndexFence>().State.GetReaderDependency();

        Simulation.UpdateAndComplete(sync);
        Assert.AreEqual(writer, indexes.GetSingleton<BuildingSpatialIndexFence>().State.GetReaderDependency());

        _entityManager.SetComponentData(building, new Direction(DirectionEnum.Right));
        Simulation.UpdateAndComplete(sync);
        Assert.IsFalse(map.ContainsKey(origin + new int2(1, 0)));
        Assert.AreEqual(DirectionEnum.Right, map[origin + new int2(0, 1)].Direction);

        _entityManager.SetComponentData(building, new BuildingFootprint(3, 1));
        Simulation.UpdateAndComplete(sync);
        Assert.AreEqual(building, map[origin + new int2(0, 2)].Entity);

        _entityManager.SetComponentData(building, new GridPosition(relocated));
        Simulation.UpdateAndComplete(sync);
        Assert.IsFalse(map.ContainsKey(origin));
        Assert.AreEqual(relocated, map[relocated + new int2(0, 2)].OriginPosition);

        _entityManager.SetComponentData(building, new BuildingIdentity(2));
        Simulation.UpdateAndComplete(sync);
        Assert.AreEqual(2, map[relocated].BuildingId);

        _entityManager.RemoveComponent<Direction>(building);
        Simulation.UpdateAndComplete(sync);
        Assert.IsFalse(map.ContainsKey(relocated + new int2(0, 2)));
        Assert.AreEqual(DirectionEnum.Up, map[relocated + new int2(2, 0)].Direction);

        var previousPosition = relocated;
        relocated += new int2(4, 0);
        Entity indexOwner = indexes.GetSingletonEntity();
        _entityManager.RemoveComponent<BuildingSpatialIndexFence>(indexOwner);
        _entityManager.SetComponentData(building, new GridPosition(relocated));
        Simulation.UpdateAndComplete(sync);
        Assert.IsTrue(map.ContainsKey(previousPosition));
        _entityManager.AddComponent<BuildingSpatialIndexFence>(indexOwner);
        Simulation.UpdateAndComplete(sync);
        Assert.IsFalse(map.ContainsKey(previousPosition));
        Assert.AreEqual(building, map[relocated].Entity);

        _entityManager.DestroyEntity(building);
        Entity site = _entityManager.CreateEntity(typeof(ConstructionSite), typeof(BuildingFootprint), typeof(GridPosition), typeof(Direction));
        _entityManager.SetComponentData(site, new BuildingFootprint(1, 1));
        _entityManager.SetComponentData(site, new GridPosition(relocated));
        Simulation.UpdateAndComplete(sync);
        Assert.AreEqual(site, map[relocated].Entity);
        Assert.AreEqual(0, map[relocated].BuildingId);
        Assert.AreEqual(1, map.Count());

        _entityManager.SetEnabled(site, false);
        Simulation.UpdateAndComplete(sync);
        Assert.AreEqual(0, map.Count());
        var inactive = _entityManager.GetBuffer<InactiveBuildingFootprint>(indexOwner, true);
        Assert.AreEqual(1, inactive.Length);
        Assert.IsTrue(inactive[0].IsSite);
        Assert.IsTrue(inactive[0].Intersects(relocated, new int2(1)));

        var shifted = relocated + new int2(9, 2);
        _entityManager.SetComponentData(site, new GridPosition(shifted));
        _entityManager.SetComponentData(site, new BuildingFootprint(3, 1));
        _entityManager.SetComponentData(site, new Direction(DirectionEnum.Right));
        Simulation.UpdateAndComplete(sync);
        var reservation = _entityManager.GetBuffer<InactiveBuildingFootprint>(indexOwner, true)[0];
        Assert.IsFalse(reservation.Intersects(relocated, new int2(1)));
        Assert.IsTrue(reservation.Intersects(shifted + new int2(0, 2), new int2(1)));
        Assert.IsFalse(reservation.Intersects(shifted + new int2(1, 0), new int2(1)));
        Assert.AreEqual(0, map.Count());

        // 비활성 상태에서도 지하 끝은 점유 쿼리에 포함된다.
        _entityManager.SetComponentData(site, new GridPosition(relocated));
        _entityManager.SetComponentData(site, new BuildingFootprint(1, 1));
        _entityManager.AddComponent<UndergroundEndpoint>(site);
        Simulation.UpdateAndComplete(sync);
        Assert.AreEqual(site, map[relocated].Entity);
        Assert.AreEqual(0, _entityManager.GetBuffer<InactiveBuildingFootprint>(indexOwner, true).Length);

        _entityManager.DestroyEntity(site);
        Simulation.UpdateAndComplete(sync);
        Assert.AreEqual(0, map.Count());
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
