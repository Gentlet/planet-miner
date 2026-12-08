using Unity.Entities;
using System.Collections.Generic;
using UnityEngine;

/// <summary>공개된 유체원 위치와 충돌로 차단된 배관 면을 표시한다.</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Camera))]
public sealed class WorldFluidOverlayView : PeriodicWorldView
{
    private static readonly Color SourceFallback = new(0.12f, 0.53f, 0.83f, 0.85f);
    private static readonly Rect SourceTileUv = ResourceTileAtlasLayout.GetTileUv(0, 0);
    private const float SourceRadius = 0.44f;
    private static readonly Color BlockedFace = new(1f, 0.34f, 0.23f, 0.95f);
    private readonly Plane[] _viewFrustum = new Plane[6];
    private Camera _camera;
    private Shader _shader;
    private readonly Dictionary<int, WorldOverlayMesh> _sourceMeshes = new();
    private WorldOverlayMesh _fallbackSourceMesh;
    private World _sourceWorld;
    private WorldOverlayMesh _mesh;

    private void OnEnable()
    {
        _shader = Shader.Find("Sprites/Default");
        if (_shader == null)
        {
            enabled = false;
            return;
        }
        _camera = GetComponent<Camera>();
        _mesh = new WorldOverlayMesh(_shader, "Fluid overlay", 1490);
        Refresh();
    }

    private void OnDisable()
    {
        _mesh?.Dispose();
        _mesh = null;
        DisposeSourceMeshes();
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
            HideSourceMeshes();
            return;
        }

        var manager = world.EntityManager;
        PrepareSourceMeshes(world);
        DrawFluidSources(manager);
        _mesh.Begin();
        DrawBlockedConnections(manager);
        _mesh.Publish();
    }

    private void PrepareSourceMeshes(World world)
    {
        if (ReferenceEquals(_sourceWorld, world))
        {
            return;
        }
        DisposeSourceMeshes();
        var manager = world.EntityManager;
        using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<ResourceGenerationConfigElement>());
        if (query.TryGetSingletonBuffer<ResourceGenerationConfigElement>(out var resources, true))
        {
            foreach (var resource in resources)
            {
                if (!resource.IsFluidSource || _sourceMeshes.ContainsKey(resource.FluidId))
                {
                    continue;
                }
                var texture = Resources.Load<Texture2D>(resource.AtlasResourcePath.ToString());
                if (texture != null)
                {
                    _sourceMeshes.Add(resource.FluidId, new WorldOverlayMesh(_shader, $"Fluid source {resource.FluidId}", -1000, texture));
                }
            }
            _sourceWorld = world;
        }
        _fallbackSourceMesh = new WorldOverlayMesh(_shader, "Fluid source overlay", -1000);
    }

    private void DrawFluidSources(EntityManager manager)
    {
        using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<FluidSourceElement>());
        if (!query.TryGetSingletonBuffer<FluidSourceElement>(out var sources, true))
        {
            HideSourceMeshes();
            return;
        }
        if (sources.IsEmpty)
        {
            HideSourceMeshes();
            return;
        }

        GeometryUtility.CalculateFrustumPlanes(_camera, _viewFrustum);
        _fallbackSourceMesh.Begin();
        foreach (var mesh in _sourceMeshes.Values)
        {
            mesh.Begin();
        }
        foreach (var source in sources)
        {
            var cell = source.Cell;
            WorldOverlayMesh.GetCellBounds(cell.x, cell.y, cell.x, cell.y, out var min, out var max);
            if (!WorldOverlayMesh.IsVisible(_viewFrustum, min, max))
            {
                continue;
            }
            Vector2 center = (min + max) * 0.5f;
            if (_sourceMeshes.TryGetValue(source.FluidId, out var mesh))
            {
                mesh.FillDisc(center, SourceRadius, Color.white, SourceTileUv);
            }
            else
            {
                _fallbackSourceMesh.FillDisc(center, SourceRadius, SourceFallback, SourceTileUv);
            }
        }
        _fallbackSourceMesh.Publish();
        foreach (var mesh in _sourceMeshes.Values)
        {
            mesh.Publish();
        }
    }

    private void HideSourceMeshes()
    {
        _fallbackSourceMesh?.Hide();
        foreach (var mesh in _sourceMeshes.Values)
        {
            mesh.Hide();
        }
    }

    private void DisposeSourceMeshes()
    {
        _fallbackSourceMesh?.Dispose();
        _fallbackSourceMesh = null;
        foreach (var mesh in _sourceMeshes.Values)
        {
            mesh.Dispose();
        }
        _sourceMeshes.Clear();
        _sourceWorld = null;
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
