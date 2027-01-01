using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace PlanetMiner.Config
{
    /// <summary>레시피 JSON의 최상위 목록 DTO. 파싱용 managed 입력이며 ECS 레지스트리 원본이 아니다.</summary>
    [Serializable]
    public class RecipeConfigJsonData
    {
        public List<RecipeJsonEntry> recipes = new List<RecipeJsonEntry>();
    }

    /// <summary>레시피 ID·주생산품·조건·재료·부산물의 JSON 입력. 출력/재료는 게시 전 평탄한 목록 범위로 변환한다.</summary>
    [Serializable]
    public class RecipeJsonEntry
    {
        public int id;
        public int buildingId;
        public int outputItemId;
        public int outputAmount = 1;
        public float craftTime;
        public List<string> conditions = new List<string>();
        public List<RecipeIngredientJsonEntry> ingredients = new List<RecipeIngredientJsonEntry>();
        public List<RecipeOutputJsonEntry> byproducts = new List<RecipeOutputJsonEntry>();
        public List<RecipeFluidJsonEntry> fluidIngredients;
        public List<RecipeFluidJsonEntry> fluidOutputs;
    }

    [Serializable]
    public class RecipeFluidJsonEntry
    {
        public int fluidId;
        public double amount;
    }

    /// <summary>품목 ID와 재료 요구량의 파싱 입력. long으로 읽은 뒤 런타임 int 범위를 검증한다.</summary>
    [Serializable]
    public class RecipeIngredientJsonEntry
    {
        public int itemId;
        public long amount;
    }

    /// <summary>품목 ID와 부산물 수량의 파싱 입력. 생산 결과/실물 생성 요청과 구분한다.</summary>
    [Serializable]
    public class RecipeOutputJsonEntry
    {
        public int itemId;
        public int amount;
    }

    /// <summary>
    /// 게시 전 파싱 결과의 레시피/재료/출력 목록. RecipeConfigLoader가 만들고 PublishConfig가 ECS 버퍼로 복사한다.
    /// managed 입력이며 별도 unmanaged 메모리나 ECS 엔티티에 부착되는 영속 상태가 아니다.
    /// </summary>
    public sealed class RecipeConfigData
    {
        public readonly List<RecipeConfigElement> Recipes = new List<RecipeConfigElement>();
        public readonly List<RecipeIngredientElement> Ingredients = new List<RecipeIngredientElement>();
        public readonly List<RecipeOutputElement> Outputs = new List<RecipeOutputElement>();
        internal readonly List<RecipeStartCheckElement> Checks = new();
        internal readonly Dictionary<int, string> Names = new();
    }

    /// <summary>
    /// 역할·목적: Resources 레시피 JSON을 해석해 재료/출력 범위를 만들고 World 소유 버퍼에 한 번 게시한다.
    /// conditions는 현재 DTO 입력 필드만 있으며 비트 변환은 연결하지 않고 ConditionFlags=0으로 게시한다.
    /// 입력·출력: Resources 및 직접 JSON 입력은 등록된 품목 ID를 사용한다. 전체 초기화는 필수 레시피를 검사한다.
    /// 이용: RecipeInitSystem(Initialization)과 설정 테스트가 호출한다. 런타임 Reader는 RecipeRegistry와 ECS 버퍼를 사용한다.
    /// 수명·실패: 기존 레지스트리는 교체하지 않는다. 복사 중 실패하면 이번에 만든 미완성 엔티티만 회수하고 예외를 전달한다.
    /// </summary>
    public static class RecipeConfigLoader
    {
        public const string DefaultResourcePath = "Config/CrafterRecipeConfig";

        public static RecipeConfigData LoadFromResources(string resourcePath = DefaultResourcePath, IReadOnlyDictionary<int, ItemIndex> itemIds = null)
        {
            var textAsset = Resources.Load<TextAsset>(resourcePath);
            if (textAsset == null)
            {
                throw new ArgumentException($"Recipe config asset was not found at Resources/{resourcePath}.", nameof(resourcePath));
            }

            var config = ParseJson(textAsset.text, itemIds);
            ValidateRequiredRecipes(config);
            return config;
        }

        public static RecipeConfigData ParseJson(string json, IReadOnlyDictionary<int, ItemIndex> itemIds = null)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new ArgumentException("Recipe JSON is null or empty.", nameof(json));
            }

            var jsonData = JsonUtility.FromJson<RecipeConfigJsonData>(json);
            if (jsonData == null)
            {
                throw new ArgumentException("Parsed recipe data is null.", nameof(json));
            }

            if (jsonData.recipes == null)
            {
                throw new ArgumentException("Recipe list is null.", nameof(json));
            }
            if (jsonData.recipes.Count == 0)
            {
                throw new ArgumentException("Recipe list is empty.", nameof(json));
            }

            var config = new RecipeConfigData();
            foreach (var entry in jsonData.recipes)
            {
                if (entry == null)
                {
                    throw new ArgumentException("Recipe list contains a null entry.", nameof(json));
                }
                bool hasPrimaryItem = entry.outputItemId != 0;
                var recipe = new RecipeConfigElement
                {
                    Id = entry.id,
                    BuildingId = entry.buildingId,
                    CraftTime = entry.craftTime,
                    ConditionFlags = 0,
                    IngredientStart = config.Ingredients.Count,
                    IngredientCount = entry.ingredients != null ? entry.ingredients.Count : 0,
                    OutputStart = config.Outputs.Count,
                    OutputCount = (hasPrimaryItem ? 1 : 0) + (entry.byproducts != null ? entry.byproducts.Count : 0),
                    FluidIngredients = ReadFluidAmounts(entry.id, entry.fluidIngredients),
                    FluidOutputs = ReadFluidAmounts(entry.id, entry.fluidOutputs)
                };

                if (entry.ingredients != null)
                {
                    foreach (var ingredient in entry.ingredients)
                    {
                        if (ingredient == null)
                        {
                            throw new ArgumentException($"Recipe {entry.id} contains a null ingredient.", nameof(json));
                        }
                        ItemIndex itemType = ItemConfigInitSystem.ResolveItemId(ingredient.itemId, itemIds);
                        if (ingredient.amount < int.MinValue || ingredient.amount > int.MaxValue)
                        {
                            throw new ArgumentException($"Recipe {entry.id} ingredient '{itemType}' amount {ingredient.amount} is outside the Int32 range.", nameof(json));
                        }

                        config.Ingredients.Add(new RecipeIngredientElement(itemType, (int)ingredient.amount));
                    }
                }

                // 각 레시피의 출력 슬롯 0은 주생산품이며, 이후 슬롯은 JSON 순서의 부산물이다.
                if (hasPrimaryItem || recipe.FluidOutputs.Length == 0)
                {
                    ItemIndex primaryType = ItemConfigInitSystem.ResolveItemId(entry.outputItemId, itemIds);
                    config.Outputs.Add(new RecipeOutputElement(primaryType, entry.outputAmount));
                }
                else if (recipe.OutputCount != 0)
                {
                    throw new ArgumentException($"Recipe {entry.id} requires a primary item output when it has item byproducts.", nameof(json));
                }
                if (entry.byproducts != null)
                {
                    foreach (var output in entry.byproducts)
                    {
                        if (output == null)
                        {
                            throw new ArgumentException($"Recipe {entry.id} contains a null byproduct.", nameof(json));
                        }
                        ItemIndex itemType = ItemConfigInitSystem.ResolveItemId(output.itemId, itemIds);
                        config.Outputs.Add(new RecipeOutputElement(itemType, output.amount, true));
                    }
                }

                config.Recipes.Add(recipe);
            }

            ValidateConfig(config);
            return config;
        }

        private static FixedList128Bytes<FluidRecipeAmount> ReadFluidAmounts(int recipeId, List<RecipeFluidJsonEntry> entries)
        {
            var amounts = new FixedList128Bytes<FluidRecipeAmount>();
            if (entries == null)
            {
                return amounts;
            }
            if (entries.Count > amounts.Capacity)
            {
                throw new ArgumentException($"Recipe {recipeId} contains too many fluids in one direction.");
            }
            foreach (var entry in entries)
            {
                if (entry == null)
                {
                    throw new ArgumentException($"Recipe {recipeId} contains a null fluid entry.");
                }
                amounts.Add(new FluidRecipeAmount { FluidId = entry.fluidId, Amount = entry.amount });
            }
            return amounts;
        }

        public static void ValidateRequiredRecipes(RecipeConfigData config)
        {
            if (config == null)
            {
                throw new ArgumentNullException(nameof(config));
            }
            var ids = new HashSet<int>();
            foreach (var recipe in config.Recipes)
            {
                ids.Add(recipe.Id);
            }
            ValidateRequiredRecipeIds(ids);
        }

        private static void ValidateRequiredRecipeIds(HashSet<int> ids)
        {
            var missing = new List<int>();
            const int firstId = 13000001;
            for (int id = firstId; id < firstId + 5; id++)
            {
                if (!ids.Contains(id))
                {
                    missing.Add(id);
                }
            }
            if (missing.Count > 0)
            {
                throw new ArgumentException($"Missing required recipe IDs: {string.Join(", ", missing)}.");
            }
        }

        /// <summary>명시적인 기본 데이터 생성 API다. 파일 로드 실패의 대체 경로로는 사용하지 않는다.</summary>
        public static RecipeConfigData CreateDefaultConfig()
        {
            var config = new RecipeConfigData();
            AddDefaultRecipe(config, 13000001, 1.0f, ItemIndex.Iron,
                new RecipeIngredientElement(ItemIndex.Iron_Ore, 1));
            AddDefaultRecipe(config, 13000002, 1.0f, ItemIndex.Copper,
                new RecipeIngredientElement(ItemIndex.Copper_Ore, 1));
            AddDefaultRecipe(config, 13000003, 1.5f, ItemIndex.Iron_Stick,
                new RecipeIngredientElement(ItemIndex.Iron, 2));
            AddDefaultRecipe(config, 13000004, 1.5f, ItemIndex.Copper_Stick,
                new RecipeIngredientElement(ItemIndex.Copper, 2));
            AddDefaultRecipe(config, 13000005, 4.0f, ItemIndex.Drone,
                new RecipeIngredientElement(ItemIndex.Iron_Stick, 2),
                new RecipeIngredientElement(ItemIndex.Copper_Stick, 2));
            return config;
        }

        private static void AddDefaultRecipe(
            RecipeConfigData config, int id, float craftTime, ItemIndex outputType,
            params RecipeIngredientElement[] ingredients)
        {
            config.Recipes.Add(new RecipeConfigElement
            {
                Id = id,
                BuildingId = 11000003,
                CraftTime = craftTime,
                IngredientStart = config.Ingredients.Count,
                IngredientCount = ingredients.Length,
                OutputStart = config.Outputs.Count,
                OutputCount = 1
            });
            config.Ingredients.AddRange(ingredients);
            config.Outputs.Add(new RecipeOutputElement(outputType, 1));
        }

        /// <summary>
        /// 읽는 시스템을 실행하기 전에 한 번 게시한다. 기존 설정을 덮어쓰거나 추가 게시하지 않는다.
        /// 파싱 결과를 버퍼로 복사하므로 호출자가 목록을 보관/해제할 필요가 없다.
        /// 반환 엔티티와 버퍼는 World 종료까지 유지하며 Init 시스템 제거 시에도 해제하지 않는다.
        /// 품목과 주생산품/부산물 구성, 입력과 출력 각각의 품목 중복을 검증한 뒤에만 레지스트리를 만든다.
        /// </summary>
        public static Entity PublishConfig(EntityManager entityManager, RecipeConfigData config)
        {
            using var query = entityManager.CreateEntityQuery(ComponentType.ReadOnly<RecipeRegistry>());
            if (!query.IsEmptyIgnoreFilter)
            {
                throw new InvalidOperationException("RecipeRegistry is already registered. Runtime replacement is not supported.");
            }

            if (config == null)
            {
                throw new ArgumentNullException(nameof(config));
            }

            // 전체 입력을 검증한 뒤에만 World 수명 레지스트리를 만든다. 후반 부산물 오류도 부분 게시하지 않는다.
            ValidateConfig(config);
            ValidateItemSlots(entityManager, config);
            ValidateCraftingBuildings(entityManager, config);
            ValidateFluidReferences(entityManager, config);
            Entity registryEntity = entityManager.CreateEntity(
                typeof(RecipeRegistry), typeof(RecipeConfigElement),
                typeof(RecipeIngredientElement), typeof(RecipeOutputElement), typeof(RecipeStartCheckElement));
            try
            {
                var recipes = entityManager.GetBuffer<RecipeConfigElement>(registryEntity);
                recipes.EnsureCapacity(config.Recipes.Count);
                foreach (var recipe in config.Recipes)
                {
                    recipes.Add(recipe);
                }

                var ingredients = entityManager.GetBuffer<RecipeIngredientElement>(registryEntity);
                ingredients.EnsureCapacity(config.Ingredients.Count);
                foreach (var ingredient in config.Ingredients)
                {
                    ingredients.Add(ingredient);
                }

                var outputs = entityManager.GetBuffer<RecipeOutputElement>(registryEntity);
                outputs.EnsureCapacity(config.Outputs.Count);
                foreach (var output in config.Outputs)
                {
                    outputs.Add(output);
                }

                var checks = entityManager.GetBuffer<RecipeStartCheckElement>(registryEntity);
                checks.EnsureCapacity(config.Checks.Count);
                foreach (var check in config.Checks)
                {
                    checks.Add(check);
                }
                RuntimeEntityDebugNames.SetConfig(entityManager, registryEntity, "Config / Recipes");
                return registryEntity;
            }
            catch
            {
                // 이번 게시에서 만든 미완성 엔티티만 회수한다.
                entityManager.DestroyEntity(registryEntity);
                throw;
            }
        }

        internal static void ValidateItemSlots(EntityManager manager, RecipeConfigData config)
        {
            using var itemsQuery = manager.CreateEntityQuery(typeof(ItemRegistry), typeof(ItemConfigElement));
            if (itemsQuery.CalculateEntityCount() != 1)
            {
                throw new ArgumentException("Recipe outputs require a single published item registry.");
            }
            var items = manager.GetBuffer<ItemConfigElement>(itemsQuery.GetSingletonEntity(), true);
            foreach (var ingredient in config.Ingredients)
            {
                if (ItemRegistry.GetMaxStack(items, ingredient.ItemType) <= 0)
                {
                    throw new ArgumentException($"Recipe ingredient {ingredient.ItemType} is not registered.");
                }
            }
            // ValidateConfig가 중복 재료를 거부한다. 실제 선택과 같은 스택 단위로 촉매를 포함해 합산한다.
            var packs = manager.World.GetExistingSystemManaged<ContentCatalogInitializationSystem>()?.Packs;
            foreach (var recipe in config.Recipes)
            {
                long slots = 0;
                for (int i = 0; i < recipe.IngredientCount; i++)
                {
                    var ingredient = config.Ingredients[recipe.IngredientStart + i];
                    int maximum = ItemRegistry.GetMaxStack(items, ingredient.ItemType);
                    PackFields.ValidateMaterialStack(packs, recipe.Id, ingredient.IsCatalyst ? "catalysts" : "ingredients",
                        ingredient.ItemType, ingredient.Amount, maximum);
                    slots += BuildingInputSlotUtility.RequiredSlotCount(ingredient.Amount, maximum);
                }
                if (slots > GameConstants.MaxStorageSlots)
                {
                    throw new ArgumentException($"Recipe {recipe.Id} requires {slots}/{GameConstants.MaxStorageSlots} input slots.");
                }
            }
            foreach (var output in config.Outputs)
            {
                int maximum = ItemRegistry.GetMaxStack(items, output.ItemType);
                if (output.Amount > maximum)
                {
                    throw new ArgumentException($"Recipe output {output.ItemType} quantity {output.Amount} exceeds its slot maximum {maximum}.");
                }
            }
        }

        internal static void ValidateCraftingBuildings(EntityManager manager, RecipeConfigData config)
        {
            using var query = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
            if (query.CalculateEntityCount() != 1)
            {
                throw new ArgumentException("Recipes require a single published building configuration.");
            }
            var buildings = manager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity(), true);
            foreach (var recipe in config.Recipes)
            {
                if (!BuildingConfigLookupUtility.TryGetConfig(buildings, recipe.BuildingId, out var building) ||
                    !building.Crafting.IsPresent)
                {
                    throw new ArgumentException($"Recipe {recipe.Id} requires buildingId {recipe.BuildingId} to have Crafting.");
                }
                if ((recipe.FluidIngredients.Length > 0 || recipe.FluidOutputs.Length > 0) &&
                    building.Fluid.Role != FluidBuildingRole.Crafter)
                {
                    throw new ArgumentException($"Fluid recipe {recipe.Id} requires fluid crafting on buildingId {recipe.BuildingId}.");
                }
                // 카탈로그 검증 뒤 사전 등록된 설정도 게시 시점의 모든 레시피와 호환되어야 한다.
                if (building.FluidPorts.Entries.Length == 0) continue;
                ValidatePorts(recipe.Id, building.FluidPorts, recipe.FluidIngredients, FluidInventoryMode.Input);
                ValidatePorts(recipe.Id, building.FluidPorts, recipe.FluidOutputs, FluidInventoryMode.Output);
            }
        }

        private static void ValidatePorts(int recipeId, in BuildingFluidPorts ports,
            in FixedList128Bytes<FluidRecipeAmount> amounts, FluidInventoryMode mode)
        {
            foreach (var amount in amounts)
            {
                if (!ports.Allows(amount.FluidId, mode))
                    throw new ArgumentException($"Recipe {recipeId} requires a {mode} port for fluid {amount.FluidId}.");
            }
        }

        internal static void ValidateConfig(RecipeConfigData config)
        {
            var recipeIds = new HashSet<int>();
            var referencedChecks = new bool[config.Checks.Count];
            foreach (var recipe in config.Recipes)
            {
                ValidateRecipeId(recipe.Id, recipeIds);
                if (!ConfigIdUtility.IsInCategory(recipe.BuildingId, ConfigIdUtility.BuildingCategory))
                {
                    throw new ArgumentException($"Recipe {recipe.Id} has an invalid buildingId {recipe.BuildingId}.", nameof(config));
                }
                if (!math.isfinite(recipe.CraftTime) || recipe.CraftTime <= 0f)
                {
                    throw new ArgumentException($"Recipe {recipe.Id} requires a finite positive craftTime.", nameof(config));
                }
                ValidateRecipeRange(recipe, config.Ingredients.Count, config.Outputs.Count);
                if (recipe.CheckStart < 0 || recipe.CheckCount < 0 || recipe.CheckCount > RecipeStartCheckElement.MaxChecks ||
                    (long)recipe.CheckStart + recipe.CheckCount > config.Checks.Count ||
                    !math.isfinite(recipe.MinimumPowerRatio) || recipe.MinimumPowerRatio > 1f ||
                    recipe.MinimumPowerRatio != 0f && recipe.MinimumPowerRatio < 0.001f)
                {
                    throw new ArgumentException($"Recipe {recipe.Id} has invalid start conditions.", nameof(config));
                }
                ValidateFluidAmounts(recipe.Id, recipe.FluidIngredients);
                ValidateFluidAmounts(recipe.Id, recipe.FluidOutputs);
                for (int index = recipe.CheckStart; index < recipe.CheckStart + recipe.CheckCount; index++)
                {
                    referencedChecks[index] = true;
                    string error = StartConditionError(config, recipe, config.Checks[index], index);
                    if (error != null)
                    {
                        throw new ArgumentException($"Recipe {recipe.Id} has invalid start condition at {index}. {error}", nameof(config));
                    }
                }
                var ingredientTypes = new HashSet<ItemIndex>();
                bool catalystOnly = recipe.IngredientCount > 0 && recipe.FluidIngredients.Length == 0;
                for (int ingredientIndex = 0; ingredientIndex < recipe.IngredientCount; ingredientIndex++)
                {
                    var ingredient = config.Ingredients[recipe.IngredientStart + ingredientIndex];
                    catalystOnly &= ingredient.IsCatalyst;
                    ItemIndex ingredientType = ingredient.ItemType;
                    if (!ingredientTypes.Add(ingredientType))
                    {
                        throw new ArgumentException($"Recipe {recipe.Id} contains duplicate ingredient '{ingredientType}'.", "config");
                    }
                }
                if (catalystOnly)
                {
                    throw new ArgumentException($"Recipe {recipe.Id} must consume a solid or fluid ingredient.", nameof(config));
                }
                var outputTypes = new HashSet<ItemIndex>();
                for (int outputIndex = 0; outputIndex < recipe.OutputCount; outputIndex++)
                {
                    var output = config.Outputs[recipe.OutputStart + outputIndex];
                    // 슬롯 0은 주생산품, 후속 슬롯은 선택적인 부산물이다. None 행으로 빈 슬롯을 표현하지 않는다.
                    if (output.IsByproduct != (outputIndex > 0))
                    {
                        throw new ArgumentException($"Recipe {recipe.Id} requires a primary output in slot 0 and byproducts in later slots.", "config");
                    }
                    if (!outputTypes.Add(output.ItemType))
                    {
                        throw new ArgumentException($"Recipe {recipe.Id} contains duplicate output '{output.ItemType}'.", nameof(config));
                    }
                }
            }

            // 재고 조건은 소속 공정의 입출력과 대조해야 하므로 어떤 공정에도 속하지 않은 행은 게시하지 않는다.
            int orphan = Array.IndexOf(referencedChecks, false);
            if (orphan >= 0)
            {
                throw new ArgumentException($"Recipe registry has an unreferenced start condition at {orphan}.", nameof(config));
            }

            // 참조 범위 밖의 행도 같은 버퍼로 복사하므로 모든 행의 품목과 수량을 검증한다.
            for (int i = 0; i < config.Ingredients.Count; i++)
            {
                var ingredient = config.Ingredients[i];
                ValidateItemType(ingredient.ItemType, $"Ingredient at index {i}");
                if (ingredient.Amount <= 0)
                {
                    throw new ArgumentException($"Ingredient at index {i} requires a positive amount.", nameof(config));
                }
            }
            for (int outputIndex = 0; outputIndex < config.Outputs.Count; outputIndex++)
            {
                var output = config.Outputs[outputIndex];
                ValidateItemType(output.ItemType, $"Output at index {outputIndex}");
                if (output.Amount <= 0)
                {
                    throw new ArgumentException($"Output at index {outputIndex} requires a positive amount.", "config");
                }
            }
        }

        // 팩 작성 중에는 해당 JSON 행을 표시하고, 사전 등록과 게시에서는 같은 규칙으로 수치 버퍼를 거부한다.
        internal static string StartConditionError(RecipeConfigData config, RecipeConfigElement recipe,
            RecipeStartCheckElement check, int index)
        {
            if ((byte)check.Check > (byte)BuildingStockCheckEnum.OutputAtLeast || !math.isfinite(check.Amount))
            {
                return "지원하지 않는 조건 종류 또는 유한하지 않은 수량입니다.";
            }

            bool member;
            if (check.FluidId != 0)
            {
                if (check.Item != ItemIndex.None || check.Amount < 0.001 || check.Amount > 1_000_000)
                {
                    return "유체 재고 조건에는 유체 한 종류와 0.001~1000000 수량이 필요합니다.";
                }
                var fluids = check.Output ? recipe.FluidOutputs : recipe.FluidIngredients;
                member = FluidInventoryUtility.GetRecipeAmount(fluids, check.FluidId) > 0;
            }
            else
            {
                if (check.Item == ItemIndex.None || check.Amount < 1 || check.Amount > int.MaxValue ||
                    check.Amount != Math.Truncate(check.Amount))
                {
                    return "품목 재고 조건에는 품목 한 종류와 양의 정수 수량이 필요합니다.";
                }
                member = false;
                int count = check.Output ? recipe.OutputCount : recipe.IngredientCount;
                for (int i = 0; i < count; i++)
                {
                    var item = check.Output ? config.Outputs[recipe.OutputStart + i].ItemType
                        : config.Ingredients[recipe.IngredientStart + i].ItemType;
                    if (check.Item != item) continue;
                    member = true;
                    break;
                }
            }
            if (!member) return "이 레시피의 해당 방향에 없는 재고입니다.";
            for (int i = recipe.CheckStart; i < index; i++)
            {
                var prior = config.Checks[i];
                if (prior.Item != check.Item || prior.FluidId != check.FluidId || prior.Output != check.Output) continue;
                double lower = check.Below ? prior.Amount : check.Amount;
                double upper = check.Below ? check.Amount : prior.Amount;
                if (prior.Below == check.Below || lower >= upper) return "중복 또는 모순되는 재고 조건";
            }
            return null;
        }

        private static void ValidateRecipeId(int recipeId, HashSet<int> recipeIds)
        {
            if (recipeId <= 0)
            {
                throw new ArgumentException($"Recipe ID {recipeId} must be explicitly set to a positive integer.", "config");
            }
            if (!recipeIds.Add(recipeId))
            {
                throw new ArgumentException($"Duplicate recipe ID {recipeId}.", "config");
            }
        }

        private static void ValidateRecipeRange(RecipeConfigElement recipe, int ingredientCount, int outputCount)
        {
            if (recipe.IngredientStart < 0 || recipe.IngredientCount < 0 ||
                (long)recipe.IngredientStart + recipe.IngredientCount > ingredientCount)
            {
                throw new ArgumentException("Recipe ingredient range is outside the supplied buffer.", "config");
            }
            if (recipe.OutputStart < 0 || recipe.OutputCount < 0 ||
                (long)recipe.OutputStart + recipe.OutputCount > outputCount)
            {
                throw new ArgumentException("Recipe output range is outside the supplied buffer.", "config");
            }
            if (recipe.OutputCount == 0 && recipe.FluidOutputs.Length == 0)
            {
                throw new ArgumentException($"Recipe {recipe.Id} requires a primary output.", "config");
            }
        }

        private static void ValidateFluidAmounts(int recipeId, in FixedList128Bytes<FluidRecipeAmount> amounts)
        {
            var fluidIds = new HashSet<int>();
            for (int i = 0; i < amounts.Length; i++)
            {
                var row = amounts[i];
                if (!ConfigIdUtility.IsInCategory(row.FluidId, ConfigIdUtility.FluidCategory) ||
                    !fluidIds.Add(row.FluidId) || !math.isfinite(row.Amount) || row.Amount < float.Epsilon || row.Amount > float.MaxValue)
                {
                    throw new ArgumentException($"Recipe {recipeId} has an invalid or duplicate fluid amount.");
                }
            }
        }

        internal static void ValidateFluidReferences(EntityManager manager, RecipeConfigData config)
        {
            foreach (var recipe in config.Recipes)
            {
                ValidateRegisteredFluids(manager, recipe.Id, recipe.FluidIngredients, isOutput: false);
                ValidateRegisteredFluids(manager, recipe.Id, recipe.FluidOutputs, isOutput: true);
            }
        }

        private static void ValidateRegisteredFluids(EntityManager manager, int recipeId,
            in FixedList128Bytes<FluidRecipeAmount> amounts, bool isOutput)
        {
            for (int i = 0; i < amounts.Length; i++)
            {
                int fluidId = amounts[i].FluidId;
                if (!FluidConfigLoader.TryGetDefinition(manager, fluidId, out var definition))
                {
                    throw new ArgumentException($"Recipe {recipeId} references unknown fluid {fluidId}.");
                }
                if (isOutput && amounts[i].Amount > definition.MaxStack)
                {
                    throw new ArgumentException($"Recipe {recipeId} fluid output {fluidId} exceeds one MaxStack.");
                }
            }
        }

        private static void ValidateItemType(ItemIndex itemType, string role)
        {
            if (itemType == ItemIndex.None)
            {
                throw new ArgumentException($"{role} cannot use None as an item.", "config");
            }
            if ((uint)itemType.Value >= ItemMask.Capacity)
            {
                throw new ArgumentException($"{role} has an undefined item type '{(int)itemType}'.", "config");
            }
        }

    }
}
