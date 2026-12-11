using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>개요에서 조회한 대상에 카메라와 화면 강조를 맞춘다. ECS에 위치나 선택 상태를 쓰지 않는다.</summary>
internal sealed class OverviewTargetFocus
{
    private const float ScreenMargin = 12f;
    private const long HighlightDurationMs = 1700;
    private readonly Camera _camera;
    private readonly CameraMovementController _movement;
    private readonly VisualElement _root;
    private readonly VisualElement _outline;
    private readonly List<Rect> _visibleAreas = new();
    private IVisualElementScheduledItem _pending;
    private IVisualElementScheduledItem _highlight;

    public OverviewTargetFocus(VisualElement root, Camera camera, CameraMovementController movement)
    {
        _camera = camera;
        _movement = movement;
        _root = root;
        _outline = new VisualElement { name = "overview-target-focus", pickingMode = PickingMode.Ignore };
        _outline.AddToClassList("overview-target-focus");
        PlanetMinerUi.Show(_outline, false);
        _root.Add(_outline);
    }

    public void Show(World world, Entity entity, Func<bool> stillAvailable, Action<string> onFailure)
    {
        Clear();
        // 선택으로 오른쪽 상세가 열리므로 다음 패널 갱신의 배치를 읽는다.
        _pending = _root.schedule.Execute(() =>
        {
            _pending = null;
            if (!stillAvailable() || !TryReadBounds(world, entity, out Rect bounds))
            {
                onFailure("대상이 사라져 위치를 볼 수 없습니다.");
                return;
            }
            if (!TryMoveCamera(bounds))
            {
                onFailure("대상을 표시할 수 있는 화면 공간이 없습니다.");
                return;
            }

            double until = Time.realtimeSinceStartupAsDouble + HighlightDurationMs / 1000d;
            PositionOutline(bounds);
            _highlight = _root.schedule.Execute(() =>
            {
                if (Time.realtimeSinceStartupAsDouble >= until ||
                    !stillAvailable() || !TryReadBounds(world, entity, out Rect updated))
                {
                    Clear();
                    return;
                }
                PositionOutline(updated);
            }).Every(16);
        }).StartingIn(1);
    }

    public void Clear()
    {
        _pending?.Pause();
        _pending = null;
        _highlight?.Pause();
        _highlight = null;
        PlanetMinerUi.Show(_outline, false);
    }

    private static bool TryReadBounds(World world, Entity entity, out Rect bounds)
    {
        bounds = default;
        if (world == null || !world.IsCreated || !ReferenceEquals(world, World.DefaultGameObjectInjectionWorld))
        {
            return false;
        }
        var manager = world.EntityManager;
        if (!DroneSchedulingUtility.IsActiveEntity(manager, entity) || !manager.HasComponent<GridPosition>(entity))
        {
            return false;
        }
        int2 cell = manager.GetComponentData<GridPosition>(entity).Value;
        int2 size = manager.HasComponent<BuildingFootprint>(entity)
            ? manager.GetComponentData<BuildingFootprint>(entity).GetEffectiveSize(BuildingFootprintUtility.GetFootprintDirection(manager, entity))
            : new int2(1);
        bounds = new Rect(cell.x - 0.5f, cell.y - 0.5f, size.x, size.y);
        return true;
    }

    private bool TryMoveCamera(Rect bounds)
    {
        IPanel panel = _root.panel;
        if (panel == null || _camera == null || !_camera.isActiveAndEnabled || !_camera.orthographic)
        {
            return false;
        }
        Rect view = ScreenToPanel(_camera.pixelRect);
        _visibleAreas.Clear();
        _visibleAreas.Add(Rect.MinMaxRect(view.xMin + ScreenMargin, view.yMin + ScreenMargin,
            view.xMax - ScreenMargin, view.yMax - ScreenMargin));
        foreach (VisualElement element in panel.visualTree.Query<VisualElement>(className: WorldInputUiBlocker.BlockingUiClass).Build())
        {
            if (IsVisible(element))
            {
                Rect obstruction = element.worldBound;
                obstruction.xMin -= ScreenMargin;
                obstruction.yMin -= ScreenMargin;
                obstruction.xMax += ScreenMargin;
                obstruction.yMax += ScreenMargin;
                ExcludeArea(_visibleAreas, obstruction);
            }
        }

        Rect projected = Project(bounds);
        Rect area = FindBestArea(_visibleAreas, view.center, projected.size);
        if (area.width < 1f || area.height < 1f)
        {
            return false;
        }

        Vector2 normalized = new((area.center.x - view.xMin) / view.width, (view.yMax - area.center.y) / view.height);
        Vector2 pixel = _camera.pixelRect.min + Vector2.Scale(normalized, _camera.pixelRect.size);
        float previousSize = _camera.orthographicSize;
        float zoomOut = Mathf.Max(projected.width / area.width, projected.height / area.height);
        if (zoomOut > 1f && _movement != null)
        {
            float maxSize = _movement.GetSettings().MaxOrthographicSize;
            _camera.orthographicSize = Mathf.Max(previousSize, Mathf.Min(maxSize, previousSize * zoomOut));
        }
        if (!WorldPointerUtility.TryGetWorldPosition(_camera, pixel, out Vector3 visibleCenter))
        {
            _camera.orthographicSize = previousSize;
            return false;
        }
        _camera.transform.position += (Vector3)bounds.center - visibleCenter;
        return true;
    }

    internal static void ExcludeArea(List<Rect> areas, Rect obstruction)
    {
        if (obstruction.width <= 0 || obstruction.height <= 0)
        {
            return;
        }
        for (int i = areas.Count - 1; i >= 0; i--)
        {
            Rect area = areas[i];
            if (!area.Overlaps(obstruction))
            {
                continue;
            }
            areas.RemoveAt(i);
            AddArea(area.xMin, area.yMin, obstruction.xMin, area.yMax);
            AddArea(obstruction.xMax, area.yMin, area.xMax, area.yMax);
            AddArea(area.xMin, area.yMin, area.xMax, obstruction.yMin);
            AddArea(area.xMin, obstruction.yMax, area.xMax, area.yMax);
        }

        void AddArea(float minX, float minY, float maxX, float maxY)
        {
            if (maxX > minX && maxY > minY)
            {
                areas.Add(Rect.MinMaxRect(minX, minY, maxX, maxY));
            }
        }
    }

    internal static Rect FindBestArea(List<Rect> areas, Vector2 screenCenter, Vector2 footprint)
    {
        Rect best = default;
        float bestFit = 0f;
        float bestDistance = float.PositiveInfinity;
        foreach (Rect area in areas)
        {
            float fit = Mathf.Min(1f, Mathf.Min(area.width / footprint.x, area.height / footprint.y));
            float distance = (area.center - screenCenter).sqrMagnitude;
            if (fit > bestFit || (fit == bestFit && distance < bestDistance))
            {
                best = area;
                bestFit = fit;
                bestDistance = distance;
            }
        }
        return best;
    }

    private static bool IsVisible(VisualElement element)
    {
        for (var current = element; current != null; current = current.parent)
        {
            if (current.resolvedStyle.display == DisplayStyle.None || current.resolvedStyle.visibility != Visibility.Visible)
            {
                return false;
            }
        }
        return element.worldBound.width > 0 && element.worldBound.height > 0;
    }

    private Rect Project(Rect bounds)
    {
        Vector3 bottomLeft = _camera.WorldToScreenPoint(new Vector3(bounds.xMin, bounds.yMin, 0));
        Vector3 topRight = _camera.WorldToScreenPoint(new Vector3(bounds.xMax, bounds.yMax, 0));
        return ScreenToPanel(Rect.MinMaxRect(bottomLeft.x, bottomLeft.y, topRight.x, topRight.y));
    }

    private Rect ScreenToPanel(Rect pixels)
    {
        Vector2 topLeft = RuntimePanelUtils.ScreenToPanel(_root.panel, new Vector2(pixels.xMin, Screen.height - pixels.yMax));
        Vector2 bottomRight = RuntimePanelUtils.ScreenToPanel(_root.panel, new Vector2(pixels.xMax, Screen.height - pixels.yMin));
        return Rect.MinMaxRect(topLeft.x, topLeft.y, bottomRight.x, bottomRight.y);
    }

    private void PositionOutline(Rect bounds)
    {
        Rect projected = Project(bounds);
        Vector2 corner = _root.WorldToLocal(projected.min);
        _outline.style.left = corner.x - 3f;
        _outline.style.top = corner.y - 3f;
        _outline.style.width = projected.width + 6f;
        _outline.style.height = projected.height + 6f;
        PlanetMinerUi.Show(_outline, true);
    }
}
