using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class UndergroundTransportTests
{
    private const int TestWaterId = 16000001;
    private const int TestSteamId = 16000002;
    private const int UndergroundBeltId = 11000016;
    private const int UndergroundPipeId = 11000017;

    // 지하 벨트와 파이프의 고정 설치 좌표를 수원 생성 설정과 분리한다.
    private static void BeginUndergroundScenario(World world)
    {
        var manager = world.EntityManager;
        using (var generation = manager.CreateEntityQuery(typeof(ResourceGenerationSettings), typeof(ResourceGenerationConfigElement)))
        {
            var resources = generation.GetSingletonBuffer<ResourceGenerationConfigElement>();
            for (int i = 0; i < resources.Length; i++)
            {
                var resource = resources[i];
                if (resource.IsFluidSource)
                {
                    resource.Weight = 0f;
                    resources[i] = resource;
                }
            }
        }
        StartSimulation(world);
    }

    [UnityTest]
    public IEnumerator UndergroundConstructionPairsCrossAndCancelAtomically()
    {
        using var world = CreateWorld("Underground transport");
        yield return WaitForPrefabs(world);
        BeginUndergroundScenario(world);
        var manager = world.EntityManager;
        int2 a = new(20,20), b = new(25,20), c = new(22,18), d = new(22,23);
        PlaceTunnel(manager, UndergroundBeltId, a, b);
        PlaceTunnel(manager, UndergroundPipeId, new int2(19,20), new int2(23,20));
        PlaceTunnel(manager, UndergroundPipeId, c, d);
        PlaceTunnel(manager, UndergroundBeltId, new int2(20,30), new int2(26,30));
        Tick(world);
        using var sites = manager.CreateEntityQuery(typeof(ConstructionSite));
        Assert.AreEqual(4, sites.CalculateEntityCount());
        DeliverTunnelIron(manager, a);
        Tick(world);
        Assert.AreEqual(4, sites.CalculateEntityCount());
        var mate = At<ConstructionSite>(manager, b);
        manager.AddComponent<Disabled>(mate);
        BuildingToolWorld.RequestBuildingRemoval(manager, b, b);
        DeliverTunnelIron(manager, c);
        DeliverTunnelIron(manager, d);
        Tick(world);
        Assert.AreEqual(0, sites.CalculateEntityCount());
        Assert.IsFalse(manager.Exists(mate));
        Assert.AreEqual(ItemIndex.Iron, manager.GetComponentData<ItemIdentity>(At<ItemIdentity>(manager, a)).Type);
        var inlet = At<FluidBuilding>(manager, c);
        Assert.AreEqual(At<FluidBuilding>(manager, d), manager.GetComponentData<UndergroundEndpoint>(inlet).Partner);
    }

    [UnityTest]
    public IEnumerator UndergroundPipeConnectsOnlyItsTwoSurfacePorts()
    {
        using var world = CreateWorld("Underground transport");
        yield return WaitForPrefabs(world);
        BeginUndergroundScenario(world);
        var manager = world.EntityManager;
        int2 a = new(20,20), b = new(25,20);
        PlaceTunnel(manager, UndergroundPipeId, a, b);
        SpawnBuilding(manager, 11000012, a - new int2(1,0), DirectionEnum.Up);
        SpawnBuilding(manager, 11000012, b + new int2(1,0), DirectionEnum.Up);
        SpawnBuilding(manager, 11000012, a + new int2(0,1), DirectionEnum.Up);
        Tick(world);
        Assert.IsFalse(manager.HasComponent<Direction>(At<ConstructionSite>(manager, a)));
        Assert.IsFalse(manager.HasComponent<Direction>(At<ConstructionSite>(manager, b)));
        DeliverTunnelIron(manager, a);
        DeliverTunnelIron(manager, b);
        Tick(world);
        void AssertSurfacePorts(EntityManager em)
        {
            Entity entrance = At<FluidBuilding>(em, a);
            Entity exit = At<FluidBuilding>(em, b);
            Assert.IsFalse(em.HasComponent<Direction>(entrance));
            Assert.IsFalse(em.HasComponent<Direction>(exit));
            var localPort = new float3(0f, -1f, 0f);
            float3 entrancePort = math.rotate(em.GetComponentData<LocalTransform>(entrance).Rotation, localPort);
            float3 exitPort = math.rotate(em.GetComponentData<LocalTransform>(exit).Rotation,
                math.rotate(em.GetComponentData<PostTransformMatrix>(exit).Value, localPort));
            Assert.Less(math.distance(entrancePort, new float3(-1f, 0f, 0f)), 0.0001f);
            Assert.Less(math.distance(exitPort, new float3(1f, 0f, 0f)), 0.0001f);
        }
        AssertSurfacePorts(manager);
        FluidNetwork Network(EntityManager em, int2 cell)
        {
            using var query = em.CreateEntityQuery(typeof(FluidConfig));
            return em.GetComponentObject<FluidNetworkWorldState>(query.GetSingletonEntity()).Topology.NetworkByBuilding[At<FluidBuilding>(em, cell)];
        }
        var combined = Network(manager, a);
        Assert.AreEqual(16, combined.Capacity);
        Assert.AreEqual(2, Network(manager, a + new int2(0,1)).Capacity);

    }

    private static readonly bool[] PipeAuthoredTransformCases = { false, true };

    [UnityTest]
    public IEnumerator UndergroundPipeExitPreservesFitAndPlacementOnCompletion(
        [ValueSource(nameof(PipeAuthoredTransformCases))] bool useAuthoredTransform)
    {
        var authored = float4x4.TRS(new float3(0.25f, 0.75f, 0f), quaternion.RotateZ(0.2f), new float3(0.8f, 2.5f, 1f));
        var fitted = float4x4.TRS(new float3(0f, 0.5f, 0f), quaternion.identity, new float3(1f, 2f, 1f));
        float4x4 expectedEntrance = useAuthoredTransform ? authored : fitted;
        var expectedExit = new float4x4(-expectedEntrance.c0, -expectedEntrance.c1, expectedEntrance.c2, expectedEntrance.c3);
        int2 entranceCell = new(20, 20);
        int2 exitCell = new(20, 25);

        void ConfigureVisual(EntityManager manager)
        {
            using var database = manager.CreateEntityQuery(typeof(BuildingPrefabDatabase), typeof(BuildingPrefabElement));
            var entries = manager.GetBuffer<BuildingPrefabElement>(database.GetSingletonEntity());
            for (int i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                if (entry.BuildingId != UndergroundPipeId)
                {
                    continue;
                }
                entry.TextureHeightToWidth = 2f;
                entries[i] = entry;
                if (useAuthoredTransform)
                {
                    manager.AddComponentData(entry.Prefab, new PostTransformMatrix { Value = authored });
                }
                return;
            }
            Assert.Fail("Missing underground pipe prefab.");
        }

        void AssertVisuals(EntityManager manager)
        {
            Entity entrance = At<FluidBuilding>(manager, entranceCell);
            Entity exit = At<FluidBuilding>(manager, exitCell);
            Assert.IsFalse(manager.HasComponent<Direction>(entrance));
            Assert.IsFalse(manager.HasComponent<Direction>(exit));
            Assert.AreEqual(expectedEntrance, manager.GetComponentData<PostTransformMatrix>(entrance).Value);
            Assert.AreEqual(expectedExit, manager.GetComponentData<PostTransformMatrix>(exit).Value);
        }

        using var world = CreateWorld("Underground transport");
        yield return WaitForPrefabs(world);
        BeginUndergroundScenario(world);
        var manager = world.EntityManager;
        ConfigureVisual(manager);
        PlaceTunnel(manager, UndergroundPipeId, entranceCell, exitCell);
        Tick(world);
        DeliverTunnelIron(manager, entranceCell);
        DeliverTunnelIron(manager, exitCell);
        Tick(world);
        AssertVisuals(manager);

    }

    [UnityTest]
    public IEnumerator UndergroundBeltMovesCargoFromSurfaceEntryToExit()
    {
        using var world = CreateWorld("Underground transport");
        yield return WaitForPrefabs(world);
        BeginUndergroundScenario(world);
        var manager = world.EntityManager;
        int2 a = new(20,20), b = new(25,20);
        PlaceTunnel(manager, UndergroundBeltId, a, b);
        SpawnBuilding(manager, TestBuildingIds.Belt, a - new int2(1,0), DirectionEnum.Right);
        Tick(world);
        DeliverTunnelIron(manager, a);
        DeliverTunnelIron(manager, b);
        Tick(world);
        Entity entrance = At<BeltComponent>(manager, a);
        SpawnBeltItem(manager, a - new int2(1,0), 0.75f);
        TickUntil(world, () => manager.GetBuffer<UndergroundBeltCargo>(entrance).Length == 1);
        Tick(world);
        double distance = manager.GetBuffer<UndergroundBeltCargo>(entrance)[0].Distance;
        Assert.AreEqual(0.375, distance, 0.0001);
        TickUntil(world, () => manager.GetBuffer<UndergroundBeltCargo>(entrance).Length == 0);
        Assert.AreEqual(ItemIndex.Iron, manager.GetComponentData<ItemIdentity>(At<ItemIdentity>(manager, b)).Type);
    }

    [UnityTest]
    public IEnumerator UndergroundBeltWaitsForSurfaceItemToClearExit()
    {
        using var source = CreateWorld("Underground transport");
        yield return WaitForPrefabs(source);
        BeginUndergroundScenario(source);
        var manager = source.EntityManager;
        int2 entranceCell = new(20, 20), exitCell = new(20, 24);
        PlaceTunnel(manager, UndergroundBeltId, entranceCell, exitCell);
        Tick(source);
        DeliverTunnelIron(manager, entranceCell);
        DeliverTunnelIron(manager, exitCell);
        Tick(source);
        Entity entrance = At<BeltComponent>(manager, entranceCell);
        manager.GetBuffer<UndergroundBeltCargo>(entrance).Add(new UndergroundBeltCargo
        {
            Type = ItemIndex.Stone,
            Distance = new UndergroundSegment(entranceCell, exitCell).Distance
        });
        SpawnBeltItem(manager, exitCell, 0.25f);
        source.GetExistingSystemManaged<SynchronizationGroup>().Update();
        manager.CompleteAllTrackedJobs();
        var surfaceItem = At<ItemIdentity>(manager, exitCell);

        Tick(source);
        Assert.AreEqual(0.625f, manager.GetComponentData<BeltMovementState>(surfaceItem).Progress);
        Assert.AreEqual(1, manager.GetBuffer<UndergroundBeltCargo>(entrance, true).Length);
        Tick(source);
        Assert.AreEqual(1f, manager.GetComponentData<BeltMovementState>(surfaceItem).Progress);
        Assert.AreEqual(1, manager.GetBuffer<UndergroundBeltCargo>(entrance, true).Length);

        Tick(source);
        Assert.IsEmpty(manager.GetBuffer<UndergroundBeltCargo>(entrance, true).AsNativeArray());
        using var items = manager.CreateEntityQuery(typeof(ItemIdentity), typeof(GridPosition), typeof(BeltMovementState));
        using var moving = items.ToEntityArray(Allocator.Temp);
        int exitItemCount = 0;
        Entity released = Entity.Null;
        foreach (Entity item in moving)
        {
            if (!manager.GetComponentData<GridPosition>(item).Value.Equals(exitCell))
            {
                continue;
            }
            exitItemCount++;
            if (manager.GetComponentData<ItemIdentity>(item).Type == ItemIndex.Stone)
            {
                released = item;
            }
        }
        Assert.AreEqual(2, exitItemCount);
        Assert.AreNotEqual(Entity.Null, released);
        Assert.AreEqual(0.5f, manager.GetComponentData<BeltMovementState>(released).Progress);
        AssertWorldIsValid(source);
    }

    [UnityTest]
    public IEnumerator UndergroundBeltQueuesBehindBlockedExitWithDedicatedSpeedBonus()
    {
        using var world = CreateWorld("Underground transport");
        yield return WaitForPrefabs(world);
        BeginUndergroundScenario(world);
        var manager = world.EntityManager;
        int2 a = new(20,20), b = new(24,20);
        PlaceTunnel(manager, UndergroundBeltId, a, b);
        Tick(world);
        DeliverTunnelIron(manager, a);
        DeliverTunnelIron(manager, b);
        Tick(world);
        Entity entrance = At<BeltComponent>(manager, a);
        using var research = manager.CreateEntityQuery(typeof(ResearchStatBonuses));
        var bonuses = research.GetSingleton<ResearchStatBonuses>();
        bonuses.BeltSpeed = 0.75;
        bonuses.UndergroundBeltSpeed = 0.2;
        manager.SetComponentData(research.GetSingletonEntity(), bonuses);
        SpawnBeltItem(manager, a, 0.5f);
        TickUntil(world, () => manager.GetBuffer<UndergroundBeltCargo>(entrance).Length == 1);
        Tick(world);
        Assert.AreEqual(0.45, manager.GetBuffer<UndergroundBeltCargo>(entrance)[0].Distance, 0.0001);
        SpawnBeltItem(manager, a, 0.5f);
        TickUntil(world, () => manager.GetBuffer<UndergroundBeltCargo>(entrance).Length == 2);
        // A full exit belt has a unit at the centre and another at each following allowed spacing.
        SpawnBeltItem(manager, b, 0.5f);
        SpawnBeltItem(manager, b, 0.75f);
        SpawnBeltItem(manager, b, 1f);
        world.GetExistingSystemManaged<SynchronizationGroup>().Update();
        manager.CompleteAllTrackedJobs();
        for (int i = 0; i < 20; i++) Tick(world);
        var queue = manager.GetBuffer<UndergroundBeltCargo>(entrance);
        Assert.AreEqual(2, queue.Length);
        Assert.AreEqual(3.75, queue[0].Distance, 0.0001);
        Assert.AreEqual(3.50, queue[1].Distance, 0.0001);
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator UndergroundDemolitionDeliversEntranceCargoAndBothRefunds()
    {
        using var world = CreateWorld("Underground transport");
        yield return WaitForPrefabs(world);
        BeginUndergroundScenario(world);
        var em = world.EntityManager;
        int2 a = new(6,0), b = new(10,0);
        PlaceTunnel(em, UndergroundBeltId, a, b);
        Tick(world);
        DeliverTunnelIron(em, a);
        DeliverTunnelIron(em, b);
        Tick(world);
        var entrance = At<BeltComponent>(em, a);
        var exit = At<BeltComponent>(em, b);
        var facility = ReadSingleton<GameBootstrapState>(em).MainFacility;
        int before = CountCargoTypeInStorage(em, facility, ItemIndex.Iron);
        SpawnBeltItem(em, a, 0.5f);
        TickUntil(world, () => em.GetBuffer<UndergroundBeltCargo>(entrance).Length == 1);
        CreateWorker(world, new float3(a.x + 0.5f, a.y + 0.5f, 0));
        DroneTaskRequestUtility.SubmitBuildingDemolition(em, exit);
        TickUntil(world, () => !em.Exists(exit));
        Assert.IsFalse(em.Exists(entrance));
        TickUntil(world, () => CountCargoTypeInStorage(em, facility, ItemIndex.Iron) == before + 3);
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator UndergroundPipeSupportsCapacityAboveFloatMaximum()
    {
        using var world = CreateWorld("Underground transport");
        yield return WaitForPrefabs(world);
        BeginUndergroundScenario(world);
        var em = world.EntityManager;
        void SetLargeCapacity(EntityManager manager)
        {
            using var query = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
            var rows = manager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity());
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                if (row.BuildingId != UndergroundPipeId) continue;
                row.Fluid.NetworkCapacity = 3e38;
                rows[i] = row;
                return;
            }
            Assert.Fail("Missing underground pipe configuration.");
        }
        int2 a = new(20,20), b = new(22,20);
        SetLargeCapacity(em);
        PlaceTunnel(em, UndergroundPipeId, a, b);
        Tick(world);
        DeliverTunnelIron(em, a);
        DeliverTunnelIron(em, b);
        Tick(world);
        using var fluid = em.CreateEntityQuery(typeof(FluidConfig));
        var state = em.GetComponentObject<FluidNetworkWorldState>(fluid.GetSingletonEntity());
        var network = state.Topology.NetworkByBuilding[At<FluidBuilding>(em, a)];
        Assert.AreEqual(2, network.Members.Count);
        foreach (var member in network.Members)
        {
            Assert.AreEqual(4.5e38, member.Capacity, 1e24);
        }
        Assert.AreEqual(9e38, network.Capacity, 1e24);
    }

    [UnityTest]
    public IEnumerator UndergroundPipeRespectsFluidCollisionAndFullNetworkSpan()
    {
        using var world = CreateWorld("Underground transport");
        yield return WaitForPrefabs(world);
        BeginUndergroundScenario(world);
        var em = world.EntityManager;
        int2 a = new(57,20), b = new(62,20);
        PlaceTunnel(em, UndergroundPipeId, a, b);
        for (int x = 0; x < a.x; x++)
            SpawnBuilding(em, 11000012, new int2(x,20), DirectionEnum.Up);
        var left = new int2(56, 20);
        var right = new int2(63, 20);
        SpawnBuilding(em, 11000012, right, DirectionEnum.Up);
        Tick(world);
        using var query = em.CreateEntityQuery(typeof(FluidConfig));
        var state = em.GetComponentObject<FluidNetworkWorldState>(query.GetSingletonEntity());
        FluidNetwork Read(int2 cell) => state.Topology.NetworkByBuilding[At<FluidBuilding>(em, cell)];
        var water = Read(left);
        water.FluidId = TestWaterId;
        water.Amount = 1;
        var steam = Read(right);
        steam.FluidId = TestSteamId;
        steam.Amount = 1;
        DeliverTunnelIron(em, a);
        DeliverTunnelIron(em, b);
        Tick(world);
        Assert.AreNotSame(Read(left), Read(right));
        Assert.IsNotEmpty(state.Topology.BlockedConnections);
        Assert.AreEqual(TestWaterId, Read(left).FluidId);
        steam = Read(right);
        Assert.AreEqual(TestSteamId, steam.FluidId);
        steam.FluidId = 0;
        steam.Amount = 0;
        Tick(world);
        Assert.AreSame(Read(left), Read(right));
        Assert.IsFalse(Read(right).ExceedsSpan);
        SpawnBuilding(em, 11000012, new int2(64,20), DirectionEnum.Up);
        Tick(world);
        Assert.IsTrue(Read(right).ExceedsSpan);
        Assert.AreEqual(1, Read(left).Amount);
    }

    private static void CheckDemolitionMarks(EntityManager em, params Entity[] expected)
    {
        var records = new List<WorldTaskVisualRecord>();
        WorldTaskVisualView.ReadRecords(em, records);
        records.RemoveAll(row => row.Kind != WorldTaskVisualKindEnum.Demolition);
        CollectionAssert.AreEquivalent(expected, records.ConvertAll(row => row.Target));
    }

    [UnityTest]
    public IEnumerator UndergroundDisabledBeltRecoversCargoAndCanCancelDemolition()
    {
        using var source = CreateWorld("Underground transport");
        yield return WaitForPrefabs(source);
        BeginUndergroundScenario(source);
        var manager = source.EntityManager;
        int2 a = new(6,0), b = new(10,0);
        PlaceTunnel(manager, UndergroundBeltId, a, b);
        Tick(source);
        DeliverTunnelIron(manager, a);
        DeliverTunnelIron(manager, b);
        Tick(source);
        var entrance = At<BeltComponent>(manager, a);
        SpawnBeltItem(manager, a, 0.5f);
        TickUntil(source, () => manager.GetBuffer<UndergroundBeltCargo>(entrance).Length == 1);
        manager.AddComponent<Disabled>(entrance);
        var exit = At<BeltComponent>(manager, b);
        double distance = manager.GetBuffer<UndergroundBeltCargo>(entrance)[0].Distance;
        Tick(source);
        Assert.AreEqual(distance, manager.GetBuffer<UndergroundBeltCargo>(entrance)[0].Distance);
        BuildingToolWorld.RequestBuildingRemoval(manager, a, a);
        TickUntil(source, () => manager.GetBuffer<UndergroundBeltCargo>(entrance).Length == 0);
        CheckDemolitionMarks(manager, entrance, exit);
        DroneTaskRequestUtility.SubmitCancel(manager, manager.GetComponentData<PendingBuildingDemolition>(entrance).Task);
        TickUntil(source, () => !manager.HasComponent<PendingBuildingDemolition>(entrance));
        CheckDemolitionMarks(manager);
        Assert.AreEqual(exit, manager.GetComponentData<UndergroundEndpoint>(entrance).Partner);
        BuildingToolWorld.RequestBuildingRemoval(manager, a, b);
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        int before = CountCargoTypeInStorage(manager, main, ItemIndex.Iron);
        CreateWorker(source, new float3(6.5f, 0.5f, 0));
        TickUntil(source, () => !manager.Exists(exit));
        Assert.IsFalse(manager.Exists(entrance));
        TickUntil(source, () => CountCargoTypeInStorage(manager, main, ItemIndex.Iron) == before + 3);
        CheckDemolitionMarks(manager);
        AssertWorldIsValid(source);
    }

    [UnityTest]
    public IEnumerator DisconnectedPipeMembers_AreRejectedBeforeCaptureAndRestoreDistribution()
    {
        using var source = CreateWorld("Disconnected pipe members");
        yield return WaitForPrefabs(source);
        BeginUndergroundScenario(source);
        var manager = source.EntityManager;
        int2 left = new(50, 50), right = new(51, 50), remote = new(60, 50);
        foreach (var cell in new[] { left, right, remote })
        {
            SpawnBuilding(manager, 11000012, cell, DirectionEnum.Up);
        }
        Tick(source);
        var full = ReadFluidNetwork(manager, At<FluidBuilding>(manager, left));
        var empty = ReadFluidNetwork(manager, At<FluidBuilding>(manager, remote));
        full.FluidId = TestWaterId;
        full.Amount = 1.25;
        var snapshot = GameWorldCapture.Capture(manager);
        var pair = snapshot.Fluids.Networks.Find(row => row.Amount > 0).Members;
        var isolated = snapshot.Fluids.Networks.Find(row => row.Amount == 0).Members;
        Assert.AreEqual(2, pair.Count);
        Assert.AreEqual(1, isolated.Count);
        Assert.AreEqual(pair[1].Capacity, isolated[0].Capacity);

        using (var valid = CreateWorld("Valid pipe members"))
        {
            yield return WaitForPrefabs(valid);
            GameWorldRestore.Apply(valid, snapshot);
            var em = valid.EntityManager;
            Assert.AreEqual(1.25, ReadFluidNetwork(em, At<FluidBuilding>(em, left)).Amount);
            Assert.AreEqual(0, ReadFluidNetwork(em, At<FluidBuilding>(em, remote)).Amount);
        }

        (pair[1], isolated[0]) = (isolated[0], pair[1]);
        using var bytes = new System.IO.MemoryStream();
        GameWorldBinarySnapshot.Write(bytes, snapshot, System.DateTimeOffset.UtcNow);
        bytes.Position = 0;
        var read = GameWorldBinarySnapshot.Read(bytes, out _, out var schema);
        Assert.AreEqual(GameWorldBinarySnapshot.CurrentSchemaVersion, schema);
        using var candidate = CreateWorld("Disconnected pipe candidate");
        yield return WaitForPrefabs(candidate);
        candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
        var error = Assert.Throws<System.IO.InvalidDataException>(() => GameWorldRestore.Apply(candidate, read));
        StringAssert.Contains("서로 연결되지 않은", error.Message);

        (full.Members[1], empty.Members[0]) = (empty.Members[0], full.Members[1]);
        error = Assert.Throws<System.IO.InvalidDataException>(() => GameWorldCapture.Capture(manager));
        StringAssert.Contains("서로 연결되지 않은", error.Message);
        Assert.AreEqual(1.25, full.Amount);
        Assert.AreEqual(0, empty.Amount);
    }

    [Test]
    public void PipeCapture_OnlyTraversesMembersOfTheSameNetwork()
    {
        using var world = new World(nameof(PipeCapture_OnlyTraversesMembersOfTheSameNetwork));
        var manager = world.EntityManager;
        var config = manager.CreateEntity(typeof(FluidConfig));
        manager.SetComponentData(config, new FluidConfig { MaximumNetworkSpan = 64 });
        using var query = manager.CreateEntityQuery(typeof(FluidConfig));
        var ids = new Dictionary<Entity, string>();
        Entity Pipe(int x, int y, int pending = 0)
        {
            var pipe = manager.CreateEntity(typeof(FluidBuilding), typeof(GridPosition),
                typeof(BuildingFootprint), typeof(PlacementStamp), typeof(FluidPipeState));
            manager.SetComponentData(pipe, new FluidBuilding
            {
                Config = new BuildingFluidConfig { Role = FluidBuildingRole.Pipe, NetworkCapacity = 2 }
            });
            manager.SetComponentData(pipe, new GridPosition { Value = new int2(x, y) });
            manager.SetComponentData(pipe, new BuildingFootprint { Size = new int2(1) });
            manager.SetComponentData(pipe, new FluidPipeState { PendingFluidId = pending });
            ids.Add(pipe, $"pipe-{ids.Count}");
            return pipe;
        }

        var ring = Pipe(0, 0);
        Pipe(1, 0);
        Pipe(1, 1);
        Pipe(0, 1);
        var waiting = Pipe(-1, 0, TestSteamId);
        var right = Pipe(3, 0);
        var bridge = Pipe(8, 0);
        FluidNetworkPublication.Publish(manager, query);
        foreach (var pipe in new[] { ring, right, bridge })
        {
            var network = ReadFluidNetwork(manager, pipe);
            network.FluidId = pipe == bridge ? TestSteamId : TestWaterId;
            network.Amount = 1;
        }
        manager.SetComponentData(bridge, new GridPosition { Value = new int2(2, 0) });
        FluidNetworkPublication.Publish(manager, query);
        var topology = ReadFluidTopology(manager);
        var water = topology.NetworkByBuilding[ring];
        Assert.AreEqual(4, water.Members.Count);
        Assert.AreEqual(2, topology.BlockedConnections.Count);
        Assert.AreEqual(4, GameFluidSave.Capture(manager, ids).Networks.Count);
        Assert.AreEqual(TestSteamId, manager.GetComponentData<FluidPipeState>(waiting).PendingFluidId);

        var unconnected = topology.NetworkByBuilding[waiting];
        unconnected.FluidId = TestWaterId;
        unconnected.Amount = 1;
        var error = Assert.Throws<System.IO.InvalidDataException>(() => GameFluidSave.Capture(manager, ids));
        StringAssert.Contains("첫 연결", error.Message);
        unconnected.FluidId = 0;
        unconnected.Amount = 0;

        var separate = topology.NetworkByBuilding[right];
        water.Members.AddRange(separate.Members);
        topology.Networks.Remove(separate);
        topology.NetworkByBuilding[right] = water;
        error = Assert.Throws<System.IO.InvalidDataException>(() => GameFluidSave.Capture(manager, ids));
        StringAssert.Contains("서로 연결되지 않은", error.Message);
    }

    [UnityTest]
    public IEnumerator UndergroundRestore_SplitsAtReducedGapAndRejectsSideConnections()
    {
        using var source = CreateWorld("Underground range change");
        yield return WaitForPrefabs(source);
        BeginUndergroundScenario(source);
        var manager = source.EntityManager;
        int2 a = new(20, 20), b = new(25, 20);
        int2 left = new(19, 20), right = new(26, 20), side = new(20, 21);
        PlaceTunnel(manager, UndergroundPipeId, a, b);
        foreach (var cell in new[] { left, right, side })
        {
            SpawnBuilding(manager, 11000012, cell, DirectionEnum.Up);
        }
        Tick(source);
        DeliverTunnelIron(manager, a);
        DeliverTunnelIron(manager, b);
        Tick(source);
        var network = ReadFluidNetwork(manager, At<FluidBuilding>(manager, a));
        Assert.AreEqual(16, network.Capacity);
        network.FluidId = TestWaterId;
        network.Amount = 16;
        var snapshot = GameWorldCapture.Capture(manager);

        void ReduceRange(EntityManager em)
        {
            using var query = em.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
            var definitions = query.GetSingletonBuffer<BuildingConfigElement>();
            for (int i = 0; i < definitions.Length; i++)
            {
                var definition = definitions[i];
                if (definition.BuildingId != UndergroundPipeId) continue;
                definition.Underground.MaximumGap = 3;
                definitions[i] = definition;
                return;
            }
            Assert.Fail("Missing underground pipe configuration.");
        }

        GameWorldSnapshot split;
        using (var reduced = CreateWorld("Reduced underground range"))
        {
            yield return WaitForPrefabs(reduced);
            var restored = reduced.EntityManager;
            ReduceRange(restored);
            GameWorldRestore.Apply(reduced, snapshot);
            FluidNetwork Network(int2 cell) => ReadFluidNetwork(restored, At<FluidBuilding>(restored, cell));
            Assert.AreSame(Network(a), Network(b));
            Assert.AreEqual(12, Network(a).Amount);
            Assert.AreEqual(2, Network(left).Amount);
            Assert.AreEqual(2, Network(right).Amount);
            Assert.AreEqual(0, Network(side).Amount);
            split = GameWorldCapture.Capture(restored);
        }
        using (var reopened = CreateWorld("Reopened underground range"))
        {
            yield return WaitForPrefabs(reopened);
            GameWorldRestore.Apply(reopened, split);
            var restored = reopened.EntityManager;
            Assert.AreEqual(16, ReadFluidNetwork(restored, At<FluidBuilding>(restored, a)).Amount);
        }

        var ports = snapshot.Fluids.Networks.Find(row => row.Amount == 16).Members;
        var separate = snapshot.Fluids.Networks.Find(row => row.Amount == 0).Members;
        string leftId = snapshot.Buildings.Find(row => GameWorldSnapshot.ReadCell(row.Origin).Equals(left)).Id;
        int index = ports.FindIndex(row => row.BuildingId == leftId);
        Assert.GreaterOrEqual(index, 0);
        (ports[index], separate[0]) = (separate[0], ports[index]);
        using var invalid = CreateWorld("Closed underground side");
        yield return WaitForPrefabs(invalid);
        ReduceRange(invalid.EntityManager);
        var error = Assert.Throws<System.IO.InvalidDataException>(() => GameWorldRestore.Apply(invalid, snapshot));
        StringAssert.Contains("서로 연결되지 않은", error.Message);
    }

    [UnityTest]
    public IEnumerator DisabledUndergroundEndpoint_RemainsANetworkMemberAcrossRestore()
    {
        using var source = CreateWorld("Underground volume restore");
        yield return WaitForPrefabs(source);
        BeginUndergroundScenario(source);
        var manager = source.EntityManager;
        int2 a = new(20, 20), b = new(25, 20);
        PlaceTunnel(manager, UndergroundPipeId, a, b);
        Tick(source);
        DeliverTunnelIron(manager, a);
        DeliverTunnelIron(manager, b);
        Tick(source);
        var entrance = At<FluidBuilding>(manager, a);
        var network = ReadFluidNetwork(manager, entrance);
        network.FluidId = TestWaterId;
        network.Amount = 1.25;
        manager.AddComponent<Disabled>(entrance);
        Tick(source);
        var snapshot = GameWorldCapture.Capture(manager);
        string mods = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.Guid.NewGuid().ToString("N"));
        yield return VerifyRestoredWorld(source, snapshot, mods, restored =>
        {
            var em = restored.EntityManager;
            var exit = At<UndergroundEndpoint>(em, b);
            var partner = em.GetComponentData<UndergroundEndpoint>(exit).Partner;
            Assert.IsTrue(em.HasComponent<Disabled>(partner));
            Assert.AreEqual(1.25, ReadFluidNetwork(em, partner).Amount);
            Assert.AreSame(ReadFluidNetwork(em, partner), ReadFluidNetwork(em, exit));
            em.RemoveComponent<Disabled>(partner);
            Tick(restored);
            Assert.AreEqual(1.25, ReadFluidNetwork(em, exit).Amount);
        });
    }

    [UnityTest]
    public IEnumerator UndergroundDisabledPipeKeepsVolumeAndReservesItsRoute()
    {
        using var source = CreateWorld("Underground transport");
        yield return WaitForPrefabs(source);
        BeginUndergroundScenario(source);
        var manager = source.EntityManager;
        int2 a = new(20,20), b = new(25,20);
        PlaceTunnel(manager, UndergroundPipeId, a, b);
        var left = a - new int2(1,0);
        var right = b + new int2(1,0);
        SpawnBuilding(manager, 11000012, left, DirectionEnum.Up);
        SpawnBuilding(manager, 11000012, right, DirectionEnum.Up);
        Tick(source);
        DeliverTunnelIron(manager, a);
        DeliverTunnelIron(manager, b);
        Tick(source);
        Entity entrance = At<FluidBuilding>(manager, a), exit = At<FluidBuilding>(manager, b);
        FluidNetwork Network(EntityManager em, Entity end)
        {
            using var query = em.CreateEntityQuery(typeof(FluidConfig));
            return em.GetComponentObject<FluidNetworkWorldState>(query.GetSingletonEntity()).Topology.NetworkByBuilding[end];
        }
        var net = Network(manager, entrance);
        net.Amount = 16;
        net.FluidId = TestWaterId;
        manager.AddComponent<Disabled>(entrance);
        Tick(source);
        Assert.AreEqual(12, Network(manager, exit).Amount);
        manager.RemoveComponent<Disabled>(entrance);
        manager.AddComponent<Disabled>(exit);
        Tick(source);
        Assert.AreEqual(12, Network(manager, exit).Amount);
        Assert.AreEqual(2, Network(manager, At<FluidBuilding>(manager, left)).Amount);
        Assert.AreEqual(2, Network(manager, At<FluidBuilding>(manager, right)).Amount);
        manager.AddComponent<Disabled>(entrance);
        Tick(source);
        BuildingPlacementRequestUtility.Submit(manager, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing),
            new[] { new PlacementRequestCandidateElement(TestBuildingIds.Belt, new int2(1), a) });
        PlaceTunnel(manager, UndergroundBeltId, new int2(21,20), new int2(24,20));
        Tick(source);
        using var sites = manager.CreateEntityQuery(typeof(ConstructionSite));
        Assert.AreEqual(0, sites.CalculateEntityCount());
        Assert.AreEqual(exit, manager.GetComponentData<UndergroundEndpoint>(entrance).Partner);
        manager.RemoveComponent<Disabled>(entrance);
        manager.RemoveComponent<Disabled>(exit);
        Tick(source);
        Assert.AreEqual(16, Network(manager, entrance).Amount);
        manager.AddComponent<Disabled>(entrance);
        manager.AddComponent<Disabled>(exit);
        Tick(source);
        BuildingToolWorld.RequestBuildingRemoval(manager, b, b);
        TickUntil(source, () => manager.HasComponent<PendingBuildingDemolition>(entrance) &&
            manager.GetComponentData<PendingBuildingDemolition>(entrance).Task != Entity.Null);
        CheckDemolitionMarks(manager, entrance, exit);
        DroneTaskRequestUtility.SubmitCancel(manager, manager.GetComponentData<PendingBuildingDemolition>(entrance).Task);
        TickUntil(source, () => !manager.HasComponent<PendingBuildingDemolition>(entrance));
        CheckDemolitionMarks(manager);
        Assert.IsTrue(manager.Exists(exit));
    }

    [UnityTest]
    public IEnumerator UndergroundInactiveExitKeepsHeadOnSurfaceSpacing()
    {
        using var world = CreateWorld("Underground transport");
        yield return WaitForPrefabs(world);
        BeginUndergroundScenario(world);
        var em = world.EntityManager;
        int2 a = new(6, 0), b = new(10, 0), c = new(11, 0);
        PlaceTunnel(em, UndergroundBeltId, a, b);
        SpawnBuilding(em, TestBuildingIds.Belt, c, DirectionEnum.Left);
        Tick(world);
        DeliverTunnelIron(em, a);
        DeliverTunnelIron(em, b);
        Tick(world);
        SpawnBeltItem(em, a, 0.5f);
        SpawnBeltItem(em, c, 0.5f);
        world.GetExistingSystemManaged<SynchronizationGroup>().Update();
        em.CompleteAllTrackedJobs();
        for (int i = 0; i < 35; i++) Tick(world);
        var exit = At<BeltComponent>(em, b);
        var parked = At<ItemIdentity>(em, b);
        float front = em.GetComponentData<BeltMovementState>(parked).Progress;
        Assert.AreEqual(BeltPathUtility.HeadOnStopProgress, front, 0.0001f);
        em.AddComponent<Disabled>(exit);
        for (int i = 0; i < 4; i++) Tick(world);
        List<float> SurfacePositions(EntityManager manager)
        {
            using var query = manager.CreateEntityQuery(typeof(ItemIdentity), typeof(GridPosition), typeof(Unity.Transforms.LocalTransform));
            using var items = query.ToEntityArray(Allocator.Temp);
            var positions = new List<float>();
            foreach (var entity in items)
            {
                if (manager.GetComponentData<GridPosition>(entity).Value.Equals(c))
                    positions.Add(manager.GetComponentData<Unity.Transforms.LocalTransform>(entity).Position.x);
            }
            positions.Sort();
            return positions;
        }
        float Gap(EntityManager manager) => SurfacePositions(manager)[0] -
            manager.GetComponentData<Unity.Transforms.LocalTransform>(At<ItemIdentity>(manager, b)).Position.x;
        Assert.That(Gap(em), Is.EqualTo(GameConstants.ItemSpacing).Within(GameConstants.AlignmentEpsilon));
        AssertWorldIsValid(world);
        SpawnBeltItem(em, c, 0.375f, DirectionEnum.Left);
        SpawnBeltItem(em, c, 0.625f, DirectionEnum.Left);
        world.GetExistingSystemManaged<SynchronizationGroup>().Update();
        em.CompleteAllTrackedJobs();
        Tick(world);
        Assert.AreEqual(front, em.GetComponentData<BeltMovementState>(parked).Progress);
        Assert.That(Gap(em), Is.EqualTo(GameConstants.ItemSpacing).Within(GameConstants.AlignmentEpsilon));
        var positions = SurfacePositions(em);
        Assert.AreEqual(3, positions.Count);
        for (int i = 1; i < positions.Count; i++)
        {
            Assert.That(positions[i] - positions[i - 1], Is.EqualTo(GameConstants.ItemSpacing).Within(GameConstants.AlignmentEpsilon + 0.00001f));
        }
        var mate = em.GetComponentData<UndergroundEndpoint>(At<BeltComponent>(em, a)).Partner;
        em.RemoveComponent<Disabled>(mate);
        for (int i = 0; i < 8; i++) Tick(world);
        Assert.That(Gap(em), Is.GreaterThanOrEqualTo(GameConstants.ItemSpacing - GameConstants.AlignmentEpsilon));
        em.AddComponent<Disabled>(mate);
        void Redirect(DirectionEnum exitDirection) => BuildingPlacementRequestUtility.Submit(em,
            new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing),
            new[] { new PlacementRequestCandidateElement(TestBuildingIds.Belt, new int2(1), c, exitDirection) });
        Redirect(DirectionEnum.Up);
        for (int i = 0; i < 4; i++) Tick(world);
        var belt = At<BeltComponent>(em, c);
        Assert.AreEqual(DirectionEnum.Up, em.GetComponentData<Direction>(belt).dir);
        Redirect(DirectionEnum.Left);
        Tick(world);
        Assert.AreEqual(DirectionEnum.Up, em.GetComponentData<Direction>(belt).dir, "비활성 출구와의 간격을 침범하는 회전은 거부해야 합니다.");
        AssertWorldIsValid(world);
    }

}
