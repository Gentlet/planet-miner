using System.Collections;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

public sealed class PlanetMinerDockingTests
{
    [UnityTest]
    public IEnumerator SideDocksFollowHudGeometryAndRestoreFallbackOnDetach()
    {
        var window = ScriptableObject.CreateInstance<DockingTestWindow>();
        window.position = new Rect(100, 100, 780, 620);
        window.Show();
        try
        {
            var style = Resources.Load<StyleSheet>("UI/PlanetMiner");
            Assert.IsNotNull(style);
            VisualElement root = window.rootVisualElement;
            VisualElement leftRoot = AddDocumentRoot(root, style);
            VisualElement rightRoot = AddDocumentRoot(root, style);

            VisualElement left = PlanetMinerUi.Panel("pm-dock-left");
            PlanetMinerDocking.RegisterSide(left);
            leftRoot.Add(left);
            VisualElement right = PlanetMinerUi.Panel("pm-dock-right");
            rightRoot.Add(right);
            PlanetMinerDocking.RegisterSide(right);
            yield return null;
            yield return null;
            AssertFallback(left, right);

            VisualElement hudRoot = AddDocumentRoot(root, style);
            VisualElement hud = PlanetMinerUi.Panel("pm-dock-bottom");
            var content = new VisualElement();
            content.style.height = 140f;
            hud.Add(content);
            hudRoot.Add(hud);
            PlanetMinerDocking.RegisterBottom(hud);
            yield return null;
            yield return null;
            AssertGap(hud, left, right);
            float previousBottomGap = ReadBottomGap(left);

            content.style.height = 200f;
            yield return null;
            yield return null;
            AssertGap(hud, left, right);
            Assert.That(ReadBottomGap(left), Is.EqualTo(previousBottomGap + 60f).Within(1f));

            rightRoot.style.top = 20f;
            rightRoot.style.bottom = 24f;
            yield return null;
            yield return null;
            AssertGap(hud, left, right);

            left.RemoveFromHierarchy();
            Assert.That(left.style.bottom.keyword, Is.EqualTo(StyleKeyword.Null));
            leftRoot.Add(left);
            yield return null;
            yield return null;
            AssertGap(hud, left, right);

            hudRoot.RemoveFromHierarchy();
            yield return null;
            yield return null;
            AssertFallback(left, right);
            root.Add(hudRoot);
            yield return null;
            yield return null;
            AssertGap(hud, left, right);
        }
        finally
        {
            window.Close();
        }
    }

    [UnityTest]
    public IEnumerator SideDockMovesBelowGrowingTopHudAndReleasesOnDetach()
    {
        var window = ScriptableObject.CreateInstance<DockingTestWindow>();
        window.position = new Rect(100, 100, 780, 620);
        window.Show();
        try
        {
            var style = Resources.Load<StyleSheet>("UI/PlanetMiner");
            var headerRoot = AddDocumentRoot(window.rootVisualElement, style);
            var sideRoot = AddDocumentRoot(window.rootVisualElement, style);
            VisualElement header = PlanetMinerUi.Panel("pm-dock-top-right");
            VisualElement side = PlanetMinerUi.Panel("pm-dock-right");
            header.style.width = 130f;
            header.style.height = 96f;
            side.style.width = 250f;
            headerRoot.Add(header);
            sideRoot.Add(side);
            PlanetMinerDocking.RegisterTop(header);
            PlanetMinerDocking.RegisterSide(side);
            yield return null;
            yield return null;
            ValidateLayout(side);
            Assert.That(ReadBounds(side).yMin - ReadBounds(header).yMax, Is.EqualTo(12f).Within(1f));

            header.style.height = 120f;
            yield return null;
            yield return null;
            Assert.That(ReadBounds(side).yMin - ReadBounds(header).yMax, Is.EqualTo(12f).Within(1f));

            header.RemoveFromHierarchy();
            yield return null;
            yield return null;
            Assert.That(side.style.top.keyword, Is.EqualTo(StyleKeyword.Null));
            Assert.That(ReadBounds(side).yMin - ReadBounds(sideRoot).yMin, Is.EqualTo(76f).Within(1f));
        }
        finally
        {
            window.Close();
        }
    }

    private static VisualElement AddDocumentRoot(VisualElement parent, StyleSheet style)
    {
        var root = new VisualElement();
        root.AddToClassList("pm-ui");
        root.styleSheets.Add(style);
        parent.Add(root);
        return root;
    }

    private static void AssertGap(VisualElement hud, VisualElement left, VisualElement right)
    {
        ValidateLayout(hud);
        Rect hudBounds = ReadBounds(hud);
        Assert.That(hudBounds.height, Is.GreaterThan(128f));
        Assert.That(hudBounds.yMin - ReadBounds(left).yMax, Is.EqualTo(12f).Within(1f));
        Assert.That(hudBounds.yMin - ReadBounds(right).yMax, Is.EqualTo(12f).Within(1f));
    }

    private static void AssertFallback(VisualElement left, VisualElement right)
    {
        ValidateLayout(left);
        Assert.That(left.style.bottom.keyword, Is.EqualTo(StyleKeyword.Null));
        Assert.That(right.style.bottom.keyword, Is.EqualTo(StyleKeyword.Null));
        Assert.That(ReadBottomGap(left), Is.EqualTo(128f).Within(1f));
        Assert.That(ReadBottomGap(right), Is.EqualTo(128f).Within(1f));
    }

    private static void ValidateLayout(VisualElement element)
    {
        Assert.That(element.panel, Is.Not.Null);
        element.panel.Pick(Vector2.zero);
    }

    private static float ReadBottomGap(VisualElement side)
    {
        Assert.That(side.resolvedStyle.position, Is.EqualTo(Position.Absolute));
        Assert.That(side.parent, Is.Not.Null);
        return ReadBounds(side.parent).yMax - ReadBounds(side).yMax;
    }

    private static Rect ReadBounds(VisualElement element)
    {
        Rect bounds = element.worldBound;
        Assert.That(float.IsFinite(bounds.yMin) && float.IsFinite(bounds.yMax), Is.True, "Finite vertical bounds required.");
        Assert.That(bounds.width, Is.GreaterThan(0f));
        Assert.That(bounds.height, Is.GreaterThan(0f));
        return bounds;
    }

    public sealed class DockingTestWindow : EditorWindow
    {
    }
}
