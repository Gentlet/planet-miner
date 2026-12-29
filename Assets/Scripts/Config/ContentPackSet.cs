using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

/// <summary>한 World의 팩 구성. 저장 작업 스레드에는 Unity 객체 대신 불변 문자열과 조회표만 전달한다.</summary>
internal sealed class ContentPackSet
{
    internal const int MaxPacks = 64;
    internal const int MaxDefinitions = 512;

    internal static void ValidateIdentity(string id, string version, string source, string versionSource = null)
    {
        if (id == "base" || !Regex.IsMatch(id ?? "", @"\A[a-z][a-z0-9_]{0,47}\z"))
        {
            throw new InvalidDataException($"{source} / 잘못된 팩 id '{id}' / example_pack처럼 영문 소문자로 시작하고 소문자, 숫자, 밑줄만 48자까지 쓰세요. base는 예약 이름입니다.");
        }
        if (!Regex.IsMatch(version ?? "", @"\A[0-9]{1,6}\.[0-9]{1,6}\.[0-9]{1,6}\z"))
        {
            throw new InvalidDataException($"{versionSource ?? source} / {id} version 오류 / 1.0.0처럼 각 1~6자리 숫자 세 묶음을 점으로 구분하세요.");
        }
    }

    internal static bool IsDigest(string digest) => Regex.IsMatch(digest ?? "", @"\A[0-9a-f]{64}\z");

    internal readonly struct Pack
    {
        internal readonly string Id;
        internal readonly string Version;
        internal readonly string Digest;
        internal readonly PackFileIndex Files;

        internal Pack(string id, string version, string digest, string source, PackFileIndex files = null)
        {
            ValidateIdentity(id, version, source);
            if (!IsDigest(digest))
            {
                throw new InvalidDataException($"{source}: {id} SHA256 오류");
            }
            Id = id;
            Version = version;
            Digest = digest;
            Files = files;
        }
    }

    private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> _keys = new();
    // 기존 품목 다음부터 등록된 팩 품목만 연속으로 배정한다. 번호와 키의 왕복은 저장에서도 같은 순서를 따른다.
    private readonly List<int> _itemIds = new();
    private readonly Dictionary<int, ItemIndex> _itemTypes = new();
    // 팩의 외부 유체 또는 바이옴 키가 저장 형식 선택에 영향을 준다.
    internal bool HasWorldKeys { get; }
    internal int GoalCount { get; }
    internal bool HasGoals => GoalCount > 0;
    internal int ItemCount => _itemIds.Count;
    internal IReadOnlyList<Pack> Packs { get; }
    internal IReadOnlyList<string> Keys { get; }

    internal ContentPackSet(IEnumerable<Pack> packs, IEnumerable<string> keys)
    {
        Packs = Array.AsReadOnly(packs.OrderBy(p => p.Id, StringComparer.Ordinal).ToArray());
        Keys = Array.AsReadOnly(keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        var packages = new HashSet<string>(Packs.Select(p => p.Id), StringComparer.Ordinal);
        if (Packs.Count < 1 || Packs.Count > MaxPacks || packages.Count != Packs.Count ||
            Keys.Count < 1 || Keys.Count > MaxDefinitions)
        {
            throw new InvalidDataException("팩 또는 콘텐츠 수가 잘못되었습니다.");
        }

        // 기존 ECS API에서만 사용하는 종류별 번호다. 파일에는 키를 쓰고 매번 정렬된 키로 재구성한다.
        var next = new Dictionary<ContentKindEnum, int>();
        foreach (string key in Keys)
        {
            string package = key?.Split(':')[0];
            if (key == null || key.Length > 160 || !packages.Contains(package))
            {
                throw new InvalidDataException($"잘못된 팩 콘텐츠 키 '{key}'");
            }
            var kind = key.StartsWith(package + ":building/", StringComparison.Ordinal) ? ContentKindEnum.Building :
                key.StartsWith(package + ":item/", StringComparison.Ordinal) ? ContentKindEnum.Item :
                key.StartsWith(package + ":recipe/", StringComparison.Ordinal) ? ContentKindEnum.Recipe :
                key.StartsWith(package + ":research/", StringComparison.Ordinal) ? ContentKindEnum.Research :
                key.StartsWith(package + ":fluid/", StringComparison.Ordinal) ? ContentKindEnum.Fluid :
                key.StartsWith(package + ":biome/", StringComparison.Ordinal) ? ContentKindEnum.Biome :
                key.StartsWith(package + ":goal/", StringComparison.Ordinal) ? ContentKindEnum.Goal :
                throw new InvalidDataException($"지원하지 않는 팩 콘텐츠 키 '{key}'");
            // 저장에서 읽은 키도 팩을 읽을 때와 같은 문법으로 검증한다.
            _ = new ContentDefinition(package, kind, key, 0, "Mods");
            // 정렬된 영구 키 순서대로 종류별 번호 범위의 끝에서부터 임시 번호를 배정한다.
            int id = next.GetValueOrDefault(kind, ((int)kind + 1) * ConfigIdUtility.CategoryStride) - 1;
            next[kind] = id;
            if (kind is ContentKindEnum.Fluid or ContentKindEnum.Biome)
            {
                HasWorldKeys = true;
            }
            if (kind == ContentKindEnum.Goal)
            {
                GoalCount = GoalCount + 1;
            }
            if (kind == ContentKindEnum.Item)
            {
                _itemIds.Add(id);
                int index = ItemIndex.BuiltInCount + _itemIds.Count;
                if (index >= ItemMask.Capacity)
                {
                    throw new InvalidDataException("팩 품목이 필터 용량을 초과합니다.");
                }
                _itemTypes.Add(id, (ItemIndex)index);
            }
            if (!_ids.TryAdd(key, id))
            {
                throw new InvalidDataException($"중복 팩 콘텐츠 키 '{key}'");
            }
            _keys.Add(id, key);
        }
    }

    internal ItemIndex ResolveItem(int id)
    {
        if (!_itemTypes.TryGetValue(id, out var type))
        {
            throw new InvalidDataException($"등록되지 않은 팩 품목 번호 {id}");
        }
        return type;
    }

    internal int ItemId(ItemIndex type)
    {
        int offset = type.Value - ItemIndex.BuiltInCount - 1;
        if ((uint)offset >= (uint)_itemIds.Count)
        {
            throw new InvalidDataException($"등록되지 않은 팩 품목 인덱스 {type.Value}");
        }
        return _itemIds[offset];
    }

    internal int Resolve(string key, ContentKindEnum kind)
    {
        if (key == null || !_ids.TryGetValue(key, out int id) || !ConfigIdUtility.IsInCategory(id, (int)kind))
        {
            throw new InvalidDataException($"등록되지 않은 {kind} 키 '{key}'");
        }
        return id;
    }

    internal bool TryGetKey(int id, out string key) => _keys.TryGetValue(id, out key);

    internal static string Incompatibility(ContentPackSet saved, ContentPackSet current)
    {
        if (ReferenceEquals(saved, current))
        {
            return null;
        }
        string mismatch = ComparePacks(saved, current?.Packs ?? Array.Empty<Pack>());
        if (mismatch != null)
        {
            return mismatch;
        }
        return saved.Keys.SequenceEqual(current.Keys) ? null : "팩 콘텐츠 키 목록 불일치";
    }

    internal static string ComparePacks(ContentPackSet saved, IReadOnlyList<Pack> installed)
    {
        // 슬롯 카드에는 여러 팩이 동시에 누락된 경우도 표시하되, 긴 목록이 버튼을 밀어내지 않도록 제한한다.
        var issues = new List<string>();
        foreach (Pack required in saved?.Packs ?? Array.Empty<Pack>())
        {
            Pack found = installed.FirstOrDefault(p => p.Id == required.Id);
            if (found.Id == null)
            {
                issues.Add($"필요한 팩 누락 / {required.Id} {required.Version}");
            }
            else if (required.Version != found.Version)
            {
                issues.Add($"팩 버전 불일치 / {required.Id} 필요 {required.Version}, 현재 {found.Version}" +
                    FileChangeHint(required, found));
            }
            else if (required.Digest != found.Digest)
            {
                issues.Add($"팩 내용 변경 / {required.Id} {required.Version}" + FileChangeHint(required, found));
            }
        }
        foreach (Pack extra in installed)
        {
            if (saved == null || !saved.Packs.Any(p => p.Id == extra.Id))
            {
                issues.Add($"저장에 없는 추가 팩 / {extra.Id} {extra.Version}");
            }
        }
        if (issues.Count > 0)
        {
            return string.Join("\n", issues.Take(2)) + (issues.Count > 2 ? $" 외 {issues.Count - 2}건" : "");
        }
        return null;
    }

    private static string FileChangeHint(Pack saved, Pack current)
    {
        string first = DescribeFileChanges(saved, current).FirstOrDefault();
        return first == null ? string.Empty : $" / {first}";
    }

    // 전체 지문과 영구 키 비교만 복원/덮어쓰기 여부를 결정한다. 파일별 정보가 없는 이전 저장에도 같은 기준을 적용한다.
    internal static IEnumerable<string> DescribeFileChanges(Pack saved, Pack current)
    {
        if (saved.Files == null || current.Files == null)
        {
            yield return "파일별 지문 기록 없음";
            yield break;
        }
        if (saved.Files.ManifestDigest != current.Files.ManifestDigest)
        {
            yield return "manifest.json 변경";
        }
        foreach (var image in saved.Files.Images)
        {
            if (!current.Files.Images.TryGetValue(image.Key, out string digest))
            {
                yield return $"PNG 참조 제거 / {image.Key}";
            }
            else if (image.Value != digest)
            {
                yield return $"PNG 변경 / {image.Key}";
            }
        }
        foreach (string name in current.Files.Images.Keys)
        {
            if (!saved.Files.Images.ContainsKey(name))
            {
                yield return $"PNG 참조 추가 / {name}";
            }
        }
    }
}
