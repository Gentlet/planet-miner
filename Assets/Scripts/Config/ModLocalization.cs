using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using UnityEngine;
using static PackFields;

internal enum ModLanguageEnum
{
    Original,
    Automatic,
    Korean,
    English
}

/// <summary>팩 한 개를 읽는 동안만 번역을 검증하고 이번 World에 전달할 표시 문자열을 선택한다.</summary>
internal static class ModLocalization
{
    internal static ModLanguageEnum PlatformLanguage(SystemLanguage system) => system switch
    {
        SystemLanguage.Korean => ModLanguageEnum.Korean,
        SystemLanguage.English => ModLanguageEnum.English,
        _ => ModLanguageEnum.Original
    };

    internal static string Code(ModLanguageEnum choice) => choice switch
    {
        ModLanguageEnum.Original => null,
        ModLanguageEnum.Automatic => "auto",
        ModLanguageEnum.Korean => "ko",
        ModLanguageEnum.English => "en",
        _ => throw new ArgumentOutOfRangeException(nameof(choice))
    };

    internal static ModLanguageEnum ReadChoice(JToken token) => RequireString(token) switch
    {
        "auto" => ModLanguageEnum.Automatic,
        "ko" => ModLanguageEnum.Korean,
        "en" => ModLanguageEnum.English,
        _ => throw new InvalidDataException($"{Location(token)} / 지원하지 않는 모드 언어입니다.")
    };

    // 원문과 선택하지 않은 언어까지 검증한 뒤에만 표시 필드를 교체한다. 키와 수치는 번역할 수 없다.
    internal static void Apply(JObject manifest, string package, string selectedCode)
    {
        if (manifest["translations"] == null) return;
        var translations = ObjectValue(manifest["translations"]);
        RequireFields(translations, "ko?", "en?");
        var targets = new Dictionary<string, JObject>(StringComparer.Ordinal) { ["@pack"] = manifest };
        foreach (string table in new[] { "items", "buildings", "fluids", "biomes", "recipes", "researches", "goals" })
        {
            if (manifest[table] == null) continue;
            foreach (var token in ArrayField(manifest, table))
            {
                var row = ObjectValue(token);
                if (row["id"] == null)
                {
                    throw new InvalidDataException($"{Location(row, "id")} / 필드 누락 / {package}의 영구 키를 id에 지정하세요.");
                }
                string key = RequireString(row["id"]);
                if (!key.StartsWith(package + ":", StringComparison.Ordinal) || !targets.TryAdd(key, row))
                {
                    throw new InvalidDataException($"{Location(row["id"])} / 이 팩의 고유한 키가 필요합니다. {key}");
                }
                if (row["displayName"] != null) Label(row["displayName"], default(FixedString128Bytes).Capacity);
                if (row["description"] != null) Label(row["description"], default(FixedString512Bytes).Capacity);
            }
        }
        if (manifest["title"] != null) Label(manifest["title"], 120);
        if (manifest["description"] != null) Label(manifest["description"], 500);

        var selected = new List<(JValue Target, string Text)>();
        foreach (var language in translations.Properties())
        {
            foreach (var entry in ObjectValue(language.Value).Properties())
            {
                if (!targets.TryGetValue(entry.Name, out var target))
                {
                    throw new InvalidDataException($"{Location(entry)} / 이 팩에 없는 번역 대상입니다. {entry.Name}");
                }
                var fields = ObjectValue(entry.Value);
                RequireFields(fields, "displayName?", "description?");
                if (!fields.HasValues)
                {
                    throw new InvalidDataException($"{Location(fields)} / displayName 또는 description이 필요합니다.");
                }
                foreach (var field in fields.Properties())
                {
                    bool isPack = entry.Name == "@pack";
                    bool isName = field.Name == "displayName";
                    string original = isPack && isName ? "title" : field.Name;
                    if (target[original] is not JValue value)
                    {
                        throw new InvalidDataException($"{Location(field)} / 원문에 {original} 필드가 없습니다.");
                    }
                    int capacity = isName ? default(FixedString128Bytes).Capacity : default(FixedString512Bytes).Capacity;
                    if (isPack) capacity = isName ? 120 : 500;
                    string text = Label(field.Value, capacity);
                    if (language.Name == selectedCode) selected.Add((value, text));
                }
            }
        }
        foreach (var (target, text) in selected) target.Value = text;
    }
}
