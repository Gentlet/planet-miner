using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using Unity.Transforms;
using UnityEngine;
using UnityEngine.TestTools;
using System.Text.RegularExpressions;

/// <summary>제품 요청/중재/EndSimulation 경계를 사용한 Identity/수용량 핵심 흐름. 실제 비행/충전 검증은 아니다.</summary>
public class DroneStationLifecycleTests : EcsWorldTestFixture
{
    private Entity _station;
    private EndSimulationEntityCommandBufferSystem _end;
    private Mesh _workerMesh;
    private Mesh _itemMesh;

    public override void SetUp()
    {
        base.SetUp();
        Entity db = TestPrefabDatabaseFactory.CreateDrones(_entityManager);
        Entity prefab = _entityManager.GetComponentData<DronePrefab>(db).Prefab;
        _workerMesh = new Mesh { name = "Station test worker" };
        _entityManager.AddSharedComponent(prefab, new RenderMeshArray(System.Array.Empty<Material>(), new[] { _workerMesh }));
        _entityManager.SetComponentData(prefab, LocalTransform.FromPositionRotationScale(float3.zero, quaternion.identity, 0.5f));
        Entity items = TestPrefabDatabaseFactory.CreateItems(_entityManager);
        var itemPrefabs = _entityManager.GetBuffer<ItemPrefabElement>(items, true);
        PrefabLookupUtility.TryGetItemPrefab(itemPrefabs, ItemIndex.Drone, out Entity itemPrefab);
        _itemMesh = new Mesh { name = "Station test item" };
        _entityManager.AddSharedComponent(itemPrefab, new RenderMeshArray(System.Array.Empty<Material>(), new[] { _itemMesh }));
        _entityManager.SetComponentData(itemPrefab, LocalTransform.FromPositionRotationScale(float3.zero, quaternion.identity, 0.2f));
        _entityManager.CreateEntity(typeof(PrefabDatabaseReady));
        Assert.IsTrue(DroneConfigInitializationSystem.Initialize(_entityManager));
        ItemConfigInitSystem.InitializeItemRegistry(_entityManager);
        _end = _world.GetOrCreateSystemManaged<EndSimulationEntityCommandBufferSystem>();
        _station = CreateStation(2, 1);
    }

    public override void TearDown()
    {
        try
        {
            base.TearDown();
        }
        finally
        {
            Object.DestroyImmediate(_workerMesh);
            Object.DestroyImmediate(_itemMesh);
        }
    }

    private Entity CreateStation(int general, int dedicated)
    {
        Entity station = Entities.CreateStorage(int2.zero, new int2(1, 1), slotCount: general + dedicated);
        TestEntityFactory.SetBuildingIdentity(_entityManager, station, TestBuildingIds.DroneStation);
        _entityManager.AddComponentData(station, new DroneStationStorage { DedicatedSlotCount = dedicated });
        _entityManager.AddBuffer<DockedDroneElement>(station);
        return station;
    }

    private Entity CreateWorker()
    {
        Entity root = _entityManager.CreateEntity(typeof(LocalTransform));
        _entityManager.SetComponentData(root, LocalTransform.Identity);
        var ecb = _end.CreateCommandBuffer();
        Assert.IsTrue(DroneSpawnUtility.TryInitializeWorkerRole(_entityManager, ref ecb, root, float3.zero, 100f, out string error), error);
        _end.Update();
        return root;
    }

    private Entity Submit(Entity drone, DroneStationOperation operation, Entity station = default)
        => DroneStationRequestUtility.Submit(_entityManager, drone, station == Entity.Null ? _station : station, operation);

    private void RunStages(bool playback = true)
    {
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationLifecycleDecisionSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationLifecycleReservationSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneItemTransferExecutionSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationLifecycleApplySystem>());
        if (playback) _end.Update();
    }

    private DroneStationRequestStatus Result(Entity request)
    {
        Assert.IsTrue(DroneStationRequestUtility.TryConsumeResult(_entityManager, request, out var result));
        Assert.IsFalse(DroneStationRequestUtility.TryConsumeResult(_entityManager, request, out _));
        return result.Status;
    }

    [Test]
    public void StoredWorker_ClearsWorldSelectionAndInformationPanelAfterPublication()
    {
        Entity drone = CreateWorker();
        World previous = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        var go = new GameObject("stored worker selection");
        try
        {
            var selection = go.AddComponent<WorldSelectionController>();
            selection.SelectAt(Vector3.zero, int2.zero);
            Assert.AreEqual(drone, selection.Selected);
            var information = go.AddComponent<BuildingInfoController>();
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            if (typeof(BuildingInfoController).GetField("_selection", flags).GetValue(information) == null)
            {
                typeof(BuildingInfoController).GetMethod("OnEnable", flags).Invoke(information, null);
            }
            information.Refresh();
            Assert.IsTrue(information.HasSelection);
            Entity request = Submit(drone, DroneStationOperation.Store);
            RunStages();
            Assert.AreEqual(DroneStationRequestStatus.Applied, Result(request));
            typeof(WorldSelectionController).GetMethod("LateUpdate", flags).Invoke(selection, null);
            information.Refresh();
            Assert.AreEqual(Entity.Null, selection.Selected);
            Assert.IsFalse(information.HasSelection);
        }
        finally
        {
            Object.DestroyImmediate(go);
            World.DefaultGameObjectInjectionWorld = previous;
        }
    }

    [Test]
    public void StockActivationAndStore_PublishQuantityAndActorTogether()
    {
        Entities.CreateStoredItem(_station, ItemIndex.Drone, 2);
        Entity first = DroneStationRequestUtility.Submit(_entityManager, Entity.Null, _station, DroneStationOperation.ActivateStored, 2);
        Entity duplicate = DroneStationRequestUtility.Submit(_entityManager, Entity.Null, _station, DroneStationOperation.ActivateStored, 2);
        RunStages(false);

        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, _station));
        Assert.IsFalse(_entityManager.HasComponent<DroneStationResult>(first));
        _end.Update();
        Assert.IsTrue(DroneStationRequestUtility.TryConsumeResult(_entityManager, first, out var activated));
        Assert.AreEqual(DroneStationRequestStatus.Applied, activated.Status);
        Assert.AreEqual(DroneStationRequestStatus.NoSpace, Result(duplicate));
        Entity drone = activated.Drone;
        Assert.IsTrue(_entityManager.HasComponent<DroneWorker>(drone));
        Assert.AreEqual(100f, _entityManager.GetComponentData<DroneBatteryState>(drone).CurrentCharge);
        Assert.AreEqual(0.5f, _entityManager.GetComponentData<LocalTransform>(drone).Scale);
        Assert.AreEqual(_workerMesh, _entityManager.GetSharedComponent<RenderMeshArray>(drone).MeshReferences[0].Value);
        Assert.IsFalse(_entityManager.GetComponentData<DroneWorkerObservation>(drone).CanAcceptTask);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, _station));

        Entity store = Submit(drone, DroneStationOperation.Store);
        RunStages(false);
        Assert.IsTrue(_entityManager.Exists(drone));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, _station));
        _end.Update();
        Assert.AreEqual(DroneStationRequestStatus.Applied, Result(store));
        Assert.IsFalse(_entityManager.Exists(drone));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Drone));
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public void Activation_PreservesRequestClassificationThroughReservation_AndPublishesAtCommit(bool automaticRequest, bool relocationRequest)
    {
        Entities.CreateStoredItem(_station, ItemIndex.Drone, 2);
        Entity task = Entity.Null;
        if (relocationRequest)
        {
            Entity destination = CreateStation(2, 1);
            task = _entityManager.CreateEntity(typeof(DroneLogisticsTask));
            _entityManager.AddComponentData(_station, new PreparingStationDemolition { Task = task, Started = true });
            _entityManager.AddBuffer<DroneStationRelocationMemberElement>(task).Add(new DroneStationRelocationMemberElement
            {
                Task = task, Source = _station, SourceSlotIndex = 2, Destination = destination, SlotIndex = 0,
                Stage = DroneStationRelocationStageEnum.WaitingForActivation
            });
            _entityManager.AddBuffer<DroneStationReservedSlotElement>(destination)
                .Add(new DroneStationReservedSlotElement { Task = task, MemberIndex = 0, SlotIndex = 0 });
        }
        Entity request = DroneStationRequestUtility.Submit(_entityManager, Entity.Null, _station,
            DroneStationOperation.ActivateStored, 2, task, 0);
        if (automaticRequest) _entityManager.AddComponent<DroneAutomaticStationRequest>(request);
        if (relocationRequest) _entityManager.AddComponent<DroneStationRelocationRequest>(request);

        RunStages(false);
        var decision = _entityManager.GetComponentData<DroneStationDecision>(request);
        Assert.AreEqual(relocationRequest, decision.IsRelocationRequest);
        Assert.AreEqual(automaticRequest, decision.IsAutomaticRequest);
        Assert.IsTrue(decision.Approved);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, _station));
        Assert.IsFalse(_entityManager.HasComponent<DroneStationResult>(request));
        _end.Update();
        Assert.IsTrue(DroneStationRequestUtility.TryConsumeResult(_entityManager, request, out var activated));
        Assert.AreEqual(DroneStationRequestStatus.Applied, activated.Status);
        Assert.AreEqual(relocationRequest, _entityManager.HasComponent<DroneStationRelocation>(activated.Drone));
    }

    [Test]
    public void UnmarkedStores_CannotUseAnotherMembersReservedSpace()
    {
        for (int i = 0; i < 49; i++) Entities.CreateStoredItem(_station, ItemIndex.Drone, 2);
        var task = _entityManager.CreateEntity(typeof(DroneLogisticsTask));
        _entityManager.AddBuffer<DroneStationReservedSlotElement>(_station).Add(
            new DroneStationReservedSlotElement { Task = task, MemberIndex = 0, SlotIndex = 2 });
        var first = CreateWorker();
        var second = CreateWorker();
        Entity a = DroneStationRequestUtility.Submit(_entityManager, first, _station, DroneStationOperation.Store, -1, task, 0);
        Entity b = DroneStationRequestUtility.Submit(_entityManager, second, _station, DroneStationOperation.Store, -1, task, 0);

        RunStages(false);
        Assert.IsFalse(_entityManager.GetComponentData<DroneStationDecision>(a).Eligible);
        Assert.IsFalse(_entityManager.GetComponentData<DroneStationDecision>(b).Eligible);
        _end.Update();
        Assert.AreEqual(DroneStationRequestStatus.Rejected, Result(a));
        Assert.AreEqual(DroneStationRequestStatus.Rejected, Result(b));
        Assert.IsTrue(_entityManager.HasComponent<DroneWorker>(first));
        Assert.IsTrue(_entityManager.HasComponent<DroneWorker>(second));
        Assert.AreEqual(49, InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Drone));
        var remaining = _entityManager.GetBuffer<DroneStationReservedSlotElement>(_station);
        Assert.AreEqual(1, remaining.Length);
        Assert.AreEqual(task, remaining[0].Task);
        Assert.AreEqual(0, remaining[0].MemberIndex);
        Assert.AreEqual(2, remaining[0].SlotIndex);
    }

    [Test]
    public void BatchedStores_UseSubmissionOrderAcrossChunks_AndPublishOnlyAtEndSimulation()
    {
        const int requestCount = 180;
        const int acceptedCount = 50;
        Entity station = CreateStation(1, 1);
        var workers = new Entity[requestCount];
        var requests = new Entity[requestCount];
        for (int i = 0; i < requestCount; i++)
        {
            workers[i] = CreateWorker();
            requests[i] = Submit(workers[i], DroneStationOperation.Store, station);
            // Alternate archetypes so query/chunk order differs from submission order.
            if (i % 2 == 0)
                _entityManager.AddComponentData(requests[i], new GridPosition { Value = int2.zero });
        }

        RunStages(false);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, station));
        for (int i = 0; i < requestCount; i++)
        {
            Assert.IsTrue(_entityManager.HasComponent<DroneWorker>(workers[i]));
            Assert.IsFalse(_entityManager.HasComponent<DroneStationResult>(requests[i]));
        }

        _end.Update();
        for (int i = 0; i < requestCount; i++)
        {
            Assert.AreEqual(i < acceptedCount ? DroneStationRequestStatus.Applied : DroneStationRequestStatus.NoSpace,
                Result(requests[i]), $"Request {i}");
            Assert.AreEqual(i >= acceptedCount, _entityManager.HasComponent<DroneWorker>(workers[i]));
        }

        var inventory = _entityManager.GetBuffer<StorageSlotElement>(station, true);
        Assert.AreEqual(0, inventory[0].Quantity);
        Assert.AreEqual(50, inventory[1].Quantity);
    }

    [TestCase("battery")]
    [TestCase("assignment")]
    [TestCase("cargo")]
    [TestCase("moving")]
    [TestCase("charging")]
    [TestCase("waiting")]
    [TestCase("position")]
    [TestCase("demolition")]
    [TestCase("transport-selection")]
    [TestCase("transport-publication")]
    public void StoreRejectsUnqualifiedWorker_AndPreservesOriginal(string condition)
    {
        Entity drone = CreateWorker();
        if (condition == "battery") _entityManager.SetComponentData(drone, new DroneBatteryState { CurrentCharge = 99f });
        if (condition == "assignment") _entityManager.SetComponentData(drone, new DroneWorkerAssignment { Assignment = _entityManager.CreateEntity() });
        if (condition == "cargo") Entities.CreateStoredItem(drone, ItemIndex.Iron);
        if (condition == "moving" || condition == "charging" || condition == "waiting")
        {
            var activity = condition == "moving" ? DroneActivityKind.Moving : condition == "charging" ? DroneActivityKind.Charging : DroneActivityKind.WaitingForCharge;
            _entityManager.SetComponentData(drone, new DroneActivityState { Activity = activity });
        }
        if (condition == "position") _entityManager.SetComponentData(drone, LocalTransform.FromPosition(new float3(10, 10, 0)));
        if (condition == "demolition") _entityManager.AddComponent<PendingBuildingDemolition>(_station);
        if (condition == "transport-selection" || condition == "transport-publication")
        {
            Entity candidates = DroneSchedulingUtility.GetOrCreateCandidates(_entityManager);
            bool publicationQueued = condition == "transport-publication";
            _entityManager.GetBuffer<DroneTransportPendingReservationElement>(candidates).Add(
                new DroneTransportPendingReservationElement
                {
                    Candidate = new DroneTaskCandidateDecisionElement { Worker = drone },
                    Reservation = new DroneTransportReservation { RemainingQuantity = publicationQueued ? 0 : 3 },
                    PublicationQueued = publicationQueued
                });
        }
        Entity request = Submit(drone, DroneStationOperation.Store);
        RunStages();
        Assert.AreNotEqual(DroneStationRequestStatus.Applied, Result(request));
        Assert.IsTrue(_entityManager.HasComponent<DroneWorker>(drone));
        Assert.IsFalse(_entityManager.HasComponent<ItemIdentity>(drone));
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, _station));
        Assert.AreEqual(condition == "cargo" ? 1 : 0, InventoryTestUtility.Count(_entityManager, drone));
    }

    [Test]
    public void ReturningDrones_CompeteForTheLastDedicatedStackSpace()
    {
        _entityManager.SetComponentData(_station, new Storage(2));
        _entityManager.GetBuffer<StorageSlotElement>(_station).Resize(2, NativeArrayOptions.ClearMemory);
        for (int i = 0; i < 49; i++) Entities.CreateStoredItem(_station, ItemIndex.Drone, 1);
        Entity a = CreateWorker(); Entity b = CreateWorker();
        Entity ra = Submit(a, DroneStationOperation.Store);
        Entity rb = Submit(b, DroneStationOperation.Store);
        RunStages();
        Assert.AreEqual(DroneStationRequestStatus.Applied, Result(ra));
        Assert.AreEqual(DroneStationRequestStatus.NoSpace, Result(rb));
        var inventory = _entityManager.GetBuffer<StorageSlotElement>(_station);
        Assert.AreEqual(50, inventory[1].Quantity);
        Assert.AreEqual(0, inventory[0].Quantity);
        Assert.IsTrue(_entityManager.HasComponent<DroneWorker>(b));
        Assert.AreEqual(50, InventoryTestUtility.Count(_entityManager, _station));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DockingDoesNotUseInventory_AndReleasePreservesPartialBattery(bool automaticRequest)
    {
        Entity drone = CreateWorker();
        _entityManager.SetComponentData(drone, new DroneBatteryState { CurrentCharge = 10f });
        Entity dock = Submit(drone, DroneStationOperation.Dock);
        RunStages();
        Assert.AreEqual(DroneStationRequestStatus.Applied, Result(dock));
        Assert.AreEqual(-1, _entityManager.GetComponentData<DroneDocked>(drone).SlotIndex);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, _station, ItemIndex.Drone));
        Assert.AreEqual(1, _entityManager.GetBuffer<DockedDroneElement>(_station).Length);
        Assert.IsFalse(_entityManager.HasComponent<DisableRendering>(drone));
        Assert.IsFalse(DroneSchedulingUtility.IsIdleWorker(_entityManager, drone, 3));
        Entity release = Submit(drone, DroneStationOperation.Activate);
        if (automaticRequest)
        {
            _entityManager.SetComponentData(drone, new DroneActivityState { Activity = DroneActivityKind.Charging });
            _entityManager.AddComponent<DroneAutomaticStationRequest>(release);
        }
        RunStages();
        Assert.AreEqual(DroneStationRequestStatus.Applied, Result(release));
        Assert.IsFalse(_entityManager.HasComponent<DroneDocked>(drone));
        Assert.AreEqual(10f, _entityManager.GetComponentData<DroneBatteryState>(drone).CurrentCharge);
        Entity dockAgain = Submit(drone, DroneStationOperation.Dock);
        RunStages();
        Assert.AreEqual(DroneStationRequestStatus.Applied, Result(dockAgain));
        _entityManager.SetComponentData(drone, new DroneBatteryState { CurrentCharge = 100f });
        Entity store = Submit(drone, DroneStationOperation.Store);
        RunStages();
        Assert.AreEqual(DroneStationRequestStatus.Applied, Result(store));
        Assert.IsEmpty(_entityManager.GetBuffer<DockedDroneElement>(_station).ToNativeArray(Allocator.Temp).ToArray());
        Assert.AreEqual(1, _entityManager.GetBuffer<StorageSlotElement>(_station)[2].Quantity);
    }

    [Test]
    public void DockedActorBlocksDemolitionUntilRelocationOwnerExists()
    {
        Entity drone = CreateWorker();
        Entity dock = Submit(drone, DroneStationOperation.Dock);
        RunStages();
        Assert.AreEqual(DroneStationRequestStatus.Applied, Result(dock));
        Entity request = DroneTaskRequestUtility.SubmitBuildingDemolition(_entityManager, _station);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BuildingDemolitionCommandSystem>());
        _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>().Update();
        Assert.IsFalse(_entityManager.HasComponent<PendingBuildingDemolition>(_station));
        Assert.IsTrue(_entityManager.Exists(drone));
        Assert.AreEqual(_station, _entityManager.GetComponentData<DroneDocked>(drone).Station);
        Assert.AreEqual(drone, _entityManager.GetBuffer<DockedDroneElement>(_station)[0].Drone);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void StoreRechecksLateCargoOrOccupiedSlot_WithoutExpandingReservedSpace(bool spaceUsed)
    {
        Entity drone = CreateWorker();
        Entity request = Submit(drone, DroneStationOperation.Store);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationLifecycleDecisionSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationLifecycleReservationSystem>());
        Assert.AreEqual(2, _entityManager.GetComponentData<DroneStationDecision>(request).SlotIndex);
        if (spaceUsed)
        {
            for (int i = 0; i < 50; i++) Entities.CreateStoredItem(_station, ItemIndex.Drone, 2);
        }
        else
        {
            Entities.CreateStoredItem(drone, ItemIndex.Iron);
        }
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneItemTransferExecutionSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationLifecycleApplySystem>());
        _end.Update();
        Assert.AreEqual(spaceUsed ? DroneStationRequestStatus.NoSpace : DroneStationRequestStatus.Busy, Result(request));
        Assert.IsTrue(_entityManager.HasComponent<DroneWorker>(drone));
        Assert.IsFalse(_entityManager.HasComponent<ItemIdentity>(drone));
        Assert.AreEqual(spaceUsed ? 50 : 0, InventoryTestUtility.Count(_entityManager, _station));
        Assert.AreEqual(spaceUsed ? 0 : 1, InventoryTestUtility.Count(_entityManager, drone));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MissingDockBuffer_IsNotTreatedAsEmptyAtDemolition(bool hasActor)
    {
        Entity drone = Entity.Null;
        if (hasActor)
        {
            drone = CreateWorker();
            Entity dock = Submit(drone, DroneStationOperation.Dock);
            RunStages();
            Assert.AreEqual(DroneStationRequestStatus.Applied, Result(dock));
        }
        // 정상 Writer가 만드는 상태가 아니라 필수 버퍼 누락을 주입한 내부 정합성 진단 사례다.
        _entityManager.RemoveComponent<DockedDroneElement>(_station);
        Entity request = DroneTaskRequestUtility.SubmitBuildingDemolition(_entityManager, _station);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BuildingDemolitionCommandSystem>());
        _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>().Update();
        Assert.IsFalse(_entityManager.HasComponent<PendingBuildingDemolition>(_station));
        Assert.IsTrue(_entityManager.Exists(_station));
        if (hasActor)
        {
            Assert.IsTrue(_entityManager.Exists(drone));
            Assert.AreEqual(_station, _entityManager.GetComponentData<DroneDocked>(drone).Station);
        }
    }

    [Test]
    public void DisabledStation_PreservesValidDockOwnershipAtFinalSynchronization()
    {
        Entity drone = CreateWorker();
        Entity dock = Submit(drone, DroneStationOperation.Dock);
        RunStages();
        Assert.AreEqual(DroneStationRequestStatus.Applied, Result(dock));
        _entityManager.AddComponent<Disabled>(_station);
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BeltSpatialSyncSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<BuildingSpatialSyncSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ItemSpatialSyncSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ResourceSpatialSyncSystem>());
        var validation = _world.GetOrCreateSystemManaged<WorldInvariantValidationSystem>();
        validation.SetLogDirectory(System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "Temp", "Task93", "InvariantTests")));
        bool paused = UnityEditor.EditorApplication.isPaused;
        try
        {
            validation.Update();
            Assert.AreEqual(0, validation.TotalViolationCount);
            Assert.AreEqual(_station, _entityManager.GetComponentData<DroneDocked>(drone).Station);
            Assert.AreEqual(drone, _entityManager.GetBuffer<DockedDroneElement>(_station)[0].Drone);
        }
        finally
        {
            UnityEditor.EditorApplication.isPaused = paused;
        }
    }
}
