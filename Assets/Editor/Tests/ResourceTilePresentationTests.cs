using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;

public class ResourceTilePresentationTests : EcsWorldTestFixture
{
    [TestCase(1, 4)]
    [TestCase(2, 5)]
    [TestCase(4, 6)]
    [TestCase(8, 7)]
    [TestCase(16, 8)]
    [TestCase(32, 9)]
    [TestCase(64, 10)]
    [TestCase(128, 11)]
    [TestCase(3, 12)]
    [TestCase(6, 13)]
    [TestCase(12, 14)]
    [TestCase(9, 15)]
    [TestCase(5, 4)]
    [TestCase(7, 13)]
    public void SelectsAtlasSlotForOpenDirections(int open, int expected)
    {
        var neighbors = (ResourceTileNeighbors)(byte)~open;
        Assert.AreEqual(expected, ResourceTileSelector.Select(neighbors, 1, int2.zero));
    }

    [Test]
    public void CenterVariantsStayDeterministic()
    {
        var cell = new int2(-81, 35);
        var filled = (ResourceTileNeighbors)byte.MaxValue;
        var isolated = (ResourceTileNeighbors)0;
        int tile = ResourceTileSelector.Select(filled, 14, cell);

        Assert.That(tile, Is.InRange(0, 3));
        Assert.AreEqual(tile, ResourceTileSelector.Select(isolated, 14, cell));
        Assert.AreEqual(tile, ResourceTileSelector.Select(filled, 14, cell));
    }

    [Test]
    public void MineralChildRendererUpdatesWhenNeighborAppearsOrDepletesAcrossChunkEdge()
    {
        var center = new int2(ChunkUtility.ChunkSize - 1, 5);
        var ore = AddNode(center, ItemTypeEnum.Iron_Ore);
        Entity renderer = _entityManager.CreateEntity(typeof(MaterialMeshInfo));
        var links = _entityManager.AddBuffer<LinkedEntityGroup>(ore);
        links.Add(new LinkedEntityGroup { Value = ore });
        links.Add(new LinkedEntityGroup { Value = renderer });
        AddNode(center + new int2(-1, 0), ItemTypeEnum.Iron_Ore);
        AddNode(center + new int2(0, -1), ItemTypeEnum.Iron_Ore);
        AddNode(center + new int2(0, 1), ItemTypeEnum.Iron_Ore);

        var variants = new FixedList128Bytes<int>();
        for (int tile = 0; tile < 16; tile++)
        {
            variants.Add(100 + tile);
        }
        using var materials = new NativeParallelHashMap<int, FixedList128Bytes<int>>(1, Allocator.TempJob);
        materials.Add((int)ItemTypeEnum.Iron_Ore, variants);
        var sync = _world.GetOrCreateSystem<ResourceSpatialSyncSystem>();

        Assert.AreEqual(105, UpdateTile());
        var east = AddNode(center + new int2(1, 0), ItemTypeEnum.Iron_Ore);
        AddNode(center + new int2(1, 1), ItemTypeEnum.Copper_Ore);
        Assert.AreEqual(108, UpdateTile());

        _entityManager.DestroyEntity(east);
        Assert.AreEqual(105, UpdateTile());

        int UpdateTile()
        {
            sync.Update(_world.Unmanaged);
            using var spatial = _entityManager.CreateEntityQuery(typeof(ResourceSpatialIndex), typeof(ResourceSpatialIndexFence));
            spatial.GetSingleton<ResourceSpatialIndexFence>().State.GetReaderDependency().Complete();
            ref var state = ref _world.Unmanaged.ResolveSystemStateRef(sync);
            var job = new SelectResourceTileJob
            {
                Cells = spatial.GetSingleton<ResourceSpatialIndex>().AsReadOnly(),
                Nodes = state.GetComponentLookup<ResourceNode>(true),
                LinkedEntities = state.GetBufferLookup<LinkedEntityGroup>(true),
                Visuals = state.GetComponentLookup<MaterialMeshInfo>(),
                TileMaterials = materials.AsReadOnly(),
                WorldSeed = 1
            };
            job.Execute(ore, _entityManager.GetComponentData<ResourceNode>(ore), new GridPosition(center));
            return _entityManager.GetComponentData<MaterialMeshInfo>(renderer).Material;
        }
    }

    private Entity AddNode(int2 cell, ItemTypeEnum resourceType)
    {
        Entity node = _entityManager.CreateEntity(typeof(ResourceNode), typeof(GridPosition));
        _entityManager.SetComponentData(node, new ResourceNode(resourceType, 1));
        _entityManager.SetComponentData(node, new GridPosition(cell));
        return node;
    }
}
