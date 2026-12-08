using System;
using Unity.Mathematics;

[Flags]
internal enum ResourceTileNeighbors : byte
{
    North = 1 << 0,
    East = 1 << 1,
    South = 1 << 2,
    West = 1 << 3,
    NorthEast = 1 << 4,
    SouthEast = 1 << 5,
    SouthWest = 1 << 6,
    NorthWest = 1 << 7,
    Sides = North | East | South | West
}

internal interface IResourceTileCells
{
    bool Contains(int2 cell, int resourceId);
}

internal static class ResourceTileSelector
{
    public static ResourceTileNeighbors ReadNeighbors<T>(int2 cell, int resourceId, in T cells)
        where T : struct, IResourceTileCells
    {
        return Neighbor(cell, 0, 1, ResourceTileNeighbors.North, resourceId, cells) |
               Neighbor(cell, 1, 0, ResourceTileNeighbors.East, resourceId, cells) |
               Neighbor(cell, 0, -1, ResourceTileNeighbors.South, resourceId, cells) |
               Neighbor(cell, -1, 0, ResourceTileNeighbors.West, resourceId, cells) |
               Neighbor(cell, 1, 1, ResourceTileNeighbors.NorthEast, resourceId, cells) |
               Neighbor(cell, 1, -1, ResourceTileNeighbors.SouthEast, resourceId, cells) |
               Neighbor(cell, -1, -1, ResourceTileNeighbors.SouthWest, resourceId, cells) |
               Neighbor(cell, -1, 1, ResourceTileNeighbors.NorthWest, resourceId, cells);
    }

    public static int Select(ResourceTileNeighbors neighbors, uint worldSeed, int2 cell)
    {
        const int edge = ResourceTileAtlasLayout.TilesPerSide;
        const int inner = 2 * ResourceTileAtlasLayout.TilesPerSide;
        const int outer = 3 * ResourceTileAtlasLayout.TilesPerSide;
        const ResourceTileNeighbors n = ResourceTileNeighbors.North;
        const ResourceTileNeighbors e = ResourceTileNeighbors.East;
        const ResourceTileNeighbors s = ResourceTileNeighbors.South;
        const ResourceTileNeighbors w = ResourceTileNeighbors.West;

        var openSides = ~neighbors & ResourceTileNeighbors.Sides;
        if (openSides == 0)
        {
            // 한 칸에서 여러 안쪽 모서리가 열리면 아틀라스 순서의 첫 모서리를 사용한다.
            if ((neighbors & ResourceTileNeighbors.NorthEast) == 0) return inner;
            if ((neighbors & ResourceTileNeighbors.SouthEast) == 0) return inner + 1;
            if ((neighbors & ResourceTileNeighbors.SouthWest) == 0) return inner + 2;
            if ((neighbors & ResourceTileNeighbors.NorthWest) == 0) return inner + 3;
        }

        // 반대쪽 두 면은 한쪽 변으로, 열린 세 면은 열린 방향의 바깥 모서리 하나로 표현한다.
        return openSides switch
        {
            n or (n | s) => edge,
            e or (e | w) => edge + 1,
            s => edge + 2,
            w => edge + 3,
            (n | e) or (w | n | e) => outer,
            (e | s) or (n | e | s) => outer + 1,
            (s | w) or (e | s | w) => outer + 2,
            (w | n) or (s | w | n) => outer + 3,
            _ => (int)(math.hash(new uint3((uint)cell.x, (uint)cell.y, worldSeed)) % ResourceTileAtlasLayout.TilesPerSide)
        };
    }

    private static ResourceTileNeighbors Neighbor<T>(int2 cell, int offsetX, int offsetY,
        ResourceTileNeighbors direction, int resourceId, in T cells) where T : struct, IResourceTileCells
    {
        long x = (long)cell.x + offsetX;
        long y = (long)cell.y + offsetY;
        if (x < int.MinValue || x > int.MaxValue || y < int.MinValue || y > int.MaxValue)
        {
            return 0;
        }
        return cells.Contains(new int2((int)x, (int)y), resourceId) ? direction : 0;
    }
}
