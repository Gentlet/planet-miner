using System;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>작업 명령/자동 생성 차단/기존 Drone 그룹 및 EndSimulation의 회귀. 실제 이동/충전은 실행하지 않는다.</summary>
public class DroneTaskRequestTests : EcsWorldTestFixture
{
    public enum RecoveryTargetChange
    {
        Stored,
        BeltCreated,
        Destroyed
    }

    private GameSimulationGroup _game;
    private DroneSimulationGroup _drone;
    private DroneDecisionGroup _decision;
    private DroneReservationGroup _reservation;
    private DroneExecutionGroup _execution;
    private DroneStateApplyGroup _apply;
    private EndSimulationEntityCommandBufferSystem _end;
    private Entity _candidates;
    public override void SetUp()
    {
        base.SetUp();
        DroneTaskNetworkTestUtility.PrepareWideNetwork(_entityManager);
        CreateGameplayPrefabDatabases();
        Entities.PrepareSimulationConfiguration();
        _candidates = DroneSchedulingUtility.GetOrCreateCandidates(_entityManager);
        _game = _world.GetOrCreateSystemManaged<GameSimulationGroup>();
        _drone = _world.GetOrCreateSystemManaged<DroneSimulationGroup>();
        _decision = _world.GetOrCreateSystemManaged<DroneDecisionGroup>();
        _reservation = _world.GetOrCreateSystemManaged<DroneReservationGroup>();
        _execution = _world.GetOrCreateSystemManaged<DroneExecutionGroup>();
        _apply = _world.GetOrCreateSystemManaged<DroneStateApplyGroup>();
        _end = _world.GetOrCreateSystemManaged<EndSimulationEntityCommandBufferSystem>();
        var commit = _world.GetOrCreateSystemManaged<SimulationCommitGroup>();
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskDecisionSystem>());
        _reservation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskReservationSystem>());
        _execution.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskExecutionSystem>());
        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskLifecycleApplySystem>());
        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskAssignmentPublishSystem>());
        _drone.AddSystemToUpdateList(_decision);
        _drone.AddSystemToUpdateList(_reservation);
        _drone.AddSystemToUpdateList(_execution);
        _drone.AddSystemToUpdateList(_apply);
        commit.AddSystemToUpdateList(_end);
        _game.AddSystemToUpdateList(_drone);
        _game.AddSystemToUpdateList(commit);
        _decision.SortSystems();
        _reservation.SortSystems();
        _execution.SortSystems();
        _apply.SortSystems();
        _drone.SortSystems();
        commit.SortSystems();
        _game.SortSystems();
    }

    [Test]
    public void NonTransportAreaMetadata_DoesNotDuplicateSameTickAutomaticRecovery()
    {
        Site();
        Entity item = WorldItem(int2.zero);
        Entity request = DroneTaskRequestUtility.Submit(_entityManager, new DroneTaskRequest
        {
            Operation = DroneTaskRequestOperationEnum.Create, Kind = DroneLogisticsTaskKindEnum.WorldItemRecovery,
            Target = item, ItemType = ItemTypeEnum.Iron, Area = DroneTransportAreaEnum.Product,
            Purpose = DroneTransportPurposeEnum.ResearchRecovery
        });
        _game.Update();
        Entity root = Result(request).Task;
        using var tasks = _entityManager.CreateEntityQuery(typeof(DroneLogisticsTask));
        using var values = tasks.ToComponentDataArray<DroneLogisticsTask>(Allocator.Temp);
        int recoveries = 0;
        foreach (var task in values)
        {
            if (task.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery) recoveries++;
        }
        Assert.AreEqual(1, recoveries);
        Assert.AreEqual(item, _entityManager.GetComponentData<DroneLogisticsTask>(root).Target);
    }

    private Entity Site()
    {
        Entity site = _entityManager.CreateEntity();
        _entityManager.AddComponentData(site, new ConstructionSite(targetBuildingId: TestBuildingIds.Storage));

        _entityManager.AddComponentData(site, new GridPosition(int2.zero));
        _entityManager.AddComponentData(site, new BuildingFootprint(new int2(1, 1)));
        _entityManager.AddComponentData(site, new Direction(DirectionEnum.Up));
        _entityManager.AddComponentData(site, new PlacementStamp(1, 0));
        InventoryTestUtility.Initialize(_entityManager, site);
        _entityManager.AddBuffer<ConstructionMaterialRequirementElement>(site).Add(new ConstructionMaterialRequirementElement(ItemTypeEnum.Iron, 10));
        return site;
    }

    private Entity Create(Entity target, DroneLogisticsTaskKindEnum kind = DroneLogisticsTaskKindEnum.ConstructionSupply) => DroneTaskRequestUtility.SubmitCreate(_entityManager, kind, target, ItemTypeEnum.Iron);
    private Entity WorldItem(int2 position)
    {
        Entity item = _entityManager.CreateEntity(typeof(ItemIdentity), typeof(GridPosition), typeof(LocalTransform));
        _entityManager.SetComponentData(item, new ItemIdentity(ItemTypeEnum.Iron));

        _entityManager.SetComponentData(item, new GridPosition(position));
        _entityManager.SetComponentData(item, LocalTransform.FromPosition(new float3(position.x, position.y, 0)));
        return item;
    }

    private DroneTaskRequestResult Result(Entity request)
    {
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, request, out var result));
        Assert.IsFalse(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, request, out _));
        return result;
    }

    private int TaskCount()
    {
        using var query = _entityManager.CreateEntityQuery(typeof(DroneLogisticsTask));
        return query.CalculateEntityCount();
    }

    private Entity Supply(Entity site)
    {
        Entity request = Create(site);
        _game.Update();
        var result = Result(request);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, result.Status);
        return result.Task;
    }

    [Test]
    public void CreateAndDuplicates_PublishOneRootAndRemappedResultsAtEndSimulation()
    {
        Entity site = Site();
        Entity first = Create(site);
        Entity second = Create(site);
        _drone.Update();
        Assert.AreEqual(0, TaskCount());
        Assert.IsFalse(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, first, out _));
        _end.Update();
        var created = Result(first);
        var duplicate = Result(second);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, created.Status);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Existing, duplicate.Status);
        Assert.AreEqual(created.Task, duplicate.Task);
        Assert.IsTrue(_entityManager.Exists(created.Task));
        Assert.AreEqual(1, TaskCount());
        Entity third = Create(site);
        _game.Update();
        Assert.AreEqual(created.Task, Result(third).Task);
        Assert.AreEqual(1, TaskCount());
        using var sequence = _entityManager.CreateEntityQuery(typeof(DroneTaskSequence));
        Assert.AreEqual(2UL, sequence.GetSingleton<DroneTaskSequence>().NextValue);
    }

    [Test]
    public void Cancellation_BlocksAutomaticGenerationUntilExplicitCreate_WithoutChangingSite()
    {
        Entity site = Site();
        Entity task = Supply(site);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        _drone.Update();
        Assert.IsTrue(_entityManager.Exists(task));
        Assert.AreEqual(0, _entityManager.GetBuffer<DroneTaskGenerationBlockElement>(_candidates).Length);
        _end.Update();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        Assert.IsFalse(_entityManager.Exists(task));
        Assert.AreEqual(0, TaskCount());
        Assert.AreEqual(10, _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(site)[0].RequiredQuantity);
        _game.Update();
        _game.Update();
        Assert.AreEqual(0, TaskCount());
        Assert.IsTrue(ConstructionSupplyUi.TryFindBlockedSite(_entityManager, out var stoppedSite));
        Assert.AreEqual(site, stoppedSite);
        Assert.IsTrue(ConstructionSupplyUi.IsBlocked(_entityManager, site, ItemTypeEnum.Iron));
        Assert.AreEqual(Entity.Null, ConstructionSupplyUi.RequestResume(_entityManager, site, ItemTypeEnum.Copper));
        Entity recreate = ConstructionSupplyUi.RequestResume(_entityManager, site, ItemTypeEnum.Iron);
        Assert.AreNotEqual(Entity.Null, recreate);
        Assert.AreEqual(Entity.Null, ConstructionSupplyUi.RequestResume(_entityManager, site, ItemTypeEnum.Iron));
        Assert.IsTrue(ConstructionSupplyUi.IsBlocked(_entityManager, site, ItemTypeEnum.Iron));
        _game.Update();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, Result(recreate).Status);
        Assert.IsFalse(ConstructionSupplyUi.TryFindBlockedSite(_entityManager, out _));
        Assert.AreEqual(Entity.Null, ConstructionSupplyUi.RequestResume(_entityManager, site, ItemTypeEnum.Iron));
        Assert.AreEqual(1, TaskCount());
        Assert.AreEqual(0, _entityManager.GetBuffer<DroneTaskGenerationBlockElement>(_candidates).Length);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void CancelCreateOrdering_AndLaterDuplicateCancel_AreDeterministic(bool cancelFirst)
    {
        Entity site = Site();
        Entity task = Supply(site);
        Entity create, cancel;
        if (cancelFirst)
        {
            cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
            create = Create(site);
        }
        else
        {
            create = Create(site);
            cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        }

        Entity duplicateCancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        // Query order differs from Sequence order.
        _entityManager.AddComponentData(cancel, new GridPosition(int2.zero));
        _game.Update();
        var createResult = Result(create);
        Assert.AreEqual(cancelFirst ? DroneTaskRequestStatusEnum.Created : DroneTaskRequestStatusEnum.Existing, createResult.Status);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(duplicateCancel).Status);
        Assert.AreEqual(cancelFirst ? 1 : 0, TaskCount());
        _game.Update();
        Assert.AreEqual(cancelFirst ? 1 : 0, TaskCount());
    }

    [Test]
    public void AcceptedCancellation_ExcludesNewPlanningBeforeRootDeletionIsPublished()
    {
        Entity site = Site();
        Entity task = Supply(site);
        Entity storage = Entities.CreateStorage(new int2(2, 0), new int2(1, 1), slotCount: 1);
        Entities.CreateStoredItem(storage, ItemTypeEnum.Iron, 0);
        Entity capacity = _entityManager.CreateEntity(typeof(DroneCapacityState));
        _entityManager.SetComponentData(capacity, new DroneCapacityState { CarryingCapacity = 3 });
        Entity worker = _entityManager.CreateEntity(typeof(DroneWorker), typeof(DroneWorkerObservation), typeof(DroneWorkerAssignment), typeof(StorageSlotElement));
        _entityManager.SetComponentData(worker, new DroneWorkerObservation { Position = new float3(2, 0, 0), Revision = 1, CanAcceptTask = true });
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        _decision.Update();
        Assert.IsTrue(_entityManager.Exists(task));
        Assert.AreEqual(0, _entityManager.GetBuffer<DroneRouteDecisionElement>(_candidates).Length);
        Assert.AreEqual(0, _entityManager.GetBuffer<DroneTaskCandidateDecisionElement>(_candidates).Length);
        _reservation.Update();
        _execution.Update();
        _apply.Update();
        _end.Update();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        Assert.AreEqual(0, TaskCount());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CancelledSupplyDestination_DoesNotStallCargoRetargetingToStorage(bool committed)
    {
        Entity site = Site();
        Entity task = Supply(site);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        if (committed)
        {
            _game.Update();
            Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        }
        Entity storage = Entities.CreateStorage(new int2(3, 0), new int2(1, 1), slotCount: 1);
        Entity capacity = _entityManager.CreateEntity(typeof(DroneCapacityState));
        _entityManager.SetComponentData(capacity, new DroneCapacityState { CarryingCapacity = 3 });
        Entity worker = _entityManager.CreateEntity(typeof(DroneWorker), typeof(DroneWorkerObservation),
            typeof(DroneWorkerAssignment), typeof(DroneCargoState), typeof(StorageSlotElement));
        _entityManager.SetComponentData(worker, new DroneWorkerObservation { Position = new float3(2, 0, 0), Revision = 1 });
        SetCargoOrigin(worker, DroneCargoOriginEnum.Supply);
        Entities.CreateStoredItem(worker, ItemTypeEnum.Iron, 0);
        Entity assignment = _entityManager.CreateEntity(typeof(DroneTaskAssignment));
        _entityManager.SetComponentData(assignment, new DroneTaskAssignment
        {
            Worker = worker, ItemType = ItemTypeEnum.Iron, Revision = 1,
            OriginalTaskCreationSequence = 1, State = DroneTaskAssignmentStateEnum.Retargeting
        });
        _entityManager.SetComponentData(worker, new DroneWorkerAssignment { Assignment = assignment });
        _decision.Update();
        var routes = _entityManager.GetBuffer<DroneRouteDecisionElement>(_candidates, true);
        Assert.AreEqual(1, routes.Length);
        Assert.AreEqual(storage, routes[0].Request.Destination);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, worker));
    }

    [Test]
    public void RejectedLateCreation_DoesNotRemoveCommittedGenerationBlock()
    {
        Entity site = Site();
        Entity task = Supply(site);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        _game.Update();
        Result(cancel);
        Entity create = Create(site);
        _decision.Update();
        _entityManager.SetComponentData(site, new ConstructionSite(targetBuildingId: TestBuildingIds.Storage, flags: ConstructionSiteFlags.Cancelled));
        _execution.Update();
        _apply.Update();
        _end.Update();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(create).Status);
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneTaskGenerationBlockElement>(_candidates).Length);
        Assert.AreEqual(0, TaskCount());
    }

    [Test]
    public void ActiveAssignment_CancellationStopsAssignmentAndBlocksSource()
    {
        Entity site = Site();
        Entity task = Supply(site);
        Entity worker = _entityManager.CreateEntity(typeof(DroneWorker), typeof(DroneWorkerObservation), typeof(DroneWorkerAssignment), typeof(StorageSlotElement));
        Entity source = Entities.CreateStorage(new int2(2, 0), new int2(1, 1), slotCount: 1);
        Entity assignment = _entityManager.CreateEntity(typeof(DroneTaskAssignment));
        _entityManager.SetComponentData(assignment, new DroneTaskAssignment { Task = task, Worker = worker, Source = source, Destination = site, ItemType = ItemTypeEnum.Iron, Revision = 1, State = DroneTaskAssignmentStateEnum.MovingToSource, NextAction = DroneActionKindEnum.CollectFromStorage });
        _entityManager.SetComponentData(worker, new DroneWorkerAssignment { Assignment = assignment });
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        _game.Update();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        Assert.IsTrue(_entityManager.Exists(task));
        Assert.IsFalse(_entityManager.Exists(assignment));
        Assert.AreEqual(Entity.Null, _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment);
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneTaskGenerationBlockElement>(_candidates).Length);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ExistingReservation_CancellationReturnsAssignedAndUnpublishedQuantity(bool unpublished)
    {
        Entity site = Site();
        Entity task = Supply(site);
        Entity worker = _entityManager.CreateEntity(typeof(DroneWorker), typeof(DroneWorkerObservation),
            typeof(DroneWorkerAssignment), typeof(DroneCargoState), typeof(StorageSlotElement));
        Entity source = Entities.CreateStorage(new int2(2, 0), new int2(1, 1), slotCount: 1);
        Entities.CreateStoredItem(source, ItemTypeEnum.Iron);
        var requirements = _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(site);
        var row = requirements[0];
        row.ReservedQuantity = 1;
        requirements[0] = row;
        if (unpublished)
        {
            _entityManager.GetBuffer<DroneTaskPendingPublicationElement>(_candidates).Add(new DroneTaskPendingPublicationElement
            {
                Candidate = new DroneTaskCandidateDecisionElement { Task = task, Worker = worker,
                    Source = source, Destination = site, ItemType = ItemTypeEnum.Iron, Quantity = 1 },
                Quantity = 1, CommittedQuantity = 1
            });
        }
        else
        {
            Entity assignment = _entityManager.CreateEntity(typeof(DroneTaskAssignment), typeof(ConstructionSupplyReservation));
            _entityManager.SetComponentData(assignment, new DroneTaskAssignment { Task = task, Worker = worker,
                Source = source, Destination = site, ItemType = ItemTypeEnum.Iron, Revision = 1,
                State = DroneTaskAssignmentStateEnum.MovingToSource, NextAction = DroneActionKindEnum.CollectFromStorage,
                AssignedQuantity = 1, OriginalTaskCreationSequence = _entityManager.GetComponentData<DroneLogisticsTask>(task).CreationSequence });
            _entityManager.SetComponentData(assignment, new ConstructionSupplyReservation { Site = site,
                ItemType = ItemTypeEnum.Iron, RemainingQuantity = 1 });
            _entityManager.SetComponentData(worker, new DroneWorkerAssignment { Assignment = assignment });
        }
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        _game.Update();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        Assert.AreEqual(0, _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(site)[0].ReservedQuantity);
        Assert.AreEqual(0, _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(site)[0].DeliveredQuantity);
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneTaskGenerationBlockElement>(_candidates).Length);
    }

    [Test]
    public void AcceptedCancellation_RemainsApprovedThroughReservationAndCommit()
    {
        Entity site = Site();
        Entity task = Supply(site);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        _decision.Update();
        _reservation.Update();
        _execution.Update();
        _apply.Update();
        _end.Update();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        Assert.IsFalse(_entityManager.Exists(task));
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneTaskGenerationBlockElement>(_candidates).Length);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Recovery_UsesExistingLimitedReasons_AndCancellationPersists(bool dropped)
    {
        if (!dropped)
        {
            Site();
        }

        Entity item = WorldItem(int2.zero);
        if (dropped)
        {
            _entityManager.AddComponent<DroneRecoveryPending>(item);
        }

        Entity create = Create(item, DroneLogisticsTaskKindEnum.WorldItemRecovery);
        _game.Update();
        Entity task = Result(create).Task;
        Assert.AreEqual(dropped ? DroneRecoveryReasonEnum.DroneDrop : DroneRecoveryReasonEnum.SiteClearance, _entityManager.GetComponentData<DroneLogisticsTask>(task).RecoveryReason);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        _game.Update();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        _game.Update();
        using var tasks = _entityManager.CreateEntityQuery(typeof(DroneLogisticsTask));
        using var values = tasks.ToComponentDataArray<DroneLogisticsTask>(Allocator.Temp);
        foreach (var value in values)
        {
            Assert.AreNotEqual(item, value.Target);
        }

        Assert.IsTrue(_entityManager.Exists(item));
    }

    [Test]
    public void RejectedAndUnsupportedRequests_AreConsumedAndDoNotCreateWork()
    {
        Entity site = Site();
        Entity satisfied = Create(site);
        var buffer = _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(site);
        var requirement = buffer[0];
        requirement.DeliveredQuantity = requirement.RequiredQuantity;
        buffer[0] = requirement;
        Entity unsupportedKind = Create(site, (DroneLogisticsTaskKindEnum)200);
        Entity unsupportedOperation = DroneTaskRequestUtility.Submit(_entityManager, new DroneTaskRequest { Operation = (DroneTaskRequestOperationEnum)200 });
        Entity missing = DroneTaskRequestUtility.SubmitCancel(_entityManager, Entity.Null);
        _game.Update();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(satisfied).Status);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Unsupported, Result(unsupportedKind).Status);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Unsupported, Result(unsupportedOperation).Status);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(missing).Status);
        Assert.AreEqual(0, TaskCount());
    }

    [Test]
    public void SuppressionIsPerKey_AndRemovedWhenItsSourceEntityIsDestroyed()
    {
        Entity site = Site();
        Entity task = Supply(site);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        _game.Update();
        Result(cancel);
        _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(site).Add(new ConstructionMaterialRequirementElement(ItemTypeEnum.Copper, 2));
        _game.Update();
        Assert.AreEqual(1, TaskCount());
        _entityManager.DestroyEntity(site);
        _game.Update();
        Assert.AreEqual(0, _entityManager.GetBuffer<DroneTaskGenerationBlockElement>(_candidates).Length);
    }

    [TestCase(0UL)]
    [TestCase(ulong.MaxValue)]
    public void InvalidReceiptSequence_FailsBeforeCreatingRequest(ulong next)
    {
        Entity sequence = _entityManager.CreateEntity(typeof(DroneTaskRequestSequence));
        _entityManager.SetComponentData(sequence, new DroneTaskRequestSequence { NextValue = next });
        Assert.Throws<InvalidOperationException>(() => DroneTaskRequestUtility.SubmitCancel(_entityManager, Entity.Null));
        using var requests = _entityManager.CreateEntityQuery(typeof(DroneTaskRequest));
        Assert.AreEqual(0, requests.CalculateEntityCount());
    }

    [Test]
    public void RecoveryRange_SelectsExistingEntitiesOnce_AndOverlapsReuseTheSameRoots()
    {
        Entity first = WorldItem(new int2(-2, -1));
        Entity second = WorldItem(new int2(2, 1));
        Entity third = WorldItem(new int2(2, 1));
        WorldItem(new int2(3, 1));
        _game.Update();
        Assert.AreEqual(0, TaskCount(), "일반 바닥 전체를 자동 모집하지 않는다.");
        Entity[] range = DroneTaskRequestUtility.SubmitRecoveryRange(_entityManager, new int2(2, 1), new int2(-2, -1));
        Entity[] overlap = DroneTaskRequestUtility.SubmitRecoveryRange(_entityManager, new int2(-2, -1), new int2(2, 1));
        Assert.AreEqual(3, range.Length);
        Assert.AreEqual(3, overlap.Length);
        Entity late = WorldItem(int2.zero);
        _entityManager.SetComponentData(first, new GridPosition(new int2(8, 8)));
        Assert.IsFalse(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, range[0], out _));
        _decision.Update();
        _reservation.Update();
        _execution.Update();
        _apply.Update();
        Assert.AreEqual(0, TaskCount());
        _end.Update();
        for (int i = 0; i < range.Length; i++)
        {
            var created = Result(range[i]);
            var existing = Result(overlap[i]);
            Assert.AreEqual(DroneTaskRequestStatusEnum.Created, created.Status);
            Assert.AreEqual(DroneTaskRequestStatusEnum.Existing, existing.Status);
            Assert.AreEqual(created.Task, existing.Task, "같은 ECB의 새 root 참조가 실제 Entity로 remap되어야 한다.");
            Assert.AreEqual(DroneRecoveryReasonEnum.UserRequested,
                _entityManager.GetComponentData<DroneLogisticsTask>(created.Task).RecoveryReason);
        }
        _game.Update();
        Assert.AreEqual(3, TaskCount());
        using var tasks = _entityManager.CreateEntityQuery(typeof(DroneLogisticsTask));
        using var values = tasks.ToComponentDataArray<DroneLogisticsTask>(Allocator.Temp);
        foreach (var task in values) Assert.AreNotEqual(late, task.Target);
        Assert.IsTrue(_entityManager.Exists(second));
        Assert.IsTrue(_entityManager.Exists(third));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RecoveryRange_ExcludesBeltItemsEvenWhenStoppedOrDisabled(bool disabledBelt)
    {
        Entity floor = WorldItem(int2.zero);
        Entity belt = Entities.CreateBelt(new int2(1, 0), DirectionEnum.Right, 0f);
        if (disabledBelt) _entityManager.AddComponent<Disabled>(belt);
        Entity onBelt = WorldItem(new int2(1, 0));

        Entity disabled = WorldItem(new int2(3, 0));
        _entityManager.AddComponent<Disabled>(disabled);
        Entity prefab = WorldItem(new int2(4, 0));
        _entityManager.AddComponent<Prefab>(prefab);
        Entity destroyed = WorldItem(new int2(5, 0));
        _entityManager.AddComponent<DestroyItemRequest>(destroyed);
        Entity direct = Create(onBelt, DroneLogisticsTaskKindEnum.WorldItemRecovery);
        Entity[] requests = DroneTaskRequestUtility.SubmitRecoveryRange(_entityManager, int2.zero, new int2(5, 0));
        Assert.AreEqual(1, requests.Length);
        _game.Update();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(direct).Status);
        Entity root = Result(requests[0]).Task;
        Assert.AreEqual(floor, _entityManager.GetComponentData<DroneLogisticsTask>(root).Target);
        Assert.AreEqual(1, TaskCount());
    }

    [TestCase(RecoveryTargetChange.Stored)]
    [TestCase(RecoveryTargetChange.BeltCreated)]
    [TestCase(RecoveryTargetChange.Destroyed)]
    public void RecoveryRange_RechecksSelectedItemsAfterOwnerBeltOrEntityChanges(RecoveryTargetChange change)
    {
        Entity item = WorldItem(int2.zero);
        Entity request = DroneTaskRequestUtility.SubmitRecoveryRange(_entityManager, int2.zero, int2.zero)[0];
        switch (change)
        {
            case RecoveryTargetChange.Stored:
                StoreWorldItem(item);
                break;
            case RecoveryTargetChange.BeltCreated:
                Entities.CreateBelt(int2.zero, DirectionEnum.Up);
                break;
            case RecoveryTargetChange.Destroyed:
                _entityManager.DestroyEntity(item);
                break;
        }
        _game.Update();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(request).Status);
        Assert.AreEqual(0, TaskCount());
    }

    [Test]
    public void RecoveryRange_SequenceExhaustionHasNoPartialAdmission_AndEmptyRangeHasNoReceipt()
    {
        WorldItem(int2.zero);
        WorldItem(new int2(1, 0));
        Entity sequence = _entityManager.CreateEntity(typeof(DroneTaskRequestSequence));
        _entityManager.SetComponentData(sequence, new DroneTaskRequestSequence { NextValue = ulong.MaxValue - 1 });
        Assert.Throws<InvalidOperationException>(() => DroneTaskRequestUtility.SubmitRecoveryRange(_entityManager, int2.zero, new int2(1, 0)));
        using var requests = _entityManager.CreateEntityQuery(typeof(DroneTaskRequest));
        Assert.AreEqual(0, requests.CalculateEntityCount());
        Assert.AreEqual(ulong.MaxValue - 1, _entityManager.GetComponentData<DroneTaskRequestSequence>(sequence).NextValue);
        Assert.IsEmpty(DroneTaskRequestUtility.SubmitRecoveryRange(_entityManager, new int2(int.MaxValue), new int2(int.MaxValue)));
        Assert.AreEqual(ulong.MaxValue - 1, _entityManager.GetComponentData<DroneTaskRequestSequence>(sequence).NextValue);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ExplicitRecovery_ClosesAfterStorageOrDestruction_AndCancelAllowsANewExplicitRequest(bool destroyed)
    {
        Entity item = WorldItem(new int2(10, 10));
        Entity request = Create(item, DroneLogisticsTaskKindEnum.WorldItemRecovery);
        _game.Update();
        Entity root = Result(request).Task;
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, root);
        _game.Update();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        _game.Update();
        Assert.AreEqual(0, TaskCount());
        Entity next = DroneTaskRequestUtility.SubmitRecoveryRange(_entityManager, new int2(10, 10), new int2(10, 10))[0];
        _game.Update();
        Entity replacement = Result(next).Task;
        Assert.AreNotEqual(root, replacement);
        Assert.AreEqual(0, _entityManager.GetBuffer<DroneTaskGenerationBlockElement>(_candidates).Length);
        if (destroyed) _entityManager.DestroyEntity(item);
        else StoreWorldItem(item);
        _game.Update();
        _game.Update();
        Assert.AreEqual(0, TaskCount());
    }

    [Test]
    public void RejectedExplicitRecovery_DoesNotExtendAutomaticSiteRecoveryLifetime()
    {
        Entity item = WorldItem(int2.zero);
        Entity site = Site();
        _game.Update();
        Entity automaticRoot = FindRecoveryTask(item);
        Assert.AreNotEqual(Entity.Null, automaticRoot);
        Entity rejected = DroneTaskRequestUtility.SubmitCreate(_entityManager,
            DroneLogisticsTaskKindEnum.WorldItemRecovery, item, ItemTypeEnum.Copper);
        _game.Update();
        Assert.AreEqual(DroneTaskRequestStatusEnum.Rejected, Result(rejected).Status);
        CancelRecoverySite(site);
        _game.Update();
        _game.Update();
        Assert.IsFalse(_entityManager.Exists(automaticRoot));
        Assert.AreEqual(Entity.Null, FindRecoveryTask(item));
        Assert.IsTrue(_entityManager.HasComponent<ItemIdentity>(item));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ExplicitRecoveryAndTaskCancel_RespectReceiptOrderWithoutResurrectingTheOldRoot(bool cancelFirst)
    {
        Entity item = WorldItem(int2.zero);
        Entity site = Site();
        _game.Update();
        Entity originalRoot = FindRecoveryTask(item);
        Assert.AreNotEqual(Entity.Null, originalRoot);
        Entity create;
        Entity cancel;
        if (cancelFirst)
        {
            cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, originalRoot);
            create = DroneTaskRequestUtility.SubmitRecoveryRange(_entityManager, int2.zero, int2.zero)[0];
        }
        else
        {
            create = DroneTaskRequestUtility.SubmitRecoveryRange(_entityManager, int2.zero, int2.zero)[0];
            cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, originalRoot);
        }
        _game.Update();
        var created = Result(create);
        Assert.AreEqual(cancelFirst ? DroneTaskRequestStatusEnum.Created : DroneTaskRequestStatusEnum.Existing, created.Status);
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, Result(cancel).Status);
        CancelRecoverySite(site);
        _game.Update();
        _game.Update();
        Assert.IsFalse(_entityManager.Exists(originalRoot));
        if (cancelFirst)
        {
            Assert.AreEqual(created.Task, FindRecoveryTask(item));
            Assert.AreEqual(DroneLogisticsTaskStateEnum.Open, _entityManager.GetComponentData<DroneLogisticsTask>(created.Task).State);
        }
        else
        {
            Assert.AreEqual(Entity.Null, FindRecoveryTask(item));
        }
        Assert.IsTrue(_entityManager.HasComponent<ItemIdentity>(item));
    }

    private Entity FindRecoveryTask(Entity item)
    {
        using var query = _entityManager.CreateEntityQuery(typeof(DroneLogisticsTask));
        using var tasks = query.ToEntityArray(Allocator.Temp);
        foreach (Entity root in tasks)
        {
            var task = _entityManager.GetComponentData<DroneLogisticsTask>(root);
            if (task.Kind == DroneLogisticsTaskKindEnum.WorldItemRecovery && task.Target == item)
            {
                return root;
            }
        }
        return Entity.Null;
    }

    private void CancelRecoverySite(Entity site)
    {
        Entity request = _entityManager.CreateEntity(typeof(CancelConstructionRequest));
        _entityManager.SetComponentData(request, new CancelConstructionRequest { TargetSite = site });
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ConstructionCancelCommandSystem>());
        _world.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>().Update();
    }

    private void StoreWorldItem(Entity item)
    {
        Entity storage = Entities.CreateStorage(new int2(20, 20), new int2(1, 1), slotCount: 1);
        var type = _entityManager.GetComponentData<ItemIdentity>(item).Type;
        _entityManager.DestroyEntity(item);
        InventoryTestUtility.Add(_entityManager, storage, type, 0);
    }
    private void SetCargoOrigin(Entity worker, DroneCargoOriginEnum origin)
    {
        var cargo = _entityManager.GetComponentData<DroneCargoState>(worker);
        cargo.Origin = origin;
        _entityManager.SetComponentData(worker, cargo);
    }

}
