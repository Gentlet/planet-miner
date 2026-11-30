using Unity.Entities;

/// <summary>
/// 현장 밖에서도 자동 회수가 필요한 월드 아이템의 회수 사유를 보관한다.
/// 건설 취소로 반환한 자재는 EndCommand에서, 드론이 방출한 화물은 EndSimulation에서 이 표시와 함께 생성한다.
/// DroneTaskDecisionSystem이 표시를 읽어 실물별 회수 작업을 만든다. 회수에 성공하면 실물과 함께 제거된다.
/// </summary>
public struct DroneRecoveryPending : IComponentData
{
    // 사유가 비어 있는 기존 표시는 DroneDrop으로 해석한다.
    public DroneRecoveryReasonEnum Reason;
}
