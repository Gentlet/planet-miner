using System;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

/// <summary>선택된 실물의 가시 윤곽만 소유한다. 위치와 점유는 현재 World에서 읽는다.</summary>
internal sealed class BuildingSelectionOutline : IDisposable
{
    private const float Depth = -0.38f;
    private const float CellOffset = 0.07f;
    private const float DroneRadius = 0.48f;
    private readonly Vector3[] _corners = new Vector3[4];
    private readonly Vector3[] _ring = new Vector3[24];
    private LineRenderer _line;
    private Material _material;

    public void Render(World world, Entity entity)
    {
        if (!ReferenceEquals(world, World.DefaultGameObjectInjectionWorld) || world == null || !world.IsCreated)
        {
            Hide();
            return;
        }

        var manager = world.EntityManager;
        if (!DroneSchedulingUtility.IsActiveEntity(manager, entity))
        {
            Hide();
            return;
        }

        if (manager.HasComponent<BuildingFootprint>(entity) && manager.HasComponent<GridPosition>(entity))
        {
            var origin = manager.GetComponentData<GridPosition>(entity).Value;
            var direction = BuildingFootprintUtility.GetFootprintDirection(manager, entity);
            var size = manager.GetComponentData<BuildingFootprint>(entity).GetEffectiveSize(direction);
            DrawCells(origin, size);
        }
        else if (manager.HasComponent<DroneWorker>(entity) && manager.HasComponent<LocalTransform>(entity))
        {
            var position = manager.GetComponentData<LocalTransform>(entity).Position;
            for (int i = 0; i < _ring.Length; i++)
            {
                float angle = 2f * Mathf.PI * i / _ring.Length;
                _ring[i] = new Vector3(position.x + DroneRadius * Mathf.Cos(angle), position.y + DroneRadius * Mathf.Sin(angle), Depth);
            }
            Draw(_ring);
        }
        else if (manager.HasComponent<ItemIdentity>(entity) &&
            DroneSchedulingUtility.IsWorldItem(manager, entity, manager.GetComponentData<ItemIdentity>(entity).Type))
        {
            DrawCells(manager.GetComponentData<GridPosition>(entity).Value, new int2(1));
        }
        else
        {
            Hide();
        }
    }

    private void DrawCells(int2 origin, int2 size)
    {
        float left = origin.x - 0.5f - CellOffset;
        float bottom = origin.y - 0.5f - CellOffset;
        float right = (float)((long)origin.x + size.x) - 0.5f + CellOffset;
        float top = (float)((long)origin.y + size.y) - 0.5f + CellOffset;
        _corners[0] = new Vector3(left, bottom, Depth);
        _corners[1] = new Vector3(right, bottom, Depth);
        _corners[2] = new Vector3(right, top, Depth);
        _corners[3] = new Vector3(left, top, Depth);
        Draw(_corners);
    }

    private void Draw(Vector3[] positions)
    {
        if (_line == null)
        {
            var shader = Shader.Find("Sprites/Default");
            if (shader == null)
            {
                return;
            }
            _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            var root = new GameObject("Selection outline") { hideFlags = HideFlags.HideAndDontSave, layer = 2 };
            _line = root.AddComponent<LineRenderer>();
            _line.sharedMaterial = _material;
            _line.loop = true;
            _line.useWorldSpace = true;
            _line.startWidth = _line.endWidth = 0.055f;
            _line.startColor = _line.endColor = new Color(0.95f, 0.82f, 0.52f);
            _line.sortingOrder = 2;
        }

        _line.positionCount = positions.Length;
        _line.SetPositions(positions);
        _line.enabled = true;
    }

    public void Hide()
    {
        if (_line != null)
        {
            _line.enabled = false;
        }
    }

    public void Dispose()
    {
        if (_line != null)
        {
            Hide();
            UnityObjectLifecycleUtility.DestroyOwned(_line.gameObject);
        }
        if (_material != null)
        {
            UnityObjectLifecycleUtility.DestroyOwned(_material);
        }
    }
}
