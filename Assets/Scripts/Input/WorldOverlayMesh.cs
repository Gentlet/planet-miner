using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>월드 오버레이의 면과 선을 한 메시로 그리며 자신이 생성한 렌더 리소스를 회수한다.</summary>
internal sealed partial class WorldOverlayMesh
{
    private const float Depth = -0.16f;
    private const int DiscSegments = 32;
    private const float DiscInnerRadiusRatio = 0.965f;
    private static readonly Vector2[] DiscDirections = CreateDiscDirections();
    private readonly List<Vector3> _vertices = new();
    private readonly List<Color32> _colors = new();
    private readonly List<Vector2> _textureCoordinates;
    private readonly List<int> _indices = new();
    private readonly GameObject _root;
    private readonly Mesh _mesh;
    private readonly Material _material;
    private readonly MeshRenderer _renderer;

    public WorldOverlayMesh(Shader shader, string name, int sortingOrder, Texture2D texture = null)
    {
        _root = new GameObject(name) { hideFlags = HideFlags.DontSave, layer = 2 };
        _mesh = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
        _mesh.MarkDynamic();
        _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        if (texture != null)
        {
            _material.mainTexture = texture;
            _textureCoordinates = new List<Vector2>();
        }
        _root.AddComponent<MeshFilter>().sharedMesh = _mesh;
        _renderer = _root.AddComponent<MeshRenderer>();
        _renderer.sharedMaterial = _material;
        _renderer.sortingOrder = sortingOrder;
        _renderer.shadowCastingMode = ShadowCastingMode.Off;
        _renderer.receiveShadows = false;
        _renderer.enabled = false;
    }

    public static void GetCellBounds(long minX, long minY, long maxX, long maxY, out Vector2 min, out Vector2 max)
    {
        min = new Vector2(minX - 0.5f, minY - 0.5f);
        max = new Vector2(maxX + 0.5f, maxY + 0.5f);
    }

    public static bool IsVisible(Plane[] frustum, Vector2 min, Vector2 max)
    {
        Vector2 center = (min + max) * 0.5f;
        Vector2 size = max - min;
        return GeometryUtility.TestPlanesAABB(frustum,
            new Bounds(new Vector3(center.x, center.y, Depth), new Vector3(size.x, size.y, 0.1f)));
    }

    public void Begin()
    {
        _vertices.Clear();
        _colors.Clear();
        _textureCoordinates?.Clear();
        _indices.Clear();
    }

    public void Fill(Vector2 min, Vector2 max, Color color)
    {
        Quad(min, new Vector2(max.x, min.y), max, new Vector2(min.x, max.y), color, new Rect(0, 0, 1, 1));
    }

    public void FillDisc(Vector2 center, float radius, Color32 color, Rect uv)
    {
        int centerIndex = _vertices.Count;
        Color32 edge = color;
        edge.a = 0;
        AddVertex(center, color, uv.center);
        for (int i = 0; i < DiscSegments; i++)
        {
            Vector2 direction = DiscDirections[i];
            Vector2 offset = direction * radius;
            Vector2 uvOffset = Vector2.Scale(direction, uv.size) * 0.5f;
            AddVertex(center + offset * DiscInnerRadiusRatio, color, uv.center + uvOffset * DiscInnerRadiusRatio);
            AddVertex(center + offset, edge, uv.center + uvOffset);
        }

        // 바깥쪽의 얇은 알파 보간 구간으로 수면과 바닥을 부드럽게 잇는다.
        for (int i = 0; i < DiscSegments; i++)
        {
            int inner = centerIndex + 1 + i * 2;
            int nextInner = centerIndex + 1 + ((i + 1) % DiscSegments) * 2;
            AddTriangle(centerIndex, nextInner, inner);
            AddTriangle(inner, nextInner + 1, inner + 1);
            AddTriangle(inner, nextInner, nextInner + 1);
        }
    }

    public void Outline(Vector2 min, Vector2 max, Color color, bool dashed = false, float thickness = 0.06f)
    {
        var bottomRight = new Vector2(max.x, min.y);
        var topLeft = new Vector2(min.x, max.y);
        Line(min, bottomRight, color, dashed, thickness);
        Line(bottomRight, max, color, dashed, thickness);
        Line(max, topLeft, color, dashed, thickness);
        Line(topLeft, min, color, dashed, thickness);
    }

    public void Line(Vector2 start, Vector2 end, Color color, bool dashed = false, float thickness = 0.06f)
    {
        Vector2 offset = end - start;
        float distance = offset.magnitude;
        if (distance < 0.001f)
        {
            return;
        }
        Vector2 normal = new Vector2(-offset.y, offset.x) * (thickness * 0.5f / distance);
        int segments = dashed ? Mathf.CeilToInt(Mathf.Clamp(distance / 0.55f, 1f, 48f)) : 1;
        for (int i = 0; i < segments; i++)
        {
            Vector2 first = start + offset * (i / (float)segments);
            Vector2 last = start + offset * ((i + (dashed ? 0.6f : 1f)) / segments);
            Quad(first - normal, last - normal, last + normal, first + normal, color, new Rect(0, 0, 1, 1));
        }
    }

    private void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color32 color, Rect uv)
    {
        int first = _vertices.Count;
        AddVertex(a, color, uv.min);
        AddVertex(b, color, new Vector2(uv.xMax, uv.yMin));
        AddVertex(c, color, uv.max);
        AddVertex(d, color, new Vector2(uv.xMin, uv.yMax));
        AddTriangle(first, first + 2, first + 1);
        AddTriangle(first, first + 3, first + 2);
    }

    private void AddVertex(Vector2 position, Color32 color, Vector2 uv)
    {
        _vertices.Add(new Vector3(position.x, position.y, Depth));
        _colors.Add(color);
        _textureCoordinates?.Add(uv);
    }

    private void AddTriangle(int a, int b, int c)
    {
        _indices.Add(a);
        _indices.Add(b);
        _indices.Add(c);
    }

    private static Vector2[] CreateDiscDirections()
    {
        var directions = new Vector2[DiscSegments];
        for (int i = 0; i < directions.Length; i++)
        {
            float angle = i * (2f * Mathf.PI / directions.Length);
            directions[i] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
        }
        return directions;
    }

    public void Publish()
    {
        _mesh.Clear();
        _renderer.enabled = _vertices.Count > 0;
        if (_renderer.enabled)
        {
            _mesh.SetVertices(_vertices);
            _mesh.SetColors(_colors);
            if (_textureCoordinates != null)
                _mesh.SetUVs(0, _textureCoordinates);
            _mesh.SetTriangles(_indices, 0);
        }
    }

    public void Hide() => _renderer.enabled = false;

    public void Dispose()
    {
        Hide();
        UnityObjectLifecycleUtility.DestroyOwned(_root);
        UnityObjectLifecycleUtility.DestroyOwned(_mesh);
        UnityObjectLifecycleUtility.DestroyOwned(_material);
    }
}
