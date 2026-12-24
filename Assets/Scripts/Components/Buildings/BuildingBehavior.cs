using Unity.Collections;
using Unity.Entities;

internal enum BuildingActionEnum : byte
{
    None,
    Produce = 2
}

internal enum BuildingStockCheckEnum : byte
{
    StoredBelow,
    StoredAtLeast,
    OutputBelow,
    OutputAtLeast
}

internal struct BuildingStockCheck
{
    internal BuildingStockCheckEnum Check;
    internal ItemIndex Item;
    internal int Amount;
    internal bool Output => Check is BuildingStockCheckEnum.OutputBelow or BuildingStockCheckEnum.OutputAtLeast;
    internal bool Below => Check is BuildingStockCheckEnum.StoredBelow or BuildingStockCheckEnum.OutputBelow;

    internal long Count(in DynamicBuffer<StorageSlotElement> stored, in DynamicBuffer<ProductSlotElement> products)
    {
        if (!Output) return InventorySlotUtility.Count(stored, Item);
        long count = 0;
        foreach (var product in products)
        {
            if (product.ItemType == Item) count += product.Quantity;
        }
        return count;
    }

    internal bool Matches(long count) => Below ? count < Amount : count >= Amount;
}

/// <summary>모드의 조건과 행동을 초기화에서 수치로 변환한다. 완공과 복원 때 같은 정의로 구성하고 틱 중에는 읽기만 한다.</summary>
internal struct BuildingBehavior : IComponentData
{
    internal BuildingActionEnum Action;
    internal FixedList64Bytes<BuildingStockCheck> Conditions;
    internal float MinimumPowerRatio;

    // Preparation에서 입출고 전 재고를 읽는다. 진행 중인 제작 묶음은 재검사하지 않는다.
    internal bool Matches(in DynamicBuffer<StorageSlotElement> stored, in DynamicBuffer<ProductSlotElement> products)
    {
        for (int i = 0; i < Conditions.Length; i++)
        {
            var condition = Conditions[i];
            if (!condition.Matches(condition.Count(stored, products))) return false;
        }
        return true;
    }
}
