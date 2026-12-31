using Unity.Entities;

public enum DroneStationOperation : byte
{
    Activate,
    Dock,
    Store,
    ActivateStored
}

/// <summary>외부 접수 API가 순번과 Decision을 함께 부착한다. 결과는 같은 요청 Entity에 EndSimulation 공개한다.</summary>
public struct DroneStationRequest : IRequestComponent
{
    public Entity Drone;
    public Entity Station;
    public DroneStationOperation Operation;
    public ulong Sequence;
    public int SourceSlotIndex;
    public Entity RelocationTask;
    public int RelocationMemberIndex;
}

public enum DroneStationRequestStatus : byte
{
    Rejected,
    Applied,
    Busy,
    NoSpace,
    Duplicate
}

public enum DroneStationIdlePlanEnum : byte
{
    None,
    Store,
    Divert,
    Count
}

public struct DroneStationDecision : IComponentData
{
    public bool Eligible;
    public bool Approved;
    // Decision이 기록하는 요청 분류 스냅샷. Reservation은 보존하고 최종 Apply가 재사용한다.
    public bool IsRelocationRequest;
    public bool IsAutomaticRequest;
    // 같은 출고 원본의 후보 목록을 보유한 요청이다. 수동 전환과 기존 배정 재개는 비어 있다.
    public Entity ActivationOptionOwner;
    // 정박 기체의 출고 수요가 소진된 경우에만 Decision에서 확인한 수납 또는 만석 우회를 사용한다.
    public DroneStationIdlePlanEnum IdlePlan;
    public bool UseIdlePlan;
    public int SlotIndex;
    public DroneStationRequestStatus Status;
}

public struct DroneStationResult : IComponentData
{
    public Entity Drone;
    public Entity Station;
    public int SlotIndex;
    public DroneStationOperation Operation;
    public DroneStationRequestStatus Status;
}

public struct DroneStationRequestSequence : IComponentData
{
    public ulong NextValue;
}
