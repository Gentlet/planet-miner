using System;
using System.Collections.Generic;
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
    private const float MinimumDroneRadiusPixels = 16f;
    private readonly Vector3[] _corners = new Vector3[4];
    private readonly Vector3[] _ring = new Vector3[24];
    private readonly Vector3[] _arrow = new Vector3[5];
    private readonly LineRenderer[] _routingLines = new LineRenderer[(int)DirectionEnum.Count];
    private static readonly Color SelectionColor = new(0.95f, 0.82f, 0.52f);
    private static readonly Color SiteColor = new(1f, 0.64f, 0.32f);
    private static readonly Color OutputColor = new(0.53f, 0.94f, 0.84f);
    private LineRenderer _line;
    private LineRenderer _droneBackdrop;
    private Material _material;
    public Vector3? SiteLabelAnchor { get; private set; }

    public void Render(World world, Entity entity, IReadOnlyList<(DirectionEnum Side, bool Input)> ports = null, Camera camera = null)
    {
        SiteLabelAnchor = null;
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

        HideRouting();
        if (_droneBackdrop != null)
        {
            _droneBackdrop.enabled = false;
        }
        if (manager.HasComponent<BuildingFootprint>(entity) && manager.HasComponent<GridPosition>(entity))
        {
            var origin = manager.GetComponentData<GridPosition>(entity).Value;
            var direction = BuildingFootprintUtility.GetFootprintDirection(manager, entity);
            var size = manager.GetComponentData<BuildingFootprint>(entity).GetEffectiveSize(direction);
            bool site = manager.HasComponent<ConstructionSite>(entity);
            DrawCells(origin, size, site ? SiteColor : SelectionColor);
            if (site)
            {
                SiteLabelAnchor = new Vector3(origin.x + (size.x - 1) * 0.5f, (float)((long)origin.y + size.y) - 0.5f, Depth);
            }
            if (_line != null && ports != null)
            {
                foreach (var (side, input) in ports)
                {
                    DrawRoutingArrow(origin, size, side, input);
                }
            }
        }
        else if (manager.HasComponent<DroneWorker>(entity) && manager.HasComponent<LocalTransform>(entity))
        {
            DrawDrone(manager.GetComponentData<LocalTransform>(entity).Position, camera);
        }
        else if (manager.HasComponent<ItemIdentity>(entity) &&
            DroneSchedulingUtility.IsWorldItem(manager, entity, manager.GetComponentData<ItemIdentity>(entity).Type))
        {
            DrawCells(manager.GetComponentData<GridPosition>(entity).Value, new int2(1), SelectionColor);
        }
        else
        {
            Hide();
        }
    }

    private void DrawCells(int2 origin, int2 size, Color color)
    {
        float left = origin.x - 0.5f - CellOffset;
        float bottom = origin.y - 0.5f - CellOffset;
        float right = (float)((long)origin.x + size.x) - 0.5f + CellOffset;
        float top = (float)((long)origin.y + size.y) - 0.5f + CellOffset;
        _corners[0] = new Vector3(left, bottom, Depth);
        _corners[1] = new Vector3(right, bottom, Depth);
        _corners[2] = new Vector3(right, top, Depth);
        _corners[3] = new Vector3(left, top, Depth);
        Draw(_corners, color);
    }

    private void DrawDrone(float3 position, Camera camera)
    {
        var center = new Vector3(position.x, position.y, Depth);
        float pixelsPerUnit = 0f;
        if (camera != null)
        {
            Vector3 from = camera.WorldToScreenPoint(center);
            if (from.z > 0f)
            {
                Vector3 to = camera.WorldToScreenPoint(center + Vector3.right);
                pixelsPerUnit = Vector2.Distance(from, to);
            }
        }
        float radius = pixelsPerUnit > 0f ? Mathf.Max(DroneRadius, MinimumDroneRadiusPixels / pixelsPerUnit) : DroneRadius;
        float width = pixelsPerUnit > 0f ? Mathf.Max(0.055f, 1.7f / pixelsPerUnit) : 0.055f;
        for (int index = 0; index < _ring.Length; index++)
        {
            float angle = 2f * Mathf.PI * index / _ring.Length;
            _ring[index] = center + new Vector3(radius * Mathf.Cos(angle), radius * Mathf.Sin(angle), 0f);
        }
        Draw(_ring, SelectionColor, width);
        if (_line == null)
        {
            return;
        }
        if (_droneBackdrop == null)
        {
            var root = new GameObject("Drone selection contrast") { hideFlags = HideFlags.HideAndDontSave, layer = 2 };
            root.transform.SetParent(_line.transform, false);
            _droneBackdrop = root.AddComponent<LineRenderer>();
            _droneBackdrop.sharedMaterial = _material;
            _droneBackdrop.loop = true;
            _droneBackdrop.useWorldSpace = true;
            _droneBackdrop.sortingOrder = _line.sortingOrder - 1;
            _droneBackdrop.startColor = _droneBackdrop.endColor = new Color(0.07f, 0.10f, 0.12f);
            _droneBackdrop.positionCount = _ring.Length;
        }
        _droneBackdrop.startWidth = _droneBackdrop.endWidth = width * 2.4f;
        _droneBackdrop.SetPositions(_ring);
        _droneBackdrop.enabled = true;
    }

    private void Draw(Vector3[] positions, Color color, float width = 0.055f)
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
            _line.sortingOrder = 2;
        }

        _line.positionCount = positions.Length;
        _line.startWidth = _line.endWidth = width;
        _line.SetPositions(positions);
        _line.startColor = _line.endColor = color;
        _line.enabled = true;
    }

    private void DrawRoutingArrow(int2 origin, int2 size, DirectionEnum side, bool input)
    {
        int index = (int)side;
        if ((uint)index >= (uint)_routingLines.Length)
        {
            return;
        }

        int2 offset = side.ToInt2();
        var outward = new Vector3(offset.x, offset.y, 0f);
        var center = new Vector3(origin.x + (size.x - 1) * 0.5f, origin.y + (size.y - 1) * 0.5f, Depth);
        float distance = (offset.x == 0 ? size.y : size.x) * 0.5f;
        Vector3 anchor = center + outward * (distance + 0.29f);
        Vector3 forward = input ? -outward : outward;
        Vector3 perpendicular = new(-forward.y, forward.x, 0f);
        Vector3 tip = anchor + forward * 0.17f;
        Vector3 wings = anchor + forward * 0.02f;
        _arrow[0] = anchor - forward * 0.17f;
        _arrow[1] = tip;
        _arrow[2] = wings + perpendicular * 0.10f;
        _arrow[3] = tip;
        _arrow[4] = wings - perpendicular * 0.10f;

        LineRenderer line = _routingLines[index];
        if (line == null)
        {
            var root = new GameObject($"Selection port {side}") { hideFlags = HideFlags.HideAndDontSave, layer = 2 };
            root.transform.SetParent(_line.transform, false);
            line = root.AddComponent<LineRenderer>();
            line.sharedMaterial = _material;
            line.useWorldSpace = true;
            line.startWidth = line.endWidth = 0.06f;
            line.sortingOrder = 2;
            line.positionCount = _arrow.Length;
            _routingLines[index] = line;
        }
        line.startColor = line.endColor = input ? SelectionColor : OutputColor;
        line.SetPositions(_arrow);
        line.enabled = true;
    }

    private void HideRouting()
    {
        foreach (LineRenderer line in _routingLines)
        {
            if (line != null)
            {
                line.enabled = false;
            }
        }
    }

    public void Hide()
    {
        SiteLabelAnchor = null;
        HideRouting();
        if (_droneBackdrop != null)
        {
            _droneBackdrop.enabled = false;
        }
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
