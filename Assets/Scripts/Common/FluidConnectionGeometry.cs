using System.Collections.Generic;
using Unity.Mathematics;

internal static class FluidConnectionGeometry
{
    internal static IEnumerable<(int2 Cell, DirectionEnum Face)> EnumerateOuterFaces(int2 origin, int2 size)
    {
        int2 outer = origin + (size - 1);
        for (int x = 0; x < size.x; x++)
        {
            yield return (new int2(origin.x + x, outer.y), DirectionEnum.Up);
            yield return (new int2(origin.x + x, origin.y), DirectionEnum.Down);
        }
        for (int y = 0; y < size.y; y++)
        {
            yield return (new int2(outer.x, origin.y + y), DirectionEnum.Right);
            yield return (new int2(origin.x, origin.y + y), DirectionEnum.Left);
        }
    }

    internal static DirectionEnum OppositeFace(DirectionEnum face)
    {
        return (DirectionEnum)(((int)face + (int)DirectionEnum.Down) & 3);
    }

    internal static bool TryGetAdjacentCell(int2 cell, DirectionEnum face, out int2 adjacent)
    {
        int2 offset = face.ToInt2();
        long x = (long)cell.x + offset.x;
        long y = (long)cell.y + offset.y;
        if (x < int.MinValue || x > int.MaxValue || y < int.MinValue || y > int.MaxValue)
        {
            adjacent = default;
            return false;
        }
        adjacent = new int2((int)x, (int)y);
        return true;
    }
}
