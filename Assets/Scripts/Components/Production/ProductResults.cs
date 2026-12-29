using Unity.Entities;

/// <summary>
/// 역할·목적: 이번 실행에서 완료한 생산의 품목·실물 개수·출력 슬롯을 StateApply에 전달하는 임시 결과다.
/// 부착 엔티티: Miner·Crafter 생산 건물의 버퍼이며 아이템 실물이나 영속 생산품 목록이 아니다.
/// 생성: BuildingLifecycleUtility가 빈 버퍼를 붙이고 MinerExecutionSystem/CrafterExecutionSystem(Execution)이 생산 완료 시 결과를 추가한다.
/// 이용: ItemLifecycleApplySystem(StateApply)이 Count를 ProductSlotElement에 더한다. 채굴/제작 Decision도 아직 반영되지 않은 결과를 출력 여유 계산에 포함한다.
/// 한 묶음은 슬롯 번호 오름차순으로 한 슬롯당 한 행을 기록한다. 복합 결과의 사전 검증 실패 시 미반영 결과를 보존한다.
/// 처리한 결과와 철거 승인 시점의 잔여 결과는 비운다. 건물별 버퍼는 삭제까지 유지하고 이미 선소비한 재료와 광물은 보상하지 않는다.
/// </summary>
[InternalBufferCapacity(4)]
public struct ProductResult : IBufferElementData
{
    public ItemIndex ItemType;
    public int Count;
    public int SlotIndex;

    public ProductResult(ItemIndex itemType, int count = 1, int slotIndex = 0)
    {
        ItemType = itemType;
        Count = count;
        SlotIndex = slotIndex;
    }
}
