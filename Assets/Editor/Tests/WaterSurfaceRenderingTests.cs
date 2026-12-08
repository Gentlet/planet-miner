using System.Linq;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

public class WaterSurfaceRenderingTests
{
    private const string MeshName = "Water surface test mesh";

    [TestCase(1, 0, -1)]
    [TestCase(2, -1, 0)]
    [TestCase(4, 0, 1)]
    [TestCase(8, 1, 0)]
    public void ThreeOpenSidesProduceASymmetricRoundedEnd(int connected, int endX, int endY)
    {
        var surface = CreateSurface();
        try
        {
            var mesh = RenderCell(surface, int2.zero, (ResourceTileNeighbors)connected);
            Vector2 end = new(endX, endY);
            Vector2 across = new(-endY, endX);
            float[] cap = PositionsAcross(mesh, end, across, 0.5f);
            float[] joint = PositionsAcross(mesh, end, across, -0.5f);

            Assert.That(cap.Length, Is.GreaterThanOrEqualTo(2));
            Assert.That(cap[0], Is.EqualTo(-cap[^1]).Within(0.0001f));
            Assert.That(cap[^1], Is.InRange(0.01f, 0.25f));
            Assert.That(joint[0], Is.EqualTo(-0.5f).Within(0.0001f));
            Assert.That(joint[^1], Is.EqualTo(0.5f).Within(0.0001f));
        }
        finally
        {
            surface.Dispose();
        }
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void AdjacentCellsMatchTextureAndShoreAlphaAcrossTheirEdge(bool vertical, bool interior)
    {
        var surface = CreateSurface();
        try
        {
            var cell = new int2(15, -1);
            var next = cell + (vertical ? new int2(0, 1) : new int2(1, 0));
            var full = (ResourceTileNeighbors)byte.MaxValue;
            var firstMesh = RenderCell(surface, cell, interior ? full : full & ~ResourceTileNeighbors.NorthEast);
            float edge = (vertical ? cell.y : cell.x) + 0.5f;
            var first = ReadEdge(firstMesh, vertical, edge);
            var openAtSharedCorner = vertical ? ResourceTileNeighbors.East : ResourceTileNeighbors.North;
            var openAwayFromJoint = vertical ? ResourceTileNeighbors.North : ResourceTileNeighbors.East;
            var nextMesh = RenderCell(surface, next, full & ~(interior ? openAwayFromJoint : openAtSharedCorner));
            var second = ReadEdge(nextMesh, vertical, edge);

            Assert.That(first.Length, Is.EqualTo(interior ? 2 : 3));
            Assert.That(second.Length, Is.EqualTo(first.Length));
            Assert.That(first[^1].Alpha, Is.EqualTo(interior ? 255 : 0));
            for (int i = 0; i < first.Length; i++)
            {
                Assert.That(first[i].Position, Is.EqualTo(second[i].Position).Within(0.0001f));
                Assert.That(first[i].Uv.x, Is.EqualTo(second[i].Uv.x).Within(0.0001f));
                Assert.That(first[i].Uv.y, Is.EqualTo(second[i].Uv.y).Within(0.0001f));
                Assert.That(first[i].Alpha, Is.EqualTo(second[i].Alpha));
            }
        }
        finally
        {
            surface.Dispose();
        }
    }

    private static WorldOverlayMesh CreateSurface()
    {
        Shader shader = Shader.Find("Sprites/Default");
        Assert.IsNotNull(shader);
        return new WorldOverlayMesh(shader, MeshName, -1000, Texture2D.whiteTexture);
    }

    private static Mesh RenderCell(WorldOverlayMesh surface, int2 cell, ResourceTileNeighbors neighbors)
    {
        WorldOverlayMesh.GetCellBounds(cell.x, cell.y, cell.x, cell.y, out var min, out var max);
        surface.Begin();
        surface.FillWaterCell(cell, min, max, neighbors, ResourceTileAtlasLayout.GetTileUv(0, 0));
        surface.Publish();
        return GameObject.Find(MeshName).GetComponent<MeshFilter>().sharedMesh;
    }

    private static float[] PositionsAcross(Mesh mesh, Vector2 direction, Vector2 across, float distance) =>
        mesh.vertices.Where(p => Mathf.Abs(Vector2.Dot(p, direction) - distance) < 0.0001f)
            .Select(p => Vector2.Dot(p, across)).OrderBy(p => p).ToArray();

    private static (float Position, Vector2 Uv, byte Alpha)[] ReadEdge(Mesh mesh, bool vertical, float edge)
    {
        var uv = mesh.uv;
        var colors = mesh.colors32;
        return mesh.vertices.Select((p, i) => (Point: p, Uv: uv[i], Alpha: colors[i].a))
            .Where(p => Mathf.Abs((vertical ? p.Point.y : p.Point.x) - edge) < 0.0001f)
            .Select(p => (Position: vertical ? p.Point.x : p.Point.y, p.Uv, p.Alpha))
            .Distinct().OrderBy(p => p.Position).ToArray();
    }
}
