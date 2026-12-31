using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

internal static partial class Program
{
    // BuildingConfigElement의 런타임 설정 한도.
    private const int MaxStorageSlots = 120;
    private const int MaxFuelTypes = 63;
    private const float MaxBeltSpeed = 7.5f;
    private const int DisplayNameCapacity = 125;
    private const int IdStride = ConfigIdUtility.CategoryStride;
    private const int BuildingCategory = ConfigIdUtility.BuildingCategory;
    private const int ItemCategory = ConfigIdUtility.ItemCategory;
    private const int RecipeCategory = ConfigIdUtility.RecipeCategory;
    private const int ResearchCategory = ConfigIdUtility.ResearchCategory;
    private const int BiomeCategory = ConfigIdUtility.FloorBiomeCategory;
    private const int FluidCategory = ConfigIdUtility.FluidCategory;


    private static readonly HashSet<string> ItemTypes =
    [
        "Iron_Ore", "Copper_Ore", "Coal", "Stone", "Iron", "Copper", "Iron_Stick", "Copper_Stick", "Drone"
    ];

    private static int Main(string[] args)
    {
        bool allConfigs = args.Length > 0 && args[0] == "--all";
        int inputIndex = allConfigs ? 1 : 0;
        int pathAndOptionCount = args.Length - inputIndex;
        bool checkOnly = pathAndOptionCount == 3 && args[^1] == "--check";
        if (pathAndOptionCount != 2 && !checkOnly)
        {
            Console.Error.WriteLine("Usage: TableBuilder <input.xml> <building-output.json> [--check]");
            Console.Error.WriteLine("       TableBuilder --all <tables-directory> <output-directory> [--check]");
            return 2;
        }

        try
        {
            if (!allConfigs &&
                (!string.Equals(Path.GetExtension(args[0]), ".xml", StringComparison.OrdinalIgnoreCase) ||
                 !string.Equals(Path.GetExtension(args[1]), ".json", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidDataException("Expected an XML input path and a JSON output path.");
            }
            string buildingPath = allConfigs
                ? Path.Combine(Path.GetFullPath(args[inputIndex]), "BuildingDefinitions.xml")
                : Path.GetFullPath(args[inputIndex]);
            string tableDirectory = Path.GetDirectoryName(buildingPath)!;
            string materialsPath = Path.Combine(tableDirectory, "BuildingConstructionMaterials.xml");
            XElement buildingDefinitions = ReadTable(buildingPath, "BuildingDefinitions");
            XElement materialTable = ReadTable(materialsPath, "BuildingConstructionMaterials");
            XElement ReadConfig(string name) => ReadTable(Path.Combine(tableDirectory, name + ".xml"), name, "GameConfigs.xsd");
            XElement fluidTable = ReadConfig("FluidConfig");
            XElement itemTable = ReadConfig("ItemConfig");
            XElement researchTable = ReadConfig("ResearchConfig");
            XElement? recipeTable = allConfigs ? ReadConfig("CrafterRecipeConfig") : null;
            bool hasMiningTargets = buildingDefinitions.Descendants("Mining").Any(row => row.Element("Targets") != null);
            XElement? worldTable = allConfigs || hasMiningTargets ? ReadConfig("WorldGenerationConfig") : null;
            var catalog = BuildCatalog(buildingDefinitions, itemTable, fluidTable, researchTable, recipeTable, worldTable);
            var fluids = ReadFluidConfig(fluidTable);
            var items = ReadItemDefinitions(itemTable);
            ResolveReferences(catalog, researchTable, recipeTable);
            var researchIds = new HashSet<int>();
            foreach (var row in researchTable.Element("Researches")!.Elements("Research"))
            {
                int id = ReadId(row, "researchId", ResearchCategory);
                if (!researchIds.Add(id))
                {
                    throw Invalid(row, $"Duplicate researchId {id}.");
                }
            }
            var minerals = worldTable?.Element("Resources")!.Elements("Resource")
                .Where(resource => resource.Attribute("itemId") != null)
                .Select(resource => ReadRegisteredItemId(resource, "itemId", items)).ToHashSet() ?? new HashSet<int>();
            var buildings = BuildDefinitions(buildingDefinitions, researchIds, items, fluids, minerals);
            ValidateBuildingResearchUnlocks(researchTable, buildings);
            var featuresById = buildings.ToDictionary(row => (int)row["buildingId"], row => (Dictionary<string, object>)row["features"]);
            var buildingConstructionMaterials = ReadMaterials(materialTable, featuresById, items);
            var jsonOptions = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            };
            string buildingOutput = allConfigs
                ? Path.Combine(Path.GetFullPath(args[inputIndex + 1]), "BuildingDefinitions.json")
                : Path.GetFullPath(args[inputIndex + 1]);
            string outputDirectory = Path.GetDirectoryName(buildingOutput)!;
            string buildingName = Path.GetFileNameWithoutExtension(buildingOutput);
            if (string.Equals(buildingName, "ContentCatalog", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("ContentCatalog is reserved for the identity mapping.");
            }
            if (string.Equals(buildingName, "BuildingConstructionMaterials", StringComparison.OrdinalIgnoreCase) ||
                buildingName.EndsWith(".BuildingConstructionMaterials", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("BuildingConstructionMaterials is reserved for the material output filename.");
            bool isRuntimeBuildingOutput = string.Equals(buildingName, "BuildingDefinitions", StringComparison.OrdinalIgnoreCase);
            string materialName = isRuntimeBuildingOutput
                ? "BuildingConstructionMaterials.json"
                : buildingName + ".BuildingConstructionMaterials.json";
            string materialOutput = Path.Combine(outputDirectory, materialName);

            var outputs = new Dictionary<string, string>
            {
                [buildingOutput] = FormatJson(new { buildingDefinitions = buildings }, jsonOptions),
                [materialOutput] = FormatJson(new { buildingConstructionMaterials }, jsonOptions)
            };
            if (allConfigs)
            {
                foreach (var config in ReadGameConfigs(tableDirectory, buildings, items, researchTable, fluids, recipeTable!, worldTable!))
                {
                    outputs.Add(Path.Combine(outputDirectory, config.Key), FormatJson(config.Value, jsonOptions));
                }
                catalog.ValidateLegacyBindings(items.ToDictionary(pair => pair.Key, pair => pair.Value.ItemType));
                outputs.Add(Path.Combine(outputDirectory, "ContentCatalog.json"), FormatJson(new
                {
                    entries = Enumerable.Range(1, catalog.Count).Select(index => new
                    {
                        key = catalog[index].Key,
                        legacyId = catalog[index].LegacyId
                    })
                }, jsonOptions));
            }
            bool standaloneRuntime = !allConfigs && isRuntimeBuildingOutput;
            int[] intakeFluidIds = standaloneRuntime
                ? buildingDefinitions.Descendants("WaterIntake").Select(row => (int)row.Attribute("fluidId")!).Distinct().ToArray()
                : [];
            var standaloneCrafterIds = standaloneRuntime ? CraftingBuildingIds(buildings) : null;
            var expectedWorld = !allConfigs && hasMiningTargets
                ? JsonSerializer.SerializeToNode(ReadWorldGeneration(worldTable!, items, fluids), jsonOptions)
                : null;
            WriteOrCheckOutputs(outputDirectory, outputs, checkOnly, intakeFluidIds, standaloneCrafterIds,
                isRuntimeBuildingOutput ? catalog : null, standaloneRuntime ? expectedWorld : null);
            Console.WriteLine($"Validated {buildings.Count} buildings and {buildingConstructionMaterials.Count} construction materials.");
            if (allConfigs)
            {
                Console.WriteLine("Validated item, starting item, recipe, research, drone, fluid, and world generation tables.");
            }
            foreach (string path in outputs.Keys)
            {
                Console.WriteLine(path);
            }
            return 0;
        }
        catch (Exception error) when (error is XmlException or XmlSchemaException or IOException or
                                      UnauthorizedAccessException or InvalidDataException)
        {
            Console.Error.WriteLine($"TableBuilder: {error.Message}");
            return 1;
        }
    }

    private static XElement ReadTable(string path, string expectedRoot, string schemaName = "BuildingDefinitions.xsd")
    {
        var settings = new XmlReaderSettings { ValidationType = ValidationType.Schema, DtdProcessing = DtdProcessing.Prohibit };
        settings.Schemas.Add(null, Path.Combine(AppContext.BaseDirectory, "Tables", schemaName));
        try
        {
            using var reader = XmlReader.Create(path, settings);
            XElement root = XDocument.Load(reader, LoadOptions.SetLineInfo | LoadOptions.SetBaseUri).Root!;
            if (root.Name != expectedRoot)
                throw Invalid(root, $"Expected root element {expectedRoot}.");
            return root;
        }
        catch (Exception error) when (error is XmlException or XmlSchemaValidationException)
        {
            int line = error is XmlException xml ? xml.LineNumber : ((XmlSchemaException)error).LineNumber;
            throw new InvalidDataException($"{path}, line {line}: {error.Message}", error);
        }
    }

    private static List<Dictionary<string, object>> BuildDefinitions(XElement table, HashSet<int> researchIds,
        IReadOnlyDictionary<int, ItemDefinition> items, FluidTable fluids, IReadOnlySet<int> minerals)
    {
        var definitions = new List<Dictionary<string, object>>();
        int bootstrapCount = 0;
        foreach (var row in table.Element("Buildings")!.Elements("Building"))
        {
            int id = ReadId(row, "buildingId", BuildingCategory);
            string name = (string)row.Attribute("displayName")!;
            int researchId = (int)row.Attribute("requiredResearchId")!;
            if (string.IsNullOrWhiteSpace(name) || Encoding.UTF8.GetByteCount(name) > DisplayNameCapacity)
                throw Invalid(row, $"displayName must be nonempty and fit {DisplayNameCapacity} UTF-8 bytes.");
            if (researchId != 0)
            {
                ReadId(row, "requiredResearchId", ResearchCategory);
                if (!researchIds.Contains(researchId))
                    throw Invalid(row, $"requiredResearchId {researchId} is missing from ResearchConfig.");
            }

            var featureTable = row.Element("Features")!;
            int width = (int)row.Attribute("width")!;
            int height = (int)row.Attribute("height")!;
            var features = ReadBuildingFeatures(featureTable, items, fluids, minerals, width, height);
            if ((string?)featureTable.Element("Placement")?.Attribute("mode") == "BootstrapOnly")
            {
                if (!features.ContainsKey("itemStorage") || !features.ContainsKey("droneStation") ||
                    (bool?)featureTable.Element("Placement")?.Attribute("indestructible") != true)
                    throw Invalid(row, "BootstrapOnly requires ItemStorage, DroneStation, and indestructible=true.");
                bootstrapCount++;
            }
            var definition = new Dictionary<string, object>
            {
                ["buildingId"] = id,
                ["displayName"] = name,
                ["textureResourcePath"] = ReadTextureResourcePath(row, id),
                ["isUnlockedByDefault"] = (bool)row.Attribute("isUnlockedByDefault")!,
                ["requiredResearchId"] = researchId,
                ["footprint"] = new[] { width, height },
                ["features"] = features
            };
            const string cornerTextureAttribute = "cornerTextureResourcePath";
            if (!string.IsNullOrEmpty((string?)row.Attribute(cornerTextureAttribute)))
                definition.Add(cornerTextureAttribute, ReadTextureResourcePath(row, id, cornerTextureAttribute));
            definitions.Add(definition);
        }
        if (bootstrapCount != 1)
            throw Invalid(table, "Exactly one building must define BootstrapOnly placement.");
        return definitions;
    }

    private static Dictionary<string, object> ReadBuildingFeatures(XElement features,
        IReadOnlyDictionary<int, ItemDefinition> items, FluidTable fluids, IReadOnlySet<int> minerals, int width, int height)
    {
        var result = new Dictionary<string, object>();
        BuildingItemIOConfig itemIO = default;
        long slots = 0;
        foreach (var feature in features.Elements())
        {
            string name = feature.Name.LocalName;
            string key = JsonNamingPolicy.CamelCase.ConvertName(name);
            switch (name)
            {
                case "UndergroundBelt":
                case "UndergroundPipe":
                    bool tunnelBelt = name == "UndergroundBelt";
                    if (width != 1 || height != 1 || features.Elements().Count() != (tunnelBelt ? 1 : 2) ||
                        !tunnelBelt && (string?)features.Element("FluidStorage")?.Attribute("kind") != "Pipe")
                        throw Invalid(feature, "Underground end requires a single tile and its transport role.");
                    int maximumGap = (int)feature.Attribute("maximumGap")!;
                    result.Add(key, tunnelBelt ? (object)new { maximumGap, speed = ReadPositiveFloat(feature, "speed") } : new { maximumGap });
                    break;
                case "Mining" when feature.Element("Targets") is XElement targets:
                    var ids = new HashSet<int>();
                    var rows = new List<object>();
                    foreach (var target in targets.Elements("Target"))
                    {
                        int id = ReadRegisteredItemId(target, "itemId", items);
                        if (!minerals.Contains(id) || !ids.Add(id))
                            throw Invalid(target, $"Missing mineral deposit or duplicate mining target itemId {id}.");
                        rows.Add(new { itemId = id });
                    }
                    result.Add(key, new { speed = ReadPositiveFloat(feature, "speed"), targets = rows });
                    break;
                case "BeltTransport":
                case "Mining":
                case "Research":
                    float speed = ReadPositiveFloat(feature, "speed");
                    if (name == "BeltTransport" && speed > MaxBeltSpeed)
                        throw Invalid(feature, "Belt speed exceeds the supported maximum.");
                    result.Add(key, new { speed });
                    break;
                case "Crafting":
                    result.Add(key, new
                    {
                        speed = ReadPositiveFloat(feature, "speed"),
                        fluidInputPerSecond = feature.Attribute("fluidInputPerSecond") == null ? 4 : ReadFluidQuantity(feature, "fluidInputPerSecond"),
                        fluidOutputPerSecond = feature.Attribute("fluidOutputPerSecond") == null ? 4 : ReadFluidQuantity(feature, "fluidOutputPerSecond")
                    });
                    break;
                case "BeltRouting":
                    if (width != 1 || height != 1 || features.Elements().Count() != 1)
                        throw Invalid(feature, "BeltRouting requires a 1x1 building with no other features.");
                    result.Add(key, new { mode = (string)feature.Attribute("mode")! });
                    break;
                case "ItemStorage":
                    int itemSlots = (int)feature.Attribute("slots")!;
                    slots += itemSlots;
                    result.Add(key, new { slots = itemSlots, filterEditable = (bool)feature.Attribute("filterEditable")! });
                    break;
                case "PowerGrid":
                    result.Add(key, new
                    {
                        supplyRange = (int)feature.Attribute("supplyRange")!,
                        connectionRange = (int)feature.Attribute("connectionRange")!
                    });
                    break;
                case "WorkPower":
                    result.Add(key, new { maximumConsumption = ReadPositiveFloat(feature, "maximumConsumption") });
                    break;
                case "PowerGeneration":
                    var generation = new Dictionary<string, object>
                    {
                        ["maximumGeneration"] = ReadPositiveFloat(feature, "maximumGeneration")
                    };
                    if (feature.Element("FuelStorage") is XElement fuelStorage)
                    {
                        int fuelSlots = (int)fuelStorage.Attribute("slots")!;
                        slots += fuelSlots;
                        var fuelIds = new HashSet<int>();
                        var fuels = new List<object>();
                        foreach (var fuel in fuelStorage.Elements("Fuel"))
                        {
                            int itemId = ReadId(fuel, "itemId", ItemCategory);
                            if (!items.TryGetValue(itemId, out var item) || item.ItemType == "Drone" || !fuelIds.Add(itemId))
                                throw Invalid(fuel, $"Invalid or duplicate fuel itemId {itemId}.");
                            if (fuels.Count == MaxFuelTypes)
                                throw Invalid(fuel, $"FuelStorage supports at most {MaxFuelTypes} fuel types.");
                            fuels.Add(new { itemId, energyPerItem = ReadPositiveFloat(fuel, "energyPerItem") });
                        }
                        generation.Add("fuelStorage", new { slots = fuelSlots, beltOutput = (bool)fuelStorage.Attribute("beltOutput")!, fuels });
                    }
                    result.Add(key, generation);
                    break;
                case "DroneStation":
                    int droneSlots = (int)feature.Attribute("droneSlots")!;
                    slots += droneSlots;
                    result.Add(key, new { rangeInChunks = Math.Max(0, (int)feature.Attribute("rangeInChunks")!), droneSlots });
                    break;
                case "DroneCharging":
                    result.Add(key, new Dictionary<string, object>());
                    break;
                case "ItemIO":
                    var input = feature.Element("Input")!;
                    var output = feature.Element("Output")!;
                    itemIO = new BuildingItemIOConfig
                    {
                        IsPresent = true,
                        BeltInput = (bool)input.Attribute("belt")!,
                        DroneInput = (bool)input.Attribute("drone")!,
                        BeltOutput = (bool)output.Attribute("belt")!,
                        DroneOutput = (bool)output.Attribute("drone")!
                    };
                    result.Add("itemIO", new
                    {
                        input = new { belt = itemIO.BeltInput, drone = itemIO.DroneInput },
                        output = new { belt = itemIO.BeltOutput, drone = itemIO.DroneOutput }
                    });
                    break;
                case "Placement":
                    result.Add(key, new { mode = (string)feature.Attribute("mode")!, indestructible = (bool)feature.Attribute("indestructible")! });
                    break;
                case "FluidStorage":
                case "FluidPump":
                case "WaterIntake":
                    break;
                default:
                    throw Invalid(feature, $"Unsupported building feature {name}.");
            }
        }

        ReadBuildingFluidFeatures(features, result, fluids, width, height);
        var rules = new BuildingFeatureRules
        {
            ItemIO = itemIO,
            Mining = result.ContainsKey("mining"),
            Crafting = result.ContainsKey("crafting"),
            Research = result.ContainsKey("research"),
            FluidPump = result.ContainsKey("fluidPump"),
            GroundCollection = false,
            WorkPower = result.ContainsKey("workPower"),
            DroneCharging = result.ContainsKey("droneCharging"),
            ItemStorage = result.ContainsKey("itemStorage"),
            DroneStation = result.ContainsKey("droneStation"),
            FuelStorage = features.Element("PowerGeneration")?.Element("FuelStorage") != null,
            Underground = result.ContainsKey("undergroundBelt") || result.ContainsKey("undergroundPipe"),
            BeltTransport = result.ContainsKey("beltTransport"),
            BeltRouting = result.ContainsKey("beltRouting"),
            PowerGrid = result.ContainsKey("powerGrid"),
            PowerGeneration = result.ContainsKey("powerGeneration"),
            FluidFacility = result.ContainsKey("fluidStorage") || result.ContainsKey("waterIntake")
        };
        var conflict = rules.FindConflict();
        if (conflict == BuildingFeatureConflictEnum.ItemTransport)
            throw Invalid(features.Element("ItemIO")!, "ItemIO requires a supported inventory for each enabled route.");
        if (conflict != BuildingFeatureConflictEnum.None || slots > MaxStorageSlots)
            throw Invalid(features, $"Invalid feature combination or combined storage capacity above {MaxStorageSlots}.");
        return result;
    }

    private static string ReadTextureResourcePath(XElement row, int id, string attributeName = "textureResourcePath")
    {
        string path = (string)row.Attribute(attributeName)!;
        if (!IsTextureResourcePath(path))
        {
            throw Invalid(row, $"Row {id}: {attributeName} '{path}' must be an extensionless path under Resources/Sprites.");
        }

        return path;
    }

    private static bool IsTextureResourcePath(string path) =>
        path.StartsWith("Sprites/", StringComparison.Ordinal) && !Path.HasExtension(path) &&
        path.IndexOfAny(new[] { '\\', ':', '*', '?', '"', '<', '>', '|' }) < 0 &&
        !path.Any(char.IsControl) &&
        !path.Split('/').Any(segment => segment.Length == 0 || segment is "." or ".." || segment != segment.Trim());

    private sealed record ConstructionMaterialRow(int BuildingId, int ItemId, int Quantity);

    private static List<ConstructionMaterialRow> ReadMaterials(
        XElement table, IReadOnlyDictionary<int, Dictionary<string, object>> featuresById, IReadOnlyDictionary<int, ItemDefinition> items)
    {
        var materials = new List<ConstructionMaterialRow>();
        foreach (var row in table.Elements("Material"))
        {
            int buildingId = ReadId(row, "buildingId", BuildingCategory);
            if (!featuresById.TryGetValue(buildingId, out var features))
                throw Invalid(row, $"buildingId {buildingId} is missing from BuildingDefinitions.");
            int itemId = ReadRegisteredItemId(row, "itemId", items);
            int quantity = (int)row.Attribute("quantity")!;
            if (quantity > int.MaxValue / 2 && (features.ContainsKey("undergroundBelt") || features.ContainsKey("undergroundPipe")))
                throw Invalid(row, "Underground pair refund exceeds the supported quantity.");
            materials.Add(new ConstructionMaterialRow(buildingId, itemId, quantity));
        }
        return materials;
    }

    private static int ReadId(XElement row, string attribute, int category)
    {
        int id = (int)row.Attribute(attribute)!;
        if (id / IdStride != category || id % IdStride == 0)
        {
            throw Invalid(row, $"{attribute} {id} must use category {category} and a nonzero five-digit number.");
        }
        return id;
    }

    private static InvalidDataException Invalid(XElement row, string reason)
    {
        var line = (IXmlLineInfo)row;
        string? id = (string?)row.Attribute("buildingId") ?? (string?)row.Parent?.Attribute("buildingId");
        string path = new Uri(row.BaseUri).LocalPath;
        string rowKey = id == null ? string.Empty : $", buildingId {id}";
        return new InvalidDataException($"{path}, line {line.LineNumber}, {row.Name}{rowKey}: {reason}");
    }

    private static string FormatJson<T>(T table, JsonSerializerOptions options)
    {
        return JsonSerializer.Serialize(table, options).Replace("\r\n", "\n") + "\n";
    }

    private static string HashText(string text)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static void WriteOrCheckOutputs(string directory, Dictionary<string, string> outputs, bool checkOnly,
        int[] intakeFluidIds, IReadOnlySet<int>? standaloneCrafterIds, ContentCatalog? catalog, JsonNode? expectedWorld)
    {
        string directoryKey = OperatingSystem.IsWindows() ? directory.ToUpperInvariant() : directory;
        using var outputMutex = new Mutex(false, $"PlanetMinerTableBuilder-{HashText(directoryKey)}");
        try
        {
            if (!outputMutex.WaitOne(TimeSpan.FromSeconds(30)))
                throw new IOException($"Another TableBuilder is publishing to {directory}.");
        }
        catch (AbandonedMutexException)
        {
            // 종료된 작성자가 남긴 파일도 새로 읽어 비교한다.
        }

        try
        {
            if (expectedWorld != null)
            {
                string path = Path.Combine(directory, "WorldGenerationConfig.json");
                try
                {
                    if (!File.Exists(path) || !JsonNode.DeepEquals(expectedWorld, JsonNode.Parse(File.ReadAllText(path))))
                        throw new InvalidDataException($"Missing or stale {path} for mining targets. Run --all.");
                }
                catch (JsonException error)
                {
                    throw new InvalidDataException($"Invalid {path} for mining targets. Run --all.", error);
                }
            }
            if (standaloneCrafterIds != null)
            {
                string recipePath = Path.Combine(directory, "CrafterRecipeConfig.json");
                if (File.Exists(recipePath))
                {
                    ValidateRecipeBuildingOutput(recipePath, standaloneCrafterIds);
                }
            }
            if (intakeFluidIds.Length > 0)
            {
                string fluidPath = Path.Combine(directory, "FluidConfig.json");
                bool hasRuntimeTables = File.Exists(Path.Combine(directory, "ItemConfig.json")) &&
                    File.Exists(Path.Combine(directory, "CrafterRecipeConfig.json"));
                if (File.Exists(fluidPath) || hasRuntimeTables)
                {
                    ValidateIntakeFluidOutput(fluidPath, intakeFluidIds);
                }
            }

            if (catalog != null)
            {
                ValidateExistingCatalog(directory, catalog, standaloneCrafterIds != null);
            }

            var changed = new List<KeyValuePair<string, string>>();
            foreach (var output in outputs)
            {
                string? current = File.Exists(output.Key) ? File.ReadAllText(output.Key) : null;
                if (checkOnly)
                {
                    CheckOutput(output.Key, current, output.Value);
                }
                else if (current != output.Value)
                {
                    changed.Add(output);
                }
            }
            if (changed.Count != 0)
            {
                PublishOutputs(directory, changed);
            }
        }
        finally
        {
            outputMutex.ReleaseMutex();
        }
    }

    private static void CheckOutput(string path, string? existing, string expected)
    {
        if (existing == null)
            throw new InvalidDataException($"Generated JSON is missing: {path}");
        if (existing.Replace("\r\n", "\n") != expected)
            throw new InvalidDataException($"Generated JSON is stale: {path}");
    }

    private static void PublishOutputs(string directory, List<KeyValuePair<string, string>> outputs)
    {
        var staged = new List<(string Target, string Temporary, string? Backup)>(outputs.Count);
        var retainedBackups = new HashSet<string>();
        try
        {
            foreach (var output in outputs)
            {
                string temporary = Path.Combine(directory, "." + Path.GetRandomFileName() + ".tmp");
                string? backup = File.Exists(output.Key) ? Path.Combine(directory, "." + Path.GetRandomFileName() + ".bak") : null;
                staged.Add((output.Key, temporary, backup));
                File.WriteAllText(temporary, output.Value);
                if (backup != null)
                {
                    File.Copy(output.Key, backup);
                }
            }

            int published = 0;
            try
            {
                foreach (var output in staged)
                {
                    File.Move(output.Temporary, output.Target, overwrite: true);
                    published++;
                }
            }
            catch (Exception publishError) when (publishError is IOException or UnauthorizedAccessException)
            {
                var restoreFailures = new List<string>();
                for (int i = published - 1; i >= 0; i--)
                {
                    var output = staged[i];
                    try
                    {
                        if (output.Backup == null)
                        {
                            File.Delete(output.Target);
                        }
                        else
                        {
                            File.Move(output.Backup, output.Target, overwrite: true);
                        }
                    }
                    catch (Exception restoreError) when (restoreError is IOException or UnauthorizedAccessException)
                    {
                        string recovery = output.Backup == null ? "Rerun the builder." : $"Backup: '{output.Backup}'.";
                        restoreFailures.Add($"'{output.Target}': {restoreError.Message} {recovery}");
                        if (output.Backup != null)
                        {
                            retainedBackups.Add(output.Backup);
                        }
                    }
                }
                if (restoreFailures.Count != 0)
                {
                    throw new IOException($"Unable to restore some outputs after a failed publish. {string.Join(" ", restoreFailures)}", publishError);
                }
                throw;
            }
        }
        finally
        {
            foreach (var output in staged)
            {
                File.Delete(output.Temporary);
                if (output.Backup != null && !retainedBackups.Contains(output.Backup))
                {
                    File.Delete(output.Backup);
                }
            }
        }
    }
}
