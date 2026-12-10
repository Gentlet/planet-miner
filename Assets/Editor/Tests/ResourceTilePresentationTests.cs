using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using UnityEngine;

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

    [TestCase(false)]
    [TestCase(true)]
    public void ResourceChildRendererUpdatesWhenNeighborChangesAcrossChunkEdge(bool fluidSource)
    {
        var center = new int2(ChunkUtility.ChunkSize - 1, 5);
        var resource = fluidSource ? new ResourceNode(16000001) : new ResourceNode(ItemTypeEnum.Iron_Ore, 1);
        var other = fluidSource ? new ResourceNode(16000003) : new ResourceNode(ItemTypeEnum.Copper_Ore, 1);
        var root = AddNode(center, resource);
        Entity renderer = _entityManager.CreateEntity(typeof(MaterialMeshInfo));
        var links = _entityManager.AddBuffer<LinkedEntityGroup>(root);
        links.Add(new LinkedEntityGroup { Value = root });
        links.Add(new LinkedEntityGroup { Value = renderer });
        AddNode(center + new int2(-1, 0), resource);
        AddNode(center + new int2(0, -1), resource);
        AddNode(center + new int2(0, 1), resource);

        int tileCount = fluidSource ? ResourceTileSelector.ConnectedTileCount : 16;
        var selections = new int[tileCount];
        for (int tile = 0; tile < tileCount; tile++)
        {
            selections[tile] = 100 + tile;
        }
        using var materialSelections = new NativeArray<int>(selections, Allocator.TempJob);
        using var materials = new NativeParallelHashMap<int, ResourceTileMaterialRange>(1, Allocator.TempJob);
        materials.Add(resource.TileId, new ResourceTileMaterialRange(0, fluidSource));
        var sync = _world.GetOrCreateSystem<ResourceSpatialSyncSystem>();

        Assert.AreEqual(fluidSource ? 124 : 105, UpdateTile());
        var east = AddNode(center + new int2(1, 0), resource);
        AddNode(center + new int2(1, 1), other);
        Assert.AreEqual(fluidSource ? 132 : 108, UpdateTile());

        _entityManager.DestroyEntity(east);
        Assert.AreEqual(fluidSource ? 124 : 105, UpdateTile());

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
                MaterialSelections = materialSelections.AsReadOnly(),
                WorldSeed = 1
            };
            job.Execute(root, resource, new GridPosition(center));
            return _entityManager.GetComponentData<MaterialMeshInfo>(renderer).Material;
        }
    }

    [Test]
    public void ConnectedAtlasClosesTheOpenEndAndMatchesTheJoinedEdge()
    {
        var source = new Texture2D(4, 4, TextureFormat.RGBA32, false);
        try
        {
            var colors = new Color32[16];
            for (int i = 0; i < colors.Length; i++)
            {
                colors[i] = new Color32((byte)(i * 16), (byte)(i * 8), 200, byte.MaxValue);
            }
            source.SetPixels32(colors);
            source.Apply();
            var atlas = ResourceTileAtlasPostprocessor.BuildConnectedAtlas(source);
            int end = ResourceTileSelector.SelectConnected(ResourceTileNeighbors.East | ResourceTileNeighbors.NorthEast);
            int bend = ResourceTileSelector.SelectConnected(ResourceTileNeighbors.West | ResourceTileNeighbors.North);
            int lastPixel = ResourceTileAtlasLayout.ConnectedTileSize - 1;
            int middle = lastPixel / 2;

            Assert.AreEqual(0, ReadPixel(end, 0, middle).a);
            Assert.AreEqual(byte.MaxValue, ReadPixel(end, lastPixel, middle).a);
            for (int y = 0; y <= lastPixel; y++)
            {
                Assert.AreEqual(ReadPixel(end, lastPixel, y), ReadPixel(bend, 0, y), $"Shared edge at pixel {y}");
            }

            Color32 ReadPixel(int tileIndex, int x, int y)
            {
                Rect uv = ResourceTileAtlasLayout.GetTileUv(tileIndex, usesConnectedAtlas: true);
                int size = ResourceTileAtlasLayout.ConnectedAtlasSize;
                int left = Mathf.RoundToInt(uv.xMin * size);
                int bottom = Mathf.RoundToInt(uv.yMin * size);
                return atlas[(bottom + y) * size + left + x];
            }
        }
        finally
        {
            Object.DestroyImmediate(source);
        }
    }

    [Test]
    public void StableTileInputs_KeepPublishedMaterialUntilInputsChange()
    {
        const int firstMaterial = 100;
        const uint seed = 1;
        Entity config = _entityManager.CreateEntity(typeof(PrefabDatabaseReady), typeof(ResourcePrefabDatabase),
            typeof(ResourceGenerationSettings));
        _entityManager.SetComponentData(config, new ResourceGenerationSettings(seed));
        var sync = _world.GetOrCreateSystem<ResourceSpatialSyncSystem>();
        var presenter = _world.GetOrCreateSystemManaged<ResourceTilePresentationSystem>();
        var iron = new ResourceNode(ItemTypeEnum.Iron_Ore, 1);
        Entity root = AddNode(int2.zero, iron);
        Entity renderer = _entityManager.CreateEntity(typeof(MaterialMeshInfo));
        Entity replacement = _entityManager.CreateEntity(typeof(MaterialMeshInfo));
        var links = _entityManager.AddBuffer<LinkedEntityGroup>(root);
        links.Add(new LinkedEntityGroup { Value = root });
        links.Add(new LinkedEntityGroup { Value = renderer });

        var ranges = new NativeParallelHashMap<int, ResourceTileMaterialRange>(1, Allocator.Persistent);
        var materials = new NativeList<int>(16, Allocator.Persistent);
        const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic;
        typeof(ResourceTilePresentationSystem).GetField("_tileMaterials", fields).SetValue(presenter, ranges);
        typeof(ResourceTilePresentationSystem).GetField("_materialSelections", fields).SetValue(presenter, materials);
        ranges.Add(iron.TileId, new ResourceTileMaterialRange(0, false));
        for (int index = 0; index < 16; index++)
        {
            materials.Add(firstMaterial + index);
        }

        void UpdateTiles()
        {
            Simulation.UpdateAndComplete(sync);
            presenter.Update();
            _entityManager.CompleteAllTrackedJobs();
        }

        int SelectedMaterial(Entity entity) => _entityManager.GetComponentData<MaterialMeshInfo>(entity).Material;

        int isolated = firstMaterial + ResourceTileSelector.Select(0, seed, int2.zero);
        UpdateTiles();
        Assert.AreEqual(isolated, SelectedMaterial(renderer));

        using var fence = _entityManager.CreateEntityQuery(typeof(ResourceSpatialIndexFence));
        fence.GetSingletonRW<ResourceSpatialIndexFence>().ValueRW.State.Complete();
        UpdateTiles();
        Assert.AreEqual(default(Unity.Jobs.JobHandle), fence.GetSingleton<ResourceSpatialIndexFence>().State.GetWriterDependency());

        Entity east = AddNode(new int2(1, 0), iron);
        UpdateTiles();
        Assert.AreEqual(firstMaterial + ResourceTileSelector.Select(ResourceTileNeighbors.East, seed, int2.zero),
            SelectedMaterial(renderer));

        _entityManager.SetComponentData(east, new ResourceNode(ItemTypeEnum.Copper_Ore, 1));
        UpdateTiles();
        Assert.AreEqual(isolated, SelectedMaterial(renderer));

        var updatedLinks = _entityManager.GetBuffer<LinkedEntityGroup>(root);
        updatedLinks[1] = new LinkedEntityGroup { Value = replacement };
        UpdateTiles();
        Assert.AreEqual(isolated, SelectedMaterial(replacement));

        presenter.Enabled = false;
        _entityManager.SetComponentData(east, iron);
        UpdateTiles();
        Assert.AreEqual(isolated, SelectedMaterial(replacement));

        presenter.Enabled = true;
        UpdateTiles();
        Assert.AreEqual(firstMaterial + ResourceTileSelector.Select(ResourceTileNeighbors.East, seed, int2.zero),
            SelectedMaterial(replacement));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void AtlasSelection_MatchesFullNeighborhoodForEveryMask(bool usesConnectedAtlas)
    {
        for (int i = 0; i <= byte.MaxValue; i++)
        {
            var allNeighbors = (ResourceTileNeighbors)i;
            var cells = new NeighborhoodCells(allNeighbors);
            var read = ResourceTileSelector.ReadTileNeighbors(int2.zero, 1, usesConnectedAtlas, cells);
            int expected = usesConnectedAtlas ? ResourceTileSelector.SelectConnected(allNeighbors) :
                ResourceTileSelector.Select(allNeighbors, 1, int2.zero);
            int selected = usesConnectedAtlas ? ResourceTileSelector.SelectConnected(read) :
                ResourceTileSelector.Select(read, 1, int2.zero);
            Assert.AreEqual(expected, selected, $"Neighbor mask {i}");
        }
    }

    private readonly struct NeighborhoodCells : IResourceTileCells
    {
        private readonly ResourceTileNeighbors _neighbors;

        public NeighborhoodCells(ResourceTileNeighbors neighbors)
        {
            _neighbors = neighbors;
        }

        public bool Contains(int2 cell, int resourceId)
        {
            var direction = (cell.x, cell.y) switch
            {
                (0, 1) => ResourceTileNeighbors.North,
                (1, 0) => ResourceTileNeighbors.East,
                (0, -1) => ResourceTileNeighbors.South,
                (-1, 0) => ResourceTileNeighbors.West,
                (1, 1) => ResourceTileNeighbors.NorthEast,
                (1, -1) => ResourceTileNeighbors.SouthEast,
                (-1, -1) => ResourceTileNeighbors.SouthWest,
                (-1, 1) => ResourceTileNeighbors.NorthWest,
                _ => throw new System.ArgumentOutOfRangeException(nameof(cell))
            };
            return (_neighbors & direction) != 0;
        }
    }

    private Entity AddNode(int2 cell, in ResourceNode resource)
    {
        Entity node = _entityManager.CreateEntity(typeof(ResourceNode), typeof(GridPosition));
        _entityManager.SetComponentData(node, resource);
        _entityManager.SetComponentData(node, new GridPosition(cell));
        return node;
    }
}
