using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

internal static class PlanetMinerDocking
{
    private const float DockGap = 12f;
    private static readonly Dictionary<IPanel, PanelDocks> Panels = new();

    public static void RegisterBottom(VisualElement element)
    {
        new Registration(element, isBottom: true);
    }

    public static void RegisterSide(VisualElement element)
    {
        new Registration(element, isBottom: false);
    }

    private sealed class Registration
    {
        private readonly VisualElement _element;
        private readonly bool _isBottom;
        private IPanel _panel;
        private PanelDocks _docks;
        private VisualElement _layoutParent;

        public Registration(VisualElement element, bool isBottom)
        {
            _element = element;
            _isBottom = isBottom;
            element.RegisterCallback<AttachToPanelEvent>(OnAttach);
            element.RegisterCallback<DetachFromPanelEvent>(OnDetach);
            Attach(element.panel);
        }

        private void OnAttach(AttachToPanelEvent evt)
        {
            Attach(evt.destinationPanel);
        }

        private void OnDetach(DetachFromPanelEvent evt)
        {
            if (evt.originPanel == _panel)
            {
                Detach();
            }
        }

        private void Attach(IPanel panel)
        {
            if (panel == _panel)
            {
                return;
            }

            Detach();
            if (panel == null)
            {
                return;
            }

            _panel = panel;
            if (!Panels.TryGetValue(panel, out _docks))
            {
                _docks = new PanelDocks();
                Panels.Add(panel, _docks);
            }

            (_isBottom ? _docks.Bottoms : _docks.Sides).Add(_element);
            _element.RegisterCallback<GeometryChangedEvent>(OnGeometryChanged);
            BindLayoutParent();
            _docks.Refresh();
        }

        private void Detach()
        {
            if (_panel == null)
            {
                return;
            }

            _element.UnregisterCallback<GeometryChangedEvent>(OnGeometryChanged);
            _layoutParent?.UnregisterCallback<GeometryChangedEvent>(OnGeometryChanged);
            _layoutParent = null;
            (_isBottom ? _docks.Bottoms : _docks.Sides).Remove(_element);
            if (!_isBottom)
            {
                _element.style.bottom = StyleKeyword.Null;
            }
            if (_docks.Bottoms.Count == 0 && _docks.Sides.Count == 0)
            {
                Panels.Remove(_panel);
            }
            _docks.Refresh();
            _docks = null;
            _panel = null;
        }

        private void OnGeometryChanged(GeometryChangedEvent evt)
        {
            if (_docks == null)
            {
                return;
            }

            BindLayoutParent();
            _docks.Refresh();
        }

        private void BindLayoutParent()
        {
            VisualElement parent = _element.parent;
            if (parent == _layoutParent)
            {
                return;
            }

            _layoutParent?.UnregisterCallback<GeometryChangedEvent>(OnGeometryChanged);
            _layoutParent = parent;
            _layoutParent?.RegisterCallback<GeometryChangedEvent>(OnGeometryChanged);
        }
    }

    private sealed class PanelDocks
    {
        public readonly List<VisualElement> Bottoms = new();
        public readonly List<VisualElement> Sides = new();

        public void Refresh()
        {
            float hudTop = float.PositiveInfinity;
            foreach (VisualElement hud in Bottoms)
            {
                Rect bounds = hud.worldBound;
                if (hud.resolvedStyle.display != DisplayStyle.None &&
                    hud.resolvedStyle.visibility == Visibility.Visible &&
                    bounds.width > 0f && bounds.height > 0f && float.IsFinite(bounds.yMin))
                {
                    hudTop = Mathf.Min(hudTop, bounds.yMin);
                }
            }

            foreach (VisualElement side in Sides)
            {
                StyleLength bottom = StyleKeyword.Null;
                VisualElement parent = side.parent;
                if (float.IsFinite(hudTop) && parent != null)
                {
                    // 여러 UIDocument가 공유하는 패널 좌표를 측면 패널의 부모 좌표로 맞춘다.
                    float hudLocalTop = parent.WorldToLocal(new Vector2(0f, hudTop)).y;
                    float offset = parent.layout.height - hudLocalTop + DockGap;
                    if (float.IsFinite(offset))
                    {
                        bottom = Mathf.Max(0f, offset);
                    }
                }

                if (!side.style.bottom.Equals(bottom))
                {
                    side.style.bottom = bottom;
                }
            }
        }
    }
}
