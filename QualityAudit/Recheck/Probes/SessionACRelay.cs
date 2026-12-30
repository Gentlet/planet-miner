using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;

public partial class DroneStationDemolitionTests
{
    [TestCase(true, true, "none")]
    [TestCase(false, true, "none")]
    [TestCase(false, false, "disable")]
    [TestCase(true, false, "disable")]
    [TestCase(true, true, "disable")]
    [TestCase(false, true, "disable")]
    [TestCase(true, false, "demolish")]
    [TestCase(true, true, "demolish")]
    [TestCase(false, true, "demolish")]
    public void SessionACRelay(bool charging, bool includeDock, string cut)
    {
        SetDroneMaximumStack(1);
        Entity source = Station(int2.zero, 1);
        if (!charging) _entityManager.RemoveComponent<DroneChargingPreparationElement>(source);
        AddStationDrone(source);
        Entity relay = Station(new int2(10, 0), 1);
        AddStationDrone(relay);
        Entity target = Station(new int2(105, 0), 2, 2);
        int count = includeDock ? 2 : 1;
        Entity worker = Entity.Null;
        if (includeDock)
        {
            worker = Worker(new float3(.5f, .5f, 0), charging ? 100f : 15f);
            _entityManager.AddComponentData(worker, new DroneDocked { Station = source, SlotIndex = -1 });
            _entityManager.GetBuffer<DockedDroneElement>(source).Add(new DockedDroneElement { Drone = worker, SlotIndex = -1 });
        }

        Entity task = Demolish(source);
        Tick();
        int Claims() => _entityManager.GetBuffer<DroneStationReservedSlotElement>(target).Length;
        int Stock() => InventoryTestUtility.Count(_entityManager, source, ItemIndex.Drone);
        Assert.AreEqual(count, Claims(), "Initial reservations");
        Assert.AreEqual(1, Stock(), "No activation prior to the relay loss");
        Assert.AreEqual(target, Member(task).Destination);
        Assert.AreEqual(DroneStationRelocationStageEnum.WaitingForActivation, Member(task).Stage);
        Assert.AreEqual(count + 1, TotalDroneUnits());

        if (cut == "none")
        {
            for (int i = 0; i < 180 && _entityManager.Exists(source); i++) Tick(1f);
            Assert.IsFalse(_entityManager.Exists(source));
            Assert.AreEqual(0, Claims());
            Assert.AreEqual(count + 1, TotalDroneUnits());
            return;
        }

        if (cut == "demolish") Demolish(relay);
        else _entityManager.AddComponent<Disabled>(relay);
        for (int i = 0; i < 4; i++) Tick(1f);
        int dispatched = 1 - Stock();
        bool undocked = includeDock && !_entityManager.HasComponent<DroneDocked>(worker);
        int reserved = Claims();
        var request = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(
            _entityManager, request, out var result));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
        for (int i = 0; i < 180; i++) Tick(1f);
        int blocked = Claims();
        bool retained = _entityManager.HasBuffer<DroneStationRelocationMemberElement>(task);
        string state = $"After loss: dispatched={dispatched}, undocked={undocked}, reserved={reserved}. " +
            $"180s after cancel: stock={Stock()}, target claims={blocked}, task with roster={retained}.";
        TestContext.WriteLine(state);
        Assert.IsFalse(_entityManager.HasComponent<PreparingStationDemolition>(source));
        if (cut == "disable")
        {
            _entityManager.RemoveComponent<Disabled>(relay);
            for (int i = 0; i < 180; i++) Tick(1f);
            TestContext.WriteLine($"After recovery: target claims={Claims()}, all units={TotalDroneUnits()}");
            Assert.AreEqual(count + 1, TotalDroneUnits());
            Assert.AreEqual(0, Claims(), "Recovery after relay return");
        }
        Assert.AreEqual(0, dispatched, state);
        Assert.IsFalse(undocked, state);
        Assert.AreEqual(0, blocked, state);
    }
}
