using System;
using UnityEngine;

internal static class WorldInputSettingsPreferences
{
    private const string PreferenceKey = "PlanetMiner.WorldInput.v1";
    private const int CurrentVersion = 1;

    [Serializable]
    private sealed class SavedPreferences
    {
        public int Version;
        public WorldInputSettings Settings;
    }

    public static string Load(WorldInputController input)
    {
        try
        {
            if (!PlayerPrefs.HasKey(PreferenceKey))
            {
                return null;
            }

            var saved = JsonUtility.FromJson<SavedPreferences>(PlayerPrefs.GetString(PreferenceKey));
            if (saved == null || saved.Version != CurrentVersion || saved.Settings == null)
            {
                return "저장한 조작 설정을 읽을 수 없습니다.";
            }
            return input.TryApplySettings(saved.Settings, out string error)
                ? "저장한 조작 설정을 불러왔습니다."
                : $"저장한 설정을 불러오지 못했습니다. {error}";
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

    public static bool TrySave(WorldInputSettings settings)
    {
        try
        {
            var saved = new SavedPreferences { Version = CurrentVersion, Settings = settings };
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
