using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static PackFields;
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
    internal readonly PackImage Image;
    internal readonly ResourceGenerationConfigElement? Deposit;

    internal PackItem(ItemConfigElement config, ItemIndex template, string displayName, PackImage image,
        ResourceGenerationConfigElement? deposit)
    {
        Config = config;
        Template = template;
        DisplayName = displayName;
        Image = image;
        Deposit = deposit;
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
    internal readonly PackBuildings Buildings;

    internal WorldContent(ContentCatalog catalog, ContentPackSet packs, RecipeConfigData recipes, ResearchConfigData research,
        IReadOnlyList<PackItem> items = null, PackBuildings buildings = null)
    {
        Catalog = catalog;
        Packs = packs;
        Recipes = recipes;
        Research = research;
        Items = items ?? Array.Empty<PackItem>();
        Buildings = buildings;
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
    private readonly PackImageReader _images = new();
    private PackBuildings _buildings;

    internal JObject Definition(string key) => _rows[key];
    internal bool IsPackId(int id) => _packSet.TryGetKey(id, out _);
    internal PackImage Image(JObject row) => _images.ForDefinition(_sources[RequireString(row["id"]).Split(':')[0]], row);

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
                string digest = _images.Fingerprint(folder.FullName, rootObject);
                Collect(file.FullName, rootObject, digest);
            }
            catch (Exception error)
            {
                throw new InvalidDataException($"{file.FullName} / {error.Message}", error);
            }
        }
    }

    internal static void CheckPath(FileSystemInfo path)
    {
        // 일부 런타임에서 존재하지 않는 경로의 Attributes는 -1이다.
        if ((File.GetAttributes(path.FullName) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException($"팩 경로 링크는 지원하지 않습니다. {path.FullName}");
        }
    }

    private void Collect(string path, JObject root, string digest)
    {
        RequireFields(root, "format", "id", "version", "recipes", "researches", "items?", "buildings?");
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
        if (root["buildings"] != null)
        {
            CollectRows(package, ContentKindEnum.Building, ArrayField(root, "buildings"));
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
        CollectBuildingTemplates(tables, items, ordered);
        var recipes = JObject.Parse(tables[RecipeConfigLoader.DefaultResourcePath]);
        var research = JObject.Parse(tables[ResearchConfigLoader.DefaultResourcePath]);
        MergeProduction(ordered, recipes, research);
        try
        {
            var recipeData = RecipeConfigLoader.ParseJson(recipes.ToString(Formatting.None), items);
            RecipeConfigLoader.ValidateRequiredRecipes(recipeData);
            var researchData = ResearchConfigLoader.ParseJson(research.ToString(Formatting.None), items);
            return new WorldContent(_catalog, _packSet, recipeData, researchData, packItems.AsReadOnly(), _buildings);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException($"{string.Join(", ", _sources.Values)} / {error.Message}", error);
        }
    }

    private void CollectBuildingTemplates(Dictionary<string, string> tables, Dictionary<int, ItemIndex> items,
        ContentDefinition[] ordered)
    {
        string json = tables[BuildingConfigLoader.DefaultResourcePath];
        if (ordered.Any(d => d.Kind == ContentKindEnum.Building))
        {
            try
            {
                _buildings = new PackBuildings(json, tables[BuildingConfigLoader.DefaultMaterialsResourcePath], items,
                    ordered.Where(d => d.Kind == ContentKindEnum.Building), this);
            }
            catch (Exception error) when (error is JsonException or ArgumentException)
            {
                throw new InvalidDataException($"{string.Join(", ", _sources.Values)} / buildings / {error.Message}", error);
            }
            foreach (var config in _buildings.Definitions)
            {
                if (config.Crafting.IsPresent)
                {
                    _crafters.Add(config.BuildingId);
                }
            }
            return;
        }
        foreach (var building in JObject.Parse(json)["buildingDefinitions"])
        {
            if (building["features"]?["crafting"] is JObject)
            {
                _crafters.Add((int)building["buildingId"]);
            }
        }
    }

    private void MergeProduction(ContentDefinition[] ordered, JObject recipes, JObject research)
    {
        foreach (ContentDefinition definition in ordered)
        {
            try
            {
                if (definition.Kind is ContentKindEnum.Item or ContentKindEnum.Building)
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
        if (_buildings == null)
        {
            return;
        }
        foreach (var building in _buildings.Templates)
        {
            if (!_buildings.IsReward(building.Id, 0) && !_unlocks.ContainsKey(building.Id))
            {
                _packSet.TryGetKey(building.Id, out var key);
                throw new InvalidDataException($"{key} / requiredResearch에 대응하는 건물 해금 보상이 없습니다.");
            }
        }
    }

    private PackItem BuildItem(ContentDefinition definition, int id, IReadOnlyDictionary<int, ItemIndex> items)
    {
        try
        {
            var row = _rows[definition.Key];
            RequireFields(row, "id", "displayName", "template", "maxStack", "texture?", "deposit?");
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
            ItemIndex type = _packSet.ResolveItem(id);
            var deposit = row["deposit"] == null ? (ResourceGenerationConfigElement?)null :
                BuildDeposit(definition.Key, type, template, ObjectValue(row["deposit"]));
            return new PackItem(new ItemConfigElement(type, stack, id), template,
                Label(row["displayName"], default(FixedString128Bytes).Capacity), Image(row), deposit);
        }
        catch (Exception error)
        {
            throw new InvalidDataException($"{definition.Source} ({definition.Key}) / {error.Message}", error);
        }
    }

    private static ResourceGenerationConfigElement BuildDeposit(string key, ItemIndex type, ItemIndex template, JObject row)
    {
        RequireFields(row, "weight", "minPatchRadius", "maxPatchRadius", "cellFillChance", "minAmount", "maxAmount");
        if (template.Value < ItemIndex.Iron_Ore.Value || template.Value > ItemIndex.Stone.Value)
        {
            throw new InvalidDataException("deposit / 기본 광물 원형이 필요합니다.");
        }
        var config = new ResourceGenerationConfigElement(type, NumberInRange(row["weight"], 0, 1),
            Integer(row["minPatchRadius"]), Integer(row["maxPatchRadius"]), NumberInRange(row["cellFillChance"], 0, 1),
            Integer(row["minAmount"]), Integer(row["maxAmount"]));
        if (!WorldGenerationConfigLoader.TryValidateResourceParameters(config, out string error))
        {
            throw new InvalidDataException($"deposit / {error}");
        }
        // 런타임 인덱스를 시드에 섞지 않는다. 다른 팩의 추가나 폴더 이름 변경으로 광맥 후보가 바뀌지 않는다.
        uint seed = 2166136261u;
        foreach (char c in key)
        {
            seed = unchecked((seed ^ c) * 16777619u);
        }
        config.PackSeed = seed == 0 ? 1u : seed;
        return config;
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
            bool building = RequireString(key).Contains(":building/");
            int target = Reference(key, building ? ContentKindEnum.Building : ContentKindEnum.Recipe);
            string source = $"{origin} / {key.Path}";
            if (building && (_buildings == null || !_buildings.IsReward(target, id)))
            {
                throw new InvalidDataException($"{key.Path} / 건물의 requiredResearch와 일치하지 않습니다. {key}");
            }
            if (!IsPackId(target) || !_unlocks.TryAdd(target, source))
            {
                throw new InvalidDataException($"{key.Path} / 기본 또는 중복 해금 {key} {_unlocks.GetValueOrDefault(target)}");
            }
            rewards.Add(building
                ? new JObject { ["type"] = "BuildingUnlock", ["buildingId"] = target }
                : new JObject { ["type"] = "RecipeUnlock", ["recipeId"] = target });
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

    internal JObject Material(JToken token)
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

    internal int Reference(JToken token, ContentKindEnum kind)
    {
        string key = RequireString(token);
        if (!key.Contains(":"))
        {
            throw new InvalidDataException($"{token.Path} / 영구 키 필요 '{key}'");
        }
        var definition = _catalog[_catalog.Resolve(kind, key, token.Path)];
        return definition.LegacyId != 0 ? definition.LegacyId : _packSet.Resolve(key, kind);
    }
}
