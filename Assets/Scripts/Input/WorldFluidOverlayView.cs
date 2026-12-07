using Unity.Entities;
using UnityEngine;

/// <summary>공개된 수원 위치와 유체 충돌 면을 읽는다. 배치나 배관 연결을 변경하지 않는다.</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Camera))]
public sealed class WorldFluidOverlayView : PeriodicWorldView
{
    private static readonly Color SpringFallback = new(0.12f, 0.53f, 0.83f, 0.85f);
    private static readonly Color BlockedFace = new(1f, 0.34f, 0.23f, 0.95f);
    private readonly Plane[] _viewFrustum = new Plane[6];
    private Camera _camera;
    private WorldOverlayMesh _springMesh;
    private Color _springTint;
    private WorldOverlayMesh _mesh;

    private void OnEnable()
    {
        var shader = Shader.Find("Sprites/Default");
        if (shader == null)
        {
            enabled = false;
            return;
        }
        _camera = GetComponent<Camera>();
        var texture = Resources.Load<Texture2D>("Sprites/Resource/WaterSpring");
        _springMesh = new WorldOverlayMesh(shader, "Water springs", -1000, texture);
        _springTint = texture == null ? SpringFallback : Color.white;
        _mesh = new WorldOverlayMesh(shader, "Fluid overlay", 1490);
        Refresh();
    }

    private void OnDisable()
    {
        _mesh?.Dispose();
        _mesh = null;
        _springMesh?.Dispose();
        _springMesh = null;
    }

    public override void Refresh()
    {
        if (_mesh == null)
        {
            return;
        }
        World world = World.DefaultGameObjectInjectionWorld;
        if (!BuildingToolWorld.IsAvailable(world))
        {
            _mesh.Hide();
            _springMesh.Hide();
            return;
        }

        var manager = world.EntityManager;
        DrawSprings(manager);
        _mesh.Begin();
        DrawBlockedConnections(manager);
        _mesh.Publish();
    }

    private void DrawSprings(EntityManager manager)
    {
        using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<WaterSourceElement>());
        if (!query.TryGetSingletonBuffer<WaterSourceElement>(out var water, true))
        {
            _springMesh.Hide();
            return;
        }
        if (water.IsEmpty)
        {
            _springMesh.Hide();
            return;
        }

        GeometryUtility.CalculateFrustumPlanes(_camera, _viewFrustum);
        _springMesh.Begin();
        foreach (var source in water)
        {
            var cell = source.Cell;
            WorldOverlayMesh.GetCellBounds(cell.x, cell.y, cell.x, cell.y, out var min, out var max);
            if (WorldOverlayMesh.IsVisible(_viewFrustum, min, max))
                _springMesh.Fill(min, max, _springTint);
        }
        _springMesh.Publish();
    }

    private void DrawBlockedConnections(EntityManager manager)
    {
        using var query = manager.CreateEntityQuery(typeof(FluidConfig));
        if (query.IsEmptyIgnoreFilter || !manager.HasComponent<FluidNetworkWorldState>(query.GetSingletonEntity()))
        {
            return;
        }
        var state = manager.GetComponentObject<FluidNetworkWorldState>(query.GetSingletonEntity());
        foreach (var blocked in state.Topology.BlockedConnections)
        {
            var step = blocked.FirstFace.ToInt2();
            Vector2 center = new(blocked.FirstCell.x + step.x * 0.5f, blocked.FirstCell.y + step.y * 0.5f);
            Vector2 span = new(step.y * 0.4f, step.x * 0.4f);
            _mesh.Line(center - span, center + span, BlockedFace, thickness: 0.12f);
        }
    }
}
