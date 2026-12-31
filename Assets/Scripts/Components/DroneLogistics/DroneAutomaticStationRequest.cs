using Unity.Entities;

/// <summary>
/// 자동 정거장 요청/결과의 소비 표식과 출고 중재 입력이다. 작업 수량을 확보하는 원본이 아니다.
/// Decision은 첫 후보를 기록하고 Lifecycle Reservation은 승인된 작업과 수량을 확정한다. 결과 소비까지 유지된다.
/// </summary>
public struct DroneAutomaticStationRequest : IComponentData
{
    public Entity DemandTask;
    public int Quantity;
}

/// <summary>
/// 같은 정박 기체 또는 보관 슬롯의 요청들이 첫 요청의 경로 평가 결과를 공유한다.
/// Decision의 수요 상한을 Activation Reservation이 줄인다. 전환 결과를 공개할 때 함께 제거한다.
/// </summary>
[InternalBufferCapacity(0)]
internal struct DroneStationActivationOption : IBufferElementData
{
    public Entity Task;
    public int Quantity;
    public int DemandLimit;
}
