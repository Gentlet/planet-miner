using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

public class ContentCompatibilityTests : EcsWorldTestFixture
{
    [TestCase(1u, "AdrbwCS20SRDEas6jYGl5QXayn3ieOeODuRLt5kv1t8=")]
    [TestCase(424242u, "lzVloFjgXeoN54YKquO4UKE+TvwzL8Qyj0+ygTMxxq0=")]
    public void ProductMineralsAndWater_KeepSeedLayout(uint seed, string expected)
    {
        PrepareProductFluidDefinitions();
        Assert.IsTrue(WorldGenerationConfigLoader.TryLoadConfigFromResources(
            WorldGenerationConfigLoader.DefaultResourcePath, out var config, itemIds: RegisteredItemIds()));
        Entity settings = WorldGenerationConfigLoader.PublishConfig(_entityManager, config);
        Entity prefab = _entityManager.CreateEntity(typeof(Prefab), typeof(LocalTransform), typeof(ResourceNode));
        var rows = _entityManager.GetBuffer<ResourceGenerationConfigElement>(settings, true);
        using var prefabStorage = new NativeArray<Entity>(rows.Length, Allocator.Temp);
        var prefabs = prefabStorage;
        for (int i = 0; i < rows.Length; i++)
        {
            prefabs[i] = prefab;
        }

        using var commands = new EntityCommandBuffer(Allocator.Temp);
        using var occupied = new NativeParallelHashSet<int2>(ChunkUtility.CellCount, Allocator.Temp);
        using var water = new NativeList<ResourceGenerationUtility.FluidSourceCandidate>(Allocator.Temp);
        var cells = new List<string>();
        for (int y = -2; y <= 2; y++)
        {
            for (int x = -2; x <= 2; x++)
            {
                occupied.Clear();
                water.Clear();
                var ecb = commands;
                ResourceGenerationUtility.GenerateChunkResources(ref ecb, new int2(x, y), seed, rows, prefabs, occupied, water);
                foreach (var source in water)
                {
                    if (occupied.Add(source.Cell))
                    {
                        cells.Add($"{source.Cell.x},{source.Cell.y},{rows[source.ConfigIndex].TileId},0");
                    }
                }
            }
        }
        commands.Playback(_entityManager);
        using var query = _entityManager.CreateEntityQuery(typeof(ResourceNode), typeof(GridPosition));
        using var nodes = query.ToEntityArray(Allocator.Temp);
        foreach (Entity entity in nodes)
        {
            int2 cell = _entityManager.GetComponentData<GridPosition>(entity).Value;
            var node = _entityManager.GetComponentData<ResourceNode>(entity);
            cells.Add($"{cell.x},{cell.y},{node.TileId},{node.Amount}");
        }

        cells.Sort(StringComparer.Ordinal);
        using var hash = SHA256.Create();
        string digest = Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", cells))));
        Assert.AreEqual(expected, digest);
    }

    // 스키마 15의 PMSV 섹션 표본이다. 현재 Writer로 재생성하면 번호 변경을 탐지할 수 없다.
    private const string Schema15Sample =
        "UE1TVg8AAIC19/V/nwgIAAAAdjItZGV2LTEBAAAAATAAAAAAAAAAAAAAAAAAAAAAAAAABAAAAG1haW4AAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAACVAAAAAEAAAAEAAAAbWFpbsvYpwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABAQAAAAEAAAAFG7cA" +
        "AQAAAAAAAAAFG7cAJQAAAAAAAAAAAAMMAAAAAAAAAAAAAAAAAAAABGIBAAAAAAAAAAAABAAAABAAAABkcm9uZS1zY2hlZHVsaW5n" +
        "CgAAAAABAAAAAAEAAAAAAQAAAAAGAAAAd29ya2VyAAAAAAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAABAAAAAAAA" +
        "AAAAAAAAAAAAAAABAAAAAAEGAAAAAwAAAAAAAAAAAQAAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAEAAAAdGFzawEAAAAAAQEAAAAAAAAAAAAAAAYAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAoAAABhc3Np" +
        "Z25tZW50AgAAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAGAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAABAAAAAAYAAAAAAAAAAwAAAAAFHQAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABgQAAAAAAAAA";

    [Test]
    public void Schema15_RestoresInventoryAndDroneItems()
    {
        using var bytes = new MemoryStream(Convert.FromBase64String(Schema15Sample));
        var saved = GameWorldBinarySnapshot.Read(bytes, out var timestamp);
        using var rewritten = new MemoryStream();
        GameWorldBinarySnapshot.Write(rewritten, saved, timestamp);
        CollectionAssert.AreEqual(bytes.ToArray(), rewritten.ToArray());
        var ids = RegisteredItemIds();
        var storage = saved.Buildings[0].Storage;
        using var registry = _entityManager.CreateEntityQuery(typeof(ItemRegistry));
        Entity building = _entityManager.CreateEntity(typeof(Storage), typeof(StorageFilter));
        _entityManager.SetComponentData(building, new Storage(1));
        _entityManager.AddBuffer<StorageSlotElement>(building).Add(default);
        GameWorldRestore.RestoreStorage(_entityManager, building, storage, ids,
            _entityManager.GetBuffer<ItemConfigElement>(registry.GetSingletonEntity(), true));
        var slot = _entityManager.GetBuffer<StorageSlotElement>(building)[0];
        Assert.AreEqual(ItemTypeEnum.Iron, slot.ItemType);
        Assert.AreEqual(37, slot.Quantity);
        var filter = _entityManager.GetComponentData<StorageFilter>(building);
        Assert.IsTrue(filter.IsItemAllowed(ItemTypeEnum.Iron));
        Assert.IsFalse(filter.IsItemAllowed(ItemTypeEnum.Copper));

        TestPrefabDatabaseFactory.CreateDrones(_entityManager);
        _entityManager.CreateEntity(typeof(PrefabDatabaseReady));
        Entity battery = _entityManager.CreateEntity(typeof(DroneBatteryConfig));
        _entityManager.SetComponentData(battery, new DroneBatteryConfig { MaximumCharge = 100 });
        _entityManager.CreateEntity(typeof(DroneTaskGenerationBlockElement));
        using var ecb = new EntityCommandBuffer(Allocator.Temp);
        GameDroneSave.Record(_entityManager, ecb, saved.DroneLogistics, new Dictionary<string, Entity>());
        ecb.Playback(_entityManager);
        Assert.AreEqual(ItemTypeEnum.Copper, ReadSingle<DroneCargoState>().ItemType);
        Assert.AreEqual(3, ReadSingle<DroneCargoState>().Quantity);
        Assert.AreEqual(ItemTypeEnum.Copper, ReadSingle<DroneLogisticsTask>().ItemType);
        Assert.AreEqual(ItemTypeEnum.Copper, ReadSingle<DroneTaskAssignment>().ItemType);
        Assert.AreEqual(ItemTypeEnum.Copper, ReadSingle<ConstructionSupplyReservation>().ItemType);
        Assert.AreEqual(3, ReadSingle<ConstructionSupplyReservation>().RemainingQuantity);
    }

    private T ReadSingle<T>() where T : unmanaged, IComponentData
    {
        using var query = _entityManager.CreateEntityQuery(typeof(T));
        return query.GetSingleton<T>();
    }
}
