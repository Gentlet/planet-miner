using System.Text.Json;
using System.Text;
using System.Text.Json.Serialization;
using System.Xml.Linq;

internal static partial class Program
{
    private const int MaxInitialChunkSize = 3;
    private const int MaxResourcePatchRadius = 5;
    private const int ChunkSize = 16;

    private static Dictionary<string, object> ReadGameConfigs(
        string tableDirectory, IReadOnlyList<Dictionary<string, object>> buildings,
        IReadOnlyDictionary<int, ItemDefinition> items, XElement researchTable, FluidTable fluids,
        XElement recipeTable, XElement worldTable)
    {
        XElement Read(string name) => ReadTable(Path.Combine(tableDirectory, name + ".xml"), name, "GameConfigs.xsd");

        var recipeIds = new HashSet<int>();
        var recipes = ReadRecipes(recipeTable, items, recipeIds, fluids, CraftingBuildingIds(buildings));
        var bootstrap = buildings.Select(building => (Dictionary<string, object>)building["features"])
            .Single(features => features.TryGetValue("placement", out var placement) &&
                JsonSerializer.SerializeToElement(placement).GetProperty("mode").GetString() == "BootstrapOnly");
        int startingSlots = JsonSerializer.SerializeToElement(bootstrap["itemStorage"]).GetProperty("slots").GetInt32();
        int startingDroneSlots = JsonSerializer.SerializeToElement(bootstrap["droneStation"]).GetProperty("droneSlots").GetInt32();
        return new Dictionary<string, object>
        {
            // Unity ItemConfig의 필드 이름은 PascalCase다.
            ["ItemConfig.json"] = new Dictionary<string, object>
            {
                ["Items"] = items.Select(item => new Dictionary<string, object>
                {
                    ["ItemId"] = item.Key,
                    ["ItemType"] = item.Value.ItemType,
                    ["MaxStack"] = item.Value.MaxStack,
                    ["TextureResourcePath"] = item.Value.TextureResourcePath
                }).ToArray()
            },
            ["StartingItemConfig.json"] = ReadStartingItems(Read("StartingItemConfig"), items,
                startingSlots, startingDroneSlots),
            ["CrafterRecipeConfig.json"] = recipes,
            ["ResearchConfig.json"] = ReadResearch(researchTable, items, recipeIds, buildings),
            ["DroneConfig.json"] = ReadDrone(Read("DroneConfig")),
            ["WorldGenerationConfig.json"] = ReadWorldGeneration(worldTable, items, fluids),
            ["FluidConfig.json"] = CreateFluidConfigOutput(fluids)
        };
    }

    private sealed record ItemDefinition(string ItemType, int MaxStack, string TextureResourcePath);

    private static Dictionary<int, ItemDefinition> ReadItemDefinitions(XElement table)
    {
        var items = new Dictionary<int, ItemDefinition>();
        var itemTypes = new HashSet<string>();
        foreach (var row in table.Elements("Item"))
        {
            string itemType = (string)row.Attribute("itemType")!;
            if (!ItemTypes.Contains(itemType))
            {
                throw Invalid(row, $"Unknown itemType '{itemType}'.");
            }
            if (!itemTypes.Add(itemType))
            {
                throw Invalid(row, $"Duplicate itemType '{itemType}'.");
            }
            int id = ReadId(row, "itemId", ItemCategory);
            string textureResourcePath = ReadTextureResourcePath(row, id);
            if (!items.TryAdd(id, new ItemDefinition(itemType, (int)row.Attribute("maxStack")!, textureResourcePath)))
            {
                throw Invalid(row, $"Duplicate itemId {id}.");
            }
        }
        string[] missing = ItemTypes.Where(type => !itemTypes.Contains(type)).ToArray();
        if (missing.Length != 0)
        {
            throw Invalid(table, $"Missing item definitions: {string.Join(", ", missing)}.");
        }
        return items;
    }

    private static object ReadStartingItems(
        XElement table, IReadOnlyDictionary<int, ItemDefinition> items, int generalSlots, int dedicatedSlots)
    {
        var seen = new HashSet<int>();
        var startingItems = new List<object>();
        long requiredGeneralSlots = 0;
        long requiredDroneSlots = 0;
        foreach (var row in table.Elements("Item"))
        {
            int itemId = ReadRegisteredItemId(row, "itemId", items);
            if (!seen.Add(itemId))
            {
                throw Invalid(row, $"Duplicate starting itemId {itemId}.");
            }
            var item = items[itemId];
            int quantity = (int)row.Attribute("quantity")!;
            long requiredSlots = CountStackSlots(quantity, item.MaxStack);
            if (item.ItemType == "Drone")
            {
                requiredDroneSlots += requiredSlots;
            }
            else
            {
                requiredGeneralSlots += requiredSlots;
            }
            startingItems.Add(new { itemId, quantity });
        }

        // 부트스트랩과 같이 일반 품목의 공간을 먼저 확보하고 드론은 전용 슬롯과 남은 일반 슬롯을 사용한다.
        if (requiredGeneralSlots > generalSlots)
        {
            throw Invalid(table, $"Starting items require {requiredGeneralSlots} general slots. The main facility has {generalSlots}.");
        }
        long availableDroneSlots = dedicatedSlots + (generalSlots - requiredGeneralSlots);
        if (requiredDroneSlots > availableDroneSlots)
        {
            throw Invalid(table, $"Starting drones require {requiredDroneSlots} slots. The main facility has {availableDroneSlots} available.");
        }
        return new { items = startingItems };
    }

    private static HashSet<int> CraftingBuildingIds(IReadOnlyList<Dictionary<string, object>> buildings) =>
        buildings.Where(row => ((Dictionary<string, object>)row["features"]).ContainsKey("crafting"))
            .Select(row => (int)row["buildingId"]).ToHashSet();

    private sealed record RecipeBuildingReference(int Id, int BuildingId);
    private sealed record RecipeBuildingReferences(RecipeBuildingReference[] Recipes);

    private static void ValidateRecipeBuildingOutput(string path, IReadOnlySet<int> craftingBuildingIds)
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        RecipeBuildingReferences? file;
        try
        {
            file = JsonSerializer.Deserialize<RecipeBuildingReferences>(File.ReadAllText(path), options);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"Invalid recipe JSON: {path}. Run --all.", error);
        }
        if (file == null)
        {
            throw new InvalidDataException($"Invalid recipe JSON: {path}. Run --all.");
        }
        if (file.Recipes == null)
        {
            throw new InvalidDataException($"Missing recipes in {path}. Run --all.");
        }
        if (file.Recipes.Length == 0)
        {
            throw new InvalidDataException($"Empty recipes in {path}. Run --all.");
        }
        foreach (var recipe in file.Recipes)
        {
            if (recipe == null)
            {
                throw new InvalidDataException($"Null recipe in {path}. Run --all.");
            }
            if (!craftingBuildingIds.Contains(recipe.BuildingId))
            {
                throw new InvalidDataException($"Recipe {recipe.Id} requires buildingId {recipe.BuildingId} to have Crafting. Run --all.");
            }
        }
    }

    private static object ReadRecipes(
        XElement table, IReadOnlyDictionary<int, ItemDefinition> items, HashSet<int> recipeIds,
        FluidTable fluids, IReadOnlySet<int> craftingBuildingIds)
    {
        var recipes = new List<Dictionary<string, object>>();
        foreach (var row in table.Elements("Recipe"))
        {
            int id = ReadId(row, "id", RecipeCategory);
            int buildingId = ReadId(row, "buildingId", BuildingCategory);
            if (!craftingBuildingIds.Contains(buildingId))
            {
                throw Invalid(row, $"Recipe {id} requires buildingId {buildingId} to have Crafting.");
            }
            if (!recipeIds.Add(id))
            {
                throw Invalid(row, $"Duplicate recipe ID {id}.");
            }
            var ingredients = ReadIngredients(row.Element("Ingredients")!, items, int.MaxValue);
            long requiredSlots = ingredients.Sum(ingredient => CountStackSlots(ingredient.Amount, items[ingredient.ItemId].MaxStack));
            if (requiredSlots > MaxStorageSlots)
            {
                throw Invalid(row, $"Recipe {id} requires {requiredSlots} input slots, exceeding the crafter limit of {MaxStorageSlots}.");
            }
            var fluidIngredients = ReadFluidAmounts(row.Element("FluidIngredients"), fluids);
            var fluidOutputs = ReadFluidAmounts(row.Element("FluidOutputs"), fluids);
            foreach (var output in fluidOutputs)
            {
                if (output.Amount > fluids.Definitions[output.FluidId].MaxStack)
                {
                    throw Invalid(row, $"Recipe {id} fluid output {output.FluidId} exceeds one MaxStack.");
                }
            }
            var recipe = new Dictionary<string, object>
            {
                ["id"] = id,
                ["buildingId"] = buildingId
            };
            var outputItems = new HashSet<int>();
            if (row.Attribute("outputItemId") != null)
            {
                int outputItemId = ReadRegisteredItemId(row, "outputItemId", items);
                int primaryAmount = (int?)row.Attribute("outputAmount") ?? 1;
                ValidateOutputQuantity(row, primaryAmount, items[outputItemId]);
                outputItems.Add(outputItemId);
                recipe["outputItemId"] = outputItemId;
            }
            else if (fluidOutputs.Length == 0 || row.Attribute("outputAmount") != null || row.Element("Byproducts") != null)
            {
                throw Invalid(row, $"Recipe {id} requires a primary item output or a fluid output. Item amounts and byproducts require a primary item output.");
            }
            recipe["craftTime"] = ReadPositiveFloat(row, "craftTime");
            recipe["conditions"] = row.Element("Conditions")!.Elements("Condition").Select(condition => condition.Value).ToArray();
            recipe["ingredients"] = ingredients;
            if (row.Attribute("outputAmount") is XAttribute outputAmount)
            {
                recipe["outputAmount"] = (int)outputAmount;
            }
            if (fluidIngredients.Length > 0)
            {
                recipe["fluidIngredients"] = fluidIngredients;
            }
            if (fluidOutputs.Length > 0)
            {
                recipe["fluidOutputs"] = fluidOutputs;
            }
            if (row.Element("Byproducts") is XElement byproducts)
            {
                recipe["byproducts"] = byproducts.Elements("Output").Select(output =>
                {
                    var byproduct = ReadItemAmount(output, items);
                    if (!outputItems.Add(byproduct.ItemId))
                    {
                        throw Invalid(output, $"Recipe {id} contains duplicate output item {byproduct.ItemId}.");
                    }
                    ValidateOutputQuantity(output, byproduct.Amount, items[byproduct.ItemId]);
                    return byproduct;
                }).ToArray();
            }
            recipes.Add(recipe);
        }
        return new { recipes };
    }

    private static void ValidateRequiredRecipeIds(XElement table, HashSet<int> recipeIds)
    {
        for (int id = RecipeCategory * IdStride + 1; id <= RecipeCategory * IdStride + 5; id++)
        {
            if (!recipeIds.Contains(id))
            {
                throw Invalid(table, $"Missing required recipe ID {id}.");
            }
        }
    }

    private static void ValidateOutputQuantity(XElement row, int amount, ItemDefinition item)
    {
        if (amount > item.MaxStack)
        {
            throw Invalid(row, $"Recipe output {item.ItemType} quantity {amount} exceeds output slot maximum {item.MaxStack}.");
        }
    }

    private static long CountStackSlots(int quantity, int maxStack)
    {
        return ((long)quantity - 1) / maxStack + 1;
    }

    private sealed record ItemAmountRow(int ItemId, int Amount);

    private static ItemAmountRow ReadItemAmount(XElement row, IReadOnlyDictionary<int, ItemDefinition> items)
    {
        return new ItemAmountRow(ReadRegisteredItemId(row, "itemId", items), (int)row.Attribute("amount")!);
    }

    private static ItemAmountRow[] ReadIngredients(XElement table, IReadOnlyDictionary<int, ItemDefinition> items, int maxAmount)
    {
        var seen = new HashSet<int>();
        var ingredients = new List<ItemAmountRow>();
        foreach (var row in table.Elements("Ingredient"))
        {
            var ingredient = ReadItemAmount(row, items);
            if (ingredient.Amount > maxAmount)
            {
                throw Invalid(row, $"Ingredient '{ingredient.ItemId}' exceeds the supported amount {maxAmount}.");
            }
            if (!seen.Add(ingredient.ItemId))
            {
                throw Invalid(row, $"Duplicate ingredient '{ingredient.ItemId}'.");
            }
            ingredients.Add(ingredient);
        }
        return ingredients.ToArray();
    }

    private static int ReadRegisteredItemId(XElement row, string attribute, IReadOnlyDictionary<int, ItemDefinition> items)
    {
        int itemId = ReadId(row, attribute, ItemCategory);
        if (!items.ContainsKey(itemId))
        {
            throw Invalid(row, $"Unknown {attribute} {itemId}.");
        }
        return itemId;
    }

    private sealed record ResearchRewardRow(string Type)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? BuildingId { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? RecipeId { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? StatKey { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public float? Bonus { get; init; }
    }

    private sealed record ResearchRow(int ResearchId, string DisplayName, string Description,
        int[] PrerequisiteIds, ItemAmountRow[] Ingredients, float CycleDuration, float ProgressPerCycle,
        float RequiredProgress, ResearchRewardRow[] Rewards);

    private static readonly Dictionary<string, (string StatKey, float Fallback)> ResearchSpeedStats = new()
    {
        ["mining"] = ("MiningSpeed", 1f),
        ["crafting"] = ("CraftingSpeed", 1f),
        ["undergroundBelt"] = ("UndergroundBeltSpeed", 7.5f),
        ["beltTransport"] = ("BeltSpeed", 2f),
        ["research"] = ("ResearchSpeed", 1f)
    };

    private static object ReadResearch(XElement table, IReadOnlyDictionary<int, ItemDefinition> items,
        HashSet<int> recipeIds, IReadOnlyList<Dictionary<string, object>> buildings)
    {
        var initiallyUnlockedRecipeIds = new List<int>();
        var initialIds = new HashSet<int>();
        foreach (var row in table.Element("InitiallyUnlockedRecipes")!.Elements("Recipe"))
        {
            int id = ReadId(row, "id", RecipeCategory);
            if (!recipeIds.Contains(id) || !initialIds.Add(id))
            {
                throw Invalid(row, $"Initial recipe ID {id} must be configured and unique.");
            }
            initiallyUnlockedRecipeIds.Add(id);
        }

        var researches = new List<ResearchRow>();
        foreach (var row in table.Element("Researches")!.Elements("Research"))
        {
            int researchId = ReadId(row, "researchId", ResearchCategory);
            string description = row.Element("Description")!.Value;
            if (Encoding.UTF8.GetByteCount(description) > 509)
            {
                throw Invalid(row, "description must fit 509 UTF-8 bytes.");
            }

            var rewards = ReadResearchRewards(row.Element("Rewards")!, recipeIds);
            researches.Add(new ResearchRow(
                researchId,
                ReadNonemptyText(row, "displayName", DisplayNameCapacity),
                description,
                row.Element("Prerequisites")!.Elements("Research").Select(prerequisite => ReadId(prerequisite, "id", ResearchCategory)).ToArray(),
                ReadIngredients(row.Element("Ingredients")!, items, int.MaxValue / 2),
                ReadPositiveFloat(row, "cycleDuration"),
                ReadPositiveFloat(row, "progressPerCycle"),
                ReadPositiveFloat(row, "requiredProgress"),
                rewards));
        }
        ValidateResearchPrerequisites(table, researches);
        ValidateResearchLimits(table, researches, items, buildings);
        return new { initiallyUnlockedRecipeIds, researches };
    }

    private static void ValidateBuildingResearchUnlocks(XElement researchTable,
        IReadOnlyList<Dictionary<string, object>> buildings)
    {
        var unmatchedUnlocks = buildings
            .Select(building => (ResearchId: (int)building["requiredResearchId"], BuildingId: (int)building["buildingId"]))
            .Where(unlock => unlock.ResearchId != 0)
            .ToHashSet();

        foreach (var research in researchTable.Element("Researches")!.Elements("Research"))
        {
            int researchId = (int)research.Attribute("researchId")!;
            foreach (var reward in research.Element("Rewards")!.Elements("BuildingUnlock"))
            {
                int buildingId = ReadId(reward, "buildingId", BuildingCategory);
                if (!unmatchedUnlocks.Remove((researchId, buildingId)))
                {
                    throw Invalid(reward, $"Building unlock ID {buildingId} must match this research and be unique.");
                }
            }
        }

        foreach (var missing in unmatchedUnlocks)
        {
            throw Invalid(researchTable, $"Building '{missing.BuildingId}' needs a matching unlock in research '{missing.ResearchId}'.");
        }
    }

    private static ResearchRewardRow[] ReadResearchRewards(XElement table, HashSet<int> recipeIds)
    {
        var recipeUnlocks = new HashSet<int>();
        var rewards = new List<ResearchRewardRow>();
        foreach (var row in table.Elements())
        {
            string type = row.Name.LocalName;
            switch (type)
            {
                case "BuildingUnlock":
                    rewards.Add(new ResearchRewardRow(type) { BuildingId = (int)row.Attribute("buildingId")! });
                    break;
                case "RecipeUnlock":
                    int recipeId = ReadId(row, "recipeId", RecipeCategory);
                    if (!recipeIds.Contains(recipeId) || !recipeUnlocks.Add(recipeId))
                    {
                        throw Invalid(row, $"Recipe unlock ID {recipeId} must be configured and unique in this research.");
                    }
                    rewards.Add(new ResearchRewardRow(type) { RecipeId = recipeId });
                    break;
                case "StatModifier":
                    string statKey = (string)row.Attribute("statKey")!;
                    if (!ResearchSpeedStats.Values.Any(stat => stat.StatKey == statKey))
                    {
                        throw Invalid(row, $"Unsupported research stat '{statKey}'.");
                    }
                    rewards.Add(new ResearchRewardRow(type) { StatKey = statKey, Bonus = ReadPositiveFloat(row, "bonus") });
                    break;
            }
        }
        return rewards.ToArray();
    }

    private static void ValidateResearchPrerequisites(XElement table, List<ResearchRow> researches)
    {
        var dependents = researches.ToDictionary(row => row.ResearchId, _ => new List<int>());
        var remaining = new Dictionary<int, int>();
        foreach (var row in researches)
        {
            var prerequisites = new HashSet<int>();
            foreach (int id in row.PrerequisiteIds)
            {
                if (id == row.ResearchId || !dependents.TryGetValue(id, out var children) || !prerequisites.Add(id))
                {
                    throw Invalid(table, $"Research '{row.ResearchId}' has unknown, self, or duplicate prerequisite '{id}'.");
                }
                children.Add(row.ResearchId);
            }
            remaining.Add(row.ResearchId, prerequisites.Count);
        }
        var ready = new Queue<int>(remaining.Where(pair => pair.Value == 0).Select(pair => pair.Key));
        int visited = 0;
        while (ready.TryDequeue(out int id))
        {
            visited++;
            foreach (int child in dependents[id])
            {
                if (--remaining[child] == 0)
                {
                    ready.Enqueue(child);
                }
            }
        }
        if (visited != researches.Count)
        {
            throw Invalid(table, "Research prerequisites contain a cycle.");
        }
    }

    private static void ValidateResearchLimits(XElement table, List<ResearchRow> researches,
        IReadOnlyDictionary<int, ItemDefinition> items, IReadOnlyList<Dictionary<string, object>> buildings)
    {
        long slots = 0;
        foreach (var group in researches.SelectMany(row => row.Ingredients).GroupBy(row => row.ItemId))
        {
            int stack = items[group.Key].MaxStack;
            long twoCycleAmount = 2L * group.Max(row => row.Amount);
            slots += (twoCycleAmount + stack - 1) / stack;
        }
        if (slots > MaxStorageSlots)
        {
            throw Invalid(table, "Research input layout exceeds the supported storage slot limit.");
        }

        var bonuses = researches.SelectMany(row => row.Rewards)
            .Where(reward => reward.StatKey != null)
            .GroupBy(reward => reward.StatKey!)
            .ToDictionary(group => group.Key, group => group.Sum(reward => (double)reward.Bonus!.Value));
        foreach (var building in buildings)
        {
            var features = (Dictionary<string, object>)building["features"];
            foreach (var speedEntry in ResearchSpeedStats)
            {
                if (!features.TryGetValue(speedEntry.Key, out var feature))
                    continue;

                float speed = JsonSerializer.SerializeToElement(feature).GetProperty("speed").GetSingle();
                double effectiveSpeed = speed * (1d + bonuses.GetValueOrDefault(speedEntry.Value.StatKey));
                if (!double.IsFinite(effectiveSpeed) || effectiveSpeed > float.MaxValue ||
                    (speedEntry.Key == "beltTransport" && (float)effectiveSpeed > MaxBeltSpeed))
                    throw Invalid(table, $"Research bonuses exceed the supported speed for building {building["buildingId"]}.");
            }
        }
    }

    private static object ReadDrone(XElement table)
    {
        return new
        {
            carryingCapacity = (int)table.Attribute("carryingCapacity")!,
            movementSpeed = ReadPositiveFloat(table, "movementSpeed"),
            emergencyMovementSpeed = ReadPositiveFloat(table, "emergencyMovementSpeed"),
            maximumBattery = ReadPositiveFloat(table, "maximumBattery"),
            batteryConsumptionPerDistance = ReadPositiveFloat(table, "batteryConsumptionPerDistance"),
            chargingSpeed = ReadPositiveFloat(table, "chargingSpeed"),
            chargingPowerConsumptionPerDrone = ReadPositiveFloat(table, "chargingPowerConsumptionPerDrone")
        };
    }

    private static object ReadWorldGeneration(XElement table, IReadOnlyDictionary<int, ItemDefinition> items, FluidTable fluids)
    {
        uint worldSeed = (uint)table.Attribute("worldSeed")!;
        int initialChunkSize = (int)table.Attribute("initialChunkSize")!;
        if (worldSeed == 0 || initialChunkSize > MaxInitialChunkSize)
        {
            throw Invalid(table, $"worldSeed must be positive and initialChunkSize must be 0..{MaxInitialChunkSize}.");
        }

        var seen = new HashSet<int>();
        var configs = new List<object>();
        foreach (var row in table.Element("Resources")!.Elements("Resource"))
        {
            bool hasItem = row.Attribute("itemId") != null;
            bool hasFluid = row.Attribute("fluidId") != null;
            if (hasItem == hasFluid)
            {
                throw Invalid(row, "Resource requires exactly one of itemId and fluidId.");
            }
            var (weight, minPatchRadius, maxPatchRadius, cellFillChance, atlasResourcePath) = ReadResourcePatch(row);
            if (hasFluid != (row.Attribute("isLake") != null))
            {
                throw Invalid(row, "Only fluidId entries must specify isLake.");
            }
            if (hasFluid)
            {
                bool isLake = (bool)row.Attribute("isLake")!;
                if (isLake && (minPatchRadius < 3 || cellFillChance != 1f))
                {
                    throw Invalid(row, "isLake requires minPatchRadius >= 3 and cellFillChance = 1.");
                }
                var fluid = ReadRegisteredFluid(row, fluids);
                if (fluid.Phase != "Liquid" || row.Attribute("minAmount") != null || row.Attribute("maxAmount") != null)
                {
                    throw Invalid(row, "A fluid source must reference a liquid and omit the finite amount range.");
                }
                if (!seen.Add(fluid.FluidId))
                {
                    throw Invalid(row, $"Duplicate resource fluidId {fluid.FluidId}.");
                }
                configs.Add(new { fluidId = fluid.FluidId, isLake, weight, minPatchRadius, maxPatchRadius, cellFillChance, atlasResourcePath });
                continue;
            }

            int itemId = ReadRegisteredItemId(row, "itemId", items);
            if (!seen.Add(itemId))
            {
                throw Invalid(row, $"Duplicate resource itemId {itemId}.");
            }
            int minAmount = (int?)row.Attribute("minAmount") ?? 0;
            int maxAmount = (int?)row.Attribute("maxAmount") ?? 0;
            if (minAmount <= 0 || minAmount > maxAmount || maxAmount == int.MaxValue)
            {
                throw Invalid(row, "Resource amounts must satisfy 1 <= min <= max < Int32.MaxValue.");
            }
            configs.Add(new { itemId, weight, minPatchRadius, maxPatchRadius, cellFillChance, minAmount, maxAmount, atlasResourcePath });
        }
        return new { worldSeed, initialChunkSize, configs, floor = ReadFloor(table.Element("Floor")!) };
    }

    private static (float Weight, int MinRadius, int MaxRadius, float CellFillChance, string AtlasPath) ReadResourcePatch(XElement row)
    {
        float weight = ReadPositiveFloat(row, "weight", allowZero: true);
        float fill = ReadPositiveFloat(row, "cellFillChance", allowZero: true);
        if (weight > 1f || fill > 1f)
        {
            throw Invalid(row, "weight and cellFillChance must be in 0..1.");
        }
        int minimum = (int)row.Attribute("minPatchRadius")!;
        int maximum = (int)row.Attribute("maxPatchRadius")!;
        if (minimum > maximum || maximum > MaxResourcePatchRadius)
        {
            throw Invalid(row, $"Patch radii must satisfy 0 <= min <= max <= {MaxResourcePatchRadius}.");
        }
        string atlas = (string)row.Attribute("atlasResourcePath")!;
        const string directory = "Sprites/Resource/Atlases/";
        if (!IsTextureResourcePath(atlas) || !atlas.StartsWith(directory, StringComparison.Ordinal) ||
            atlas.IndexOf('/', directory.Length) >= 0)
        {
            throw Invalid(row, "atlasResourcePath must name an atlas under Sprites/Resource/Atlases without an extension.");
        }
        return (weight, minimum, maximum, fill, atlas);
    }

    private static object ReadFloor(XElement table)
    {
        int biomeRegionSizeInChunks = (int)table.Attribute("biomeRegionSizeInChunks")!;
        int transitionWidthInChunks = (int)table.Attribute("transitionWidthInChunks")!;
        if (transitionWidthInChunks > biomeRegionSizeInChunks)
        {
            throw Invalid(table, "transitionWidthInChunks cannot exceed biomeRegionSizeInChunks.");
        }
        float boundaryNoiseScaleInCells = ReadPositiveFloat(table, "boundaryNoiseScaleInCells");
        float boundaryNoiseAmplitudeInCells = ReadPositiveFloat(table, "boundaryNoiseAmplitudeInCells", allowZero: true);
        float nearBiomePreferenceExponent = ReadPositiveFloat(table, "nearBiomePreferenceExponent");
        // 런타임 FloorBiomeSampler가 float 좌표를 int로 바꾸는 범위와 일치시킨다.
        float coordinateLimit = -(float)int.MinValue;
        float maximumRegionCoordinate = (coordinateLimit + boundaryNoiseAmplitudeInCells) / (biomeRegionSizeInChunks * (float)ChunkSize);
        if ((boundaryNoiseAmplitudeInCells > 0f && coordinateLimit / boundaryNoiseScaleInCells >= coordinateLimit) ||
            !float.IsFinite(maximumRegionCoordinate) || maximumRegionCoordinate >= coordinateLimit)
        {
            throw Invalid(table, "Floor noise or biome coordinates exceed the supported int conversion range.");
        }

        var ids = new HashSet<int>();
        var biomes = new List<object>();
        float totalWeight = 0f;
        foreach (var row in table.Element("Biomes")!.Elements("Biome"))
        {
            int biomeId = ReadId(row, "biomeId", BiomeCategory);
            ReadNonemptyText(row, "name", 61);
            if (!ids.Add(biomeId))
            {
                throw Invalid(row, $"Duplicate biomeId {biomeId}.");
            }
            float selectionWeight = ReadPositiveFloat(row, "selectionWeight");
            totalWeight += selectionWeight;
            biomes.Add(new { biomeId, selectionWeight, floorVariants = ReadFloorVariants(row.Element("FloorVariants")!) });
        }
        if (!float.IsFinite(totalWeight))
        {
            throw Invalid(table, "Biome selection weight total must be finite.");
        }
        return new
        {
            biomeRegionSizeInChunks, transitionWidthInChunks, boundaryNoiseScaleInCells, boundaryNoiseAmplitudeInCells,
            nearBiomePreferenceExponent, transitionFloorVariants = ReadFloorVariants(table.Element("TransitionFloorVariants")!), biomes,
            cornerTiles = ReadFloorCornerTiles(table.Element("CornerTiles"), ids)
        };
    }

    private static object? ReadFloorCornerTiles(XElement? table, HashSet<int> biomeIds)
    {
        if (table == null)
            return null;

        int grassBiomeId = ReadId(table, "grassBiomeId", BiomeCategory);
        int dirtBiomeId = ReadId(table, "dirtBiomeId", BiomeCategory);
        if (grassBiomeId == dirtBiomeId ||
            !biomeIds.Contains(grassBiomeId) || !biomeIds.Contains(dirtBiomeId))
        {
            throw Invalid(table, "Corner tiles require a distinct configured grass and dirt biome pair.");
        }
        var spriteResourcePaths = table.Elements("Tile")
            .Select(row => ReadNonemptyText(row, "spriteResourcePath", DisplayNameCapacity)).ToArray();
        return new { grassBiomeId, dirtBiomeId, spriteResourcePaths };
    }

    private static List<object> ReadFloorVariants(XElement table)
    {
        var variants = new List<object>();
        float totalWeight = 0f;
        foreach (var row in table.Elements("Variant"))
        {
            string spriteResourcePath = ReadNonemptyText(row, "spriteResourcePath", DisplayNameCapacity);
            float weight = ReadPositiveFloat(row, "weight");
            totalWeight += weight;
            variants.Add(new { spriteResourcePath, weight });
        }
        if (!float.IsFinite(totalWeight))
        {
            throw Invalid(table, "Floor variant weight total must be finite.");
        }
        return variants;
    }

    private static string ReadNonemptyText(XElement row, string attribute, int capacity)
    {
        string text = (string)row.Attribute(attribute)!;
        if (string.IsNullOrWhiteSpace(text) || Encoding.UTF8.GetByteCount(text) > capacity)
        {
            throw Invalid(row, $"{attribute} must be nonempty and fit {capacity} UTF-8 bytes.");
        }
        return text;
    }

    private static float ReadPositiveFloat(XElement row, string attribute, bool allowZero = false)
    {
        float value = (float)row.Attribute(attribute)!;
        if (!float.IsFinite(value) || value < 0f || (!allowZero && value == 0f))
        {
            throw Invalid(row, $"{attribute} must be finite and {(allowZero ? "nonnegative" : "positive")}.");
        }
        return value;
    }
}
