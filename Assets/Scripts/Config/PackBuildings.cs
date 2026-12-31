using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Mathematics;
using static PackFields;

internal readonly struct PackBuilding
{
    internal readonly int Id;
    internal readonly int TemplateId;
    internal readonly PackImage Image;

    internal PackBuilding(int id, int templateId, PackImage image)
    {
        Id = id;
        TemplateId = templateId;
        Image = image;
    }
}

/// <summary>기본 건물의 기능과 재료를 원본으로 보존하고 외부 행만 덧붙인다. 이후 게시자는 BuildingConfigInitSystem이다.</summary>
internal sealed class PackBuildings
{
    private readonly Dictionary<int, PackBuilding> _templates = new();
    private readonly Dictionary<int, int> _requiredResearch = new();
    private readonly Dictionary<int, BuildingFluidPorts> _fluidPorts = new();
    internal IEnumerable<PackBuilding> Templates => _templates.Values;
    internal List<BuildingConfigElement> Definitions { get; private set; }
    internal List<BuildingConstructionMaterialElement> Materials { get; private set; }

    internal bool TryGet(int id, out PackBuilding building) => _templates.TryGetValue(id, out building);

    internal bool IsReward(int id, int researchId) =>
        _requiredResearch.TryGetValue(id, out int required) && required == researchId;

    internal PackBuildings(string definitions, string costs, IReadOnlyDictionary<int, ItemIndex> itemTypes,
        IEnumerable<ContentDefinition> buildings, LocalContentLoader loader)
    {
        var table = JObject.Parse(definitions);
        var materials = JObject.Parse(costs);
        var rows = (JArray)table["buildingDefinitions"];
        var baseRows = rows.ToDictionary(row => (int)row["buildingId"], row => (JObject)row);
        var materialRows = (JArray)materials["buildingConstructionMaterials"];
        var behaviors = new Dictionary<int, BuildingBehavior>();
        foreach (var definition in buildings)
        {
            try
            {
                Append(loader, definition, baseRows, rows, materialRows, behaviors);
            }
            catch (Exception error)
            {
                throw new InvalidDataException($"{definition.Source} ({definition.Key}) / {error.Message}", error);
            }
        }

        BuildingConfigLoader.ReadTables(table.ToString(Formatting.None), materials.ToString(Formatting.None), itemTypes,
            out var configs, out var construction, behaviors, _fluidPorts);
        Definitions = configs;
        Materials = construction;
    }

    private void Append(LocalContentLoader loader, ContentDefinition definition, Dictionary<int, JObject> templates,
        JArray rows, JArray costs, Dictionary<int, BuildingBehavior> behaviors)
    {
        JObject row = loader.Definition(definition.Key);
        RequireFields(row, "id", "displayName", "template", "materials", "footprint?", "features?", "texture?",
            "requiredResearch?", "behavior?", "fluidPorts?");
        int id = loader.Reference(row["id"], ContentKindEnum.Building);
        int template = loader.Reference(row["template"], ContentKindEnum.Building);
        if (!templates.TryGetValue(template, out JObject source) || !IsSimpleBuilding((JObject)source["features"]))
        {
            throw new InvalidDataException($"{FieldLocation(row, "template")} / 단일 외형을 사용하는 기본 건물이 필요합니다.");
        }
        int required = row["requiredResearch"] == null ? 0 : loader.Reference(row["requiredResearch"], ContentKindEnum.Research);
        if (required != 0 && !loader.IsPackId(required))
        {
            throw new InvalidDataException($"{FieldLocation(row, "requiredResearch")} / 팩 연구만 건물을 해금할 수 있습니다.");
        }
        var features = row["features"] == null ? source["features"].DeepClone() :
            ReadFeatures(ObjectValue(row["features"]), loader);
        if (row["behavior"] != null)
        {
            behaviors.Add(id, PackBehaviorLoader.Read(ObjectValue(row["behavior"]), (JObject)features, loader));
        }
        var footprint = row["footprint"] == null ? (JArray)source["footprint"].DeepClone() : Footprint(row);
        if (row["fluidPorts"] != null)
        {
            var ports = ReadFluidPorts(ArrayField(row, "fluidPorts"), new int2((int)footprint[0], (int)footprint[1]), loader);
            var role = features["crafting"] != null ? FluidBuildingRole.Crafter :
                features["waterIntake"] != null ? FluidBuildingRole.WaterIntake :
                features["fluidPump"] != null ? FluidBuildingRole.Pump : FluidBuildingRole.None;
            if (!ports.SupportsRole(role, (int?)features["waterIntake"]?["fluidId"] ?? 0))
            {
                string reason = role switch
                {
                    FluidBuildingRole.WaterIntake => "취수기는 생산 유체의 출력 포트만 허용합니다.",
                    FluidBuildingRole.Pump => "펌프는 동일 유체에 South 입력과 North 출력 한 쌍이 필요합니다.",
                    _ => "제작기, 취수기 또는 펌프에만 지정할 수 있습니다."
                };
                throw new InvalidDataException($"{Location(row["fluidPorts"])} / {reason}");
            }
            _fluidPorts.Add(id, ports);
        }
        // 배관의 회전별 렌더러는 기본 파이프에만 베이킹되어 있다. 다른 역할로 전용하지 않는다.
        bool pipeTemplate = (string)source["features"]["fluidStorage"]?["kind"] == "Pipe";
        bool pipe = (string)features["fluidStorage"]?["kind"] == "Pipe";
        if (pipe != pipeTemplate || pipe && row["texture"] != null)
        {
            throw new InvalidDataException($"{Location(row["features"] ?? row["template"])} / fluidStorage / 파이프는 기본 파이프 원형 및 연결 이미지를 사용합니다.");
        }
        if (features["fluidStorage"] != null || features["fluidPump"] != null || features["waterIntake"] != null)
        {
            int allowed = features["fluidPump"] != null && features["workPower"] != null ? 2 : 1;
            if (((JObject)features).Count != allowed)
            {
                throw new InvalidDataException($"{FieldLocation(row, "features")} / 유체 설비는 단독 기능으로 선언하고 펌프에만 workPower를 지정합니다.");
            }
        }
        // 라우터는 원점 옆의 네 칸에서 입출고한다. 보관/작업과 결합하면 같은 벨트 실물을 두 경로가 예약한다.
        if (features["beltRouting"] != null &&
            ((int)footprint[0] != 1 || (int)footprint[1] != 1 || ((JObject)features).Count != 1))
        {
            throw new InvalidDataException($"{Location(row["features"] ?? row["template"])} / beltRouting / 분배기와 합류기는 1×1 단독 기능만 지원합니다.");
        }
        rows.Add(new JObject
        {
            ["buildingId"] = id,
            ["displayName"] = Label(row["displayName"], default(FixedString128Bytes).Capacity),
            ["footprint"] = footprint,
            ["features"] = features,
            ["requiredResearchId"] = required,
            ["isUnlockedByDefault"] = required == 0
        });
        var used = new HashSet<int>();
        foreach (var material in ArrayField(row, "materials"))
        {
            var value = loader.Material(material);
            int itemId = (int)value["itemId"];
            if (!used.Add(itemId))
            {
                throw new InvalidDataException($"{Location(material)} / 중복 건설 재료");
            }
            costs.Add(new JObject { ["buildingId"] = id, ["itemId"] = itemId, ["quantity"] = value["amount"] });
        }
        if (used.Count == 0)
        {
            throw new InvalidDataException($"{FieldLocation(row, "materials")} / 건설 재료가 필요합니다.");
        }
        _templates.Add(id, new PackBuilding(id, template, loader.Image(row)));
        _requiredResearch.Add(id, required);
    }

    private static BuildingFluidPorts ReadFluidPorts(JArray rows, int2 size, LocalContentLoader loader)
    {
        var ports = new BuildingFluidPorts();
        if (rows.Count == 0 || rows.Count > ports.Entries.Capacity)
        {
            throw new InvalidDataException($"{Location(rows)} / 유체 포트는 1~{ports.Entries.Capacity}개가 필요합니다.");
        }
        var used = new HashSet<(int2 Cell, DirectionEnum Face)>();
        foreach (var token in rows)
        {
            var row = ObjectValue(token);
            RequireFields(row, "cell", "side", "direction", "fluid");
            var coordinates = ArrayField(row, "cell");
            if (coordinates.Count != 2)
                throw new InvalidDataException($"{Location(coordinates)} / 좌하단 기준 x, y 두 정수가 필요합니다.");
            var cell = new int2(InRange(coordinates[0], 0, size.x - 1), InRange(coordinates[1], 0, size.y - 1));
            var face = RequireString(row["side"]) switch
            {
                "North" => DirectionEnum.Up,
                "East" => DirectionEnum.Right,
                "South" => DirectionEnum.Down,
                "West" => DirectionEnum.Left,
                _ => throw new InvalidDataException($"{Location(row["side"])} / North, East, South, West 중 하나가 필요합니다.")
            };
            var mode = RequireString(row["direction"]) switch
            {
                "Input" => FluidInventoryMode.Input,
                "Output" => FluidInventoryMode.Output,
                _ => throw new InvalidDataException($"{Location(row["direction"])} / Input 또는 Output이 필요합니다.")
            };
            var port = new BuildingFluidPort(cell, face, mode, loader.Reference(row["fluid"], ContentKindEnum.Fluid));
            if (!port.IsOuterFace(size))
                throw new InvalidDataException($"{Location(row["side"])} / 건물 외곽을 향한 면이 필요합니다.");
            if (!used.Add((cell, face)))
                throw new InvalidDataException($"{Location(row)} / 같은 칸의 같은 면에 포트를 중복 지정했습니다.");
            ports.Entries.Add(port);
        }
        return ports;
    }

    // 다른 팩이 추가한 레시피도 대상 건물의 포트로 모든 유체를 입출고할 수 있어야 한다.
    internal static void ValidateFluidPorts(BuildingFluidPorts ports, JObject recipe, JArray inputs, JArray outputs)
    {
        if (ports.Entries.Length == 0) return;
        Check(inputs, FluidInventoryMode.Input, "fluidIngredients", "입력");
        Check(outputs, FluidInventoryMode.Output, "fluidOutputs", "출력");

        void Check(JArray entries, FluidInventoryMode mode, string field, string label)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (!ports.Allows((int)entries[i]["fluidId"], mode))
                {
                    throw new InvalidDataException($"{Location(recipe[field][i]["fluid"])} / 제작기 fluidPorts에 해당 유체의 {label} 포트가 없습니다.");
                }
            }
        }
    }

    // 벨트 코너, 지하 쌍 및 주 시설은 별도의 베이킹 데이터나 시작 수명을 갖는다.
    private static bool IsSimpleBuilding(JObject features) =>
        features.Properties().All(property => property.Name is "mining" or "crafting" or "research" or "itemStorage" or "itemIO"
            or "workPower" or "powerGrid" or "powerGeneration" or "droneStation" or "droneCharging" or "beltRouting"
            or "fluidStorage" or "fluidPump" or "waterIntake");

    private static JArray Footprint(JObject row)
    {
        var dimensions = ArrayField(row, "footprint");
        if (dimensions.Count != 2)
        {
            throw new InvalidDataException($"{FieldLocation(row, "footprint")} / 가로, 세로 두 정수가 필요합니다.");
        }
        return new JArray(InRange(dimensions[0], 1, GameConstants.ChunkSize), InRange(dimensions[1], 1, GameConstants.ChunkSize));
    }

    // DTO 역직렬화에서 문자열/부동소수점이 정수나 bool로 자동 변환되기 전에 작성자 입력을 판정한다.
    private static JObject ReadFeatures(JObject features, LocalContentLoader loader)
    {
        var result = (JObject)features.DeepClone();
        foreach (var feature in features.Properties())
        {
            JObject input = ObjectValue(feature.Value);
            switch (feature.Name)
            {
                case "mining":
                    RequireFields(input, "speed", "targets?");
                    Positive(input["speed"]);
                    if (input["targets"] != null)
                        result["mining"]["targets"] = MiningTargets(input, loader);
                    break;
                case "research":
                    RequireFields(input, "speed");
                    Positive(input["speed"]);
                    break;
                case "crafting":
                    RequireFields(input, "speed", "fluidInputPerSecond?", "fluidOutputPerSecond?");
                    foreach (var field in input.Properties())
                    {
                        Positive(field.Value);
                    }
                    break;
                case "workPower":
                    RequireFields(input, "maximumConsumption");
                    Positive(input["maximumConsumption"]);
                    break;
                case "itemIO":
                    RequireFields(input, "input", "output");
                    foreach (var direction in input.Properties())
                    {
                        var flags = ObjectValue(direction.Value);
                        RequireFields(flags, "belt", "drone");
                        BooleanValue(flags["belt"]);
                        BooleanValue(flags["drone"]);
                    }
                    break;
                case "itemStorage":
                    RequireFields(input, "slots", "filterEditable");
                    InRange(input["slots"], 1, GameConstants.MaxStorageSlots);
                    BooleanValue(input["filterEditable"]);
                    break;
                case "powerGrid":
                    RequireFields(input, "supplyRange", "connectionRange");
                    InRange(input["supplyRange"], 0, GameConstants.ChunkSize * 4);
                    InRange(input["connectionRange"], 0, GameConstants.ChunkSize * 4);
                    break;
                case "droneStation":
                    RequireFields(input, "rangeInChunks", "droneSlots");
                    InRange(input["rangeInChunks"], 0, GameConstants.ChunkSize);
                    InRange(input["droneSlots"], 1, GameConstants.MaxStorageSlots);
                    break;
                case "droneCharging":
                    RequireFields(input);
                    break;
                case "beltRouting":
                    RequireFields(input, "mode");
                    if (RequireString(input["mode"]) is not ("Split" or "Merge"))
                    {
                        throw new InvalidDataException($"{Location(input["mode"])} / Split 또는 Merge를 지정하세요.");
                    }
                    break;
                case "fluidStorage":
                    RequireFields(input, "kind", "capacity");
                    if (RequireString(input["kind"]) is not ("Pipe" or "Tank"))
                    {
                        throw new InvalidDataException($"{Location(input["kind"])} / Pipe 또는 Tank를 지정하세요.");
                    }
                    FluidQuantity(input["capacity"]);
                    break;
                case "fluidPump":
                    RequireFields(input, "maximumTransferPerSecond");
                    FluidQuantity(input["maximumTransferPerSecond"]);
                    break;
                case "waterIntake":
                    RequireFields(input, "fluid", "cycleSeconds", "amountPerCycle", "outputCapacity", "maximumTransferPerSecond");
                    Duration(input["cycleSeconds"]);
                    result[feature.Name] = new JObject
                    {
                        ["fluidId"] = loader.Liquid(input["fluid"]),
                        ["cycleSeconds"] = input["cycleSeconds"],
                        ["amountPerCycle"] = FluidQuantity(input["amountPerCycle"]),
                        ["outputCapacity"] = FluidQuantity(input["outputCapacity"]),
                        ["maximumTransferPerSecond"] = FluidQuantity(input["maximumTransferPerSecond"])
                    };
                    break;
                case "powerGeneration":
                    result[feature.Name] = Generation(input, loader);
                    break;
                default:
                    throw new InvalidDataException($"{Location(feature)} / 지원하지 않는 기능");
            }
        }
        return result;
    }

    private static JArray MiningTargets(JObject input, LocalContentLoader loader)
    {
        var targets = ArrayField(input, "targets");
        if (targets.Count == 0)
            throw new InvalidDataException($"{Location(targets)} / 채굴 대상이 하나 이상 필요합니다.");

        var ids = new HashSet<int>();
        var result = new JArray();
        foreach (var token in targets)
        {
            int id = loader.Mineral(token);
            if (!ids.Add(id))
                throw new InvalidDataException($"{Location(token)} / 중복 채굴 대상 {token}");
            result.Add(new JObject { ["itemId"] = id });
        }
        return result;
    }

    private static JObject Generation(JObject input, LocalContentLoader loader)
    {
        RequireFields(input, "maximumGeneration", "fuelStorage?");
        Positive(input["maximumGeneration"]);
        if (input["fuelStorage"] == null)
        {
            return (JObject)input.DeepClone();
        }
        var storage = ObjectValue(input["fuelStorage"]);
        RequireFields(storage, "slots", "beltOutput", "fuels");
        var fuels = new JArray();
        foreach (var token in ArrayField(storage, "fuels"))
        {
            var fuel = ObjectValue(token);
            RequireFields(fuel, "item", "energyPerItem");
            fuels.Add(new JObject
            {
                ["itemId"] = loader.Reference(fuel["item"], ContentKindEnum.Item),
                ["energyPerItem"] = Positive(fuel["energyPerItem"])
            });
        }
        return new JObject
        {
            ["maximumGeneration"] = input["maximumGeneration"],
            ["fuelStorage"] = new JObject
            {
                ["slots"] = InRange(storage["slots"], 1, GameConstants.MaxStorageSlots),
                ["beltOutput"] = BooleanValue(storage["beltOutput"]), ["fuels"] = fuels
            }
        };
    }
}
