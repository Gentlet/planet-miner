using Unity.Entities;
using UnityEngine;

/// <summary>공개된 수원 위치와 유체 충돌 면을 읽는다. 배치나 배관 연결을 변경하지 않는다.</summary>
[DisallowMultipleComponent]
public sealed class WorldFluidOverlayView : PeriodicWorldView
{
    private static readonly Color SpringFill = new(0.12f, 0.53f, 0.83f, 0.42f);
    private static readonly Color SpringOutline = new(0.68f, 0.9f, 1f, 0.88f);
    private static readonly Color BlockedFace = new(1f, 0.34f, 0.23f, 0.95f);
    private WorldOverlayMesh _mesh;

    private void OnEnable()
    {
        var shader = Shader.Find("Sprites/Default");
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
        DrawSprings(manager);
        DrawBlockedConnections(manager);
        _mesh.Publish();
    }

    private void DrawSprings(EntityManager manager)
    {
        using var query = manager.CreateEntityQuery(typeof(WaterSourceWorldState));
        if (!query.TryGetSingleton(out WaterSourceWorldState water))
        {
            return;
        }
        for (int i = 0; i < water.Cells.Length; i++)
        {
            var cell = water.Cells[i];
            Vector2 min = new(cell.x - 0.43f, cell.y - 0.43f);
            Vector2 max = new(cell.x + 0.43f, cell.y + 0.43f);
            _mesh.Fill(min, max, SpringFill);
            _mesh.Outline(min, max, SpringOutline);
        }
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
