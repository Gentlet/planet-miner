using System.IO;
using UnityEngine;
using static ResourceTileAtlasLayout;

public static class SessionBAtlasBuilder
{
    public static string Build()
    {
        const string root = "ModSystemResults/";
        var sheet = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        var tile = new Texture2D(ConnectedTileSize, ConnectedTileSize, TextureFormat.RGBA32, false);
        var atlas = new Texture2D(ConnectedAtlasSize, ConnectedAtlasSize, TextureFormat.RGBA32, false);
        try
        {
            if (!sheet.LoadImage(File.ReadAllBytes(root + "Art/Minerals-source.png")) ||
                sheet.width != sheet.height || sheet.width < ConnectedTileSize * 2)
            {
                throw new InvalidDataException("4분할 광물 원화가 필요합니다.");
            }
            int size = sheet.width / 2;
            string[] names = { "quartz", "shale", "amber", "brine" };
            for (int i = 0; i < names.Length; i++)
            {
                // 중앙 경계와 주변 몇 픽셀을 제외한다. 연결 마스크와 패딩은 기본 자원과 동일하게 생성한다.
                int left = (i % 2) * size + 9;
                int bottom = (1 - i / 2) * size + 9;
                float scale = (size - 18f) / ConnectedTileSize;
                for (int y = 0; y < tile.height; y++)
                {
                    for (int x = 0; x < tile.width; x++)
                    {
                        Color pixel = Color.clear;
                        for (int u = 0; u < 4; u++)
                        {
                            for (int v = 0; v < 4; v++)
                            {
                                pixel += sheet.GetPixelBilinear((left + (x + (u + .5f) / 4) * scale) / sheet.width,
                                    (bottom + (y + (v + .5f) / 4) * scale) / sheet.height);
                            }
                        }
                        tile.SetPixel(x, y, pixel / 16);
                    }
                }
                tile.Apply(false);
                File.WriteAllBytes(root + "Art/" + names[i] + "-surface.png", tile.EncodeToPNG());
                atlas.SetPixels32(ResourceTileAtlasPostprocessor.BuildConnectedAtlas(tile));
                atlas.Apply(false);
                File.WriteAllBytes(root + "Release/sounding/" + names[i] + "_seam.png", atlas.EncodeToPNG());
            }
            return $"생성한 자원 {names.Length}종 / {ConnectedAtlasSize} × {ConnectedAtlasSize}";
        }
        finally
        {
            Object.DestroyImmediate(sheet);
            Object.DestroyImmediate(tile);
            Object.DestroyImmediate(atlas);
        }
    }
}
