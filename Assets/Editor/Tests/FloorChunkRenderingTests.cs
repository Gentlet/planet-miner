using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

public class FloorChunkRenderingTests : EcsWorldTestFixture
{
    private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private World _previousWorld;
    private GameObject _cameraObject;
    private FloorChunkRenderController _renderer;
    private Material _template;
    private Entity _tracker;
    private Entity _config;

    public override void SetUp()
    {
        base.SetUp();
        _previousWorld = World.DefaultGameObjectInjectionWorld;
        World.DefaultGameObjectInjectionWorld = _world;
        _config = PublishDefault(_entityManager);
        _tracker = CreateTracker(_world);
        _cameraObject = new GameObject("Floor Camera Test");
        var camera = _cameraObject.AddComponent<Camera>();
        camera.orthographic = true;
        camera.aspect = 1f;
        camera.orthographicSize = 4f;
        camera.transform.position = new Vector3(7.5f, 7.5f, -10f);
        _renderer = _cameraObject.AddComponent<FloorChunkRenderController>();
        _template = new Material(UnityEditor.AssetDatabase.LoadAssetAtPath<Material>("Assets/Settings/FloorChunk.mat"));
        typeof(FloorChunkRenderController).GetField("_materialTemplate", PrivateInstance).SetValue(_renderer, _template);
        Invoke("OnEnable");
    }

    public override void TearDown()
    {
        if (_renderer != null)
        {
            Invoke("OnDisable");
        }
        Object.DestroyImmediate(_cameraObject);
        Object.DestroyImmediate(_template);
        World.DefaultGameObjectInjectionWorld = _previousWorld;
        base.TearDown();
    }

    [Test]
    public void CompletedChunks_BuildNearestUpToBudget_AndLaterCompletionBecomesVisible()
    {
        var tracker = _entityManager.GetComponentData<GeneratedChunkTracker>(_tracker);
        for (int y = -1; y <= 1; y++)
        {
            for (int x = -1; x <= 1; x++)
            {
                tracker.Map.Add(new int2(x, y));
            }
        }
        tracker.Map.Remove(new int2(1, 1));
        tracker.Pending.Add(new int2(1, 1));

        Invoke("Refresh");
        Assert.AreEqual(GameConstants.MaxFloorChunkBuildsPerFrame, CountDisplays());
        Assert.IsNotNull(FindDisplay(0, 0));
        Assert.IsNotNull(FindDisplay(0, -1));
        Assert.IsNotNull(FindDisplay(-1, 0));
        Assert.IsNotNull(FindDisplay(1, 0));
        Assert.IsNull(FindDisplay(1, 1));

        Invoke("Refresh");
        Assert.AreEqual(8, CountDisplays());
        Assert.IsNull(FindDisplay(1, 1));
        _entityManager.GetBuffer<GeneratedChunkCompletedElement>(_tracker)
            .Add(new GeneratedChunkCompletedElement { ChunkCoord = new int2(1, 1) });
        Simulation.UpdateAndComplete(_world.GetOrCreateSystem<ChunkLoadCommandSystem>());
        Invoke("Refresh");
        Assert.AreEqual(9, CountDisplays());
        Assert.IsNotNull(FindDisplay(1, 1));
        Assert.AreEqual(9, tracker.Map.Count());
        Assert.AreEqual(0, tracker.Pending.Count());
    }

    [TestCase(WorldGeneratorVersionEnum.Grid, 1u)]
    [TestCase(WorldGeneratorVersionEnum.Natural, 2u)]
    public void AdjacentNegativeChunkAndReentry_PreserveSeamCornersAndGameplayState(WorldGeneratorVersionEnum version, uint seed)
    {
        // 음수 청크 끝과 0번 청크 시작이 같은 변의 바이옴과 공유 텍스처를 사용한다.
        var resources = _entityManager.GetComponentData<ResourceGenerationSettings>(_config);
        resources.WorldSeed = seed;
        _entityManager.SetComponentData(_config, resources);
        var settings = _entityManager.GetComponentData<FloorGenerationSettings>(_config);
        settings.GeneratorVersion = version;
        _entityManager.SetComponentData(_config, settings);
        var biomes = _entityManager.GetBuffer<FloorBiomeElement>(_config);
        biomes.ResizeUninitialized(2);
        var tracker = _entityManager.GetComponentData<GeneratedChunkTracker>(_tracker);
        tracker.Map.Add(new int2(-1, -1));
        tracker.Map.Add(new int2(0, -1));
        Entity resource = _entityManager.CreateEntity(typeof(ResourceNode), typeof(GridPosition));
        _entityManager.SetComponentData(resource, new ResourceNode(ItemIndex.Iron_Ore, 42));
        _cameraObject.transform.position = new Vector3(-0.5f, -12.5f, -10f);
        Invoke("Refresh");

        var left = FindDisplay(-1, -1);
        var right = FindDisplay(0, -1);
        var leftMesh = left.GetComponent<MeshFilter>().sharedMesh;
        var rightMesh = right.GetComponent<MeshFilter>().sharedMesh;
        Assert.AreEqual(left.transform.position.x + leftMesh.bounds.max.x,
            right.transform.position.x + rightMesh.bounds.min.x, 0.001f);
        Assert.AreEqual(-0.5f, rightMesh.bounds.min.x, 0.001f);
        Assert.AreEqual(15.5f, rightMesh.bounds.max.x, 0.001f);
        var originalLayers = new List<Vector4>();
        rightMesh.GetUVs(1, originalLayers);
        var rightDistances = rightMesh.colors32;
        AssertSharedSeam(leftMesh, originalLayers, rightDistances);

        var originalUvs = rightMesh.uv;
        var originalVertices = rightMesh.vertices;
        var originalTriangles = rightMesh.triangles;
        var originalBounds = rightMesh.bounds;
        rightMesh.RecalculateBounds();
        Assert.AreEqual(originalBounds, rightMesh.bounds);
        var originalLayerCounts = new List<Vector4>();
        rightMesh.GetUVs(2, originalLayerCounts);
        Material sharedMaterial = right.GetComponent<MeshRenderer>().sharedMaterial;
        Assert.AreSame(sharedMaterial, left.GetComponent<MeshRenderer>().sharedMaterial);
        Assert.IsInstanceOf<Texture2DArray>(sharedMaterial.GetTexture("_FloorTiles"));

        _cameraObject.transform.position = new Vector3(160f, 0f, -10f);
        Invoke("Refresh");
        Assert.IsTrue(left == null && right == null && leftMesh == null && rightMesh == null);
        Assert.AreEqual(2, tracker.Map.Count());
        Assert.AreEqual(42, _entityManager.GetComponentData<ResourceNode>(resource).Amount);

        _cameraObject.transform.position = new Vector3(-0.5f, -12.5f, -10f);
        Invoke("Refresh");
        var recreated = FindDisplay(0, -1);
        Mesh rebuiltMesh = recreated.GetComponent<MeshFilter>().sharedMesh;
        CollectionAssert.AreEqual(rightDistances, rebuiltMesh.colors32);
        CollectionAssert.AreEqual(originalUvs, rebuiltMesh.uv);
        CollectionAssert.AreEqual(originalVertices, rebuiltMesh.vertices);
        CollectionAssert.AreEqual(originalTriangles, rebuiltMesh.triangles);
        Assert.AreEqual(originalBounds, rebuiltMesh.bounds);
        var rebuiltLayers = new List<Vector4>();
        rebuiltMesh.GetUVs(1, rebuiltLayers);
        CollectionAssert.AreEqual(originalLayers, rebuiltLayers);
        var rebuiltLayerCounts = new List<Vector4>();
        rebuiltMesh.GetUVs(2, rebuiltLayerCounts);
        CollectionAssert.AreEqual(originalLayerCounts, rebuiltLayerCounts);
        Assert.AreSame(sharedMaterial, recreated.GetComponent<MeshRenderer>().sharedMaterial);
        Invoke("Refresh");
        Assert.AreEqual(2, CountDisplays());
        Assert.AreSame(recreated, FindDisplay(0, -1));
    }

    private static void AssertSharedSeam(Mesh leftMesh, List<Vector4> rightLayers, Color32[] rightDistances)
    {
        var leftLayers = new List<Vector4>();
        leftMesh.GetUVs(1, leftLayers);
        var leftDistances = leftMesh.colors32;
        bool crossesBiome = false;
        for (int row = 0; row < ChunkUtility.ChunkSize; row++)
        {
            int right = row * ChunkUtility.ChunkSize * 4;
            int left = right + (ChunkUtility.ChunkSize - 1) * 4;
            // 왼쪽 셀의 우하/우상과 오른쪽 셀의 좌하/좌상이 같은 월드 꼭짓점이다.
            for (int vertex = 0; vertex < 4; vertex++)
            {
                Assert.AreEqual(leftLayers[left + vertex].y, rightLayers[right + vertex].x);
                Assert.AreEqual(leftLayers[left + vertex].z, rightLayers[right + vertex].w);
                Assert.AreEqual(rightDistances[right], rightDistances[right + vertex]);
                Assert.AreEqual(leftDistances[left + vertex].g, rightDistances[right + vertex].r);
                Assert.AreEqual(leftDistances[left + vertex].b, rightDistances[right + vertex].a);
            }
            if (rightLayers[right].x != rightLayers[right].w)
            {
                crossesBiome = true;
                Assert.AreNotEqual(rightDistances[right].r, rightDistances[right].a);
            }
        }
        Assert.IsTrue(crossesBiome, "바이옴이 바뀌는 공유 변이 검사 대상에 포함되어야 합니다.");
    }

    [TestCase(BuiltInBiomeIds.Grass, 0)]
    [TestCase(BuiltInBiomeIds.Sand, 3)]
    [TestCase(BuiltInBiomeIds.RedDirt, 6)]
    public void BiomeInterior_UsesRegisteredTextureArrayLayers(int biomeId, int firstLayer)
    {
        var settings = _entityManager.GetComponentData<FloorGenerationSettings>(_config);
        settings.CornerTiles = default;
        _entityManager.SetComponentData(_config, settings);
        const int localCell = ChunkUtility.ChunkSize / 2;
        int2 chunk = FindBiomeInteriorChunk(biomeId, settings, localCell);
        int2 cell = chunk * ChunkUtility.ChunkSize + localCell;
        _entityManager.GetComponentData<GeneratedChunkTracker>(_tracker).Map.Add(chunk);
        _cameraObject.transform.position = new Vector3(cell.x, cell.y, -10f);
        Invoke("Refresh");

        var display = FindDisplay(chunk.x, chunk.y);
        Assert.IsNotNull(display);
        Mesh mesh = display.GetComponent<MeshFilter>().sharedMesh;
        var expected = new Vector4(firstLayer, firstLayer, firstLayer, firstLayer);
        foreach (Vector4 corners in CellLayers(mesh, localCell, localCell))
        {
            Assert.AreEqual(expected, corners);
        }
        var counts = new List<Vector4>();
        mesh.GetUVs(2, counts);
        Assert.AreEqual(new Vector4(3, 3, 3, 3), counts[(localCell * ChunkUtility.ChunkSize + localCell) * 4]);
        Material material = display.GetComponent<MeshRenderer>().sharedMaterial;
        var textures = (Texture2DArray)material.GetTexture("_FloorTiles");
        Assert.AreEqual(9, textures.depth);
        Assert.AreEqual(new Vector4(0, 3, 6, -1), material.GetVector("_DetailLayers"));
        foreach (string property in new[] { "_GrasslandDetail", "_OchreDetail", "_RedMesaDetail" })
        {
            var detail = material.GetTexture(property);
            Assert.IsNotNull(detail);
            Assert.Greater(detail.mipmapCount, 1);
        }
    }

    private int2 FindBiomeInteriorChunk(int biomeId, in FloorGenerationSettings settings, int localCell)
    {
        uint seed = _entityManager.GetComponentData<ResourceGenerationSettings>(_config).WorldSeed;
        var biomes = _entityManager.GetBuffer<FloorBiomeElement>(_config, true);
        for (int y = -12; y <= 12; y++)
        {
            for (int x = -12; x <= 12; x++)
            {
                var chunk = new int2(x, y);
                float2 corner = (float2)(chunk * ChunkUtility.ChunkSize + localCell) - 0.5f;
                if (biomes[FloorBiomeSampler.SampleRegionBiome(seed, settings, biomes, corner)].Id == biomeId &&
                    biomes[FloorBiomeSampler.SampleRegionBiome(seed, settings, biomes, corner + new float2(1, 0))].Id == biomeId &&
                    biomes[FloorBiomeSampler.SampleRegionBiome(seed, settings, biomes, corner + new float2(0, 1))].Id == biomeId &&
                    biomes[FloorBiomeSampler.SampleRegionBiome(seed, settings, biomes, corner + new float2(1, 1))].Id == biomeId)
                {
                    return chunk;
                }
            }
        }
        Assert.Fail($"No interior cell found for biome {biomeId}.");
        return default;
    }

    private static List<Vector4> CellLayers(Mesh mesh, int x, int y)
    {
        var layers = new List<Vector4>();
        mesh.GetUVs(1, layers);
        return layers.GetRange((y * ChunkUtility.ChunkSize + x) * 4, 4);
    }

    [Test]
    public void WorldReplacementAndDisable_ReleaseOwnedMeshesAndMaterials()
    {
        _entityManager.GetComponentData<GeneratedChunkTracker>(_tracker).Map.Add(int2.zero);
        Invoke("Refresh");
        var first = FindDisplay(0, 0);
        var firstMesh = first.GetComponent<MeshFilter>().sharedMesh;
        var firstMaterial = first.GetComponent<MeshRenderer>().sharedMaterial;
        var firstTextures = firstMaterial.GetTexture("_FloorTiles");
        var firstIntervals = firstMaterial.GetTexture("_VariantIntervals");
        using var replacement = new World("Floor Replacement Test");
        World.DefaultGameObjectInjectionWorld = replacement;
        Invoke("Refresh");
        Assert.IsTrue(first == null && firstMesh == null && firstMaterial == null);
        Assert.IsTrue(firstTextures == null && firstIntervals == null);
        Assert.AreEqual(0, CountDisplays());

        PublishDefault(replacement.EntityManager);
        Entity tracker = CreateTracker(replacement);
        replacement.EntityManager.GetComponentData<GeneratedChunkTracker>(tracker).Map.Add(int2.zero);
        Invoke("Refresh");
        var next = FindDisplay(0, 0);
        var nextMesh = next.GetComponent<MeshFilter>().sharedMesh;
        var nextMaterial = next.GetComponent<MeshRenderer>().sharedMaterial;
        Invoke("OnDisable");
        Assert.IsTrue(next == null && nextMesh == null && nextMaterial == null);
        Assert.IsTrue(_template != null);
        Assert.AreEqual(1, replacement.EntityManager.GetComponentData<GeneratedChunkTracker>(tracker).Map.Count());
    }

    [Test]
    public void MissingSpriteAfterPublication_LeavesNoPartialDisplayAndReportsOnce()
    {
        var variants = _entityManager.GetBuffer<FloorVariantElement>(_config);
        int firstLayer = _entityManager.GetBuffer<FloorBiomeElement>(_config)[0].VariantStart;
        var missing = variants[firstLayer];
        missing.SpriteResourcePath = "Sprites/Floor/DoesNotExist";
        variants[firstLayer] = missing;
        _entityManager.GetComponentData<GeneratedChunkTracker>(_tracker).Map.Add(int2.zero);
        LogAssert.Expect(LogType.Error, "바닥 Sprite를 찾을 수 없습니다 (Sprites/Floor/DoesNotExist).");
        Invoke("Refresh");
        Invoke("Refresh");
        Assert.AreEqual(0, CountDisplays());
        Assert.IsTrue(_template != null);
        Assert.AreEqual(1, _entityManager.GetComponentData<GeneratedChunkTracker>(_tracker).Map.Count());
    }

    private static Entity PublishDefault(EntityManager manager)
    {
        Assert.AreNotEqual(Entity.Null, ItemConfigInitSystem.InitializeItemRegistry(manager));
        FluidConfigLoader.LoadAndPublish(manager);
        Assert.IsTrue(WorldGenerationConfigLoader.TryLoadConfigFromResources(
            WorldGenerationConfigLoader.DefaultResourcePath, out var config,
            ItemConfigInitSystem.ReadRegisteredItemIds(manager)));
        return WorldGenerationConfigLoader.PublishConfig(manager, config);
    }

    private static Entity CreateTracker(World world)
    {
        world.GetOrCreateSystem<ChunkLoadCommandSystem>();
        using var query = world.EntityManager.CreateEntityQuery(typeof(GeneratedChunkTracker));
        return query.GetSingletonEntity();
    }

    private static GameObject FindDisplay(int x, int y) => GameObject.Find($"Floor Chunk ({x}, {y})");

    private static int CountDisplays()
    {
        int count = 0;
        foreach (var filter in Resources.FindObjectsOfTypeAll<MeshFilter>())
        {
            if (!filter.gameObject.scene.IsValid())
            {
                continue;
            }
            Mesh mesh = filter.sharedMesh;
            if (mesh == null)
            {
                continue;
            }
            if (mesh.name == "Floor Chunk Mesh")
            {
                count++;
            }
        }
        return count;
    }

    private void Invoke(string method) => typeof(FloorChunkRenderController).GetMethod(method, PrivateInstance).Invoke(_renderer, null);
}
