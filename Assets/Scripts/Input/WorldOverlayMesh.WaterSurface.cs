using Unity.Mathematics;
using UnityEngine;

internal sealed partial class WorldOverlayMesh
{
    private const float ShoreRadius = 0.42f;
    private const float ShoreFeather = 0.035f;
    private static readonly Color32 SurfaceColor = new(255, 255, 255, 255);
    private static readonly Color32 ShoreColor = new(255, 255, 255, 0);

    public void FillWaterCell(int2 cell, Vector2 min, Vector2 max, ResourceTileNeighbors neighbors, Rect texture)
    {
        // 홀수 셀의 UV를 축별로 반전해 이웃 셀이 공유하는 변에서 같은 텍셀을 읽는다.
        bool flipX = (cell.x & 1) != 0;
        bool flipY = (cell.y & 1) != 0;
        Vector2 uvStart = new(flipX ? texture.xMax : texture.xMin, flipY ? texture.yMax : texture.yMin);
        Vector2 uvEnd = new(flipX ? texture.xMin : texture.xMax, flipY ? texture.yMin : texture.yMax);
        if (neighbors == (ResourceTileNeighbors)byte.MaxValue)
        {
            Quad(min, new Vector2(max.x, min.y), max, new Vector2(min.x, max.y), SurfaceColor,
                new Rect(uvStart, uvEnd - uvStart));
            return;
        }

        var tile = new SurfaceTile(min, max - min, uvStart, uvEnd - uvStart);
        int center = _vertices.Count;
        AddSurfaceVertex(tile, new Vector2(0.5f, 0.5f), SurfaceColor);
        var open = ~neighbors;
        AddShoreCorner(tile, Vector2.zero, open, ResourceTileNeighbors.West, ResourceTileNeighbors.South,
            ResourceTileNeighbors.SouthWest, 2);
        AddShoreCorner(tile, Vector2.right, open, ResourceTileNeighbors.East, ResourceTileNeighbors.South,
            ResourceTileNeighbors.SouthEast, 3);
        AddShoreCorner(tile, Vector2.one, open, ResourceTileNeighbors.East, ResourceTileNeighbors.North,
            ResourceTileNeighbors.NorthEast, 0);
        AddShoreCorner(tile, Vector2.up, open, ResourceTileNeighbors.West, ResourceTileNeighbors.North,
            ResourceTileNeighbors.NorthWest, 1);

        int first = center + 1;
        for (int inner = first; inner < _vertices.Count; inner += 2)
        {
            int next = inner + 2 < _vertices.Count ? inner + 2 : first;
            AddTriangle(center, next, inner);
            AddTriangle(inner, next + 1, inner + 1);
            AddTriangle(inner, next, next + 1);
        }
    }

    private void AddShoreCorner(in SurfaceTile tile, Vector2 corner, ResourceTileNeighbors open,
        ResourceTileNeighbors sideX, ResourceTileNeighbors sideY, ResourceTileNeighbors diagonal, int quarter)
    {
        bool openX = (open & sideX) != 0;
        bool openY = (open & sideY) != 0;
        Vector2 inward = Vector2.one - corner * 2f;
        if (openX && openY)
        {
            const int quarterSteps = DiscSegments / 4;
            Vector2 arcCenter = corner + inward * ShoreRadius;
            for (int i = 0; i <= quarterSteps; i++)
            {
                Vector2 direction = DiscDirections[(quarter * quarterSteps + i) % DiscSegments];
                AddShorePair(tile, arcCenter + direction * (ShoreRadius - ShoreFeather),
                    arcCenter + direction * ShoreRadius, ShoreColor);
            }
            return;
        }

        if (!openX && !openY && (open & diagonal) != 0)
        {
            // 오목한 꼭짓점 양쪽의 연결된 셀과 같은 위치에서 알파 보간을 끝낸다.
            Vector2 xKnot = corner + new Vector2(inward.x * ShoreFeather, 0f);
            Vector2 yKnot = corner + new Vector2(0f, inward.y * ShoreFeather);
            bool fromHorizontal = (quarter & 1) != 0;
            Vector2 before = fromHorizontal ? xKnot : yKnot;
            Vector2 after = fromHorizontal ? yKnot : xKnot;
            AddShorePair(tile, before, before, SurfaceColor);
            AddShorePair(tile, corner + inward * ShoreFeather, corner, ShoreColor);
            AddShorePair(tile, after, after, SurfaceColor);
            return;
        }

        Vector2 inset = new(openX ? inward.x * ShoreFeather : 0f, openY ? inward.y * ShoreFeather : 0f);
        AddShorePair(tile, corner + inset, corner, openX || openY ? ShoreColor : SurfaceColor);
    }

    private void AddShorePair(in SurfaceTile tile, Vector2 inner, Vector2 outer, Color32 outerColor)
    {
        AddSurfaceVertex(tile, inner, SurfaceColor);
        AddSurfaceVertex(tile, outer, outerColor);
    }

    private void AddSurfaceVertex(in SurfaceTile tile, Vector2 point, Color32 color)
    {
        AddVertex(tile.Min + Vector2.Scale(tile.Size, point), color, tile.UvMin + Vector2.Scale(tile.UvSize, point));
    }

    private readonly struct SurfaceTile
    {
        public readonly Vector2 Min;
        public readonly Vector2 Size;
        public readonly Vector2 UvMin;
        public readonly Vector2 UvSize;

        public SurfaceTile(Vector2 min, Vector2 size, Vector2 uvMin, Vector2 uvSize)
        {
            Min = min;
            Size = size;
            UvMin = uvMin;
            UvSize = uvSize;
        }
    }
}
