using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

internal enum BuildingActionEnum : byte
{
    None,
    Collect,
    Produce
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
    internal int Radius;
    internal int Limit;
    internal bool FarthestFirst;
    internal bool ExcludeListed;
    internal FixedList64Bytes<ItemIndex> Items;

    internal bool Accepts(ItemIndex item)
    {
        if (Items.Length == 0) return true;
        for (int i = 0; i < Items.Length; i++)
        {
            if (Items[i] == item) return !ExcludeListed;
        }
        return ExcludeListed;
    }

    // Preparation에서 입출고 전 재고를 읽는다. 수집기는 출력 조건이 없으며 진행 중인 제작 묶음은 재검사하지 않는다.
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

/// <summary>Preparation이 수집할 수 있는 기존 실물만 기록한다. 이번 틱의 예약 자체는 입고 결정과 슬롯 중재가 소유한다.</summary>
[InternalBufferCapacity(0)]
internal struct GroundCollectionCandidate : IBufferElementData, System.IComparable<GroundCollectionCandidate>
{
    internal Entity Item;
    internal int2 Cell;
    internal ItemIndex Type;
    internal int DistanceOrder;

    public int CompareTo(GroundCollectionCandidate other)
    {
        int order = DistanceOrder.CompareTo(other.DistanceOrder);
        if (order == 0) order = Cell.y.CompareTo(other.Cell.y);
        if (order == 0) order = Cell.x.CompareTo(other.Cell.x);
        if (order == 0) order = Type.Value.CompareTo(other.Type.Value);
        return order != 0 ? order : Item.CompareTo(other.Item);
    }
}

/// <summary>전력 확정 뒤 Decision이 정한 이번 틱의 최대 요청 수다. Reservation에서만 읽고 실물을 수정하지 않는다.</summary>
internal struct GroundCollectionDecision : IComponentData
{
    internal int Limit;
}
