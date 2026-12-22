using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

internal static class PlanetMinerUi
{
    private static readonly Dictionary<WorldInputController, GameplayDocuments> DocumentsByInput = new();

    public static UIDocument CreateDocument(MonoBehaviour owner, PanelSettings settings, string name, int sortingOrder,
        bool isGameplay = true)
    {
        var documentObject = new GameObject(name) { hideFlags = HideFlags.DontSave };
        documentObject.SetActive(false);
        documentObject.transform.SetParent(owner.transform, false);

        var document = documentObject.AddComponent<UIDocument>();
        document.sortingOrder = sortingOrder;
        var input = owner.GetComponent<WorldInputController>();
        document.panelSettings = documentObject.AddComponent<PlanetMinerPanelLease>().Initialize(input, settings);
        documentObject.AddComponent<WorldInputUiBlocker>().Initialize(input);
        documentObject.SetActive(true);

        VisualElement root = document.rootVisualElement;
        root.pickingMode = PickingMode.Ignore;
        root.AddToClassList("pm-ui");
        root.RegisterCallback<GeometryChangedEvent>(evt =>
        {
            if (evt.newRect.width > 0f && evt.newRect.height > 0f)
            {
                root.EnableInClassList("pm-ui--compact", evt.newRect.width < 1680f || evt.newRect.height < 840f);
            }
        });
        StyleSheet style = Resources.Load<StyleSheet>("UI/PlanetMiner");
        if (style != null)
        {
            root.styleSheets.Add(style);
        }

        if (isGameplay)
        {
            RegisterGameplayDocument(input, root);
        }
        return document;
    }

    public static void ReleaseDocument(GameObject documentObject)
    {
        // 오브젝트 파괴가 지연되더라도 입력 차단 등록은 즉시 해제한다.
        documentObject.SetActive(false);
        UnityObjectLifecycleUtility.DestroyOwned(documentObject);
    }

    public static void SetGameplayPresentation(WorldInputController input, VisualElement sessionRoot, bool visible,
        bool interactive)
    {
        GetGameplayDocuments(input).SetPresentation(sessionRoot, visible, interactive);
    }

    public static void ReleaseGameplayPresentation(WorldInputController input, VisualElement sessionRoot)
    {
        if (DocumentsByInput.TryGetValue(input, out GameplayDocuments documents))
        {
            documents.ReleaseSession(sessionRoot);
        }
    }

    public static void RegisterBackHandler(MonoBehaviour owner, VisualElement root, PlanetMinerBackStage stage,
        Func<bool> execute) => PlanetMinerBackNavigation.Register(owner, root, stage, execute);

    public static void AttachTooltip(VisualElement source, Func<string> text) => PlanetMinerTooltip.Attach(source, text);

    public static void SetTextScale(WorldInputController input, float scale) => PlanetMinerPanelLease.SetScale(input, scale);

    public static float GetTextScale(WorldInputController input) => PlanetMinerPanelLease.GetScale(input);

    public static VisualElement Panel(string className = null, string name = null)
    {
        var panel = new VisualElement { name = name };
        panel.AddToClassList("pm-panel");
        panel.AddToClassList(WorldInputUiBlocker.BlockingUiClass);
        AddClass(panel, className);
        return panel;
    }

    public static VisualElement Section(VisualElement parent, string title)
    {
        var section = new VisualElement();
        section.AddToClassList("pm-section");
        if (!string.IsNullOrEmpty(title))
        {
            section.Add(Text(title, "pm-section__title"));
        }
        parent.Add(section);
        return section;
    }

    public static Label Text(string text, string className = null, string name = null)
    {
        var label = new Label(text) { name = name, pickingMode = PickingMode.Ignore };
        label.AddToClassList("pm-text");
        AddClass(label, className);
        return label;
    }

    public static Button Button(string text, Action click, string className = null, string name = null)
    {
        var button = new Button(click) { text = text, name = name };
        button.AddToClassList("pm-button");
        AddClass(button, className);
        return button;
    }

    public static void Show(VisualElement element, bool visible)
    {
        element.EnableInClassList("pm-hidden", !visible);
    }

    private static void AddClass(VisualElement element, string className)
    {
        if (!string.IsNullOrEmpty(className))
        {
            element.AddToClassList(className);
        }
    }

    private static void RegisterGameplayDocument(WorldInputController input, VisualElement root)
    {
        root.RegisterCallback<AttachToPanelEvent>(_ => GetGameplayDocuments(input).Add(root));
        root.RegisterCallback<DetachFromPanelEvent>(_ =>
        {
            if (DocumentsByInput.TryGetValue(input, out GameplayDocuments documents))
            {
                documents.Remove(root);
            }
        });

        if (root.panel != null)
        {
            GetGameplayDocuments(input).Add(root);
        }
    }

    private static GameplayDocuments GetGameplayDocuments(WorldInputController input)
    {
        if (!DocumentsByInput.TryGetValue(input, out GameplayDocuments documents))
        {
            documents = new GameplayDocuments(input);
            DocumentsByInput.Add(input, documents);
        }
        return documents;
    }

    private sealed class GameplayDocuments
    {
        private readonly WorldInputController _input;
        private readonly HashSet<VisualElement> _roots = new();
        private VisualElement _sessionRoot;
        private bool _visible = true;
        private bool _interactive = true;

        public GameplayDocuments(WorldInputController input)
        {
            _input = input;
            _input.GameplayStartupBlockChanged += ApplyToRoots;
        }

        public void Add(VisualElement root)
        {
            _roots.Add(root);
            Apply(root, _input.IsGameplayStartupBlocked());
        }

        public void Remove(VisualElement root)
        {
            _roots.Remove(root);
            RemoveEmptyRegistration();
        }

        public void SetPresentation(VisualElement sessionRoot, bool visible, bool interactive)
        {
            bool newOwner = _sessionRoot != sessionRoot;
            if (newOwner)
            {
                _sessionRoot?.UnregisterCallback<DetachFromPanelEvent>(OnSessionDetach);
                _sessionRoot = sessionRoot;
                _sessionRoot.RegisterCallback<DetachFromPanelEvent>(OnSessionDetach);
            }
            if (!newOwner && _visible == visible && _interactive == interactive)
            {
                return;
            }

            _visible = visible;
            _interactive = interactive;
            ApplyToRoots();
            if (!_interactive)
            {
                CancelPanelDropdowns(sessionRoot);
                sessionRoot.Focus();
            }
        }

        public void ReleaseSession(VisualElement sessionRoot)
        {
            if (sessionRoot == null || _sessionRoot != sessionRoot)
            {
                return;
            }

            _sessionRoot.UnregisterCallback<DetachFromPanelEvent>(OnSessionDetach);
            _sessionRoot = null;
            _visible = true;
            _interactive = true;
            ApplyToRoots();
            RemoveEmptyRegistration();
        }

        private void OnSessionDetach(DetachFromPanelEvent evt)
        {
            ReleaseSession((VisualElement)evt.target);
        }

        private void ApplyToRoots()
        {
            bool startupBlocked = _input.IsGameplayStartupBlocked();
            foreach (VisualElement root in _roots)
            {
                Apply(root, startupBlocked);
            }
        }

        private void Apply(VisualElement root, bool startupBlocked)
        {
            root.style.display = _visible && !startupBlocked
                ? new StyleEnum<DisplayStyle>(StyleKeyword.Null)
                : new StyleEnum<DisplayStyle>(DisplayStyle.None);
            root.SetEnabled(_interactive && !startupBlocked);
            if (!_interactive || startupBlocked)
            {
                PlanetMinerTooltip.HideIn(root);
            }
        }

        private void RemoveEmptyRegistration()
        {
            if (_sessionRoot == null && _roots.Count == 0)
            {
                _input.GameplayStartupBlockChanged -= ApplyToRoots;
                DocumentsByInput.Remove(_input);
            }
        }

        private static void CancelPanelDropdowns(VisualElement sessionRoot)
        {
            VisualElement panelRoot = sessionRoot.panel?.visualTree;
            if (panelRoot == null)
            {
                return;
            }

            // 화면 공간 드롭다운은 UIDocument 밖의 패널 루트에도 붙으므로 취소 이벤트로 닫는다.
            var dropdowns = panelRoot.Query<VisualElement>(className: GenericDropdownMenu.ussClassName).ToList();
            foreach (VisualElement dropdown in dropdowns)
            {
                if (sessionRoot.Contains(dropdown))
                {
                    continue;
                }
                VisualElement content = dropdown.Query<VisualElement>()
                    .Where(element => element.userData is GenericDropdownMenu).First();
                if (content != null)
                {
                    using var cancel = NavigationCancelEvent.GetPooled();
                    cancel.target = content;
                    content.SendEvent(cancel);
                }
            }
        }
    }
}
