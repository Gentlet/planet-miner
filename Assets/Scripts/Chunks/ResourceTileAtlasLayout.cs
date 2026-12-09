using UnityEngine;

/// <summary>자원 타일 생성과 표시가 공유하는 픽셀 배치. 행은 PNG 위쪽부터 센다.</summary>
public static class ResourceTileAtlasLayout
{
    public const int TilesPerSide = 4;
    public const int TileSize = 160;
    public const int Padding = 4;
    public const int TileStride = TileSize + Padding * 2;
    public const int AtlasSize = TilesPerSide * TileStride;
    public const int ConnectedTilesPerSide = 8;
    public const int ConnectedTileSize = 120;
    public const int ConnectedAtlasSize = ConnectedTilesPerSide * (ConnectedTileSize + Padding * 2);

    public static bool IsSupportedAtlas(int width, int height) =>
        width == height && (width == AtlasSize || width == ConnectedAtlasSize);

    public static Rect GetTileUv(int tileIndex, bool usesConnectedAtlas = false)
    {
        int tilesPerSide = usesConnectedAtlas ? ConnectedTilesPerSide : TilesPerSide;
        int tileSize = usesConnectedAtlas ? ConnectedTileSize : TileSize;
        int stride = tileSize + Padding * 2;
        int atlasSize = tilesPerSide * stride;
        int x = tileIndex % tilesPerSide * stride + Padding;
        int y = (tilesPerSide - 1 - tileIndex / tilesPerSide) * stride + Padding;
        float scale = (float)tileSize / atlasSize;
        return new Rect((float)x / atlasSize, (float)y / atlasSize, scale, scale);
    }
}
