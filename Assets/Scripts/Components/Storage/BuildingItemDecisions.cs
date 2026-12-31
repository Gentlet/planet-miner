using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 벨트 끝 또는 자동 수집 대상 월드 아이템의 건물 입고 후보와 슬롯 예약 결과를 전달하는 enableable 판단이다.
/// 부착 엔티티: 건물이 아니라 입고를 시도하는 아이템 실물 엔티티다.
/// 생성: ItemLifecycleUtility가 비활성으로 준비하고 BuildingItemInputDecisionSystem이 초기화하고 벨트 입고를 제안한다. ReserveCollectedItemsJob은 바닥 실물과 저장 슬롯을 함께 승인한다.
/// 이용: BuildingStorageInputReservationSystem이 슬롯 경합을 중재한다. 입고에 성공하면 BuildingItemStorageApplySystem이 슬롯 수량을 늘리고 실물의 삭제 요청을 활성화한다.
/// ItemLifecycleApplySystem이 기록한 실물 삭제는 EndBuilding에서 공개된다.
/// 제거: Apply 후 즉시 비활성화하며 컴포넌트는 실물 삭제까지 유지한다. TargetSlotIndex=-1은 미배정이다.
/// </summary>
public struct BuildingItemInputDecision : IComponentData, IEnableableComponent
{
    /// <summary>
    /// 입고를 시도할 대상 건물 엔티티.
    /// </summary>
    public Entity TargetBuilding;

    /// <summary>
    /// 입고 가능 여부 (필터 통과 및 건물 내 여유 공간 존재 시 true).
    /// </summary>
    public bool CanDeposit;

    /// <summary>
    /// 배정된 창고/건물 슬롯 번호 (0 ~ SlotCount - 1).
    /// Decision의 기본값은 -1(미배정)이며, Reservation에서 경합을 중재한 뒤 슬롯을 확정한다.
    /// </summary>
    public int TargetSlotIndex;

    public BuildingItemInputDecision(Entity targetBuilding, bool canDeposit = false, int targetSlotIndex = -1)
    {
        TargetBuilding = targetBuilding;
        CanDeposit = canDeposit;
        TargetSlotIndex = targetSlotIndex;
    }
}

/// <summary>
/// 역할/목적: 보관 또는 생산 슬롯에서 이번 틱에 출고할 품목, 출발 슬롯과 대상 벨트를 전달한다.
/// 부착 엔티티: StorageSlotElement 또는 ProductSlotElement를 가진 완공 건물 엔티티다.
/// 생성: BuildingLifecycleUtility가 비활성으로 준비한다. 생산품 버퍼가 있는 건물의 출고 후보는 ProductItemOutputDecisionSystem만 작성한다.
/// 생산품과 연구 입력이 없는 보관 건물의 후보는 StorageItemOutputDecisionSystem이 작성한다. 채굴기의 별도 보관 구간은 생산품이 없을 때 사용한다.
/// 이용: BeltDestinationReservationSystem이 목적지 경합을 중재한다. BuildingItemStorageApplySystem이 출발 슬롯에서 한 개를 차감하고 대상 벨트에 새 실물 생성을 기록한다.
/// 제거: Apply에서 비활성화하며 컴포넌트는 건물 삭제까지 유지한다. 출고 수량과 새 실물은 EndBuilding에서 공개한다.
/// </summary>
public struct BuildingItemOutputDecision : IComponentData, IEnableableComponent
{
    /// <summary>
    /// 출고 가능 여부 (외향 벨트 존재 및 벨트 시작점 간격 확보 시 true).
    /// </summary>
    public bool CanOutput;

    /// <summary>
    /// 방출할 품목. 출발 버퍼 구분과 슬롯 번호는 별도 필드다.
    /// </summary>
    public ItemIndex ItemType;
    public int SourceSlotIndex;
    public bool FromProduct;
    public bool AdvancesProductCursor;

    /// <summary>
    /// 아이템이 올려질 대상 외향 벨트의 그리드 좌표.
    /// </summary>
    public int2 TargetBeltPosition;

    public BuildingItemOutputDecision(bool canOutput, ItemIndex itemType, int2 targetBeltPosition)
    {
        CanOutput = canOutput;
        ItemType = itemType;
        SourceSlotIndex = 0;
        FromProduct = false;
        AdvancesProductCursor = false;
        TargetBeltPosition = targetBeltPosition;
    }
}
