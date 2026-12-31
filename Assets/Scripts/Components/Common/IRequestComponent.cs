using Unity.Entities;

/// <summary>
/// 역할·목적: 명시적 소비 경계를 가진 일회성 요청 타입을 구분하는 인터페이스다. 프레임 Decision과 구분한다.
/// 부착 엔티티: 인터페이스 자체를 붙이지 않으며 이를 구현한 요청 컴포넌트가 독립 요청 또는 대상 엔티티에 붙는다.
/// 생성·이용: 각 Producer와 Command/StateApply Consumer가 구체 요청의 계약대로 작성·소비한다. 인터페이스 자체가 자동 처리하지 않는다.
/// 제거: 구체 타입에 따라 엔티티 삭제·컴포넌트 제거·enable 비활성화를 수행한다. 준비 대기·공개 결과는 각 타입의 수명 규칙을 따른다.
/// </summary>
public interface IRequestComponent : IComponentData
{
}

/// <summary>
/// 역할/목적: 기존 대상에 미리 준비하고 활성 상태로 발행하는 요청을 구분한다.
/// DestroyItemRequest는 월드 실물에 비활성으로 부착한다. 입고와 지하 진입은 활성화 후
/// ItemLifecycleApplySystem이 EndBuilding ECB에 삭제를 기록한다. 드론 회수는 표식을 켜고
/// DroneTaskLifecycleApplySystem이 EndSimulation ECB에 직접 삭제를 기록한다.
/// 별도 엔티티에 붙는 SpawnItemRequest는 요청 처리 후 해당 요청 엔티티를 EndBuilding에서 삭제한다.
/// </summary>
public interface IEnableableRequest : IRequestComponent, IEnableableComponent
{
}
