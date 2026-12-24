using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PlanetMiner.Config;
using Unity.Collections;

/// <summary>템플릿은 기본 프리팹의 외형만 제공한다. 품목의 실물과 슬롯은 고유한 인덱스를 사용한다.</summary>
internal sealed class PackItem
{
    internal readonly ItemConfigElement Config;
    internal readonly ItemIndex Template;
    internal readonly string DisplayName;

    internal PackItem(ItemConfigElement config, ItemIndex template, string displayName)
    {
        Config = config;
        Template = template;
        DisplayName = displayName;
    }
}

/// <summary>World에 전달할 검증 결과만 보관한다. 파일 원문과 JSON 트리는 수집이 끝나면 해제할 수 있다.</summary>
internal sealed class WorldContent
{
    internal readonly ContentCatalog Catalog;
    internal readonly ContentPackSet Packs;
    internal readonly RecipeConfigData Recipes;
    internal readonly ResearchConfigData Research;
    internal readonly IReadOnlyList<PackItem> Items;

    internal WorldContent(ContentCatalog catalog, ContentPackSet packs, RecipeConfigData recipes, ResearchConfigData research, IReadOnlyList<PackItem> items = null)
    {
        Catalog = catalog;
        Packs = packs;
        Recipes = recipes;
        Research = research;
        Items = items ?? Array.Empty<PackItem>();
    }
}

/// <summary>초기화 중에만 사용한다. 모든 정의를 먼저 수집한 뒤 참조를 해석하고 기존 설정 검증기를 통과시킨다.</summary>
internal sealed class LocalContentLoader
{
    private readonly Dictionary<string, string> _sources = new(StringComparer.Ordinal);
    private readonly List<ContentPackSet.Pack> _packs = new();
    private readonly List<ContentDefinition> _definitions = new();
    private readonly Dictionary<string, JObject> _rows = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> _unlocks = new();
    private readonly Dictionary<int, int> _stacks = new();
    private readonly HashSet<int> _crafters = new();

    private ContentCatalog _catalog;
    private ContentPackSet _packSet;

    internal static WorldContent Load(Func<string, string> read, string directory)
    {
        var tables = new Dictionary<string, string>();
        string ReadOnce(string path)
        {
            if (!tables.TryGetValue(path, out string json))
            {
                tables.Add(path, json = read(path));
            }
            return json;
        }

        var loader = new LocalContentLoader { _catalog = ContentCatalogLoader.Load(ReadOnce) };
        loader.Discover(directory);
        if (loader._packs.Count != 0)
        {
            return loader.Merge(tables);
        }
        return new WorldContent(loader._catalog, null, null, null);
    }

    private void Discover(string directory)
    {
        if (directory == null)
        {
            return;
        }
        var root = new DirectoryInfo(directory);
        try
        {
            // 접근 거부는 빈 팩 구성으로 간주하지 않는다.
            CheckPath(root);
        }
        catch (Exception error) when (error is DirectoryNotFoundException or FileNotFoundException)
        {
            return;
        }
        var folders = root.EnumerateDirectories().Take(ContentPackSet.MaxPacks + 1).ToArray();
        if (folders.Length > ContentPackSet.MaxPacks)
        {
            throw new InvalidDataException($"{root.FullName} / 팩 수 제한 {ContentPackSet.MaxPacks}개 초과");
        }
        foreach (DirectoryInfo folder in folders.OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            var file = new FileInfo(Path.Combine(folder.FullName, "manifest.json"));
            try
            {
                CheckPath(folder);
                CheckPath(file);
                using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length > 256 * 1024)
                {
                    throw new InvalidDataException("manifest.json 크기 제한 초과");
                }
                using var text = new StreamReader(stream, new UTF8Encoding(true, true), false);
                using var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None, MaxDepth = 12 };
                var rootObject = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (reader.Read())
                {
                    throw new InvalidDataException("팩 뒤에 추가 데이터가 있습니다.");
                }
                // 줄바꿈과 들여쓰기만 바뀐 팩은 같은 저장을 읽을 수 있어야 한다.
                using var sha = SHA256.Create();
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(rootObject.ToString(Formatting.None)));
                string digest = BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
                Collect(file.FullName, rootObject, digest);
            }
            catch (Exception error)
            {
                throw new InvalidDataException($"{file.FullName} / {error.Message}", error);
            }
        }
    }

    private static void CheckPath(FileSystemInfo path)
    {
        // 일부 런타임에서 존재하지 않는 경로의 Attributes는 -1이다.
        if ((File.GetAttributes(path.FullName) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException($"팩 경로 링크는 지원하지 않습니다. {path.FullName}");
        }
    }

    private void Collect(string path, JObject root, string digest)
    {
        RequireFields(root, "format", "id", "version", "recipes", "researches", "items?");
        if (Integer(root["format"]) != 1)
        {
            throw new InvalidDataException("지원하지 않는 format");
        }
        string package = RequireString(root["id"]);
        if (!_sources.TryAdd(package, path))
        {
            throw new InvalidDataException($"중복 팩 '{package}' / {_sources[package]}");
        }
        _packs.Add(new ContentPackSet.Pack(package, RequireString(root["version"]), digest, "manifest"));
        int start = _definitions.Count;
        if (root["items"] != null)
        {
            CollectRows(package, ContentKindEnum.Item, ArrayField(root, "items"));
        }
        CollectRows(package, ContentKindEnum.Recipe, ArrayField(root, "recipes"));
        CollectRows(package, ContentKindEnum.Research, ArrayField(root, "researches"));
        if (start == _definitions.Count)
        {
            throw new InvalidDataException("비어 있는 팩");
        }
    }

    private void CollectRows(string package, ContentKindEnum kind, JArray rows)
    {
        foreach (JToken token in rows)
        {
            JObject row = ObjectValue(token);
            string key = RequireString(row["id"]);
            if (_definitions.Count >= ContentPackSet.MaxDefinitions || key.Length > 160)
            {
                throw new InvalidDataException($"{row.Path}.id / 정의 수 또는 키 길이 제한 초과");
            }
            _definitions.Add(new ContentDefinition(package, kind, key, 0, $"{_sources[package]} / {row.Path}.id"));
            // 양쪽 출처를 포함한 중복 검사는 ContentCatalog가 담당한다.
            _rows.TryAdd(key, row);
        }
    }

    private WorldContent Merge(Dictionary<string, string> tables)
    {
        var baseRows = Enumerable.Range(1, _catalog.Count).Select(i => _catalog[i]).ToArray();
        _catalog = new ContentCatalog(baseRows.Concat(_definitions));
        _packSet = new ContentPackSet(_packs, _rows.Keys);
        var items = new Dictionary<int, ItemIndex>();
        foreach (var item in JObject.Parse(tables[ItemConfigInitSystem.DefaultResourcePath])["Items"])
        {
            int id = (int)item["ItemId"];
            items.Add(id, (ItemIndex)ConfigIdUtility.GetSequence(id));
            _stacks.Add(id, (int)item["MaxStack"]);
        }
        var ordered = _definitions.OrderBy(d => d.Key, StringComparer.Ordinal).ToArray();
        var packItems = new List<PackItem>();
        foreach (var definition in ordered)
        {
            int id = _packSet.Resolve(definition.Key, definition.Kind);
            if (baseRows.Any(d => d.LegacyId == id))
            {
                throw new InvalidDataException($"{definition.Source} / 기본 ID {id} 충돌");
            }
            if (definition.Kind == ContentKindEnum.Item)
            {
                var item = BuildItem(definition, id, items);
                items.Add(id, item.Config.ItemType);
                _stacks.Add(id, item.Config.MaxStack);
                packItems.Add(item);
            }
        }
        foreach (var building in JObject.Parse(tables[BuildingConfigLoader.DefaultResourcePath])["buildingDefinitions"])
        {
            if (building["features"]?["crafting"] is JObject)
            {
                _crafters.Add((int)building["buildingId"]);
            }
        }
        var recipes = JObject.Parse(tables[RecipeConfigLoader.DefaultResourcePath]);
        var research = JObject.Parse(tables[ResearchConfigLoader.DefaultResourcePath]);
        foreach (ContentDefinition definition in ordered)
        {
            try
            {
                if (definition.Kind == ContentKindEnum.Item)
                {
                    continue;
                }
                int id = _packSet.Resolve(definition.Key, definition.Kind);
                JObject row = _rows[definition.Key];
                if (definition.Kind == ContentKindEnum.Recipe)
                {
                    ((JArray)recipes["recipes"]).Add(BuildRecipeRow(row, id));
                }
                else
                {
                    ((JArray)research["researches"]).Add(BuildResearchRow(row, id, definition.Source));
                }
            }
            catch (Exception error)
            {
                throw new InvalidDataException($"{definition.Source} ({definition.Key}) / {error.Message}", error);
            }
        }
        foreach (ContentDefinition recipe in _definitions.Where(d => d.Kind == ContentKindEnum.Recipe))
        {
            if (!_unlocks.ContainsKey(_packSet.Resolve(recipe.Key, recipe.Kind)))
            {
                throw new InvalidDataException($"{recipe.Source} / {recipe.Key} 해금 연구 누락");
            }
        }
        try
        {
            var recipeData = RecipeConfigLoader.ParseJson(recipes.ToString(Formatting.None), items);
            RecipeConfigLoader.ValidateRequiredRecipes(recipeData);
            var researchData = ResearchConfigLoader.ParseJson(research.ToString(Formatting.None), items);
            return new WorldContent(_catalog, _packSet, recipeData, researchData, packItems.AsReadOnly());
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException($"{string.Join(", ", _sources.Values)} / {error.Message}", error);
        }
    }

    private PackItem BuildItem(ContentDefinition definition, int id, IReadOnlyDictionary<int, ItemIndex> items)
    {
        try
        {
            var row = _rows[definition.Key];
            RequireFields(row, "id", "displayName", "template", "maxStack");
            int templateId = Reference(row["template"], ContentKindEnum.Item);
            if (!items.TryGetValue(templateId, out var template) || !template.IsBuiltIn)
            {
                throw new InvalidDataException("template / 기본 품목 키가 필요합니다.");
            }
            int stack = Integer(row["maxStack"]);
            if (stack < 1)
            {
                throw new InvalidDataException("maxStack / 양수가 필요합니다.");
            }
            return new PackItem(new ItemConfigElement(_packSet.ResolveItem(id), stack, id), template,
                Label(row["displayName"], default(FixedString128Bytes).Capacity));
        }
        catch (Exception error)
        {
            throw new InvalidDataException($"{definition.Source} ({definition.Key}) / {error.Message}", error);
        }
    }

    private JObject BuildRecipeRow(JObject row, int id)
    {
        RequireFields(row, "id", "building", "craftTime", "ingredients", "output");
        int building = Reference(row["building"], ContentKindEnum.Building);
        if (!_crafters.Contains(building))
        {
            throw new InvalidDataException($"building / 제작 기능 없음 {row["building"]}");
        }
        var output = Material(row["output"]);
        return new JObject
        {
            ["id"] = id, ["buildingId"] = building, ["craftTime"] = Duration(row["craftTime"]),
            ["ingredients"] = Ingredients(row), ["outputItemId"] = output["itemId"], ["outputAmount"] = output["amount"]
        };
    }

    private JObject BuildResearchRow(JObject row, int id, string origin)
    {
        RequireFields(row, "id", "displayName", "description", "prerequisites", "ingredients", "cycleDuration",
            "progressPerCycle", "requiredProgress", "unlocks");
        var rewards = new JArray();
        foreach (var key in ArrayField(row, "unlocks"))
        {
            int recipe = Reference(key, ContentKindEnum.Recipe);
            string source = $"{origin} / {key.Path}";
            if (!_packSet.TryGetKey(recipe, out _) || !_unlocks.TryAdd(recipe, source))
            {
                throw new InvalidDataException($"{key.Path} / 기본 또는 중복 해금 {key} {_unlocks.GetValueOrDefault(recipe)}");
            }
            rewards.Add(new JObject { ["type"] = "RecipeUnlock", ["recipeId"] = recipe });
        }
        if (rewards.Count == 0)
        {
            throw new InvalidDataException("unlocks / 해금 대상 누락");
        }
        var prerequisites = new JArray();
        var seen = new HashSet<int>();
        foreach (var key in ArrayField(row, "prerequisites"))
        {
            int prerequisite = Reference(key, ContentKindEnum.Research);
            if (prerequisite == id || !seen.Add(prerequisite))
            {
                throw new InvalidDataException($"{key.Path} / 자기 자신 또는 중복 선행 연구 {key}");
            }
            prerequisites.Add(prerequisite);
        }
        return new JObject
        {
            ["researchId"] = id, ["displayName"] = Label(row["displayName"], default(FixedString128Bytes).Capacity),
            ["description"] = Label(row["description"], default(FixedString512Bytes).Capacity),
            ["prerequisiteIds"] = prerequisites, ["ingredients"] = Ingredients(row),
            ["cycleDuration"] = Duration(row["cycleDuration"]), ["progressPerCycle"] = Positive(row["progressPerCycle"]),
            ["requiredProgress"] = Positive(row["requiredProgress"]), ["rewards"] = rewards
        };
    }

    private JArray Ingredients(JObject row)
    {
        var result = new JArray();
        var seen = new HashSet<int>();
        foreach (var token in ArrayField(row, "ingredients"))
        {
            var material = Material(token);
            if (!seen.Add((int)material["itemId"]))
            {
                throw new InvalidDataException($"{token.Path}.item / 중복 재료");
            }
            result.Add(material);
        }
        if (result.Count == 0)
        {
            throw new InvalidDataException("ingredients / 재료 누락");
        }
        return result;
    }

    private JObject Material(JToken token)
    {
        JObject row = ObjectValue(token);
        RequireFields(row, "item", "amount");
        int item = Reference(row["item"], ContentKindEnum.Item);
        int amount = Integer(row["amount"]);
        if (amount < 1 || amount > _stacks[item])
        {
            throw new InvalidDataException($"{row.Path}.amount / 1~{_stacks[item]} 필요");
        }
        return new JObject { ["itemId"] = item, ["amount"] = amount };
    }

    private int Reference(JToken token, ContentKindEnum kind)
    {
        string key = RequireString(token);
        if (!key.Contains(":"))
        {
            throw new InvalidDataException($"{token.Path} / 영구 키 필요 '{key}'");
        }
        var definition = _catalog[_catalog.Resolve(kind, key, token.Path)];
        return definition.LegacyId != 0 ? definition.LegacyId : _packSet.Resolve(key, kind);
    }

    private static JObject ObjectValue(JToken value) =>
        value as JObject ?? throw new InvalidDataException($"{value.Path} / 객체 필요");

    private static JArray ArrayField(JObject row, string name) =>
        row[name] as JArray ?? throw new InvalidDataException($"{row.Path}.{name} / 배열 필요");

    private static void RequireFields(JObject row, params string[] names)
    {
        foreach (var property in row.Properties())
        {
            if (!names.Contains(property.Name + "?") && (property.Name.EndsWith("?", StringComparison.Ordinal) || !names.Contains(property.Name)))
            {
                throw new InvalidDataException($"{property.Path} / 지원하지 않는 필드");
            }
        }
        foreach (string name in names)
        {
            if (!name.EndsWith("?", StringComparison.Ordinal) && row[name] == null)
            {
                throw new InvalidDataException($"{row.Path}.{name} / 필드 누락");
            }
        }
    }

    private static int Integer(JToken token) =>
        token.Type == JTokenType.Integer && int.TryParse(token.ToString(), out int n)
            ? n : throw new InvalidDataException($"{token.Path} / 정수 필요");

    // 제작 실행의 최소 시간과 일치시킨다. 속도 1, 240Hz, 전력 0.1%에서도 한 틱이 float 진행값에 더해지는 범위로 제한한다.
    private static float Duration(JToken token) => NumberInRange(token, 0.01, 60);
    private static float Positive(JToken token) => NumberInRange(token, 0.001, 1000000);

    private static float NumberInRange(JToken token, double minimum, double maximum)
    {
        if ((token.Type is JTokenType.Float or JTokenType.Integer) && (double)token >= minimum && (double)token <= maximum)
        {
            return (float)token;
        }
        throw new InvalidDataException($"{token.Path} / {minimum}~{maximum} 필요");
    }

    private static string RequireString(JToken token) =>
        token?.Type == JTokenType.String ? (string)token : throw new InvalidDataException($"{token?.Path ?? "id"} / 문자열 필요");

    private static string Label(JToken token, int capacity)
    {
        string text = RequireString(token);
        if (string.IsNullOrWhiteSpace(text) || text.Contains("<") || text.Any(char.IsControl) || Encoding.UTF8.GetByteCount(text) > capacity)
        {
            throw new InvalidDataException($"{token.Path} / 일반 텍스트 1~{capacity}바이트 필요");
        }
        return text;
    }
}
