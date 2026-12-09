using Unity.Entities;
using UnityEngine;

/// <summary>충돌로 차단된 배관 면을 표시한다.</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Camera))]
public sealed class WorldFluidOverlayView : PeriodicWorldView
{
    private static readonly Color BlockedFace = new(1f, 0.34f, 0.23f, 0.95f);
    private WorldOverlayMesh _mesh;

    private void OnEnable()
    {
        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null)
        {
            enabled = false;
            return;
        }
        _mesh = new WorldOverlayMesh(shader, "Fluid overlay", 1490);
        Refresh();
    }

    private void OnDisable()
    {
        _mesh?.Dispose();
        _mesh = null;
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
            return;
        }

        var manager = world.EntityManager;
        _mesh.Begin();
        DrawBlockedConnections(manager);
        _mesh.Publish();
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
