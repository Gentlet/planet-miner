using Unity.Entities;

/// <summary>
/// 채워진 생산품 슬롯을 번호순으로 보관한다. 슬롯 0은 주생산품이다.
/// 생산 Apply가 더하고, 레시피 변경은 잔여 입력을 이관한다. 벨트 출고와 드론 픽업이 수량을 차감한다.
/// 건물 단계의 반영 결과는 EndBuilding 이후 드론이 사용한다.
/// </summary>
[InternalBufferCapacity(2)]
public struct ProductSlotElement : IBufferElementData
{
    public int SlotIndex;
    public ItemIndex ItemType;
    public int Quantity;

    public ProductSlotElement(int slotIndex, ItemIndex itemType, int quantity)
    {
        SlotIndex = slotIndex;
        ItemType = itemType;
        Quantity = quantity;
    }
}

/// <summary>
/// 제작기 벨트가 다음에 탐색할 논리 슬롯이다. 빈 칸이 버퍼에서 사라져도 순번은 유지한다.
/// 레시피 설정과 복원 때 범위를 구성하고 실제 벨트 출고가 성공할 때만 전진한다.
/// </summary>
public struct ProductOutputCursor : IComponentData
{
    public int NextSlot;
    public int SlotCount;

    public ProductOutputCursor(int outputCount)
    {
        NextSlot = 0;
        SlotCount = outputCount > 1 ? outputCount : 0;
    }

    public readonly bool IsValid => SlotCount == 0 ? NextSlot == 0 :
        SlotCount > 1 && NextSlot >= 0 && NextSlot < SlotCount;
}
