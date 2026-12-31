using Unity.Entities;
using Unity.Mathematics;

/// <summary>
/// 역할·목적: 채굴 속도와 미처리 누적 채굴 작업량의 영속 원본이다.
/// 부착 엔티티: BuildingIdentity=Miner인 완공 채굴기 건물이다.
/// 생성: BuildingLifecycleUtility가 설정 속도와 초기 Progress=0으로 붙인다.
/// 이용: MinerDecisionSystem(Decision)이 채굴 자격을 판단하고 MinerExecutionSystem(Execution)이 실행 가능한 틱의 작업량을 누적하여 최대 한 번 1을 차감한다.
/// 제거: 채굴 완료는 누적량 일부 소비이며 컴포넌트는 유지한다. 건물 철거/삭제 시 함께 제거한다.
/// 출력·자원 조건으로 실행이 막히면 누적량을 보존하고 초과 Progress는 1 이상 남을 수 있다.
/// </summary>
public struct MinerState : IComponentData
{
    public float MiningSpeed; // 초당 채굴 진행도 누적 계수 (예: 1.0f -> 1초에 1회 채굴 완료)
    // 한 번에 처리할 수 없는 고속 채굴 잔량에서도 1회 차감이 사라지지 않도록 누적한다.
    public double Progress;    // 미처리 누적 작업량. 출력/자원 조건으로 실행이 막히면 기존 값을 유지한다.
    internal double WorkRemainder; // 현재 작업에 속한 미반영 소수분. 작업을 초기화할 때 함께 지운다.

    public MinerState(float miningSpeed, float progress = 0.0f)
    {
        MiningSpeed = miningSpeed;
        Progress = progress;
        WorkRemainder = 0d;
    }
}

/// <summary>
/// BuildingLifecycleUtility가 완공과 저장 복원 시 건물 정의에서 복사해 광종 제한이 있는 채굴기에만 붙인다.
/// 배치 검사는 정의를, MinerWorkPreparationSystem과 건물 정보는 부착된 허용 목록을 읽는다.
/// 컴포넌트가 없을 때 쓰는 기본값(빈 마스크)은 모든 광종을 허용한다. 잔량은 탐색할 때마다 확인한다.
/// 허용 목록은 건물과 함께 제거하며 별도로 저장하지 않는다.
/// </summary>
public struct MiningResourceFilter : IComponentData
{
    public ItemMask Items;
    public bool IsRestricted => !Items.IsEmpty;

    public bool Allows(ItemIndex type) => !IsRestricted || Items.IsSet(type.Value);

    public bool CanMine(in ResourceNode node) =>
        !node.IsFluidSource && node.Amount > 0 && node.ResourceType != ItemIndex.None && Allows(node.ResourceType);
}
