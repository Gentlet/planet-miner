using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

public class CameraChunkLoadingTests : EcsWorldTestFixture
{
    private World _previousWorld;
    private GameObject _cameraObject;
    private Camera _camera;
    private CameraChunkLoadController _loader;
    private Entity _queue;
    private SystemHandle _load;
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    public override void SetUp()
    {
        base.SetUp();
        _previousWorld = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        _cameraObject = new GameObject("camera chunk loading test");
        _cameraObject.SetActive(false);
        _camera = _cameraObject.AddComponent<Camera>();
        _camera.orthographic = true;
        _camera.pixelRect = new Rect(0, 0, 256, 256);
        _camera.aspect = 1f;
        _camera.orthographicSize = 4f;
        _camera.transform.position = new Vector3(7.5f, 7.5f, -10f);
        _loader = _cameraObject.AddComponent<CameraChunkLoadController>();
        _cameraObject.SetActive(true);
        Invoke("OnEnable");
    }

    public override void TearDown()
    {
        if (_loader != null)
        {
            Invoke("OnDisable");
        }
        Object.DestroyImmediate(_cameraObject);
        World.DefaultGameObjectInjectionWorld = _previousWorld;
        base.TearDown();
    }

    [Test]
    public void InitialRequests_PendingCompletionAndRevisit_DoNotGenerateResourcesTwice()
    {
        EnsureItemConfig();
        PrepareProductFluidDefinitions();
        _world.GetOrCreateSystemManaged<BuildingConfigInitSystem>().Update();
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BuildingSpatialSyncSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<WorldGenerationConfigLoadSystem>());
        using (var settings = _entityManager.CreateEntityQuery(typeof(ResourceGenerationSettings), typeof(ResourceGenerationConfigElement)))
        {
            // 수원 생성 경로는 테이블의 출현 확률과 무관하게 검증한다.
            var definitions = settings.GetSingletonBuffer<ResourceGenerationConfigElement>();
            for (int i = 0; i < definitions.Length; i++)
            {
                if (!definitions[i].IsFluidSource)
                {
                    continue;
                }
                var config = definitions[i];
                config.Weight = 1f;
                config.CellFillChance = 1f;
                definitions[i] = config;
            }
        }
        TestPrefabDatabaseFactory.CreateResources(_entityManager);
        _load = _world.GetOrCreateSystem<ChunkLoadCommandSystem>();
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<InitialChunkLoadBootstrapSystem>());
        using (var queues = _entityManager.CreateEntityQuery(typeof(ChunkLoadRequestQueue)))
        {
            _queue = queues.GetSingletonEntity();
        }
        Assert.AreEqual(9, Requests.Length);
        Assert.AreEqual(0, Request());
        Assert.AreEqual(9, Requests.Length);
        Simulation.UpdateAndComplete(_load);
        Assert.AreEqual(9, Tracker.Pending.Count());
        Assert.AreEqual(0, Tracker.Map.Count());
        Assert.AreEqual(0, Request());

        var end = _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>();
        var generate = _world.GetOrCreateSystem<ResourceGenerationCommandSystem>();
        Simulation.UpdateAndComplete(generate);
        using var resources = _entityManager.CreateEntityQuery(typeof(ResourceNode));
        using var fluidSources = _entityManager.CreateEntityQuery(ComponentType.ReadOnly<FluidSourceElement>());
        Assert.AreEqual(0, resources.CalculateEntityCount());
        Assert.IsTrue(fluidSources.GetSingletonBuffer<FluidSourceElement>(true).IsEmpty);
        Simulation.Playback(end);
        int generatedCount = resources.CalculateEntityCount();
        int fluidSourceCount = fluidSources.GetSingletonBuffer<FluidSourceElement>(true).Length;
        Assert.Greater(generatedCount, 0);
        Assert.Greater(fluidSourceCount, 0);
        Assert.AreEqual(9, Tracker.Pending.Count());
        Assert.AreEqual(0, Tracker.Map.Count());
        Assert.AreEqual(0, Request(), "EndCommand 직후도 Pending이 재요청을 막아야 한다.");
        Simulation.UpdateAndComplete(_load);
        Assert.AreEqual(9, Tracker.Map.Count());
        Assert.AreEqual(0, Tracker.Pending.Count());
        Assert.AreEqual(0, Request());
        Simulation.UpdateAndComplete(_load);
        Simulation.UpdateAndComplete(generate);
        Simulation.Playback(end);
        Assert.AreEqual(generatedCount, resources.CalculateEntityCount());
        Assert.AreEqual(fluidSourceCount, fluidSources.GetSingletonBuffer<FluidSourceElement>(true).Length);
    }

    [Test]
    public void CameraRequests_AreBoundedNearestFirst_AndDoNotRepeatQueuedCoordinates()
    {
        CreateQueueAndTracker();
        int submitted = Request();
        Assert.AreEqual(System.Math.Min(GameConstants.MaxCameraChunkRequestsPerFrame, 9), submitted);
        Assert.AreEqual(new int2(0, 0), Requests[0].ChunkCoord);
        double previousDistance = -1d;
        var unique = new HashSet<int2>();
        foreach (var entry in Requests)
        {
            Assert.IsTrue(unique.Add(entry.ChunkCoord));
            double distance = entry.ChunkCoord.x * entry.ChunkCoord.x + entry.ChunkCoord.y * entry.ChunkCoord.y;
            Assert.GreaterOrEqual(distance, previousDistance);
            previousDistance = distance;
        }
        for (int y = -1; y <= 1; y++)
        {
            for (int x = -1; x <= 1; x++)
            {
                if (!unique.Contains(new int2(x, y)))
                {
                    Assert.GreaterOrEqual(x * x + y * y, previousDistance, "더 가까운 미선택 후보를 건너뛰지 않는다.");
                }
            }
        }
        Assert.AreEqual(0, Tracker.Pending.Count(), "접수/완료 상태는 카메라가 쓰지 않는다.");
        Assert.AreEqual(0, Tracker.Map.Count());
        for (int frame = 0; frame < 9; frame++)
        {
            Assert.LessOrEqual(Request(), GameConstants.MaxCameraChunkRequestsPerFrame);
        }
        Assert.AreEqual(9, Requests.Length);
        unique.Clear();
        foreach (var entry in Requests)
        {
            Assert.IsTrue(unique.Add(entry.ChunkCoord));
        }
        Simulation.UpdateAndComplete(_load);
        Assert.AreEqual(9, Tracker.Pending.Count());
        Assert.AreEqual(0, Request());
    }

    [Test]
    public void NearlyCompleteView_StillRequestsMissingCoordinateWithoutDuplicatingPendingOrQueued()
    {
        CreateQueueAndTracker();
        var tracker = Tracker;
        var pending = new int2(0, 0);
        var queued = new int2(-1, 0);
        var missing = new int2(1, 0);
        for (int y = -1; y <= 1; y++)
        {
            for (int x = -1; x <= 1; x++)
            {
                var coordinate = new int2(x, y);
                if (!coordinate.Equals(pending) && !coordinate.Equals(queued) && !coordinate.Equals(missing))
                {
                    tracker.Map.Add(coordinate);
                }
            }
            tracker.Map.Add(new int2(8, y));
        }
        tracker.Pending.Add(pending);
        Requests.Add(new ChunkLoadRequestElement(queued));

        Assert.AreEqual(9, tracker.Map.Count());
        Assert.AreEqual(1, Request());
        Assert.AreEqual(2, Requests.Length);
        Assert.AreEqual(queued, Requests[0].ChunkCoord);
        Assert.AreEqual(missing, Requests[1].ChunkCoord);
        Assert.AreEqual(0, Request());
    }

    [TestCase(15.5f, 7.5f, 1, 0)]
    [TestCase(7.5f, 15.5f, 0, 1)]
    [TestCase(15.5f, 15.5f, 1, 0)]
    public void EquidistantChunkCenters_UseRowThenColumnOrderFromTheFirstRequest(float x, float y, int nextX, int nextY)
    {
        CreateQueueAndTracker();
        _camera.transform.position = new Vector3(x, y, -10f);
        Request();
        Assert.AreEqual(new int2(0, 0), Requests[0].ChunkCoord);
        if (Requests.Length > 1)
        {
            Assert.AreEqual(new int2(nextX, nextY), Requests[1].ChunkCoord);
        }
    }

    [Test]
    public void FastMove_UsesCurrentView_PreservesAcceptedWork_AndDoesNotRequestATrail()
    {
        CreateQueueAndTracker();
        int original = Request();
        Simulation.UpdateAndComplete(_load);
        Assert.AreEqual(original, Tracker.Pending.Count());
        _camera.transform.position = new Vector3(1607.5f, -1592.5f, -10f);
        int movedCount = Request();
        Assert.AreEqual(System.Math.Min(GameConstants.MaxCameraChunkRequestsPerFrame, 9), movedCount);
        foreach (var entry in Requests)
        {
            Assert.That(entry.ChunkCoord.x, Is.InRange(99, 101));
            Assert.That(entry.ChunkCoord.y, Is.InRange(-101, -99));
        }
        Assert.AreEqual(original, Tracker.Pending.Count());
        Simulation.UpdateAndComplete(_load);
        Assert.AreEqual(original + movedCount, Tracker.Pending.Count());
        _camera.transform.position = new Vector3(7.5f, 7.5f, -10f);
        Assert.AreEqual(System.Math.Min(GameConstants.MaxCameraChunkRequestsPerFrame, 9 - original), Request(),
            "최초 시야에서 아직 제출하지 않은 후보만 새로 요청한다.");
        foreach (var entry in Requests)
        {
            Assert.That(entry.ChunkCoord.x, Is.InRange(-1, 1));
            Assert.That(entry.ChunkCoord.y, Is.InRange(-1, 1));
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ZoomOrAspectChange_ExpandsRequestsWithoutChangingCameraPosition(bool zoom)
    {
        CreateQueueAndTracker();
        for (int frame = 0; frame < 9; frame++)
        {
            Request();
        }
        Simulation.UpdateAndComplete(_load);
        Assert.AreEqual(0, Request());
        Vector3 original = _camera.transform.position;
        if (zoom)
        {
            _camera.orthographicSize = 20f;
        }
        else
        {
            _camera.aspect = 5f;
        }
        Assert.AreEqual(System.Math.Min(GameConstants.MaxCameraChunkRequestsPerFrame, zoom ? 16 : 6), Request());
        Assert.AreEqual(original, _camera.transform.position);
        foreach (var entry in Requests)
        {
            Assert.IsTrue(math.abs(entry.ChunkCoord.x) > 1 || math.abs(entry.ChunkCoord.y) > 1);
        }
    }

    [TestCase(7.5f, -1, 1)]
    [TestCase(-8.5f, -2, 0)]
    public void ViewportBorders_UseHalfOpenCellCenteredChunksIncludingNegativeCoordinates(float center, int minimum, int maximum)
    {
        _camera.transform.position = new Vector3(center, center, -10f);
        _camera.orthographicSize = 8f;
        Assert.IsTrue(CameraChunkLoadUtility.TryGetVisibleChunkRange(_camera, 1, out var min, out var max, out _));
        Assert.AreEqual(new int2(minimum, minimum), min);
        Assert.AreEqual(new int2(maximum, maximum), max);
    }

    [Test]
    public void MissingDependencies_DisabledCameraAndFatal_DoNotCreateOrClearRequests()
    {
        Assert.AreEqual(0, Request());
        using (var queues = _entityManager.CreateEntityQuery(typeof(ChunkLoadRequestQueue)))
        {
            Assert.IsTrue(queues.IsEmptyIgnoreFilter);
        }
        _queue = _entityManager.CreateEntity(typeof(ChunkLoadRequestQueue));
        _entityManager.AddBuffer<ChunkLoadRequestElement>(_queue);
        Assert.AreEqual(0, Request());
        _load = _world.GetOrCreateSystem<ChunkLoadCommandSystem>();
        Assert.Greater(Request(), 0);
        int queued = Requests.Length;
        _camera.enabled = false;
        Assert.AreEqual(0, Request());
        _camera.enabled = true;
        _entityManager.CreateEntity(typeof(SimulationFatalError));
        Assert.AreEqual(0, Request());
        Assert.AreEqual(queued, Requests.Length);
        World.DefaultGameObjectInjectionWorld = null;
        Assert.AreEqual(0, Request());
        World.DefaultGameObjectInjectionWorld = _world;
    }

    [Test]
    public void WorldSwitchAndControllerDisable_DoNotCarryGeneratedStateOrDestroySharedQueues()
    {
        CreateQueueAndTracker();
        int originalCount = Request();
        using var replacement = new World("replacement chunk world");
        replacement.GetOrCreateSystem<ChunkLoadCommandSystem>();
        var manager = replacement.EntityManager;
        Entity replacementQueue = manager.CreateEntity(typeof(ChunkLoadRequestQueue));
        manager.AddBuffer<ChunkLoadRequestElement>(replacementQueue);
        World.DefaultGameObjectInjectionWorld = replacement;
        int replacementCount = Request();
        Assert.AreEqual(System.Math.Min(GameConstants.MaxCameraChunkRequestsPerFrame, 9), replacementCount);
        Assert.AreEqual(originalCount, Requests.Length);
        Assert.AreEqual(replacementCount, manager.GetBuffer<ChunkLoadRequestElement>(replacementQueue).Length);
        Invoke("OnDisable");
        Assert.AreEqual(0, Request());
        Assert.IsTrue(manager.Exists(replacementQueue));
        World.DefaultGameObjectInjectionWorld = _world;
        Invoke("OnEnable");
        Assert.AreEqual(System.Math.Min(GameConstants.MaxCameraChunkRequestsPerFrame, 9 - originalCount), Request());
        Assert.LessOrEqual(Requests.Length, originalCount + GameConstants.MaxCameraChunkRequestsPerFrame);
    }

    [Test]
    public void LargeViewport_RequestsOnlyBudget_AndOutOfWorldViewDoesNotWrapCoordinates()
    {
        CreateQueueAndTracker();
        _camera.orthographicSize = 10000000f;
        Assert.AreEqual(GameConstants.MaxCameraChunkRequestsPerFrame, Request());
        double previousDistance = -1d;
        foreach (var entry in Requests)
        {
            Assert.IsTrue(ChunkUtility.IsChunkCoordinateRepresentable(entry.ChunkCoord));
            double distance = entry.ChunkCoord.x * (double)entry.ChunkCoord.x + entry.ChunkCoord.y * (double)entry.ChunkCoord.y;
            Assert.GreaterOrEqual(distance, previousDistance);
            previousDistance = distance;
        }
        int queued = Requests.Length;
        _camera.transform.position = new Vector3(3000000000f, 3000000000f, -10f);
        Assert.AreEqual(0, Request());
        Assert.AreEqual(queued, Requests.Length);
    }

    private void CreateQueueAndTracker()
    {
        _load = _world.GetOrCreateSystem<ChunkLoadCommandSystem>();
        _queue = _entityManager.CreateEntity(typeof(ChunkLoadRequestQueue));
        _entityManager.AddBuffer<ChunkLoadRequestElement>(_queue);
    }

    private GeneratedChunkTracker Tracker
    {
        get
        {
            using var query = _entityManager.CreateEntityQuery(typeof(GeneratedChunkTracker));
            return _entityManager.GetComponentData<GeneratedChunkTracker>(query.GetSingletonEntity());
        }
    }

    private DynamicBuffer<ChunkLoadRequestElement> Requests => _entityManager.GetBuffer<ChunkLoadRequestElement>(_queue);
    private int Request() => (int)Invoke("RequestVisibleChunks");
    private object Invoke(string method) => typeof(CameraChunkLoadController).GetMethod(method, PrivateInstance).Invoke(_loader, null);
}
