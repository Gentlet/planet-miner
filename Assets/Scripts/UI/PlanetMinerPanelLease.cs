using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.UIElements;

/// <summary>같은 입력 소유자의 UIDocument가 공유하는 화면 설정 복제본을 관리한다.</summary>
internal sealed class PlanetMinerPanelLease : MonoBehaviour
{
    private sealed class InputPanels
    {
        public readonly Dictionary<PanelSettings, SettingsGroup> Groups = new();
        public float TextScale = 1f;
    }

    private sealed class SettingsGroup
    {
        public PanelSettings Original;
        public PanelSettings Clone;
        public InputPanels Owner;
        public int References;
        public int LastWidth = -1;
        public float LastScale;
    }

    private static readonly ConditionalWeakTable<WorldInputController, InputPanels> Owners = new();
    private SettingsGroup _group;

    internal PanelSettings Initialize(WorldInputController input, PanelSettings original)
    {
        InputPanels owner = Owners.GetValue(input, _ => new InputPanels());
        if (!owner.Groups.TryGetValue(original, out _group))
        {
            PanelSettings clone = Instantiate(original);
            clone.name = original.name + " (runtime)";
            clone.hideFlags = HideFlags.HideAndDontSave;
            _group = new SettingsGroup { Original = original, Clone = clone, Owner = owner };
            owner.Groups.Add(original, _group);
        }

        _group.References++;
        UpdateScale(_group);
        return _group.Clone;
    }

    internal static float GetScale(WorldInputController input) => Owners.GetValue(input, _ => new InputPanels()).TextScale;

    internal static void SetScale(WorldInputController input, float scale)
    {
        InputPanels owner = Owners.GetValue(input, _ => new InputPanels());
        owner.TextScale = float.IsFinite(scale) ? Mathf.Clamp(scale, 0.9f, 1.35f) : 1f;
        foreach (SettingsGroup group in owner.Groups.Values)
        {
            UpdateScale(group);
        }
    }

    private void LateUpdate()
    {
        if (_group != null)
        {
            UpdateScale(_group);
        }
    }

    private static void UpdateScale(SettingsGroup group)
    {
        if (group.Original.scaleMode != PanelScaleMode.ScaleWithScreenSize)
        {
            return;
        }

        int width = Screen.width;
        float scale = group.Owner.TextScale;
        if (width == group.LastWidth && Mathf.Approximately(scale, group.LastScale))
        {
            return;
        }

        Vector2Int original = group.Original.referenceResolution;
        // 보통 데스크톱 폭에서 지나치게 작은 UI를 막되 800px 미만에서는 화면 안에 남길 공간을 우선한다.
        float narrowFloor = Application.isPlaying && width >= 800 && width < original.x
            ? Mathf.Max(1f, 0.78f * original.x / width)
            : 1f;
        float referenceRatio = 1f / (narrowFloor * scale);
        group.Clone.referenceResolution = new Vector2Int(
            Mathf.Max(1, Mathf.RoundToInt(original.x * referenceRatio)),
            Mathf.Max(1, Mathf.RoundToInt(original.y * referenceRatio)));
        group.LastWidth = width;
        group.LastScale = scale;
    }

    private void OnDestroy()
    {
        if (_group != null && --_group.References == 0)
        {
            _group.Owner.Groups.Remove(_group.Original);
            UnityObjectLifecycleUtility.DestroyOwned(_group.Clone);
        }
        _group = null;
    }
}
