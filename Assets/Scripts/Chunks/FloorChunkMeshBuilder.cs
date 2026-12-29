using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// 생성 완료 청크의 월드 꼭짓점 바이옴을 로컬 격자 메시에 담는다.
/// 컨트롤러가 청크 메시를 먼저 해제한 뒤, 빌더가 공유 머티리얼과 텍스처 배열을 정리한다.
/// </summary>
internal sealed class FloorChunkMeshBuilder : IDisposable
{
    private const int CornersPerSide = ChunkUtility.ChunkSize + 1;
    private const int VerticesPerChunk = ChunkUtility.ChunkSize * ChunkUtility.ChunkSize * 4;
    private const float LocalCenter = (ChunkUtility.ChunkSize - 1) * 0.5f;
    private static readonly Bounds LocalMeshBounds = new Bounds(new Vector3(LocalCenter, LocalCenter, 0f),
        new Vector3(ChunkUtility.ChunkSize, ChunkUtility.ChunkSize, 0f));

    private readonly List<Vector3> _vertices = new(VerticesPerChunk);
    private readonly List<Vector2> _cellUvs = new(VerticesPerChunk);
    private readonly List<Vector4> _firstLayers = new(VerticesPerChunk);
    private readonly List<Vector4> _layerCounts = new(VerticesPerChunk);
    private readonly List<Color32> _cellCornerDistances = new(VerticesPerChunk);
    private readonly List<int> _triangles = new(VerticesPerChunk / 4 * 6);
    private readonly int[] _cornerBiomes = new int[CornersPerSide * CornersPerSide];
    private readonly byte[] _cornerDistances = new byte[CornersPerSide * CornersPerSide];
    private readonly FloorBiomeTextures _textures = new();

    public FloorChunkMeshBuilder()
    {
        // 청크별 위치는 표시 객체의 Transform이 맡으므로 로컬 격자와 셀 UV는 빌더에서 한 번 만든다.
        for (int y = 0; y < ChunkUtility.ChunkSize; y++)
        {
            for (int x = 0; x < ChunkUtility.ChunkSize; x++)
            {
                AppendCellGeometry(x, y);
            }
        }
    }

    public Material Material => _textures.Material;

    public bool TryPrepare(Material template, uint seed, DynamicBuffer<FloorBiomeElement> biomes,
        DynamicBuffer<FloorVariantElement> variants, out string error, PackVisuals visuals = null) =>
        _textures.TryPrepare(template, seed, biomes, variants, out error, visuals);

    public Mesh Build(int2 minimumCell, uint seed, in FloorGenerationSettings settings,
        in DynamicBuffer<FloorBiomeElement> biomes)
    {
        _firstLayers.Clear();
        _layerCounts.Clear();
        _cellCornerDistances.Clear();
        SampleCornerBiomes(minimumCell, seed, settings, biomes);

        // 고정 정점과 같은 셀 순서로 레이어와 경계 거리를 채운다.
        for (int y = 0; y < ChunkUtility.ChunkSize; y++)
        {
            for (int x = 0; x < ChunkUtility.ChunkSize; x++)
            {
                AppendCellBiomeData(x, y);
            }
        }

        var mesh = new Mesh { name = "Floor Chunk Mesh", hideFlags = HideFlags.DontSave };
        try
        {
            mesh.SetVertices(_vertices);
            mesh.SetUVs(0, _cellUvs);
            mesh.SetUVs(1, _firstLayers);
            mesh.SetUVs(2, _layerCounts);
            mesh.SetColors(_cellCornerDistances);
            mesh.SetTriangles(_triangles, 0, calculateBounds: false);
            mesh.bounds = LocalMeshBounds;
            return mesh;
        }
        catch
        {
            UnityObjectLifecycleUtility.DestroyOwned(mesh);
            throw;
        }
    }

    private void SampleCornerBiomes(int2 minimumCell, uint seed, in FloorGenerationSettings settings,
        in DynamicBuffer<FloorBiomeElement> biomes)
    {
        int2 previousRegion = default;
        int previousBiome = default;
        bool hasPreviousRegion = false;
        for (int y = 0; y < CornersPerSide; y++)
        {
            for (int x = 0; x < CornersPerSide; x++)
            {
                int2 region = FloorBiomeSampler.SampleCornerRegion(seed, settings, minimumCell, x, y, out float distance);
                // 같은 청크 빌드에서 시드와 설정이 고정되므로 연속한 같은 영역의 선택을 재사용한다.
                if (!hasPreviousRegion || !region.Equals(previousRegion))
                {
                    previousRegion = region;
                    previousBiome = FloorBiomeSampler.SelectBiomeIndex(seed, biomes, region, settings.GeneratorVersion);
                    hasPreviousRegion = true;
                }
                int corner = y * CornersPerSide + x;
                _cornerBiomes[corner] = previousBiome;
                // 영역 경계에서 한 셀 이내의 거리만 셰이더의 혼합 비율에 사용한다.
                _cornerDistances[corner] = (byte)math.round(math.saturate(distance) * byte.MaxValue);
            }
        }
    }

    private void AppendCellGeometry(int x, int y)
    {
        int firstVertex = _vertices.Count;
        _vertices.Add(new Vector3(x - 0.5f, y - 0.5f, 0f));
        _vertices.Add(new Vector3(x + 0.5f, y - 0.5f, 0f));
        _vertices.Add(new Vector3(x + 0.5f, y + 0.5f, 0f));
        _vertices.Add(new Vector3(x - 0.5f, y + 0.5f, 0f));
        _cellUvs.Add(Vector2.zero);
        _cellUvs.Add(Vector2.right);
        _cellUvs.Add(Vector2.one);
        _cellUvs.Add(Vector2.up);
        _triangles.Add(firstVertex);
        _triangles.Add(firstVertex + 2);
        _triangles.Add(firstVertex + 1);
        _triangles.Add(firstVertex);
        _triangles.Add(firstVertex + 3);
        _triangles.Add(firstVertex + 2);
    }

    private void AppendCellBiomeData(int x, int y)
    {
        int bottomLeft = y * CornersPerSide + x;
        int topLeft = bottomLeft + CornersPerSide;
        var lowerLeft = _textures.GetLayers(_cornerBiomes[bottomLeft]);
        var lowerRight = _textures.GetLayers(_cornerBiomes[bottomLeft + 1]);
        var upperRight = _textures.GetLayers(_cornerBiomes[topLeft + 1]);
        var upperLeft = _textures.GetLayers(_cornerBiomes[topLeft]);
        var firstLayers = new Vector4(lowerLeft.FirstLayer, lowerRight.FirstLayer, upperRight.FirstLayer,
            upperLeft.FirstLayer);
        var layerCounts = new Vector4(lowerLeft.LayerCount, lowerRight.LayerCount, upperRight.LayerCount,
            upperLeft.LayerCount);

        // COLOR의 RGBA도 레이어와 같은 좌하/우하/우상/좌상 순서다. 두 삼각형이 같은 네 값을 읽는다.
        var distances = new Color32(_cornerDistances[bottomLeft], _cornerDistances[bottomLeft + 1],
            _cornerDistances[topLeft + 1], _cornerDistances[topLeft]);
        for (int vertex = 0; vertex < 4; vertex++)
        {
            _firstLayers.Add(firstLayers);
            _layerCounts.Add(layerCounts);
            _cellCornerDistances.Add(distances);
        }
    }

    public void Dispose() => _textures.Dispose();
}
