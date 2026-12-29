using System;
using Unity.Mathematics;

// Burst에서 셰이더의 float 속성으로 변환할 때 북서쪽 비트도 양수로 유지한다.
[Flags]
internal enum ResourceTileNeighbors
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
    public const int ConnectedTileCount = 47;

    // 연결형 타일과 물가 렌더러는 8방향을 읽는다. 그 외에는 네 면이 모두 닫힐 때만 대각선이 필요하다.
    public static ResourceTileNeighbors ReadTileNeighbors<T>(int2 cell, int resourceId, bool readAllCorners, in T cells)
        where T : struct, IResourceTileCells
    {
        var neighbors = Neighbor(cell, 0, 1, ResourceTileNeighbors.North, resourceId, cells) |
                        Neighbor(cell, 1, 0, ResourceTileNeighbors.East, resourceId, cells) |
                        Neighbor(cell, 0, -1, ResourceTileNeighbors.South, resourceId, cells) |
                        Neighbor(cell, -1, 0, ResourceTileNeighbors.West, resourceId, cells);
        if (!readAllCorners && neighbors != ResourceTileNeighbors.Sides)
        {
            return neighbors;
        }

        // 물가는 열린 면 너머의 대각선도 알아야 세 셀이 공유한 꼭짓점을 같은 쪽으로 옮긴다.
        // 연결 아틀라스 칸을 고를 때는 SelectConnected에서 양쪽 면이 이어진 대각선만 남긴다.
        neighbors |= Neighbor(cell, 1, 1, ResourceTileNeighbors.NorthEast, resourceId, cells);
        neighbors |= Neighbor(cell, 1, -1, ResourceTileNeighbors.SouthEast, resourceId, cells);
        neighbors |= Neighbor(cell, -1, -1, ResourceTileNeighbors.SouthWest, resourceId, cells);
        neighbors |= Neighbor(cell, -1, 1, ResourceTileNeighbors.NorthWest, resourceId, cells);
        return neighbors;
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

    public static int SelectConnected(ResourceTileNeighbors neighbors)
    {
        int sides = (int)(neighbors & ResourceTileNeighbors.Sides);
        int supportedCorners = GetSupportedCornerMask(sides);
        int corners = (int)neighbors >> 4;
        // 상하좌우 마스크별 시작 칸. 연결된 두 변 사이에서만 대각선 유무로 칸을 나눈다.
        int tile = sides switch
        {
            0 => 0,
            1 => 1,
            2 => 2,
            3 => 3,
            4 => 5,
            5 => 6,
            6 => 7,
            7 => 9,
            8 => 13,
            9 => 14,
            10 => 16,
            11 => 17,
            12 => 21,
            13 => 23,
            14 => 27,
            _ => 31
        };
        int cornerWeight = 1;
        for (int bit = 1; bit <= 8; bit <<= 1)
        {
            if ((supportedCorners & bit) == 0)
            {
                continue;
            }
            if ((corners & bit) != 0)
            {
                tile += cornerWeight;
            }
            cornerWeight <<= 1;
        }

        // 완전히 둘러싸인 표면을 기본 머티리얼의 첫 칸에 둔다.
        return (tile + 1) % ConnectedTileCount;
    }

    private static int GetSupportedCornerMask(int sides) => sides & ((sides >> 1) | (sides << 3));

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
