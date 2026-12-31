using System.IO;
using Newtonsoft.Json.Linq;
using static PackFields;

internal static class PackBehaviorLoader
{
    // 선언 순서를 검증한 뒤 허용된 행동만 기존 페이즈의 입력으로 변환한다.
    internal static BuildingBehavior Read(JObject row, JObject features, LocalContentLoader loader)
    {
        RequireFields(row, "when?", "actions");
        var actions = ArrayField(row, "actions");
        if (actions.Count == 0) throw new InvalidDataException($"{Location(actions)} / 행동 누락");
        var result = new BuildingBehavior();
        int next = 0;
        var first = ObjectValue(actions[next++]);
        string kind = StringField(first, "type");
        if (kind == "produce")
        {
            RequireFields(first, "type");
            if (features["crafting"] == null)
                throw new InvalidDataException($"{Location(first)} / produce는 제작 기능이 필요합니다.");
            result.Action = BuildingActionEnum.Produce;
        }
        else if (kind == "scanGround")
        {
            if (features.Count != (features["itemIO"] == null ? 2 : 3) || features["itemStorage"] == null || features["workPower"] == null)
                throw new InvalidDataException($"{Location(first)} / 수집기에는 itemStorage와 workPower가 필요하며 itemIO만 추가할 수 있습니다.");
            RequireFields(first, "type", "radius", "order?");
            result.Action = BuildingActionEnum.Collect;
            result.Radius = InRange(first["radius"], 1, GameConstants.ChunkSize);
            string order = first["order"] == null ? "nearest" : RequireString(first["order"]);
            result.FarthestFirst = order switch
            {
                "nearest" => false,
                "farthest" => true,
                _ => throw new InvalidDataException($"{Location(first["order"])} / nearest 또는 farthest 필요")
            };
            if (next < actions.Count && StringField(ObjectValue(actions[next]), "type") == "filterItems")
            {
                ReadFilter(ObjectValue(actions[next++]), loader, ref result);
            }
            if (next >= actions.Count)
                throw new InvalidDataException($"{Location(actions)} / collect 누락");
            var collect = ObjectValue(actions[next++]);
            RequireFields(collect, "type", "limit");
            if (RequireString(collect["type"]) != "collect")
                throw new InvalidDataException($"{Location(collect)} / collect 필요");
            result.Limit = InRange(collect["limit"], 1, GameConstants.MaxStorageSlots);
            // 수집은 실물을 한 번에 옮긴다. powerAtLeast로 별도 하한을 정하지 않으면 전량 공급이 필요하다.
            result.MinimumPowerRatio = 1f;
        }
        else
        {
            throw new InvalidDataException($"{Location(first)} / 지원하지 않는 행동 {kind}");
        }
        if (next != actions.Count)
            throw new InvalidDataException($"{Location(actions)} / 최종 행동 이후 추가 동작은 허용하지 않습니다.");
        // 산출품 조건은 produce에서만 유효하므로 행동을 확정한 뒤 조건을 읽는다.
        if (row["when"] != null)
        {
            ReadConditions(ArrayField(row, "when"), loader, ref result);
        }
        return result;
    }

    private static void ReadFilter(JObject filter, LocalContentLoader loader, ref BuildingBehavior result)
    {
        RequireFields(filter, "type", "mode?", "items");
        string mode = filter["mode"] == null ? "include" : RequireString(filter["mode"]);
        result.ExcludeListed = mode switch
        {
            "include" => false,
            "exclude" => true,
            _ => throw new InvalidDataException($"{Location(filter["mode"])} / include 또는 exclude 필요")
        };
        var items = ArrayField(filter, "items");
        if (items.Count == 0 || items.Count > result.Items.Capacity)
            throw new InvalidDataException($"{Location(items)} / 품목 1~{result.Items.Capacity}개 필요");
        foreach (var key in items)
        {
            var item = loader.Item(key);
            for (int i = 0; i < result.Items.Length; i++)
            {
                if (result.Items[i] == item) throw new InvalidDataException($"{Location(key)} / 중복 필터 품목");
            }
            result.Items.Add(item);
        }
    }

    private static void ReadConditions(JArray conditions, LocalContentLoader loader, ref BuildingBehavior result)
    {
        bool power = false;
        foreach (var token in conditions)
        {
            var condition = ObjectValue(token);
            string type = StringField(condition, "type");
            if (type == "powerAtLeast")
            {
                RequireFields(condition, "type", "ratio");
                if (power) throw new InvalidDataException($"{Location(condition)} / 중복 전력 조건");
                result.MinimumPowerRatio = NumberInRange(condition["ratio"], 0.001, 1);
                power = true;
                continue;
            }
            RequireFields(condition, "type", "item", "amount");
            var check = type switch
            {
                "storedBelow" => BuildingStockCheckEnum.StoredBelow,
                "storedAtLeast" => BuildingStockCheckEnum.StoredAtLeast,
                "outputBelow" when result.Action == BuildingActionEnum.Produce => BuildingStockCheckEnum.OutputBelow,
                "outputAtLeast" when result.Action == BuildingActionEnum.Produce => BuildingStockCheckEnum.OutputAtLeast,
                _ => throw new InvalidDataException($"{Location(condition)} / 지원하지 않는 조건 {type}")
            };
            if (result.Conditions.Length == result.Conditions.Capacity)
                throw new InvalidDataException($"{Location(condition)} / 재고 조건은 최대 {result.Conditions.Capacity}개입니다.");
            var item = loader.Item(condition["item"]);
            int amount = InRange(condition["amount"], 1, int.MaxValue);
            var current = new BuildingStockCheck { Item = item, Amount = amount, Check = check };
            for (int i = 0; i < result.Conditions.Length; i++)
            {
                var other = result.Conditions[i];
                if (other.Item != item || other.Output != current.Output) continue;
                if (other.Check == check || ExclusiveUpperBoundConflicts(current, other))
                    throw new InvalidDataException($"{Location(condition)} / 중복 또는 모순되는 재고 조건");
            }
            result.Conditions.Add(current);
        }
    }

    // 같은 재고와 품목의 최솟값 이상, 상한 미만인 정수가 없으면 두 조건이 충돌한다.
    private static bool ExclusiveUpperBoundConflicts(in BuildingStockCheck a, in BuildingStockCheck b)
    {
        int minimum = a.Below ? b.Amount : a.Amount;
        int upperExclusive = a.Below ? a.Amount : b.Amount;
        return minimum >= upperExclusive;
    }
}
