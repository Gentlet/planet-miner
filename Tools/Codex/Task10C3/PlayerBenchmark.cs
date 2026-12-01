using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Profiling;
using Debug = UnityEngine.Debug;

// Copied into the isolated benchmark project by Build-PlayerBenchmark.ps1.
public sealed class PlayerBenchmark : MonoBehaviour
{
    private const int DronesPerBlock = 10;
    private const int FuelPerBlock = 20;
    private const int OrePerBlock = 40;
    private const int WarmupFrames = 60;
    private const int FramesToSample = 240;
    private const int SimulationFramesPerSecond = 60;
    private const int BeltLength = 4;
    private static readonly string[] TimingMarkers =
    {
        "GameSimulationGroup", "SimulationPreparationGroup", "PowerSimulationGroup", "BuildingSimulationGroup",
        "DroneSimulationGroup", "SynchronizationGroup", "BuildingReservationGroup", "BuildingStateApplyGroup",
        "PowerReservationGroup", "PowerStateApplyGroup", "DroneReservationGroup", "DroneStateApplyGroup",
        "EndCommandEntityCommandBufferSystem", "EndPowerEntityCommandBufferSystem",
        "EndBuildingEntityCommandBufferSystem", "EndSimulationEntityCommandBufferSystem",
        "BeltSpatialSyncSystem", "BuildingSpatialSyncSystem", "ResourceSpatialSyncSystem",
        "ItemSpatialSyncSystem", "PowerGridConnectionSyncSystem", "DroneStationSpatialSyncSystem",
        "WorldInvariantValidationSystem", "DroneTaskReservationSystem", "DroneTaskLifecycleApplySystem",
        "DroneTaskAssignmentPublishSystem", "DroneTaskDecisionSystem", "DroneStationActivationReservationSystem",
        "WaitForJobGroupID", "WaitForJobGroup", "PlayerLoop", "Main Thread", "Render Thread", "GC Allocated In Frame"
    };

    private readonly Dictionary<int2, Entity> _buildings = new();
    private readonly List<Block> _blocks = new();
    private readonly List<Capture> _captures = new();
    private readonly List<Entity> _activationRequests = new();
    private EntityManager _manager;
    private EntityQuery _activeDrones;
    private EntityQuery _fatal;
    private EntityQuery _items;
    private EntityQuery _spawnItems;
    private readonly RunResult _result = new();
    private string _output;
    private string _profileOutput;
    private string _phase = "initialization";
    private int _errorCount;
    private int _warningCount;
    private int _setupDeadline;
    private Stopwatch _wallTime;

    private sealed class Block
    {
        public int2 Position;
        public Entity Source;
        public Entity Destination;
        public Entity OreStorage;
        public Entity ProductStorage;
        public Entity ImportRequest;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint Size;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
        public UIntPtr PrivateUsage;
    }

    [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryProcessMemory(IntPtr process, ref ProcessMemoryCounters counters, uint counterSize);

    private sealed class Capture
    {
        public string Name;
        public string Unit;
        public ProfilerRecorder Recorder;
    }

    [Serializable]
    private sealed class MarkerSample
    {
        public string name;
        public string unit;
        public long[] values;
        public long[] counts;
    }

    [Serializable]
    private sealed class Snapshot
    {
        public int activeDrones;
        public int assignedDrones;
        public int movingDrones;
        public int chargingDrones;
        public int dockedDrones;
        public int items;
        public int buildings;
        public int belts;
        public int resources;
        public int delivered;
        public int craftedIron;
        public int sourceIron;
        public int beltItems;
        public long unityAllocatedBytes;
        public long managedBytes;
        public long processWorkingSetBytes;
        public long processPrivateBytes;
    }

    [Serializable]
    private sealed class RunResult
    {
        public string status;
        public string error;
        public string phase;
        public string unity;
        public string scene;
        public string gpu;
        public string cpu;
        public string graphicsApi;
        public int screenWidth;
        public int screenHeight;
        public int quality;
        public int simulationFramesPerSecond;
        public bool development;
        public string validation;
        public int checkIntervalFrames;
        public bool validationEnabled;
        public int violations;
        public int errors;
        public int warnings;
        public int targetDrones;
        public int targetItems;
        public int initialItems;
        public int blocks;
        public int activationFrames;
        public int warmupFrames;
        public int sampleFrames;
        public double elapsedSeconds;
        public Snapshot start;
        public Snapshot end;
        public double[] frameMs;
        public MarkerSample[] markers;
        public string[] unavailableMarkers;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void StartIfRequested()
    {
        string output = Argument("-pm-benchmark-result");
        if (string.IsNullOrEmpty(output)) return;
        var driver = new GameObject(nameof(PlayerBenchmark));
        var benchmark = driver.AddComponent<PlayerBenchmark>();
        benchmark._output = output;
        benchmark._profileOutput = Argument("-pm-benchmark-profile");
        benchmark.Run();
    }

    private static string Argument(string name)
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private void Run()
    {
        _wallTime = Stopwatch.StartNew();
        Application.logMessageReceived += OnLog;
        Application.runInBackground = true;
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        Time.captureFramerate = SimulationFramesPerSecond;
        _result.unity = Application.unityVersion;
        _result.scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
        _result.gpu = SystemInfo.graphicsDeviceName;
        _result.cpu = SystemInfo.processorType;
        _result.graphicsApi = SystemInfo.graphicsDeviceType.ToString();
        _result.quality = QualitySettings.GetQualityLevel();
        _result.simulationFramesPerSecond = SimulationFramesPerSecond;
        _result.development = Debug.isDebugBuild;
        _result.validation = Argument("-pm-benchmark-validation") ?? "default";
        _result.targetDrones = int.Parse(Argument("-pm-benchmark-drones"));
        _result.targetItems = int.Parse(Argument("-pm-benchmark-items"));
        _result.blocks = _result.targetDrones / DronesPerBlock;
        _result.warmupFrames = WarmupFrames;
        _result.sampleFrames = int.TryParse(Argument("-pm-benchmark-frames"), out int frames) ? frames : FramesToSample;
        _setupDeadline = int.TryParse(Argument("-pm-benchmark-setup-seconds"), out int deadline) ? deadline : 360;
        StartCoroutine(Execute());
    }

    private void OnLog(string condition, string stackTrace, LogType type)
    {
        if (type == LogType.Warning) _warningCount++;
        if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) _errorCount++;
    }

    private IEnumerator Execute()
    {
        using IEnumerator<object> steps = Measure();
        while (true)
        {
            bool more;
            object next = null;
            try
            {
                more = steps.MoveNext();
                if (more) next = steps.Current;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                Finish(exception.ToString());
                yield break;
            }
            if (!more) break;
            yield return next;
        }
        Finish(null);
    }

    private IEnumerator<object> Measure()
    {
        Require(_result.targetDrones > 0 && _result.targetDrones % DronesPerBlock == 0, "Drones must fill the blocks");
        Require(_result.sampleFrames > 0, "Sample frame count must be positive");
        _phase = "bootstrap";
        while (World.DefaultGameObjectInjectionWorld == null)
        {
            if (_wallTime.Elapsed.TotalSeconds > _setupDeadline)
                throw new TimeoutException("Default game world did not load");
            yield return null;
        }
        World world = World.DefaultGameObjectInjectionWorld;
        _manager = world.EntityManager;
        _fatal = _manager.CreateEntityQuery(typeof(SimulationFatalError));
        _items = _manager.CreateEntityQuery(typeof(ItemIdentity), typeof(ItemOwnership));
        _activeDrones = _manager.CreateEntityQuery(typeof(DroneWorker));
        _spawnItems = _manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<SpawnItemRequest>() },
            Options = EntityQueryOptions.IgnoreComponentEnabledState
        });
        ConfigureValidation(world);
        using var bootstrap = _manager.CreateEntityQuery(typeof(GameBootstrapState));
        while (bootstrap.IsEmptyIgnoreFilter)
        {
            CheckSetup();
            yield return null;
        }
        Require(Camera.main != null, "V2 main camera missing");
        _result.screenWidth = Screen.width;
        _result.screenHeight = Screen.height;
        Camera camera = Camera.main;
        camera.transform.position = new Vector3(54, 39, camera.transform.position.z);
        camera.orthographicSize = 14;
        Debug.Log("Benchmark bootstrap complete.");

        _phase = "chunks and buildings";
        PrepareBlocks();
        using var chunkQueue = _manager.CreateEntityQuery(typeof(ChunkLoadRequestQueue), typeof(ChunkLoadRequestElement));
        using var trackers = _manager.CreateEntityQuery(typeof(GeneratedChunkTracker));
        RequestBlockChunks(chunkQueue);
        using var spawnBuildings = _manager.CreateEntityQuery(typeof(SpawnBuildingRequest));
        while (!spawnBuildings.IsEmptyIgnoreFilter || !BlockChunksReady(trackers))
        {
            CheckSetup();
            yield return null;
        }
        MapBuildings();
        Debug.Log($"Benchmark buildings complete. Count={_buildings.Count}.");
        _phase = "initial items";
        SeedItems();
        while (!_spawnItems.IsEmptyIgnoreFilter)
        {
            CheckSetup();
            yield return null;
        }
        _result.initialItems = _items.CalculateEntityCount();
        Require(_result.initialItems == _result.targetItems, $"Initial physical item count {_result.initialItems} differs from target {_result.targetItems}");
        Debug.Log($"Benchmark initial real items={_result.initialItems}.");
        _phase = "workload activation";
        StartWork();
        int started = Time.frameCount;
        while (true)
        {
            CheckSetup();
            ConsumeTaskResults();
            if (_activationRequests.Count == 0 && _activeDrones.CalculateEntityCount() == _result.targetDrones &&
                CountCraftedIron() > 0 && ReadDelivered() > 0)
                break;
            if ((Time.frameCount - started) % 300 == 0)
                Debug.Log($"Benchmark starting workload. Workers={_activeDrones.CalculateEntityCount()}, delivered={ReadDelivered()}, crafted={CountCraftedIron()}.");
            yield return null;
        }
        _result.activationFrames = Time.frameCount - started;
        _phase = "warmup";
        for (int frame = 0; frame < WarmupFrames; frame++)
        {
            Require(_fatal.IsEmptyIgnoreFilter, "Simulation fatal during warmup");
            yield return null;
        }
        _result.start = ReadSnapshot();
        Debug.Log($"Benchmark sample starts. Active={_result.start.activeDrones}, assigned={_result.start.assignedDrones}, delivered={_result.start.delivered}, crafted={_result.start.craftedIron}, belts={_result.start.belts}");

        _phase = "sampling";
        _result.frameMs = new double[_result.sampleFrames];
        StartCaptures();
        for (int frame = 0; frame < _result.frameMs.Length; frame++)
        {
            long timestamp = Stopwatch.GetTimestamp();
            yield return null;
            _result.frameMs[frame] = (Stopwatch.GetTimestamp() - timestamp) * (1000.0 / Stopwatch.Frequency);
        }
        StopCaptures();
        _result.end = ReadSnapshot();
        Require(_fatal.IsEmptyIgnoreFilter, "Simulation fatal during measurement");
        Require(_result.start.activeDrones == _result.targetDrones && _result.end.activeDrones == _result.targetDrones,
            "Active drone count differs from target at sample boundary");
        Require(_result.start.assignedDrones > 0 && _result.end.assignedDrones > 0
            && _result.end.delivered > _result.start.delivered, "Drone transport did not advance during measurement");
        Require(_result.end.craftedIron > _result.start.craftedIron, "Crafting did not advance during measurement");
        var validator = world.GetExistingSystemManaged<WorldInvariantValidationSystem>();
        _result.violations = validator.TotalViolationCount;
        Require(_result.violations == 0, "World invariant violations detected");
        Require(_errorCount == 0, "Player logged an error");
        _phase = "finished";
    }

    private void ConfigureValidation(World world)
    {
        var validator = world.GetExistingSystemManaged<WorldInvariantValidationSystem>();
        Require(validator != null, "Validation system did not load");
        if (_result.development)
        {
            Require(validator.Enabled, "Development validator should start enabled");
            Require(_result.validation == "on" || _result.validation == "off", "Development comparison must select on or off");
            validator.SetLogDirectory(Path.Combine(Path.GetDirectoryName(_output), "InvariantErrors",
                Path.GetFileNameWithoutExtension(_output)));
            validator.Enabled = _result.validation == "on";
        }
        else
        {
            Require(_result.validation == "default" && !validator.Enabled, "Release validator must remain disabled by default");
        }
        _result.checkIntervalFrames = validator.CheckIntervalFrames;
        _result.validationEnabled = validator.Enabled;
    }

    private void RequestBlockChunks(EntityQuery chunkQueue)
    {
        var buffer = _manager.GetBuffer<ChunkLoadRequestElement>(chunkQueue.GetSingletonEntity());
        foreach (Block block in _blocks)
            buffer.Add(new ChunkLoadRequestElement(block.Position / GameConstants.ChunkSize));
    }

    private bool BlockChunksReady(EntityQuery trackers)
    {
        var tracker = trackers.GetSingleton<GeneratedChunkTracker>();
        foreach (Block block in _blocks)
            if (!tracker.Map.Contains(block.Position / GameConstants.ChunkSize)) return false;
        return true;
    }

    private void PrepareBlocks()
    {
        for (int index = 0; index < _result.blocks; index++)
        {
            var origin = new int2(48 + (index % 10) * 48, 32 + (index / 10) * 48);
            _blocks.Add(new Block { Position = origin });
            Spawn(11000009, origin, 0, 0);
            Spawn(11000009, origin, 0, 4);
            Spawn(11000004, origin, 4, 1);
            Spawn(11000004, origin, 10, 1);
            Spawn(11000008, origin, 0, 12);
            Spawn(11000005, origin, 3, 3);
            Spawn(11000005, origin, 3, 8);
            Spawn(11000004, origin, 2, 10, DirectionEnum.Right);
            Spawn(11000003, origin, 5, 10, DirectionEnum.Right);
            Spawn(11000004, origin, 9, 10);
            for (int x = 3; x <= 4; x++) Spawn(11000001, origin, x, 10, DirectionEnum.Right);
            for (int x = 7; x <= 8; x++) Spawn(11000001, origin, x, 10, DirectionEnum.Right);
        }
    }

    private void Spawn(int id, int2 origin, int x, int y, DirectionEnum direction = DirectionEnum.Up)
    {
        BuildingPlacementRequestUtility.SubmitSpawn(_manager,
            new SpawnBuildingRequest(id, origin + new int2(x, y), direction));
    }

    private void MapBuildings()
    {
        using var query = _manager.CreateEntityQuery(typeof(BuildingType), typeof(GridPosition));
        using var buildings = query.ToEntityArray(Allocator.Temp);
        foreach (Entity entity in buildings)
        {
            var position = _manager.GetComponentData<GridPosition>(entity).Value;
            _buildings.Add(position, entity);
        }
        Require(_buildings.Count == 1 + _blocks.Count * (10 + BeltLength), "Some benchmark buildings were not created");
    }

    private Entity At(int2 origin, int x, int y) => _buildings[origin + new int2(x, y)];

    private void SeedItems()
    {
        int iron = _result.targetItems - _items.CalculateEntityCount()
            - _blocks.Count * (DronesPerBlock + FuelPerBlock + OrePerBlock);
        Require(iron >= _blocks.Count * DronesPerBlock * 3, "Insufficient transport demand");
        for (int index = 0; index < _blocks.Count; index++)
        {
            Block block = _blocks[index];
            int2 origin = block.Position;
            block.Source = At(origin, 4, 1);
            block.Destination = At(origin, 10, 1);
            block.OreStorage = At(origin, 2, 10);
            block.ProductStorage = At(origin, 9, 10);
            SeedStation(At(origin, 0, 0));
            SeedStation(At(origin, 0, 4));
            SeedStored(At(origin, 0, 12), ItemTypeEnum.Coal, FuelPerBlock, 50);
            SeedStored(block.OreStorage, ItemTypeEnum.Iron_Ore, OrePerBlock, 50);
            int sourceCount = iron / _blocks.Count + (index < iron % _blocks.Count ? 1 : 0);
            SeedStored(block.Source, ItemTypeEnum.Iron, sourceCount, 100);
        }
    }

    private void SeedStation(Entity station)
    {
        int slots = _manager.GetComponentData<Storage>(station).SlotCount;
        int dedicated = _manager.GetComponentData<DroneStationStorage>(station).DedicatedSlotCount;
        Require(dedicated >= DronesPerBlock / 2, "Benchmark station does not have enough dedicated slots");
        for (int slot = 0; slot < DronesPerBlock / 2; slot++)
            SpawnStored(station, ItemTypeEnum.Drone, slots - dedicated + slot);
    }

    private void SeedStored(Entity owner, ItemTypeEnum item, int count, int maxStack)
    {
        Require(count <= _manager.GetComponentData<Storage>(owner).SlotCount * maxStack, "Benchmark storage capacity exceeded");
        for (int index = 0; index < count; index++) SpawnStored(owner, item, index / maxStack);
    }

    private void SpawnStored(Entity owner, ItemTypeEnum type, int slot)
    {
        Entity request = _manager.CreateEntity(typeof(SpawnItemRequest));
        _manager.SetComponentData(request, new SpawnItemRequest(type, owner, ItemSpawnDestination.Storage, slot));
    }

    private void StartWork()
    {
        foreach (Block block in _blocks)
        {
            Entity crafter = At(block.Position, 5, 10);
            Entity recipe = _manager.CreateEntity(typeof(ChangeCrafterRecipeRequest));
            _manager.SetComponentData(recipe, new ChangeCrafterRecipeRequest(crafter, 13000001));
            block.ImportRequest = DroneTaskRequestUtility.SubmitCreate(_manager, DroneLogisticsTaskKindEnum.StorageImport,
                block.Destination, ItemTypeEnum.Iron, CountStored(block.Source, ItemTypeEnum.Iron));
            ActivateStation(At(block.Position, 0, 0), true);
            ActivateStation(At(block.Position, 0, 4), false);
        }
    }

    private void ActivateStation(Entity station, bool startOneDroneWithLowCharge)
    {
        using var stored = _manager.GetBuffer<StoredItemElement>(station, true).ToNativeArray(Allocator.Temp);
        int drones = 0;
        foreach (var item in stored)
        {
            if (item.ItemType != ItemTypeEnum.Drone) continue;
            if (startOneDroneWithLowCharge && drones == 0)
            {
                var battery = new DroneBatteryState { CurrentCharge = 8 };
                _manager.AddComponentData(item.ItemEntity, battery);
            }
            _activationRequests.Add(DroneStationRequestUtility.Submit(_manager, item.ItemEntity, station, DroneStationOperation.Activate));
            drones++;
        }
        Require(drones == DronesPerBlock / 2, "Station is missing seeded drones");
    }

    private void ConsumeTaskResults()
    {
        for (int index = _activationRequests.Count - 1; index >= 0; index--)
        {
            if (!DroneStationRequestUtility.TryConsumeResult(_manager, _activationRequests[index], out var result))
                continue;
            Require(result.Status == DroneStationRequestStatus.Applied, $"Initial drone activation rejected: {result.Status}");
            _activationRequests.RemoveAt(index);
        }
        foreach (Block block in _blocks)
        {
            if (block.ImportRequest == Entity.Null) continue;
            if (!RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_manager, block.ImportRequest, out var result))
                continue;
            Require(result.Task != Entity.Null, $"Import rejected: {result.Status}");
            block.ImportRequest = Entity.Null;
        }
    }

    private int CountStored(Entity owner, ItemTypeEnum type)
    {
        int count = 0;
        foreach (var item in _manager.GetBuffer<StoredItemElement>(owner, true))
            if (item.ItemType == type) count++;
        return count;
    }

    private int ReadDelivered()
    {
        int delivered = 0;
        foreach (Block block in _blocks) delivered += CountStored(block.Destination, ItemTypeEnum.Iron);
        return delivered;
    }

    private int CountCraftedIron()
    {
        int crafted = 0;
        foreach (Block block in _blocks) crafted += CountStored(block.ProductStorage, ItemTypeEnum.Iron);
        return crafted;
    }

    private Snapshot ReadSnapshot()
    {
        var snapshot = new Snapshot
        {
            activeDrones = _activeDrones.CalculateEntityCount(),
            items = _items.CalculateEntityCount(),
            buildings = _buildings.Count,
            belts = _blocks.Count * BeltLength,
            delivered = ReadDelivered(),
            craftedIron = CountCraftedIron(),
            managedBytes = GC.GetTotalMemory(false),
            unityAllocatedBytes = Profiler.GetTotalAllocatedMemoryLong()
        };
        using var resources = _manager.CreateEntityQuery(typeof(ResourceNode));
        snapshot.resources = resources.CalculateEntityCount();
        uint counterSize = (uint)Marshal.SizeOf<ProcessMemoryCounters>();
        var counters = new ProcessMemoryCounters { Size = counterSize };
        if (QueryProcessMemory(new IntPtr(-1), ref counters, counterSize))
        {
            snapshot.processWorkingSetBytes = (long)counters.WorkingSetSize.ToUInt64();
            snapshot.processPrivateBytes = (long)counters.PrivateUsage.ToUInt64();
        }
        using var workers = _activeDrones.ToEntityArray(Allocator.Temp);
        foreach (Entity entity in workers)
        {
            if (_manager.GetComponentData<DroneWorkerAssignment>(entity).Assignment != Entity.Null) snapshot.assignedDrones++;
            if (_manager.HasComponent<DroneDocked>(entity)) snapshot.dockedDrones++;
            DroneActivityKind activity = _manager.GetComponentData<DroneActivityState>(entity).Activity;
            if (activity == DroneActivityKind.Moving) snapshot.movingDrones++;
            if (activity == DroneActivityKind.Charging) snapshot.chargingDrones++;
        }
        foreach (Block block in _blocks) snapshot.sourceIron += CountStored(block.Source, ItemTypeEnum.Iron);
        using var items = _items.ToEntityArray(Allocator.Temp);
        foreach (Entity item in items)
        {
            if (_manager.GetComponentData<ItemOwnership>(item).Owner != Entity.Null ||
                !_manager.HasComponent<GridPosition>(item)) continue;
            var position = _manager.GetComponentData<GridPosition>(item).Value;
            if (_buildings.TryGetValue(position, out var building)
                && _manager.GetComponentData<BuildingType>(building).Type == BuildingTypeEnum.Belt)
                snapshot.beltItems++;
        }
        return snapshot;
    }

    private void StartCaptures()
    {
        if (!string.IsNullOrEmpty(_profileOutput))
        {
            Profiler.logFile = _profileOutput;
            Profiler.enableBinaryLog = true;
            Profiler.enabled = true;
        }
        var handles = new List<ProfilerRecorderHandle>();
        ProfilerRecorderHandle.GetAvailable(handles);
        var matched = new HashSet<string>(StringComparer.Ordinal);
        foreach (ProfilerRecorderHandle handle in handles)
        {
            var marker = ProfilerRecorderHandle.GetDescription(handle);
            string name = marker.Name;
            foreach (string target in TimingMarkers)
            {
                if (name != target && !name.EndsWith(" " + target, StringComparison.Ordinal)) continue;
                var recorder = new ProfilerRecorder(handle, _result.sampleFrames + 3,
                    ProfilerRecorderOptions.StartImmediately | ProfilerRecorderOptions.SumAllSamplesInFrame);
                if (!recorder.Valid) { recorder.Dispose(); break; }
                _captures.Add(new Capture { Name = name, Unit = marker.UnitType.ToString(), Recorder = recorder });
                matched.Add(target);
                break;
            }
        }
        _result.unavailableMarkers = Array.FindAll(TimingMarkers, target => !matched.Contains(target));
    }

    private void StopCaptures()
    {
        if (!string.IsNullOrEmpty(_profileOutput))
        {
            Profiler.enabled = false;
            Profiler.enableBinaryLog = false;
        }
        var results = new List<MarkerSample>(_captures.Count);
        foreach (Capture capture in _captures)
        {
            capture.Recorder.Stop();
            var samples = capture.Recorder.ToArray();
            var sample = new MarkerSample { name = capture.Name, unit = capture.Unit, values = new long[samples.Length], counts = new long[samples.Length] };
            for (int index = 0; index < samples.Length; index++)
            {
                sample.values[index] = samples[index].Value;
                sample.counts[index] = samples[index].Count;
            }
            capture.Recorder.Dispose();
            results.Add(sample);
        }
        _captures.Clear();
        _result.markers = results.ToArray();
    }

    private void CheckSetup()
    {
        Require(_fatal.IsEmptyIgnoreFilter && _errorCount == 0, "Player reported an error while preparing the workload");
        if (_wallTime.Elapsed.TotalSeconds <= _setupDeadline) return;
        if (_phase == "workload activation")
            Debug.Log($"Activation timed out. workers={_activeDrones.CalculateEntityCount()} delivered={ReadDelivered()} crafted={CountCraftedIron()}");
        throw new TimeoutException("Benchmark setup deadline exceeded");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private void Finish(string error)
    {
        if (_captures.Count != 0) StopCaptures();
        Application.logMessageReceived -= OnLog;
        _result.status = error == null ? "completed" : "failed";
        _result.phase = _phase;
        _result.error = error;
        _result.elapsedSeconds = _wallTime.Elapsed.TotalSeconds;
        _result.errors = _errorCount;
        _result.warnings = _warningCount;
        File.WriteAllText(_output, JsonUtility.ToJson(_result, true));
        Application.Quit(error == null ? 0 : 1);
    }
}
