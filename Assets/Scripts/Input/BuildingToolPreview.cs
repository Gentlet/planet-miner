using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>footprint/방향/범위 표시만 소유한다. ECS 건물이나 배치 예약을 만들지 않는다.</summary>
[RequireComponent(typeof(WorldConstructionController))]
public sealed class BuildingToolPreview : MonoBehaviour
{
    [SerializeField] private Color _allowed = new Color(0.2f, 1f, 0.55f, 0.8f);
    [SerializeField] private Color _blocked = new Color(1f, 0.25f, 0.25f, 0.8f);
    private static readonly Color Withheld = new(1f, 0.73f, 0.35f, 0.95f);
    private static readonly Color Excluded = new(0.72f, 0.75f, 0.76f, 0.84f);
    private static readonly Color CancelSite = new(0.49f, 0.78f, 1f, 0.98f);
    private WorldConstructionController _tools;
    private Material _material;
    private readonly List<LineRenderer> _outlines = new List<LineRenderer>();
    private readonly List<LineRenderer> _arrows = new List<LineRenderer>();
    private LineRenderer _selection;
    private WorldOverlayMesh _markers;

    private void OnEnable()
    {
        _tools = GetComponent<WorldConstructionController>();
        var shader = Shader.Find("Sprites/Default");
        if (shader == null)
        {
            Debug.LogError("건설 미리보기 셰이더가 없습니다.", this);
            enabled = false;
            return;
        }
        _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        _markers = new WorldOverlayMesh(shader, "Construction preview markers", 2002);
        _selection = CreateLine("Construction range", true);
        _selection.widthMultiplier = 0.082f;
        _tools.Changed += Refresh;
        Refresh();
    }

    private LineRenderer CreateLine(string name, bool loop)
    {
        var child = new GameObject(name) { hideFlags = HideFlags.DontSave, layer = 2 };
        child.transform.SetParent(transform, false);
        var line = child.AddComponent<LineRenderer>();
        line.sharedMaterial = _material;
        line.useWorldSpace = true;
        line.loop = loop;
        line.enabled = false;
        line.widthMultiplier = 0.055f;
        line.sortingOrder = 2000;
        return line;
    }

    private void Refresh()
    {
        _markers.Begin();
        while (_outlines.Count < _tools.Preview.Count)
        {
            _outlines.Add(CreateLine("Placement footprint", true));
            var arrow = CreateLine("Placement direction", false);
            arrow.sortingOrder = 2001;
            arrow.widthMultiplier = 0.075f;
            _arrows.Add(arrow);
        }
        for (int i = 0; i < _outlines.Count; i++)
        {
            _outlines[i].enabled = false;
            _arrows[i].enabled = false;
            if (i >= _tools.Preview.Count)
            {
                continue;
            }
            var item = _tools.Preview[i];
            var candidate = item.Candidate;
            if (_tools.HasTunnelPreview)
                continue;
            int2 size = BuildingFootprintUtility.GetEffectiveSize(candidate.FootprintSize, candidate.Direction);
            // 거부된 후보도 목록에 남으므로 끝 셀을 long으로 계산하고 int 범위를 벗어나면 표시하지 않는다.
            if (!BuildingToolGeometry.TryPosition((long)candidate.OriginPosition.x + size.x - 1,
                (long)candidate.OriginPosition.y + size.y - 1, out int2 end))
            {
                continue;
            }
            bool withheld = item.Validation.Code == PlacementValidationCode.BatchAllOrNothingRolledBack;
            Color color = withheld ? Withheld : !item.Validation.IsValid ? _blocked : item.Validation.HasGroundItems ? Color.yellow : _allowed;
            if (withheld)
            {
                WorldOverlayMesh.GetCellBounds(candidate.OriginPosition.x, candidate.OriginPosition.y, end.x, end.y,
                    out var min, out var max);
                _markers.Outline(min, max, color, dashed: true, thickness: 0.075f);
            }
            else
            {
                _outlines[i].enabled = true;
                Rectangle(_outlines[i], candidate.OriginPosition, end, color);
                if (!item.Validation.IsValid)
                {
                    WorldOverlayMesh.GetCellBounds(candidate.OriginPosition.x, candidate.OriginPosition.y, end.x, end.y,
                        out var min, out var max);
                    DrawCross(min, max, color);
                }
            }
            if (!item.ShowDirection || !item.Validation.IsValid)
            {
                continue;
            }
            _arrows[i].enabled = true;
            int2 direction = candidate.Direction.ToInt2();
            Vector3 center = new Vector3(candidate.OriginPosition.x + (size.x - 1) * 0.5f,
                candidate.OriginPosition.y + (size.y - 1) * 0.5f, -0.3f);
            Vector3 along = new Vector3(direction.x, direction.y, 0);
            Vector3 side = new Vector3(-direction.y, direction.x, 0);
            Vector3 tip = center + along * 0.35f;
            var arrow = _arrows[i];
            arrow.positionCount = 5;
            arrow.SetPosition(0, center - along * 0.25f);
            arrow.SetPosition(1, tip);
            arrow.SetPosition(2, tip - along * 0.2f + side * 0.15f);
            arrow.SetPosition(3, tip);
            arrow.SetPosition(4, tip - along * 0.2f - side * 0.15f);
            arrow.startColor = color;
            arrow.endColor = color;
        }
        DrawTunnelGuide();
        DrawHighlightedRejection();
        _selection.enabled = _tools.HasSelectionRectangle;
        if (_selection.enabled)
        {
            Rectangle(_selection, math.min(_tools.SelectionFirst, _tools.SelectionLast),
                math.max(_tools.SelectionFirst, _tools.SelectionLast),
                _tools.Mode == BuildingToolModeEnum.CopyRange ? Color.cyan : _blocked);
            if (_tools.Mode == BuildingToolModeEnum.DemolitionRange)
                DrawRangeTargets();
        }
        DrawHighlightedExclusions();
        _markers.Publish();
    }

    private void DrawTunnelGuide()
    {
        if (!_tools.HasTunnelPreview) return;
        int2 start = _tools.TunnelStart;
        int2 end = _tools.TunnelEnd;
        var a = new Vector2(start.x, start.y);
        var b = new Vector2(end.x, end.y);
        bool allowed = _tools.Preview.Count == 2 && _tools.Preview[0].Validation.IsValid && _tools.Preview[1].Validation.IsValid;
        var color = allowed ? _allowed : _blocked;
        _markers.BorderedOutline(a - Vector2.one * 0.42f, a + Vector2.one * 0.42f, CancelSite,
            new Color(0.12f, 0.16f, 0.16f, 0.96f), dashed: false, thickness: 0.06f);
        if (start.Equals(end)) return;

        var segment = new UndergroundSegment(start, end);
        if (segment.IsStraight)
            _markers.Line(a, b, allowed ? _allowed : CancelSite, dashed: !allowed, thickness: 0.045f);
        _markers.Outline(b - Vector2.one * 0.42f, b + Vector2.one * 0.42f, color, thickness: 0.065f);
        if (!allowed)
            DrawCross(b - Vector2.one * 0.43f, b + Vector2.one * 0.43f, _blocked);
    }

    private void DrawHighlightedRejection()
    {
        if (_tools.HighlightedRejection is not { } item) return;
        var candidate = item.Candidate;
        int2 size = BuildingFootprintUtility.GetEffectiveSize(candidate.FootprintSize, candidate.Direction);
        var position = candidate.OriginPosition;
        WorldOverlayMesh.GetCellBounds(position.x, position.y, (long)position.x + size.x - 1,
            (long)position.y + size.y - 1, out var min, out var max);
        _markers.BorderedOutline(min, max, Color.white, _blocked, dashed: false, thickness: 0.12f);
        DrawCross(min, max, _blocked);
    }

    private void DrawRangeTargets()
    {
        foreach (var target in _tools.RangeTargets)
        {
            int2 position = target.Position;
            WorldOverlayMesh.GetCellBounds(position.x, position.y, (long)position.x + target.Size.x - 1,
                (long)position.y + target.Size.y - 1, out var min, out var max);
            switch (target.Kind)
            {
                case BuildingToolRangeRequestKind.Demolition:
                    DrawCross(min, max, _blocked);
                    break;
                case BuildingToolRangeRequestKind.CancelSite:
                    _markers.BorderedOutline(min + Vector2.one * 0.12f, max - Vector2.one * 0.12f, CancelSite,
                        new Color(0.09f, 0.15f, 0.21f, 0.95f), dashed: false, thickness: 0.08f);
                    break;
                case BuildingToolRangeRequestKind.Recovery:
                    Vector2 center = (min + max) * 0.5f;
                    Vector2 top = center + Vector2.up * 0.34f;
                    Vector2 right = center + Vector2.right * 0.34f;
                    Vector2 bottom = center + Vector2.down * 0.34f;
                    Vector2 left = center + Vector2.left * 0.34f;
                    _markers.Line(top, right, Withheld, thickness: 0.09f);
                    _markers.Line(right, bottom, Withheld, thickness: 0.09f);
                    _markers.Line(bottom, left, Withheld, thickness: 0.09f);
                    _markers.Line(left, top, Withheld, thickness: 0.09f);
                    break;
                case BuildingToolRangeRequestKind.Excluded:
                    _markers.Outline(min + Vector2.one * 0.11f, max - Vector2.one * 0.11f, Excluded, dashed: true);
                    break;
            }
        }
    }

    private void DrawHighlightedExclusions()
    {
        string reason = _tools.HighlightedRangeExclusion;
        if (reason == null) return;
        foreach (var target in _tools.RangeExclusions)
        {
            if (target.Kind != BuildingToolRangeRequestKind.Excluded || target.Exclusion != reason) continue;
            int2 position = target.Position;
            WorldOverlayMesh.GetCellBounds(position.x, position.y, (long)position.x + target.Size.x - 1,
                (long)position.y + target.Size.y - 1, out var min, out var max);
            _markers.BorderedOutline(min, max, Color.white, CancelSite, dashed: false, thickness: 0.1f);
        }
    }

    private void DrawCross(Vector2 min, Vector2 max, Color color)
    {
        min += Vector2.one * 0.19f;
        max -= Vector2.one * 0.19f;
        var topLeft = new Vector2(min.x, max.y);
        var bottomRight = new Vector2(max.x, min.y);
        Color backing = new(0.23f, 0.09f, 0.07f, 0.92f);
        _markers.Line(min, max, backing, thickness: 0.14f);
        _markers.Line(topLeft, bottomRight, backing, thickness: 0.14f);
        _markers.Line(min, max, color, thickness: 0.075f);
        _markers.Line(topLeft, bottomRight, color, thickness: 0.075f);
    }

    private static void Rectangle(LineRenderer line, int2 min, int2 max, Color color)
    {
        line.positionCount = 4;
        line.SetPosition(0, new Vector3(min.x - 0.5f, min.y - 0.5f, -0.25f));
        line.SetPosition(1, new Vector3(max.x + 0.5f, min.y - 0.5f, -0.25f));
        line.SetPosition(2, new Vector3(max.x + 0.5f, max.y + 0.5f, -0.25f));
        line.SetPosition(3, new Vector3(min.x - 0.5f, max.y + 0.5f, -0.25f));
        line.startColor = color;
        line.endColor = color;
    }

    private void OnDisable()
    {
        if (_tools != null)
        {
            _tools.Changed -= Refresh;
        }
        foreach (var line in _outlines)
        {
            UnityObjectLifecycleUtility.DestroyOwned(line.gameObject);
        }
        foreach (var line in _arrows)
        {
            UnityObjectLifecycleUtility.DestroyOwned(line.gameObject);
        }
        _markers?.Dispose();
        _markers = null;
        _outlines.Clear();
        _arrows.Clear();
        if (_selection != null)
        {
            UnityObjectLifecycleUtility.DestroyOwned(_selection.gameObject);
        }
        if (_material != null)
        {
            UnityObjectLifecycleUtility.DestroyOwned(_material);
        }
    }
}
