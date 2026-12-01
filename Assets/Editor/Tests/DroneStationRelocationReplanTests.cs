using NUnit.Framework;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

public partial class DroneStationDemolitionTests
{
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
