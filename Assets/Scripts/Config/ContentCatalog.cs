using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// TableBuilder와 World 초기화가 같은 종류 번호와 키 문법을 사용한다.
internal enum ContentKindEnum
{
    Building = ConfigIdUtility.BuildingCategory,
    Item = ConfigIdUtility.ItemCategory,
    Recipe = ConfigIdUtility.RecipeCategory,
    Research = ConfigIdUtility.ResearchCategory,
    Biome = ConfigIdUtility.FloorBiomeCategory,
    Fluid = ConfigIdUtility.FluidCategory,
    Goal = ConfigIdUtility.GoalCategory
}

/// <summary>기본 팩의 바이옴 호환 번호다. 결번은 재사용하지 않으며 외부 팩의 World 인덱스와 구분한다.</summary>
internal static class BuiltInBiomeIds
{
    public const int Grass = 15000001;
    public const int Sand = 15000002;
    public const int Reserved = 15000003;
    public const int RedDirt = 15000004;
}

internal readonly struct ContentDefinition
{
    public readonly string Key;
    public readonly int LegacyId;
    public readonly ContentKindEnum Kind;
    public readonly string Source;

    public ContentDefinition(string package, ContentKindEnum kind, string key, int legacyId, string source)
    {
        if (!Enum.IsDefined(typeof(ContentKindEnum), kind))
        {
            throw new InvalidDataException($"{source}: Unknown content category {(int)kind} for ID {legacyId}.");
        }
        if (string.IsNullOrEmpty(key) ||
            !Regex.IsMatch(key, @"\A[a-z][a-z0-9_]*:[a-z]+/[a-z][a-z0-9_]*\z") ||
            !key.StartsWith($"{package}:{kind.ToString().ToLowerInvariant()}/", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{source}: Invalid key '{key}' for {package}:{kind}.");
        }
        // 기본 팩만 기존 숫자 공간을 사용한다. 0은 매핑 없음이며 실제 콘텐츠 ID가 아니다.
        bool validId = package == "base"
            ? ConfigIdUtility.IsInCategory(legacyId, (int)kind) && legacyId != BuiltInBiomeIds.Reserved
            : legacyId == 0;
        if (!validId)
        {
            throw new InvalidDataException($"{source}: Invalid legacy ID {legacyId} for {key}.");
        }
        Key = key;
        LegacyId = legacyId;
        Kind = kind;
        Source = source;
    }
}

/// <summary>World별 불변 조회표. 인덱스 0은 None이며 기존 버퍼 순서나 저장 번호로 사용하지 않는다.</summary>
internal sealed class ContentCatalog
{
    private readonly Dictionary<string, int> _byKey = new Dictionary<string, int>(StringComparer.Ordinal);
    private readonly Dictionary<int, int> _byId = new Dictionary<int, int>();
    private readonly ContentDefinition[] _entries;

    public int Count => _entries.Length;
    public ContentDefinition this[int index] => _entries[index - 1];

    public ContentCatalog(IEnumerable<ContentDefinition> definitions)
    {
        _entries = definitions.OrderBy(row => row.Key, StringComparer.Ordinal).ToArray();
        for (int i = 1; i <= Count; i++)
        {
            ContentDefinition row = this[i];
            if (row.Key == null)
            {
                throw new InvalidDataException("Missing content definition.");
            }
            if (!_byKey.TryAdd(row.Key, i))
            {
                throw new InvalidDataException($"{row.Source}: Duplicate key '{row.Key}', first at {this[_byKey[row.Key]].Source}.");
            }
            if (row.LegacyId != 0 && !_byId.TryAdd(row.LegacyId, i))
            {
                throw new InvalidDataException($"{row.Source}: Duplicate ID {row.LegacyId}, also at {this[_byId[row.LegacyId]].Source}.");
            }
        }
    }

    public int Resolve(ContentKindEnum kind, string reference, string source)
    {
        if (int.TryParse(reference, NumberStyles.None, CultureInfo.InvariantCulture, out int id))
        {
            return ResolveId(kind, id, source);
        }
        return ValidateReference(kind, _byKey.GetValueOrDefault(reference), reference, source);
    }

    public int ResolveId(ContentKindEnum kind, int id, string source)
    {
        return ValidateReference(kind, _byId.GetValueOrDefault(id), id, source);
    }

    private int ValidateReference<T>(ContentKindEnum kind, int index, T reference, string source)
    {
        if (index == 0)
        {
            throw new InvalidDataException($"{source}: Unknown {kind} reference '{reference}'.");
        }
        if (this[index].Kind != kind)
        {
            throw new InvalidDataException($"{source}: Expected {kind}, found {this[index].Key} at {this[index].Source}.");
        }
        return index;
    }

    // 스키마 15에 대응하는 기본 ID/키/품목 이름을 고정한다. 추가 번호는 기존 번호의 의미를 바꿀 수 없다.
    public void ValidateLegacyBindings(IReadOnlyDictionary<int, string> itemTypes)
    {
        const string ExpectedDigest = "165977CD2D2F65F7EA268216B66A3C27AB447614739308F6D4548DA5091F7AC8";
        var bindings = new List<string>();
        foreach (var row in _entries)
        {
            int id = row.LegacyId;
            int limit = row.Kind switch
            {
                ContentKindEnum.Building => 11000017,
                ContentKindEnum.Item => 12000009,
                ContentKindEnum.Recipe => 13000007,
                ContentKindEnum.Research => 14000004,
                ContentKindEnum.Biome => BuiltInBiomeIds.RedDirt,
                ContentKindEnum.Fluid => 16000002,
                _ => 0
            };
            if (id > 0 && id <= limit)
            {
                bindings.Add($"{id}={row.Key}={itemTypes.GetValueOrDefault(id)}");
            }
        }
        bindings.Sort(StringComparer.Ordinal);
        using var sha = SHA256.Create();
        byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", bindings)));
        if (BitConverter.ToString(digest).Replace("-", "") != ExpectedDigest)
        {
            throw new InvalidDataException("Schema 15 legacy content bindings changed. Check definition IDs, keys and item types.");
        }
    }
}
