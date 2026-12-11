using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

/// <summary>EndBuilding에 공개된 유체망과 충돌로 막힌 접속 면을 표시한다.</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Camera))]
public sealed class WorldFluidOverlayView : PeriodicWorldView
{
    private static readonly Color BlockedFace = new(1f, 0.43f, 0.32f, 0.98f);
    private static readonly Color BlockedBacking = new(0.29f, 0.09f, 0.05f, 0.96f);
    private static readonly Color NetworkFill = new(0.66f, 0.52f, 0.92f, 0.045f);
    private static readonly Color NetworkEdge = new(0.81f, 0.70f, 1f, 0.94f);
    private readonly HashSet<FluidNetwork> _highlighted = new();
    private readonly Plane[] _frustum = new Plane[6];
    private WorldOverlayMesh _mesh;
    private Camera _camera;
    private WorldSelectionController _selection;
    private WorldConstructionController _tools;
    internal string Annotation { get; private set; } = string.Empty;
    internal int2 AnnotationCell { get; private set; }

    private void OnEnable()
    {
        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null)
        {
            enabled = false;
            return;
        }
        _camera = GetComponent<Camera>();
        _selection = GetComponent<WorldSelectionController>();
        _tools = GetComponent<WorldConstructionController>();
        _mesh = new WorldOverlayMesh(shader, "Fluid overlay", 1490);
        if (_selection != null)
        {
            _selection.Changed += Refresh;
        }
        Refresh();
    }

    private void OnDisable()
    {
        Annotation = string.Empty;
        if (_selection != null)
        {
            _selection.Changed -= Refresh;
        }
        _highlighted.Clear();
        _mesh?.Dispose();
        _mesh = null;
    }

    public override void Refresh()
    {
        Annotation = string.Empty;
        if (_mesh == null)
        {
            return;
        }
        World world = World.DefaultGameObjectInjectionWorld;
        if (!BuildingToolWorld.IsAvailable(world))
        {
            _mesh.Hide();
            return;
        }

        var manager = world.EntityManager;
        using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<FluidConfig>(),
            ComponentType.ReadOnly<FluidNetworkWorldState>());
        if (!query.TryGetSingletonEntity<FluidConfig>(out var config))
        {
            _mesh.Hide();
            return;
        }

        var state = manager.GetComponentObject<FluidNetworkWorldState>(config);
        GeometryUtility.CalculateFrustumPlanes(_camera, _frustum);
        _mesh.Begin();
        Entity selected = _selection != null && ReferenceEquals(_selection.SelectedWorld, world)
            ? _selection.Selected : Entity.Null;
        if (selected != Entity.Null && manager.Exists(selected) &&
            (_tools == null || !_tools.isActiveAndEnabled || _tools.Mode == BuildingToolModeEnum.None))
        {
            DrawSelection(manager, state, selected);
        }
        DrawBlockedConnections(state);
        _mesh.Publish();
    }

    private void DrawSelection(EntityManager manager, FluidNetworkWorldState state, Entity selected)
    {
        _highlighted.Clear();
        if (state.Topology.NetworkByBuilding.TryGetValue(selected, out var network))
        {
            _highlighted.Add(network);
        }
        else if (state.ConnectionsByBuilding.TryGetValue(selected, out var connections))
        {
            foreach (var connection in connections)
            {
                if (state.Topology.NetworkByBuilding.TryGetValue(connection.Storage, out var connected))
                {
                    _highlighted.Add(connected);
                }
            }
        }

        if (_highlighted.Count == 0)
        {
            return;
        }
        int count = 0;
        foreach (var highlighted in _highlighted)
        {
            foreach (var member in highlighted.Members)
            {
                count++;
                WorldOverlayMesh.GetCellBounds(member.Origin.x, member.Origin.y,
                    (long)member.Origin.x + member.Footprint.x - 1, (long)member.Origin.y + member.Footprint.y - 1,
                    out var min, out var max);
                if (WorldOverlayMesh.IsVisible(_frustum, min, max))
                {
                    Vector2 inset = Vector2.one * 0.08f;
                    _mesh.Fill(min + inset, max - inset, NetworkFill);
                    _mesh.Outline(min + inset, max - inset, NetworkEdge, thickness: member.Building == selected ? 0.095f : 0.05f);
                }
            }
        }
        if (manager.HasComponent<GridPosition>(selected))
        {
            AnnotationCell = manager.GetComponentData<GridPosition>(selected).Value;
            Annotation = BuildingToolbarContent.GetBuildingName(manager, selected) + $" / 유체망 저장 부위 {count:N0}곳";
        }
        foreach (var link in state.Topology.ConnectedFaces)
        {
            var first = state.Members[link.First];
            if (state.Topology.NetworkByBuilding.TryGetValue(first.Building, out var connected) && _highlighted.Contains(connected))
            {
                DrawConnectedFace(manager, first, state.Members[link.Second], link);
            }
        }
        _highlighted.Clear();
    }

    private void DrawConnectedFace(EntityManager manager, in FluidStorageMember first, in FluidStorageMember second,
        in FluidStorageConnection link)
    {
        if (manager.HasComponent<UndergroundEndpoint>(first.Building) &&
            manager.GetComponentData<UndergroundEndpoint>(first.Building).Partner == second.Building)
        {
            Vector2 start = new(first.Origin.x, first.Origin.y);
            Vector2 end = new(second.Origin.x, second.Origin.y);
            if (WorldOverlayMesh.IsVisible(_frustum, Vector2.Min(start, end), Vector2.Max(start, end)))
            {
                _mesh.Line(start, end, NetworkEdge, dashed: true, thickness: 0.07f);
            }
            return;
        }

        var step = link.FirstFace.ToInt2();
        Vector2 cell = new(link.FirstCell.x, link.FirstCell.y);
        Vector2 along = new(step.x, step.y);
        if (WorldOverlayMesh.IsVisible(_frustum, cell - Vector2.one, cell + Vector2.one))
        {
            _mesh.Line(cell + along * 0.22f, cell + along * 0.78f, NetworkEdge, thickness: 0.075f);
        }
    }

    private void DrawBlockedConnections(FluidNetworkWorldState state)
    {
        foreach (var blocked in state.Topology.BlockedConnections)
        {
            var step = blocked.FirstFace.ToInt2();
            Vector2 center = new(blocked.FirstCell.x + step.x * 0.5f, blocked.FirstCell.y + step.y * 0.5f);
            if (!WorldOverlayMesh.IsVisible(_frustum, center - Vector2.one, center + Vector2.one))
            {
                continue;
            }
            Vector2 span = new(step.y * 0.4f, step.x * 0.4f);
            Vector2 offset = new(step.x * 0.095f, step.y * 0.095f);
            _mesh.Line(center - span, center + span, BlockedBacking, thickness: 0.32f);
            _mesh.Line(center - span - offset, center + span - offset, BlockedFace, thickness: 0.075f);
            _mesh.Line(center - span + offset, center + span + offset, BlockedFace, thickness: 0.075f);
        }
    }
}
