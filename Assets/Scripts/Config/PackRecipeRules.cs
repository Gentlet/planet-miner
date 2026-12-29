using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using PlanetMiner.Config;
using Unity.Collections;
using static PackFields;

/// <summary>기본 제작 표와 같은 재료/산출 슬롯으로 변환하고 외부 레시피의 착수 규칙만 별도 범위로 묶는다.</summary>
internal static class PackRecipeRules
{
    internal static void AddCatalysts(LocalContentLoader loader, JObject source, JArray inputs)
    {
        if (source["catalysts"] == null) return;
        foreach (var token in ArrayField(source, "catalysts"))
        {
            JObject catalyst = loader.Material(token);
            if (inputs.Any(input => (int)input["itemId"] == (int)catalyst["itemId"]))
            {
                throw new InvalidDataException($"{Location(token)} / 재료와 촉매에는 서로 다른 품목을 한 번만 지정하세요.");
            }
            inputs.Add(catalyst);
        }
    }

    internal static JArray Byproducts(LocalContentLoader loader, JObject source, JObject primary)
    {
        var products = new JArray();
        var used = new HashSet<int> { (int)primary["itemId"] };
        var byproducts = ArrayField(source, "byproducts");
        if (byproducts.Count >= GameConstants.MaxStorageSlots)
        {
            throw new InvalidDataException($"{Location(byproducts)} / 총 고체 산출 슬롯 {GameConstants.MaxStorageSlots}개 초과");
        }
        foreach (var token in byproducts)
        {
            JObject product = loader.Material(token);
            if (!used.Add((int)product["itemId"]))
            {
                throw new InvalidDataException($"{Location(token)} / 주산출물과 부산물은 품목별로 한 번만 지정하세요.");
            }
            products.Add(product);
        }
        return products;
    }

    internal static void Apply(LocalContentLoader loader, ContentPackSet packs, RecipeConfigData config)
    {
        for (int i = 0; i < config.Recipes.Count; i++)
        {
            var recipe = config.Recipes[i];
            if (!packs.TryGetKey(recipe.Id, out string key)) continue;
            var row = loader.Definition(key);
            try
            {
                if (row["displayName"] != null)
                {
                    config.Names.Add(recipe.Id, Label(row["displayName"], default(FixedString128Bytes).Capacity));
                }
                // 지원하는 부산물은 항상 착수 전에 공간을 확인한다. 기존 단일 산출 공정은 명시할 때만 적용한다.
                recipe.WaitForOutputs = recipe.OutputCount > 1;
                if (row["waitForOutputs"] != null)
                {
                    bool enabled = BooleanValue(row["waitForOutputs"]);
                    if (!enabled && recipe.OutputCount > 1)
                    {
                        throw new InvalidDataException($"{Location(row["waitForOutputs"])} / 부산물이 있는 공정은 출력 대기를 끌 수 없습니다.");
                    }
                    recipe.WaitForOutputs = enabled;
                }
                int catalysts = (row["catalysts"] as JArray)?.Count ?? 0;
                for (int j = 0; j < catalysts; j++)
                {
                    int index = recipe.IngredientStart + recipe.IngredientCount - 1 - j;
                    var catalyst = config.Ingredients[index];
                    catalyst.IsCatalyst = true;
                    config.Ingredients[index] = catalyst;
                }
                if (row["when"] != null)
                {
                    ReadChecks(loader, ArrayField(row, "when"), config, ref recipe);
                }
                config.Recipes[i] = recipe;
            }
            catch (Exception error)
            {
                throw new InvalidDataException($"{loader.Source(key)} ({key}) / {error.Message}", error);
            }
        }
    }

    private static void ReadChecks(LocalContentLoader loader, JArray entries, RecipeConfigData config, ref RecipeConfigElement recipe)
    {
        recipe.CheckStart = config.Checks.Count;
        foreach (var token in entries)
        {
            var row = ObjectValue(token);
            if (row["type"] == null) throw new InvalidDataException($"{Location(row, "type")} / 조건 종류 누락");
            string type = RequireString(row["type"]);
            if (type == "powerAtLeast")
            {
                RequireFields(row, "type", "ratio");
                if (recipe.MinimumPowerRatio > 0f) throw new InvalidDataException($"{Location(row)} / 중복 전력 조건");
                recipe.MinimumPowerRatio = NumberInRange(row["ratio"], 0.001, 1);
                continue;
            }
            if (recipe.CheckCount >= RecipeStartCheckElement.MaxChecks)
            {
                throw new InvalidDataException($"{Location(row)} / 공정별 재고 조건은 최대 {RecipeStartCheckElement.MaxChecks}개입니다.");
            }
            bool fluid = row["fluid"] != null;
            RequireFields(row, "type", fluid ? "fluid" : "item", "amount");
            var check = new RecipeStartCheckElement
            {
                Check = type switch
                {
                    "storedBelow" => BuildingStockCheckEnum.StoredBelow,
                    "storedAtLeast" => BuildingStockCheckEnum.StoredAtLeast,
                    "outputBelow" => BuildingStockCheckEnum.OutputBelow,
                    "outputAtLeast" => BuildingStockCheckEnum.OutputAtLeast,
                    _ => throw new InvalidDataException($"{Location(row["type"])} / 지원하지 않는 레시피 조건 {type}")
                },
                FluidId = fluid ? loader.Reference(row["fluid"], ContentKindEnum.Fluid) : 0,
                Item = fluid ? ItemIndex.None : loader.Item(row["item"]),
                Amount = fluid ? FluidQuantity(row["amount"]) : InRange(row["amount"], 1, int.MaxValue)
            };
            string reason = RecipeConfigLoader.StartConditionError(config, recipe, check, config.Checks.Count);
            if (reason != null) throw new InvalidDataException($"{Location(row)} / {reason}");
            config.Checks.Add(check);
            recipe.CheckCount++;
        }
    }
}
