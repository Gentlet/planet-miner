using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;

public partial class DroneStationDemolitionTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void S11Retarget(bool alternate) => ValidateStableStore(alternate, -1);

    [TestCase(false)]
    [TestCase(true)]
    public void S11RetargetAcrossNetworks(bool alternate) => ValidateStableStore(alternate, 5);

    private void ValidateStableStore(bool alternate, int x)
    {
        Entity source = Station(int2.zero, 2);
        Entity remote = Station(new int2(6, 0), 1);
        Entity Store(int x) => Entities.CreateStorage(new int2(x, 0), new int2(1), slotCount: 2,
            filter: new StorageFilter(StorageFilterMode.AllowAll));
        Entity first = Store(7);
        Entities.CreateStoredItem(source, ItemIndex.Iron, 0);
        _entityManager.SetComponentData(source, new StorageFilter(StorageFilterMode.Whitelist));
        var worker = Worker(new float3(7.5f, .5f, 0), 100f);
        var task = Demolish(source);
        for (int i = 0; i < 120 && _entityManager.GetComponentData<DroneCargoState>(worker).Quantity == 0; ++i)
            Tick(.1f);
        Assert.AreEqual(1, _entityManager.GetComponentData<DroneCargoState>(worker).Quantity);
        Entity link = _entityManager.GetComponentData<DroneWorkerAssignment>(worker).Assignment;
        Assert.AreEqual(first, _entityManager.GetComponentData<DroneTaskAssignment>(link).Destination);
        var stable = Store(x);
        var a = Store(2);
        var b = Store(-2);
        _entityManager.AddComponent<Disabled>(first);
        var cancel = DroneTaskRequestUtility.SubmitCancel(_entityManager, task);
        Tick();
        Assert.IsTrue(RequestResultUtility.TryConsumeResult<DroneTaskRequest, DroneTaskRequestResult>(_entityManager, cancel, out var result));
        Assert.AreEqual(DroneTaskRequestStatusEnum.Cancelled, result.Status);
        int Iron(Entity owner) => InventoryTestUtility.Count(_entityManager, owner, ItemIndex.Iron);
        int delivered = 0;
        for (int i = 0; i < 480; i++)
        {
            _entityManager.SetComponentData(a, new StorageFilter(alternate && i % 2 == 0 ? StorageFilterMode.AllowAll : StorageFilterMode.Whitelist));
            _entityManager.SetComponentData(b, new StorageFilter(alternate && i % 2 != 0 ? StorageFilterMode.AllowAll : StorageFilterMode.Whitelist));
            Tick(.1f);
            int cargo = _entityManager.Exists(worker) ? _entityManager.GetComponentData<DroneCargoState>(worker).Quantity : 0;
            int stores = Iron(stable) + Iron(a) + Iron(b);
            Assert.AreEqual(1, stores + cargo + Iron(source) + Iron(first));
            if (delivered == 0 && stores == 1) delivered = i + 1;
        }
        TestContext.WriteLine($"alternate={alternate}, x={x}, delivered tick={delivered}, stable={Iron(stable)}, other={Iron(a) + Iron(b)}");
        Assert.Greater(delivered, 0);
        Assert.AreEqual(1, Iron(stable));
    }
}
