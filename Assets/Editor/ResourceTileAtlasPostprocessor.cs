using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using static ResourceTileAtlasLayout;

/// <summary>개별 자원 타일 또는 연속 표면 원본에서 정해진 순서의 RGBA 아틀라스를 생성한다.</summary>
internal sealed class ResourceTileAtlasPostprocessor : AssetPostprocessor
{
    private const string ResourceDirectory = "Assets/Resources/Sprites/Resource";
    private const string SourceDirectory = ResourceDirectory + "/Tiles";
    private const string AtlasDirectory = ResourceDirectory + "/Atlases";
    private const string ConnectedSurfaceFile = "Surface.png";

    // 위에서 아래로 읽는다. 방향 이름은 광맥에서 열린 쪽이며 각 방향 행은 시계 방향이다.
    private static readonly string[,] TilePaths =
    {
        { "Center/center-1.png", "Center/center-2.png", "Center/center-3.png", "Center/center-4.png" },
        { "Edge/edge-n.png", "Edge/edge-e.png", "Edge/edge-s.png", "Edge/edge-w.png" },
        { "InnerCorner/inner-corner-ne.png", "InnerCorner/inner-corner-se.png", "InnerCorner/inner-corner-sw.png", "InnerCorner/inner-corner-nw.png" },
        { "OuterCorner/outer-corner-ne.png", "OuterCorner/outer-corner-se.png", "OuterCorner/outer-corner-sw.png", "OuterCorner/outer-corner-nw.png" }
    };

    private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets,
        string[] movedAssets, string[] movedFromAssetPaths, bool didDomainReload)
    {
        // 산출물의 재임포트는 원본 경로에 해당하지 않으므로 다시 생성을 시작하지 않는다.
        string[][] changes = { importedAssets, deletedAssets, movedAssets, movedFromAssetPaths };
        if (!AssetDatabase.IsValidFolder(SourceDirectory))
        {
            return;
        }
        if (!didDomainReload && !AffectsPath(SourceDirectory, changes))
        {
            return;
        }
        foreach (string inputDirectory in AssetDatabase.GetSubFolders(SourceDirectory))
        {
            if (!didDomainReload && !AffectsPath(inputDirectory, changes))
            {
                continue;
            }

            string resource = Path.GetFileName(inputDirectory);
            try
            {
                RebuildAtlas(inputDirectory, $"{AtlasDirectory}/{resource}.png");
            }
            catch (Exception exception)
            {
                Debug.LogError($"[자원 타일 아틀라스] {resource} 생성 실패. {exception.Message}");
            }
        }

    }

    private void OnPreprocessTexture()
    {
        string filename = Path.GetFileName(assetPath);
        if (assetPath != $"{AtlasDirectory}/{filename}" || !filename.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var importer = (TextureImporter)assetImporter;
        importer.textureType = TextureImporterType.Default;
        importer.npotScale = TextureImporterNPOTScale.None;
        importer.maxTextureSize = 1024;
        importer.sRGBTexture = true;
        importer.alphaSource = TextureImporterAlphaSource.FromInput;
        importer.alphaIsTransparency = true;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.filterMode = FilterMode.Bilinear;
        importer.wrapMode = TextureWrapMode.Clamp;
        // 낮은 밉 레벨에서 이웃 타일이 섞이지 않게 한다.
        importer.mipmapEnabled = false;
    }

    private static bool AffectsPath(string inputPath, string[][] changes)
    {
        foreach (string[] paths in changes)
        {
            foreach (string path in paths)
            {
                if (path == inputPath || path.StartsWith(inputPath + "/", StringComparison.Ordinal) ||
                    inputPath.StartsWith(path + "/", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static void RebuildAtlas(string inputDirectory, string outputPath)
    {
        var source = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        try
        {
            string surfacePath = $"{inputDirectory}/{ConnectedSurfaceFile}";
            if (File.Exists(surfacePath))
            {
                LoadTile(source, surfacePath);
                WriteTexture(outputPath, ConnectedAtlasSize, BuildConnectedAtlas(source));
                return;
            }

            var atlasPixels = new Color32[AtlasSize * AtlasSize];
            for (int row = 0; row < TilesPerSide; row++)
            {
                for (int column = 0; column < TilesPerSide; column++)
                {
                    string inputPath = $"{inputDirectory}/{TilePaths[row, column]}";
                    LoadTile(source, inputPath);
                    CopyPaddedTile(source.GetPixels32(), atlasPixels, row * TilesPerSide + column, usesConnectedAtlas: false);
                }
            }
            WriteTexture(outputPath, AtlasSize, atlasPixels);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(source);
        }
    }

    internal static Color32[] BuildConnectedAtlas(Texture2D source)
    {
        var atlas = new Color32[ConnectedAtlasSize * ConnectedAtlasSize];
        var surface = new Color32[ConnectedTileSize * ConnectedTileSize];
        for (int y = 0; y < ConnectedTileSize; y++)
        {
            for (int x = 0; x < ConnectedTileSize; x++)
            {
                float u = (float)x / (ConnectedTileSize - 1);
                float v = (float)y / (ConnectedTileSize - 1);
                surface[y * ConnectedTileSize + x] = SampleSeamlessSurface(source, u, v);
            }
        }

        var tile = new Color32[surface.Length];
        var generated = new bool[ResourceTileSelector.ConnectedTileCount];
        for (int mask = 0; mask <= byte.MaxValue; mask++)
        {
            var neighbors = (ResourceTileNeighbors)mask;
            int index = ResourceTileSelector.SelectConnected(neighbors);
            if (generated[index])
            {
                continue;
            }
            generated[index] = true;
            for (int y = 0; y < ConnectedTileSize; y++)
            {
                for (int x = 0; x < ConnectedTileSize; x++)
                {
                    int pixel = y * ConnectedTileSize + x;
                    float u = (float)x / (ConnectedTileSize - 1);
                    float v = (float)y / (ConnectedTileSize - 1);
                    tile[pixel] = surface[pixel];
                    tile[pixel].a = ShoreAlpha(neighbors, u, v);
                }
            }
            CopyPaddedTile(tile, atlas, index, usesConnectedAtlas: true);
        }
        return atlas;
    }

    private static Color SampleSeamlessSurface(Texture2D source, float u, float v)
    {
        const float blendWidth = 0.18f;
        // 양 끝을 같은 중앙 샘플로 섞어 모든 타일이 공유 변에서 같은 색을 읽는다.
        float blendX = Mathf.SmoothStep(1f, 0f, Mathf.Min(u, 1f - u) / blendWidth);
        float blendY = Mathf.SmoothStep(1f, 0f, Mathf.Min(v, 1f - v) / blendWidth);
        float shiftedU = Mathf.Repeat(u + 0.5f, 1f);
        float shiftedV = Mathf.Repeat(v + 0.5f, 1f);
        Color bottom = Color.Lerp(source.GetPixelBilinear(u, v), source.GetPixelBilinear(shiftedU, v), blendX);
        Color top = Color.Lerp(source.GetPixelBilinear(u, shiftedV), source.GetPixelBilinear(shiftedU, shiftedV), blendX);
        return Color.Lerp(bottom, top, blendY);
    }

    private static byte ShoreAlpha(ResourceTileNeighbors neighbors, float u, float v)
    {
        const float inset = 0.14f;
        const float radius = 0.28f;
        const float feather = 0.025f;
        bool east = u > 0.5f;
        bool north = v > 0.5f;
        float x = east ? 1f - u : u;
        float y = north ? 1f - v : v;
        bool openX = (neighbors & (east ? ResourceTileNeighbors.East : ResourceTileNeighbors.West)) == 0;
        bool openY = (neighbors & (north ? ResourceTileNeighbors.North : ResourceTileNeighbors.South)) == 0;
        float distance;
        if (openX && openY)
        {
            float dx = Mathf.Max(0f, inset + radius - x);
            float dy = Mathf.Max(0f, inset + radius - y);
            distance = radius - Mathf.Sqrt(dx * dx + dy * dy);
        }
        else if (openX || openY)
        {
            distance = (openX ? x : y) - inset;
        }
        else
        {
            ResourceTileNeighbors diagonal = north
                ? (east ? ResourceTileNeighbors.NorthEast : ResourceTileNeighbors.NorthWest)
                : (east ? ResourceTileNeighbors.SouthEast : ResourceTileNeighbors.SouthWest);
            distance = (neighbors & diagonal) != 0 ? 1f : Mathf.Sqrt(x * x + y * y) - inset;
        }
        return (byte)Mathf.RoundToInt(Mathf.Clamp01(distance / feather + 0.5f) * byte.MaxValue);
    }

    private static void LoadTile(Texture2D texture, string inputPath)
    {
        if (!texture.LoadImage(File.ReadAllBytes(inputPath)))
        {
            throw new InvalidDataException($"PNG를 읽을 수 없습니다. {inputPath}");
        }
        if (texture.width != TileSize || texture.height != TileSize)
        {
            throw new InvalidDataException($"타일 크기는 {TileSize}×{TileSize}여야 합니다. {inputPath}");
        }
    }

    private static void WriteTexture(string outputPath, int size, Color32[] pixels)
    {
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        try
        {
            texture.SetPixels32(pixels);
            WritePng(outputPath, texture.EncodeToPNG());
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(texture);
        }
    }

    private static void CopyPaddedTile(Color32[] tilePixels, Color32[] atlasPixels, int index, bool usesConnectedAtlas)
    {
        int tilesPerSide = usesConnectedAtlas ? ConnectedTilesPerSide : TilesPerSide;
        int tileSize = usesConnectedAtlas ? ConnectedTileSize : TileSize;
        int stride = tileSize + Padding * 2;
        int atlasSize = tilesPerSide * stride;
        int atlasX = index % tilesPerSide * stride;
        int atlasY = (tilesPerSide - 1 - index / tilesPerSide) * stride;
        for (int y = 0; y < stride; y++)
        {
            int sourceRow = Mathf.Clamp(y - Padding, 0, tileSize - 1) * tileSize;
            int atlasRow = (atlasY + y) * atlasSize;
            for (int x = 0; x < stride; x++)
            {
                int sourceX = Mathf.Clamp(x - Padding, 0, tileSize - 1);
                atlasPixels[atlasRow + atlasX + x] = tilePixels[sourceRow + sourceX];
            }
        }
    }

    private static void WritePng(string outputPath, byte[] png)
    {
        bool exists = File.Exists(outputPath);
        if (exists && File.ReadAllBytes(outputPath).AsSpan().SequenceEqual(png))
        {
            return;
        }

        if (!AssetDatabase.IsValidFolder(AtlasDirectory))
        {
            AssetDatabase.CreateFolder(ResourceDirectory, "Atlases");
        }

        // 쓰기가 중단되어도 기존 아틀라스와 GUID를 보존하도록 같은 볼륨에서 완성본을 교체한다.
        string temporaryPath = $"Temp/ResourceTileAtlas-{Guid.NewGuid():N}.png";
        try
        {
            File.WriteAllBytes(temporaryPath, png);
            if (exists)
            {
                File.Replace(temporaryPath, outputPath, null);
            }
            else
            {
                File.Move(temporaryPath, outputPath);
            }
        }
        finally
        {
            File.Delete(temporaryPath);
        }

        AssetDatabase.ImportAsset(outputPath, ImportAssetOptions.ForceSynchronousImport);
    }
}
