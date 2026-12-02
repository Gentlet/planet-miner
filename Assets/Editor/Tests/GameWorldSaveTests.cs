using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEditor;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

public sealed partial class GameWorldSaveTests
{
    private static readonly Assembly Runtime = typeof(GameSaveSlot).Assembly;

    [UnityTest]
    public IEnumerator SameCellBeltItemsRejectOverlappingProgressOnCaptureAndRestore()
    {
        using var source = Prepare();
        yield return WaitUntilReady(source);
        var world = BeginDroneScenario(source);
        var manager = world.EntityManager;
        var cell = new int2(9, 8);
        const float progress = 0.5f;
        SpawnBuilding(manager, TestBuildingIds.Belt, cell, DirectionEnum.Right);
        Tick(world);

        SpawnBeltItem(manager, cell, progress, DirectionEnum.Right);
        var firstItem = At<BeltMovementState>(manager, cell);
        SpawnBeltItem(manager, cell, progress, DirectionEnum.Right);
        var captureError = Assert.Throws<InvalidDataException>(() => GameWorldCapture.Capture(manager));
        StringAssert.Contains("같은 벨트 칸의 아이템 간격", captureError.Message);

        manager.SetComponentData(firstItem, new BeltMovementState(progress + GameConstants.ItemSpacing, DirectionEnum.Right));
        var snapshot = GameWorldCapture.Capture(manager);
        using (var valid = Prepare())
        {
            yield return WaitUntilReady(valid);
            ((GameLoadWorldPreparation)valid).RestoreSnapshot(snapshot);
        }

        var beltItems = snapshot.WorldItems.FindAll(item =>
            item.BeltProgress.HasValue && GameWorldSnapshot.ReadCell(item.Cell).Equals(cell));
        Assert.AreEqual(2, beltItems.Count);
        beltItems[1].BeltProgress = beltItems[0].BeltProgress;
        using var invalid = Prepare();
        yield return WaitUntilReady(invalid);
        var restoreError = Assert.Throws<InvalidDataException>(() =>
            ((GameLoadWorldPreparation)invalid).RestoreSnapshot(snapshot));
        StringAssert.Contains("같은 벨트 칸의 아이템 간격", restoreError.Message);
    }

    [UnityTest]
    public IEnumerator WorkingBeltRedirectRespectsNewEntryAndEveryAcceptedSaveRestores()
    {
        string root = DroneSaveDirectory();
        try
        {
            using var original = Prepare();
            yield return WaitUntilReady(original);
            World world = BeginDroneScenario(original);
            var manager = world.EntityManager;
            var turn = new int2(9, 8);
            var destination = new int2(9, 9);
            foreach (var cell in new[] { turn, destination })
            {
                SpawnBuilding(manager, TestBuildingIds.Belt, cell, DirectionEnum.Right);
            }
            void Step()
            {
                world.SetTime(new Unity.Core.TimeData(world.Time.ElapsedTime + 0.01, 0.01f));
                world.GetExistingSystemManaged<GameSimulationGroup>().Update();
                manager.CompleteAllTrackedJobs();
            }
            Step();
            SpawnBeltItem(manager, turn);
            Entity first = At<ItemIdentity>(manager, turn);
            for (int i = 0; i < 90 && manager.GetComponentData<BeltMovementState>(first).Progress < 0.99f; i++) Step();
            SpawnBeltItem(manager, destination, progress: 0.01f);
            Step();
            var belt = At<BeltComponent>(manager, turn);
            var request = new[] { new PlacementRequestCandidateElement(manager.GetComponentData<BuildingIdentity>(belt).BuildingId,
                new int2(1, 1), turn, DirectionEnum.Up) };
            var preview = new List<BuildingToolPreviewItem>();
            Assert.IsFalse(BuildingToolWorld.Preview(manager, request, preview));
            Assert.AreEqual(PlacementValidationCode.InsufficientBeltSpacing, preview[0].Validation.Code);
            manager.SetComponentData(belt, new Direction(DirectionEnum.Up));
            StringAssert.Contains("간격", Assert.Throws<InvalidDataException>(() => GameWorldCapture.Capture(manager)).Message);
            manager.SetComponentData(belt, new Direction(DirectionEnum.Right));
            BuildingPlacementRequestUtility.Submit(manager, new BuildingPlacementRequest(), request);
            Step();
            Assert.AreEqual(DirectionEnum.Right, manager.GetComponentData<Direction>(belt).dir);

            var slot = new GameSaveSlot(root);
            foreach (var expectedDirection in new[] { DirectionEnum.Right, DirectionEnum.Up })
            {
                if (expectedDirection == DirectionEnum.Up)
                {
                    for (int i = 0; i < 12; i++) Step();
                    Assert.IsTrue(BuildingToolWorld.Preview(manager, request, preview));
                    BuildingPlacementRequestUtility.Submit(manager, new BuildingPlacementRequest(), request);
                    Step();
                }
                Assert.AreEqual(expectedDirection, manager.GetComponentData<Direction>(belt).dir);
                var write = slot.WriteAsync(GameWorldCapture.Capture(manager));
                while (!write.IsCompleted) yield return null;
                Assert.AreEqual(GameSaveStatusEnum.Success, write.Result);
                var read = slot.ReadWorldAsync();
                while (!read.IsCompleted) yield return null;
                using var candidate = Prepare();
                yield return WaitUntilReady(candidate);
                ((GameLoadWorldPreparation)candidate).RestoreSnapshot(read.Result.Snapshot);
            }
            Assert.AreEqual(0, world.GetExistingSystemManaged<WorldInvariantValidationSystem>().TotalViolationCount);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [UnityTest]
    public IEnumerator SaveButtonCapturesExactlyOnceAcrossHudReactivation()
    {
        string directory = DroneSaveDirectory();
        var slot = new GameSaveSlot(directory);
        World previous = World.DefaultGameObjectInjectionWorld;
        using var original = Prepare();
        yield return WaitUntilReady(original);
        World source = BeginDroneScenario(original);
        var host = new GameObject("Session HUD");
        var sceneReference = new GameObject("Prefab scene reference");
        sceneReference.SetActive(false);
        var view = host.AddComponent<GameSessionStartView>();
        var type = typeof(GameSessionStartView);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var enable = type.GetMethod("OnEnable", flags);
        var disable = type.GetMethod("OnDisable", flags);
        try
        {
            World.DefaultGameObjectInjectionWorld = source;
            type.GetField("_panelSettings", flags).SetValue(view,
                AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/UI Toolkit/V2HudPanelSettings.asset"));
            type.GetField("_prefabSubScene", flags).SetValue(view, sceneReference.AddComponent<Unity.Scenes.SubScene>());
            type.GetField("_slot", flags).SetValue(view, slot);
            enable.Invoke(view, null);
            string path = Path.Combine(directory, "Saves", GameSaveSlot.PrimaryName);
            var seed = WriteCurrentWorld(slot, source.EntityManager);
            while (!seed.IsCompleted) yield return null;
            Assert.AreEqual(GameSaveStatusEnum.Success, seed.GetAwaiter().GetResult());
            foreach (bool captureWhileHidden in new[] { false, true })
            {
                ulong beforeTick = ReadSingleton<BuildingPlacementReceiptSequence>(source.EntityManager).CurrentTick;
                var hud = host.GetComponentInChildren<UIDocument>().rootVisualElement;
                var save = hud.Q<Button>("save-game");
                typeof(Clickable).GetMethod("SimulateSingleClick", flags | BindingFlags.Public)
                    .Invoke(save.clickable, new object[] { null, 0 });
                Assert.IsFalse(hud.Q<Button>("quit-game").enabledSelf);
                disable.Invoke(view, null);
                if (captureWhileHidden) TickDroneWorld(source);
                enable.Invoke(view, null);
                hud = host.GetComponentInChildren<UIDocument>().rootVisualElement;
                Assert.IsFalse(hud.Q<Button>("save-game").enabledSelf);
                Assert.IsFalse(hud.Q<Button>("quit-game").enabledSelf);
                if (!captureWhileHidden) TickDroneWorld(source);
                ulong capturedTick = ReadSingleton<BuildingPlacementReceiptSequence>(source.EntityManager).CurrentTick;
                TickDroneWorld(source);
                var writing = (Task<GameSaveStatusEnum>)type.GetField("_writeTask", flags).GetValue(view);
                Assert.IsNotNull(writing);
                while (!writing.IsCompleted) yield return null;
                type.GetMethod("Update", flags).Invoke(view, null);
                Assert.AreEqual("슬롯 01에 저장했습니다.", hud.Q<Label>("save-status").text);
                Assert.IsTrue(hud.Q<Button>("save-game").enabledSelf);
                Assert.IsTrue(hud.Q<Button>("quit-game").enabledSelf);
                Assert.Greater(capturedTick, beforeTick);
                using (var input = File.OpenRead(path))
                {
                    Assert.AreEqual(capturedTick, GameSaveContainer.Read(input, out _, out _).World.PlacementTick);
                }
                Assert.IsFalse(File.Exists(path + ".bak"));
            }
        }
        finally
        {
            disable.Invoke(view, null);
            UnityEngine.Object.DestroyImmediate(host);
            UnityEngine.Object.DestroyImmediate(sceneReference);
            World.DefaultGameObjectInjectionWorld = previous;
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [UnityTest]
    public IEnumerator SavedWorldRestartsFromPublishedChunksWithWarehouseRoutingAndMovingItem()
    {
        string directory = Path.Combine(Path.GetTempPath(), "PlanetMinerWorldSave-" + Guid.NewGuid().ToString("N"));
        World previous = World.DefaultGameObjectInjectionWorld;
        PlayerLoopSystem originalLoop = PlayerLoop.GetCurrentPlayerLoop();
        World loaded = null;
        try
        {
            using var sourcePreparation = Prepare();
            yield return WaitUntilReady(sourcePreparation);
            World source = PreparedWorld(sourcePreparation);
            var manager = source.EntityManager;
            using (var gate = manager.CreateEntityQuery(typeof(GameSessionStartPending)))
            {
                manager.DestroyEntity(gate.GetSingletonEntity());
            }
            Invoke(sourcePreparation, "AdvanceInitialization");
            Tick(source);

            ConfigureMixedFuelStation(manager);
            var generatorPosition = new int2(11, 3);
            var warehousePosition = new int2(7, 3);
            var beltPosition = new int2(8, 8);
            var splitterPosition = new int2(8, 9);
            SpawnBuilding(manager, TestBuildingIds.Storage, warehousePosition, DirectionEnum.Up);
            SpawnBuilding(manager, TestBuildingIds.CoalGenerator, generatorPosition, DirectionEnum.Up);
            SpawnBuilding(manager, TestBuildingIds.Belt, beltPosition, DirectionEnum.Up);
            SpawnBuilding(manager, TestBuildingIds.Splitter, splitterPosition, DirectionEnum.Right);
            Tick(source);

            Entity warehouse = At<Storage>(manager, warehousePosition);
            Entity belt = At<BeltComponent>(manager, beltPosition);
            Entity splitter = At<SplitterRoutingState>(manager, splitterPosition);
            var filter = new StorageFilter(StorageFilterMode.Blacklist);
            filter.Mask.Set((byte)ItemTypeEnum.Coal, true);
            manager.SetComponentData(warehouse, filter);
            var warehouseSlots = manager.GetBuffer<StorageSlotElement>(warehouse);
            warehouseSlots[1] = new StorageSlotElement(ItemTypeEnum.Iron, 7);
            Entity generator = At<FuelEnergyState>(manager, generatorPosition);
            var fuel = manager.GetBuffer<StorageSlotElement>(generator);
            fuel[0] = new StorageSlotElement(ItemTypeEnum.Coal, 4);
            fuel[4] = new StorageSlotElement(ItemTypeEnum.Stone, 2);
            fuel[5] = new StorageSlotElement(ItemTypeEnum.Coal, 3);
            manager.SetComponentData(generator, new FuelEnergyState { RemainingEnergy = 27f, ActiveFuelCapacity = 600f });
            CreateWorker(source, new float3(generatorPosition.x + 0.5f, generatorPosition.y + 0.5f, 0f));
            using (var workers = manager.CreateEntityQuery(typeof(DroneWorker)))
            {
                Entity worker = workers.GetSingletonEntity();
                DroneStationRequestUtility.Submit(manager, worker, generator, DroneStationOperation.Dock);
                RunDroneTicksUntil(source, () => manager.HasComponent<DroneDocked>(worker));
            }
            manager.SetComponentData(splitter, new SplitterRoutingState(belt, DirectionEnum.Up, 1));
            PlacementStamp oldStamp = manager.GetComponentData<PlacementStamp>(warehouse);
            SpawnBeltItem(manager, beltPosition);
            Assert.AreEqual("Belt", manager.GetName(belt));
            Assert.AreEqual("Item / Iron", manager.GetName(At<ItemIdentity>(manager, beltPosition)));

            int2 depletedChunk = default;
            int2 preservedCell = default;
            int preservedAmount = 0;
            string preservedResourceName = null;
            using (var resources = manager.CreateEntityQuery(typeof(ResourceNode), typeof(GridPosition)))
            using (var entities = resources.ToEntityArray(Allocator.Temp))
            {
                Assert.Greater(entities.Length, 0);
                depletedChunk = ChunkUtility.ToChunkPosition(manager.GetComponentData<GridPosition>(entities[0]).Value);
                foreach (Entity entity in entities)
                {
                    var cell = manager.GetComponentData<GridPosition>(entity).Value;
                    if (ChunkUtility.ToChunkPosition(cell).Equals(depletedChunk))
                    {
                        manager.DestroyEntity(entity);
                    }
                    else if (preservedAmount == 0)
                    {
                        var node = manager.GetComponentData<ResourceNode>(entity);
                        node.Amount = math.max(1, node.Amount - 1);
                        manager.SetComponentData(entity, node);
                        preservedCell = cell;
                        preservedAmount = node.Amount;
                        preservedResourceName = $"Resource / {node.ResourceType}";
                        Assert.AreEqual(preservedResourceName, manager.GetName(entity));
                    }
                }
            }
            using (var chunks = manager.CreateEntityQuery(typeof(GeneratedChunkTracker)))
            {
                Entity trackerEntity = chunks.GetSingletonEntity();
                var tracker = manager.GetComponentData<GeneratedChunkTracker>(trackerEntity);
                Assert.IsTrue(tracker.Map.Remove(depletedChunk));
                manager.GetBuffer<GeneratedChunkCompletedElement>(trackerEntity).Add(
                    new GeneratedChunkCompletedElement { ChunkCoord = depletedChunk });
            }
            var stillPendingChunk = new int2(4, 0);
            using (var queue = manager.CreateEntityQuery(typeof(ChunkLoadRequestQueue)))
            {
                manager.GetBuffer<ChunkLoadRequestElement>(queue.GetSingletonEntity()).Add(new ChunkLoadRequestElement(stillPendingChunk));
            }

            ulong nextReceipt;
            using (var sequence = manager.CreateEntityQuery(typeof(BuildingPlacementReceiptSequence)))
            {
                nextReceipt = sequence.GetSingleton<BuildingPlacementReceiptSequence>().NextValue;
            }
            object snapshot = Runtime.GetType("GameWorldCapture", true).GetMethod("Capture").Invoke(null, new object[] { manager });
            manager.AddComponent<Disabled>(belt);
            var blocked = Assert.Throws<TargetInvocationException>(() =>
                Runtime.GetType("GameWorldCapture", true).GetMethod("Capture").Invoke(null, new object[] { manager }));
            Assert.IsInstanceOf<InvalidDataException>(blocked.InnerException);
            StringAssert.Contains("벨트 아이템", blocked.InnerException.Message);
            var slot = new GameSaveSlot(directory);
            var writeWorld = typeof(GameSaveSlot).GetMethod("WriteAsync", BindingFlags.Instance | BindingFlags.NonPublic);
            var writing = (Task<GameSaveStatusEnum>)writeWorld.Invoke(slot, new[] { snapshot });
            while (!writing.IsCompleted)
            {
                yield return null;
            }
            Assert.AreEqual(GameSaveStatusEnum.Success, writing.GetAwaiter().GetResult());
            var reading = (Task)typeof(GameSaveSlot).GetMethod("ReadWorldAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(slot, null);
            while (!reading.IsCompleted)
            {
                yield return null;
            }
            reading.GetAwaiter().GetResult();
            object file = reading.GetType().GetProperty("Result").GetValue(reading);
            Assert.AreEqual(GameSaveStatusEnum.Success, file.GetType().GetField("Status").GetValue(file));
            object readSnapshot = file.GetType().GetField("Snapshot").GetValue(file);

            using var load = Prepare();
            yield return WaitUntilReady(load);
            ConfigureMixedFuelStation(PreparedWorld(load).EntityManager);
            loaded = (World)Invoke(load, "RestoreAndActivate", readSnapshot, previous);
            Assert.AreSame(loaded, World.DefaultGameObjectInjectionWorld);
            Assert.IsTrue(ScriptBehaviourUpdateOrder.IsWorldInCurrentPlayerLoop(loaded));
            var restored = loaded.EntityManager;
            Entity restoredWarehouse = At<Storage>(restored, warehousePosition);
            Assert.AreEqual(7, restored.GetBuffer<StorageSlotElement>(restoredWarehouse)[1].Quantity);
            Entity restoredGenerator = At<FuelEnergyState>(restored, generatorPosition);
            var restoredFuel = restored.GetBuffer<StorageSlotElement>(restoredGenerator, true);
            Assert.AreEqual(4, restoredFuel[0].Quantity);
            Assert.AreEqual(2, restoredFuel[4].Quantity);
            Assert.AreEqual(ItemTypeEnum.Stone, restoredFuel[4].ItemType);
            Assert.AreEqual(3, restoredFuel[5].Quantity);
            var docked = restored.GetBuffer<DockedDroneElement>(restoredGenerator, true);
            Assert.AreEqual(1, docked.Length);
            Assert.AreEqual(-1, docked[0].SlotIndex);
            Assert.AreEqual(restoredGenerator, restored.GetComponentData<DroneDocked>(docked[0].Drone).Station);
            Assert.AreEqual(27f, restored.GetComponentData<FuelEnergyState>(restoredGenerator).RemainingEnergy);
            Assert.AreEqual(oldStamp.ReceiptSequence, restored.GetComponentData<PlacementStamp>(restoredWarehouse).ReceiptSequence);
            Assert.IsFalse(restored.GetComponentData<StorageFilter>(restoredWarehouse).IsItemAllowed(ItemTypeEnum.Coal));
            Entity restoredSplitter = At<SplitterRoutingState>(restored, splitterPosition);
            var router = restored.GetComponentData<SplitterRoutingState>(restoredSplitter);
            Assert.AreEqual(At<BeltComponent>(restored, beltPosition), router.InputBelt);
            Assert.AreEqual("Belt", restored.GetName(router.InputBelt));
            Assert.AreEqual(1, router.OutputCursor);
            Assert.AreEqual(DirectionEnum.Up, router.ForwardDirection);
            Assert.AreEqual(DirectionEnum.Right, restored.GetComponentData<Direction>(restoredSplitter).dir);
            var splitterRotation = restored.GetComponentData<LocalTransform>(restoredSplitter).Rotation;
            Assert.Less(math.distance(new float3(1f, 0f, 0f), math.rotate(splitterRotation, new float3(0f, 1f, 0f))), 0.0001f);
            Entity item = At<ItemIdentity>(restored, beltPosition);
            Assert.AreEqual("Item / Iron", restored.GetName(item));
            Assert.IsTrue(restored.IsComponentEnabled<BeltMovementState>(item));
            Assert.AreEqual(0.3f, restored.GetComponentData<BeltMovementState>(item).Progress);
            Assert.AreEqual(DirectionEnum.Up, restored.GetComponentData<Direction>(item).dir);
            Assert.Greater(preservedAmount, 0);
            Entity restoredResource = At<ResourceNode>(restored, preservedCell);
            Assert.AreEqual(preservedAmount, restored.GetComponentData<ResourceNode>(restoredResource).Amount);
            Assert.AreEqual(preservedResourceName, restored.GetName(restoredResource));
            using (var sequence = restored.CreateEntityQuery(typeof(BuildingPlacementReceiptSequence)))
            {
                Assert.AreEqual(nextReceipt, sequence.GetSingleton<BuildingPlacementReceiptSequence>().NextValue);
            }

            using (var queue = restored.CreateEntityQuery(typeof(ChunkLoadRequestQueue)))
            {
                var requests = restored.GetBuffer<ChunkLoadRequestElement>(queue.GetSingletonEntity());
                Assert.AreEqual(1, requests.Length);
                Assert.AreEqual(stillPendingChunk, requests[0].ChunkCoord);
                requests.Add(new ChunkLoadRequestElement(depletedChunk));
            }
            loaded.GetExistingSystemManaged<InitializationSystemGroup>().Update();
            Tick(loaded);
            Assert.AreEqual(0, CountResources(restored, depletedChunk));
            Assert.Greater(restored.GetComponentData<BeltMovementState>(item).Progress, 0.3f);
            Assert.IsFalse(SimulationFailureUtility.HasFatalError(restored));
            Assert.AreEqual(0, loaded.GetExistingSystemManaged<WorldInvariantValidationSystem>().TotalViolationCount);
            using var bootstrap = restored.CreateEntityQuery(typeof(GameBootstrapState));
            Entity main = bootstrap.GetSingleton<GameBootstrapState>().MainFacility;
            int quantity = 0;
            foreach (var stored in restored.GetBuffer<StorageSlotElement>(main, true))
            {
                quantity += stored.Quantity;
            }
            Assert.AreEqual(130, quantity);
        }
        finally
        {
            PlayerLoop.SetPlayerLoop(originalLoop);
            World.DefaultGameObjectInjectionWorld = previous;
            loaded?.Dispose();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static object Invoke(object target, string method, params object[] args) =>
        target.GetType().GetMethod(method).Invoke(target, args);

    private static World PreparedWorld(object preparation) =>
        (World)preparation.GetType().GetField("_world", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(preparation);

    private static IDisposable Prepare()
    {
        var guid = new Unity.Entities.Hash128(AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
        return (IDisposable)Activator.CreateInstance(Runtime.GetType("GameLoadWorldPreparation", true), guid);
    }

    private static IEnumerator WaitUntilReady(IDisposable preparation)
    {
        double deadline = Time.realtimeSinceStartupAsDouble + 45;
        var type = preparation.GetType();
        while (!(bool)type.GetProperty("IsReady").GetValue(preparation))
        {
            Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
            Invoke(preparation, "AdvanceInitialization");
            Assert.IsFalse((bool)type.GetProperty("HasFailed").GetValue(preparation));
            yield return null;
        }
    }

    private static void Tick(World world)
    {
        world.SetTime(new Unity.Core.TimeData(world.Time.ElapsedTime + 0.05, 0.05f));
        world.GetExistingSystemManaged<GameSimulationGroup>().Update();
        world.EntityManager.CompleteAllTrackedJobs();
    }

    private static void ConfigureMixedFuelStation(EntityManager manager)
    {
        using var query = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        var configs = manager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity());
        for (int i = 0; i < configs.Length; i++)
        {
            var config = configs[i];
            if (config.BuildingId != TestBuildingIds.CoalGenerator)
                continue;

            config.ItemStorage.IsPresent = true;
            config.ItemStorage.Slots = 2;
            config.DroneStation = new BuildingDroneStationConfig { IsPresent = true, DroneSlots = 2, RangeInChunks = 1 };
            config.Power.Generation.FuelStorage.Slots = 2;
            config.Power.Generation.FuelStorage.Fuels.Add(new BuildingFuelConfig(ItemTypeEnum.Stone, 20f));
            configs[i] = config;
            return;
        }
        Assert.Fail("Missing generator definition");
    }

    private static void SpawnBuilding(EntityManager manager, int type, int2 position, DirectionEnum direction)
    {
        using var query = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        foreach (var definition in manager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity(), true))
        {
            if (definition.BuildingId == type)
            {
                BuildingPlacementRequestUtility.SubmitSpawn(manager, new SpawnBuildingRequest(definition.BuildingId, position, direction));
                return;
            }
        }
        Assert.Fail("Building definition missing");
    }

    private static void SpawnBeltItem(EntityManager manager, int2 position, float progress = 0.3f, DirectionEnum entry = DirectionEnum.Up)
    {
        using var itemDb = manager.CreateEntityQuery(typeof(ItemPrefabDatabase), typeof(ItemPrefabElement));
        Assert.IsTrue(PrefabLookupUtility.TryGetItemPrefab(manager.GetBuffer<ItemPrefabElement>(itemDb.GetSingletonEntity(), true),
            ItemTypeEnum.Iron, out Entity prefab));
        var ecb = new EntityCommandBuffer(Allocator.Temp);
        try
        {
            Entity item = ItemLifecycleUtility.SpawnPrefabItem(ref ecb, prefab, ItemTypeEnum.Iron, position);
            ecb.SetComponent(item, new BeltMovementState(progress, entry));
            ecb.AddComponent(item, new Direction(entry));
            ecb.SetComponentEnabled<BeltMovementState>(item, true);
            ecb.Playback(manager);
            using var pendingDetach = manager.CreateEntityQuery(typeof(PendingPrefabSceneDetach));
            RuntimePrefabLifecycleUtility.DetachSceneOwnership(manager, pendingDetach);
        }
        finally
        {
            ecb.Dispose();
        }
    }

    private static Entity At<T>(EntityManager manager, int2 position) where T : unmanaged, IComponentData
    {
        using var query = manager.CreateEntityQuery(typeof(T), typeof(GridPosition));
        using var entities = query.ToEntityArray(Allocator.Temp);
        foreach (Entity entity in entities)
        {
            if (manager.GetComponentData<GridPosition>(entity).Value.Equals(position))
            {
                return entity;
            }
        }
        Assert.Fail("Missing " + typeof(T).Name + " at " + position);
        return Entity.Null;
    }

    private static int CountResources(EntityManager manager, int2 chunk)
    {
        using var query = manager.CreateEntityQuery(typeof(ResourceNode), typeof(GridPosition));
        using var entities = query.ToEntityArray(Allocator.Temp);
        int count = 0;
        foreach (Entity entity in entities)
        {
            if (ChunkUtility.ToChunkPosition(manager.GetComponentData<GridPosition>(entity).Value).Equals(chunk))
            {
                count++;
            }
        }
        return count;
    }
}
