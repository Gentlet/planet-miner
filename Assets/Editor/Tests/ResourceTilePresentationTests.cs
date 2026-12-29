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

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void ResourceChildRendererUpdatesWhenNeighborChangesAcrossChunkEdge(bool fluidSource, bool connectedAtlas)
    {
        var center = new int2(ChunkUtility.ChunkSize - 1, 5);
        var resource = fluidSource ? new ResourceNode(16000001) : new ResourceNode(ItemIndex.Iron_Ore, 1);
        var other = fluidSource ? new ResourceNode(16000003) : new ResourceNode(ItemIndex.Copper_Ore, 1);
        var root = AddNode(center, resource);
        Entity renderer = _entityManager.CreateEntity(typeof(MaterialMeshInfo));
        if (fluidSource) _entityManager.AddComponent<WaterShoreNeighbors>(renderer);
        var links = _entityManager.AddBuffer<LinkedEntityGroup>(root);
        links.Add(new LinkedEntityGroup { Value = root });
        links.Add(new LinkedEntityGroup { Value = renderer });
        AddNode(center + new int2(-1, 0), resource);
        AddNode(center + new int2(0, -1), resource);
        AddNode(center + new int2(0, 1), resource);

        int tileCount = connectedAtlas ? ResourceTileSelector.ConnectedTileCount : 16;
        var selections = new int[tileCount];
        for (int tile = 0; tile < tileCount; tile++)
        {
            selections[tile] = 100 + tile;
        }
        using var materialSelections = new NativeArray<int>(selections, Allocator.TempJob);
        using var materials = new NativeParallelHashMap<int, ResourceTileMaterialRange>(1, Allocator.TempJob);
        materials.Add(resource.TileId, new ResourceTileMaterialRange(0, connectedAtlas));
        var sync = _world.GetOrCreateSystem<ResourceSpatialSyncSystem>();

        Assert.AreEqual(connectedAtlas ? 124 : 105, UpdateTile());
        var east = AddNode(center + new int2(1, 0), resource);
        AddNode(center + new int2(1, 1), other);
        Assert.AreEqual(connectedAtlas ? 132 : 108, UpdateTile());

        _entityManager.DestroyEntity(east);
        Assert.AreEqual(connectedAtlas ? 124 : 105, UpdateTile());

        if (fluidSource)
        {
            // 빈 동쪽 너머의 남동쪽 물은 아틀라스 선택을 바꾸지 않아도 모서리 모양에 필요하다.
            AddNode(center + new int2(-1, 1), resource);
            AddNode(center + new int2(1, -1), resource);
            Assert.AreEqual(connectedAtlas ? 126 : 105, UpdateTile());
            var expected = ResourceTileNeighbors.North | ResourceTileNeighbors.South | ResourceTileNeighbors.West |
                ResourceTileNeighbors.NorthWest | ResourceTileNeighbors.SouthEast;
            Assert.AreEqual((float)expected, _entityManager.GetComponentData<WaterShoreNeighbors>(renderer).Value);
        }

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
                Shores = state.GetComponentLookup<WaterShoreNeighbors>(),
                TileMaterials = materials.AsReadOnly(),
                MaterialSelections = materialSelections.AsReadOnly(),
                WorldSeed = 1
            };
            job.Execute(root, resource, new GridPosition(center));
            return _entityManager.GetComponentData<MaterialMeshInfo>(renderer).Material;
        }
    }

    [TestCase("Stone/Center/center-1.png", false)]
    [TestCase("WaterSpring/Surface.png", true)]
    public void ConnectedSurfaceColorsOnlyWaterShores(string asset, bool expectWaterShore)
    {
        // 실제 원본의 라벨을 읽되 그림은 같은 회색으로 고정해 채색 여부만 비교한다.
        string path = $"Assets/Resources/Sprites/Resource/Tiles/{asset}";
        Assert.IsTrue(System.IO.File.Exists(path));
        bool paintWaterShore = ResourceTileAtlasPostprocessor.HasWaterShoreLabel(path);
        Assert.AreEqual(expectWaterShore, paintWaterShore);
        var source = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        try
        {
            var gray = new Color32(128, 128, 128, 255);
            source.SetPixel(0, 0, gray);
            source.Apply();
            var atlas = ResourceTileAtlasPostprocessor.BuildConnectedAtlas(source, paintWaterShore);
            int unchanged = 0;
            int tinted = 0;
            foreach (var pixel in atlas)
            {
                if (pixel.a == 0) continue;
                if (pixel.r == gray.r && pixel.g == gray.g && pixel.b == gray.b) unchanged++;
                else tinted++;
            }
            Assert.Greater(unchanged, 0, "둘러싸인 표면은 원본 색을 유지해야 합니다.");
            Assert.AreEqual(expectWaterShore, tinted > 0, $"채색된 픽셀 수 {tinted}");
        }
        finally
        {
            Object.DestroyImmediate(source);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ConnectedAtlasClosesTheOpenEndAndMatchesTheJoinedEdge(bool paintWaterShore)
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
            var atlas = ResourceTileAtlasPostprocessor.BuildConnectedAtlas(source, paintWaterShore);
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
        var iron = new ResourceNode(ItemIndex.Iron_Ore, 1);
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

        _entityManager.SetComponentData(east, new ResourceNode(ItemIndex.Copper_Ore, 1));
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
            if (usesConnectedAtlas) Assert.AreEqual(allNeighbors, read);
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
