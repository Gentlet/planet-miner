using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static PackFields;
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
    internal readonly PackImage DepositAtlas;

    internal PackItem(ItemConfigElement config, ItemIndex template, string displayName, PackImage image,
        ResourceGenerationConfigElement? deposit, PackImage depositAtlas)
    {
        Config = config;
        Template = template;
        DisplayName = displayName;
        Image = image;
        Deposit = deposit;
        DepositAtlas = depositAtlas;
    }
}

internal readonly struct PackFluid
{
    internal readonly FluidDefinitionElement Definition;
    internal readonly PackImage Image;

    internal readonly int SourceTemplate;
    internal readonly ResourceGenerationConfigElement? Source;
    internal readonly PackImage SourceAtlas;

    internal PackFluid(FluidDefinitionElement definition, PackImage image, int sourceTemplate,
        ResourceGenerationConfigElement? source, PackImage sourceAtlas = null)
    {
        Definition = definition;
        Image = image;
        SourceTemplate = sourceTemplate;
        Source = source;
        SourceAtlas = sourceAtlas;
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
    internal readonly IReadOnlyList<PackFluid> Fluids;
    internal readonly PackBiomes Biomes;
    internal readonly IReadOnlyList<string> Warnings;
    internal readonly PackGoals Goals;
    internal bool HasDeposits => Items.Any(i => i.Deposit.HasValue) || Fluids.Any(f => f.Source.HasValue);

    internal WorldContent(ContentCatalog catalog, ContentPackSet packs, RecipeConfigData recipes, ResearchConfigData research,
        IReadOnlyList<PackItem> items = null, PackBuildings buildings = null, IReadOnlyList<PackFluid> fluids = null,
        PackBiomes biomes = null, IReadOnlyList<string> warnings = null, PackGoals goals = null)
    {
        Catalog = catalog;
        Packs = packs;
        Recipes = recipes;
        Research = research;
        Items = items ?? Array.Empty<PackItem>();
        Buildings = buildings;
        Fluids = fluids ?? Array.Empty<PackFluid>();
        Biomes = biomes;
        Warnings = warnings ?? Array.Empty<string>();
        Goals = goals;
    }
}

/// <summary>팩 후보를 해석하는 동안만 사용하는 사전 등록 설정의 복사본이다.</summary>
internal sealed class PackRegistration
{
    internal readonly Dictionary<int, int> ItemStacks = new();
    internal IReadOnlyList<FluidDefinitionElement> Fluids;
    internal IReadOnlyList<BuildingConfigElement> Buildings;
}

/// <summary>초기화 중에만 사용한다. 모든 정의를 먼저 수집한 뒤 참조를 해석하고 기존 설정 검증기를 통과시킨다.</summary>
internal sealed class LocalContentLoader
{
    private readonly Dictionary<string, string> _sources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, string>> _dependencies = new(StringComparer.Ordinal);
    private readonly HashSet<(string, string)> _undeclared = new();
    private readonly List<string> _warnings = new();
    private readonly List<ContentPackSet.Pack> _packs = new();
    private readonly List<ContentDefinition> _definitions = new();
    private readonly Dictionary<string, JObject> _rows = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> _unlocks = new();
    private readonly Dictionary<int, int> _stacks = new();
    private readonly Dictionary<int, (bool UsesFluid, BuildingFluidPorts Ports)> _crafters = new();
    private readonly Dictionary<int, (FluidPhase Phase, int MaxStack)> _fluidTypes = new();
    private readonly Dictionary<int, string> _sourceAtlases = new();
    private readonly Dictionary<int, int> _resourceTiles = new();

    internal int Mineral(JToken token)
    {
        int id = Reference(token, ContentKindEnum.Item);
        if (!_resourceTiles.ContainsKey(id))
            throw new InvalidDataException($"{Location(token)} / 광맥으로 등록되지 않은 품목 {token}");
        return id;
    }

    internal int ResourceTile(JToken token)
    {
        var kind = RequireString(token).Contains(":fluid/") ? ContentKindEnum.Fluid : ContentKindEnum.Item;
        int id = Reference(token, kind);
        return _resourceTiles.TryGetValue(id, out int tile) ? tile :
            throw new InvalidDataException($"{Location(token)} / 광맥 또는 유체원으로 등록되지 않은 자원 {token}");
    }
    private readonly PackImageReader _images = new();
    private PackBuildings _buildings;

    private ContentCatalog _catalog;
    private ContentPackSet _packSet;

    internal JObject Definition(string key) => _rows[key];
    internal string Source(string key) => _sources[key.Split(':')[0]];
    internal bool IsPackId(int id) => _packSet.TryGetKey(id, out _);
    internal PackImage Image(JObject row) => VariantImage(RequireString(row["id"]), row);
    internal PackImage VariantImage(string key, JObject row) => _images.ForDefinition(_sources[key.Split(':')[0]], row);

    internal static WorldContent Load(Func<string, string> read, string directory) =>
        LoadSelected(read, ModSource.Local(directory));

    internal static WorldContent LoadSelected(Func<string, string> read, IEnumerable<ModSource> sources,
        Func<ContentCatalog, PackRegistration> readRegistered = null)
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
        loader.Discover(sources);
        if (loader._packs.Count != 0)
        {
            return loader.Merge(tables, readRegistered?.Invoke(loader._catalog));
        }
        return new WorldContent(loader._catalog, null, null, null);
    }

    private void Discover(IEnumerable<ModSource> sources)
    {
        var active = sources.Take(ContentPackSet.MaxPacks + 1).ToArray();
        if (active.Length > ContentPackSet.MaxPacks)
        {
            throw new InvalidDataException($"팩 수 제한 {ContentPackSet.MaxPacks}개 초과");
        }
        var manifests = new Dictionary<string, PackManifest>(StringComparer.Ordinal);
        foreach (var source in active.OrderBy(s => s.SourceId, StringComparer.Ordinal))
        {
            PackManifest manifest = source.Read(_images);
            try
            {
                Collect(manifest);
                manifests.Add(manifest.Id, manifest);
            }
            catch (Exception error)
            {
                throw new InvalidDataException($"{manifest.File} / {error.Message}", error);
            }
        }
        PackManifest.ValidateDependencies(manifests);
    }

    internal static void CheckPath(FileSystemInfo path)
    {
        // FileSystemInfo의 캐시 대신 실제 파일 속성을 읽어 누락과 접근 거부를 구분한다.
        if ((File.GetAttributes(path.FullName) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException($"팩 경로 링크는 지원하지 않습니다. {path.FullName}");
        }
    }

    private void Collect(PackManifest manifest)
    {
        string package = manifest.Id;
        string path = manifest.File;
        var root = manifest.Data;
        if (!_sources.TryAdd(package, path))
        {
            throw new InvalidDataException($"{FieldLocation(root, "id")} / 중복 팩 '{package}' / {_sources[package]}");
        }
        _packs.Add(new ContentPackSet.Pack(package, manifest.Version, manifest.Digest, "manifest", manifest.Files));
        _dependencies.Add(package, manifest.Dependencies);
        int start = _definitions.Count;
        if (root["items"] != null)
        {
            CollectRows(package, ContentKindEnum.Item, ArrayField(root, "items"));
        }
        if (root["buildings"] != null)
        {
            CollectRows(package, ContentKindEnum.Building, ArrayField(root, "buildings"));
        }
        if (root["biomes"] != null)
        {
            CollectRows(package, ContentKindEnum.Biome, ArrayField(root, "biomes"));
        }
        if (root["fluids"] != null)
        {
            CollectRows(package, ContentKindEnum.Fluid, ArrayField(root, "fluids"));
        }
        if (root["recipes"] != null)
        {
            CollectRows(package, ContentKindEnum.Recipe, ArrayField(root, "recipes"));
            CollectRows(package, ContentKindEnum.Research, ArrayField(root, "researches"));
        }
        if (root["goals"] != null)
        {
            var goals = ArrayField(root, "goals");
            if (goals.Count == 0) throw new InvalidDataException($"{Location(goals)} / 목표를 한 개 이상 선언하세요.");
            CollectRows(package, ContentKindEnum.Goal, goals);
        }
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
            if (row["id"] == null)
            {
                throw new InvalidDataException($"{Location(row, "id")} / 필드 누락 / {package}의 {kind} 영구 키를 id에 지정하세요.");
            }
            string key = RequireString(row["id"]);
            if (_definitions.Count >= ContentPackSet.MaxDefinitions || key.Length > 160)
            {
                throw new InvalidDataException($"{Location(row["id"])} / 정의 수 또는 키 길이 제한 초과");
            }
            _definitions.Add(new ContentDefinition(package, kind, key, 0, $"{_sources[package]} / {Location(row["id"])}"));
            // 양쪽 출처를 포함한 중복 검사는 ContentCatalog가 담당한다.
            _rows.TryAdd(key, row);
        }
    }

    private WorldContent Merge(Dictionary<string, string> tables, PackRegistration registered)
    {
        if (registered != null)
        {
            if (registered.ItemStacks.Count != 0 && _definitions.Any(d => d.Kind == ContentKindEnum.Item))
                throw new InvalidDataException("팩 품목과 사전 등록 품목을 함께 사용할 수 없습니다.");
            if (registered.Fluids != null && _definitions.Any(d => d.Kind == ContentKindEnum.Fluid))
                throw new InvalidDataException("팩 유체와 사전 등록 유체 설정을 함께 사용할 수 없습니다.");
            if (registered.Buildings != null && _definitions.Any(d => d.Kind == ContentKindEnum.Building))
                throw new InvalidDataException("팩 건물과 사전 등록 건물을 함께 사용할 수 없습니다.");
        }
        var baseRows = Enumerable.Range(1, _catalog.Count).Select(i => _catalog[i]).ToArray();
        _catalog = new ContentCatalog(baseRows.Concat(_definitions));
        _packSet = new ContentPackSet(_packs, _rows.Keys);
        var items = new Dictionary<int, ItemIndex>();
        foreach (var item in JObject.Parse(tables[ItemConfigInitSystem.DefaultResourcePath])["Items"])
        {
            int id = (int)item["ItemId"];
            items.Add(id, (ItemIndex)ConfigIdUtility.GetSequence(id));
            _stacks.Add(id, registered != null && registered.ItemStacks.Count != 0
                ? registered.ItemStacks[id] : (int)item["MaxStack"]);
        }
        var ordered = _definitions.OrderBy(d => d.Key, StringComparer.Ordinal).ToArray();
        var packItems = new List<PackItem>();
        var packFluids = new List<PackFluid>();
        if (registered?.Fluids != null)
        {
            foreach (var fluid in registered.Fluids)
            {
                _fluidTypes.Add(fluid.FluidId, (fluid.Phase, fluid.MaxStack));
            }
        }
        else
        {
            foreach (var fluid in JObject.Parse(tables[FluidConfigLoader.ResourcePath])["fluids"])
            {
                int id = (int)fluid["fluidId"];
                _fluidTypes.Add(id, (FluidConfigLoader.ParsePhase((string)fluid["phase"], id.ToString()), (int)fluid["maxStack"]));
            }
        }
        foreach (var resource in JObject.Parse(tables[WorldGenerationConfigLoader.DefaultResourcePath])["configs"])
        {
            if (resource["fluidId"] != null)
            {
                int id = (int)resource["fluidId"];
                _sourceAtlases.Add(id, (string)resource["atlasResourcePath"]);
                _resourceTiles.Add(id, id);
            }
            else
            {
                int id = (int)resource["itemId"];
                _resourceTiles.Add(id, items[id].Value);
            }
        }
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
                if (item.Deposit.HasValue) _resourceTiles.Add(id, item.Deposit.Value.TileId);
            }
            else if (definition.Kind == ContentKindEnum.Fluid)
            {
                var fluid = BuildFluid(definition, id);
                packFluids.Add(fluid);
                if (fluid.Source.HasValue) _resourceTiles.Add(id, id);
                _fluidTypes.Add(id, (fluid.Definition.Phase, fluid.Definition.MaxStack));
            }
        }
        PackBiomes biomes = null;
        foreach (var definition in ordered)
        {
            if (definition.Kind != ContentKindEnum.Biome) continue;
            biomes ??= new PackBiomes();
            biomes.Add(this, definition, _packSet.Resolve(definition.Key, definition.Kind));
        }
        var buildings = CollectBuildingTemplates(tables, items, ordered, registered?.Buildings);
        var recipes = JObject.Parse(tables[RecipeConfigLoader.DefaultResourcePath]);
        var research = JObject.Parse(tables[ResearchConfigLoader.DefaultResourcePath]);
        MergeProduction(ordered, recipes, research);
        try
        {
            var recipeData = RecipeConfigLoader.ParseJson(recipes.ToString(Formatting.None), items);
            PackRecipeRules.Apply(this, _packSet, recipeData);
            RecipeConfigLoader.ValidateRequiredRecipes(recipeData);
            var researchData = ResearchConfigLoader.ParseJson(research.ToString(Formatting.None), items, DescribeResearchCycle);
            ValidateResearchCapacity(researchData, items);
            ResearchConfigLoader.ValidateUnlocksAndBonuses(researchData, recipeData.Recipes.Select(row => row.Id).ToHashSet(), buildings);
            var goals = PackGoals.Build(this, ordered, _packSet, items, buildings);
            return new WorldContent(_catalog, _packSet, recipeData, researchData, packItems.AsReadOnly(), _buildings,
                packFluids.AsReadOnly(), biomes, _warnings.AsReadOnly(), goals);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException($"{string.Join(", ", _sources.Values)} / {error.Message}", error);
        }
    }

    private void ValidateResearchCapacity(ResearchConfigData data, Dictionary<int, ItemIndex> items)
    {
        var stacks = items.ToDictionary(pair => pair.Value, pair => _stacks[pair.Key]);
        long required = ResearchConfigLoader.CountInputSlots(data, stacks, out int overflow);
        if (overflow < 0) return;
        var definition = data.Definitions.First(d => overflow >= d.IngredientStart &&
            overflow < d.IngredientStart + d.IngredientCount);
        string source = ResearchConfigLoader.DefaultResourcePath;
        if (_packSet.TryGetKey(definition.StableId, out var key))
        {
            var entry = _rows[key]["ingredients"][overflow - definition.IngredientStart];
            source = $"{Source(key)} / {key} / {Location(entry)}";
        }
        throw new InvalidDataException($"{source} / 연구 입력 슬롯 {required}/{GameConstants.MaxStorageSlots}칸. " +
            $"품목별 최대 요구량의 {ResearchMaterialUtility.BufferedCycleCount}주기분을 보관합니다. 재료 종류나 주기당 수량을 줄이세요.");
    }

    private string DescribeResearchCycle(IReadOnlyList<int> cycle)
    {
        var keys = cycle.Select(id => _packSet.TryGetKey(id, out var key) ? key : id.ToString()).ToArray();
        string route = string.Join(" → ", keys);
        if (!_rows.TryGetValue(keys[0], out var first))
        {
            return route;
        }
        var edge = first["prerequisites"].First(token => (string)token == keys[1]);
        return $"{_sources[keys[0].Split(':')[0]]} / {Location(edge)} / 선행 연구 순환 / {route} / 순환하는 선행 조건을 제거하세요.";
    }

    private IReadOnlyList<BuildingConfigElement> CollectBuildingTemplates(Dictionary<string, string> tables, Dictionary<int, ItemIndex> items,
        ContentDefinition[] ordered, IReadOnlyList<BuildingConfigElement> registered)
    {
        string json = tables[BuildingConfigLoader.DefaultResourcePath];
        if (ordered.Any(d => d.Kind == ContentKindEnum.Building))
        {
            try
            {
                _buildings = new PackBuildings(json, tables[BuildingConfigLoader.DefaultMaterialsResourcePath], items,
                    ordered.Where(d => d.Kind == ContentKindEnum.Building), this);
            }
            catch (BuildingConfigLoader.FeatureException error) when (_packSet.TryGetKey(error.BuildingId, out var key))
            {
                var row = Definition(key);
                string location = row["features"] is JObject features
                    ? error.Field == null ? Location(features) : FieldLocation(features, error.Field)
                    : FieldLocation(row, "template");
                throw new InvalidDataException($"{Source(key)} ({key}) / {location} / {error.Reason}", error);
            }
            catch (Exception error) when (error is JsonException or ArgumentException)
            {
                throw new InvalidDataException($"{string.Join(", ", _sources.Values)} / buildings / {error.Message}", error);
            }
        }
        var buildings = _buildings?.Definitions ?? registered;
        if (buildings == null)
        {
            BuildingConfigLoader.ReadTables(json, tables[BuildingConfigLoader.DefaultMaterialsResourcePath], items,
                out var defaults, out _);
            buildings = defaults;
        }
        if (!BuildingConfigLoader.TryValidateFluidReferences(buildings, id =>
                _fluidTypes.TryGetValue(id, out var fluid) ? fluid.Phase : null, out var errorMessage))
        {
            throw new InvalidDataException($"건물의 유체 설정과 현재 유체 표가 일치하지 않습니다. {errorMessage}");
        }
        foreach (var config in buildings)
        {
            if (config.Crafting.IsPresent)
            {
                _crafters.Add(config.BuildingId, (config.Fluid.Role == FluidBuildingRole.Crafter, config.FluidPorts));
            }
        }
        return buildings;
    }

    private void MergeProduction(ContentDefinition[] ordered, JObject recipes, JObject research)
    {
        foreach (ContentDefinition definition in ordered)
        {
            try
            {
                if (definition.Kind is not (ContentKindEnum.Recipe or ContentKindEnum.Research))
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
                throw new InvalidDataException($"{Source(key)} ({key}) / {FieldLocation(_rows[key], "requiredResearch")} / requiredResearch에 대응하는 건물 해금 보상이 없습니다.");
            }
        }
    }

    private PackFluid BuildFluid(ContentDefinition definition, int id)
    {
        try
        {
            var row = _rows[definition.Key];
            RequireFields(row, "id", "displayName", "phase", "maxStack", "texture?", "source?");
            var fluid = new FluidDefinitionElement
            {
                FluidId = id,
                DisplayName = Label(row["displayName"], default(FixedString128Bytes).Capacity),
                Phase = FluidConfigLoader.ParsePhase(RequireString(row["phase"]), Location(row["phase"])),
                MaxStack = InRange(row["maxStack"], 1, int.MaxValue)
            };
            if (row["source"] == null)
            {
                return new PackFluid(fluid, Image(row), 0, null);
            }
            var source = ObjectValue(row["source"]);
            RequireFields(source, "template", "weight", "minPatchRadius", "maxPatchRadius", "cellFillChance", "texture?");
            int template = Reference(source["template"], ContentKindEnum.Fluid);
            if (fluid.Phase != FluidPhase.Liquid || !_sourceAtlases.TryGetValue(template, out string atlas))
            {
                throw new InvalidDataException($"{FieldLocation(row, "source")} / 액체와 기본 유체원 원형이 필요합니다.");
            }
            var config = new ResourceGenerationConfigElement(ItemIndex.None, NumberInRange(source["weight"], 0, 1),
                Integer(source["minPatchRadius"]), Integer(source["maxPatchRadius"]),
                NumberInRange(source["cellFillChance"], 0, 1), 0, 0)
            {
                FluidId = id,
                PackSeed = ResourceSeed(definition.Key),
                AtlasResourcePath = new FixedString128Bytes(atlas)
            };
            if (!WorldGenerationConfigLoader.TryValidateResourceParameters(config, out string error))
            {
                throw new InvalidDataException($"{FieldLocation(row, "source")} / {error}");
            }
            return new PackFluid(fluid, Image(row), template, config, ResourceAtlas(definition.Key, source));
        }
        catch (Exception error)
        {
            throw new InvalidDataException($"{definition.Source} ({definition.Key}) / {error.Message}", error);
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
                throw new InvalidDataException($"{FieldLocation(row, "template")} / 기본 품목 키가 필요합니다.");
            }
            int stack = Integer(row["maxStack"]);
            if (stack < 1)
            {
                throw new InvalidDataException($"{FieldLocation(row, "maxStack")} / 양수가 필요합니다.");
            }
            ItemIndex type = _packSet.ResolveItem(id);
            var source = row["deposit"] == null ? null : ObjectValue(row["deposit"]);
            var deposit = source == null ? (ResourceGenerationConfigElement?)null :
                BuildDeposit(definition.Key, type, template, source);
            return new PackItem(new ItemConfigElement(type, stack, id), template,
                Label(row["displayName"], default(FixedString128Bytes).Capacity), Image(row), deposit,
                ResourceAtlas(definition.Key, source));
        }
        catch (Exception error)
        {
            throw new InvalidDataException($"{definition.Source} ({definition.Key}) / {error.Message}", error);
        }
    }

    private static ResourceGenerationConfigElement BuildDeposit(string key, ItemIndex type, ItemIndex template, JObject row)
    {
        RequireFields(row, "weight", "minPatchRadius", "maxPatchRadius", "cellFillChance", "minAmount", "maxAmount", "texture?");
        if (template.Value < ItemIndex.Iron_Ore.Value || template.Value > ItemIndex.Stone.Value)
        {
            throw new InvalidDataException($"{Location(row)} / 기본 광물 원형이 필요합니다.");
        }
        var config = new ResourceGenerationConfigElement(type, NumberInRange(row["weight"], 0, 1),
            Integer(row["minPatchRadius"]), Integer(row["maxPatchRadius"]), NumberInRange(row["cellFillChance"], 0, 1),
            Integer(row["minAmount"]), Integer(row["maxAmount"]));
        if (!WorldGenerationConfigLoader.TryValidateResourceParameters(config, out string error))
        {
            throw new InvalidDataException($"{Location(row)} / {error}");
        }
        config.PackSeed = ResourceSeed(key);
        return config;
    }

    private PackImage ResourceAtlas(string key, JObject source)
    {
        if (source == null) return null;
        var image = VariantImage(key, source);
        if (image != null && !ResourceTileAtlasLayout.IsSupportedAtlas(image.Width, image.Height))
        {
            const int simple = ResourceTileAtlasLayout.AtlasSize;
            const int connected = ResourceTileAtlasLayout.ConnectedAtlasSize;
            throw new InvalidDataException($"{Location(source["texture"])} / {image.Width}×{image.Height} / " +
                $"광맥과 유체원은 {simple}×{simple} 또는 {connected}×{connected} 자원 아틀라스가 필요합니다.");
        }
        return image;
    }

    // 광맥과 유체원은 실행 중 배정된 번호가 아닌 영구 키로 후보를 계산한다.
    private static uint ResourceSeed(string key)
    {
        uint seed = 2166136261u;
        foreach (char c in key)
        {
            seed = unchecked((seed ^ c) * 16777619u);
        }
        return seed == 0 ? 1u : seed;
    }

    private JObject BuildRecipeRow(JObject row, int id)
    {
        RequireFields(row, "id", "building", "craftTime", "ingredients?", "output?", "fluidIngredients?", "fluidOutputs?",
            "displayName?", "byproducts?", "catalysts?", "when?", "waitForOutputs?");
        int building = Reference(row["building"], ContentKindEnum.Building);
        if (!_crafters.TryGetValue(building, out var crafter))
        {
            throw new InvalidDataException($"{FieldLocation(row, "building")} / 제작 기능 없음 {row["building"]}");
        }
        var fluidInputs = FluidAmounts(row, "fluidIngredients", false);
        var fluidOutputs = FluidAmounts(row, "fluidOutputs", true);
        if (!crafter.UsesFluid && (fluidInputs.Count != 0 || fluidOutputs.Count != 0))
        {
            throw new InvalidDataException($"{FieldLocation(row, "building")} / 유체 제작 기능이 필요합니다.");
        }
        PackBuildings.ValidateFluidPorts(crafter.Ports, row, fluidInputs, fluidOutputs);
        var inputs = row["ingredients"] == null ? new JArray() : Ingredients(row, allowEmpty: true);
        if (inputs.Count == 0 && fluidInputs.Count == 0)
        {
            throw new InvalidDataException($"{FieldLocation(row, "ingredients")} / 재료 누락");
        }
        if (row["output"] == null && fluidOutputs.Count == 0)
        {
            throw new InvalidDataException($"{FieldLocation(row, "output")} / 산출물 누락");
        }
        if (row["output"] == null && row["byproducts"] != null)
        {
            throw new InvalidDataException($"{Location(row["byproducts"])} / 고체 부산물은 주산출물 output이 필요합니다.");
        }
        PackRecipeRules.AddCatalysts(this, row, inputs);
        // 외부 팩의 각 재료는 중복 없이 한 스택 이하이므로 한 행이 전용 슬롯 한 칸을 차지한다.
        if (inputs.Count > GameConstants.MaxStorageSlots)
        {
            throw new InvalidDataException($"{FieldLocation(row, "ingredients")} / 제작기 입력 슬롯 {GameConstants.MaxStorageSlots}개 초과");
        }
        var recipe = new JObject
        {
            ["id"] = id, ["buildingId"] = building, ["craftTime"] = Duration(row["craftTime"]),
            ["ingredients"] = inputs, ["fluidIngredients"] = fluidInputs, ["fluidOutputs"] = fluidOutputs
        };
        if (row["output"] != null)
        {
            var output = Material(row["output"]);
            recipe["outputItemId"] = output["itemId"];
            recipe["outputAmount"] = output["amount"];
            if (row["byproducts"] != null)
            {
                recipe["byproducts"] = PackRecipeRules.Byproducts(this, row, output);
            }
        }
        return recipe;
    }

    internal ItemIndex Item(JToken token)
    {
        int id = Reference(token, ContentKindEnum.Item);
        return IsPackId(id) ? _packSet.ResolveItem(id) : (ItemIndex)ConfigIdUtility.GetSequence(id);
    }

    internal int Liquid(JToken token)
    {
        int id = Reference(token, ContentKindEnum.Fluid);
        if (!_fluidTypes.TryGetValue(id, out var fluid) || fluid.Phase != FluidPhase.Liquid || !_resourceTiles.ContainsKey(id))
        {
            throw new InvalidDataException($"{Location(token)} / 취수기에는 유체원이 등록된 액체가 필요합니다.");
        }
        return id;
    }

    private JArray FluidAmounts(JObject row, string name, bool output)
    {
        var result = new JArray();
        if (row[name] == null) return result;
        var entries = ArrayField(row, name);
        int capacity = default(FixedList128Bytes<FluidRecipeAmount>).Capacity;
        if (entries.Count > capacity)
        {
            throw new InvalidDataException($"{Location(entries)} / 유체는 방향별 최대 {capacity}종입니다.");
        }
        var seen = new HashSet<int>();
        foreach (var token in entries)
        {
            var entry = ObjectValue(token);
            RequireFields(entry, "fluid", "amount");
            int id = Reference(entry["fluid"], ContentKindEnum.Fluid);
            if (!seen.Add(id))
            {
                throw new InvalidDataException($"{Location(entry)} / 중복 유체");
            }
            double amount = FluidQuantity(entry["amount"]);
            if (!_fluidTypes.TryGetValue(id, out var fluid))
            {
                throw new InvalidDataException($"{Location(entry["fluid"])} / 사전 등록 설정에 해당 유체가 없습니다.");
            }
            if (output && amount > fluid.MaxStack)
            {
                throw new InvalidDataException($"{Location(entry["amount"])} / 유체 산출량이 maxStack을 초과합니다.");
            }
            result.Add(new JObject { ["fluidId"] = id, ["amount"] = amount });
        }
        return result;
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
            string source = $"{origin} / {Location(key)}";
            if (building && (_buildings == null || !_buildings.IsReward(target, id)))
            {
                throw new InvalidDataException($"{Location(key)} / 건물의 requiredResearch와 일치하지 않습니다. {key}");
            }
            if (!IsPackId(target) || !_unlocks.TryAdd(target, source))
            {
                throw new InvalidDataException($"{Location(key)} / 기본 또는 중복 해금 {key} {_unlocks.GetValueOrDefault(target)}");
            }
            rewards.Add(building
                ? new JObject { ["type"] = "BuildingUnlock", ["buildingId"] = target }
                : new JObject { ["type"] = "RecipeUnlock", ["recipeId"] = target });
        }
        if (rewards.Count == 0)
        {
            throw new InvalidDataException($"{FieldLocation(row, "unlocks")} / 해금 대상 누락");
        }
        var prerequisites = new JArray();
        var seen = new HashSet<int>();
        foreach (var key in ArrayField(row, "prerequisites"))
        {
            int prerequisite = Reference(key, ContentKindEnum.Research);
            if (prerequisite == id || !seen.Add(prerequisite))
            {
                throw new InvalidDataException($"{Location(key)} / 자기 자신 또는 중복 선행 연구 {key}");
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

    private JArray Ingredients(JObject row, bool allowEmpty = false)
    {
        var result = new JArray();
        var seen = new HashSet<int>();
        foreach (var token in ArrayField(row, "ingredients"))
        {
            var material = Material(token);
            if (!seen.Add((int)material["itemId"]))
            {
                throw new InvalidDataException($"{Location(token["item"])} / 중복 재료");
            }
            result.Add(material);
        }
        if (!allowEmpty && result.Count == 0)
        {
            throw new InvalidDataException($"{FieldLocation(row, "ingredients")} / 재료 누락");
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
            throw new InvalidDataException($"{Location(row["amount"])} / 1~{_stacks[item]} 필요");
        }
        return new JObject { ["itemId"] = item, ["amount"] = amount };
    }

    internal int Reference(JToken token, ContentKindEnum kind)
    {
        string key = RequireString(token);
        if (!key.Contains(":"))
        {
            throw new InvalidDataException($"{Location(token)} / 영구 키 필요 '{key}'");
        }
        var definition = _catalog[_catalog.Resolve(kind, key, Location(token))];
        // 기존 팩의 암묵적인 교차 참조는 계속 읽되, 독립 배포에 필요한 버전을 미리보기에서 안내한다.
        if (definition.LegacyId == 0 && token.Root is JObject root && root["id"]?.Type == JTokenType.String)
        {
            string owner = (string)root["id"];
            string target = key.Split(':')[0];
            if (owner != target && _dependencies.TryGetValue(owner, out var declared) &&
                !declared.ContainsKey(target) && _undeclared.Add((owner, target)))
            {
                string version = _packs.First(pack => pack.Id == target).Version;
                _warnings.Add($"{owner} / {Location(token)} / {key} 참조에 필요한 {target} {version}을 dependencies에 선언하세요.");
            }
        }
        return definition.LegacyId != 0 ? definition.LegacyId : _packSet.Resolve(key, kind);
    }
}
