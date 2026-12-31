using System;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using Unity.Transforms;

/// <summary>
/// 역할·목적: 행동 신호의 실물 보존·예약/결과 정산에 대한 NUnit EditMode 회귀 검증.
/// 입력·검사: 수행자/배정/관측은 fixture로 준비한다. 건물 확정 후 실물/공간 상한·접수 순서·무효 행동을 검사하며 실제 이동/경로/배터리는 실행하지 않는다.
/// 수명: EcsWorldTestFixture가 각 사례의 독립 World를 준비하고 종료 시 해제한다.
/// </summary>
public class DroneItemTransferTests : EcsWorldTestFixture
{
    private BuildingSimulationGroup _building;
    private BuildingStateApplyGroup _buildingApply;
    private DroneStateApplyGroup _apply;
    private SimulationCommitGroup _commit;
    private DroneDecisionGroup _decision;
    private DroneExecutionGroup _execution;
    private DroneReservationGroup _reservation;
    private Entity _capacity;

    [SetUp]
    public override void SetUp()
    {
        base.SetUp();
        CreateGameplayPrefabDatabases();
        SetItemStackLimits(2);
        _capacity = _entityManager.CreateEntity(typeof(DroneCapacityState));
        _entityManager.SetComponentData(_capacity, new DroneCapacityState { CarryingCapacity = 3 });
        _building = _world.GetOrCreateSystemManaged<BuildingSimulationGroup>();
        _buildingApply = _world.GetOrCreateSystemManaged<BuildingStateApplyGroup>();

        _buildingApply.AddSystemToUpdateList(_world.GetOrCreateSystem<ItemLifecycleApplySystem>());
        _building.AddSystemToUpdateList(_buildingApply);
        _building.AddSystemToUpdateList(_world.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>());
        _buildingApply.SortSystems();
        _building.SortSystems();
        _commit = _world.GetOrCreateSystemManaged<SimulationCommitGroup>();
        _commit.AddSystemToUpdateList(_world.GetOrCreateSystemManaged<EndSimulationEntityCommandBufferSystem>());
        _commit.SortSystems();
        _apply = _world.GetOrCreateSystemManaged<DroneStateApplyGroup>();
        // 등록 순서에 기대지 않고 실제 시스템의 순서 계약으로 정렬한다.
        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskLifecycleApplySystem>());
        _apply.SortSystems();
        _decision = _world.GetOrCreateSystemManaged<DroneDecisionGroup>();
        _decision.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneItemTransferDecisionSystem>());
        _decision.SortSystems();
        _execution = _world.GetOrCreateSystemManaged<DroneExecutionGroup>();
        _execution.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneItemTransferExecutionSystem>());
        _execution.SortSystems();
        _reservation = _world.GetOrCreateSystemManaged<DroneReservationGroup>();
        _reservation.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneTaskReservationSystem>());
        _reservation.SortSystems();
    }



    [TestCase(0, TestName = "PickupRequest_RejectsMovingBeforeArrival")]
    [TestCase(1, TestName = "PickupRequest_RejectsActualPositionAwayFromSource")]
    [TestCase(2, TestName = "PickupRequest_RejectsObservationNotMatchingActualPosition")]
    [TestCase(3, TestName = "PickupRequest_RejectsZeroBattery")]
    public void PickupRequest_RequiresPublishedArrivalActualPositionObservationAndPositiveBattery(int invalidCondition)
    {
        Entity source = CreateStorage(3);
        Entity site = CreateSite(3);
        Entity worker = CreateWorker();
        Entity assignmentEntity = CreateAssignment(worker, source, site, 3, DroneActionKindEnum.CollectFromStorage);
        if (invalidCondition == 0)
        {
            var assignment = Assignment(assignmentEntity);
            assignment.State = DroneTaskAssignmentStateEnum.MovingToSource;
            _entityManager.SetComponentData(assignmentEntity, assignment);
        }
        else if (invalidCondition == 1)
        {
            _entityManager.SetComponentData(worker, LocalTransform.FromPosition(new float3(2f, 0f, 0f)));
        }
        else if (invalidCondition == 2)
        {
            var observation = _entityManager.GetComponentData<DroneWorkerObservation>(worker);
            observation.Position = new float3(2f, 0f, 0f);
            _entityManager.SetComponentData(worker, observation);
        }
        else
        {
            _entityManager.SetComponentData(worker, new DroneBatteryState { CurrentCharge = 0f });
        }
        Entity request = Submit(assignmentEntity);
        TransferTick();
        AssertResult(request, DroneItemTransferStatusEnum.Rejected, 0);
        Assert.AreEqual(3, Stored(source).Length);
        Assert.IsEmpty(Stored(worker));
        Assert.AreEqual(3, Reservation(assignmentEntity).RemainingQuantity);
        Assert.AreEqual(3, Requirement(site).ReservedQuantity);
        Assert.AreEqual(0UL, Assignment(assignmentEntity).LastAppliedActionSequence);
    }

    [TestCase(0, TestName = "DeliveryRequest_RejectsMovingBeforeArrival")]
    [TestCase(1, TestName = "DeliveryRequest_RejectsActualPositionAwayFromDestination")]
    [TestCase(2, TestName = "DeliveryRequest_RejectsObservationNotMatchingActualPosition")]
    public void DeliveryRequest_RequiresPublishedArrivalActualPositionAndObservation(int invalidCondition)
    {
        Entity destination = CreateStorage(0);
        Entity worker = CreateWorker(3, DroneCargoOriginEnum.Supply);
        Entity assignmentEntity = CreateAssignment(worker, Entity.Null, destination, 3, DroneActionKindEnum.StoreCargo);
        if (invalidCondition == 0)
        {
            var assignment = Assignment(assignmentEntity);
            assignment.State = DroneTaskAssignmentStateEnum.MovingToDestination;
            _entityManager.SetComponentData(assignmentEntity, assignment);
        }
        else if (invalidCondition == 1)
        {
            _entityManager.SetComponentData(worker, LocalTransform.FromPosition(new float3(2f, 0f, 0f)));
        }
        else
        {
            var observation = _entityManager.GetComponentData<DroneWorkerObservation>(worker);
            observation.Position = new float3(2f, 0f, 0f);
            _entityManager.SetComponentData(worker, observation);
        }
        Entity request = DroneActionRequestUtility.Submit(_entityManager, Ready(assignmentEntity));
        TransferTick();
        AssertResult(request, DroneItemTransferStatusEnum.Rejected, 0);
        Assert.AreEqual(3, Stored(worker).Length);
        Assert.IsEmpty(Stored(destination));
        Assert.AreEqual(0UL, Assignment(assignmentEntity).LastAppliedActionSequence);
    }

    [Test]
    public void CollectThenSupply_PreservesQuantity_AndSettlesDeliveredAndReservedQuantities()
    {
        Entity source = CreateStorage(3);
        ItemIndex[] originalItems = Stored(source);
        Entity site = CreateSite(3);
        Entity worker = CreateWorker();
        Entity assignment = CreateAssignment(worker, source, site, 3, DroneActionKindEnum.CollectFromStorage);
        Entity collect = Submit(assignment);

        TransferTick();

        AssertResult(collect, DroneItemTransferStatusEnum.Completed, 3);
        AssertStored(worker, originalItems);
        Assert.AreEqual(0, Stored(source).Length);
        Assert.AreEqual(3, Requirement(site).ReservedQuantity);
        Assert.AreEqual(0, Requirement(site).DeliveredQuantity);
        Assert.AreEqual(DroneCargoOriginEnum.Supply, _entityManager.GetComponentData<DroneCargoState>(worker).Origin);
        Assert.AreEqual(DroneActionKindEnum.SupplyConstructionSite,
            _entityManager.GetComponentData<DroneTaskAssignment>(assignment).NextAction);

        Entity supply = Submit(assignment, 2);
        TransferTick();

        AssertResult(supply, DroneItemTransferStatusEnum.Completed, 3);
        AssertStored(site, originalItems);
        Assert.AreEqual(0, Stored(worker).Length);
        Assert.AreEqual(3, Requirement(site).DeliveredQuantity);
        Assert.AreEqual(0, Requirement(site).ReservedQuantity);
        Assert.AreEqual(0, Reservation(assignment).RemainingQuantity);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Completed, Assignment(assignment).State);
        Assert.AreEqual(Entity.Null, _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment);
        Assert.AreEqual(DroneCargoOriginEnum.None, _entityManager.GetComponentData<DroneCargoState>(worker).Origin);
    }

    [Test]
    public void LastClearanceItemRecovered_CompletesTheSiteOnTheNextBuildingTick()
    {
        _buildingApply.AddSystemToUpdateList(_world.GetOrCreateSystem<ConstructionLifecycleApplySystem>());
        _buildingApply.SortSystems();
        Entity site = CreateSite(0);
        var siteData = _entityManager.GetComponentData<ConstructionSite>(site);
        siteData.Flags |= ConstructionSiteFlags.AwaitingItemClearance;
        _entityManager.SetComponentData(site, siteData);
        Entity item = CreateItem(Entity.Null);
        _entityManager.SetComponentData(item, _entityManager.GetComponentData<GridPosition>(site));
        Entity destination = CreateStorage(0);
        Entity worker = CreateWorker();
        Entity assignment = CreateAssignment(worker, item, destination, 1, DroneActionKindEnum.RecoverWorldItem);
        Entity taskEntity = Assignment(assignment).Task;
        var task = _entityManager.GetComponentData<DroneLogisticsTask>(taskEntity);
        task.RecoveryReason = DroneRecoveryReasonEnum.SiteClearance;
        _entityManager.SetComponentData(taskEntity, task);
        Entity request = Submit(assignment);

        TransferTick();

        AssertResult(request, DroneItemTransferStatusEnum.Completed, 1);
        Assert.IsTrue(_entityManager.Exists(site), "이번 드론 회수 결과는 다음 건물 단계에서 완공에 반영한다.");
        AssertStored(worker, new[] { ItemIndex.Iron });
        Assert.AreEqual(DroneCargoOriginEnum.Recovery, _entityManager.GetComponentData<DroneCargoState>(worker).Origin);
        TransferTick();
        Assert.IsFalse(_entityManager.Exists(site));
        AssertStored(worker, new[] { ItemIndex.Iron });
    }

    [TestCase(0)]
    [TestCase(1)]
    public void ShortCollection_ReleasesOnlyUncollectedSiteReservation(int available)
    {
        Entity source = CreateStorage(available);
        ItemIndex[] originals = Stored(source);
        Entity site = CreateSite(3);
        Entity worker = CreateWorker();
        Entity assignment = CreateAssignment(worker, source, site, 3, DroneActionKindEnum.CollectFromStorage);
        Entity request = Submit(assignment);

        TransferTick();

        AssertResult(request, available == 0 ? DroneItemTransferStatusEnum.Unavailable : DroneItemTransferStatusEnum.Partial, available);
        AssertStored(worker, originals);
        Assert.AreEqual(available, Requirement(site).ReservedQuantity);
        Assert.AreEqual(available, Reservation(assignment).RemainingQuantity);
        Assert.AreEqual(0, Requirement(site).DeliveredQuantity);
        if (available == 0)
        {
            Assert.AreEqual(DroneTaskAssignmentStateEnum.Cancelled, Assignment(assignment).State);
            Assert.AreEqual(Entity.Null, _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment);
        }
        else
        {
            Assert.AreEqual(available, Assignment(assignment).AssignedQuantity);
            Assert.AreEqual(DroneTaskAssignmentStateEnum.MovingToDestination, Assignment(assignment).State);
        }
    }

    [Test]
    public void AutomaticActionBatch_PreservesReceiptOrderAlongsideExternalRequests()
    {
        var archetype = DroneActionRequestUtility.CreateAutomaticRequestArchetype(_entityManager);
        var externalBefore = DroneActionRequestUtility.Submit(_entityManager, default);
        using var requests = new NativeArray<DroneActionReadyRequest>(new[]
        {
            new DroneActionReadyRequest { Action = new DroneActionIdentity { Sequence = 10 } },
            new DroneActionReadyRequest { Action = new DroneActionIdentity { Sequence = 5 } }
        }, Allocator.Temp);

        DroneActionRequestUtility.SubmitAutomaticBatch(_entityManager, archetype, requests);
        var externalAfter = DroneActionRequestUtility.Submit(_entityManager, default);

        using var query = _entityManager.CreateEntityQuery(typeof(DroneActionReadyRequest));
        using var ordered = DroneActionRequestUtility.ReadInReceiptOrder(_entityManager, query, Allocator.Temp);
        Assert.AreEqual(4, ordered.Length);
        Assert.AreEqual(externalBefore, ordered[0].Entity);
        Assert.AreEqual(externalAfter, ordered[3].Entity);
        Assert.AreEqual(2ul, ordered[1].Request.ReceiptSequence);
        Assert.AreEqual(3ul, ordered[2].Request.ReceiptSequence);
        Assert.AreEqual(4ul, ordered[3].Request.ReceiptSequence);
        Assert.AreEqual(10ul, ordered[1].Request.Action.Sequence);
        Assert.AreEqual(5ul, ordered[2].Request.Action.Sequence);
        Assert.IsTrue(_entityManager.HasComponent<DroneAutomaticActionRequest>(ordered[1].Entity));
        Assert.IsTrue(_entityManager.HasBuffer<DroneItemTransferItemDecisionElement>(ordered[1].Entity));
        Assert.IsTrue(_entityManager.HasBuffer<DroneItemTransferSlotDecisionElement>(ordered[1].Entity));
        Assert.IsFalse(_entityManager.HasComponent<DroneAutomaticActionRequest>(externalBefore));
    }

    [Test]
    public void AutomaticActionBatch_SequenceExhaustionKeepsOnlyPreviouslyAcceptedRequests()
    {
        var archetype = DroneActionRequestUtility.CreateAutomaticRequestArchetype(_entityManager);
        var lastSequence = new DroneActionReceiptSequence { NextValue = ulong.MaxValue - 1 };
        var sequenceEntity = WorldSequenceUtility.GetOrCreate(_entityManager, lastSequence);
        _entityManager.SetComponentData(sequenceEntity, lastSequence);
        using var requests = new NativeArray<DroneActionReadyRequest>(new[]
        {
            new DroneActionReadyRequest { Action = new DroneActionIdentity { Sequence = 1 } },
            new DroneActionReadyRequest { Action = new DroneActionIdentity { Sequence = 2 } }
        }, Allocator.Temp);

        Assert.Throws<InvalidOperationException>(() =>
            DroneActionRequestUtility.SubmitAutomaticBatch(_entityManager, archetype, requests));

        using var query = _entityManager.CreateEntityQuery(typeof(DroneActionReadyRequest), typeof(DroneAutomaticActionRequest));
        var accepted = query.GetSingleton<DroneActionReadyRequest>();
        Assert.AreEqual(1ul, accepted.Action.Sequence);
        Assert.AreEqual(ulong.MaxValue - 1, accepted.ReceiptSequence);
        Assert.AreEqual(ulong.MaxValue, _entityManager.GetComponentData<DroneActionReceiptSequence>(sequenceEntity).NextValue);
    }

    [Test]
    public void CompetingCollections_FirstSubmittedRequestGetsTheOnlyItem()
    {
        Entity source = CreateStorage(1);
        ItemIndex original = Stored(source)[0];
        Entity firstWorker = CreateWorker();
        Entity secondWorker = CreateWorker();
        Entity firstSite = CreateSite(1);
        Entity secondSite = CreateSite(1);
        Entity firstAssignment = CreateAssignment(firstWorker, source, firstSite, 1, DroneActionKindEnum.CollectFromStorage);
        Entity secondAssignment = CreateAssignment(secondWorker, source, secondSite, 1, DroneActionKindEnum.CollectFromStorage);
        Entity earlier = Submit(secondAssignment);
        Entity later = Submit(firstAssignment);

        TransferTick();

        AssertResult(earlier, DroneItemTransferStatusEnum.Completed, 1);
        AssertResult(later, DroneItemTransferStatusEnum.Unavailable, 0);
        AssertStored(secondWorker, new[] { original });
        Assert.AreEqual(0, Stored(firstWorker).Length);
        Assert.AreEqual(0, Requirement(firstSite).ReservedQuantity);
        Assert.AreEqual(1, Requirement(secondSite).ReservedQuantity);
    }

    [TestCase(1, false, DroneStationRequestStatus.NoSpace)]
    [TestCase(1, true, DroneStationRequestStatus.NoSpace)]
    [TestCase(2, false, DroneStationRequestStatus.Applied)]
    public void PickupAndStoredActivation_ShareWithdrawalBudget(int stock, bool addAfterPlanning,
        DroneStationRequestStatus activationStatus)
    {
        TestPrefabDatabaseFactory.CreateDrones(_entityManager);
        Assert.IsTrue(DroneConfigInitializationSystem.Initialize(_entityManager));
        Entity source = CreateStorage(0, slots: 2);
        TestEntityFactory.SetBuildingIdentity(_entityManager, source, TestBuildingIds.DroneStation);
        _entityManager.AddComponentData(source, new DroneStationStorage { DedicatedSlotCount = 1 });
        _entityManager.AddBuffer<DockedDroneElement>(source);
        for (int i = 0; i < stock; i++)
        {
            InventoryTestUtility.Add(_entityManager, source, ItemIndex.Drone, 1);
        }

        _apply.AddSystemToUpdateList(_world.GetOrCreateSystem<DroneStationLifecycleApplySystem>());
        _apply.SortSystems();
        Entity site = CreateSite(1);
        var requirements = _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(site);
        requirements[0] = new ConstructionMaterialRequirementElement(ItemIndex.Drone, 1);
        Entity worker = CreateWorker();
        Entity assignment = CreateAssignment(worker, source, site, 1, DroneActionKindEnum.CollectFromStorage, ItemIndex.Drone);
        Entity pickup = Submit(assignment);
        Entity activation = DroneStationRequestUtility.Submit(_entityManager, Entity.Null, source,
            DroneStationOperation.ActivateStored, sourceSlotIndex: 1);

        _decision.Update();
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationLifecycleDecisionSystem>());
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneStationLifecycleReservationSystem>());
        _execution.Update();

        Entity candidates = DroneSchedulingUtility.GetOrCreateCandidates(_entityManager);
        var beforeApply = _entityManager.GetBuffer<DroneInventoryWithdrawalElement>(candidates, true);
        Assert.AreEqual(1, beforeApply.Length);
        Assert.AreEqual(stock, beforeApply[0].Remaining);
        Assert.AreEqual(stock, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Drone));
        if (addAfterPlanning)
        {
            // 계획 뒤 보충된 실물은 이번 드론 단계의 출고 예산에 포함되지 않는다.
            InventoryTestUtility.Add(_entityManager, source, ItemIndex.Drone, 1);
        }

        ApplyDroneAndCommit();

        AssertResult(pickup, DroneItemTransferStatusEnum.Completed, 1);
        Assert.IsTrue(DroneStationRequestUtility.TryConsumeResult(_entityManager, activation, out var result));
        Assert.AreEqual(activationStatus, result.Status);
        Assert.AreEqual(addAfterPlanning ? 1 : 0, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Drone));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, worker, ItemIndex.Drone));
        Assert.AreEqual(0, _entityManager.GetBuffer<DroneInventoryWithdrawalElement>(candidates, true)[0].Remaining);
    }


    [Test]
    public void SupplyAcceptsOnlyRemainingNeed_AndRetargetsCargoWithoutKeepingTheOldReservation()
    {
        Entity site = CreateSite(3);
        var requirement = Requirement(site);
        requirement.DeliveredQuantity = 2;
        var requirements = _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(site);
        requirements[0] = requirement;
        Entity worker = CreateWorker(3, DroneCargoOriginEnum.Supply);
        ItemIndex[] cargo = Stored(worker);
        Entity assignment = CreateAssignment(worker, Entity.Null, site, 3, DroneActionKindEnum.SupplyConstructionSite);
        Entity request = Submit(assignment);

        TransferTick();

        AssertResult(request, DroneItemTransferStatusEnum.Partial, 1);
        Assert.AreEqual(3, Requirement(site).DeliveredQuantity);
        Assert.AreEqual(0, Requirement(site).ReservedQuantity);
        Assert.AreEqual(0, Reservation(assignment).RemainingQuantity);
        Assert.AreEqual(3, Stored(site).Length);
        Assert.AreEqual(2, Stored(worker).Length);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Retargeting, Assignment(assignment).State);
    }

    [Test]
    public void RecoveryThenStorage_ConsumesTheWorldItem_AndClearsRecoveryCargoOnlyAfterDeposit()
    {
        Entity item = CreateItem(Entity.Null);
        _entityManager.AddComponent<DroneRecoveryPending>(item);
        Entity storage = CreateStorage(0, 1);
        Entity worker = CreateWorker();
        Entity assignment = CreateAssignment(worker, item, storage, 1, DroneActionKindEnum.RecoverWorldItem);
        Entity recover = Submit(assignment);

        TransferTick();

        AssertResult(recover, DroneItemTransferStatusEnum.Completed, 1);
        AssertStored(worker, new[] { ItemIndex.Iron });
        Assert.IsFalse(_entityManager.Exists(item));
        Assert.AreEqual(DroneCargoOriginEnum.Recovery, _entityManager.GetComponentData<DroneCargoState>(worker).Origin);
        Assert.AreEqual(DroneActionKindEnum.StoreCargo, Assignment(assignment).NextAction);
        CleanupManagement();
        Assert.AreEqual(DroneTaskAssignmentStateEnum.MovingToDestination, Assignment(assignment).State,
            "회수 실물이 수행자 소유로 바뀌어도 유효한 보관 목적지로 이동하는 배정을 무효화하지 않는다.");
        AssertStored(worker, new[] { ItemIndex.Iron });
        Entity store = Submit(assignment, 2);
        TransferTick();

        AssertResult(store, DroneItemTransferStatusEnum.Completed, 1);
        AssertStored(storage, new[] { ItemIndex.Iron });
        Assert.AreEqual(0, Stored(worker).Length);
        Assert.AreEqual(DroneCargoOriginEnum.None, _entityManager.GetComponentData<DroneCargoState>(worker).Origin);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Completed, Assignment(assignment).State);
    }

    [Test]
    public void LastSupply_CompletesBuildingAndConsumesSuppliedItemsAtTheNextBuildingBoundary()
    {
        _buildingApply.AddSystemToUpdateList(_world.GetOrCreateSystem<ConstructionLifecycleApplySystem>());
        _buildingApply.SortSystems();
        Entity site = CreateSite(1);
        Entity worker = CreateWorker(1, DroneCargoOriginEnum.Supply);
                Entity assignment = CreateAssignment(worker, Entity.Null, site, 1, DroneActionKindEnum.SupplyConstructionSite);
        Entity request = Submit(assignment);

        TransferTick();

        AssertResult(request, DroneItemTransferStatusEnum.Completed, 1);
        Assert.IsTrue(_entityManager.Exists(site));
        AssertStored(site, new[] { ItemIndex.Iron });
        Assert.AreEqual(1, Requirement(site).DeliveredQuantity);
        Assert.AreEqual(0, Requirement(site).ReservedQuantity);
        TransferTick();
        Assert.IsFalse(_entityManager.Exists(site));
        Assert.AreEqual(0, Stored(worker).Length);
        Assert.AreEqual(0, Reservation(assignment).RemainingQuantity);
        using var completedBuildings = _entityManager.CreateEntityQuery(
            ComponentType.ReadOnly<BuildingIdentity>(), ComponentType.ReadOnly<Storage>());
        using var buildings = completedBuildings.ToEntityArray(Allocator.Temp);
        Assert.AreEqual(1, buildings.Length);
        Assert.AreEqual(TestBuildingIds.Storage, _entityManager.GetComponentData<BuildingIdentity>(buildings[0]).BuildingId);
        Assert.AreEqual(int2.zero, _entityManager.GetComponentData<GridPosition>(buildings[0]).Value);
    }

    [Test]
    public void RecoveredCargo_CannotBeSuppliedDirectlyToAConstructionSite()
    {
        Entity worker = CreateWorker(1, DroneCargoOriginEnum.Recovery);
        ItemIndex[] cargo = Stored(worker);
        Entity site = CreateSite(1);
        Entity assignment = CreateAssignment(worker, Entity.Null, site, 1, DroneActionKindEnum.SupplyConstructionSite);
        Entity request = Submit(assignment);

        TransferTick();

        AssertResult(request, DroneItemTransferStatusEnum.Rejected, 0);
        AssertStored(worker, cargo);
        Assert.AreEqual(0, Requirement(site).DeliveredQuantity);
        Assert.AreEqual(0, Stored(site).Length);
        Assert.AreEqual(DroneCargoOriginEnum.Recovery, _entityManager.GetComponentData<DroneCargoState>(worker).Origin);
    }

    [Test]
    public void PartialStorage_FillsActualSpace_AndPreservesRemainingCargo()
    {
        Entity storage = CreateStorage(1, 1);
        Entity worker = CreateWorker(3, DroneCargoOriginEnum.Recovery);
        ItemIndex[] cargo = Stored(worker);
        Entity assignment = CreateAssignment(worker, Entity.Null, storage, 3, DroneActionKindEnum.StoreCargo);
        Entity request = Submit(assignment);

        TransferTick();

        AssertResult(request, DroneItemTransferStatusEnum.Partial, 1);
        Assert.AreEqual(2, Stored(storage).Length);
        Assert.AreEqual(2, Stored(worker).Length);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Retargeting, Assignment(assignment).State);
        Assert.AreEqual(DroneCargoOriginEnum.Recovery, _entityManager.GetComponentData<DroneCargoState>(worker).Origin);
    }

    [Test]
    public void CompetingDeposits_FirstSubmittedRequestGetsTheOnlySpace()
    {
        Entity storage = CreateStorage(1, 1);
        Entity firstWorker = CreateWorker(1, DroneCargoOriginEnum.Supply);
        Entity secondWorker = CreateWorker(1, DroneCargoOriginEnum.Supply);
        ItemIndex firstItem = Stored(firstWorker)[0];
        ItemIndex secondItem = Stored(secondWorker)[0];
        Entity firstAssignment = CreateAssignment(firstWorker, Entity.Null, storage, 1, DroneActionKindEnum.StoreCargo);
        Entity secondAssignment = CreateAssignment(secondWorker, Entity.Null, storage, 1, DroneActionKindEnum.StoreCargo);
        Entity earlier = Submit(secondAssignment);
        Entity later = Submit(firstAssignment);

        TransferTick();

        AssertResult(earlier, DroneItemTransferStatusEnum.Completed, 1);
        AssertResult(later, DroneItemTransferStatusEnum.Unavailable, 0);
        Assert.Greater(InventoryTestUtility.Count(_entityManager, storage), 0);
        AssertStored(firstWorker, new[] { firstItem });
        Assert.AreEqual(2, Stored(storage).Length);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Retargeting, Assignment(firstAssignment).State);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DropCargo_MaterializesItemsAtObservedWorldCell_AndMarksRecovery(bool blockAutomaticRecovery)
    {
        Entity worker = CreateWorker(2, DroneCargoOriginEnum.Supply);
        var state = _entityManager.GetComponentData<DroneCargoState>(worker);
        state.BlockAutomaticRecoveryOnDrop = blockAutomaticRecovery;
        _entityManager.SetComponentData(worker, state);
        ItemIndex[] cargo = Stored(worker);
        var observation = _entityManager.GetComponentData<DroneWorkerObservation>(worker);
        observation.Position = new float3(-0.25f, 2.75f, 0f);
        _entityManager.SetComponentData(worker, observation);
        Entity assignment = CreateAssignment(worker, Entity.Null, Entity.Null, 2, DroneActionKindEnum.DropCargo);
        Entity request = Submit(assignment);

        TransferTick();

        AssertResult(request, DroneItemTransferStatusEnum.Completed, 2);
        Assert.AreEqual(0, Stored(worker).Length);
        using var worldItems = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        using var returned = worldItems.ToEntityArray(Allocator.Temp);
        Assert.AreEqual(cargo.Length, returned.Length);
        foreach (Entity item in returned)
        {
            Assert.IsTrue(_entityManager.Exists(item));
            Assert.IsTrue(_entityManager.HasComponent<ItemIdentity>(item));
            Assert.AreEqual(new int2(-1, 2), _entityManager.GetComponentData<GridPosition>(item).Value);
            Assert.IsTrue(_entityManager.HasComponent<DroneRecoveryPending>(item));
            Assert.IsFalse(_entityManager.HasComponent<DisableRendering>(item));
            Entity candidates = DroneSchedulingUtility.GetOrCreateCandidates(_entityManager);
            var key = DroneTaskGenerationKey.From(DroneLogisticsTaskKindEnum.WorldItemRecovery, item, ItemIndex.Iron);
            bool blocked = false;
            foreach (var entry in _entityManager.GetBuffer<DroneTaskGenerationBlockElement>(candidates, true))
                blocked |= entry.Key.Equals(key);
            Assert.AreEqual(blockAutomaticRecovery, blocked);
        }
        Assert.AreEqual(DroneCargoOriginEnum.None, _entityManager.GetComponentData<DroneCargoState>(worker).Origin);
    }

    [TestCase("revision")]
    [TestCase("sequence-zero")]
    [TestCase("target")]
    [TestCase("worker-link")]
    [TestCase("receipt-zero")]
    [TestCase("observation")]
    [TestCase("action-state")]
    public void InvalidActionIdentity_DoesNotTransferItemsOrChangeSiteAccounting(string invalidPart)
    {
        Entity source = CreateStorage(1);
        ItemIndex[] originals = Stored(source);
        Entity site = CreateSite(1);
        Entity worker = CreateWorker();
        Entity assignment = CreateAssignment(worker, source, site, 1, DroneActionKindEnum.CollectFromStorage);
        DroneActionReadyRequest action = Ready(assignment);
        if (invalidPart == "revision") action.Action.AssignmentRevision++;
        if (invalidPart == "sequence-zero") action.Action.Sequence = 0;
        if (invalidPart == "target") action.Action.Target = site;
        if (invalidPart == "observation") action.WorkerObservationRevision++;
        if (invalidPart == "worker-link") _entityManager.SetComponentData(worker, new DroneWorkerAssignment());
        if (invalidPart == "action-state")
        {
            var state = Assignment(assignment);
            state.State = DroneTaskAssignmentStateEnum.Completed;
            _entityManager.SetComponentData(assignment, state);
        }
        Entity request;
        if (invalidPart == "receipt-zero")
        {
            request = _entityManager.CreateEntity(typeof(DroneActionReadyRequest), typeof(DroneItemTransferDecision));
            _entityManager.SetComponentData(request, action);
            _entityManager.AddBuffer<DroneItemTransferItemDecisionElement>(request);
            _entityManager.AddBuffer<DroneItemTransferSlotDecisionElement>(request);
        }
        else request = DroneActionRequestUtility.Submit(_entityManager, action);

        TransferTick();

        AssertResult(request, DroneItemTransferStatusEnum.Rejected, 0);
        AssertStored(source, originals);
        Assert.AreEqual(0, Stored(worker).Length);
        Assert.AreEqual(1, Requirement(site).ReservedQuantity);
        Assert.AreEqual(1, Reservation(assignment).RemainingQuantity);
        Assert.AreEqual(0, Requirement(site).DeliveredQuantity);
    }

    [Test]
    public void DuplicateAndReplayedAction_DoesNotMoveTheSameItemTwice()
    {
        Entity source = CreateStorage(2);
        Entity site = CreateSite(1);
        Entity worker = CreateWorker();
        Entity assignment = CreateAssignment(worker, source, site, 1, DroneActionKindEnum.CollectFromStorage);
        DroneActionReadyRequest ready = Ready(assignment);
        Entity first = DroneActionRequestUtility.Submit(_entityManager, ready);
        Entity duplicate = DroneActionRequestUtility.Submit(_entityManager, ready);
        TransferTick();
        AssertResult(first, DroneItemTransferStatusEnum.Completed, 1);
        AssertResult(duplicate, DroneItemTransferStatusEnum.Rejected, 0);
        ItemIndex[] onceTransferred = Stored(worker);

        TransferTick();
        Entity replay = DroneActionRequestUtility.Submit(_entityManager, ready);
        TransferTick();

        AssertResult(replay, DroneItemTransferStatusEnum.Rejected, 0);
        AssertStored(worker, onceTransferred);
        Assert.AreEqual(1, Stored(source).Length);
        Assert.AreEqual(1, Requirement(site).ReservedQuantity);
        Assert.AreEqual(1UL, Assignment(assignment).LastAppliedActionSequence);
    }





    [Test]
    public void SameTickBeltDeposit_IsCollectibleAfterTheBuildingBoundary()
    {
        _world.GetOrCreateSystem<BeltSpatialSyncSystem>();
        _buildingApply.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingItemStorageApplySystem>());
        _buildingApply.SortSystems();
        Entity source = CreateStorage(0);
        Entity item = CreateItem(Entity.Null);
        _entityManager.AddComponentData(item, new BuildingItemInputDecision(source, true, 0));
        _entityManager.SetComponentEnabled<BuildingItemInputDecision>(item, true);
        _entityManager.SetComponentEnabled<BeltMovementState>(item, true);
        Entity site = CreateSite(1);
        Entity worker = CreateWorker();
        Entity assignment = CreateAssignment(worker, source, site, 1, DroneActionKindEnum.CollectFromStorage);
        Entity request = Submit(assignment);

        TransferTick();

        AssertResult(request, DroneItemTransferStatusEnum.Completed, 1);
        AssertStored(worker, new[] { ItemIndex.Iron });
        Assert.AreEqual(0, Stored(source).Length);
        Assert.AreEqual(1, Requirement(site).ReservedQuantity);
        Assert.IsFalse(_entityManager.Exists(item));

    }

    [Test]
    public void NewlyDepositedItem_IsCollectedThisTick_WhileSupplyAndCompletionWaitForLaterTicks()
    {
        _world.GetOrCreateSystem<BeltSpatialSyncSystem>();
        _buildingApply.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingItemStorageApplySystem>());
        _buildingApply.AddSystemToUpdateList(_world.GetOrCreateSystem<ConstructionLifecycleApplySystem>());
        _buildingApply.SortSystems();
        Entity source = CreateStorage(0);
        Entity item = CreateItem(Entity.Null);
        _entityManager.AddComponentData(item, new BuildingItemInputDecision(source, true, 0));
        _entityManager.SetComponentEnabled<BuildingItemInputDecision>(item, true);
        _entityManager.SetComponentEnabled<BeltMovementState>(item, true);
        Entity site = CreateSite(1);
        Entity worker = CreateWorker();
        Entity assignment = CreateAssignment(worker, source, site, 1, DroneActionKindEnum.CollectFromStorage);
        Entity collection = Submit(assignment);
        // 건물 입고품은 같은 틱 수집하지만 드론 단계 안의 수집→공급 연쇄는 허용하지 않는다.
        DroneActionReadyRequest readyToSupply = Ready(assignment, 2);
        readyToSupply.Action.Kind = DroneActionKindEnum.SupplyConstructionSite;
        readyToSupply.Action.Target = site;
        Entity supply = DroneActionRequestUtility.Submit(_entityManager, readyToSupply);
        Assert.IsTrue(_entityManager.HasComponent<ItemIdentity>(item));
        Assert.IsFalse(_entityManager.HasComponent<DisableRendering>(item));

        TransferTick();

        AssertResult(collection, DroneItemTransferStatusEnum.Completed, 1);
        AssertResult(supply, DroneItemTransferStatusEnum.Rejected, 0);
        AssertStored(worker, new[] { ItemIndex.Iron });
        Assert.IsTrue(_entityManager.Exists(site));
        Assert.AreEqual(0, Stored(source).Length);
        Assert.AreEqual(0, Requirement(site).DeliveredQuantity);
        Assert.AreEqual(1, Reservation(assignment).RemainingQuantity);
        Assert.AreEqual(1UL, Assignment(assignment).LastAppliedActionSequence);

        Entity finalSupply = Submit(assignment, 2);
        TransferTick();

        AssertResult(finalSupply, DroneItemTransferStatusEnum.Completed, 1);
        Assert.IsTrue(_entityManager.Exists(site));
        AssertStored(site, new[] { ItemIndex.Iron });
        Assert.AreEqual(0, Stored(worker).Length);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Completed, Assignment(assignment).State);
        Assert.AreEqual(2UL, Assignment(assignment).LastAppliedActionSequence);
        TransferTick();
        Assert.IsFalse(_entityManager.Exists(site));
        using var buildings = _entityManager.CreateEntityQuery(
            ComponentType.ReadOnly<BuildingIdentity>(), ComponentType.ReadOnly<Storage>());
        Assert.AreEqual(2, buildings.CalculateEntityCount(), "기존 공급원과 새 완공 창고가 존재한다.");
    }

    [Test]
    public void CollectionPlan_DoesNotIncludeStockAddedAfterDroneExecution()
    {
        Entity source = CreateStorage(0);
        Entity site = CreateSite(1);
        Entity worker = CreateWorker();
        Entity assignment = CreateAssignment(worker, source, site, 1, DroneActionKindEnum.CollectFromStorage);
        Entity request = Submit(assignment);
        _decision.Update();
        _execution.Update();

        // 드론 계획 준비 이후 외부 변경을 주입하여 계획 외 실물을 추가하지 않는 방어 계약을 검사한다.
        InventoryTestUtility.Add(_entityManager, source, ItemIndex.Iron, 0);
        ApplyDroneAndCommit();

        AssertResult(request, DroneItemTransferStatusEnum.Unavailable, 0);
        AssertStored(source, new[] { ItemIndex.Iron });
        Assert.AreEqual(0, Stored(worker).Length);
        Assert.AreEqual(0, Requirement(site).ReservedQuantity);
    }

    [TestCase(true, false)]
    [TestCase(true, true)]
    [TestCase(false, false)]
    [TestCase(false, true)]
    public void PickupRechecksAreaAfterThePreviousStage(bool disableSource, bool disableAfterExecution)
    {
        Entity source = CreateStorage(1);
        Entity target = CreateStorage(0);
        Entity worker = CreateWorker();
        Entity assignment = CreateTransportAssignment(worker, source, target, 1, DroneActionKindEnum.CollectFromStorage,
            DroneTransportAreaEnum.GeneralStorage, DroneTransportAreaEnum.GeneralStorage);
        Entity request = Submit(assignment);

        _decision.Update();
        Assert.IsTrue(_entityManager.GetComponentData<DroneItemTransferDecision>(request).CanExecute);
        if (disableAfterExecution)
        {
            _execution.Update();
            Assert.AreEqual(1, _entityManager.GetComponentData<DroneItemTransferDecision>(request).MaximumQuantity);
        }

        _entityManager.AddComponent<Disabled>(disableSource ? source : target);
        if (!disableAfterExecution)
        {
            _execution.Update();
            Assert.IsFalse(_entityManager.GetComponentData<DroneItemTransferDecision>(request).CanExecute);
        }
        ApplyDroneAndCommit();

        AssertResult(request, DroneItemTransferStatusEnum.Rejected, 0);
        AssertStored(source, new[] { ItemIndex.Iron });
        Assert.AreEqual(0, Stored(worker).Length);
    }

    [Test]
    public void SpaceFreedBySameTickBeltOutput_IsAvailableAfterTheBuildingBoundary()
    {
        Entity storage = CreateStorage(2, 1);
        ItemIndex outgoing = Stored(storage)[0];
        PrepareBeltOutput(storage, outgoing);
        Entity worker = CreateWorker(1, DroneCargoOriginEnum.Recovery);
        ItemIndex cargo = Stored(worker)[0];
        Entity assignment = CreateAssignment(worker, Entity.Null, storage, 1, DroneActionKindEnum.StoreCargo);
        Entity request = Submit(assignment);

        TransferTick();

        AssertResult(request, DroneItemTransferStatusEnum.Completed, 1);
        AssertWorldOutput(outgoing);
        Assert.AreEqual(2, Stored(storage).Length);
        Assert.Greater(InventoryTestUtility.Count(_entityManager, storage), 0);
        Assert.AreEqual(0, Stored(worker).Length);
    }

    [Test]
    public void CompetingDeposits_ShareSpaceConfirmedByTheBuildingBoundary()
    {
        Entity storage = CreateStorage(1, 1);
        ItemIndex outgoing = Stored(storage)[0];
        PrepareBeltOutput(storage, outgoing);
        Entity firstWorker = CreateWorker(1, DroneCargoOriginEnum.Supply);
        Entity secondWorker = CreateWorker(2, DroneCargoOriginEnum.Supply);
        ItemIndex firstItem = Stored(firstWorker)[0];
        ItemIndex[] secondItems = Stored(secondWorker);
        Entity firstAssignment = CreateAssignment(firstWorker, Entity.Null, storage, 1, DroneActionKindEnum.StoreCargo);
        Entity secondAssignment = CreateAssignment(secondWorker, Entity.Null, storage, 2, DroneActionKindEnum.StoreCargo);
        Entity earlier = Submit(secondAssignment);
        Entity later = Submit(firstAssignment);

        TransferTick();

        AssertResult(earlier, DroneItemTransferStatusEnum.Completed, 2);
        AssertResult(later, DroneItemTransferStatusEnum.Unavailable, 0);
        AssertWorldOutput(outgoing);
        AssertStored(storage, secondItems);
        AssertStored(firstWorker, new[] { firstItem });
        Assert.AreEqual(0, Stored(secondWorker).Length);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Retargeting, Assignment(firstAssignment).State);
    }

    [Test]
    public void DemolitionRetry_DoesNotOpenItsReleasedSlotForOtherDeliveriesInTheSameTick()
    {
        Entity storage = CreateStorage(1, 2);
        InventoryTestUtility.Add(_entityManager, storage, ItemIndex.Iron, 1);
        _entityManager.AddBuffer<DroneStationReservedSlotElement>(storage);
        Entity crewMember = CreateWorker();
        Entity demolitionTarget = CreateStorage(0);
        Entity root = _entityManager.CreateEntity(typeof(DroneLogisticsTask), typeof(BuildingDemolitionResult));
        _entityManager.SetComponentData(root, new DroneLogisticsTask
        {
            Kind = DroneLogisticsTaskKindEnum.BuildingDemolition,
            Target = demolitionTarget,
            State = DroneLogisticsTaskStateEnum.ExecutionConfirmed
        });
        // EndBuilding에서 Retry가 공개되면 Drone Lifecycle은 인계 요청보다 먼저 집결 슬롯을 반환한다.
        _entityManager.SetComponentData(root, new BuildingDemolitionResult { Status = BuildingDemolitionResultStatus.Retry });
        Entity crewAssignment = _entityManager.CreateEntity(typeof(DroneTaskAssignment));
        _entityManager.SetComponentData(crewAssignment, new DroneTaskAssignment
        {
            Worker = crewMember, Task = root, Source = demolitionTarget, Destination = storage,
            NextAction = DroneActionKindEnum.DemolishBuilding, AssignedQuantity = 1, ItemType = ItemIndex.Iron,
            State = DroneTaskAssignmentStateEnum.AwaitingDelivery, Revision = 1
        });
        _entityManager.SetComponentData(crewMember, new DroneWorkerAssignment { Assignment = crewAssignment });
        using var registries = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        Assert.IsTrue(DroneDemolitionStorageUtility.TryReserveRefund(_entityManager, storage, registries.GetSingletonEntity(),
            root, crewMember, ItemIndex.Iron, 1, out _));
        Assert.AreEqual(0, _entityManager.GetBuffer<DroneStationReservedSlotElement>(storage, true)[0].SlotIndex);

        Entity firstWorker = CreateWorker(1, DroneCargoOriginEnum.Recovery);
        Entity secondWorker = CreateWorker(1, DroneCargoOriginEnum.Recovery);
        Entity first = Submit(CreateAssignment(firstWorker, Entity.Null, storage, 1, DroneActionKindEnum.StoreCargo));
        Entity second = Submit(CreateAssignment(secondWorker, Entity.Null, storage, 1, DroneActionKindEnum.StoreCargo));
        TransferTick();

        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(storage, true).IsEmpty);
        AssertResult(first, DroneItemTransferStatusEnum.Completed, 1);
        AssertResult(second, DroneItemTransferStatusEnum.Unavailable, 0);
        var slots = _entityManager.GetBuffer<StorageSlotElement>(storage, true);
        Assert.AreEqual(1, slots[0].Quantity);
        Assert.AreEqual(2, slots[1].Quantity);
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneCargoState>(secondWorker).Quantity);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ReservedAndUnreservedDeliveries_CanShareTheSameSlot(bool ownerFirst)
    {
        Entity storage = CreateStorage(0, 1);
        _entityManager.AddBuffer<DroneStationReservedSlotElement>(storage);
        Entity owner = CreateWorker(1, DroneCargoOriginEnum.DemolitionRecovery);
        Entity other = CreateWorker(1, DroneCargoOriginEnum.Recovery);
        Entity reserved = CreateAssignment(owner, Entity.Null, storage, 1, DroneActionKindEnum.StoreCargo);
        Entity unreserved = CreateAssignment(other, Entity.Null, storage, 1, DroneActionKindEnum.StoreCargo);
        using var registries = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        Assert.IsTrue(DroneDemolitionStorageUtility.TryReserveRefund(_entityManager, storage, registries.GetSingletonEntity(),
            Assignment(reserved).Task, owner, ItemIndex.Iron, 1, out _));

        Entity first = Submit(ownerFirst ? reserved : unreserved);
        Entity second = Submit(ownerFirst ? unreserved : reserved);
        TransferTick();

        AssertResult(first, DroneItemTransferStatusEnum.Completed, 1);
        AssertResult(second, DroneItemTransferStatusEnum.Completed, 1);
        Assert.AreEqual(2, _entityManager.GetBuffer<StorageSlotElement>(storage, true)[0].Quantity);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(storage, true).IsEmpty);
    }

    [Test]
    public void UnavailableItemTypeDeposit_DoesNotConsumeTheOldSpaceBudgetOfTheFollowingCompatibleType()
    {
        Entity storage = CreateStorage(1, 1);
        ItemIndex existingIron = Stored(storage)[0];
        Entity copperWorker = CreateWorker(1, DroneCargoOriginEnum.Supply, ItemIndex.Copper);
        Entity ironWorker = CreateWorker(1, DroneCargoOriginEnum.Supply);
        ItemIndex copper = Stored(copperWorker)[0];
        ItemIndex iron = Stored(ironWorker)[0];
        Entity copperAssignment = CreateAssignment(copperWorker, Entity.Null, storage, 1,
            DroneActionKindEnum.StoreCargo, ItemIndex.Copper);
        Entity ironAssignment = CreateAssignment(ironWorker, Entity.Null, storage, 1, DroneActionKindEnum.StoreCargo);
        Entity earlier = Submit(copperAssignment);
        Entity later = Submit(ironAssignment);

        TransferTick();

        AssertResult(earlier, DroneItemTransferStatusEnum.Unavailable, 0);
        AssertResult(later, DroneItemTransferStatusEnum.Completed, 1);
        AssertStored(copperWorker, new[] { copper });
        Assert.AreEqual(ItemIndex.Copper, _entityManager.GetComponentData<DroneCargoState>(copperWorker).ItemType);
        Assert.AreEqual(ItemIndex.Copper, _entityManager.GetComponentData<DroneCargoState>(copperWorker).ItemType);
        AssertStored(storage, new[] { existingIron, iron });
        Assert.AreEqual(0, Stored(ironWorker).Length);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Retargeting, Assignment(copperAssignment).State);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.Completed, Assignment(ironAssignment).State);
    }

    [Test]
    public void DecisionAndExecution_LeaveItemsAssignmentAndReservationsUnchangedUntilStateApply()
    {
        Entity source = CreateStorage(3);
        ItemIndex[] originals = Stored(source);
        Entity site = CreateSite(3);
        Entity worker = CreateWorker();
        Entity assignment = CreateAssignment(worker, source, site, 3, DroneActionKindEnum.CollectFromStorage);
        Entity request = Submit(assignment);

        _decision.Update();
        AssertCollectionNotApplied(source, worker, site, assignment, request, originals);
        _execution.Update();
        // 앞선 단계가 원본 변경을 ECB로 우회 기록하지 않았는지도 확인한다.
        _world.GetOrCreateSystemManaged<EndSimulationEntityCommandBufferSystem>().Update();
        AssertCollectionNotApplied(source, worker, site, assignment, request, originals);

        ApplyDroneAndCommit();

        AssertResult(request, DroneItemTransferStatusEnum.Completed, 3);
        AssertStored(worker, originals);
        Assert.AreEqual(0, Stored(source).Length);
        Assert.AreEqual(1UL, Assignment(assignment).LastAppliedActionSequence);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.MovingToDestination, Assignment(assignment).State);
    }

    [Test]
    public void ClearanceItemMovedOutsideSiteBeforeRecovery_RemainsWorldItemAndDoesNotEnterCargo()
    {
        CreateSite(1);
        Entity item = CreateItem(Entity.Null);
        Entity storage = CreateStorage(0);
        Entity worker = CreateWorker();
        Entity assignment = CreateAssignment(worker, item, storage, 1, DroneActionKindEnum.RecoverWorldItem);
        Entity taskEntity = Assignment(assignment).Task;
        var task = _entityManager.GetComponentData<DroneLogisticsTask>(taskEntity);
        task.RecoveryReason = DroneRecoveryReasonEnum.SiteClearance;
        _entityManager.SetComponentData(taskEntity, task);
        Entity request = Submit(assignment);
        // 요청 접수 이후 바닥 실물이 현장 점유 범위 밖으로 이동한 현재 상태를 준비한다.
        _entityManager.SetComponentData(item, new GridPosition(new int2(40, 40)));
        _entityManager.SetComponentData(item, LocalTransform.FromPosition(new float3(40f, 40f, 0f)));

        TransferTick();

        AssertResult(request, DroneItemTransferStatusEnum.Rejected, 0);
        Assert.IsTrue(_entityManager.HasComponent<ItemIdentity>(item));
        Assert.AreEqual(new int2(40, 40), _entityManager.GetComponentData<GridPosition>(item).Value);
        Assert.IsFalse(_entityManager.HasComponent<DisableRendering>(item));
        Assert.AreEqual(0, Stored(worker).Length);
        Assert.AreEqual(0, Stored(storage).Length);
        // 이 격리 fixture는 인계 Consumer만 실행한다. 낡은 도착은 거절하고 배정 중단은 이동/작업 소유자에게 남긴다.
        Assert.AreEqual(DroneTaskAssignmentStateEnum.AwaitingCollection, Assignment(assignment).State);
        Assert.AreEqual(assignment, _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment);
        Assert.AreEqual(0UL, Assignment(assignment).LastAppliedActionSequence);
    }

    [Test]
    public void IncreasedCommonCapacity_DoesNotIncreasePreviouslyAssignedCollectionQuantity()
    {
        Entity source = CreateStorage(3);
        Entity site = CreateSite(3);
        Entity worker = CreateWorker();
        Entity assignment = CreateAssignment(worker, source, site, 1, DroneActionKindEnum.CollectFromStorage);
        _entityManager.SetComponentData(_capacity, new DroneCapacityState { CarryingCapacity = 10 });
        Entity request = Submit(assignment);

        TransferTick();

        AssertResult(request, DroneItemTransferStatusEnum.Completed, 1);
        Assert.AreEqual(1, Stored(worker).Length);
        Assert.AreEqual(2, Stored(source).Length);
        Assert.AreEqual(1, Assignment(assignment).AssignedQuantity);
        Assert.AreEqual(1, Reservation(assignment).RemainingQuantity);
    }

    [Test]
    public void UnconsumedResult_KeepsCancelledAssignmentAlive_UntilResultConsumption()
    {
        Entity source = CreateStorage(0);
        Entity site = CreateSite(1);
        Entity worker = CreateWorker();
        Entity assignment = CreateAssignment(worker, source, site, 1, DroneActionKindEnum.CollectFromStorage);
        Entity request = Submit(assignment);
        TransferTick();
        AssertResult(request, DroneItemTransferStatusEnum.Unavailable, 0);
        CleanupManagement();
        Assert.IsTrue(_entityManager.Exists(assignment), "수행부가 읽지 않은 결과가 있으면 배정을 삭제하지 않는다.");
        Assert.IsTrue(DroneActionRequestUtility.TryConsumeResult(_entityManager, request, out var consumed));
        Assert.AreEqual(DroneItemTransferStatusEnum.Unavailable, consumed.Status);
        Assert.IsFalse(_entityManager.Exists(request));
        Assert.IsFalse(DroneActionRequestUtility.TryConsumeResult(_entityManager, request, out _));

        CleanupManagement();

        Assert.IsFalse(_entityManager.Exists(assignment));
        Assert.AreEqual(0, Requirement(site).ReservedQuantity);
        Assert.AreEqual(Entity.Null, _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment);
    }

    private void CleanupManagement()
    {
        // 작업 무효화/정리는 이 경계를 검증하는 테스트에서만 실행한다.
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<DroneTaskDecisionSystem>());
        _reservation.Update();
        TransferTick();
    }

    private void TransferTick()
    {
        // 건물 결과를 확정한 다음 드론 입력을 준비한다. 드론 실행 중 새 적재품은 기존 계획에 추가하지 않는다.
        _buildingApply.SortSystems();
        Entities.PrepareConstructionConfiguration();
        _building.Update();
        _decision.Update();
        _execution.Update();
        ApplyDroneAndCommit();
    }

    private void ApplyDroneAndCommit()
    {
        _apply.Update();
        _commit.Update();
    }

    private void AssertWorldOutput(ItemIndex type)
    {
        using var items = _entityManager.CreateEntityQuery(typeof(ItemIdentity));
        Entity output = items.GetSingletonEntity();
        Assert.AreEqual(type, _entityManager.GetComponentData<ItemIdentity>(output).Type);
        Assert.IsTrue(_entityManager.IsComponentEnabled<BeltMovementState>(output));
    }

    private void PrepareBeltOutput(Entity storage, ItemIndex item)
    {
        var sync = _world.GetOrCreateSystem<BeltSpatialSyncSystem>();
        int2 outputPosition = new int2(1, 0);
        Entities.CreateBelt(outputPosition, DirectionEnum.Right);
        Simulation.UpdateAndComplete(sync);
        _buildingApply.AddSystemToUpdateList(_world.GetOrCreateSystem<BuildingItemStorageApplySystem>());
        _buildingApply.SortSystems();
        _entityManager.AddComponentData(storage, new BuildingItemOutputDecision(true, item, outputPosition));
        _entityManager.SetComponentEnabled<BuildingItemOutputDecision>(storage, true);
    }

    private void AssertCollectionNotApplied(Entity source, Entity worker, Entity site, Entity assignment,
        Entity request, ItemIndex[] originals)
    {
        AssertStored(source, originals);
        Assert.AreEqual(0, Stored(worker).Length);
        Assert.AreEqual(3, Assignment(assignment).AssignedQuantity);
        Assert.AreEqual(0UL, Assignment(assignment).LastAppliedActionSequence);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.AwaitingCollection, Assignment(assignment).State);
        Assert.AreEqual(assignment, _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment);
        Assert.AreEqual(3, Reservation(assignment).RemainingQuantity);
        Assert.AreEqual(3, Requirement(site).ReservedQuantity);
        Assert.AreEqual(0, Requirement(site).DeliveredQuantity);
        Assert.IsTrue(_entityManager.HasComponent<DroneActionReadyRequest>(request));
        Assert.IsFalse(_entityManager.HasComponent<DroneItemTransferResult>(request));
    }

    [Test]
    public void ProductPickup_UsesOnlyProductBufferAndPreservesQuantityThroughDelivery()
    {
        Entity source = CreateStorage(1);
        TestEntityFactory.SetBuildingIdentity(_entityManager, source, TestBuildingIds.Crafter);
        _entityManager.AddBuffer<ProductSlotElement>(source);
        _entityManager.AddComponentData(source, new ProductOutputCursor(2));
        _entityManager.GetBuffer<ProductSlotElement>(source).Add(new ProductSlotElement(0, ItemIndex.Iron, 1));
        Entity target = CreateStorage(0);
        Entity worker = CreateWorker();
        Entity assignment = CreateTransportAssignment(worker, source, target, 1,
            DroneActionKindEnum.CollectFromStorage, DroneTransportAreaEnum.Product, DroneTransportAreaEnum.GeneralStorage);
        Entity request = Submit(assignment);
        TransferTick();
        AssertResult(request, DroneItemTransferStatusEnum.Completed, 1);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, source));
        Assert.AreEqual(0, _entityManager.GetComponentData<ProductOutputCursor>(source).NextSlot);
        Assert.AreEqual(0, _entityManager.GetBuffer<ProductSlotElement>(source).Length);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, worker, ItemIndex.Iron));
        _entityManager.SetComponentData(assignment, WithArrival(Assignment(assignment)));
        Entity delivery = Submit(assignment, 2);
        TransferTick();
        AssertResult(delivery, DroneItemTransferStatusEnum.Completed, 1);
        Assert.Greater(InventoryTestUtility.Count(_entityManager, target), 0);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, target, ItemIndex.Iron));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ResearchDeposits_ShareTwoCycleBudgetAndRejectCompletedResearch(bool completedBeforeApply)
    {
        Entity target = CreateStorage(1, 2);
        TestEntityFactory.SetBuildingIdentity(_entityManager, target, TestBuildingIds.ResearchBuilding);
        _entityManager.AddComponentData(target, new ResearchCycleState());
        _entityManager.AddBuffer<ResearchRecoveryElement>(target);
        _entityManager.AddBuffer<BuildingInputSlotElement>(target).Add(new BuildingInputSlotElement(ItemIndex.Iron));
        _entityManager.GetBuffer<BuildingInputSlotElement>(target).Add(new BuildingInputSlotElement(ItemIndex.Iron));
        Entity registry = _entityManager.CreateEntity(typeof(ResearchRegistry), typeof(ResearchState));
        _entityManager.SetComponentData(registry, new ResearchState { ActiveResearchId = 14000001 });
        _entityManager.AddBuffer<ResearchDefinitionElement>(registry).Add(new ResearchDefinitionElement
            { StableId = 14000001, IngredientStart = 0, IngredientCount = 1 });
        _entityManager.AddBuffer<ResearchIngredientElement>(registry).Add(new ResearchIngredientElement { ItemType = ItemIndex.Iron, Amount = 1 });
        _entityManager.AddBuffer<ResearchProgressElement>(registry).Add(new ResearchProgressElement { ResearchId = 14000001 });
        Entity first = CreateWorker(1, DroneCargoOriginEnum.Supply);
        Entity second = CreateWorker(1, DroneCargoOriginEnum.Supply);
        Entity firstAssignment = CreateTransportAssignment(first, Entity.Null, target, 1, DroneActionKindEnum.StoreCargo,
            DroneTransportAreaEnum.GeneralStorage, DroneTransportAreaEnum.Input);
        Entity secondAssignment = CreateTransportAssignment(second, Entity.Null, target, 1, DroneActionKindEnum.StoreCargo,
            DroneTransportAreaEnum.GeneralStorage, DroneTransportAreaEnum.Input);
        Submit(firstAssignment);
        Submit(secondAssignment);
        _decision.Update();
        _execution.Update();
        _entityManager.CompleteAllTrackedJobs();
        if (completedBeforeApply) _entityManager.SetComponentData(registry, default(ResearchState));
        ApplyDroneAndCommit();
        Assert.AreEqual(completedBeforeApply ? 1 : 2, InventoryTestUtility.Count(_entityManager, target));
        int retained = InventoryTestUtility.Count(_entityManager, first) + InventoryTestUtility.Count(_entityManager, second);
        Assert.AreEqual(completedBeforeApply ? 2 : 1, retained);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ExportChecksDestinationBeforePickupAndDelivery(bool loaded)
    {
        var source = CreateStorage(loaded ? 0 : 1);
        var target = CreateStorage(0);
        var worker = loaded ? CreateWorker(1, DroneCargoOriginEnum.Recovery) : CreateWorker();
        var assignment = CreateTransportAssignment(worker, source, target, 1,
            loaded ? DroneActionKindEnum.StoreCargo : DroneActionKindEnum.CollectFromStorage,
            DroneTransportAreaEnum.GeneralStorage, DroneTransportAreaEnum.GeneralStorage);
        _entityManager.AddComponent<DroneInputDisabled>(target);

        var request = Submit(assignment);
        TransferTick();
        AssertResult(request, DroneItemTransferStatusEnum.Rejected, 0);
        Assert.AreEqual(loaded ? 0 : 1, Stored(source).Length);
        Assert.AreEqual(loaded ? 1 : 0, Stored(worker).Length);
        Assert.IsEmpty(Stored(target));
    }

    [Test]
    public void InputDeliveryRetainsCargoAndReservationDuringRecipeHold()
    {
        Entity target = CreateStorage(0, 1);
        _entityManager.AddBuffer<BuildingInputSlotElement>(target).Add(new BuildingInputSlotElement(ItemIndex.Iron));
        _entityManager.AddComponent<CrafterRecipeInputHold>(target);
        Entity worker = CreateWorker(1, DroneCargoOriginEnum.Supply);
        Entity assignment = CreateTransportAssignment(worker, Entity.Null, target, 1, DroneActionKindEnum.StoreCargo,
            DroneTransportAreaEnum.GeneralStorage, DroneTransportAreaEnum.Input);

        Entity blocked = Submit(assignment);
        TransferTick();
        AssertResult(blocked, DroneItemTransferStatusEnum.Unavailable, 0);
        Assert.IsEmpty(Stored(target));
        Assert.AreEqual(1, Stored(worker).Length);
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneTransportReservation>(assignment).RemainingQuantity);
        Assert.AreEqual(DroneTaskAssignmentStateEnum.AwaitingDelivery, Assignment(assignment).State);

        _entityManager.RemoveComponent<CrafterRecipeInputHold>(target);
        Entity delivered = Submit(assignment, 2);
        TransferTick();
        AssertResult(delivered, DroneItemTransferStatusEnum.Completed, 1);
        AssertStored(target, new[] { ItemIndex.Iron });
        Assert.IsEmpty(Stored(worker));
    }

    private static DroneTaskAssignment WithArrival(DroneTaskAssignment assignment)
    {
        assignment.State = DroneTaskAssignmentStateEnum.AwaitingDelivery;
        assignment.NextAction = DroneActionKindEnum.StoreCargo;
        return assignment;
    }

    private Entity CreateTransportAssignment(Entity worker, Entity source, Entity destination, int quantity,
        DroneActionKindEnum action, DroneTransportAreaEnum sourceArea, DroneTransportAreaEnum destinationArea)
    {
        bool import = destinationArea == DroneTransportAreaEnum.Input;
        Entity task = _entityManager.CreateEntity(typeof(DroneLogisticsTask), typeof(DroneTransportRequirement), typeof(DroneTransportProgress));
        _entityManager.SetComponentData(task, new DroneLogisticsTask
        {
            Kind = import ? DroneLogisticsTaskKindEnum.StorageImport : DroneLogisticsTaskKindEnum.StorageExport,
            Target = import ? destination : source, ItemType = ItemIndex.Iron,
            Area = import ? destinationArea : sourceArea, State = DroneLogisticsTaskStateEnum.Open, CreationSequence = (ulong)task.Index + 1
        });
        _entityManager.SetComponentData(task, new DroneTransportRequirement { Quantity = quantity });
        _entityManager.SetComponentData(task, new DroneTransportProgress { ReservedQuantity = quantity });
        Entity assignment = _entityManager.CreateEntity(typeof(DroneTaskAssignment), typeof(DroneTransportReservation));
        _entityManager.SetComponentData(assignment, new DroneTaskAssignment
        {
            Worker = worker, Task = task, Source = source, Destination = destination, SourceArea = sourceArea, DestinationArea = destinationArea,
            ItemType = ItemIndex.Iron, AssignedQuantity = quantity, Revision = 1,
            State = action == DroneActionKindEnum.CollectFromStorage ? DroneTaskAssignmentStateEnum.AwaitingCollection : DroneTaskAssignmentStateEnum.AwaitingDelivery,
            NextAction = action
        });
        _entityManager.SetComponentData(assignment, new DroneTransportReservation { Task = task, RemainingQuantity = quantity });
        _entityManager.SetComponentData(worker, new DroneWorkerAssignment { Assignment = assignment });
        return assignment;
    }

    private Entity CreateStorage(int count, int slots = 16)
    {
        Entity storage = _entityManager.CreateEntity();
        TestEntityFactory.SetBuildingIdentity(_entityManager, storage, TestBuildingIds.Storage);
        _entityManager.AddComponentData(storage, new GridPosition(int2.zero));
        _entityManager.AddComponentData(storage, new Storage(slots));
        _entityManager.AddComponentData(storage, new StorageFilter(StorageFilterMode.AllowAll));
        _entityManager.AddComponentData(storage, new PlacementStamp(1, 0));
        InventoryTestUtility.Initialize(_entityManager, storage);
        AddItems(storage, count);
        return storage;
    }

    private Entity CreateSite(int required)
    {
        Entity site = _entityManager.CreateEntity();

        _entityManager.AddComponentData(site, new ConstructionSite(targetBuildingId: TestBuildingIds.Storage));
        _entityManager.AddComponentData(site, new GridPosition(int2.zero));
        _entityManager.AddComponentData(site, new BuildingFootprint(new int2(1, 1)));
        _entityManager.AddComponentData(site, new Direction(DirectionEnum.Up));
        _entityManager.AddComponentData(site, new PlacementStamp(1, 0));
        InventoryTestUtility.Initialize(_entityManager, site);
        _entityManager.AddBuffer<ConstructionMaterialRequirementElement>(site).Add(
            new ConstructionMaterialRequirementElement(ItemIndex.Iron, required));
        return site;
    }

    private Entity CreateWorker(int cargoCount = 0, DroneCargoOriginEnum origin = DroneCargoOriginEnum.None,
        ItemIndex? itemType = null)
    {
        var actualType = itemType ?? ItemIndex.Iron;
        Entity worker = _entityManager.CreateEntity(typeof(DroneWorker));
        _entityManager.AddComponentData(worker, LocalTransform.Identity);
        _entityManager.AddComponentData(worker, new DroneBatteryState { CurrentCharge = 100f });
        _entityManager.AddComponentData(worker, new DroneWorkerObservation
        {
            Position = float3.zero,
            Revision = 1,
            CanAcceptTask = true
        });
        _entityManager.AddComponentData(worker, new DroneWorkerAssignment());
        _entityManager.AddComponentData(worker, new DroneCargoState { Origin = origin });
        InventoryTestUtility.Initialize(_entityManager, worker);
        AddItems(worker, cargoCount, actualType);
        return worker;
    }

    private void AddItems(Entity owner, int count, ItemIndex? itemType = null)
    {
        var actualType = itemType ?? ItemIndex.Iron;
        for (int i = 0; i < count; i++) InventoryTestUtility.Add(_entityManager, owner, actualType, i / 2);
    }

    private Entity CreateItem(Entity unusedOwner, ItemIndex? itemType = null)
    {
        var actualType = itemType ?? ItemIndex.Iron;
        Entity item = _entityManager.CreateEntity();
        _entityManager.AddComponentData(item, new ItemIdentity(actualType));
        _entityManager.AddComponentData(item, new GridPosition(int2.zero));
        _entityManager.AddComponentData(item, new Direction(DirectionEnum.Up));
        _entityManager.AddComponentData(item, LocalTransform.Identity);

        _entityManager.AddComponentData(item, new DestroyItemRequest());
        _entityManager.SetComponentEnabled<DestroyItemRequest>(item, false);
        _entityManager.AddComponentData(item, new BeltMovementState(0f));
        _entityManager.SetComponentEnabled<BeltMovementState>(item, false);
        
        return item;
    }

    private Entity CreateAssignment(Entity worker, Entity source, Entity destination, int quantity, DroneActionKindEnum action,
        ItemIndex? itemType = null)
    {
        var actualType = itemType ?? ItemIndex.Iron;
        bool supply = action == DroneActionKindEnum.CollectFromStorage || action == DroneActionKindEnum.SupplyConstructionSite;
        Entity task = _entityManager.CreateEntity(typeof(DroneLogisticsTask));
        _entityManager.SetComponentData(task, new DroneLogisticsTask
        {
            Kind = supply ? DroneLogisticsTaskKindEnum.ConstructionSupply : DroneLogisticsTaskKindEnum.WorldItemRecovery,
            State = DroneLogisticsTaskStateEnum.Open,
            Target = supply ? destination : source,
            ItemType = actualType,
            CreationSequence = 1,
            RecoveryReason = supply ? DroneRecoveryReasonEnum.None : DroneRecoveryReasonEnum.DroneDrop
        });
        Entity assignment = _entityManager.CreateEntity(typeof(DroneTaskAssignment), typeof(ConstructionSupplyReservation));
        _entityManager.SetComponentData(assignment, new DroneTaskAssignment
        {
            Worker = worker,
            Task = task,
            Source = source,
            Destination = destination,
            ItemType = actualType,
            AssignedQuantity = quantity,
            Revision = 1,
            State = action == DroneActionKindEnum.CollectFromStorage || action == DroneActionKindEnum.RecoverWorldItem
                ? DroneTaskAssignmentStateEnum.AwaitingCollection
                : action == DroneActionKindEnum.DropCargo ? DroneTaskAssignmentStateEnum.Retargeting : DroneTaskAssignmentStateEnum.AwaitingDelivery,
            NextAction = action,
            DropPosition = (int2)math.floor(_entityManager.GetComponentData<DroneWorkerObservation>(worker).Position.xy)
        });
        _entityManager.SetComponentData(worker, new DroneWorkerAssignment { Assignment = assignment });
        _entityManager.SetComponentData(assignment, new ConstructionSupplyReservation
        {
            Site = supply ? destination : Entity.Null,
            ItemType = actualType,
            AssignmentRevision = 1,
            RemainingQuantity = supply ? quantity : 0
        });
        if (supply)
        {
            var requirement = Requirement(destination);
            requirement.ReservedQuantity += quantity;
            var requirements = _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(destination);
            requirements[0] = requirement;
        }
        return assignment;
    }

    private Entity Submit(Entity assignment, ulong sequence = 1)
    {
        var current = Assignment(assignment);
        if (current.NextAction == DroneActionKindEnum.SupplyConstructionSite || current.NextAction == DroneActionKindEnum.StoreCargo)
        {
            // 이 fixture는 인계 Consumer의 도착 입력을 준비한다. 실제 이동은 이동 통합 fixture에서 검증한다.
            Assert.IsTrue(DroneTargetPointUtility.TryGetTargetPoint(_entityManager, current.Destination, out var point));
            var observation = _entityManager.GetComponentData<DroneWorkerObservation>(current.Worker);
            observation.Position = new float3(point, 0f);
            observation.Revision++;
            _entityManager.SetComponentData(current.Worker, observation);
            _entityManager.SetComponentData(current.Worker, LocalTransform.FromPosition(observation.Position));
            current.State = DroneTaskAssignmentStateEnum.AwaitingDelivery;
            _entityManager.SetComponentData(assignment, current);
        }
        return DroneActionRequestUtility.Submit(_entityManager, Ready(assignment, sequence));
    }

    private DroneActionReadyRequest Ready(Entity entity, ulong sequence = 1)
    {
        var assignment = Assignment(entity);
        var observation = _entityManager.GetComponentData<DroneWorkerObservation>(assignment.Worker);
        bool collect = assignment.NextAction == DroneActionKindEnum.CollectFromStorage || assignment.NextAction == DroneActionKindEnum.RecoverWorldItem;
        return new DroneActionReadyRequest
        {
            Action = new DroneActionIdentity
            {
                Assignment = entity,
                AssignmentRevision = assignment.Revision,
                Sequence = sequence,
                Worker = assignment.Worker,
                Kind = assignment.NextAction,
                Target = assignment.NextAction == DroneActionKindEnum.DropCargo ? Entity.Null : collect ? assignment.Source : assignment.Destination
            },
            WorkerObservationRevision = observation.Revision,
            WorldPosition = (int2)math.floor(observation.Position.xy)
        };
    }

    private void AssertResult(Entity request, DroneItemTransferStatusEnum status, int count)
    {
        Assert.IsTrue(_entityManager.Exists(request));
        Assert.IsFalse(_entityManager.HasComponent<DroneActionReadyRequest>(request));
        Assert.IsTrue(_entityManager.HasComponent<DroneItemTransferResult>(request));
        var result = _entityManager.GetComponentData<DroneItemTransferResult>(request);
        Assert.AreEqual(status, result.Status);
        Assert.AreEqual(count, result.MovedQuantity);
    }

    private void AssertStored(Entity owner, ItemIndex[] expected)
    {
        CollectionAssert.AreEquivalent(expected, Stored(owner));
    }



    private ItemIndex[] Stored(Entity owner) => InventoryTestUtility.Types(_entityManager, owner);

    private ConstructionMaterialRequirementElement Requirement(Entity site) =>
        _entityManager.GetBuffer<ConstructionMaterialRequirementElement>(site, true)[0];

    private ConstructionSupplyReservation Reservation(Entity assignment) =>
        _entityManager.GetComponentData<ConstructionSupplyReservation>(assignment);

    private DroneTaskAssignment Assignment(Entity entity) => _entityManager.GetComponentData<DroneTaskAssignment>(entity);
}
