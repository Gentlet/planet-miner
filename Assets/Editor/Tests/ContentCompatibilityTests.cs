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
    [TestCase(WorldGeneratorVersionEnum.Grid, 1u, "AdrbwCS20SRDEas6jYGl5QXayn3ieOeODuRLt5kv1t8=")]
    [TestCase(WorldGeneratorVersionEnum.Grid, 424242u, "lzVloFjgXeoN54YKquO4UKE+TvwzL8Qyj0+ygTMxxq0=")]
    public void ProductMineralsAndWater_KeepSeedLayout(WorldGeneratorVersionEnum version, uint seed, string expected)
    {
        PrepareProductFluidDefinitions();
        Assert.IsTrue(WorldGenerationConfigLoader.TryLoadConfigFromResources(
            WorldGenerationConfigLoader.DefaultResourcePath, out var config, itemIds: RegisteredItemIds()));
        config.Floor.Settings.GeneratorVersion = version;
        Entity settings = WorldGenerationConfigLoader.PublishConfig(_entityManager, config);
        Entity prefab = _entityManager.CreateEntity(typeof(Prefab), typeof(LocalTransform), typeof(ResourceNode));
        var rows = _entityManager.GetBuffer<ResourceGenerationConfigElement>(settings, true);
        var rules = new ResourceGenerationUtility.BiomeRules(_entityManager, settings);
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
                ResourceGenerationUtility.GenerateChunkResources(ref ecb, new int2(x, y), seed, rows, prefabs, occupied, water, rules);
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

    [TestCase(1u)]
    [TestCase(424242u)]
    public void NaturalLakes_KeepCompleteBlocksAcrossChunksAfterMineralExclusion(uint seed)
    {
        PrepareProductFluidDefinitions();
        Assert.IsTrue(WorldGenerationConfigLoader.TryLoadConfigFromResources(
            WorldGenerationConfigLoader.DefaultResourcePath, out var config, itemIds: RegisteredItemIds()));
        Entity settings = WorldGenerationConfigLoader.PublishConfig(_entityManager, config);
        Entity prefab = _entityManager.CreateEntity(typeof(Prefab), typeof(LocalTransform), typeof(ResourceNode));
        var rows = _entityManager.GetBuffer<ResourceGenerationConfigElement>(settings, true);
        var rules = new ResourceGenerationUtility.BiomeRules(_entityManager, settings);
        using var prefabStorage = new NativeArray<Entity>(rows.Length, Allocator.Temp);
        var prefabs = prefabStorage;
        for (int i = 0; i < rows.Length; i++) prefabs[i] = prefab;
        using var commands = new EntityCommandBuffer(Allocator.Temp);
        using var occupied = new NativeParallelHashSet<int2>(ChunkUtility.CellCount, Allocator.Temp);
        using var water = new NativeList<ResourceGenerationUtility.FluidSourceCandidate>(Allocator.Temp);
        var cells = new HashSet<int2>();
        const int radius = 4;
        for (int y = -radius; y <= radius; y++)
        {
            for (int x = -radius; x <= radius; x++)
            {
                var chunk = new int2(x, y);
                occupied.Clear();
                water.Clear();
                var ecb = commands;
                ResourceGenerationUtility.GenerateChunkResources(ref ecb, chunk, seed, rows, prefabs, occupied, water, rules);
                foreach (var source in water)
                {
                    Assert.IsTrue(ChunkUtility.IsInsideChunk(source.Cell, chunk));
                    Assert.IsFalse(occupied.Contains(source.Cell));
                    cells.Add(source.Cell);
                }
            }
        }

        // 바깥 한 겹은 검사 범위 끝에 걸쳐 있는 호수의 네 칸을 실제 후보끼리 대조하는 데 쓴다.
        int acrossSeam = 0;
        foreach (var cell in cells)
        {
            var chunk = ChunkUtility.ToChunkPosition(cell);
            if (math.cmax(math.abs(chunk)) >= radius) continue;
            bool joined = false;
            for (int dy = -1; dy <= 1; dy += 2)
            {
                for (int dx = -1; dx <= 1; dx += 2)
                {
                    int2 corner = cell + new int2(dx, dy);
                    if (!cells.Contains(corner) || !cells.Contains(cell + new int2(dx, 0)) ||
                        !cells.Contains(cell + new int2(0, dy))) continue;
                    joined = true;
                    if (!ChunkUtility.ToChunkPosition(corner).Equals(chunk)) acrossSeam++;
                }
            }
            Assert.IsTrue(joined, $"고립된 수원 후보 {cell}");
        }
        Assert.Greater(acrossSeam, 0);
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
        Assert.AreEqual(WorldGeneratorVersionEnum.Grid, saved.GeneratorVersion);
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
        Assert.AreEqual(ItemIndex.Iron, slot.ItemType);
        Assert.AreEqual(37, slot.Quantity);
        var filter = _entityManager.GetComponentData<StorageFilter>(building);
        Assert.IsTrue(filter.IsItemAllowed(ItemIndex.Iron));
        Assert.IsFalse(filter.IsItemAllowed(ItemIndex.Copper));

        TestPrefabDatabaseFactory.CreateDrones(_entityManager);
        _entityManager.CreateEntity(typeof(PrefabDatabaseReady));
        Entity battery = _entityManager.CreateEntity(typeof(DroneBatteryConfig));
        _entityManager.SetComponentData(battery, new DroneBatteryConfig { MaximumCharge = 100 });
        _entityManager.CreateEntity(typeof(DroneTaskGenerationBlockElement));
        using var ecb = new EntityCommandBuffer(Allocator.Temp);
        GameDroneSave.Record(_entityManager, ecb, saved.DroneLogistics, new Dictionary<string, Entity>());
        ecb.Playback(_entityManager);
        Assert.AreEqual(ItemIndex.Copper, ReadSingle<DroneCargoState>().ItemType);
        Assert.AreEqual(3, ReadSingle<DroneCargoState>().Quantity);
        Assert.AreEqual(ItemIndex.Copper, ReadSingle<DroneLogisticsTask>().ItemType);
        Assert.AreEqual(ItemIndex.Copper, ReadSingle<DroneTaskAssignment>().ItemType);
        Assert.AreEqual(ItemIndex.Copper, ReadSingle<ConstructionSupplyReservation>().ItemType);
        Assert.AreEqual(3, ReadSingle<ConstructionSupplyReservation>().RemainingQuantity);
    }

    [TestCase(0)]
    [TestCase((int)WorldGeneratorVersionEnum.Count)]
    public void UnknownWorldGenerator_IsRejectedBeforeRestoration(int version)
    {
        using var bytes = new MemoryStream(Convert.FromBase64String(Schema15Sample));
        using var reader = new BinaryReader(bytes, Encoding.UTF8, leaveOpen: true);
        // 식별자, 스키마, 시각과 길이가 붙은 콘텐츠 문자열을 건너뛰고 생성 버전만 교체한다.
        bytes.Position = sizeof(uint) + sizeof(ushort) + sizeof(long);
        int contentLength = reader.ReadInt32();
        bytes.Position += contentLength;
        using var writer = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true);
        writer.Write(version);
        bytes.Position = 0;
        Assert.Throws<GameSaveVersionMismatchException>(() => GameWorldBinarySnapshot.Read(bytes, out _));
    }

    private T ReadSingle<T>() where T : unmanaged, IComponentData
    {
        using var query = _entityManager.CreateEntityQuery(typeof(T));
        return query.GetSingleton<T>();
    }
}
