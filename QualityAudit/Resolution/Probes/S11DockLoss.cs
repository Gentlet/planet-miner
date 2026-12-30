using System.Reflection;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;

public partial class DroneStationDemolitionTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void S11DockLoss(bool remove)
    {
        var source = Station(new int2(-180, 0), 1);
        var task = Demolish(source);
        var stop = Station(int2.zero, 1);
        var target = Station(new int2(30, 0), 1);
        var drone = Worker(new float3(.5f, .5f, 0), 100f);
        StartDepartedRelocation(task, source, target, drone, 0);
        _entityManager.AddComponentData(drone, new DroneDocked { Station = stop, SlotIndex = -1 });
        _entityManager.GetBuffer<DockedDroneElement>(stop).Add(new DockedDroneElement { Drone = drone, SlotIndex = -1 });
        var roster = _entityManager.GetBuffer<DroneStationRelocationMemberElement>(task);
        var member = roster[0];
        member.Stage = DroneStationRelocationStageEnum.Charging;
        roster[0] = member;
        if (remove) _entityManager.DestroyEntity(stop);
        else _entityManager.AddComponent<Disabled>(stop);
        Tick(.5f);
        var ticket = Member(task).Request;
        Assert.IsTrue(_entityManager.HasComponent<DroneStationResult>(ticket));
        var receipt = _entityManager.GetComponentData<DroneStationResult>(ticket);
        bool docked = _entityManager.HasComponent<DroneDocked>(drone);
        TestContext.WriteLine($"remove={remove}, {receipt.Operation}, {receipt.Status}, slot={receipt.SlotIndex}, docked={docked}");
        Assert.AreEqual(DroneStationOperation.Activate, receipt.Operation);
        Assert.AreNotEqual(DroneStationRequestStatus.Applied, receipt.Status);
        Assert.AreEqual(stop, receipt.Station);
        Assert.AreEqual(!remove, docked);
        var validate = typeof(GameDroneSaveValidation).GetMethod("ValidateRelocationRequests", BindingFlags.NonPublic | BindingFlags.Static);
        validate.Invoke(null, new object[] { _entityManager });
        if (!remove) _entityManager.RemoveComponent<Disabled>(stop);
        for (int i = 0; i < 90 && _entityManager.Exists(drone); ++i)
        {
            Tick(.5f);
            validate.Invoke(null, new object[] { _entityManager });
        }
        Assert.IsFalse(_entityManager.Exists(drone));
        Assert.AreEqual(1, InventoryTestUtility.Count(_entityManager, target, ItemIndex.Drone));
        Assert.IsTrue(_entityManager.GetBuffer<DroneStationReservedSlotElement>(target).IsEmpty);
    }
}
