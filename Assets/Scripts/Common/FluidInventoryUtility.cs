using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

internal static class FluidInventoryUtility
{
    internal static double GetAmount(in DynamicBuffer<FluidInventoryElement> inventory, int fluidId, FluidInventoryMode mode)
    {
        int index = Find(inventory, fluidId, mode);
        return index >= 0 ? inventory[index].Amount : 0;
    }

    internal static bool HasIngredients(in DynamicBuffer<FluidInventoryElement> inventory, in FixedList128Bytes<FluidRecipeAmount> amounts)
    {
        for (int i = 0; i < amounts.Length; i++)
        {
            var required = amounts[i];
            if (GetAmount(inventory, required.FluidId, FluidInventoryMode.Input) < required.Amount)
            {
                return false;
            }
        }
        return true;
    }

    internal static FluidInventoryElement ReadOutput(in DynamicBuffer<FluidInventoryElement> inventory, int fluidId)
    {
        int index = Find(inventory, fluidId, FluidInventoryMode.Output);
        return index >= 0 ? inventory[index] :
            new FluidInventoryElement { FluidId = fluidId, Mode = FluidInventoryMode.Output };
    }

    // 원본 복사본에 덧셈 잔차를 누적한다. Decision은 수용 여부만 읽고 Apply가 승인된 합계와 잔차를 함께 게시한다.
    internal static FluidInventoryElement ProductionTotal(FluidInventoryElement output,
        double amountPerCycle, double capacity, double cycles = 1d)
    {
        double current = output.Amount;
        double produced = amountPerCycle * cycles;
        double sum = current + produced;
        double correction = output.ProductionRoundoff + FluidQuantityMath.AdditionRoundoff(current, produced, sum);
        double total = sum + correction;
        if (current < capacity && total > capacity && IsCapacityRoundoff(total, capacity, amountPerCycle))
        {
            total = capacity;
        }
        output.Amount = total;
        output.ProductionRoundoff = total >= capacity ? 0d : FluidQuantityMath.AdditionRoundoff(sum, correction, total);
        return output;
    }

    // 이전 저장량에는 이미 여러 주기의 반올림이 쌓였을 수 있다. 인접 값보다 더 큰 초과는
    // 주기 수로 추정한 반올림 상한과 한 번 가득 채운 수량의 정산 손실 한도를 모두 만족해야 한다.
    private static bool IsCapacityRoundoff(double total, double capacity, double amountPerCycle)
    {
        double spacing = FluidQuantityMath.AdjacentAmount(capacity, 1) - capacity;
        double excess = total - capacity;
        if (excess <= spacing) return true;
        double cyclesToFill = math.floor(capacity / amountPerCycle);
        return excess <= cyclesToFill * (0.5d * spacing) &&
            excess <= FluidQuantityMath.SettlementLossLimit(capacity);
    }

    internal static bool CanApplyOutputs(in DynamicBuffer<FluidInventoryElement> inventory,
        in FixedList128Bytes<FluidRecipeAmount> amounts, in DynamicBuffer<FluidDefinitionElement> definitions) =>
        TryCalculateOutputs(inventory, amounts, definitions, out _);

    // 승인과 정산 모두 합계를 검사한다. 용량을 넘거나 수량이 실제로 늘지 않으면 생산하지 않는다.
    // 산출물을 전부 검증한 뒤에만 호출자가 합계를 게시한다.
    internal static bool TryCalculateOutputs(in DynamicBuffer<FluidInventoryElement> inventory,
        in FixedList128Bytes<FluidRecipeAmount> amounts, in DynamicBuffer<FluidDefinitionElement> definitions,
        out FixedList512Bytes<FluidInventoryElement> totals)
    {
        totals = default;
        if (amounts.Length > 0 && (!inventory.IsCreated || !definitions.IsCreated)) return false;
        for (int i = 0; i < amounts.Length; i++)
        {
            var output = amounts[i];
            if (!math.isfinite(output.Amount) || output.Amount <= 0d) return false;
            // 유체별로 원본에 한 번만 더한다. 같은 원본에서 계산한 뒤 행이 앞 행을 덮지 않도록 한다.
            for (int previous = 0; previous < i; previous++)
            {
                if (amounts[previous].FluidId == output.FluidId) return false;
            }
            if (!FluidConfigLoader.TryGetDefinition(definitions, output.FluidId, out var definition)) return false;
            var current = ReadOutput(inventory, output.FluidId);
            if (!math.isfinite(current.Amount) || current.Amount < 0d || !math.isfinite(current.ProductionRoundoff)) return false;
            var total = ProductionTotal(current, output.Amount, definition.MaxStack);
            if (!math.isfinite(total.Amount) || !math.isfinite(total.ProductionRoundoff) ||
                total.Amount > definition.MaxStack || total.Amount <= current.Amount) return false;
            totals.Add(total);
        }
        return true;
    }

    // 동일 유체가 산출되면 한 묶음을 채운 뒤 출력 경로로 전환한다. 미리보기에도 같은 한도를 사용한다.
    internal static double InputCapacity(double requiredAmount, int maxStack, bool alsoOutput) =>
        alsoOutput ? requiredAmount : math.ceil(requiredAmount / maxStack) * maxStack;

    internal static double GetRecipeAmount(in FixedList128Bytes<FluidRecipeAmount> amounts, int fluidId)
    {
        for (int i = 0; i < amounts.Length; i++)
        {
            if (amounts[i].FluidId == fluidId)
            {
                return amounts[i].Amount;
            }
        }
        return 0;
    }

    internal static void ApplyAmount(ref DynamicBuffer<FluidInventoryElement> inventory, int fluidId,
        FluidInventoryMode mode, double delta)
    {
        SetAmount(ref inventory, fluidId, mode, GetAmount(inventory, fluidId, mode) + delta);
    }

    internal static void SetAmount(ref DynamicBuffer<FluidInventoryElement> inventory, int fluidId,
        FluidInventoryMode mode, double amount)
    {
        SetAmount(ref inventory, new FluidInventoryElement { FluidId = fluidId, Mode = mode, Amount = amount });
    }

    internal static void SetAmount(ref DynamicBuffer<FluidInventoryElement> inventory, in FluidInventoryElement row)
    {
        int index = Find(inventory, row.FluidId, row.Mode);
        if (index < 0)
        {
            if (row.Amount > 0) inventory.Add(row);
            return;
        }
        if (row.Amount <= 0)
        {
            inventory.RemoveAt(index);
            return;
        }
        inventory[index] = row;
    }

    private static int Find(in DynamicBuffer<FluidInventoryElement> inventory, int fluidId, FluidInventoryMode mode)
    {
        if (!inventory.IsCreated)
        {
            return -1;
        }
        for (int i = 0; i < inventory.Length; i++)
        {
            var row = inventory[i];
            if (row.FluidId == fluidId && row.Mode == mode)
            {
                return i;
            }
        }
        return -1;
    }
}
