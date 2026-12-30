using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Entities;
using PlanetMiner.Tests;
using Unity.Mathematics;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class SessionAAuditTests
{
    private string _root;
    private string _mods;

    [SetUp]
    public void Prepare()
    {
        _root = Path.GetFullPath(Path.Combine("TestResults", "SessionA", Guid.NewGuid().ToString("N")));
        _mods = Directory.CreateDirectory(Path.Combine(_root, "Mods")).FullName;
    }

    [TearDown]
    public void Clean()
    {
        if (_root != null && Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    [Test]
    public void RecordDefaultWorldOrder()
    {
        using var world = new World("Audit registration", WorldFlags.Game);
        var types = DefaultWorldInitialization.GetAllSystemTypeIndices(WorldSystemFilterFlags.Default);
        DefaultWorldInitialization.AddSystemsToRootLevelSystemGroups(world, types);
        world.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Enabled = false;
        var rows = new List<string>();
        Visit(world.GetExistingSystemManaged<InitializationSystemGroup>());
        Visit(world.GetExistingSystemManaged<SimulationSystemGroup>());
        Visit(world.GetExistingSystemManaged<PresentationSystemGroup>());
        File.WriteAllLines(Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), "order.tsv"), rows);
        Assert.AreEqual(rows.Count, rows.Distinct().Count());
        Assert.IsTrue(rows.Contains("SimulationSystemGroup\tGameSimulationGroup"));

        void Visit(ComponentSystemGroup group)
        {
            group.SortSystems();
            using var children = group.GetAllSystems();
            foreach (var handle in children)
            {
                Type type = TypeManager.GetSystemType(world.Unmanaged.GetSystemTypeIndex(handle));
                if (type.Assembly == typeof(GameSimulationGroup).Assembly)
                {
                    rows.Add(group.GetType().Name + "\t" + type.Name);
                }
                if (typeof(ComponentSystemGroup).IsAssignableFrom(type))
                {
                    Visit((ComponentSystemGroup)world.GetExistingSystemManaged(type));
                }
            }
        }
    }

    [UnityTest]
    public IEnumerator PackStationsAllowIndependentFeatures()
    {
        var pack = JObject.Parse(File.ReadAllText("Examples/Mods/automation/manifest.json"));
        var buildings = new JArray();
        for (int i = 0; i < 2; i++)
        {
            var building = (JObject)pack["buildings"][0].DeepClone();
            building.Remove("behavior");
            building["id"] = "automation:building/station" + i;
            var features = new JObject
            {
                ["droneStation"] = new JObject { ["droneSlots"] = 1, ["rangeInChunks"] = 1 }
            };
            if (i == 0)
            {
                features["droneCharging"] = new JObject();
            }
            else
            {
                features["itemStorage"] = new JObject { ["slots"] = 1, ["filterEditable"] = false };
            }
            building["features"] = features;
            buildings.Add(building);
        }
        pack["buildings"] = buildings;
        pack["recipes"] = new JArray();
        pack["researches"] = new JArray();
        var directory = Directory.CreateDirectory(Path.Combine(_mods, "test"));
        File.WriteAllText(Path.Combine(directory.FullName, "manifest.json"), pack.ToString());
        using var world = CreateWorld("Audit station pack");
        var catalog = world.GetExistingSystemManaged<ContentCatalogInitializationSystem>();
        catalog.Initialize(ContentCatalogLoader.ReadResource, _mods);
        Assert.IsNotNull(catalog.Packs, catalog.FailureReason);
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        for (int i = 0; i < 2; i++)
        {
            int id = catalog.Packs.Resolve("automation:building/station" + i, ContentKindEnum.Building);
            SpawnBuilding(manager, id, new int2(50 + i * 3, 50), DirectionEnum.Up);
        }
        Tick(world);
        for (int i = 0; i < 2; i++)
        {
            var station = At<DroneStation>(manager, new int2(50 + i * 3, 50));
            Assert.AreEqual(i == 1, manager.HasComponent<GeneralItemStorage>(station));
            Assert.AreEqual(i == 0, manager.HasBuffer<DroneChargingPreparationElement>(station));
            Assert.AreEqual(1, manager.GetComponentData<DroneStationStorage>(station).DedicatedSlotCount);
        }
        AssertWorldIsValid(world);
    }

    [UnityTest]
    public IEnumerator CompletedTickAndRepeatedRestoresPreserveStockAndGeneratedChunks()
    {
        using var world = CreateWorld("Audit snapshot");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var cell = new int2(50, 50);
        SpawnBuilding(manager, 11000012, cell, DirectionEnum.Up);
        using var queue = manager.CreateEntityQuery(typeof(ChunkLoadRequestQueue));
        var requests = manager.GetBuffer<ChunkLoadRequestElement>(queue.GetSingletonEntity());
        for (int i = 0; i < 32; i++)
        {
            requests.Add(new ChunkLoadRequestElement(new int2(-7, 8)));
        }
        GameWorldSnapshot captured = null;
        var simulation = world.GetExistingSystemManaged<GameSimulationGroup>();
        void Capture(EntityManager current) => captured = GameWorldCapture.Capture(current);
        simulation.TickCompleted += Capture;
        try
        {
            Tick(world);
        }
        finally
        {
            simulation.TickCompleted -= Capture;
        }
        Assert.IsNotNull(captured);
        Assert.AreEqual(1, captured.World.GeneratedChunks.Count(c => c[0] == -7 && c[1] == 8));
        Assert.IsFalse(captured.World.PendingChunks.Any(c => c[0] == -7 && c[1] == 8));
        var network = ReadFluidNetwork(manager, At<FluidBuilding>(manager, cell));
        network.FluidId = 16000001;
        network.Amount = 1.25;
        Tick(world);
        var snapshot = GameWorldCapture.Capture(manager);
        Assert.AreEqual(1.25, snapshot.Fluids.Networks.Single().Amount);
        string[] ResourcesIn(SavedWorld state) => state.ResourceNodes
            .Select(r => $"{r.Cell[0]}/{r.Cell[1]}/{r.ItemId}/{r.RemainingAmount}").ToArray();
        var resources = ResourcesIn(snapshot.World);
        var chunks = snapshot.World.GeneratedChunks.Select(c => (c[0], c[1])).ToArray();
        var slot = new GameSaveSlot(_root);
        for (int cycle = 0; cycle < 3; cycle++)
        {
            Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
            var result = slot.ReadWorldAsync().GetAwaiter().GetResult();
            Assert.AreEqual(GameSaveStatusEnum.Success, result.Status);
            yield return VerifyRestoredWorld(world, result.Snapshot, _mods, restored =>
            {
                for (int step = 0; step < 60; step++)
                {
                    Tick(restored);
                }
                snapshot = GameWorldCapture.Capture(restored.EntityManager);
                Assert.AreEqual(1.25, snapshot.Fluids.Networks.Single().Amount);
                CollectionAssert.AreEquivalent(resources, ResourcesIn(snapshot.World));
                CollectionAssert.AreEquivalent(chunks, snapshot.World.GeneratedChunks.Select(c => (c[0], c[1])).ToArray());
                Assert.AreEqual(1, snapshot.World.GeneratedChunks.Count(c => c[0] == -7 && c[1] == 8));
            });
        }
    }

    [UnityTest]
    public IEnumerator InvalidStationClaimCannotDependOnDebugValidator()
    {
        using var world = CreateWorld("Orphaned relocation claim");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        Entity station = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        manager.GetBuffer<DroneStationReservedSlotElement>(station).Add(
            new DroneStationReservedSlotElement { SlotIndex = int.MaxValue, MemberIndex = 0 });
        var slot = new GameSaveSlot(_root);
        var snapshot = GameWorldCapture.Capture(manager);
        Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        var guid = new Unity.Entities.Hash128(UnityEditor.AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
        foreach (bool diagnostics in new[] { true, false })
        {
            using var candidate = new GameLoadWorldPreparation(guid, _mods);
            double deadline = UnityEngine.Time.realtimeSinceStartupAsDouble + 45;
            while (!candidate.IsReady)
            {
                candidate.AdvanceInitialization();
                Assert.IsFalse(candidate.HasFailed);
                Assert.Less(UnityEngine.Time.realtimeSinceStartupAsDouble, deadline);
                yield return null;
            }
            var field = typeof(GameLoadWorldPreparation).GetField("_world",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var game = (World)field.GetValue(candidate);
            var validator = game.GetExistingSystemManaged<WorldInvariantValidationSystem>();
            validator.SetLogDirectory(Path.Combine(Environment.GetEnvironmentVariable("SESSION_A_RESULTS"), "claims"));
            validator.Enabled = diagnostics;
            Assert.Throws<InvalidDataException>(() => candidate.RestoreSnapshot(read.Snapshot),
                $"Invalid station claim passed restore with diagnostics={diagnostics}");
        }
    }

    [UnityTest]
    public IEnumerator SessionARejectMissingFluidRecord()
    {
        using var world = CreateWorld("Missing fluid record");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var cell = new int2(50, 50);
        SpawnBuilding(manager, 11000012, cell, DirectionEnum.Up);
        Tick(world);
        var network = ReadFluidNetwork(manager, At<FluidBuilding>(manager, cell));
        network.FluidId = 16000001;
        network.Amount = 1.25;
        var snapshot = GameWorldCapture.Capture(manager);
        Assert.AreEqual(1.25, snapshot.Fluids.Networks.Single().Amount);
        // 정상 컨테이너로 인코딩한 논리적 누락과 전송 중 바이트 손상을 구분한다.
        snapshot.Fluids = null;
        var slot = new GameSaveSlot(_root);
        var status = slot.WriteAsync(snapshot).GetAwaiter().GetResult();
        if (status == GameSaveStatusEnum.Corrupt)
        {
            yield break;
        }
        Assert.AreEqual(GameSaveStatusEnum.Success, status);
        var read = slot.ReadWorldAsync().GetAwaiter().GetResult();
        Assert.AreEqual(GameSaveStatusEnum.Success, read.Status);
        var guid = new Unity.Entities.Hash128(UnityEditor.AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
        using var candidate = new GameLoadWorldPreparation(guid, _mods);
        double deadline = UnityEngine.Time.realtimeSinceStartupAsDouble + 45;
        while (!candidate.IsReady)
        {
            candidate.AdvanceInitialization();
            Assert.IsFalse(candidate.HasFailed);
            Assert.Less(UnityEngine.Time.realtimeSinceStartupAsDouble, deadline);
            yield return null;
        }
        var previous = World.DefaultGameObjectInjectionWorld;
        var loop = UnityEngine.LowLevel.PlayerLoop.GetCurrentPlayerLoop();
        World restored = null;
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            try
            {
                restored = candidate.RestoreAndActivate(read.Snapshot, world);
            }
            catch (InvalidDataException)
            {
                Assert.AreSame(world, World.DefaultGameObjectInjectionWorld);
                yield break;
            }
            var current = restored.EntityManager;
            AssertWorldIsValid(restored);
            double observed = ReadFluidNetwork(current, At<FluidBuilding>(current, cell)).Amount;
            Assert.Fail("Accepted incomplete fluid section. Source 1.25, restored " + observed);
        }
        finally
        {
            UnityEngine.LowLevel.PlayerLoop.SetPlayerLoop(loop);
            World.DefaultGameObjectInjectionWorld = previous;
            restored?.Dispose();
        }
    }
}

public partial class DroneStationDemolitionTests
{
    [TestCase(true, true)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    public void SessionARelocationDestination(bool generalStorage, bool charging)
    {
        Entity source = Station(int2.zero, 2);
        Entity destination = Station(new int2(10, 0), generalStorage ? 2 : 1);
        if (!generalStorage)
        {
            _entityManager.RemoveComponent<GeneralItemStorage>(destination);
        }
        if (!charging)
        {
            _entityManager.RemoveComponent<DroneChargingPreparationElement>(destination);
        }
        AddStationDrone(source);
        Entity root = Demolish(source);
        for (int i = 0; i < 90 && _entityManager.Exists(source); i++)
        {
            Tick(10f);
            if (i == 0 || i == 29 || i == 89)
            {
                var member = Member(root);
                TestContext.Out.WriteLine($"Step {i + 1}, stage {member.Stage}, reserved " +
                    _entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).Length +
                    ", docked " + _entityManager.GetBuffer<DockedDroneElement>(destination).Length);
            }
            if (_entityManager.GetBuffer<StorageSlotElement>(destination, true)[generalStorage ? 1 : 0].Quantity == 1)
            {
                Assert.AreEqual(0, _entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).Length);
                Assert.AreEqual(1, TotalDroneUnits());
                return;
            }
        }
        var last = Member(root);
        Assert.Fail($"Unsettled after 90 ticks. Stage {last.Stage}, departure {last.DepartureCommitted}, " +
            $"reserved {_entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).Length}, " +
            $"docked {_entityManager.GetBuffer<DockedDroneElement>(destination).Length}");
    }
}
