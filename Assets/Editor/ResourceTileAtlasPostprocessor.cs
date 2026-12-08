using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using static ResourceTileAtlasLayout;

/// <summary>개별 자원 타일을 원본으로 읽어 정해진 순서의 RGBA 아틀라스를 에디터에서 생성한다.</summary>
internal sealed class ResourceTileAtlasPostprocessor : AssetPostprocessor
{
    private const string ResourceDirectory = "Assets/Resources/Sprites/Resource";
    private const string SourceDirectory = ResourceDirectory + "/Tiles";
    private const string AtlasDirectory = ResourceDirectory + "/Atlases";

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
        var atlasPixels = new Color32[AtlasSize * AtlasSize];
        var source = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        try
        {
            for (int row = 0; row < TilesPerSide; row++)
            {
                for (int column = 0; column < TilesPerSide; column++)
                {
                    string inputPath = $"{inputDirectory}/{TilePaths[row, column]}";
                    CopyPaddedTile(ReadTile(source, inputPath), atlasPixels, row, column);
                }
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(source);
        }

        WriteTexture(outputPath, AtlasSize, atlasPixels);
    }

    private static Color32[] ReadTile(Texture2D texture, string inputPath)
    {
        if (!texture.LoadImage(File.ReadAllBytes(inputPath)))
        {
            throw new InvalidDataException($"PNG를 읽을 수 없습니다. {inputPath}");
        }
        if (texture.width != TileSize || texture.height != TileSize)
        {
            throw new InvalidDataException($"타일 크기는 {TileSize}×{TileSize}여야 합니다. {inputPath}");
        }
        return texture.GetPixels32();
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

    private static void CopyPaddedTile(Color32[] tilePixels, Color32[] atlasPixels, int row, int column)
    {
        int atlasX = column * TileStride;
        int atlasY = (TilesPerSide - 1 - row) * TileStride;
        for (int y = 0; y < TileStride; y++)
        {
            int sourceRow = Mathf.Clamp(y - Padding, 0, TileSize - 1) * TileSize;
            int atlasRow = (atlasY + y) * AtlasSize;
            for (int x = 0; x < TileStride; x++)
            {
                int sourceX = Mathf.Clamp(x - Padding, 0, TileSize - 1);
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
