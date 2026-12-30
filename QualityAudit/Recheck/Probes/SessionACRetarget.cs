using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

public partial class DroneStationDemolitionTests
{
    [TestCase("none")]
    [TestCase("powered")]
    [TestCase("unpowered")]
    public void SessionACRetarget(string status)
    {
        Entity source = Station(int2.zero, 2);
        Entity remote = Station(new int2(6, 0), 1);
        foreach (var station in new[] { source, remote })
        {
            var network = _entityManager.GetComponentData<DroneStationNetworkDecision>(station);
            if (station == remote || status == "none")
            {
                _entityManager.RemoveComponent<DroneChargingPreparationElement>(station);
                network.ChargingUnavailable = true;
            }
            if (station == source) network.ActivityBounds.MinX = -20;
            _entityManager.SetComponentData(station, network);
        }
        if (status == "unpowered") _entityManager.SetComponentData(source, new PowerSupplyResult());
        Entity Store(int x) => Entities.CreateStorage(new int2(x, 0), new int2(1), slotCount: 2,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        Entity first = Store(7);
        Entities.CreateStoredItem(source, ItemIndex.Iron, 0);
        _entityManager.SetComponentData(source, new StorageFilter(StorageFilterMode.Whitelist));
        var worker = Worker(new float3(7.5f, .5f, 0), 15f);
        var task = Demolish(source);
        for (int i = 0; i < 120 && _entityManager.GetComponentData<DroneCargoState>(worker).Quantity == 0; ++i)
            Tick(.1f);
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        Assert.AreEqual(8f, _entityManager.GetComponentData<DroneBatteryState>(worker).CurrentCharge, .01f);
        Entity link = _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
        Assert.AreEqual(first, _entityManager.GetComponentData<DroneTaskAssignment>(link).Destination);
        Entity far = Store(-18);
        Entity near = Store(5);
        _entityManager.AddComponent<Disabled>(first);
        Entity cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, cancel, out var reply));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, reply.Status);
        int dockChanges = 0;
        bool docked = false;
        for (int i = 0; i < 480 && _entityManager.Exists(link); i++)
        {
            Tick(.2f);
            bool now = _entityManager.HasComponent<DroneDocked>(worker);
            if (now != docked) dockChanges++;
            docked = now;
            if ((i == 12 || i == 479) && _entityManager.Exists(link))
            {
                var assignment = _entityManager.GetComponentData<DroneTaskAssignment>(link);
                TestContext.WriteLine($"Tick {i + 1}: changes={dockChanges}, docked={docked}, assignment={assignment.State}, target={assignment.Destination}, charge={_entityManager.GetComponentData<DroneBatteryState>(worker).CurrentCharge}, position={_entityManager.GetComponentData<LocalTransform>(worker).Position}");
            }
        }
        int Iron(Entity storage) => InventoryTestUtility.Count(_entityManager, storage, ItemIndex.Iron);
        int cargo = _entityManager.Exists(worker) ? _entityManager.GetComponentData<DroneCargoState>(worker).Quantity : 0;
        int stores = Iron(near) + Iron(far);
        var summary = $"After cancellation: near={Iron(near)}, far={Iron(far)}, cargo={cargo}, dock changes={dockChanges}";
        TestContext.WriteLine(summary);
        Assert.AreEqual(1, stores + cargo + Iron(source) + Iron(first));
        if (status == "unpowered" && cargo > 0)
        {
            _entityManager.SetComponentData(source, new PowerSupplyResult { SupplyRatio = 1f, AllocatedEnergy = 1000f });
            for (int i = 0; i < 180 && _entityManager.Exists(link); i++) Tick(.2f);
            TestContext.WriteLine($"After power: near={Iron(near)}, far={Iron(far)}, link exists={_entityManager.Exists(link)}");
        }
        Assert.AreEqual(1, stores, summary);
    }
}
