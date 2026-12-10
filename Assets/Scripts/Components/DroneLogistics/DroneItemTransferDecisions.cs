using Unity.Entities;

/// <summary>
/// 역할·목적: 행동 요청의 실행 자격과 물류 반영 전 입력으로 산정한 수량·공간 상한을 전달하는 한 틱 파생 계획이다.
/// 부착 엔티티: DroneActionReadyRequest가 있는 행동 요청 엔티티다. 실물·재고·예약의 원본을 대체하지 않는다.
/// 생성: DroneActionRequestUtility가 외부 또는 자동 요청 접수 때 기본 상태로 붙이며 Decision의 DroneItemTransferDecisionSystem이 CanExecute를 작성한다.
/// 이용: Execution의 DroneItemTransferExecutionSystem이 Prepared와 수량 상한을 준비하고 StateApply의 DroneTaskLifecycleApplySystem이 현재 원본 재검사 후 적용한다.
/// 제거: Lifecycle이 요청 처리 후 EndSimulation에 컴포넌트 제거를 기록한다. 건물 종료 재고·공간은 포함하고 드론 단계 신규 수집·보관 여유는 계획에 더하지 않는다.
/// </summary>
public struct DroneItemTransferDecision : IComponentData
{
    public bool CanExecute;
    public bool Prepared;
    public int WantedQuantity;
    public int MaximumQuantity;
    public int InputQuantityLimit;
    public bool UsesReservedSlots;
}

/// <summary>수집 후보의 출발 슬롯과 수량. 월드 회수 요청에는 선택한 실물 Entity를 담는다.</summary>
[InternalBufferCapacity(0)]
public struct DroneItemTransferItemDecisionElement : IBufferElementData
{
    public Entity ItemEntity;
    public int SlotIndex;
    public int Quantity;
}

/// <summary>
/// 역할·목적: 건물 종료 시점의 점유와 예약을 반영해 해당 수행자가 사용할 수 있는 슬롯별 공간을 고정한다.
/// 부착 엔티티: DroneActionReadyRequest와 DroneItemTransferDecision이 있는 행동 요청 엔티티의 버퍼다.
/// 생성: DroneActionRequestUtility가 외부 또는 자동 요청 접수 때 빈 버퍼를 붙이고 Execution의 DroneItemTransferExecutionSystem이 슬롯 입력을 복사한다.
/// 이용: StateApply는 일반 여유를 모든 요청이 공유하고, 예약분은 소유자별로 나눠 실제 성공분만 소비한다.
/// 제거: Lifecycle이 요청 처리 후 EndSimulation에 버퍼 제거를 기록한다.
/// 같은 틱 출고로 생긴 여유를 더하지 않는 파생 입력이며 영속 보관 공간 예약이 아니다.
/// </summary>
[InternalBufferCapacity(0)]
public struct DroneItemTransferSlotDecisionElement : IBufferElementData
{
    public int SlotIndex;
    public int AvailableQuantity;
}

/// <summary>드론 단계 시작의 출고 가능량. 이번 단계 납품량은 여기에 더하지 않는다.</summary>
[InternalBufferCapacity(0)]
public struct DroneInventoryWithdrawalElement : IBufferElementData
{
    public Entity Owner;
    public bool Product;
    public int SlotIndex;
    public ItemTypeEnum ItemType;
    public int Remaining;
}
