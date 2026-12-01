using PlanetMiner.Tests;
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.LowLevel;
using UnityEngine.TestTools;

public sealed partial class GameWorldSaveTests
{
    [UnityTest]
    public IEnumerator DockRecordsMustAgreeAndBeSlotless()
    {
        string directory = DroneSaveDirectory();
        try
        {
            using var original = Prepare();
            yield return WaitUntilReady(original);
            World source = BeginDroneScenario(original);
            var manager = source.EntityManager;
            Entity main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
            CreateWorker(source, new float3(0.5f, 0.5f, 0f));
            using var workers = manager.CreateEntityQuery(typeof(DroneWorker));
            Entity worker = workers.GetSingletonEntity();
            DroneStationRequestUtility.Submit(manager, worker, main, DroneStationOperation.Dock);
            RunDroneTicksUntil(source, () => manager.HasComponent<DroneDocked>(worker));
            var captured = GameWorldCapture.Capture(manager);
            var savedStation = captured.DroneLogistics.Entities.Single(row => row.Id == captured.World.MainFacilityId);
            Assert.IsTrue(savedStation.TryGet<System.Collections.Generic.List<DockedDroneElement>>(out var savedDocks));
            var savedDock = savedDocks[0];
            savedDocks[0] = new DockedDroneElement { Drone = Entity.Null, SlotIndex = -1 };
            Assert.Throws<InvalidDataException>(() => GameDroneSave.ValidateFileStructure(captured.DroneLogistics));
            savedDocks[0] = savedDock;
            JObject good = LegacyDocument(captured, 3, DateTimeOffset.UnixEpoch);

            foreach (bool missingStationRecord in new[] { true, false })
            {
                var damaged = (JObject)good.DeepClone();
                var rows = (JArray)damaged["droneLogistics"]["entities"];
                if (missingStationRecord)
                {
                    var station = rows.Single(row => (string)row["id"] == (string)good["world"]["mainFacilityId"]);
                    ((JArray)station["state"]["docked"]).Clear();
                }
                else
                {
                    var actor = rows.Single(row => (string)row["kind"] == "Worker");
                    Assert.IsTrue(((JObject)actor["state"]).Remove("docked"));
                }
                Assert.AreEqual(GameSaveStatusEnum.Corrupt, LegacyGameSaveFile.ReadDocument(damaged).Status);
            }

            // 참조가 일치하더라도 정박 기록이 수납 슬롯을 점유할 수 없다.
            var entities = (JArray)good["droneLogistics"]["entities"];
            var roster = entities.Single(row => (string)row["id"] == (string)good["world"]["mainFacilityId"]);
            var drone = entities.Single(row => (string)row["kind"] == "Worker");
            roster["state"]["docked"][0]["SlotIndex"] = 0;
            drone["state"]["docked"]["SlotIndex"] = 0;
            Assert.AreEqual(GameSaveStatusEnum.Corrupt, LegacyGameSaveFile.ReadDocument(good).Status);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [UnityTest]
    public IEnumerator IncompleteTransportRecordsAreRejectedBeforeWorldPublication()
    {
        string directory = DroneSaveDirectory();
        try
        {
            using var original = Prepare();
            yield return WaitUntilReady(original);
            World source = BeginDroneScenario(original);
            var manager = source.EntityManager;
            var cell = new int2(7, 0);
            SpawnBuilding(manager, TestBuildingIds.Storage, cell, DirectionEnum.Up);
            TickDroneWorld(source);
            Entity warehouse = At<Storage>(manager, cell);
            DroneTaskRequestUtility.SubmitCreate(manager, DroneLogisticsTaskKindEnum.StorageExport, warehouse, ItemTypeEnum.Iron, 3);
            using var transports = manager.CreateEntityQuery(typeof(DroneTransportProgress));
            RunDroneTicksUntil(source, () => !transports.IsEmptyIgnoreFilter);

            JObject good = LegacyDocument(GameWorldCapture.Capture(manager), 3, DateTimeOffset.UnixEpoch);
            World previous = World.DefaultGameObjectInjectionWorld;
            foreach (string kind in new[] { "StorageImport", "StorageExport" })
            {
                foreach (string missing in new[] { "transportRequirement", "transportProgress" })
                {
                    var damaged = (JObject)good.DeepClone();
                    var state = (JObject)damaged["droneLogistics"]["entities"].Single(row =>
                        (string)row["state"]["task"]?["Kind"] == "StorageExport")["state"];
                    state["task"]["Kind"] = kind;
                    Assert.IsTrue(state.Remove(missing));
                    var result = LegacyGameSaveFile.ReadDocument(damaged);
                    Assert.AreEqual(GameSaveStatusEnum.Corrupt, result.Status);
                    Assert.IsNull(result.Snapshot);
                    Assert.AreSame(previous, World.DefaultGameObjectInjectionWorld);
                }
            }
            Entity task = transports.GetSingletonEntity();
            manager.RemoveComponent<DroneTransportProgress>(task);
            var validate = Runtime.GetType("GameDroneSaveValidation", true).GetMethod("Validate");
            var failure = Assert.Throws<System.Reflection.TargetInvocationException>(() => validate.Invoke(null, new object[] { manager }));
            Assert.IsInstanceOf<InvalidDataException>(failure.InnerException);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [UnityTest]
    public IEnumerator CancelledConstructionRecoverySurvivesSaveAndReturnsDeliveredIron()
    {
        string directory = DroneSaveDirectory();
        World previous = World.DefaultGameObjectInjectionWorld;
        var loop = PlayerLoop.GetCurrentPlayerLoop();
        World restored = null;
        try
        {
            using var original = Prepare();
            yield return WaitUntilReady(original);
            World source = BeginDroneScenario(original);
            var manager = source.EntityManager;
            Entity main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
            int startingIron = CountCargoTypeInStorage(manager, main, ItemTypeEnum.Iron);
            var cell = new int2(6, 1);
            var storage = BuildingToolWorld.ReadCatalog(manager).Single(entry => entry.Config.BuildingId == TestBuildingIds.Storage).Config;
            CreateWorker(source, new float3(0.5f, 0.5f, 0f));
            BuildingPlacementRequestUtility.Submit(manager, new BuildingPlacementRequest(),
                new[] { new PlacementRequestCandidateElement(storage.BuildingId, storage.Footprint, cell) });
            TickDroneWorld(source);
            Entity site = At<ConstructionSite>(manager, cell);
            RunDroneTicksUntil(source, () => manager.Exists(site) &&
                manager.GetBuffer<ConstructionMaterialRequirementElement>(site, true)[0].DeliveredQuantity > 0);
            int delivered = manager.GetBuffer<ConstructionMaterialRequirementElement>(site, true)[0].DeliveredQuantity;
            BuildingToolWorld.RequestRange(manager, cell, cell);
            TickDroneWorld(source);
            Assert.IsFalse(manager.Exists(site));

            yield return RoundTripBinaryDroneWorld(directory, source, previous, world => restored = world);
            using (var header = new BinaryReader(File.OpenRead(Path.Combine(directory, "snapshot.bin"))))
            {
                header.ReadUInt32();
                Assert.That(header.ReadUInt16(), Is.GreaterThanOrEqualTo(8));
            }
            var loaded = restored.EntityManager;
            using (var items = loaded.CreateEntityQuery(typeof(DroneRecoveryPending)))
            using (var targets = items.ToEntityArray(Allocator.Temp))
            using (var tasks = loaded.CreateEntityQuery(typeof(DroneLogisticsTask)))
            using (var taskData = tasks.ToComponentDataArray<DroneLogisticsTask>(Allocator.Temp))
            {
                Assert.AreEqual(delivered, targets.Length);
                foreach (var item in targets)
                {
                    Assert.AreEqual(DroneRecoveryReasonEnum.ConstructionCancellation, loaded.GetComponentData<DroneRecoveryPending>(item).Reason);
                }
                var recoveries = taskData.Where(task => task.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery).ToArray();
                Assert.IsTrue(recoveries.All(task => task.RecoveryReason == DroneRecoveryReasonEnum.ConstructionCancellation));
                CollectionAssert.AreEquivalent(targets.ToArray(), recoveries.Select(task => task.Target).ToArray());
            }
            Entity restoredMain = ReadSingleton<GameBootstrapState>(loaded).MainFacility;
            RunDroneTicksUntil(restored, () => CountCargoTypeInStorage(loaded, restoredMain, ItemTypeEnum.Iron) == startingIron);
            using var remaining = loaded.CreateEntityQuery(typeof(DroneRecoveryPending));
            Assert.AreEqual(0, remaining.CalculateEntityCount());
            AssertNoDroneSaveViolation(restored);
        }
        finally
        {
            PlayerLoop.SetPlayerLoop(loop);
            World.DefaultGameObjectInjectionWorld = previous;
            restored?.Dispose();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [UnityTest]
    public IEnumerator SavedPickupResultDoesNotCollectTheWorldItemTwice()
    {
        string path = DroneSaveDirectory();
        World previous = World.DefaultGameObjectInjectionWorld;
        var loop = PlayerLoop.GetCurrentPlayerLoop();
        World restored = null;
        try
        {
            using var original = Prepare();
            yield return WaitUntilReady(original);
            World source = BeginDroneScenario(original);
            var manager = source.EntityManager;
            var cell = new int2(4, 4);
            Entity item = CreateLooseItem(source, cell, ItemTypeEnum.Coal);
            CreateWorker(source, new float3(4.5f, 4.5f, 0f));
            DroneTaskRequestUtility.SubmitCreate(manager, DroneLogisticsTaskKindEnum.WorldItemRecovery, item, ItemTypeEnum.Coal);
            RunDroneTicksUntil(source, () => HasPickupResult(manager));
            Assert.IsFalse(manager.Exists(item));
            Assert.AreEqual(1, ReadSingleton<DroneCargoState>(manager).Quantity);
            var action = ReadSingleton<DroneItemTransferResult>(manager).Action;

            yield return RoundTripBinaryDroneWorld(path, source, previous, world => restored = world);
            var loaded = restored.EntityManager;
            var pickup = ReadSingleton<DroneItemTransferResult>(loaded);
            Assert.AreEqual(action.Sequence, pickup.Action.Sequence);
            Assert.AreNotEqual(Entity.Null, pickup.Action.Target);
            Assert.IsFalse(loaded.Exists(pickup.Action.Target));
            Assert.AreEqual(pickup.Action.Sequence,
                loaded.GetComponentData<DroneTaskAssignment>(pickup.Action.Assignment).LastAppliedActionSequence);
            Assert.AreEqual(1, ReadSingleton<DroneCargoState>(loaded).Quantity);

            Entity main = ReadSingleton<GameBootstrapState>(loaded).MainFacility;
            RunDroneTicksUntil(restored, () => CountCargoTypeInStorage(loaded, main, ItemTypeEnum.Coal) == 1);
            Assert.IsFalse(loaded.Exists(pickup.Action.Target));
            for (int tick = 0; tick < 3; tick++)
            {
                TickDroneWorld(restored);
            }
            Assert.AreEqual(1, CountCargoTypeInStorage(loaded, main, ItemTypeEnum.Coal));
            AssertNoDroneSaveViolation(restored);
        }
        finally
        {
            PlayerLoop.SetPlayerLoop(loop);
            World.DefaultGameObjectInjectionWorld = previous;
            restored?.Dispose();
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
    }

    [UnityTest]
    public IEnumerator TransportCargoAndUnpublishedReservationSettleOnlyOnce()
    {
        string path = DroneSaveDirectory();
        World previous = World.DefaultGameObjectInjectionWorld;
        var loop = PlayerLoop.GetCurrentPlayerLoop();
        World restored = null;
        try
        {
            using var original = Prepare();
            yield return WaitUntilReady(original);
            World source = BeginDroneScenario(original);
            var manager = source.EntityManager;
            var sourceCell = new int2(7, 0);
            SpawnBuilding(manager, TestBuildingIds.Storage, sourceCell, DirectionEnum.Up);
            TickDroneWorld(source);
            Entity warehouse = At<Storage>(manager, sourceCell);
            Entity destination = ReadSingleton<GameBootstrapState>(manager).MainFacility;
            int stockBefore = CountCargoTypeInStorage(manager, destination, ItemTypeEnum.Iron);
            var inventory = manager.GetBuffer<StorageSlotElement>(warehouse);
            inventory[0] = new StorageSlotElement(ItemTypeEnum.Iron, 2);
            CreateWorker(source, new float3(7.5f, 0.5f, 0f));
            DroneTaskRequestUtility.SubmitCreate(manager, DroneLogisticsTaskKindEnum.StorageExport, warehouse, ItemTypeEnum.Iron, 3);
            RunDroneTicksUntil(source, () => ReadSingleton<DroneCargoState>(manager).Quantity == 2);
            var assignment = ReadSingleton<DroneTaskAssignment>(manager);
            var progress = manager.GetComponentData<DroneTransportProgress>(assignment.Task);
            Assert.AreEqual(2, progress.ReservedQuantity);
            Assert.AreEqual(0, CountCargoTypeInStorage(manager, warehouse, ItemTypeEnum.Iron));
            progress.ReservedQuantity++;
            manager.SetComponentData(assignment.Task, progress);
            Assert.IsTrue(DroneTargetPointUtility.TryGetTargetPoint(manager, assignment.Destination, out var target));
            var leg = new DroneMovementDecision
            {
                Purpose = DroneFlightPurposeEnum.Task,
                Target = target,
                Assignment = manager.GetComponentData<DroneWorkerAssignment>(assignment.Worker).Assignment,
                AssignmentRevision = assignment.Revision,
                Action = assignment.NextAction
            };
            const double pendingDistance = 0.00000037d;
            manager.SetComponentData(assignment.Worker, new DroneMovementState
            {
                PendingLeg = new DroneFlightLeg(leg), PendingDistance = pendingDistance
            });
            using (var candidates = manager.CreateEntityQuery(typeof(DroneTransportPendingReservationElement)))
            {
                manager.GetBuffer<DroneTransportPendingReservationElement>(candidates.GetSingletonEntity()).Add(
                    new DroneTransportPendingReservationElement
                    {
                        Candidate = new DroneTaskCandidateDecisionElement
                        {
                            Task = assignment.Task, Destination = assignment.Destination, ItemType = assignment.ItemType
                        },
                        Reservation = new DroneTransportReservation { Task = assignment.Task, RemainingQuantity = 1 }
                    });
            }

            yield return RoundTripBinaryDroneWorld(path, source, previous, world => restored = world);
            var loaded = restored.EntityManager;
            var resumed = ReadSingleton<DroneTaskAssignment>(loaded);
            leg.Assignment = loaded.GetComponentData<DroneWorkerAssignment>(resumed.Worker).Assignment;
            var movement = loaded.GetComponentData<DroneMovementState>(resumed.Worker);
            Assert.AreEqual(pendingDistance, movement.PendingDistance);
            Assert.IsTrue(movement.PendingLeg.Matches(leg));
            Assert.AreEqual(At<Storage>(loaded, sourceCell), resumed.Source);
            Assert.AreEqual(ReadSingleton<GameBootstrapState>(loaded).MainFacility, resumed.Destination);
            Assert.AreEqual(assignment.OriginalTaskCreationSequence, resumed.OriginalTaskCreationSequence);
            Assert.AreEqual(assignment.Revision, resumed.Revision);
            Assert.AreEqual(ItemTypeEnum.Iron, ReadSingleton<DroneCargoState>(loaded).ItemType);
            Assert.AreEqual(3, loaded.GetComponentData<DroneTransportProgress>(resumed.Task).ReservedQuantity);
            Assert.AreEqual(2, ReadSingleton<DroneTransportReservation>(loaded).RemainingQuantity);
            Assert.AreEqual(2, ReadSingleton<DroneCargoState>(loaded).Quantity);
            TickDroneWorld(restored);
            Assert.LessOrEqual(loaded.GetComponentData<DroneTransportProgress>(resumed.Task).ReservedQuantity, 2);

            Entity main = ReadSingleton<GameBootstrapState>(loaded).MainFacility;
            RunDroneTicksUntil(restored, () => CountCargoTypeInStorage(loaded, main, ItemTypeEnum.Iron) == stockBefore + 2);
            for (int tick = 0; tick < 3; tick++)
            {
                TickDroneWorld(restored);
            }
            var completed = loaded.GetComponentData<DroneTransportProgress>(resumed.Task);
            Assert.AreEqual(2, completed.DeliveredQuantity);
            Assert.AreEqual(0, completed.ReservedQuantity);
            Assert.AreEqual(stockBefore + 2, CountCargoTypeInStorage(loaded, main, ItemTypeEnum.Iron));
            AssertNoDroneSaveViolation(restored);
        }
        finally
        {
            PlayerLoop.SetPlayerLoop(loop);
            World.DefaultGameObjectInjectionWorld = previous;
            restored?.Dispose();
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
    }

    [UnityTest]
    public IEnumerator ConfirmedDemolitionAndRefundCargoResumeWithoutDuplicateRefund()
    {
        string path = DroneSaveDirectory();
        World previous = World.DefaultGameObjectInjectionWorld;
        var loop = PlayerLoop.GetCurrentPlayerLoop();
        World confirmed = null;
        World carrying = null;
        try
        {
            using var original = Prepare();
            yield return WaitUntilReady(original);
            World source = BeginDroneScenario(original);
            var manager = source.EntityManager;
            var targetCell = new int2(6, 0);
            SpawnBuilding(manager, TestBuildingIds.Storage, targetCell, DirectionEnum.Up);
            TickDroneWorld(source);
            Entity target = At<Storage>(manager, targetCell);
            int before = CountCargoTypeInStorage(manager, ReadSingleton<GameBootstrapState>(manager).MainFacility, ItemTypeEnum.Iron);
            int cost = ConstructionCost(manager, target, ItemTypeEnum.Iron);
            Assert.Greater(cost, 0);
            CreateWorker(source, new float3(6.5f, 0.5f, 0f));
            DroneTaskRequestUtility.SubmitBuildingDemolition(manager, target);
            RunDroneTicksUntil(source, () => HasSingleton<BuildingDemolitionExecutionRequest>(manager));
            Entity sourceTask = manager.GetComponentData<PendingBuildingDemolition>(target).Task;
            ulong taskSequence = manager.GetComponentData<DroneLogisticsTask>(sourceTask).CreationSequence;
            const string taskName = "Task / BuildingDemolition";
            Assert.AreEqual(taskName, manager.GetName(sourceTask));
            using (var workers = manager.CreateEntityQuery(typeof(DroneWorker)))
            {
                Assert.AreEqual("Drone / Worker", manager.GetName(workers.GetSingletonEntity()));
            }

            // 실행 요청이 있는 철거 root는 첫 EndBuilding 이전에도 빈 환급 버퍼를 소유한다.
            foreach (var missing in new[] { "refund", "demolitionProgress" })
            {
                var document = LegacyDocument(GameWorldCapture.Capture(manager), 3, DateTimeOffset.UnixEpoch);
                var taskState = (JObject)((JArray)document["droneLogistics"]["entities"]).Single(row =>
                    (string)row["state"]["task"]?["Kind"] == "BuildingDemolition")["state"];
                Assert.IsTrue(taskState.Remove(missing));
                Assert.AreEqual(GameSaveStatusEnum.Corrupt, LegacyGameSaveFile.ReadDocument(document).Status);
                Directory.CreateDirectory(path);
                string legacyPath = Path.Combine(path, LegacyGameSaveFile.PrimaryName);
                File.WriteAllText(legacyPath, document.ToString());
                GameSaveStatusEnum converted = default;
                var sceneGuid = new Unity.Entities.Hash128(UnityEditor.AssetDatabase.AssetPathToGUID("Assets/Scenes/V2 Test Scene/sub.unity"));
                yield return GameSaveMigration.Convert(path, sceneGuid, status => converted = status);
                Assert.AreEqual(GameSaveStatusEnum.Corrupt, converted);
                Assert.IsFalse(File.Exists(Path.Combine(path, GameSaveSlot.PrimaryName)));
                var damaged = GameWorldCapture.Capture(manager);
                var taskRow = damaged.DroneLogistics.Entities.Single(row => row.Has<BuildingDemolitionExecutionRequest>());
                Type field = missing == "refund" ? typeof(System.Collections.Generic.List<DroneDemolitionRefundElement>) : typeof(DroneDemolitionProgress);
                Assert.IsTrue(taskRow.Fields.Remove(field));
                using var output = new MemoryStream();
                Assert.Throws<InvalidDataException>(() => GameWorldBinarySnapshot.Write(output, damaged, DateTimeOffset.UnixEpoch));
            }

            yield return RoundTripBinaryDroneWorld(path, source, previous, world => confirmed = world);
            var afterConfirm = confirmed.EntityManager;
            Entity liveTarget = At<Storage>(afterConfirm, targetCell);
            Entity root = afterConfirm.GetComponentData<PendingBuildingDemolition>(liveTarget).Task;
            Assert.IsTrue(afterConfirm.HasComponent<BuildingDemolitionExecutionRequest>(root));
            Assert.AreEqual(taskName, afterConfirm.GetName(root));
            Assert.AreEqual(taskSequence, afterConfirm.GetComponentData<DroneLogisticsTask>(root).CreationSequence);
            using (var workers = afterConfirm.CreateEntityQuery(typeof(DroneWorker)))
            {
                Assert.AreEqual("Drone / Worker", afterConfirm.GetName(workers.GetSingletonEntity()));
            }
            Entity confirmedMain = ReadSingleton<GameBootstrapState>(afterConfirm).MainFacility;
            Assert.Greater(afterConfirm.GetBuffer<DroneStationReservedSlotElement>(confirmedMain, true).Length, 0);
            TickDroneWorld(confirmed);
            Assert.IsFalse(afterConfirm.Exists(liveTarget));
            Assert.AreEqual(cost, ReadSingleton<DroneCargoState>(afterConfirm).Quantity);

            yield return RoundTripBinaryDroneWorld(path, confirmed, confirmed, world => carrying = world);
            var loaded = carrying.EntityManager;
            Entity main = ReadSingleton<GameBootstrapState>(loaded).MainFacility;
            Assert.AreEqual(before, CountCargoTypeInStorage(loaded, main, ItemTypeEnum.Iron));
            Assert.AreEqual(cost, ReadSingleton<DroneCargoState>(loaded).Quantity);
            RunDroneTicksUntil(carrying, () => CountCargoTypeInStorage(loaded, main, ItemTypeEnum.Iron) == before + cost);
            for (int tick = 0; tick < 3; tick++)
            {
                TickDroneWorld(carrying);
            }
            Assert.AreEqual(before + cost, CountCargoTypeInStorage(loaded, main, ItemTypeEnum.Iron));
            Assert.AreEqual(0, loaded.GetBuffer<DroneStationReservedSlotElement>(main, true).Length);
            AssertNoDroneSaveViolation(carrying);
        }
        finally
        {
            PlayerLoop.SetPlayerLoop(loop);
            World.DefaultGameObjectInjectionWorld = previous;
            carrying?.Dispose();
            confirmed?.Dispose();
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
    }

    [UnityTest]
    public IEnumerator RelocationStoreResultStillCompletesAfterItsDroneWasDestroyed()
    {
        string path = DroneSaveDirectory();
        World previous = World.DefaultGameObjectInjectionWorld;
        var loop = PlayerLoop.GetCurrentPlayerLoop();
        World restored = null;
        try
        {
            using var original = Prepare();
            yield return WaitUntilReady(original);
            World source = BeginDroneScenario(original);
            var manager = source.EntityManager;
            var cell = new int2(6, 1);
            SpawnBuilding(manager, TestBuildingIds.DroneStation, cell, DirectionEnum.Up);
            TickDroneWorld(source);
            Entity station = At<DroneStation>(manager, cell);
            var stock = manager.GetBuffer<StorageSlotElement>(station);
            stock[stock.Length - 1] = new StorageSlotElement(ItemTypeEnum.Drone, 1);
            DroneTaskRequestUtility.SubmitBuildingDemolition(manager, station);
            RunDroneTicksUntil(source, () => FindRelocationStoreResult(manager) != Entity.Null);
            Entity completedRequest = FindRelocationStoreResult(manager);
            var result = manager.GetComponentData<DroneStationResult>(completedRequest);
            Assert.AreNotEqual(Entity.Null, result.Drone);
            Assert.IsFalse(manager.Exists(result.Drone));
            var reservations = manager.GetBuffer<DroneStationReservedSlotElement>(result.Station, true);
            Assert.IsTrue(reservations.IsEmpty, "The claim must leave together with the stored quantity.");

            yield return RoundTripBinaryDroneWorld(path, source, previous, world => restored = world);
            var loaded = restored.EntityManager;
            Entity restoredStation = At<DroneStation>(loaded, cell);
            Entity root = loaded.GetComponentData<PreparingStationDemolition>(restoredStation).Task;
            var member = loaded.GetBuffer<DroneStationRelocationMemberElement>(root, true)[0];
            Entity request = FindRelocationStoreResult(loaded);
            var restoredResult = loaded.GetComponentData<DroneStationResult>(request);
            Assert.AreEqual(request, member.Request);
            Assert.AreEqual(member.Drone, restoredResult.Drone);
            Assert.AreNotEqual(Entity.Null, member.Drone);
            Assert.IsFalse(loaded.Exists(member.Drone));
            Assert.AreEqual(1, CountCargoTypeInStorage(loaded, restoredResult.Station, ItemTypeEnum.Drone));
            Assert.IsTrue(loaded.GetBuffer<DroneStationReservedSlotElement>(restoredResult.Station, true).IsEmpty);

            TickDroneWorld(restored);
            Assert.AreEqual(1, loaded.GetComponentData<PreparingStationDemolition>(restoredStation).CompletedCount);
            Assert.IsFalse(loaded.Exists(request));
            Assert.AreEqual(0, loaded.GetBuffer<DroneStationReservedSlotElement>(restoredResult.Station, true).Length);
            AssertNoDroneSaveViolation(restored);
        }
        finally
        {
            PlayerLoop.SetPlayerLoop(loop);
            World.DefaultGameObjectInjectionWorld = previous;
            restored?.Dispose();
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
    }

    private static readonly bool[] NormalReturnModes = { false, true };

    [UnityTest]
    public IEnumerator BinarySaveRestoresPendingReturnDistanceAndStation([ValueSource(nameof(NormalReturnModes))] bool normalReturn)
    {
        string directory = DroneSaveDirectory();
        World previous = World.DefaultGameObjectInjectionWorld;
        var loop = PlayerLoop.GetCurrentPlayerLoop();
        World restored = null;
        try
        {
            using var original = Prepare();
            yield return WaitUntilReady(original);
            World source = BeginDroneScenario(original);
            var manager = source.EntityManager;
            CreateWorker(source, new float3(4.5f, 0.5f, 0f));
            using var workers = manager.CreateEntityQuery(typeof(DroneWorker));
            Entity worker = workers.GetSingletonEntity();
            const double pendingDistance = 0.0001234567890123d;
            double flightCharge = normalReturn ? 0.5d + 1e-10d : 0d;
            float charge = (float)flightCharge;
            manager.SetComponentData(worker, new DroneBatteryState { CurrentCharge = charge, FlightChargeRemainder = flightCharge - charge });
            manager.SetComponentData(worker, new DroneMovementState
            {
                ReturnStation = ReadSingleton<GameBootstrapState>(manager).MainFacility,
                IsNormalReturn = normalReturn,
                PendingDistance = pendingDistance
            });

            yield return RoundTripBinaryDroneWorld(directory, source, previous, world => restored = world);
            var loaded = restored.EntityManager;
            using var restoredWorkers = loaded.CreateEntityQuery(typeof(DroneWorker));
            Entity restoredWorker = restoredWorkers.GetSingletonEntity();
            var movement = loaded.GetComponentData<DroneMovementState>(restoredWorker);
            Assert.AreEqual(pendingDistance, movement.PendingDistance);
            Assert.AreEqual(normalReturn, movement.IsNormalReturn);
            Assert.AreEqual(flightCharge, loaded.GetComponentData<DroneBatteryState>(restoredWorker).AvailableFlightCharge);
            Assert.AreEqual(charge, loaded.GetComponentData<DroneBatteryState>(restoredWorker).CurrentCharge);
            Assert.AreEqual(ReadSingleton<GameBootstrapState>(loaded).MainFacility, movement.ReturnStation);

            var saved = GameWorldCapture.Capture(manager).DroneLogistics;
            JObject legacy = GameDroneLegacyJson.Write(saved);
            var legacyWorker = legacy["entities"].Single(row => (string)row["kind"] == "Worker");
            Assert.IsNull(legacyWorker["state"]["movement"][nameof(DroneMovementState.PendingDistance)]);
            Assert.IsNull(legacyWorker["state"]["movement"][nameof(DroneMovementState.PendingLeg)]);
            var legacyRow = GameDroneLegacyJson.Read(legacy).Entities.Single(row => row.Kind == SavedDroneKindEnum.Worker);
            Assert.IsTrue(legacyRow.TryGet<DroneMovementState>(out var legacyMovement));
            Assert.AreEqual(0d, legacyMovement.PendingDistance);
            Assert.IsTrue(legacyRow.TryGet<DroneBatteryState>(out var legacyBattery));
            Assert.AreEqual(0d, legacyBattery.FlightChargeRemainder);

            var workerRow = saved.Entities.Single(row => row.Kind == SavedDroneKindEnum.Worker);
            Assert.IsTrue(workerRow.TryGet<DroneMovementState>(out var damaged));
            foreach (double invalid in new[] { -1d, double.NaN, double.PositiveInfinity })
            {
                damaged.PendingDistance = invalid;
                workerRow.Fields[typeof(DroneMovementState)] = damaged;
                Assert.Throws<InvalidDataException>(() => GameDroneSave.ValidateFileStructure(saved));
            }
            damaged.PendingDistance = pendingDistance;
            workerRow.Fields[typeof(DroneMovementState)] = damaged;
            Assert.IsTrue(workerRow.TryGet<DroneBatteryState>(out var damagedBattery));
            foreach (double invalid in new[] { -1d, double.NaN, double.PositiveInfinity, double.MaxValue, 10d })
            {
                damagedBattery.FlightChargeRemainder = invalid;
                workerRow.Fields[typeof(DroneBatteryState)] = damagedBattery;
                Assert.Throws<InvalidDataException>(() => GameDroneSave.ValidateFileStructure(saved));
            }
        }
        finally
        {
            PlayerLoop.SetPlayerLoop(loop);
            World.DefaultGameObjectInjectionWorld = previous;
            restored?.Dispose();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Test]
    public void EarlierBinaryMovementRecordsKeepTheirDistanceAndNextFieldAligned()
    {
        const double pendingDistance = 0.00123d;
        for (ushort version = 4; version <= 10; version++)
        {
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes, System.Text.Encoding.UTF8, leaveOpen: true);
            writer.Write(25.5f);   // CurrentCharge
            writer.Write(1e-10d);  // FractionalCharge
            writer.Write(0);       // ChargingStation
            writer.Write(3);       // ReturnStation
            writer.Write(true);    // IsNormalReturn
            if (version >= 9) writer.Write(pendingDistance);
            if (version >= 10) writer.Write((int)DroneFlightPurposeEnum.None);
            writer.Write(true);    // movementResult 존재 플래그
            bytes.Position = 0;
            using var reader = new BinaryReader(bytes);
            var archive = new GameSnapshotArchive(reader, version);
            var battery = new DroneBatteryState();
            GameDroneBinaryLayout.Fields(archive, ref battery);
            Assert.AreEqual(25.5d, battery.AvailableFlightCharge);
            Assert.AreEqual(0d, battery.FlightChargeRemainder);
            Assert.AreEqual(1e-10d, battery.FractionalCharge);
            var movement = new DroneMovementState();
            GameDroneBinaryLayout.Fields(archive, ref movement);
            Assert.AreEqual(new Entity { Index = 3 }, movement.ReturnStation);
            Assert.IsTrue(movement.IsNormalReturn);
            Assert.AreEqual(version >= 9 ? pendingDistance : 0d, movement.PendingDistance);
            Assert.AreEqual(DroneFlightPurposeEnum.None, movement.PendingLeg.Purpose);
            Assert.IsTrue(reader.ReadBoolean());
            Assert.AreEqual(bytes.Length, bytes.Position);
        }
    }

    [TestCase(DroneFlightPurposeEnum.ChargingStop)]
    [TestCase(DroneFlightPurposeEnum.StationRelocation)]
    public void FlightLegBinaryRecordRemapsStationAndWorkReferences(DroneFlightPurposeEnum purpose)
    {
        var station = new Entity { Index = 4 };
        var work = new Entity { Index = 8 };
        bool charging = purpose == DroneFlightPurposeEnum.ChargingStop;
        var decision = new DroneMovementDecision
        {
            Purpose = purpose, Target = new float2(262144.5f, -0.5f), Station = station,
            Assignment = charging ? work : Entity.Null, AssignmentRevision = charging ? 7u : 0u,
            Action = charging ? DroneActionKindEnum.StoreCargo : DroneActionKindEnum.None,
            RelocationDestination = charging ? Entity.Null : work
        };
        var original = new DroneMovementState { PendingDistance = 0.023d, PendingLeg = new DroneFlightLeg(decision) };
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, System.Text.Encoding.UTF8, leaveOpen: true);
        GameDroneBinaryLayout.Fields(new GameSnapshotArchive(writer), ref original);
        bytes.Position = 0;
        using var reader = new BinaryReader(bytes);
        var restored = new DroneMovementState();
        GameDroneBinaryLayout.Fields(new GameSnapshotArchive(reader), ref restored);
        Assert.AreEqual(bytes.Length, bytes.Position);
        Entity Remap(Entity id) => id == Entity.Null ? Entity.Null : new Entity { Index = id.Index + 100, Version = 1 };
        GameDroneBinaryLayout.Fields(new GameSnapshotArchive(Remap), ref restored);
        decision.Station = Remap(decision.Station);
        decision.Assignment = Remap(decision.Assignment);
        decision.RelocationDestination = Remap(decision.RelocationDestination);
        Assert.AreEqual(original.PendingDistance, restored.PendingDistance);
        Assert.IsTrue(restored.PendingLeg.Matches(decision));
    }

    [UnityTest]
    public IEnumerator BinarySnapshotRejectsTruncationUnsupportedVersionAndTrailingBytes()
    {
        using var setup = Prepare();
        yield return WaitUntilReady(setup);
        World source = BeginDroneScenario(setup);
        using var stream = new MemoryStream();
        WriteBinarySnapshot(stream, source.EntityManager, DateTimeOffset.UnixEpoch);
        byte[] bytes = stream.ToArray();
        Assert.AreEqual("PMSV", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));

        using var header = new BinaryReader(new MemoryStream(bytes));
        header.ReadUInt32();
        header.ReadUInt16();
        header.ReadInt64();
        var archive = new GameSnapshotArchive(header);
        string contentVersion = null;
        int generatorVersion = 0;
        archive.Value(ref contentVersion);
        archive.Value(ref generatorVersion);
        for (byte section = 1; section <= 4; section++)
        {
            Assert.AreEqual(section, header.ReadByte());
            int length = header.ReadInt32();
            header.BaseStream.Position += length;
        }
        int lengthWithoutFluids = (int)header.BaseStream.Position;
        foreach (byte version in new byte[] { 4, 5 })
        {
            var previousVersion = new byte[lengthWithoutFluids];
            Array.Copy(bytes, previousVersion, previousVersion.Length);
            previousVersion[4] = version;
            using var supported = new MemoryStream(previousVersion);
            var previousSnapshot = (GameWorldSnapshot)ReadBinarySnapshot(supported, out var timestamp);
            Assert.AreEqual(DateTimeOffset.UnixEpoch, timestamp);
            Assert.AreEqual(version == 5, previousSnapshot.RecordsBeltEntryDirections);
            Assert.IsNull(previousSnapshot.Fluids);
        }

        using var legacyFluidSection = new MemoryStream();
        using (var payload = new BinaryWriter(legacyFluidSection, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            payload.Write(true); // 유체 섹션이 있다.
            payload.Write(false); // 샘 기록이 없다.
            payload.Write(0); // 샘 좌표 목록.
            payload.Write(10UL); // 연결 순번 상한.
            payload.Write(0); // 건물 버퍼 목록.
            payload.Write(0); // 공사 현장 목록.
            payload.Write(0); // 배관망 목록.
            payload.Write(2); // 같은 인접 설비에 닿는 이전 포트 두 곳.
            var fields = new GameSnapshotArchive(payload);
            string producer = "producer";
            string tank = "tank";
            fields.Value(ref producer);
            payload.Write(0);
            fields.Value(ref tank);
            payload.Write(9UL);
            fields.Value(ref producer);
            payload.Write(1);
            fields.Value(ref tank);
            payload.Write(4UL);
        }
        using var legacy = new MemoryStream();
        legacy.Write(bytes, 0, lengthWithoutFluids);
        using (var legacyWriter = new BinaryWriter(legacy, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            legacyWriter.Write((byte)5);
            legacyWriter.Write((int)legacyFluidSection.Length);
            legacyFluidSection.WriteTo(legacy);
        }
        legacy.Position = 4;
        legacy.WriteByte(6);
        legacy.Position = 0;
        var migrated = GameWorldBinarySnapshot.Read(legacy, out _);
        Assert.AreEqual(1, migrated.Fluids.Connections.Count);
        Assert.AreEqual(4UL, migrated.Fluids.Connections[0].Order);
        Assert.AreEqual("producer", migrated.Fluids.Connections[0].BuildingId);
        Assert.AreEqual("tank", migrated.Fluids.Connections[0].StorageId);
        CollectionAssert.AreEqual(new[] { ("producer", "tank", 0), ("producer", "tank", 1) }, migrated.Fluids.LegacyPorts);

        using var truncated = new MemoryStream(bytes, 0, bytes.Length - 1);
        var failure = Assert.Throws<TargetInvocationException>(() => ReadBinarySnapshot(truncated, out _));
        Assert.IsInstanceOf<EndOfStreamException>(failure.InnerException);

        foreach (byte version in new byte[] { 1, 2, 3, GameWorldBinarySnapshot.CurrentSchemaVersion + 1 })
        {
            byte[] unsupportedVersion = (byte[])bytes.Clone();
            unsupportedVersion[4] = version;
            using var unsupported = new MemoryStream(unsupportedVersion);
            failure = Assert.Throws<TargetInvocationException>(() => ReadBinarySnapshot(unsupported, out _));
            Assert.IsInstanceOf<NotSupportedException>(failure.InnerException);
        }

        stream.WriteByte(0);
        stream.Position = 0;
        failure = Assert.Throws<TargetInvocationException>(() => ReadBinarySnapshot(stream, out _));
        Assert.IsInstanceOf<InvalidDataException>(failure.InnerException);
    }

    private static IEnumerator RoundTripBinaryDroneWorld(string directory, World source, World previous, Action<World> completed)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "snapshot.bin");
        var savedAt = new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero);
        using (var output = File.Create(path))
        {
            WriteBinarySnapshot(output, source.EntityManager, savedAt);
        }
        object snapshot;
        using (var input = File.OpenRead(path))
        {
            snapshot = ReadBinarySnapshot(input, out DateTimeOffset timestamp);
            Assert.AreEqual(savedAt, timestamp);
        }
        using var setup = Prepare();
        yield return WaitUntilReady(setup);
        completed((World)Invoke(setup, "RestoreAndActivate", snapshot, previous));
    }

    private static void WriteBinarySnapshot(Stream output, EntityManager manager, DateTimeOffset timestamp)
    {
        object snapshot = Runtime.GetType("GameWorldCapture", true).GetMethod("Capture").Invoke(null, new object[] { manager });
        Runtime.GetType("GameWorldBinarySnapshot", true).GetMethod("Write").Invoke(null, new object[] { output, snapshot, timestamp });
    }

    private static object ReadBinarySnapshot(Stream input, out DateTimeOffset timestamp)
    {
        var args = new object[] { input, default(DateTimeOffset) };
        object result = Runtime.GetType("GameWorldBinarySnapshot", true).GetMethod("Read").Invoke(null, args);
        timestamp = (DateTimeOffset)args[1];
        return result;
    }

    private static World BeginDroneScenario(IDisposable preparation)
    {
        World world = PreparedWorld(preparation);
        var manager = world.EntityManager;
        using (var gate = manager.CreateEntityQuery(typeof(GameSessionStartPending)))
        {
            manager.DestroyEntity(gate.GetSingletonEntity());
        }
        Invoke(preparation, "AdvanceInitialization");
        TickDroneWorld(world);
        RemoveStartingDrones(manager);
        return world;
    }

    private static void TickDroneWorld(World world)
    {
        world.SetTime(new Unity.Core.TimeData(world.Time.ElapsedTime + 0.2, 0.2f));
        world.GetExistingSystemManaged<GameSimulationGroup>().Update();
        world.EntityManager.CompleteAllTrackedJobs();
    }

    private static void RunDroneTicksUntil(World world, Func<bool> condition)
    {
        for (int tick = 0; tick < 180 && !condition(); tick++)
        {
            TickDroneWorld(world);
        }
        Assert.IsTrue(condition(), "Expected drone phase boundary was not reached.");
    }

    private static Entity CreateLooseItem(World world, int2 cell, ItemTypeEnum type)
    {
        var manager = world.EntityManager;
        using var query = manager.CreateEntityQuery(typeof(ItemPrefabDatabase), typeof(ItemPrefabElement));
        Assert.IsTrue(PrefabLookupUtility.TryGetItemPrefab(manager.GetBuffer<ItemPrefabElement>(query.GetSingletonEntity(), true), type, out Entity prefab));
        var end = world.GetExistingSystemManaged<EndBuildingEntityCommandBufferSystem>();
        var ecb = end.CreateCommandBuffer();
        ItemLifecycleUtility.SpawnPrefabItem(ref ecb, prefab, type, cell);
        end.Update();
        world.GetExistingSystemManaged<SynchronizationGroup>().Update();
        return At<ItemIdentity>(manager, cell);
    }

    private static void CreateWorker(World world, float3 position)
    {
        var end = world.GetExistingSystemManaged<EndSimulationEntityCommandBufferSystem>();
        var ecb = end.CreateCommandBuffer();
        float maximum = ReadSingleton<DroneBatteryConfig>(world.EntityManager).MaximumCharge;
        Assert.IsTrue(DroneSpawnUtility.TrySpawnActiveDrone(world.EntityManager, ref ecb, position, maximum, out _, out string error), error);
        end.Update();
    }

    private static bool HasPickupResult(EntityManager manager)
    {
        using var query = manager.CreateEntityQuery(typeof(DroneItemTransferResult));
        using var results = query.ToComponentDataArray<DroneItemTransferResult>(Allocator.Temp);
        foreach (var value in results)
        {
            if (value.Action.Kind == DroneActionKindEnum.RecoverWorldItem && value.MovedQuantity > 0)
            {
                return true;
            }
        }
        return false;
    }

    private static Entity FindRelocationStoreResult(EntityManager manager)
    {
        using var query = manager.CreateEntityQuery(typeof(DroneStationRelocationRequest), typeof(DroneStationResult));
        using var entities = query.ToEntityArray(Allocator.Temp);
        foreach (Entity request in entities)
        {
            var result = manager.GetComponentData<DroneStationResult>(request);
            if (result.Operation == DroneStationOperation.Store && result.Drone != Entity.Null && !manager.Exists(result.Drone))
            {
                return request;
            }
        }
        return Entity.Null;
    }

    private static int CountCargoTypeInStorage(EntityManager manager, Entity storage, ItemTypeEnum item)
    {
        int count = 0;
        foreach (var slot in manager.GetBuffer<StorageSlotElement>(storage, true))
        {
            if (slot.ItemType == item)
            {
                count += slot.Quantity;
            }
        }
        return count;
    }

    private static int ConstructionCost(EntityManager manager, Entity target, ItemTypeEnum item)
    {
        int id = manager.GetComponentData<BuildingIdentity>(target).BuildingId;
        using var query = manager.CreateEntityQuery(typeof(BuildingConstructionMaterialElement));
        foreach (var entry in manager.GetBuffer<BuildingConstructionMaterialElement>(query.GetSingletonEntity(), true))
        {
            if (entry.BuildingId == id && entry.ItemType == item)
            {
                return entry.Quantity;
            }
        }
        return 0;
    }

    private static T ReadSingleton<T>(EntityManager manager) where T : unmanaged, IComponentData
    {
        using var query = manager.CreateEntityQuery(typeof(T));
        return query.GetSingleton<T>();
    }

    private static bool HasSingleton<T>(EntityManager manager) where T : unmanaged, IComponentData
    {
        using var query = manager.CreateEntityQuery(typeof(T));
        return query.CalculateEntityCount() == 1;
    }

    private static void AssertNoDroneSaveViolation(World world)
    {
        Assert.IsFalse(SimulationFailureUtility.HasFatalError(world.EntityManager));
        Assert.AreEqual(0, world.GetExistingSystemManaged<WorldInvariantValidationSystem>().TotalViolationCount);
    }

    private static string DroneSaveDirectory() =>
        Path.Combine(Path.GetTempPath(), "PlanetMinerDroneSave-" + Guid.NewGuid().ToString("N"));
}
