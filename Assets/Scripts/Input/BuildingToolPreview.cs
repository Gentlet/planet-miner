using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>footprint/방향/범위 표시만 소유한다. ECS 건물이나 배치 예약을 만들지 않는다.</summary>
[RequireComponent(typeof(WorldConstructionController))]
public sealed class BuildingToolPreview : MonoBehaviour
{
    [SerializeField] private Color _allowed = new Color(0.2f, 1f, 0.55f, 0.8f);
    [SerializeField] private Color _blocked = new Color(1f, 0.25f, 0.25f, 0.8f);
    private WorldConstructionController _tools;
    private Material _material;
    private readonly List<LineRenderer> _outlines = new List<LineRenderer>();
    private readonly List<LineRenderer> _arrows = new List<LineRenderer>();
    private LineRenderer _selection;
    private WorldOverlayMesh _tunnelGuide;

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
        _tunnelGuide = new WorldOverlayMesh(shader, "Underground placement", 1999);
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
            int2 size = BuildingFootprintUtility.GetEffectiveSize(candidate.FootprintSize, candidate.Direction);
            // 거부된 후보도 목록에 남으므로 끝 셀을 long으로 계산하고 int 범위를 벗어나면 표시하지 않는다.
            if (!BuildingToolGeometry.TryPosition((long)candidate.OriginPosition.x + size.x - 1,
                (long)candidate.OriginPosition.y + size.y - 1, out int2 end))
            {
                continue;
            }
            _outlines[i].enabled = true;
            Color color = !item.Validation.IsValid ? _blocked : item.Validation.HasGroundItems ? Color.yellow : _allowed;
            Rectangle(_outlines[i], candidate.OriginPosition, end, color);
            if (!item.ShowDirection)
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
        _selection.enabled = _tools.HasSelectionRectangle;
        if (_selection.enabled)
        {
            Rectangle(_selection, math.min(_tools.SelectionFirst, _tools.SelectionLast),
                math.max(_tools.SelectionFirst, _tools.SelectionLast),
                _tools.Mode == BuildingToolModeEnum.CopyRange ? Color.cyan : _blocked);
        }
    }

    private void DrawTunnelGuide()
    {
        if (!_tools.HasTunnelPreview) { _tunnelGuide.Hide(); return; }
        int2 start = _tools.TunnelStart;
        int2 end = _tools.TunnelEnd;
        var a = new Vector2(start.x, start.y);
        var b = new Vector2(end.x, end.y);
        bool allowed = _tools.Preview.Count == 2 && _tools.Preview[0].Validation.IsValid && _tools.Preview[1].Validation.IsValid;
        var color = allowed ? _allowed : _blocked;
        _tunnelGuide.Begin();
        _tunnelGuide.BorderedOutline(a - Vector2.one * 0.42f, a + Vector2.one * 0.42f, color,
            new Color(0.12f, 0.16f, 0.16f, 0.96f), dashed: false, thickness: 0.06f);
        _tunnelGuide.Line(a, b, color, dashed: true, thickness: 0.08f);
        _tunnelGuide.Publish();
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
        _tunnelGuide?.Dispose();
        _tunnelGuide = null;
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
