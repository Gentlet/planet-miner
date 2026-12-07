using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

internal static partial class Program
{
    private sealed record FluidDefinition(int FluidId, string DisplayName, string Phase, int MaxStack,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TextureResourcePath);
    private sealed record FluidTable(int MaximumNetworkSpan, IReadOnlyDictionary<int, FluidDefinition> Definitions);
    private sealed record FluidConfigOutput(int MaximumNetworkSpan, IEnumerable<FluidDefinition> Fluids);
    private sealed record FluidAmount(int FluidId, double Amount);

    private static FluidConfigOutput CreateFluidConfigOutput(FluidTable fluids) =>
        new(fluids.MaximumNetworkSpan, fluids.Definitions.Values);

    private static void ValidateIntakeFluidOutput(string path, int[] intakeFluidIds)
    {
        const string guidance = "Run --all to generate the runtime configuration files together.";
        if (!File.Exists(path))
        {
            throw new InvalidDataException($"Generated JSON is missing: {path}. {guidance}");
        }

        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip
        };
        FluidConfigOutput? output;
        try
        {
            output = JsonSerializer.Deserialize<FluidConfigOutput>(File.ReadAllText(path), options);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"Invalid fluid JSON: {path}. {guidance}", error);
        }

        if (output == null || output.Fluids == null)
        {
            throw new InvalidDataException($"Invalid fluid JSON: {path}. {guidance}");
        }
        foreach (int fluidId in intakeFluidIds)
        {
            var matches = output.Fluids.Where(fluid => fluid != null && fluid.FluidId == fluidId).Take(2).ToArray();
            if (matches.Length != 1 || matches[0].Phase != "Liquid")
            {
                throw new InvalidDataException($"Expected one liquid fluidId {fluidId} in {path}. {guidance}");
            }
        }
    }

    private static FluidTable ReadFluidConfig(XElement table)
    {
        var definitions = new Dictionary<int, FluidDefinition>();
        foreach (var row in table.Elements("Fluid"))
        {
            int id = ReadId(row, "fluidId", FluidCategory);
            string name = (string)row.Attribute("displayName")!;
            if (string.IsNullOrWhiteSpace(name) || Encoding.UTF8.GetByteCount(name) > DisplayNameCapacity)
            {
                throw Invalid(row, $"Fluid displayName must be nonempty and fit {DisplayNameCapacity} UTF-8 bytes.");
            }
            int maxStack = (int)row.Attribute("maxStack")!;
            string? texture = (string?)row.Attribute("textureResourcePath");
            if (!definitions.TryAdd(id, new(id, name, (string)row.Attribute("phase")!, maxStack,
                string.IsNullOrEmpty(texture) ? null : ReadTextureResourcePath(row, id))))
            {
                throw Invalid(row, $"Duplicate fluidId {id}.");
            }
        }
        return new((int)table.Attribute("maximumNetworkSpan")!, definitions);
    }

    private static FluidDefinition ReadRegisteredFluid(XElement row, FluidTable fluids)
    {
        int id = ReadId(row, "fluidId", FluidCategory);
        if (!fluids.Definitions.TryGetValue(id, out var fluid))
        {
            throw Invalid(row, $"Unknown fluidId {id}.");
        }
        return fluid;
    }

    private static FluidAmount[] ReadFluidAmounts(XElement? section, FluidTable fluids)
    {
        if (section == null)
        {
            return [];
        }
        var amounts = new List<FluidAmount>();
        var seen = new HashSet<int>();
        foreach (var row in section.Elements("Fluid"))
        {
            int fluidId = ReadRegisteredFluid(row, fluids).FluidId;
            if (!seen.Add(fluidId))
            {
                throw Invalid(row, $"Duplicate amount for fluidId {fluidId}.");
            }
            amounts.Add(new(fluidId, ReadFluidQuantity(row, "amount")));
        }
        return amounts.ToArray();
    }

    private static bool ReadBuildingFluidFeatures(XElement features, Dictionary<string, object> result,
        FluidTable fluids, int width, int height)
    {
        var storage = features.Element("FluidStorage");
        var pump = features.Element("FluidPump");
        var intake = features.Element("WaterIntake");
        bool crafts = features.Element("Crafting") != null;
        int roleCount = (storage != null ? 1 : 0) + (pump != null ? 1 : 0) + (intake != null ? 1 : 0) + (crafts ? 1 : 0);
        if (roleCount > 1)
        {
            throw Invalid(features, "A building may define one fluid role.");
        }

        if (storage != null)
        {
            string kind = (string)storage.Attribute("kind")!;
            if (kind == "Pipe" && (width != 1 || height != 1))
            {
                throw Invalid(storage, "A pipe must be one tile with its standard selectable faces.");
            }
            if (kind == "Tank" && (width != 2 || height != 2))
            {
                throw Invalid(storage, "A fluid tank needs a 2 by 2 footprint.");
            }
            result.Add("fluidStorage", new { kind, capacity = ReadFluidQuantity(storage, "capacity") });
        }
        if (pump != null)
        {
            if (width != 1 || height != 1)
            {
                throw Invalid(pump, "A pump needs a one-tile footprint.");
            }
            result.Add("fluidPump", new { maximumTransferPerSecond = ReadFluidQuantity(pump, "maximumTransferPerSecond") });
        }
        if (intake != null)
        {
            var fluid = ReadRegisteredFluid(intake, fluids);
            double amountPerCycle = ReadFluidQuantity(intake, "amountPerCycle");
            double outputCapacity = ReadFluidQuantity(intake, "outputCapacity");
            if (width != 1 || height != 1 || fluid.Phase != "Liquid" || amountPerCycle > outputCapacity)
            {
                throw Invalid(intake, "An intake needs one tile, a liquid, and enough capacity for one cycle.");
            }
            result.Add("waterIntake", new
            {
                fluid.FluidId,
                cycleSeconds = ReadFluidQuantity(intake, "cycleSeconds"),
                amountPerCycle,
                outputCapacity,
                maximumTransferPerSecond = ReadFluidQuantity(intake, "maximumTransferPerSecond")
            });
        }
        return pump != null;
    }

    private static double ReadFluidQuantity(XElement row, string attribute)
    {
        double value = (double)row.Attribute(attribute)!;
        if (!double.IsFinite(value) || value < float.Epsilon || value > float.MaxValue)
        {
            throw Invalid(row, $"{attribute} must be positive and in the finite single-precision range.");
        }
        return value;
    }
}
