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

    private static void PlaceTunnel(EntityManager manager, int id, int2 start, int2 end)
    {
        var direction = new UndergroundSegment(start, end).Direction;
        var first = new PlacementRequestCandidateElement(id, new int2(1), start, direction)
            { IsEntrance = true, PartnerIndexPlusOne = 2 };
        var second = new PlacementRequestCandidateElement(id, new int2(1), end, direction) { PartnerIndexPlusOne = 1 };
        BuildingPlacementRequestUtility.Submit(manager, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing), new[] { first, second });
    }

    private static void DeliverTunnelIron(EntityManager manager, int2 cell)
    {
        var materials = manager.GetBuffer<ConstructionMaterialRequirementElement>(At<ConstructionSite>(manager, cell));
        Assert.AreEqual(1, materials.Length);
        var iron = materials[0];
        Assert.AreEqual(ItemTypeEnum.Iron, iron.ItemType);
        Assert.AreEqual(1, iron.RequiredQuantity);
        iron.DeliveredQuantity = 1;
        materials[0] = iron;
    }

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
        Assert.AreEqual(ItemTypeEnum.Iron, manager.GetComponentData<ItemIdentity>(At<ItemIdentity>(manager, a)).Type);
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
        Assert.AreEqual(ItemTypeEnum.Iron, manager.GetComponentData<ItemIdentity>(At<ItemIdentity>(manager, b)).Type);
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
            Type = ItemTypeEnum.Stone,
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
            if (manager.GetComponentData<ItemIdentity>(item).Type == ItemTypeEnum.Stone)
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
        int before = CountCargoTypeInStorage(em, facility, ItemTypeEnum.Iron);
        SpawnBeltItem(em, a, 0.5f);
        TickUntil(world, () => em.GetBuffer<UndergroundBeltCargo>(entrance).Length == 1);
        CreateWorker(world, new float3(a.x + 0.5f, a.y + 0.5f, 0));
        DroneTaskRequestUtility.SubmitBuildingDemolition(em, exit);
        TickUntil(world, () => !em.Exists(exit));
        Assert.IsFalse(em.Exists(entrance));
        TickUntil(world, () => CountCargoTypeInStorage(em, facility, ItemTypeEnum.Iron) == before + 3);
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
        int before = CountCargoTypeInStorage(manager, main, ItemTypeEnum.Iron);
        CreateWorker(source, new float3(6.5f, 0.5f, 0));
        TickUntil(source, () => !manager.Exists(exit));
        Assert.IsFalse(manager.Exists(entrance));
        TickUntil(source, () => CountCargoTypeInStorage(manager, main, ItemTypeEnum.Iron) == before + 3);
        CheckDemolitionMarks(manager);
        AssertWorldIsValid(source);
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
