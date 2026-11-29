using Unity.Entities;

/// <summary>
/// 역할·목적: 건물 단계 마지막에서 물류·생산·실물/건물 수명주기·완공의 구조 변경을 확정한다.
/// 입력·생성자: 건물 Decision/Execution/StateApply가 같은 종료 경계에 기록한 ECB와 Producer Job이다.
/// 출력·이용: Job 완료 뒤 생성·삭제·태그 변경을 재생한다. 이어지는 드론 단계가 최신 Owner·버퍼·생존 상태를 읽는다.
/// 정리·가시화: 새 실물/연결 자식의 장면 소유권을 해제하고 ECB를 해제한다. 공간 인덱스는 Synchronization까지 유지한다.
/// 유체: ECB 재생과 장면 소유권 분리 뒤 확정된 설비로 연결과 공동 잔량을 정산한다. 다음 틱 이송과 전력 준비의 입력이다.
/// </summary>
[UpdateInGroup(typeof(BuildingSimulationGroup), OrderLast = true)]
public partial class EndBuildingEntityCommandBufferSystem : RuntimePrefabEntityCommandBufferSystem
{
    private EntityQuery _fluidConfigQuery;

    protected override void OnCreate()
    {
        base.OnCreate();
        _fluidConfigQuery = GetEntityQuery(ComponentType.ReadOnly<FluidConfig>());
    }

    protected override void OnUpdate()
    {
        base.OnUpdate();
        FluidNetworkPublication.Publish(EntityManager, _fluidConfigQuery);
    }
}
