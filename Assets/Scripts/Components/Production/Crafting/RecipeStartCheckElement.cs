using Unity.Entities;

/// <summary>레시피 원본에 속한 착수 조건이다. Preparation은 확정 재고만 검사하며 진행 중인 묶음에는 다시 적용하지 않는다.</summary>
[InternalBufferCapacity(0)]
internal struct RecipeStartCheckElement : IBufferElementData
{
    internal const int MaxChecks = 16;
    internal BuildingStockCheckEnum Check;
    internal ItemIndex Item;
    internal int FluidId;
    internal double Amount;

    internal bool Output => Check is BuildingStockCheckEnum.OutputBelow or BuildingStockCheckEnum.OutputAtLeast;
    internal bool Below => Check is BuildingStockCheckEnum.StoredBelow or BuildingStockCheckEnum.OutputBelow;
    internal bool Matches(double count) => Below ? count < Amount : count >= Amount;

    internal double Count(in DynamicBuffer<StorageSlotElement> stored, in DynamicBuffer<ProductSlotElement> products,
        in DynamicBuffer<FluidInventoryElement> fluids)
    {
        if (FluidId != 0)
        {
            var mode = Output ? FluidInventoryMode.Output : FluidInventoryMode.Input;
            return fluids.IsCreated ? FluidInventoryUtility.GetAmount(fluids, FluidId, mode) : 0;
        }
        return new BuildingStockCheck { Check = Check, Item = Item }.Count(stored, products);
    }
}
