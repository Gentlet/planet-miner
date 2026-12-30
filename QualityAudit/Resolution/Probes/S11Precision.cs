using System.IO;
using NUnit.Framework;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

public partial class DroneStationDemolitionTests
{
    [TestCase(10)]
    [TestCase(8388610)]
    public void S11Precision(int sourceX)
    {
        Entity source = Station(new int2(sourceX, 0), 1);
        Entity receiver = Station(new int2(sourceX - 1, 0), 1);
        Entity drone = Worker(new float3(sourceX + .5f, .5f, 0f), 100f);
        _entityManager.AddComponentData(drone, new DroneDocked { Station = source, SlotIndex = -1 });
        _entityManager.GetBuffer<DockedDroneElement>(source).Add(new DockedDroneElement { Drone = drone, SlotIndex = -1 });
        Assert.IsTrue(DroneTargetPointUtility.TryGetTargetPoint(_entityManager, source, out var from));
        Assert.IsTrue(DroneTargetPointUtility.TryGetTargetPoint(_entityManager, receiver, out var target));
        TestContext.WriteLine($"sourceX={sourceX} / centers {from.x:R} and {target.x:R} / equal={math.all(from == target)}");
        Assert.AreEqual(sourceX > 100, math.all(from == target));
        Entity task = Demolish(source);
        int invalid = 0;
        for (int tick = 1; tick <= 14 && _entityManager.Exists(source); ++tick)
        {
            Tick(.5f);
            var member = Member(task);
            bool hasReceipt = _entityManager.HasComponent<DroneStationResult>(member.Request);
            var result = hasReceipt ? _entityManager.GetComponentData<DroneStationResult>(member.Request) : default;
            bool docked = _entityManager.HasComponent<DroneDocked>(drone);
            string kind = hasReceipt ? $"{result.Operation}/{result.Status}" : "-";
            TestContext.WriteLine($"tick={tick}, destination={member.Destination == receiver}, stage={member.Stage}, committed={member.DepartureCommitted}, docked={docked}, result={kind}");
            if (member.Finished) break;
            try { GameDroneSaveValidation.Validate(_entityManager); }
            catch (InvalidDataException error)
            {
                TestContext.WriteLine("Invalid after tick " + tick + ": " + error.Message);
                invalid++;
            }
            Assert.AreEqual(1, TotalDroneUnits());
        }
        Assert.AreEqual(0, invalid, "Live post-tick state must pass drone validation");
    }
}
