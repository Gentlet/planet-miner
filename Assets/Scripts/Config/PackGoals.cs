using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using static PackFields;

/// <summary>해석을 마친 목표 정의다. 완료 여부와 납품한 실물의 누계는 해당 World의 보드가 소유한다.</summary>
internal sealed class PackGoals
{
    internal const int MaxGoals = 64;
    internal const int MaxConditions = 16;
    internal const int MaxQuantity = 1_000_000;

    internal sealed class Goal
    {
        internal readonly int Id;
        internal readonly int Index;
        internal readonly string Key;
        internal readonly string DisplayName;
        internal readonly string Description;
        internal readonly IReadOnlyList<int> Prerequisites;
        internal readonly IReadOnlyList<Building> Buildings;
        internal readonly IReadOnlyList<Delivery> Deliveries;

        internal Goal(int id, int index, string key, JObject row, List<int> prerequisites,
            List<Building> buildings, List<Delivery> deliveries)
        {
            Id = id;
            Index = index;
            Key = key;
            DisplayName = Label(row["displayName"], default(FixedString128Bytes).Capacity);
            Description = Label(row["description"], default(FixedString512Bytes).Capacity);
            Prerequisites = prerequisites.AsReadOnly();
            Buildings = buildings.AsReadOnly();
            Deliveries = deliveries.AsReadOnly();
        }
    }

    internal readonly struct Building
    {
        internal readonly int BuildingId;
        internal readonly string DisplayName;
        internal readonly int Count;
        internal readonly bool Powered;

        internal Building(int buildingId, string displayName, int count, bool powered)
        {
            BuildingId = buildingId;
            DisplayName = displayName;
            Count = count;
            Powered = powered;
        }
    }

    internal readonly struct Delivery
    {
        internal readonly int Index;
        internal readonly string ItemKey;
        internal readonly int ItemId;
        internal readonly ItemIndex Item;
        internal readonly int Amount;

        internal Delivery(int index, string key, int itemId, ItemIndex item, int amount)
        {
            Index = index;
            ItemKey = key;
            ItemId = itemId;
            Item = item;
            Amount = amount;
        }
    }

    private readonly Dictionary<int, Goal> _byId = new();
    private readonly List<Goal> _ordered = new();
    internal IReadOnlyList<Goal> Definitions => _ordered;
    internal int DeliveryCount { get; private set; }
    internal Goal Find(int id) => _byId.GetValueOrDefault(id);

    internal static PackGoals Build(LocalContentLoader loader, IEnumerable<ContentDefinition> ordered, ContentPackSet packs,
        IReadOnlyDictionary<int, ItemIndex> items, IReadOnlyList<BuildingConfigElement> buildings)
    {
        if (!packs.HasGoals)
        {
            return null;
        }
        var goals = new PackGoals();
        // 제작 가능 여부와 목표의 이름/작업 전력/시작 전용 자격은 같은 건물 정의에서 가져온다.
        var specs = buildings.ToDictionary(row => row.BuildingId, row =>
            (row.DisplayName.ToString(), row.Power.Work.IsPresent, row.Placement.BootstrapOnly));
        foreach (var definition in ordered.Where(d => d.Kind == ContentKindEnum.Goal))
        {
            try
            {
                var row = loader.Definition(definition.Key);
                RequireFields(row, "id", "displayName", "description", "prerequisites?", "buildings?", "deliveries?");
                int id = packs.Resolve(definition.Key, ContentKindEnum.Goal);
                if (goals._byId.Count >= MaxGoals)
                {
                    throw new InvalidDataException($"{Location(row)} / 전체 목표는 최대 {MaxGoals}개입니다.");
                }
                var goal = new Goal(id, goals._byId.Count, definition.Key, row, ReadPrerequisites(loader, row, id),
                    ReadBuildings(loader, row, specs), goals.ReadDeliveries(loader, row, items));
                if (goal.Buildings.Count == 0 && goal.Deliveries.Count == 0)
                {
                    throw new InvalidDataException($"{Location(row)} / buildings 또는 deliveries 조건이 필요합니다.");
                }
                goals._byId.Add(id, goal);
            }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"{definition.Source} ({definition.Key}) / {error.Message}", error);
            }
        }
        var path = new List<Goal>();
        foreach (var goal in goals._byId.Values.OrderBy(g => g.Index))
        {
            goals.OrderAfterPrerequisites(goal, path, loader);
        }
        return goals;
    }

    private static List<int> ReadPrerequisites(LocalContentLoader loader, JObject row, int id)
    {
        var ids = new List<int>();
        if (row["prerequisites"] == null) return ids;
        foreach (var token in ArrayField(row, "prerequisites"))
        {
            int prerequisite = loader.Reference(token, ContentKindEnum.Goal);
            if (id == prerequisite || ids.Contains(prerequisite))
            {
                throw new InvalidDataException($"{Location(token)} / 자기 참조 또는 중복 선행 목표");
            }
            ids.Add(prerequisite);
        }
        return ids;
    }

    private static JArray Conditions(JObject row, string field)
    {
        var values = ArrayField(row, field);
        if (values.Count < 1 || values.Count > MaxConditions)
        {
            throw new InvalidDataException($"{Location(values)} / 조건은 1~{MaxConditions}개입니다.");
        }
        return values;
    }

    private static List<Building> ReadBuildings(LocalContentLoader loader, JObject row,
        Dictionary<int, (string Name, bool UsesPower, bool Bootstrap)> specs)
    {
        var result = new List<Building>();
        if (row["buildings"] == null) return result;
        foreach (var token in Conditions(row, "buildings"))
        {
            var requirement = ObjectValue(token);
            RequireFields(requirement, "building", "count", "powered?");
            int id = loader.Reference(requirement["building"], ContentKindEnum.Building);
            if (!specs.TryGetValue(id, out var spec) || result.Any(building => building.BuildingId == id))
            {
                throw new InvalidDataException($"{Location(token)} / 없거나 중복된 목표 건물");
            }
            int count = InRange(requirement["count"], 1, spec.Bootstrap ? 1 : MaxQuantity);
            bool powered = requirement["powered"] != null && BooleanValue(requirement["powered"]);
            if (powered && !spec.UsesPower)
            {
                throw new InvalidDataException($"{Location(requirement["powered"])} / 작업 전력을 소비하는 건물이 필요합니다.");
            }
            result.Add(new Building(id, spec.Name, count, powered));
        }
        return result;
    }

    private List<Delivery> ReadDeliveries(LocalContentLoader loader, JObject row, IReadOnlyDictionary<int, ItemIndex> items)
    {
        var result = new List<Delivery>();
        if (row["deliveries"] == null) return result;
        foreach (var token in Conditions(row, "deliveries"))
        {
            var requirement = ObjectValue(token);
            RequireFields(requirement, "item", "amount");
            int id = loader.Reference(requirement["item"], ContentKindEnum.Item);
            if (!items.TryGetValue(id, out var type) || type == ItemIndex.Drone || type == ItemIndex.None ||
                result.Any(delivery => delivery.Item == type))
            {
                throw new InvalidDataException($"{Location(token)} / 주 시설 일반 슬롯에서 납품할 서로 다른 품목이 필요합니다.");
            }
            int amount = InRange(requirement["amount"], 1, MaxQuantity);
            result.Add(new Delivery(DeliveryCount++, (string)requirement["item"], id, type, amount));
        }
        return result;
    }

    private void OrderAfterPrerequisites(Goal goal, List<Goal> path, LocalContentLoader loader)
    {
        if (_ordered.Contains(goal)) return;
        int start = path.IndexOf(goal);
        if (start >= 0)
        {
            string cycle = string.Join(" → ", path.Skip(start).Select(row => row.Key).Append(goal.Key));
            var current = path[path.Count - 1];
            string location = FieldLocation(loader.Definition(current.Key), "prerequisites");
            throw new InvalidDataException($"{loader.Source(current.Key)} / {location} / 선행 목표 순환 / {cycle}");
        }
        path.Add(goal);
        foreach (int id in goal.Prerequisites)
        {
            OrderAfterPrerequisites(_byId[id], path, loader);
        }
        path.RemoveAt(path.Count - 1);
        _ordered.Add(goal);
    }
}
