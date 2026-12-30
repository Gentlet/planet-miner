using System;
using System.Collections.Generic;
using UnityEngine.InputSystem;

/// <summary>월드 카메라/건설 동작의 버튼 바인딩을 다룬다. 원본 에셋은 조회하고 비공개 복제본에만 override를 쓴다.</summary>
internal static class WorldInputBindingUtility
{
    private static readonly string[] ActionNames = BuildActionNames();

    internal static bool UsesPrimaryClick(string path) =>
        string.Equals(path, "<Mouse>/leftButton", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(path, "<Mouse>/press", StringComparison.OrdinalIgnoreCase);

    internal static bool UsesSecondaryClick(string path) =>
        string.Equals(path, "<Mouse>/rightButton", StringComparison.OrdinalIgnoreCase);

    internal static bool SameButton(string first, string second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase) ||
        (UsesPrimaryClick(first) && UsesPrimaryClick(second));

    private static string[] BuildActionNames()
    {
        var names = new string[WorldConstructionInput.ActionNames.Length + 2];
        names[0] = "Player/Move";
        names[1] = "Player/Sprint";
        for (int i = 0; i < WorldConstructionInput.ActionNames.Length; i++)
        {
            names[i + 2] = "Construction/" + WorldConstructionInput.ActionNames[i];
        }
        return names;
    }

    public static WorldInputBindingDescriptor[] Describe(InputActionAsset source, WorldInputBindingOverride[] overrides)
    {
        var descriptions = new List<WorldInputBindingDescriptor>();
        foreach (string actionName in ActionNames)
        {
            var action = source.FindAction(actionName, true);
            foreach (var binding in action.bindings)
            {
                if (!IsRebindable(binding))
                {
                    continue;
                }
                string id = binding.id.ToString();
                string path = binding.path;
                foreach (var replacement in overrides)
                {
                    if (Guid.TryParse(replacement.BindingId, out Guid overrideId) && overrideId == binding.id &&
                        replacement.OverridePath != null)
                    {
                        path = replacement.OverridePath;
                        break;
                    }
                }
                descriptions.Add(new WorldInputBindingDescriptor(id, actionName, binding.name, binding.path, path));
            }
        }
        return descriptions.ToArray();
    }

    public static bool TryApplyOverrides(InputActionAsset candidate, WorldInputBindingOverride[] overrides, out string error)
    {
        error = null;
        var seen = new HashSet<Guid>();
        foreach (var replacement in overrides)
        {
            if (!Guid.TryParse(replacement.BindingId, out Guid id) || !seen.Add(id))
            {
                error = "키 설정은 중복되지 않는 유효한 binding ID가 필요합니다.";
                return false;
            }
            if (!TryFindBinding(candidate, id, out var action, out int bindingIndex))
            {
                error = "현재 월드 입력의 Keyboard&Mouse 바인딩에 없는 ID입니다.";
                return false;
            }
            if (replacement.OverridePath == null)
            {
                continue;
            }
            if (replacement.OverridePath.Length > 0 && !IsButtonPath(replacement.OverridePath))
            {
                error = "키 설정은 Keyboard/Mouse의 단일 버튼 경로가 필요합니다.";
                return false;
            }
            action.ApplyBindingOverride(bindingIndex, replacement.OverridePath);
        }
        return true;
    }

    private static bool TryFindBinding(InputActionAsset source, Guid id, out InputAction action, out int index)
    {
        foreach (string name in ActionNames)
        {
            var candidate = source.FindAction(name, true);
            for (int i = 0; i < candidate.bindings.Count; i++)
            {
                if (candidate.bindings[i].id == id && IsRebindable(candidate.bindings[i]))
                {
                    action = candidate;
                    index = i;
                    return true;
                }
            }
        }
        action = null;
        index = -1;
        return false;
    }

    private static bool IsRebindable(InputBinding binding)
    {
        if (binding.isComposite)
        {
            return false;
        }
        if (string.IsNullOrEmpty(binding.groups))
        {
            return false;
        }
        foreach (string group in binding.groups.Split(';'))
        {
            if (string.Equals(group, "Keyboard&Mouse", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsButtonPath(string path)
    {
        // 레이아웃만 지정한 경로는 여러 버튼에 매칭된다. 고정 클릭 억제와 같은 이름만 허용한다.
        if (path.StartsWith("<Mouse>/", StringComparison.OrdinalIgnoreCase))
        {
            return UsesPrimaryClick(path) || UsesSecondaryClick(path) ||
                string.Equals(path, "<Mouse>/middleButton", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(path, "<Mouse>/backButton", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(path, "<Mouse>/forwardButton", StringComparison.OrdinalIgnoreCase);
        }

        const string keyboard = "<Keyboard>/";
        if (!path.StartsWith(keyboard, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        // 장치가 연결되기 전에도 저장 설정을 검증할 수 있도록 실제 키 이름을 레이아웃에서 찾는다.
        string name = path.Substring(keyboard.Length);
        foreach (var key in InputSystem.LoadLayout<Keyboard>().controls)
        {
            if (string.Equals(key.name.ToString(), name, StringComparison.OrdinalIgnoreCase))
            {
                return !key.isSynthetic && key.layout == "Key";
            }
        }
        return false;
    }
}
