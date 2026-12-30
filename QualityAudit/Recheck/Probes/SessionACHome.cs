using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

public partial class DroneStationDemolitionTests
{
    [TestCase(false, true, false)]
    [TestCase(false, true, true)]
    [TestCase(false, false, false)]
    [TestCase(false, false, true)]
    [TestCase(true, true, false)]
    [TestCase(true, true, true)]
    public void SessionACHome(bool charging, bool alternative, bool atCenter)
    {
        Entity source = Station(int2.zero, 1);
        Entity destination = alternative ? Station(new int2(10, 0), 1) : Entity.Null;
        if (!charging)
        {
            _entityManager.RemoveComponent<DroneChargingPreparationElement>(source);
            var network = _entityManager.GetComponentData<DroneStationNetworkDecision>(source);
            // 이 부분 그룹 fixture는 망 Decision을 실행하지 않으므로 그 시스템이 공개할 판정을 직접 제공한다.
            network.ChargingUnavailable = true;
            _entityManager.SetComponentData(source, network);
        }
        var origin = atCenter ? new float3(.5f, .5f, 0) : float3.zero;
        var worker = Worker(origin, 100f);
        Tick(.5f);
        string first = !_entityManager.Exists(worker) ? "stored" :
            $"pos={_entityManager.GetComponentData<LocalTransform>(worker).Position}, charge={_entityManager.GetComponentData<DroneBatteryState>(worker).CurrentCharge}";
        for (int i = 0; i < 60; i++) Tick(.5f);
        int local = InventoryTestUtility.Count(_entityManager, source, ItemIndex.Drone);
        int remote = alternative ? InventoryTestUtility.Count(_entityManager, destination, ItemIndex.Drone) : 0;
        string result = $"First tick: {first}, end: local={local}, remote={remote}, active={_entityManager.Exists(worker)}";
        TestContext.WriteLine(result);
        Assert.AreEqual(1, TotalDroneUnits());
        Assert.AreEqual(1, local, result);
    }
}
