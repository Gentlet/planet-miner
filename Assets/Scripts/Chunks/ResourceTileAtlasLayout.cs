using UnityEngine;

/// <summary>자원 타일 생성과 표시가 공유하는 4×4 픽셀 배치. 행은 PNG 위쪽부터 센다.</summary>
public static class ResourceTileAtlasLayout
{
    public const int TilesPerSide = 4;
    public const int TileSize = 160;
    public const int Padding = 4;
    public const int TileStride = TileSize + Padding * 2;
    public const int AtlasSize = TilesPerSide * TileStride;

    public static Rect GetTileUv(int tileIndex) => GetTileUv(tileIndex / TilesPerSide, tileIndex % TilesPerSide);

    public static Rect GetTileUv(int row, int column)
    {
        int x = column * TileStride + Padding;
        int y = (TilesPerSide - 1 - row) * TileStride + Padding;
        float scale = (float)TileSize / AtlasSize;
        return new Rect((float)x / AtlasSize, (float)y / AtlasSize, scale, scale);
    }
}
