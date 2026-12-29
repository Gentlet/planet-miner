using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>타이틀에서 편집하는 선택 초안. 실행 중인 World의 불변 콘텐츠와 별개이며, 후보가 준비된 후에만 적용한다.</summary>
internal sealed class ModSelection
{
    private const string FileName = "disabled-mods.json";
    private readonly HashSet<string> _disabled;
    private readonly string _preferences;
    private readonly Func<ModSource[]> _rescan;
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
        var selected = Discover(directory);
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

    internal static ModSelection Discover(string directory, bool allowRecovery = false)
    {
        directory = Path.GetFullPath(directory);
        string parent = Path.GetDirectoryName(directory);
        var path = Path.Combine(parent, FileName);
        ModSource[] Scan() => ModSource.Local(directory)
            .OrderBy(source => source.SourceId, StringComparer.Ordinal).ToArray();
        var sources = Scan();
        try
        {
            return new ModSelection(sources, path, ReadDisabled(path), Scan);
        }
        catch (Exception error) when (allowRecovery && error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            // 손상된 설정을 자동 삭제하지 않는다. 관리 화면에서 새 선택을 적용하기 전까지 모든 팩을 끈 초안을 보여 준다.
            return new ModSelection(sources, path, sources.Select(row => row.SourceId), Scan)
            {
                Warning = $"모드 선택을 읽지 못했습니다. 다시 선택한 후 적용하세요. {error.Message}"
            };
        }
    }

    private ModSelection(ModSource[] sources, string path, IEnumerable<string> disabled, Func<ModSource[]> rescan)
    {
        Sources = Array.AsReadOnly(sources);
        _preferences = path;
        _rescan = rescan;
        _disabled = new HashSet<string>(disabled, StringComparer.Ordinal);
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

    private static IEnumerable<string> ReadDisabled(string path)
    {
        try
        {
            LocalContentLoader.CheckPath(new FileInfo(path));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return Array.Empty<string>();
        }
        if (new FileInfo(path).Length > 1024 * 1024)
        {
            throw new InvalidDataException("모드 선택 파일의 크기가 너무 큽니다.");
        }
        var list = JArray.Parse(File.ReadAllText(path));
        return list.Select(PackFields.RequireString).ToArray();
    }

    internal void Save()
    {
        var text = JsonConvert.SerializeObject(_disabled.OrderBy(id => id, StringComparer.Ordinal), Formatting.Indented);
        string temp = _preferences + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(text);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            if (File.Exists(_preferences))
            {
                LocalContentLoader.CheckPath(new FileInfo(_preferences));
                File.Replace(temp, _preferences, null);
            }
            else
            {
                File.Move(temp, _preferences);
            }
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }
}
