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
        if (actions.Count == 0) throw new InvalidDataException($"{actions.Path} / 행동 누락");
        var result = new BuildingBehavior();
        int next = 0;
        var first = ObjectValue(actions[next++]);
        string kind = RequireString(first["type"]);
        if (kind == "produce")
        {
            RequireFields(first, "type");
            if (features["crafting"] == null)
                throw new InvalidDataException($"{first.Path} / produce는 제작 기능이 필요합니다.");
            result.Action = BuildingActionEnum.Produce;
        }
        else
        {
            throw new InvalidDataException($"{first.Path} / 지원하지 않는 행동 {kind}");
        }
        if (next != actions.Count)
            throw new InvalidDataException($"{actions.Path} / 최종 행동 이후 추가 동작은 허용하지 않습니다.");
        // 산출품 조건은 produce에서만 유효하므로 행동을 확정한 뒤 조건을 읽는다.
        if (row["when"] != null)
        {
            ReadConditions(ArrayField(row, "when"), loader, ref result);
        }
        return result;
    }

    private static void ReadConditions(JArray conditions, LocalContentLoader loader, ref BuildingBehavior result)
    {
        bool power = false;
        foreach (var token in conditions)
        {
            var condition = ObjectValue(token);
            string type = RequireString(condition["type"]);
            if (type == "powerAtLeast")
            {
                RequireFields(condition, "type", "ratio");
                if (power) throw new InvalidDataException($"{condition.Path} / 중복 전력 조건");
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
                _ => throw new InvalidDataException($"{condition.Path} / 지원하지 않는 조건 {type}")
            };
            if (result.Conditions.Length == result.Conditions.Capacity)
                throw new InvalidDataException($"{condition.Path} / 재고 조건은 최대 {result.Conditions.Capacity}개입니다.");
            var item = loader.Item(condition["item"]);
            int amount = InRange(condition["amount"], 1, int.MaxValue);
            var current = new BuildingStockCheck { Item = item, Amount = amount, Check = check };
            for (int i = 0; i < result.Conditions.Length; i++)
            {
                var other = result.Conditions[i];
                if (other.Item != item || other.Output != current.Output) continue;
                if (other.Check == check || ExclusiveUpperBoundConflicts(current, other))
                    throw new InvalidDataException($"{condition.Path} / 중복 또는 모순되는 재고 조건");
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
