using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using PlanetMiner.Config;
using UnityEngine;

internal static class ContentCatalogLoader
{
    internal const string ResourcePath = "Config/ContentCatalog";

    internal static string ReadResource(string path)
    {
        var asset = Resources.Load<TextAsset>(path);
        if (asset == null)
        {
            throw new InvalidDataException($"Missing Resources/{path}.json.");
        }
        return asset.text;
    }

    // 각 설정 시스템이 숫자 버퍼를 만들기 전에 같은 Resources의 정의와 참조를 모두 대조한다.
    internal static ContentCatalog Load(Func<string, string> read)
    {
        var definitions = new List<ContentDefinition>();
        foreach (JToken row in Rows(Parse(ResourcePath, read), "entries", ResourcePath))
        {
            int id = ReadId(row["legacyId"], ResourcePath);
            var kind = (ContentKindEnum)(id / ConfigIdUtility.CategoryStride);
            definitions.Add(new ContentDefinition("base", kind, (string)row["key"], id, $"{ResourcePath}.{row.Path}"));
        }
        var catalog = new ContentCatalog(definitions);
        var seen = new HashSet<int>();
        var itemTypes = new Dictionary<int, string>();

        void ValidateTable(string path, ContentKindEnum kind, string list, string field)
        {
            JObject table = Parse(path, read);
            foreach (JToken row in Rows(table, list, path))
            {
                int id = ReadId(row[field], path);
                int index = catalog.ResolveId(kind, id, $"{path}.{row.Path}.{field}");
                if (!seen.Add(index))
                {
                    throw new InvalidDataException($"{path}.{row.Path}: Duplicate {field} {id}.");
                }
                if (kind == ContentKindEnum.Item)
                {
                    itemTypes.Add(id, ReadLegacyItemType(row, id, path));
                }
            }
            ValidateReferences(catalog, table, path);
        }

        ValidateTable(ItemConfigInitSystem.DefaultResourcePath, ContentKindEnum.Item, "Items", "ItemId");
        ValidateTable(BuildingConfigLoader.DefaultResourcePath, ContentKindEnum.Building, "buildingDefinitions", "buildingId");
        ValidateTable(FluidConfigLoader.ResourcePath, ContentKindEnum.Fluid, "fluids", "fluidId");
        ValidateTable(RecipeConfigLoader.DefaultResourcePath, ContentKindEnum.Recipe, "recipes", "id");
        ValidateTable(ResearchConfigLoader.DefaultResourcePath, ContentKindEnum.Research, "researches", "researchId");
        ValidateTable(WorldGenerationConfigLoader.DefaultResourcePath, ContentKindEnum.Biome, "floor.biomes", "biomeId");
        foreach (string path in new[] { BuildingConfigLoader.DefaultMaterialsResourcePath, StartingItemConfigLoader.DefaultResourcePath })
        {
            ValidateReferences(catalog, Parse(path, read), path);
        }
        for (int i = 1; i <= catalog.Count; i++)
        {
            if (!seen.Contains(i))
            {
                throw new InvalidDataException($"Missing definition for {catalog[i].Key}.");
            }
        }
        catalog.ValidateLegacyBindings(itemTypes);
        return catalog;
    }

    private static string ReadLegacyItemType(JToken row, int id, string path)
    {
        // 광맥 시드와 드론 저장은 기존 enum 번호를 소비한다.
        string name = (string)row["ItemType"];
        if (!Enum.TryParse(name, out BuiltInItemEnum type) || type == BuiltInItemEnum.None ||
            !Enum.IsDefined(typeof(BuiltInItemEnum), type) || type.ToString() != name ||
            (int)type != ConfigIdUtility.GetSequence(id))
        {
            throw new InvalidDataException($"{path}.{row.Path}: Invalid ItemType {name} for {id}.");
        }
        return name;
    }

    private static JObject Parse(string path, Func<string, string> read)
    {
        return JObject.Parse(read(path), new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
    }

    private static JArray Rows(JObject table, string list, string path)
    {
        return table.SelectToken(list) as JArray ?? throw new InvalidDataException($"{path}: Missing {list}.");
    }

    private static int ReadId(JToken token, string path)
    {
        if (token == null || token.Type != JTokenType.Integer)
        {
            throw new InvalidDataException($"{path}: Expected an integer ID at {token?.Path}.");
        }
        return (int)token;
    }

    private static void ValidateReferences(ContentCatalog catalog, JObject table, string path)
    {
        foreach (var property in table.Descendants().OfType<JProperty>())
        {
            ContentKindEnum kind;
            switch (property.Name)
            {
                case "buildingId": kind = ContentKindEnum.Building; break;
                case "itemId":
                case "outputItemId": kind = ContentKindEnum.Item; break;
                case "fluidId": kind = ContentKindEnum.Fluid; break;
                case "grassBiomeId":
                case "dirtBiomeId": kind = ContentKindEnum.Biome; break;
                case "recipeId":
                case "initiallyUnlockedRecipeIds": kind = ContentKindEnum.Recipe; break;
                case "requiredResearchId":
                case "prerequisiteIds": kind = ContentKindEnum.Research; break;
                default: continue;
            }
            if (property.Name == "initiallyUnlockedRecipeIds" || property.Name == "prerequisiteIds")
            {
                if (property.Value is not JArray ids)
                {
                    throw new InvalidDataException($"{path}.{property.Path}: Expected an ID array.");
                }
                foreach (var token in ids)
                {
                    catalog.ResolveId(kind, ReadId(token, path), $"{path}.{token.Path}");
                }
                continue;
            }
            int id = ReadId(property.Value, path);
            if (property.Name != "requiredResearchId" || id != 0)
            {
                catalog.ResolveId(kind, id, $"{path}.{property.Path}");
            }
        }
    }
}
