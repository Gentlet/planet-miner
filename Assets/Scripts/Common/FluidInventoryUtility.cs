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

    internal static bool CanApplyOutputs(in DynamicBuffer<FluidInventoryElement> inventory,
        in FixedList128Bytes<FluidRecipeAmount> amounts, in DynamicBuffer<FluidDefinitionElement> definitions)
    {
        if (amounts.Length > 0 && (!inventory.IsCreated || !definitions.IsCreated))
        {
            return false;
        }
        for (int i = 0; i < amounts.Length; i++)
        {
            var output = amounts[i];
            if (!FluidConfigLoader.TryGetDefinition(definitions, output.FluidId, out var definition) ||
                definition.MaxStack - GetAmount(inventory, output.FluidId, FluidInventoryMode.Output) < output.Amount)
            {
                return false;
            }
        }
        return true;
    }

    internal static double InputCapacity(double requiredAmount, int maxStack) => math.ceil(requiredAmount / maxStack) * maxStack;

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
        int index = Find(inventory, fluidId, mode);
        if (index < 0)
        {
            if (amount > 0)
            {
                inventory.Add(new FluidInventoryElement { FluidId = fluidId, Mode = mode, Amount = amount });
            }
            return;
        }
        var row = inventory[index];
        if (amount <= 0)
        {
            inventory.RemoveAt(index);
            return;
        }
        row.Amount = amount;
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
