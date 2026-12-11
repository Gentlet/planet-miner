using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

internal enum PlanetMinerBackStage
{
    Modal,
    Editor,
    Selection,
    Overview,
    Pause
}

internal static class PlanetMinerBackNavigation
{
    private sealed class Handler
    {
        public VisualElement Root;
        public PlanetMinerBackStage Stage;
        public Func<bool> Execute;
    }

    private static readonly Dictionary<WorldInputController, List<Handler>> ByInput = new();

    public static void Register(MonoBehaviour owner, VisualElement root, PlanetMinerBackStage stage, Func<bool> execute)
    {
        var input = owner.GetComponent<WorldInputController>();
        var handler = new Handler { Root = root, Stage = stage, Execute = execute };
        root.RegisterCallback<AttachToPanelEvent>(_ => Add(input, handler));
        root.RegisterCallback<DetachFromPanelEvent>(_ => Remove(input, handler));
        if (root.panel != null)
        {
            Add(input, handler);
        }
    }

    public static bool HasOpenDropdown(WorldInputController input) =>
        FindDropdown(input) != null;

    public static bool TryHandle(WorldInputController input, bool dropdownWasOpen)
    {
        VisualElement dropdown = FindDropdown(input);
        if (dropdown != null)
        {
            VisualElement content = dropdown.Query<VisualElement>()
                .Where(element => element.userData is GenericDropdownMenu).First();
            if (content != null)
            {
                using var cancel = NavigationCancelEvent.GetPooled();
                cancel.target = content;
                content.SendEvent(cancel);
                return true;
            }
        }

        // 시스템 자체가 먼저 드롭다운을 닫은 키는 뒤의 창까지 닫지 않는다.
        if (dropdownWasOpen || dropdown != null)
        {
            return true;
        }

        if (!ByInput.TryGetValue(input, out List<Handler> handlers))
        {
            return false;
        }

        if (TryBlurTextInput(handlers) ||
            ExecuteStage(handlers, PlanetMinerBackStage.Modal) || ExecuteStage(handlers, PlanetMinerBackStage.Editor))
        {
            return true;
        }

        if (input.IsGameplayStartupBlocked())
        {
            return false;
        }

        if (input.TryGetComponent(out WorldConstructionController tools) && tools.isActiveAndEnabled &&
            tools.Mode != BuildingToolModeEnum.None)
        {
            tools.CancelTool();
            return true;
        }

        return ExecuteStage(handlers, PlanetMinerBackStage.Selection) ||
               ExecuteStage(handlers, PlanetMinerBackStage.Overview) ||
               ExecuteStage(handlers, PlanetMinerBackStage.Pause);
    }

    private static bool TryBlurTextInput(List<Handler> handlers)
    {
        foreach (Handler handler in handlers)
        {
            VisualElement focused = handler.Root.focusController?.focusedElement as VisualElement;
            if (focused == null || !handler.Root.Contains(focused))
            {
                continue;
            }
            for (VisualElement parent = focused; parent != null; parent = parent.parent)
            {
                if (parent.ClassListContains(TextInputBaseField<string>.ussClassName))
                {
                    focused.Blur();
                    return true;
                }
            }
        }
        return false;
    }

    private static bool ExecuteStage(List<Handler> handlers, PlanetMinerBackStage stage)
    {
        for (int i = handlers.Count - 1; i >= 0; i--)
        {
            Handler handler = handlers[i];
            if (handler.Stage == stage && handler.Root.enabledInHierarchy &&
                handler.Root.resolvedStyle.display != DisplayStyle.None && handler.Execute())
            {
                return true;
            }
        }
        return false;
    }

    private static VisualElement FindDropdown(WorldInputController input)
    {
        if (!ByInput.TryGetValue(input, out List<Handler> handlers))
        {
            return null;
        }

        for (int i = 0; i < handlers.Count; i++)
        {
            var root = handlers[i].Root.panel?.visualTree;
            if (root == null)
            {
                continue;
            }

            for (int childIndex = root.hierarchy.childCount - 1; childIndex >= 0; childIndex--)
            {
                VisualElement child = root.hierarchy[childIndex];
                if (child.ClassListContains(GenericDropdownMenu.ussClassName) &&
                    child.resolvedStyle.display != DisplayStyle.None && child.worldBound.height > 0f)
                {
                    return child;
                }
            }
        }
        return null;
    }

    private static void Add(WorldInputController input, Handler handler)
    {
        if (!ByInput.TryGetValue(input, out List<Handler> handlers))
        {
            handlers = new List<Handler>();
            ByInput.Add(input, handlers);
        }
        if (!handlers.Contains(handler))
        {
            handlers.Add(handler);
        }
    }

    private static void Remove(WorldInputController input, Handler handler)
    {
        if (ByInput.TryGetValue(input, out List<Handler> handlers) && handlers.Remove(handler) && handlers.Count == 0)
        {
            ByInput.Remove(input);
        }
    }
}
