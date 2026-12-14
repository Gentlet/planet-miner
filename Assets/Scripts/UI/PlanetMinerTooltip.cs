using System;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.UIElements;

internal sealed class PlanetMinerTooltip
{
    private static readonly ConditionalWeakTable<VisualElement, PlanetMinerTooltip> Presenters = new();
    private readonly VisualElement _root;
    private readonly Label _label;
    private VisualElement _source;
    private Func<string> _text;
    private Rect _sourceBounds;
    private IVisualElementScheduledItem _scheduled;
    private IVisualElementScheduledItem _visibilityCheck;

    private PlanetMinerTooltip(VisualElement root)
    {
        _root = root;
        _label = PlanetMinerUi.Text(string.Empty, "pm-tooltip", "pm-tooltip");
        PlanetMinerUi.Show(_label, false);
        root.Add(_label);
        root.RegisterCallback<DetachFromPanelEvent>(_ => Hide());
        root.RegisterCallback<GeometryChangedEvent>(_ => Hide());
    }

    public static void Attach(VisualElement source, Func<string> text)
    {
        PlanetMinerTooltip owner = null;
        void Show()
        {
            owner = Find(source);
            owner?.Schedule(source, text);
        }
        void Dismiss()
        {
            if (owner?._source == source)
            {
                owner.Hide();
            }
        }

        source.RegisterCallback<PointerEnterEvent>(_ => Show());
        source.RegisterCallback<FocusInEvent>(_ => Show());
        source.RegisterCallback<PointerLeaveEvent>(_ => Dismiss());
        source.RegisterCallback<FocusOutEvent>(_ => Dismiss());
        source.RegisterCallback<DetachFromPanelEvent>(_ => Dismiss());
    }

    private static PlanetMinerTooltip Find(VisualElement source)
    {
        for (VisualElement root = source.parent; root != null; root = root.parent)
        {
            if (root.ClassListContains("pm-ui"))
            {
                return Presenters.GetValue(root, element => new PlanetMinerTooltip(element));
            }
        }
        return null;
    }

    public static void HideIn(VisualElement root)
    {
        if (Presenters.TryGetValue(root, out PlanetMinerTooltip presenter))
        {
            presenter.Hide();
        }
    }

    private void Schedule(VisualElement source, Func<string> text)
    {
        Hide();
        _source = source;
        _sourceBounds = source.worldBound;
        _text = text;
        _scheduled = _root.schedule.Execute(Display).StartingIn(320);
    }

    private void Display()
    {
        _scheduled = null;
        if (!SourceIsVisible())
        {
            Hide();
            return;
        }

        string text = _text();
        if (string.IsNullOrWhiteSpace(text))
        {
            Hide();
            return;
        }

        _label.text = text;
        _label.style.maxWidth = Mathf.Min(330f, _root.layout.width - 20f);
        Vector2 point = _root.WorldToLocal(new Vector2(_source.worldBound.xMin, _source.worldBound.yMax));
        float x = Mathf.Clamp(point.x, 8f, Mathf.Max(8f, _root.layout.width - 340f));
        float y = point.y + 6f < _root.layout.height - 74f ? point.y + 6f : point.y - _source.layout.height - 66f;
        _label.style.left = x;
        _label.style.top = Mathf.Max(8f, y);
        _label.BringToFront();
        PlanetMinerUi.Show(_label, true);
        _visibilityCheck = _root.schedule.Execute(CheckVisibleSource).Every(80);
    }

    private void CheckVisibleSource()
    {
        if (!SourceIsVisible())
        {
            Hide();
            return;
        }
        string text = _text();
        if (string.IsNullOrWhiteSpace(text))
        {
            Hide();
            return;
        }
        _label.text = text;
    }

    private bool SourceIsVisible()
    {
        if (_source == null || _source.panel == null || _source.panel != _root.panel ||
            !_source.enabledInHierarchy || _source.worldBound != _sourceBounds)
        {
            return false;
        }
        for (VisualElement element = _source; element != null; element = element.parent)
        {
            // 스크롤이 끝나도 포커스가 유지된 항목은 뷰포트 밖에서 툴팁을 띄울 수 있다.
            if (element is ScrollView scroll && !scroll.contentViewport.worldBound.Overlaps(_sourceBounds))
            {
                return false;
            }
            if (element.resolvedStyle.display == DisplayStyle.None || element.resolvedStyle.visibility != Visibility.Visible)
            {
                return false;
            }
        }
        return true;
    }

    private void Hide()
    {
        _scheduled?.Pause();
        _scheduled = null;
        _visibilityCheck?.Pause();
        _visibilityCheck = null;
        _source = null;
        _text = null;
        PlanetMinerUi.Show(_label, false);
    }
}
