using Unity.Entities;
using Unity.Mathematics;

/// <summary>초기화가 한 번 검증/게시하는 이동 상수다. 실제 충전량은 후속 전력/충전 소유자가 전달한다.</summary>
public struct DroneMovementConfig : IComponentData
{
    public float Speed;
    public float EmergencySpeed;
    public float EnergyPerDistance;
}

public enum DroneFlightPurposeEnum : byte
{
    None,
    Task,
    ChargingStop,
    EmergencyReturn,
    WaitingForCharge,
    WaitingForStation,
    AwaitingAction,
    NormalReturn,
    StationRelocation,
    Count
}

public enum DroneMovementFailureEnum : byte
{
    None,
    InvalidGoal,
    EnergyUnavailable,
    Count
}

/// <summary>이동 Execution이 유지하는 충전 경유/귀환 목적지다. 작업 상태/위치/배터리를 복제하지 않는다.</summary>
public struct DroneMovementState : IComponentData
{
    public Entity ChargingStation;
    public Entity ReturnStation;
    // 정상 귀환은 다음 작업으로 전환할 수 있다. 비상 귀환/작업 충전 경유는 기존 배차 차단을 유지한다.
    public bool IsNormalReturn;
    // 같은 이동 구간에서 float 위치에 아직 반영하지 못한 거리다.
    public double PendingDistance;
    // 귀환은 ReturnStation과 IsNormalReturn으로, 작업/충전 경유/이관은 배정과 목적지로 구간을 구분한다.
    public DroneFlightLeg PendingLeg;
}

public struct DroneFlightLeg
{
    public DroneFlightPurposeEnum Purpose;
    public float2 Target;
    public Entity Station;
    public Entity Assignment;
    public uint AssignmentRevision;
    public DroneActionKindEnum Action;
    public Entity RelocationDestination;

    public DroneFlightLeg(in DroneMovementDecision decision)
    {
        Purpose = decision.Purpose;
        Target = decision.Target;
        Station = decision.Station;
        Assignment = decision.Assignment;
        AssignmentRevision = decision.AssignmentRevision;
        Action = decision.Action;
        RelocationDestination = decision.RelocationDestination;
    }

    public bool Matches(in DroneMovementDecision decision)
    {
        return Purpose == decision.Purpose && math.all(Target == decision.Target) && Station == decision.Station &&
            Assignment == decision.Assignment && AssignmentRevision == decision.AssignmentRevision &&
            Action == decision.Action && RelocationDestination == decision.RelocationDestination;
    }
}

/// <summary>일반 Flight와 재배치 Decision이 대상별로 나눠 쓰는 이동 의도다. Execution은 충전/실물 성공을 만들지 않는다.</summary>
public struct DroneMovementDecision : IComponentData
{
    public bool Ready;
    public DroneFlightPurposeEnum Purpose;
    public float2 Target;
    public double RequiredChargeAtTarget;
    public bool IsConstructionFlight;
    public Entity Station;
    // 이관 이동을 계획한 최종 수납처. 같은 틱 Reservation이 목적지를 교체하면 이전 구간을 실행하지 않는다.
    public Entity RelocationDestination;
    public Entity Assignment;
    public uint AssignmentRevision;
    public DroneActionKindEnum Action;
    public DroneMovementFailureEnum Failure;
    public bool ClearFailure;
}

/// <summary>Execution의 도착/중단 결과다. 중단은 기존 Lifecycle이 확인할 때까지 같은 배정 버전으로 유지한다.</summary>
public struct DroneMovementResult : IComponentData
{
    public Entity Assignment;
    public uint AssignmentRevision;
    public DroneActionKindEnum Action;
    public bool Arrived;
    public DroneMovementFailureEnum Failure;
}

/// <summary>이번 틱의 경로 판단이다. Task Execution은 Retain 대상의 Result만 EndSimulation에 공개한다.</summary>
public struct DroneRouteEvaluationDecision : IComponentData
{
    public bool Ready;
    public DroneRouteEvaluationResult Result;
    // 미정박 재배정 수행자가 이 목적지로 가려면 현재 위치에서 먼저 정박해야 한다. 같은 틱 후보 비교에만 쓴다.
    public bool NeedsDockAtOrigin;
}
