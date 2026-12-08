using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine.TestTools;

public sealed partial class GameWorldSaveTests
{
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

    private static void SetTunnelRange(EntityManager manager, int id, int maximumGap)
    {
        using var config = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        var rows = manager.GetBuffer<BuildingConfigElement>(config.GetSingletonEntity());
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row.BuildingId != id) continue;
            row.Underground.MaximumGap = maximumGap;
            rows[i] = row;
            return;
        }
        Assert.Fail("Missing underground building definition.");
    }

    private static GameWorldSnapshot TunnelRoundTrip(EntityManager manager)
    {
        using var data = new MemoryStream();
        GameWorldBinarySnapshot.Write(data, GameWorldCapture.Capture(manager), DateTimeOffset.UnixEpoch);
        data.Position = 0;
        return GameWorldBinarySnapshot.Read(data, out _);
    }

    // 지하 벨트와 파이프의 고정 설치 좌표를 수원 생성 설정과 분리한다.
    private static World BeginUndergroundScenario(IDisposable preparation)
    {
        var manager = PreparedWorld(preparation).EntityManager;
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
        return BeginDroneScenario(preparation);
    }

    [UnityTest]
    public IEnumerator UndergroundConstructionPairsCrossAndCancelAtomically()
    {
        using var original = Prepare();
        yield return WaitUntilReady(original);
        var world = BeginUndergroundScenario(original);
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
        var snapshot = TunnelRoundTrip(manager);
        using var loaded = Prepare();
        yield return WaitUntilReady(loaded);
        ((GameLoadWorldPreparation)loaded).RestoreSnapshot(snapshot);
        var restored = PreparedWorld(loaded);
        var em = restored.EntityManager;
        using (var gate = em.CreateEntityQuery(typeof(GameSessionStartPending))) em.DestroyEntity(gate.GetSingletonEntity());
        var mate = At<ConstructionSite>(em, b);
        em.AddComponent<Disabled>(mate);
        BuildingToolWorld.RequestBuildingRemoval(em, b, b);
        DeliverTunnelIron(em, c);
        DeliverTunnelIron(em, d);
        Tick(restored);
        using var left = em.CreateEntityQuery(typeof(ConstructionSite));
        Assert.AreEqual(0, left.CalculateEntityCount());
        Assert.AreEqual(1, TunnelRoundTrip(em).Underground.Count);
        Assert.AreEqual(ItemTypeEnum.Iron, em.GetComponentData<ItemIdentity>(At<ItemIdentity>(em, a)).Type);
        var inlet = At<FluidBuilding>(em, c);
        Assert.AreEqual(At<FluidBuilding>(em, d), em.GetComponentData<UndergroundEndpoint>(inlet).Partner);
    }

    [UnityTest]
    public IEnumerator UndergroundPipeFreezesOnlyItsShareAndRejoinsAfterReload()
    {
        using var original = Prepare();
        yield return WaitUntilReady(original);
        var world = BeginUndergroundScenario(original);
        var manager = world.EntityManager;
        int2 a = new(20,20), b = new(25,20);
        PlaceTunnel(manager, UndergroundPipeId, a, b);
        SpawnBuilding(manager, 11000012, a - new int2(1,0), DirectionEnum.Up);
        SpawnBuilding(manager, 11000012, b + new int2(1,0), DirectionEnum.Up);
        SpawnBuilding(manager, 11000012, a + new int2(0,1), DirectionEnum.Up);
        Tick(world);
        DeliverTunnelIron(manager, a);
        DeliverTunnelIron(manager, b);
        Tick(world);
        void AssertSurfacePorts(EntityManager em)
        {
            Entity entrance = At<FluidBuilding>(em, a);
            Entity exit = At<FluidBuilding>(em, b);
            Assert.AreEqual(DirectionEnum.Right, em.GetComponentData<Direction>(entrance).dir);
            Assert.AreEqual(DirectionEnum.Right, em.GetComponentData<Direction>(exit).dir);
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
        combined.FluidId = TestWaterId;
        combined.Amount = 8;
        var snapshot = TunnelRoundTrip(manager);
        using var reduced = Prepare();
        yield return WaitUntilReady(reduced);
        var frozen = PreparedWorld(reduced).EntityManager;
        SetTunnelRange(frozen, UndergroundPipeId, 2);
        ((GameLoadWorldPreparation)reduced).RestoreSnapshot(snapshot);
        AssertSurfacePorts(frozen);
        Assert.AreEqual(6, Network(frozen, a).Amount);
        Assert.AreEqual(12, Network(frozen, a).Capacity);
        Assert.AreEqual(1, Network(frozen, b + new int2(1,0)).Amount);
        Assert.AreEqual(1, Network(frozen, a - new int2(1,0)).Amount);
        using var expanded = Prepare();
        yield return WaitUntilReady(expanded);
        ((GameLoadWorldPreparation)expanded).RestoreSnapshot(TunnelRoundTrip(frozen));
        Assert.AreEqual(8, Network(PreparedWorld(expanded).EntityManager, a).Amount);
    }

    private static readonly bool[] PipeAuthoredTransformCases = { false, true };

    [UnityTest]
    public IEnumerator UndergroundPipeExitPreservesFitAndPlacementOnCompletionAndRestore(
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
            Assert.AreEqual(DirectionEnum.Up, manager.GetComponentData<Direction>(entrance).dir);
            Assert.AreEqual(DirectionEnum.Up, manager.GetComponentData<Direction>(exit).dir);
            Assert.AreEqual(expectedEntrance, manager.GetComponentData<PostTransformMatrix>(entrance).Value);
            Assert.AreEqual(expectedExit, manager.GetComponentData<PostTransformMatrix>(exit).Value);
        }

        using var original = Prepare();
        yield return WaitUntilReady(original);
        World world = BeginUndergroundScenario(original);
        var manager = world.EntityManager;
        ConfigureVisual(manager);
        PlaceTunnel(manager, UndergroundPipeId, entranceCell, exitCell);
        Tick(world);
        DeliverTunnelIron(manager, entranceCell);
        DeliverTunnelIron(manager, exitCell);
        Tick(world);
        AssertVisuals(manager);

        var snapshot = TunnelRoundTrip(manager);
        using var restored = Prepare();
        yield return WaitUntilReady(restored);
        var restoredManager = PreparedWorld(restored).EntityManager;
        ConfigureVisual(restoredManager);
        ((GameLoadWorldPreparation)restored).RestoreSnapshot(snapshot);
        AssertVisuals(restoredManager);
    }

    [UnityTest]
    public IEnumerator UndergroundBeltPreservesTransitOnLoadAndRecoversAtEntrance()
    {
        using var original = Prepare();
        yield return WaitUntilReady(original);
        var world = BeginUndergroundScenario(original);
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
        RunDroneTicksUntil(world, () => manager.GetBuffer<UndergroundBeltCargo>(entrance).Length == 1);
        Tick(world);
        double distance = manager.GetBuffer<UndergroundBeltCargo>(entrance)[0].Distance;
        Assert.AreEqual(0.375, distance, 0.0001);
        var snapshot = TunnelRoundTrip(manager);
        using var reduced = Prepare();
        yield return WaitUntilReady(reduced);
        var loaded = PreparedWorld(reduced);
        var em = loaded.EntityManager;
        SetTunnelRange(em, UndergroundBeltId, 2);
        ((GameLoadWorldPreparation)reduced).RestoreSnapshot(snapshot);
        using (var gate = em.CreateEntityQuery(typeof(GameSessionStartPending))) em.DestroyEntity(gate.GetSingletonEntity());
        var first = At<BeltComponent>(em, a);
        Tick(loaded);
        Assert.AreEqual(distance, em.GetBuffer<UndergroundBeltCargo>(first)[0].Distance);
        DroneTaskRequestUtility.SubmitBuildingDemolition(em, At<BeltComponent>(em, b));
        Tick(loaded);
        Assert.AreEqual(0, em.GetBuffer<UndergroundBeltCargo>(first).Length);
        Assert.AreEqual(ItemTypeEnum.Iron, em.GetComponentData<ItemIdentity>(At<ItemIdentity>(em, a)).Type);
        Assert.IsTrue(em.HasComponent<PendingBuildingDemolition>(At<BeltComponent>(em, b)));
        RunDroneTicksUntil(world, () => manager.GetBuffer<UndergroundBeltCargo>(entrance).Length == 0);
        Assert.AreEqual(ItemTypeEnum.Iron, manager.GetComponentData<ItemIdentity>(At<ItemIdentity>(manager, b)).Type);
    }

    [UnityTest]
    public IEnumerator UndergroundBeltWaitsForRestoredSurfaceItemToClearExit()
    {
        using var original = Prepare();
        yield return WaitUntilReady(original);
        var source = BeginUndergroundScenario(original);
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
        var snapshot = TunnelRoundTrip(manager);
        int cargoId = snapshot.Underground[0].Cargo[0].ItemId;

        using var preparation = Prepare();
        yield return WaitUntilReady(preparation);
        ((GameLoadWorldPreparation)preparation).RestoreSnapshot(snapshot);
        var restored = PreparedWorld(preparation);
        var em = restored.EntityManager;
        ResumeTunnelWorld(restored);
        var restoredEntrance = At<BeltComponent>(em, entranceCell);
        var surfaceItem = At<ItemIdentity>(em, exitCell);

        Tick(restored);
        Assert.AreEqual(0.625f, em.GetComponentData<BeltMovementState>(surfaceItem).Progress);
        Assert.AreEqual(1, TunnelRoundTrip(em).Underground[0].Cargo.Count);
        Tick(restored);
        Assert.AreEqual(1f, em.GetComponentData<BeltMovementState>(surfaceItem).Progress);
        Assert.AreEqual(1, em.GetBuffer<UndergroundBeltCargo>(restoredEntrance, true).Length);

        Tick(restored);
        var resaved = TunnelRoundTrip(em);
        Assert.IsEmpty(resaved.Underground[0].Cargo);
        var atExit = resaved.WorldItems.FindAll(item => item.Cell[0] == exitCell.x && item.Cell[1] == exitCell.y);
        Assert.AreEqual(2, atExit.Count);
        Assert.IsTrue(atExit.Exists(item => item.ItemId == cargoId && item.BeltProgress == 0.5f));
        AssertNoDroneSaveViolation(restored);
    }

    [UnityTest]
    public IEnumerator UndergroundBeltQueuesBehindBlockedExitWithDedicatedSpeedBonus()
    {
        using var original = Prepare();
        yield return WaitUntilReady(original);
        var world = BeginUndergroundScenario(original);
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
        RunDroneTicksUntil(world, () => manager.GetBuffer<UndergroundBeltCargo>(entrance).Length == 1);
        Tick(world);
        Assert.AreEqual(0.45, manager.GetBuffer<UndergroundBeltCargo>(entrance)[0].Distance, 0.0001);
        SpawnBeltItem(manager, a, 0.5f);
        RunDroneTicksUntil(world, () => manager.GetBuffer<UndergroundBeltCargo>(entrance).Length == 2);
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
        AssertNoDroneSaveViolation(world);
    }

    [UnityTest]
    public IEnumerator UndergroundDemolitionDeliversEntranceCargoAndBothRefunds()
    {
        using var original = Prepare();
        yield return WaitUntilReady(original);
        var world = BeginUndergroundScenario(original);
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
        RunDroneTicksUntil(world, () => em.GetBuffer<UndergroundBeltCargo>(entrance).Length == 1);
        CreateWorker(world, new float3(a.x + 0.5f, a.y + 0.5f, 0));
        DroneTaskRequestUtility.SubmitBuildingDemolition(em, exit);
        RunDroneTicksUntil(world, () => !em.Exists(exit));
        Assert.IsFalse(em.Exists(entrance));
        RunDroneTicksUntil(world, () => CountCargoTypeInStorage(em, facility, ItemTypeEnum.Iron) == before + 3);
        AssertNoDroneSaveViolation(world);
    }

    [UnityTest]
    public IEnumerator UndergroundPipeRoundTripsCapacityAboveOneSurfaceCellLimit()
    {
        using var original = Prepare();
        yield return WaitUntilReady(original);
        var world = BeginUndergroundScenario(original);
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
        var snapshot = TunnelRoundTrip(em);
        var saved = snapshot.Fluids.Networks.Find(n => n.Members.Exists(m => m.Capacity > float.MaxValue));
        Assert.IsNotNull(saved.Members);
        Assert.AreEqual(2, saved.Members.Count);
        foreach (var member in saved.Members) Assert.AreEqual(4.5e38, member.Capacity, 1e24);
        using var restored = Prepare();
        yield return WaitUntilReady(restored);
        var live = PreparedWorld(restored).EntityManager;
        SetLargeCapacity(live);
        ((GameLoadWorldPreparation)restored).RestoreSnapshot(snapshot);
        using var fluid = live.CreateEntityQuery(typeof(FluidConfig));
        var state = live.GetComponentObject<FluidNetworkWorldState>(fluid.GetSingletonEntity());
        Assert.AreEqual(9e38, state.Topology.NetworkByBuilding[At<FluidBuilding>(live, a)].Capacity, 1e24);
    }

    [UnityTest]
    public IEnumerator UndergroundPipeRespectsFluidCollisionAndFullNetworkSpan()
    {
        using var original = Prepare();
        yield return WaitUntilReady(original);
        var world = BeginUndergroundScenario(original);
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

    private static void ResumeTunnelWorld(World world)
    {
        using var gate = world.EntityManager.CreateEntityQuery(typeof(GameSessionStartPending));
        world.EntityManager.DestroyEntity(gate.GetSingletonEntity());
    }

    private static void CheckDemolitionMarks(EntityManager em, params Entity[] expected)
    {
        var records = new List<WorldTaskVisualRecord>();
        WorldTaskVisualView.ReadRecords(em, records);
        records.RemoveAll(row => row.Kind != WorldTaskVisualKindEnum.Demolition);
        CollectionAssert.AreEquivalent(expected, records.ConvertAll(row => row.Target));
    }

    [UnityTest]
    public IEnumerator UndergroundDisabledBeltRecoversAfterSaveAndCanSaveDuringPickup()
    {
        using var original = Prepare();
        yield return WaitUntilReady(original);
        var source = BeginUndergroundScenario(original);
        var manager = source.EntityManager;
        int2 a = new(6,0), b = new(10,0);
        PlaceTunnel(manager, UndergroundBeltId, a, b);
        Tick(source);
        DeliverTunnelIron(manager, a);
        DeliverTunnelIron(manager, b);
        Tick(source);
        var entrance = At<BeltComponent>(manager, a);
        SpawnBeltItem(manager, a, 0.5f);
        RunDroneTicksUntil(source, () => manager.GetBuffer<UndergroundBeltCargo>(entrance).Length == 1);
        manager.AddComponent<Disabled>(entrance);
        using var loading = Prepare();
        yield return WaitUntilReady(loading);
        ((GameLoadWorldPreparation)loading).RestoreSnapshot(TunnelRoundTrip(manager));
        var restored = PreparedWorld(loading);
        var em = restored.EntityManager;
        ResumeTunnelWorld(restored);
        var exit = At<BeltComponent>(em, b);
        entrance = em.GetComponentData<UndergroundEndpoint>(exit).Partner;
        double distance = em.GetBuffer<UndergroundBeltCargo>(entrance)[0].Distance;
        Tick(restored);
        Assert.AreEqual(distance, em.GetBuffer<UndergroundBeltCargo>(entrance)[0].Distance);
        BuildingToolWorld.RequestBuildingRemoval(em, a, a);
        RunDroneTicksUntil(restored, () => em.GetBuffer<UndergroundBeltCargo>(entrance).Length == 0);
        CheckDemolitionMarks(em, entrance, exit);
        using var pending = Prepare();
        yield return WaitUntilReady(pending);
        ((GameLoadWorldPreparation)pending).RestoreSnapshot(TunnelRoundTrip(em));
        var final = PreparedWorld(pending);
        var loaded = final.EntityManager;
        ResumeTunnelWorld(final);
        exit = At<BeltComponent>(loaded, b);
        entrance = loaded.GetComponentData<UndergroundEndpoint>(exit).Partner;
        DroneTaskRequestUtility.SubmitCancel(loaded, loaded.GetComponentData<PendingBuildingDemolition>(entrance).Task);
        RunDroneTicksUntil(final, () => !loaded.HasComponent<PendingBuildingDemolition>(entrance));
        CheckDemolitionMarks(loaded);
        Assert.AreEqual(1, TunnelRoundTrip(loaded).Underground.Count);
        BuildingToolWorld.RequestBuildingRemoval(loaded, a, b);
        var main = ReadSingleton<GameBootstrapState>(loaded).MainFacility;
        int before = CountCargoTypeInStorage(loaded, main, ItemTypeEnum.Iron);
        CreateWorker(final, new float3(6.5f, 0.5f, 0));
        RunDroneTicksUntil(final, () => !loaded.Exists(exit));
        Assert.IsFalse(loaded.Exists(entrance));
        RunDroneTicksUntil(final, () => CountCargoTypeInStorage(loaded, main, ItemTypeEnum.Iron) == before + 3);
        CheckDemolitionMarks(loaded);
        AssertNoDroneSaveViolation(final);
    }

    [UnityTest]
    public IEnumerator UndergroundDisabledPipeKeepsVolumeAndRouteAcrossReload()
    {
        using var original = Prepare();
        yield return WaitUntilReady(original);
        var source = BeginUndergroundScenario(original);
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
        using var loading = Prepare();
        yield return WaitUntilReady(loading);
        ((GameLoadWorldPreparation)loading).RestoreSnapshot(TunnelRoundTrip(manager));
        var restored = PreparedWorld(loading);
        var em = restored.EntityManager;
        ResumeTunnelWorld(restored);
        entrance = At<FluidBuilding>(em, a);
        exit = em.GetComponentData<UndergroundEndpoint>(entrance).Partner;
        Assert.AreEqual(12, Network(em, exit).Amount);
        Assert.AreEqual(2, Network(em, At<FluidBuilding>(em, left)).Amount);
        Assert.AreEqual(2, Network(em, At<FluidBuilding>(em, right)).Amount);
        em.AddComponent<Disabled>(entrance);
        Tick(restored);
        BuildingPlacementRequestUtility.Submit(em, new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing),
            new[] { new PlacementRequestCandidateElement(TestBuildingIds.Belt, new int2(1), a) });
        PlaceTunnel(em, UndergroundBeltId, new int2(21,20), new int2(24,20));
        Tick(restored);
        using var sites = em.CreateEntityQuery(typeof(ConstructionSite));
        Assert.AreEqual(0, sites.CalculateEntityCount());
        Assert.AreEqual(1, TunnelRoundTrip(em).Underground.Count);
        em.RemoveComponent<Disabled>(entrance);
        em.RemoveComponent<Disabled>(exit);
        Tick(restored);
        Assert.AreEqual(16, Network(em, entrance).Amount);
        em.AddComponent<Disabled>(entrance);
        em.AddComponent<Disabled>(exit);
        Tick(restored);
        BuildingToolWorld.RequestBuildingRemoval(em, b, b);
        RunDroneTicksUntil(restored, () => em.HasComponent<PendingBuildingDemolition>(entrance) &&
            em.GetComponentData<PendingBuildingDemolition>(entrance).Task != Entity.Null);
        CheckDemolitionMarks(em, entrance, exit);
        DroneTaskRequestUtility.SubmitCancel(em, em.GetComponentData<PendingBuildingDemolition>(entrance).Task);
        RunDroneTicksUntil(restored, () => !em.HasComponent<PendingBuildingDemolition>(entrance));
        CheckDemolitionMarks(em);
        Assert.IsTrue(em.Exists(exit));
    }

    [UnityTest]
    public IEnumerator UndergroundInactiveExitKeepsHeadOnSurfaceSpacingAcrossReload()
    {
        using var original = Prepare();
        yield return WaitUntilReady(original);
        var world = BeginUndergroundScenario(original);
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
        AssertNoDroneSaveViolation(world);
        SpawnBeltItem(em, c, 0.375f, DirectionEnum.Left);
        SpawnBeltItem(em, c, 0.625f, DirectionEnum.Left);
        var snapshot = TunnelRoundTrip(em);
        using var preparation = Prepare();
        yield return WaitUntilReady(preparation);
        ((GameLoadWorldPreparation)preparation).RestoreSnapshot(snapshot);
        var restored = PreparedWorld(preparation);
        ResumeTunnelWorld(restored);
        var loaded = restored.EntityManager;
        Assert.AreEqual(front, loaded.GetComponentData<BeltMovementState>(At<ItemIdentity>(loaded, b)).Progress);
        Assert.That(Gap(loaded), Is.EqualTo(GameConstants.ItemSpacing).Within(GameConstants.AlignmentEpsilon));
        var positions = SurfacePositions(loaded);
        Assert.AreEqual(3, positions.Count);
        for (int i = 1; i < positions.Count; i++)
        {
            Assert.That(positions[i] - positions[i - 1], Is.EqualTo(GameConstants.ItemSpacing).Within(GameConstants.AlignmentEpsilon + 0.00001f));
        }
        var mate = loaded.GetComponentData<UndergroundEndpoint>(At<BeltComponent>(loaded, a)).Partner;
        loaded.RemoveComponent<Disabled>(mate);
        for (int i = 0; i < 8; i++) Tick(restored);
        Assert.That(Gap(loaded), Is.GreaterThanOrEqualTo(GameConstants.ItemSpacing - GameConstants.AlignmentEpsilon));
        loaded.AddComponent<Disabled>(mate);
        void Redirect(DirectionEnum exitDirection) => BuildingPlacementRequestUtility.Submit(loaded,
            new BuildingPlacementRequest(PlacementFlags.StrictAllOrNothing),
            new[] { new PlacementRequestCandidateElement(TestBuildingIds.Belt, new int2(1), c, exitDirection) });
        Redirect(DirectionEnum.Up);
        for (int i = 0; i < 4; i++) Tick(restored);
        var belt = At<BeltComponent>(loaded, c);
        Assert.AreEqual(DirectionEnum.Up, loaded.GetComponentData<Direction>(belt).dir);
        Redirect(DirectionEnum.Left);
        Tick(restored);
        Assert.AreEqual(DirectionEnum.Up, loaded.GetComponentData<Direction>(belt).dir, "비활성 출구와의 간격을 침범하는 회전은 거부해야 합니다.");
        AssertNoDroneSaveViolation(restored);
    }

    [Test]
    public void UndergroundParkedExitRequiresSpacingOnItsPhysicalEntryLane()
    {
        int2 exit = new(0, 0), next = new(1, 0);
        var cells = new SavedBeltPathCells(new Dictionary<int2, DirectionEnum> { [exit] = DirectionEnum.Right, [next] = DirectionEnum.Right },
            null, ports: new Dictionary<int2, UndergroundBeltPort> { [exit] = UndergroundBeltPort.Exit }, inactiveEnds: new HashSet<int2> { exit });
        var nextItem = new SavedWorldItem { Cell = new[] { 1, 0 }, BeltProgress = 0.1f, Direction = DirectionEnum.Right };
        var items = new List<SavedWorldItem> { new() { Cell = new[] { 0, 0 }, BeltProgress = 1f }, nextItem };
        Assert.Throws<InvalidDataException>(() => GameWorldSnapshot.ValidateBeltSpacing(cells, items));
        nextItem.BeltProgress = GameConstants.ItemSpacing;
        Assert.DoesNotThrow(() => GameWorldSnapshot.ValidateBeltSpacing(cells, items));
    }

    [UnityTest]
    public IEnumerator UndergroundInvalidParkedQueuePreservesSlotAndActiveWorld()
    {
        string root = DroneSaveDirectory();
        var previous = World.DefaultGameObjectInjectionWorld;
        var previousLoop = UnityEngine.LowLevel.PlayerLoop.GetCurrentPlayerLoop();
        try
        {
            using var original = Prepare();
            yield return WaitUntilReady(original);
            var world = BeginUndergroundScenario(original);
            var em = world.EntityManager;
            int2 inletA = new(4,20), left = new(8,20), middle = new(9,20), right = new(10,20), inletB = new(15,20);
            PlaceTunnel(em, UndergroundBeltId, inletA, left);
            PlaceTunnel(em, UndergroundBeltId, inletB, right);
            SpawnBuilding(em, TestBuildingIds.Belt, middle, DirectionEnum.Left);
            Tick(world);
            foreach (var cell in new[] { inletA, left, right, inletB })
            {
                DeliverTunnelIron(em, cell);
            }
            Tick(world);
            em.AddComponent<Disabled>(At<BeltComponent>(em, left));
            em.AddComponent<Disabled>(At<BeltComponent>(em, right));
            Tick(world);
            SpawnBeltItem(em, left, 1f);
            SpawnBeltItem(em, right, 0.6f);
            for (int i = 0; i < 4; i++)
            {
                SpawnBeltItem(em, middle, i * 0.25f);
            }
            var overlapping = TunnelRoundTrip(em);
            foreach (var item in overlapping.WorldItems)
            {
                if (!item.BeltProgress.HasValue || item.Cell[1] != middle.y)
                {
                    continue;
                }
                if (item.Cell[0] == middle.x)
                {
                    item.BeltProgress += 0.25f;
                    item.Direction = DirectionEnum.Left;
                }
                if (item.Cell[0] == right.x)
                {
                    item.BeltProgress = 0.999f;
                }
            }
            string directory = Path.Combine(root, GameSaveSlot.DirectoryName);
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, GameSaveSlot.PrimaryName);
            using (var file = File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                GameSaveContainer.Write(file, overlapping, DateTimeOffset.UnixEpoch);
            }
            var before = File.ReadAllBytes(path);
            var slot = new GameSaveSlot(root);
            var read = slot.ReadWorldAsync();
            while (!read.IsCompleted)
            {
                yield return null;
            }
            Assert.AreEqual(GameSaveStatusEnum.Success, read.Result.Status);
            using var candidate = Prepare();
            yield return WaitUntilReady(candidate);
            World.DefaultGameObjectInjectionWorld = world;
            var error = Assert.Throws<InvalidDataException>(() =>
            {
                using var unexpected = ((GameLoadWorldPreparation)candidate).RestoreAndActivate(read.Result.Snapshot, world);
            });
            StringAssert.Contains("간격", error.Message);
            Assert.AreSame(world, World.DefaultGameObjectInjectionWorld);
            Assert.AreEqual(2, TunnelRoundTrip(world.EntityManager).Underground.Count);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        }
        finally
        {
            UnityEngine.LowLevel.PlayerLoop.SetPlayerLoop(previousLoop);
            World.DefaultGameObjectInjectionWorld = previous;
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
