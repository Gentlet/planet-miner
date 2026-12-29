using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>타이틀에서 편집하는 선택 초안. 실행 중인 World의 불변 콘텐츠와 별개이며, 후보가 준비된 후에만 적용한다.</summary>
internal sealed class ModSelection
{
    private const string FileName = "disabled-mods.json";
    private readonly HashSet<string> _disabled;
    private readonly ModPreferenceFile _preferences;
    private readonly Func<ModSource[]> _rescan;
    private readonly ModLanguageEnum _platform;
    internal ModLanguageEnum Language { get; private set; }
    internal bool MatchingSave { get; private set; }
    private ContentPackSet _expected;
    internal readonly IReadOnlyList<ModSource> Sources;
    internal string Warning { get; private set; }

    internal static string DirectoryFor(string root) => Path.Combine(root, "Mods");

    internal static ModSelection Current(bool allowRecovery = false)
    {
        return Discover(DirectoryFor(UnityEngine.Application.persistentDataPath), allowRecovery);
    }

    // 슬롯 조회 작업에서는 Unity 객체에 접근하지 않고 선택된 팩의 버전과 이미지 포함 지문만 대조한다.
    internal static string CheckInstalled(string directory, ContentPackSet saved)
    {
        var selected = Discover(directory, false, ModLanguageEnum.Original);
        var images = new PackImageReader();
        var installed = new Dictionary<string, ContentPackSet.Pack>(StringComparer.Ordinal);
        foreach (var source in selected.Enabled)
        {
            if (installed.Count >= ContentPackSet.MaxPacks)
            {
                return $"팩 수 제한 {ContentPackSet.MaxPacks}개 초과";
            }
            var manifest = source.Read(images);
            var pack = new ContentPackSet.Pack(manifest.Id, manifest.Version, manifest.Digest, manifest.File, manifest.Files);
            if (!installed.TryAdd(pack.Id, pack))
            {
                return $"중복 팩 / {pack.Id}";
            }
        }
        return ContentPackSet.ComparePacks(saved, installed.Values.ToArray());
    }

    // 플랫폼 언어는 메인 스레드에서 편집/시작할 초안에만 넣는다. 슬롯 지문 조회에는 필요하지 않다.
    internal static ModSelection Discover(string directory, bool allowRecovery = false) =>
        Discover(directory, allowRecovery, ModLocalization.PlatformLanguage(UnityEngine.Application.systemLanguage));

    private static ModSelection Discover(string directory, bool allowRecovery, ModLanguageEnum platform)
    {
        directory = Path.GetFullPath(directory);
        string parent = Path.GetDirectoryName(directory);
        var path = Path.Combine(parent, FileName);
        ModSource[] Scan() => ModSource.Local(directory)
            .OrderBy(source => source.SourceId, StringComparer.Ordinal).ToArray();
        var sources = Scan();
        ModPreferenceFile preferences = null;
        try
        {
            preferences = new ModPreferenceFile(path);
            var (disabled, language) = ReadPreferences(preferences.Text);
            var selection = new ModSelection(sources, preferences, disabled, Scan, platform);
            selection.SetLanguage(language);
            return selection;
        }
        catch (Exception error) when (allowRecovery && error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            // 손상된 설정을 자동 삭제하지 않는다. 관리 화면에서 새 선택을 적용하기 전까지 모든 팩을 끈 초안을 보여 준다.
            string action = preferences == null ? "파일을 확인하고 새로고침하세요." : "다시 선택한 후 적용하세요.";
            return new ModSelection(sources, preferences, sources.Select(row => row.SourceId), Scan, platform)
            {
                Warning = $"모드 선택을 읽지 못했습니다. {action} {error.Message}"
            };
        }
    }

    private ModSelection(ModSource[] sources, ModPreferenceFile preferences, IEnumerable<string> disabled, Func<ModSource[]> rescan,
        ModLanguageEnum platform)
    {
        Sources = Array.AsReadOnly(sources);
        _preferences = preferences;
        _rescan = rescan;
        _platform = platform;
        _disabled = new HashSet<string>(disabled, StringComparer.Ordinal);
    }

    internal void SetLanguage(ModLanguageEnum language)
    {
        string code = ModLocalization.Code(language == ModLanguageEnum.Automatic ? _platform : language);
        Language = language;
        foreach (var source in Sources) source.TranslationCode = code;
    }

    internal IEnumerable<ModSource> Enabled => Sources.Where(IsEnabled);
    internal bool IsEnabled(ModSource source) => !_disabled.Contains(source.SourceId);
    internal void SetEnabled(ModSource source, bool active)
    {
        MatchingSave = false;
        _expected = null;
        if (active)
        {
            _disabled.Remove(source.SourceId);
        }
        else
        {
            _disabled.Add(source.SourceId);
        }
    }

    // 파일 탐색 순서로 중복 팩을 선택하지 않는다. 완전히 같은 버전과 내용의 후보가 하나일 때만 초안을 일괄 반영한다.
    internal void MatchSave(ContentPackSet saved)
    {
        var chosen = new HashSet<string>(StringComparer.Ordinal);
        var required = saved?.Packs ?? Array.Empty<ContentPackSet.Pack>();
        if (required.Count > 0)
        {
            var matches = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var pack in required)
            {
                matches[pack.Id] = new List<string>();
            }
            foreach (var source in Sources)
            {
                try
                {
                    var manifest = source.Read(new PackImageReader());
                    if (required.Any(p => p.Id == manifest.Id && p.Version == manifest.Version && p.Digest == manifest.Digest))
                    {
                        matches[manifest.Id].Add(source.SourceId);
                    }
                }
                catch (InvalidDataException)
                {
                    // 읽지 못한 팩은 저장과 일치할 수 없다. 목록의 개별 오류 표시는 유지한다.
                }
            }
            foreach (var pack in required)
            {
                var candidates = matches[pack.Id];
                if (candidates.Count == 0)
                {
                    throw new InvalidDataException($"저장과 일치하는 팩이 없습니다 / {pack.Id} {pack.Version}");
                }
                if (candidates.Count > 1)
                {
                    throw new InvalidDataException($"동일한 팩이 여러 곳에 있습니다. 한 개만 선택하세요 / {pack.Id}");
                }
                chosen.Add(candidates[0]);
            }
        }
        foreach (var source in Sources)
        {
            SetEnabled(source, chosen.Contains(source.SourceId));
        }
        MatchingSave = true;
        _expected = saved;
    }

    // 설정 화면을 연 뒤 모드 폴더 목록이 달라지면 이전 선택의 의미가 바뀐다. 후보 게시 직전 다시 대조한다.
    internal void ValidateCandidate(ContentPackSet candidate)
    {
        if (MatchingSave)
        {
            string mismatch = ContentPackSet.Incompatibility(_expected, candidate);
            if (mismatch != null)
            {
                throw new InvalidDataException($"저장과 다른 구성입니다. {mismatch}");
            }
        }
        var current = _rescan();
        if (!Sources.Select(source => source.Folder).SequenceEqual(current.Select(source => source.Folder), StringComparer.Ordinal))
        {
            throw new InvalidDataException("설치된 모드가 변경되었습니다. 새로고침 후 다시 선택하세요.");
        }

        var images = new PackImageReader();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in Enabled)
        {
            var manifest = source.Read(images);
            if (!ids.Add(manifest.Id) || candidate == null ||
                !candidate.Packs.Any(p => p.Id == manifest.Id && p.Version == manifest.Version && p.Digest == manifest.Digest))
            {
                throw new InvalidDataException($"{source.Label} / 검증 중 모드가 변경되었습니다. 다시 적용하세요.");
            }
        }
        if (ids.Count != (candidate?.Packs.Count ?? 0))
        {
            throw new InvalidDataException("검증 중 선택한 모드가 변경되었습니다.");
        }
    }

    private static (string[] Disabled, ModLanguageEnum Language) ReadPreferences(string text)
    {
        if (text == null)
        {
            return (Array.Empty<string>(), ModLanguageEnum.Original);
        }
        var root = JToken.Parse(text, new JsonLoadSettings
        {
            DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
        });
        if (root is JArray legacy)
        {
            return (legacy.Select(PackFields.RequireString).ToArray(), ModLanguageEnum.Original);
        }
        var data = PackFields.ObjectValue(root);
        PackFields.RequireFields(data, "format", "disabled", "language");
        if (PackFields.Integer(data["format"]) != 2)
        {
            throw new InvalidDataException("지원하지 않는 모드 선택 파일 형식입니다.");
        }
        var disabled = PackFields.ArrayField(data, "disabled").Select(PackFields.RequireString).ToArray();
        return (disabled, ModLocalization.ReadChoice(data["language"]));
    }

    internal void Save()
    {
        if (_preferences == null)
        {
            throw new InvalidDataException("기존 모드 선택 파일을 확인할 수 없습니다. 파일을 확인하고 새로고침하세요.");
        }
        // 선택된 팩과 표시 언어를 한 번에 교체한다. 원문 선택은 기존 배열 형식을 유지한다.
        var disabled = new JArray(_disabled.OrderBy(id => id, StringComparer.Ordinal));
        JToken preferences = Language == ModLanguageEnum.Original ? disabled : new JObject
        {
            ["format"] = 2, ["disabled"] = disabled, ["language"] = ModLocalization.Code(Language)
        };
        _preferences.Save(preferences.ToString(Formatting.Indented));
    }
}
