using System;
using UnityEngine;

internal static class WorldInputSettingsPreferences
{
    private const string LegacyPreferenceKey = "PlanetMiner.WorldInput.v1";
    private const string PreferenceKey = "PlanetMiner.WorldInput.v2";
    private const int CurrentVersion = 2;
    private static readonly Guid RetiredDemolitionBinding = new("ecb2b1b5-0009-4cfb-bccc-b139a489dcf4");
    internal const float DefaultTextScale = 1f;
    internal const float MinTextScale = 0.9f;
    internal const float MaxTextScale = 1.35f;

    [Serializable]
    private sealed class SavedPreferences
    {
        public int Version;
        public WorldInputSettings Settings;
        public float TextScale;
    }

    public static string Load(WorldInputController input)
    {
        try
        {
            string key = PlayerPrefs.HasKey(PreferenceKey) ? PreferenceKey : LegacyPreferenceKey;
            if (!PlayerPrefs.HasKey(key))
            {
                return null;
            }

            var saved = JsonUtility.FromJson<SavedPreferences>(PlayerPrefs.GetString(key));
            int expectedVersion = key == PreferenceKey ? CurrentVersion : 1;
            if (saved == null || saved.Version != expectedVersion || saved.Settings == null)
            {
                return "저장한 조작 설정을 읽을 수 없습니다.";
            }
            float textScale = expectedVersion == 1 ? DefaultTextScale : saved.TextScale;
            if (!float.IsFinite(textScale) || textScale < MinTextScale || textScale > MaxTextScale)
            {
                return "저장한 UI 크기가 올바르지 않습니다.";
            }
            if (!TryApplySavedSettings(input, saved.Settings, out string error))
            {
                return $"저장한 설정을 불러오지 못했습니다. {error}";
            }
            PlanetMinerUi.SetTextScale(input, textScale);
            return "저장한 조작 설정을 불러왔습니다.";
        }
        catch (ArgumentException)
        {
            return "저장한 조작 설정을 읽을 수 없습니다.";
        }
        catch (PlayerPrefsException)
        {
            return "저장한 조작 설정을 읽을 수 없습니다.";
        }
    }

    internal static bool TryApplySavedSettings(WorldInputController input, WorldInputSettings settings, out string error)
    {
        // 예전 프로필에서 제거된 철거 키만 걸러 나머지 키와 카메라 설정을 함께 복원한다.
        if (settings.BindingOverrides != null)
        {
            settings.BindingOverrides = Array.FindAll(settings.BindingOverrides, binding =>
                !Guid.TryParse(binding.BindingId, out Guid id) || id != RetiredDemolitionBinding);
        }
        return input.TryApplySettings(settings, out error);
    }

    public static bool TrySave(WorldInputSettings settings, float textScale)
    {
        try
        {
            var saved = new SavedPreferences { Version = CurrentVersion, Settings = settings, TextScale = textScale };
            PlayerPrefs.SetString(PreferenceKey, JsonUtility.ToJson(saved));
            PlayerPrefs.Save();
            return true;
        }
        catch (PlayerPrefsException)
        {
            return false;
        }
    }
}
