using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine.TestTools;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public partial class DroneStationDemolitionTests
{
    private void VerifyArrivalThenDemolition(Entity source, Entity destination, int total)
    {
        // 철거 마무리에 방금 수납한 기체를 다시 출고할 수 있으므로 입고 경계와 철거 종료를 따로 검사한다.
        for (int tick = 0; tick < 90 && InventoryTestUtility.Count(_entityManager, destination, ItemIndex.Drone) == 0; tick++)
        {
            Tick(10f);
            Assert.AreEqual(total, TotalDroneUnits());
        }
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, destination, ItemIndex.Drone));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).IsEmpty);
        Assert.IsTrue(_entityManager.GetBuffer<DockedDroneElement>(destination).IsEmpty);
        Assert.IsTrue(_entityManager.Exists(source));
        for (int tick = 0; tick < 90 && _entityManager.Exists(source); tick++) Tick(10f);
        Assert.IsFalse(_entityManager.Exists(source));
        Assert.AreEqual(total, TotalDroneUnits());
    }

    [Test]
    public void DedicatedOnlyStationReceivesAfterTemporaryPowerLossWithoutGrantingEnergy()
    {
        Entity source = Station(int2.zero, 2);
        Entity destination = Station(new int2(10, 0), 1);
        _entityManager.RemoveComponent<GeneralItemStorage>(destination);
        _entityManager.SetComponentData(destination, new PowerSupplyResult());
        AddStationDrone(source);
        Entity task = Demolish(source);
        for (int tick = 0; tick < 30; tick++) Tick(1f);
        var member = Member(task);
        Assert.AreEqual(destination, member.Destination);
        Assert.AreEqual(DroneStationRelocationStageEnum.Charging, member.Stage);
        Assert.AreEqual(destination, _entityManager.GetComponentData<DroneDocked>(member.Drone).Station);
        Assert.Less(_entityManager.GetComponentData<DroneBatteryState>(member.Drone).CurrentCharge, 100f);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, destination, ItemIndex.Drone));
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).Length);
        _entityManager.SetComponentData(destination, new PowerSupplyResult { SupplyRatio = 1, AllocatedEnergy = 1000f });
        Tick(1f);
        Assert.AreEqual(100f, _entityManager.GetComponentData<DroneBatteryState>(member.Drone).CurrentCharge);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, destination, ItemIndex.Drone));
        VerifyArrivalThenDemolition(source, destination, 1);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void NoUsableCharger_PreservesSourceWithoutReservingAndRetriesOrCancels(bool cancel)
    {
        Entity source = Station(int2.zero, 2);
        Entity noCharger = Station(new int2(10, 0), 2);
        Entity noSupply = Station(new int2(12, 0), 2);
        _entityManager.RemoveComponent<DroneChargingPreparationElement>(noCharger);
        _entityManager.RemoveComponent<PowerSupplyResult>(noSupply);
        AddStationDrone(source);
        Entity task = Demolish(source);
        for (int tick = 0; tick < 90; tick++) Tick(10f);
        Assert.IsFalse(_entityManager.GetComponentData<PreparingStationDemolition>(source).Started);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationRelocationMemberElement>(task).IsEmpty);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Drone));
        if (cancel)
        {
            var request = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
            Tick();
            Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, request, out var result));
            Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
            Tick();
            Assert.IsFalse(_entityManager.HasComponent<PreparingStationDemolition>(source));
            Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Drone));
        }
        else
        {
            Entity backup = Station(new int2(20, 0), 2);
            VerifyArrivalThenDemolition(source, backup, 1);
        }
        foreach (var unusable in new[] { noCharger, noSupply })
        {
            Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(unusable).IsEmpty);
            Assert.IsTrue(_entityManager.GetBuffer<DockedDroneElement>(unusable).IsEmpty);
            Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, unusable, ItemIndex.Drone));
        }
        Assert.AreEqual(1, TotalDroneUnits());
    }

    [Test]
    public void PartlyChargedWorkerAtNonChargingSource_UsesItsActualReachAndWaitsForASafeRoute()
    {
        Entity source = Station(int2.zero, 2);
        _entityManager.RemoveComponent<DroneChargingPreparationElement>(source);
        Entity far = Station(new int2(30, 0), 2);
        Entity drone = Worker(new float3(0.5f, 0.5f, 0), 15f);
        _entityManager.AddComponentData(drone, new DroneDocked { Station = source, SlotIndex = -1 });
        _entityManager.GetBuffer<DockedDroneElement>(source).Add(new DockedDroneElement { Drone = drone, SlotIndex = -1 });
        Demolish(source);
        for (int tick = 0; tick < 10; tick++) Tick(1f);
        Assert.IsFalse(_entityManager.GetComponentData<PreparingStationDemolition>(source).Started);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(far).IsEmpty);
        Assert.AreEqual(15f, _entityManager.GetComponentData<DroneBatteryState>(drone).CurrentCharge);
        Assert.AreEqual(source, _entityManager.GetComponentData<DroneDocked>(drone).Station);
        Entity near = Station(new int2(12, 0), 2);
        VerifyArrivalThenDemolition(source, near, 1);
    }

    [Test]
    public void NonChargingStationCannotBridgeAnOtherwiseUnreachableRoute()
    {
        SetDroneMaximumStack(1);
        Entity source = Station(int2.zero, 1);
        Entity relay = Station(new int2(85, 0), 1);
        Entity destination = Station(new int2(170, 0), 2);
        _entityManager.RemoveComponent<DroneChargingPreparationElement>(relay);
        AddStationDrone(relay);
        AddStationDrone(source);
        Demolish(source);
        for (int tick = 0; tick < 6; tick++) Tick(10f);
        Assert.IsFalse(_entityManager.GetComponentData<PreparingStationDemolition>(source).Started);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).IsEmpty);
        _entityManager.AddBuffer<DroneChargingPreparationElement>(relay);
        VerifyArrivalThenDemolition(source, destination, 2);
    }

    [Test]
    public void ExistingDockWithoutCharger_ReleasesInvalidClaimThenDepartsWithRealCharge()
    {
        Entity source = Station(int2.zero, 2);
        Entity destination = Station(new int2(10, 0), 2);
        AddStationDrone(source);
        Entity task = Demolish(source);
        for (int tick = 0; tick < 40 && _entityManager.GetBuffer<DockedDroneElement>(destination).IsEmpty; tick++) Tick(0.5f);
        Entity drone = RelocatingDrone(task);
        Assert.AreEqual(destination, _entityManager.GetComponentData<DroneDocked>(drone).Station);
        float charge = _entityManager.GetComponentData<DroneBatteryState>(drone).CurrentCharge;
        Assert.Less(charge, 100f);
        _entityManager.RemoveComponent<DroneChargingPreparationElement>(destination);
        for (int tick = 0; tick < 5; tick++) Tick();
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).IsEmpty);
        Assert.AreEqual(Entity.Null, Member(task).Destination);
        Assert.AreEqual(1, TotalDroneUnits());
        Entity backup = Station(new int2(24, 0), 2);
        for (int tick = 0; tick < 8 && _entityManager.HasComponent<DroneDocked>(drone); tick++) Tick();
        Assert.IsFalse(_entityManager.HasComponent<DroneDocked>(drone));
        Assert.AreEqual(backup, Member(task).Destination);
        Assert.AreEqual(charge, _entityManager.GetComponentData<DroneBatteryState>(drone).CurrentCharge);
        VerifyArrivalThenDemolition(source, backup, 1);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, destination, ItemIndex.Drone));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(backup).IsEmpty);
        Assert.AreEqual(1, TotalDroneUnits());
    }

    [Test]
    public void NonChargingSource_LosingItsOnlyRelayAfterReservationDoesNotLaunchTheWorker()
    {
        Entity source = Station(int2.zero, 1);
        _entityManager.RemoveComponent<DroneChargingPreparationElement>(source);
        SetDroneMaximumStack(1);
        Entity relay = Station(new int2(10, 0), 1);
        AddStationDrone(relay);
        Entity target = Station(new int2(30, 0), 1);
        Entity worker = Worker(new float3(.5f, .5f, 0), 15f);
        _entityManager.AddComponentData(worker, new DroneDocked { Station = source, SlotIndex = -1 });
        _entityManager.GetBuffer<DockedDroneElement>(source).Add(new DockedDroneElement { Drone = worker, SlotIndex = -1 });
        Entity task = Demolish(source);
        Tick();
        Assert.AreEqual(target, Member(task).Destination);
        Assert.AreEqual(DroneStationRelocationStageEnum.WaitingForActivation, Member(task).Stage);
        _entityManager.AddComponent<Disabled>(relay);
        for (int tick = 0; tick < 4; tick++) Tick(1f);
        Assert.IsTrue(_entityManager.HasComponent<DroneDocked>(worker));
        Assert.AreEqual(15f, _entityManager.GetComponentData<DroneBatteryState>(worker).CurrentCharge);
        _entityManager.RemoveComponent<Disabled>(relay);
        VerifyArrivalThenDemolition(source, target, 2);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PreparingOnlyRelayBeforeLaunch_HoldsStockAndDockedWorkerUntilCancelled(bool sourceCharges)
    {
        SetDroneMaximumStack(1);
        Entity source = Station(int2.zero, 1);
        if (!sourceCharges) _entityManager.RemoveComponent<DroneChargingPreparationElement>(source);
        AddStationDrone(source);
        Entity relay = Station(new int2(10, 0), 1);
        AddStationDrone(relay);
        Entity target = Station(new int2(105, 0), 2, 2);
        float charge = sourceCharges ? 100f : 15f;
        Entity worker = Worker(new float3(.5f, .5f, 0), charge);
        _entityManager.AddComponentData(worker, new DroneDocked { Station = source, SlotIndex = -1 });
        _entityManager.GetBuffer<DockedDroneElement>(source).Add(new DockedDroneElement { Drone = worker, SlotIndex = -1 });

        Entity task = Demolish(source);
        Tick();
        Assert.AreEqual(2, _entityManager.GetBuffer<DroneStationReservedSlotElement>(target).Length);
        Assert.AreEqual(target, Member(task).Destination);
        Assert.AreEqual(target, Member(task, 1).Destination);
        Demolish(relay);
        Assert.IsTrue(_entityManager.HasComponent<PreparingStationDemolition>(relay));
        for (int tick = 0; tick < 4; tick++)
        {
            Assert.AreEqual(Entity.Null, Member(task).Request);
            Assert.AreEqual(Entity.Null, Member(task, 1).Request);
            Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Drone));
            Assert.AreEqual(source, _entityManager.GetComponentData<DroneDocked>(worker).Station);
            Assert.AreEqual(charge, _entityManager.GetComponentData<DroneBatteryState>(worker).CurrentCharge);
            Tick(1f);
        }

        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(
            _entityManager, cancel, out var result));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(target).IsEmpty);
        Assert.IsFalse(_entityManager.HasComponent<DroneStationRelocation>(worker));
        Assert.AreEqual(source, _entityManager.GetComponentData<DroneDocked>(worker).Station);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Drone));
        Assert.AreEqual(3, TotalDroneUnits());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PendingDepartures_WaitForGroupRecheckOrCancellation(bool cancel)
    {
        SetDroneMaximumStack(1);
        Entity source = Station(int2.zero, 1);
        Entity target = Station(new int2(10, 0), 2, 2);
        AddStationDrone(source);
        Entity worker = Worker(new float3(.5f, .5f, 0), 100f);
        _entityManager.AddComponentData(worker, new DroneDocked { Station = source, SlotIndex = -1 });
        _entityManager.GetBuffer<DockedDroneElement>(source).Add(new DockedDroneElement { Drone = worker, SlotIndex = -1 });
        Entity task = Demolish(source);
        Tick();
        Assert.AreEqual(2, _entityManager.GetBuffer<DroneStationReservedSlotElement>(target).Length);

        // 저장에서 돌아온 미처리 요청처럼 두 요청 모두 Decision 시작 전부터 명부가 소유한다.
        var tickets = new Entity[2];
        for (int i = 0; i < tickets.Length; i++)
        {
            var member = Member(task, i);
            Assert.AreEqual(Entity.Null, member.Request);
            var operation = member.Drone == Entity.Null ? DroneStationOperation.ActivateStored : DroneStationOperation.Activate;
            tickets[i] = DroneStationRequestUtility.Submit(_entityManager, member.Drone, source, operation,
                member.SourceSlotIndex, task, i);
            _entityManager.AddComponent<DroneStationRelocationRequest>(tickets[i]);
            member.Request = tickets[i];
            var roster = _entityManager.GetBuffer<DroneStationRelocationMemberElement>(task);
            roster[i] = member;
        }
        Entity cancellation = cancel ? DroneTaskRequestUtility.SubmitCancel(_entityManager, task) : Entity.Null;
        Tick();
        foreach (var ticket in tickets)
            Assert.AreEqual(DroneStationRequestStatus.Busy, _entityManager.GetComponentData<DroneStationResult>(ticket).Status);
        Assert.AreEqual(source, _entityManager.GetComponentData<DroneDocked>(worker).Station);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Drone));
        if (cancel)
        {
            Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(
                _entityManager, cancellation, out var result));
            Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
        }

        Tick();
        foreach (var ticket in tickets) Assert.IsFalse(_entityManager.Exists(ticket));
        Assert.AreEqual(cancel ? 0 : 2, _entityManager.GetBuffer<DroneStationReservedSlotElement>(target).Length);
        Assert.AreEqual(source, _entityManager.GetComponentData<DroneDocked>(worker).Station);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Drone));
        Tick();
        Assert.IsFalse(_entityManager.HasComponent<DroneDocked>(worker));
        Assert.AreEqual(!cancel, _entityManager.HasComponent<DroneStationRelocation>(worker));
        if (cancel)
        {
            // 이관이 종료된 다음 틱에는 만석인 원본에서 일반 귀환을 위해 정박을 해제할 수 있다.
            using var automatic = _entityManager.CreateEntityQuery(typeof(DroneAutomaticStationRequest), typeof(DroneStationResult));
            var departure = automatic.GetSingleton<DroneStationResult>();
            Assert.AreEqual(worker, departure.Drone);
            Assert.AreEqual(source, departure.Station);
            Assert.AreEqual(DroneStationOperation.Activate, departure.Operation);
            Assert.AreEqual(DroneStationRequestStatus.Applied, departure.Status);
        }
        Assert.AreEqual(cancel ? 1 : 0, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Drone));
        Assert.AreEqual(2, TotalDroneUnits());
    }

    [Test]
    public void RelayLossBlocksOnlyDockedMember_SwapsClaimsBeforeLaunchingEitherMember()
    {
        SetDroneMaximumStack(1);
        Entity source = Station(int2.zero, 1);
        _entityManager.RemoveComponent<DroneChargingPreparationElement>(source);
        AddStationDrone(source);
        Entity relay = Station(new int2(-10, 0), 1);
        AddStationDrone(relay);
        Entity near = Station(new int2(10, 0), 1);
        Entity far = Station(new int2(-95, 0), 1);
        Entity worker = Worker(new float3(.5f, .5f, 0), 15f);
        _entityManager.AddComponentData(worker, new DroneDocked { Station = source, SlotIndex = -1 });
        _entityManager.GetBuffer<DockedDroneElement>(source).Add(new DockedDroneElement { Drone = worker, SlotIndex = -1 });
        Entity task = Demolish(source);
        Tick();
        Assert.AreEqual(near, Member(task).Destination);
        Assert.AreEqual(far, Member(task, 1).Destination);

        // 경유지가 사라지면 정박 기체는 가까운 슬롯만 쓸 수 있고 완충 재고는 양쪽 모두 가능하다.
        _entityManager.AddComponent<Disabled>(relay);
        Tick(1f);
        Assert.AreEqual(far, Member(task).Destination);
        Assert.AreEqual(near, Member(task, 1).Destination);
        Assert.AreEqual(0, _entityManager.GetBuffer<DroneStationReservedSlotElement>(far)[0].MemberIndex);
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneStationReservedSlotElement>(near)[0].MemberIndex);
        Assert.AreEqual(Entity.Null, Member(task).Request);
        Assert.AreEqual(Entity.Null, Member(task, 1).Request);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Drone));
        Assert.AreEqual(source, _entityManager.GetComponentData<DroneDocked>(worker).Station);

        Tick(1f);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Drone));
        Assert.IsFalse(_entityManager.HasComponent<DroneDocked>(worker));
        Assert.AreEqual(15f, _entityManager.GetComponentData<DroneBatteryState>(worker).CurrentCharge);
        for (int tick = 0; tick < 80 && InventoryTestUtility.Count(_entityManager, far, ItemIndex.Drone) == 0; tick++)
            Tick(1f);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, far, ItemIndex.Drone));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, near, ItemIndex.Drone));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(near).IsEmpty);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(far).IsEmpty);
    }

    [Test]
    public void CancelAtActivationReceipt_KeepsDepartedStockClaimUntilRelayRecovers()
    {
        SetDroneMaximumStack(1);
        Entity source = Station(int2.zero, 1);
        _entityManager.RemoveComponent<DroneChargingPreparationElement>(source);
        AddStationDrone(source);
        Entity relay = Station(new int2(10, 0), 1);
        AddStationDrone(relay);
        Entity target = Station(new int2(105, 0), 1);
        Entity task = Demolish(source);
        Tick();
        Tick();
        var member = Member(task);
        Assert.AreEqual(Entity.Null, member.Drone);
        var receipt = _entityManager.GetComponentData<DroneStationResult>(member.Request);
        Assert.AreEqual(DroneStationOperation.ActivateStored, receipt.Operation);
        Assert.AreEqual(DroneStationRequestStatus.Applied, receipt.Status);
        Assert.AreEqual(0, InventoryTestUtility.Count(_entityManager, source, ItemIndex.Drone));

        _entityManager.AddComponent<Disabled>(relay);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(
            _entityManager, cancel, out var result));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
        for (int tick = 0; tick < 4; tick++) Tick(1f);
        Assert.IsFalse(_entityManager.HasComponent<PreparingStationDemolition>(source));
        Assert.AreEqual(receipt.Drone, Member(task).Drone);
        Assert.IsTrue(Member(task).DepartureCommitted);
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneStationReservedSlotElement>(target).Length);
        Assert.AreEqual(task, _entityManager.GetBuffer<DroneStationReservedSlotElement>(target)[0].Task);
        Assert.AreEqual(100f, _entityManager.GetComponentData<DroneBatteryState>(receipt.Drone).CurrentCharge);

        _entityManager.RemoveComponent<Disabled>(relay);
        for (int tick = 0; tick < 80 && _entityManager.Exists(receipt.Drone); tick++) Tick(1f);
        Assert.IsFalse(_entityManager.Exists(receipt.Drone));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(target).IsEmpty);
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, target, ItemIndex.Drone));
        Assert.AreEqual(2, TotalDroneUnits());
    }

    [Test]
    public void PendingRelayDeparture_WaitsForChargeThenUsesTheSameWorker()
    {
        Entity source = Station(new int2(-180, 0), 1);
        Entity task = Demolish(source);
        Entity stop = Station(int2.zero, 1);
        Entity target = Station(new int2(30, 0), 1);
        Entity drone = Worker(new float3(.5f, .5f, 0), 5f);
        StartDepartedRelocation(task, source, target, drone, 0);
        _entityManager.SetComponentData(stop, new PowerSupplyResult());
        _entityManager.AddComponentData(drone, new DroneDocked { Station = stop, SlotIndex = -1 });
        _entityManager.GetBuffer<DockedDroneElement>(stop).Add(new DockedDroneElement { Drone = drone, SlotIndex = -1 });
        var member = Member(task);
        member.Stage = DroneStationRelocationStageEnum.Charging;
        member.Request = DroneStationRequestUtility.Submit(_entityManager, drone, stop, DroneStationOperation.Activate, -1, task, 0);
        _entityManager.AddComponent<DroneStationRelocationRequest>(member.Request);
        var roster = _entityManager.GetBuffer<DroneStationRelocationMemberElement>(task);
        roster[0] = member;

        Tick(1f);
        Assert.AreEqual(DroneStationRequestStatus.Busy, _entityManager.GetComponentData<DroneStationResult>(member.Request).Status);
        for (int i = 0; i < 4; ++i) Tick(1f);
        Assert.IsFalse(_entityManager.Exists(member.Request));
        Assert.AreEqual(stop, _entityManager.GetComponentData<DroneDocked>(drone).Station);
        Assert.AreEqual(5f, _entityManager.GetComponentData<DroneBatteryState>(drone).CurrentCharge);
        _entityManager.SetComponentData(stop, new PowerSupplyResult { SupplyRatio = 1, AllocatedEnergy = 1000f });
        for (int i = 0; i < 120 && _entityManager.HasComponent<DroneDocked>(drone); ++i) Tick(1f);
        Assert.IsFalse(_entityManager.HasComponent<DroneDocked>(drone));
        Assert.AreEqual(100f, _entityManager.GetComponentData<DroneBatteryState>(drone).CurrentCharge);
        Assert.AreEqual(drone, Member(task).Drone);
        Assert.AreEqual(1, _entityManager.GetBuffer<DroneStationReservedSlotElement>(target).Length);
    }

    [TestCase(0f, false)]
    [TestCase(100f, false)]
    [TestCase(5f, true)]
    public void DockWithoutCharger_HoldsUntilTheReservedRouteIsFlyable(float charge, bool intermediateStop)
    {
        Entity source = Station(new int2(-180, 0), 1);
        Entity task = Demolish(source);
        Entity stop = Station(int2.zero, 1);
        Entity target = intermediateStop ? Station(new int2(30, 0), 1) : stop;
        Entity drone = Worker(new float3(.5f, .5f, 0), charge);
        StartDepartedRelocation(task, source, target, drone, 0);
        _entityManager.AddComponentData(drone, new DroneDocked { Station = stop, SlotIndex = -1 });
        _entityManager.GetBuffer<DockedDroneElement>(stop).Add(new DockedDroneElement { Drone = drone, SlotIndex = -1 });
        var roster = _entityManager.GetBuffer<DroneStationRelocationMemberElement>(task);
        var member = roster[0];
        member.Stage = DroneStationRelocationStageEnum.Charging;
        roster[0] = member;
        _entityManager.RemoveComponent<DroneChargingPreparationElement>(stop);

        for (int tick = 0; tick < 5; tick++) Tick(0.5f);
        Assert.IsTrue(_entityManager.HasComponent<DroneDocked>(drone));
        Assert.AreEqual(stop, _entityManager.GetComponentData<DroneDocked>(drone).Station);
        Assert.AreEqual(charge, _entityManager.GetComponentData<DroneBatteryState>(drone).CurrentCharge);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(stop).IsEmpty);
        Assert.AreEqual(intermediateStop ? target : Entity.Null, Member(task).Destination);

        _entityManager.AddBuffer<DroneChargingPreparationElement>(stop);
        for (int tick = 0; tick < 60 && _entityManager.Exists(drone); tick++) Tick(0.5f);
        Assert.IsFalse(_entityManager.Exists(drone));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, target, ItemIndex.Drone));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(target).IsEmpty);
    }

    [Test]
    public void ReservedDestinationLosesItsOnlyChargingRelay_ReplansToReachableBackup()
    {
        Entity source = Station(new int2(-200, 0), 1);
        Entity task = Demolish(source);
        Entity relay = Station(new int2(90, 0), 1);
        Entity destination = Station(new int2(180, 0), 1);
        Entity backup = Station(new int2(-8, 0), 1);
        Entity drone = Worker(new float3(.5f, .5f, 0), 100f);
        StartDepartedRelocation(task, source, destination, drone, 0);

        Tick();
        Assert.AreEqual(destination, Member(task).Destination);
        _entityManager.DestroyEntity(relay);
        Tick();

        Assert.AreEqual(backup, Member(task).Destination);
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).IsEmpty);
        Assert.AreEqual(task, _entityManager.GetBuffer<DroneStationReservedSlotElement>(backup)[0].Task);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ReplanMayMoveOneExistingReservation_OnlyWhenAllUnfinishedDronesFit(bool hasBackup)
    {
        SetDroneMaximumStack(1);
        Entity source = Station(new int2(-200, 0), 1);
        Entity task = Demolish(source);
        Entity near = Station(new int2(-90, 0), 1);
        Entity flexible = Worker(new float3(.9f, .5f, 0), 100f);
        Entity limited = Worker(new float3(0f, .5f, 0), 100f);
        StartDepartedRelocation(task, source, near, flexible, 0);
        StartDepartedRelocation(task, source, Entity.Null, limited, 1);
        Entity far = hasBackup ? Station(new int2(100, 0), 1) : Entity.Null;
        var before = _entityManager.GetComponentData<LocalTransform>(flexible).Position;
        Tick(.1f);

        var nearClaim = _entityManager.GetBuffer<DroneStationReservedSlotElement>(near);
        Assert.AreEqual(1, nearClaim.Length);
        Assert.AreEqual(task, nearClaim[0].Task);
        if (!hasBackup)
        {
            Assert.AreEqual(near, Member(task, 0).Destination);
            Assert.AreEqual(Entity.Null, Member(task, 1).Destination);
            Assert.AreEqual(0, nearClaim[0].MemberIndex);
            Assert.Less(_entityManager.GetComponentData<LocalTransform>(flexible).Position.x, before.x);
            return;
        }

        Assert.AreEqual(far, Member(task, 0).Destination);
        Assert.AreEqual(near, Member(task, 1).Destination);
        Assert.AreEqual(1, nearClaim[0].MemberIndex);
        var farClaim = _entityManager.GetBuffer<DroneStationReservedSlotElement>(far);
        Assert.AreEqual(1, farClaim.Length);
        Assert.AreEqual(0, farClaim[0].MemberIndex);
        Assert.AreEqual(before, _entityManager.GetComponentData<LocalTransform>(flexible).Position);
        Tick(.1f);
        Assert.Greater(_entityManager.GetComponentData<LocalTransform>(flexible).Position.x, before.x);
    }

    private void StartDepartedRelocation(Entity task, Entity source, Entity destination, Entity drone, int memberIndex)
    {
        var preparation = _entityManager.GetComponentData<PreparingStationDemolition>(source);
        preparation.Started = true;
        preparation.TotalCount = memberIndex + 1;
        _entityManager.SetComponentData(source, preparation);
        RegisterDeparted(task, source, destination, drone);
        if (destination != Entity.Null)
        {
            _entityManager.GetBuffer<DroneStationReservedSlotElement>(destination).Add(new DroneStationReservedSlotElement
            {
                Task = task, MemberIndex = memberIndex, SlotIndex = 0
            });
        }
    }
}

public sealed class DroneStationWorldTests
{
    internal static Entity StartRelocation(World world, int2 cell, bool stocked)
    {
        var manager = world.EntityManager;
        SpawnBuilding(manager, TestBuildingIds.DroneStation, cell, DirectionEnum.Up);
        Tick(world);
        var station = At<DroneStation>(manager, cell);
        int first = manager.GetComponentData<Storage>(station).SlotCount -
            manager.GetComponentData<DroneStationStorage>(station).DedicatedSlotCount;
        if (stocked) InventoryTestUtility.Add(manager, station, ItemIndex.Iron);
        InventoryTestUtility.Add(manager, station, ItemIndex.Drone, first);
        InventoryTestUtility.Add(manager, station, ItemIndex.Drone, first + 1);
        var request = DroneTaskRequestUtility.SubmitCreate(manager, DroneLogisticsTaskKindEnum.BuildingDemolition, station, ItemIndex.None);
        Tick(world);
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(manager, request, out var result));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Created, result.Status);
        return result.Task;
    }

    [UnityTest]
    public IEnumerator RelocationReceiptsCannotBeSharedOrReplacedByATask()
    {
        using var world = CreateWorld("Station receipts");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var cell = manager.GetComponentData<GridPosition>(main).Value + new int2(12, 0);
        Entity task = StartRelocation(world, cell, false);
        TickUntil(world, () =>
        {
            var members = manager.GetBuffer<DroneStationRelocationMemberElement>(task, true);
            return members.Length == 2 && manager.HasComponent<DroneStationResult>(members[0].Request) &&
                manager.HasComponent<DroneStationResult>(members[1].Request);
        });
        foreach (string invalidLink in new[] { "shared", "task", "swapped", "missing" })
        {
            var snapshot = GameWorldCapture.Capture(manager);
            var row = snapshot.DroneLogistics.Entities.Single(entry => entry.Has<List<DroneStationRelocationMemberElement>>());
            Assert.IsTrue(row.TryGet(out List<DroneStationRelocationMemberElement> roster));
            var second = roster[1];
            Assert.AreNotEqual(roster[0].Request, second.Request);
            var original = roster[0];
            if (invalidLink == "swapped")
            {
                var firstMember = original;
                firstMember.Request = second.Request;
                roster[0] = firstMember;
            }
            second.Request = invalidLink switch
            {
                "task" => second.Task,
                "missing" => Entity.Null,
                _ => original.Request
            };
            roster[1] = second;
            using var candidate = CreateWorld("Invalid station receipt");
            yield return WaitForPrefabs(candidate);
            candidate.GetExistingSystemManaged<WorldInvariantValidationSystem>().Enabled = false;
            var error = Assert.Throws<InvalidDataException>(() => GameWorldRestore.Apply(candidate, snapshot));
            StringAssert.Contains("이관 요청", error.Message);
        }
        var live = manager.GetBuffer<DroneStationRelocationMemberElement>(task);
        var originalMember = live[1];
        var invalid = originalMember;
        invalid.Request = task;
        live[1] = invalid;
        Assert.Throws<InvalidDataException>(() => GameWorldCapture.Capture(manager));

        // 기체와 결과의 연결을 보존해 소유자 검사를 통과한 뒤 요청 표식 누락만 검증한다.
        live = manager.GetBuffer<DroneStationRelocationMemberElement>(task);
        live[1] = originalMember;
        manager.RemoveComponent<DroneStationRelocationRequest>(originalMember.Request);
        var captureError = Assert.Throws<InvalidDataException>(() => GameWorldCapture.Capture(manager));
        StringAssert.Contains("이관 요청 표식이 없습니다", captureError.Message);
        StringAssert.Contains("멤버 1", captureError.Message);

        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var previous = World.DefaultGameObjectInjectionWorld;
        var owner = new UnityEngine.GameObject("Rejected capture");
        owner.SetActive(false);
        try
        {
            World.DefaultGameObjectInjectionWorld = world;
            var view = owner.AddComponent<GameSessionStartView>();
            var type = typeof(GameSessionStartView);
            type.GetField("_world", hidden).SetValue(view, world);
            LogAssert.Expect(UnityEngine.LogType.Exception, new System.Text.RegularExpressions.Regex("InvalidDataException: .*이관 요청 표식이 없습니다"));
            type.GetMethod("CaptureAndWrite", hidden).Invoke(view, new object[] { manager });
            StringAssert.Contains("게임 상태 검사", (string)type.GetField("_lastSaveResult", hidden).GetValue(view));
            Assert.IsNull(type.GetField("_writeTask", hidden).GetValue(view));
        }
        finally
        {
            World.DefaultGameObjectInjectionWorld = previous;
            UnityEngine.Object.DestroyImmediate(owner);
        }
    }

    [UnityTest]
    public IEnumerator SuccessfulDockCannotMasqueradeAsFinalStorage()
    {
        using var world = CreateWorld("Station dock result");
        yield return WaitForPrefabs(world);
        StartSimulation(world);
        var manager = world.EntityManager;
        var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
        var task = StartRelocation(world, manager.GetComponentData<GridPosition>(main).Value + new int2(12, 0), false);
        Entity receipt = Entity.Null;
        TickUntil(world, () =>
        {
            var members = manager.GetBuffer<DroneStationRelocationMemberElement>(task, true);
            if (members.IsEmpty) return false;
            receipt = members[0].Request;
            return manager.HasComponent<DroneStationResult>(receipt) &&
                manager.GetComponentData<DroneStationResult>(receipt).Operation == DroneStationOperation.Dock;
        });
        var result = manager.GetComponentData<DroneStationResult>(receipt);
        Assert.AreEqual(DroneStationRequestStatus.Applied, result.Status);
        Assert.IsNotNull(GameWorldCapture.Capture(manager));
        result.Operation = DroneStationOperation.Store;
        manager.SetComponentData(receipt, result);
        var error = Assert.Throws<InvalidDataException>(() => GameWorldCapture.Capture(manager));
        StringAssert.Contains("충전 단계가 아닌 멤버", error.Message);
    }

    [UnityTest]
    public IEnumerator OverlappingRanges_DrainAndRefundOnce() => CheckEvacuation(34, false);

    [UnityTest]
    public IEnumerator SeparatedRanges_RestoreReservationsAndStoreReceiptBeforeRecovery() => CheckEvacuation(35, true);

    [UnityTest]
    public IEnumerator SeparatedRanges_RetargetCargoAfterWarehouseFilterChangeAndRestore() =>
        CheckEvacuation(35, true, ReceiverChange.Filter);

    [UnityTest]
    public IEnumerator SeparatedRanges_RetargetCargoAfterReceiverLossAtPickupAndRestore() =>
        CheckEvacuation(35, true, ReceiverChange.Disable);

    [UnityTest]
    public IEnumerator SeparatedRanges_UpgradeOldExportWhileStationIsStillPresent() =>
        CheckEvacuation(35, true, ReceiverChange.LegacyFilter);

    [UnityTest]
    public IEnumerator SeparatedRanges_RestoreInFlightExportAfterTheStationWasDeleted() =>
        CheckEvacuation(35, true, ReceiverChange.AfterDemolition);

    [UnityTest]
    public IEnumerator SeparatedRanges_RecoverOldExportFromMatchingRelocationRoster() =>
        CheckEvacuation(35, true, ReceiverChange.LegacyAfterDemolition);

    [UnityTest]
    public IEnumerator SeparatedRanges_RestoreExportAfterTheDemolitionTaskWasRetired() =>
        CheckEvacuation(35, true, ReceiverChange.AfterRefund);

    private enum ReceiverChange { None, Filter, Disable, LegacyFilter, AfterDemolition, LegacyAfterDemolition, AfterRefund }

    private static void RejectPickedUpIron(World world, int2 warehouseCell, ReceiverChange change, Entity station)
    {
        var manager = world.EntityManager;
        var warehouse = At<EditableStorageFilter>(manager, warehouseCell);
        using var workers = manager.CreateEntityQuery(typeof(DroneWorkerAssignment), typeof(DroneCargoState));
        TickUntil(world, () =>
        {
            using var entities = workers.ToEntityArray(Unity.Collections.Allocator.Temp);
            foreach (var worker in entities)
            {
                var cargo = manager.GetComponentData<DroneCargoState>(worker);
                if (cargo.Origin != DroneCargoOriginEnum.DemolitionRecovery || cargo.Quantity == 0) continue;
                var link = manager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
                Assert.AreEqual(warehouse, manager.GetComponentData<DroneTaskAssignment>(link).Destination);
                Assert.AreEqual(ItemIndex.Iron, cargo.ItemType);
                Assert.AreEqual(1, cargo.Quantity);
                return true;
            }
            return false;
        });
        if (change is ReceiverChange.AfterDemolition or ReceiverChange.LegacyAfterDemolition or ReceiverChange.AfterRefund)
        {
            var location = manager.GetComponentData<GridPosition>(station).Value;
            var task = manager.GetComponentData<PreparingStationDemolition>(station).Task;
            // 철 5개를 각각 최대 3개씩 인계받는 두 기가 원본에서 먼저 철거를 완료한다.
            SpawnBuilding(manager, TestBuildingIds.Storage, location + new int2(6, 0), DirectionEnum.Up);
            CreateWorker(world, new float3(location + new float2(1f), 0));
            CreateWorker(world, new float3(location + new float2(1f), 0));
            for (int i = 0; i < 120 && manager.Exists(station); i++) Tick(world, .02f);
            Assert.IsFalse(manager.Exists(station));
            if (change == ReceiverChange.AfterRefund)
            {
                TickUntil(world, () => !manager.Exists(task));
            }
            Assert.AreEqual(change != ReceiverChange.AfterRefund, manager.Exists(task));
            using var active = workers.ToEntityArray(Unity.Collections.Allocator.Temp);
            Assert.AreEqual(1, active.Count(drone =>
            {
                var carried = manager.GetComponentData<DroneCargoState>(drone);
                return carried.Origin == DroneCargoOriginEnum.DemolitionRecovery && carried.ItemType == ItemIndex.Iron &&
                    carried.Quantity == 1;
            }));
        }
        if (change is ReceiverChange.Disable or ReceiverChange.AfterDemolition or ReceiverChange.LegacyAfterDemolition or ReceiverChange.AfterRefund)
        {
            manager.AddComponent<Disabled>(warehouse);
            Tick(world);
            Assert.AreEqual(0, CountCargoTypeInStorage(manager, warehouse, ItemIndex.Iron));
            return;
        }
        var request = BuildingSettingsUtility.Submit(manager, warehouse, new PlannedBuildingSettings
        {
            HasStorageFilter = true, Filter = new StorageFilter(StorageFilterMode.Whitelist)
        });
        Assert.AreNotEqual(Entity.Null, request);
        Tick(world);
        Assert.IsFalse(manager.GetComponentData<StorageFilter>(warehouse).IsItemAllowed(ItemIndex.Iron));
    }

    private static IEnumerator CheckEvacuation(int distance, bool separated, ReceiverChange change = ReceiverChange.None)
    {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), System.Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            using var world = CreateWorld("Station evacuation");
            yield return WaitForPrefabs(world);
            StartSimulation(world);
            var manager = world.EntityManager;
            var main = ReadSingleton<GameBootstrapState>(manager).MainFacility;
            var cell = manager.GetComponentData<GridPosition>(main).Value + new int2(distance, 0);
            var warehouseCell = manager.GetComponentData<GridPosition>(main).Value + new int2(12, 0);
            if (change != ReceiverChange.None) SpawnBuilding(manager, TestBuildingIds.Storage, warehouseCell, DirectionEnum.Up);
            var task = StartRelocation(world, cell, true);
            var station = At<DroneStation>(manager, cell);
            Assert.AreEqual(separated, manager.GetComponentData<DroneStationNetwork>(main).RepresentativeStation !=
                manager.GetComponentData<DroneStationNetwork>(station).RepresentativeStation);
            int initial = CountCargoTypeInStorage(manager, main, ItemIndex.Iron);
            TickUntil(world, () => manager.GetBuffer<DroneStationReservedSlotElement>(main).Length == 2);
            bool afterDemolition = change is ReceiverChange.AfterDemolition or ReceiverChange.LegacyAfterDemolition or ReceiverChange.AfterRefund;
            bool legacy = change is ReceiverChange.LegacyFilter or ReceiverChange.LegacyAfterDemolition;

            void Finish(World running)
            {
                var em = running.EntityManager;
                var origin = afterDemolition ? Entity.Null : At<DroneStation>(em, cell);
                Entity receiver = ReadSingleton<GameBootstrapState>(em).MainFacility;
                int expected = initial + (afterDemolition ? 1 : 6);
                // 원본 재고 철 1개와 정거장 건설비 철 5개가 각각 한 번 돌아온다.
                for (int tick = 0; tick < 480 && (em.Exists(origin) ||
                    CountCargoTypeInStorage(em, receiver, ItemIndex.Iron) != expected); tick++)
                {
                    Tick(running, 0.5f);
                }
                Assert.IsFalse(em.Exists(origin));
                for (int tick = 0; tick < 40; tick++) Tick(running, 0.5f);
                Assert.AreEqual(expected, CountCargoTypeInStorage(em, receiver, ItemIndex.Iron));
                if (afterDemolition)
                {
                    var local = At<EditableStorageFilter>(em, cell + new int2(6, 0));
                    Assert.AreEqual(5, CountCargoTypeInStorage(em, local, ItemIndex.Iron));
                }
                using var workers = em.CreateEntityQuery(typeof(DroneWorker));
                Assert.AreEqual(afterDemolition ? 4 : 2,
                    CountCargoTypeInStorage(em, receiver, ItemIndex.Drone) + workers.CalculateEntityCount());
                Assert.IsTrue(em.GetBuffer<DroneStationReservedSlotElement>(receiver).IsEmpty);
                if (change is ReceiverChange.Filter or ReceiverChange.LegacyFilter)
                {
                    var rejected = At<EditableStorageFilter>(em, warehouseCell);
                    Assert.AreEqual(0, CountCargoTypeInStorage(em, rejected, ItemIndex.Iron));
                    Assert.IsTrue(em.GetBuffer<DroneStationReservedSlotElement>(rejected).IsEmpty);
                }
                AssertWorldIsValid(running);
            }
            if (separated)
            {
                var slot = new GameSaveSlot(root);
                IEnumerator VerifyCheckpoint()
                {
                    int claims = manager.GetBuffer<DroneStationReservedSlotElement>(main).Length;
                    var snapshot = GameWorldCapture.Capture(manager);
                    if (legacy)
                    {
                        foreach (var row in snapshot.DroneLogistics.Entities)
                        {
                            if (!row.TryGet<DroneLogisticsTask>(out var t) || t.RecoveryReason != DroneRecoveryReasonEnum.StationDemolition) continue;
                            t.RecoveryReason = DroneRecoveryReasonEnum.None;
                            row.Fields[typeof(DroneLogisticsTask)] = t;
                        }
                    }
                    Assert.AreEqual(GameSaveStatusEnum.Success, slot.WriteAsync(snapshot).GetAwaiter().GetResult());
                    var saved = slot.ReadWorldAsync().GetAwaiter().GetResult();
                    Assert.AreEqual(GameSaveStatusEnum.Success, saved.Status);
                    Assert.AreEqual(legacy ? 15 : 19, saved.SchemaVersion);
                    yield return VerifyRestoredWorld(world, saved.Snapshot, Path.Combine(root, "Mods"), restored =>
                    {
                        var em = restored.EntityManager;
                        var receiver = ReadSingleton<GameBootstrapState>(em).MainFacility;
                        Assert.AreEqual(claims, em.GetBuffer<DroneStationReservedSlotElement>(receiver).Length);
                        if (change != ReceiverChange.None)
                        {
                            using var tasks = em.CreateEntityQuery(typeof(DroneLogisticsTask));
                            using var exports = tasks.ToComponentDataArray<DroneLogisticsTask>(Unity.Collections.Allocator.Temp);
                            Assert.AreEqual(1, exports.Count(t => t.Kind == DroneLogisticsTaskKindEnum.StorageExport &&
                                t.RecoveryReason == DroneRecoveryReasonEnum.StationDemolition));
                            Assert.AreEqual(change == ReceiverChange.AfterRefund ? 0 : 1,
                                exports.Count(t => t.Kind == DroneLogisticsTaskKindEnum.BuildingDemolition &&
                                t.RecoveryReason == DroneRecoveryReasonEnum.StationDemolition));
                        }
                        Finish(restored);
                    });
                }
                if (change != ReceiverChange.None)
                {
                    RejectPickedUpIron(world, warehouseCell, change, station);
                }
                else
                {
                    yield return VerifyCheckpoint();
                    TickUntil(world, () => CountCargoTypeInStorage(manager, main, ItemIndex.Drone) > 0);
                    var members = manager.GetBuffer<DroneStationRelocationMemberElement>(task, true);
                    using var membersAtReceipt = members.ToNativeArray(Unity.Collections.Allocator.Temp);
                    Assert.IsTrue(membersAtReceipt.Any(member =>
                        !member.Finished && manager.HasComponent<DroneStationResult>(member.Request) &&
                        manager.GetComponentData<DroneStationResult>(member.Request).Operation == DroneStationOperation.Store));
                }
                yield return VerifyCheckpoint();
            }
            Finish(world);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
