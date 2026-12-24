using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

internal static partial class Program
{
    private static ContentCatalog BuildCatalog(XElement buildings, XElement items, XElement fluids,
        XElement research, XElement? recipes, XElement? world)
    {
        var rows = new List<ContentDefinition>();
        void Collect(IEnumerable<XElement> elements, ContentKindEnum kind, string field)
        {
            foreach (var row in elements)
            {
                rows.Add(new ContentDefinition("base", kind, (string)row.Attribute("key")!,
                    ReadId(row, field, (int)kind), Location(row, $"key/{field}")));
            }
        }

        Collect(buildings.Element("Buildings")!.Elements("Building"), ContentKindEnum.Building, "buildingId");
        Collect(items.Elements("Item"), ContentKindEnum.Item, "itemId");
        Collect(fluids.Elements("Fluid"), ContentKindEnum.Fluid, "fluidId");
        Collect(research.Element("Researches")!.Elements("Research"), ContentKindEnum.Research, "researchId");
        if (recipes != null && world != null)
        {
            Collect(recipes.Elements("Recipe"), ContentKindEnum.Recipe, "id");
            ValidateRequiredRecipeIds(recipes, rows.Where(row => row.Kind == ContentKindEnum.Recipe)
                .Select(row => row.LegacyId).ToHashSet());
            Collect(world.Descendants("Biome"), ContentKindEnum.Biome, "biomeId");
        }
        return new ContentCatalog(rows);
    }

    // XSD로 구조를 검사한 원본 트리에서만 참조를 치환한다. 선언 순서와 기존 JSON의 숫자 필드는 유지한다.
    private static void ResolveReferences(ContentCatalog catalog, XElement research, XElement? recipes)
    {
        void Resolve(IEnumerable<XAttribute> fields, ContentKindEnum kind)
        {
            foreach (var field in fields)
            {
                int index = catalog.Resolve(kind, field.Value, Location(field.Parent!, field.Name.LocalName));
                field.SetValue(catalog[index].LegacyId);
            }
        }

        Resolve(research.Descendants("BuildingUnlock").Attributes("buildingId"), ContentKindEnum.Building);
        Resolve(research.Descendants("Research").Attributes("id"), ContentKindEnum.Research);
        Resolve(research.Descendants("Ingredient").Attributes("itemId"), ContentKindEnum.Item);
        if (recipes == null)
        {
            // 건물 단독 출력은 레시피 테이블을 열지 않는다.
            return;
        }
        Resolve(research.Descendants("Recipe").Attributes("id"), ContentKindEnum.Recipe);
        Resolve(research.Descendants("RecipeUnlock").Attributes("recipeId"), ContentKindEnum.Recipe);
        Resolve(recipes.Elements("Recipe").Attributes("buildingId"), ContentKindEnum.Building);
        Resolve(recipes.Elements("Recipe").Attributes("outputItemId"), ContentKindEnum.Item);
        Resolve(recipes.Descendants().Attributes("itemId"), ContentKindEnum.Item);
        Resolve(recipes.Descendants().Attributes("fluidId"), ContentKindEnum.Fluid);
    }

    // 같은 출력 폴더에 추가한 정의도 다음 생성에서 삭제하거나 다른 ID로 돌려쓰지 못하게 한다.
    private static void ValidateExistingCatalog(string directory, ContentCatalog catalog, bool buildingsOnly)
    {
        string path = Path.Combine(directory, "ContentCatalog.json");
        if (!File.Exists(path))
        {
            return;
        }
        try
        {
            using var previous = JsonDocument.Parse(File.ReadAllText(path));
            int previousCount = 0;
            foreach (var entry in previous.RootElement.GetProperty("entries").EnumerateArray())
            {
                int id = entry.GetProperty("legacyId").GetInt32();
                var kind = (ContentKindEnum)(id / ConfigIdUtility.CategoryStride);
                if (buildingsOnly && kind is ContentKindEnum.Recipe or ContentKindEnum.Biome)
                {
                    continue;
                }
                int index = catalog.ResolveId(kind, id, path);
                if (catalog[index].Key != entry.GetProperty("key").GetString())
                {
                    throw new InvalidDataException($"{path}: ID {id} conflicts with {catalog[index].Source}.");
                }
                previousCount++;
            }
            if (buildingsOnly && previousCount != catalog.Count)
            {
                throw new InvalidDataException($"{path}: Content definitions changed. Run --all.");
            }
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException($"Invalid {path}: {error.Message}", error);
        }
    }

    private static string Location(XElement row, string field)
    {
        return $"{new Uri(row.BaseUri).LocalPath}, line {((IXmlLineInfo)row).LineNumber}, {row.Name}.{field}";
    }
}
