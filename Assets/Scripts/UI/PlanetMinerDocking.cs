using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

internal static class PlanetMinerDocking
{
    private const float DockGap = 12f;
    private static readonly Dictionary<IPanel, PanelDocks> Panels = new();

    private enum DockRole { Bottom, Top, Side }

    public static void RegisterBottom(VisualElement element) => new Registration(element, DockRole.Bottom);

    public static void RegisterTop(VisualElement element) => new Registration(element, DockRole.Top);

    public static void RegisterSide(VisualElement element) => new Registration(element, DockRole.Side);

    private sealed class Registration
    {
        private readonly VisualElement _element;
        private readonly DockRole _role;
        private IPanel _panel;
        private PanelDocks _docks;
        private VisualElement _layoutParent;

        public Registration(VisualElement element, DockRole role)
        {
            _element = element;
            _role = role;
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

            _docks.Elements(_role).Add(_element);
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
            _docks.Elements(_role).Remove(_element);
            if (_role == DockRole.Side)
            {
                _element.style.bottom = StyleKeyword.Null;
                _element.style.top = StyleKeyword.Null;
            }
            if (_docks.IsEmpty)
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
        private readonly List<VisualElement> _bottoms = new();
        private readonly List<VisualElement> _tops = new();
        private readonly List<VisualElement> _sides = new();

        public bool IsEmpty => _bottoms.Count == 0 && _tops.Count == 0 && _sides.Count == 0;

        public List<VisualElement> Elements(DockRole role) => role switch
        {
            DockRole.Bottom => _bottoms,
            DockRole.Top => _tops,
            _ => _sides
        };

        public void Refresh()
        {
            float hudTop = float.PositiveInfinity;
            foreach (VisualElement hud in _bottoms)
            {
                Rect bounds = hud.worldBound;
                if (hud.resolvedStyle.display != DisplayStyle.None &&
                    hud.resolvedStyle.visibility == Visibility.Visible &&
                    bounds.width > 0f && bounds.height > 0f && float.IsFinite(bounds.yMin))
                {
                    hudTop = Mathf.Min(hudTop, bounds.yMin);
                }
            }

            float headerBottom = float.NegativeInfinity;
            foreach (VisualElement header in _tops)
            {
                Rect bounds = header.worldBound;
                if (header.resolvedStyle.display != DisplayStyle.None &&
                    header.resolvedStyle.visibility == Visibility.Visible &&
                    bounds.width > 0f && bounds.height > 0f && float.IsFinite(bounds.yMax))
                {
                    headerBottom = Mathf.Max(headerBottom, bounds.yMax);
                }
            }

            foreach (VisualElement side in _sides)
            {
                StyleLength bottom = StyleKeyword.Null;
                StyleLength top = StyleKeyword.Null;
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

                if (parent != null && float.IsFinite(headerBottom))
                {
                    float offset = parent.WorldToLocal(new Vector2(0f, headerBottom)).y + DockGap;
                    if (float.IsFinite(offset))
                    {
                        top = Mathf.Max(76f, offset);
                    }
                }

                if (!side.style.bottom.Equals(bottom))
                {
                    side.style.bottom = bottom;
                }
                if (!side.style.top.Equals(top))
                {
                    side.style.top = top;
                }
            }
        }
    }
}
