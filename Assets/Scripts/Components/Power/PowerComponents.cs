using Unity.Entities;

/// <summary>전신주·주 시설 가상 전신주의 참가 태그. 식별자는 Entity, 설치 순서는 PlacementStamp다.</summary>
public struct PowerPole : IComponentData { }

/// <summary>이번 틱의 발전 가용량이 양수이면 활성화된다. 발전 능력은 건물 ID로 조회한다.</summary>
public struct PowerGenerator : IComponentData, IEnableableComponent { }

/// <summary>소비 역할. 활성은 이번 틱 양수 요청이며 공급 부족으로 비활성화하지 않는다.</summary>
public struct PowerConsumer : IComponentData, IEnableableComponent { }

/// <summary>전신주와 별도 Entity인 전력망 태그. 토폴로지가 생성·병합·분리·빈 망 삭제를 기록한다.</summary>
public struct PowerGrid : IComponentData { }

/// <summary>토폴로지 소유자가 게시하는 파생 연결. 생산·충전은 이 내부 연결 대신 공급 결과를 읽는다.</summary>
public struct PowerGridConnection : IComponentData
{
    public Entity PowerPole;
    public Entity Grid;
}

/// <summary>연료 종류·소비처에 독립적인 영속 에너지 잔량. 연료 처리 소유자가 관리하고 연료 실물 수량은 StorageSlotElement가 소유한다.</summary>
public struct FuelEnergyState : IComponentData
{
    // 큰 연료 단위에서 작은 공급량을 매 틱 차감할 때 잔량을 단정밀도로 반복 내림하지 않는다.
    public double RemainingEnergy;
    internal double EnergyRemainder; // 직전 배정에서 잔량에 표현할 수 없었던 차감분까지 포함한다.

    internal readonly bool Matches(in FuelEnergyState expected) => RemainingEnergy == expected.RemainingEnergy &&
        EnergyRemainder == expected.EnergyRemainder && ActiveFuelCapacity == expected.ActiveFuelCapacity;

    // Execution이 새 연료를 변환한 뒤 갱신한다. HUD가 마지막 연료 한 개의 기준 에너지로 사용한다.
    public float ActiveFuelCapacity;
}

internal enum WorkPowerPreparationStateEnum : byte
{
    Unprepared,
    Idle,
    Requested
}

/// <summary>작업 건물의 이번 틱 전력 외 자격이다. 틱 시작에 지우고 각 작업의 준비 결과만 기록한다.</summary>
internal struct WorkPowerPreparation : IComponentData
{
    public WorkPowerPreparationStateEnum State;

    public static WorkPowerPreparation FromEligibility(bool prepared, bool canWork)
    {
        if (!prepared)
        {
            return default;
        }
        return new WorkPowerPreparation
        {
            State = canWork ? WorkPowerPreparationStateEnum.Requested : WorkPowerPreparationStateEnum.Idle
        };
    }
}

/// <summary>Preparation이 초기화/작성한다. 활성은 수요 준비 완료이며 수요 0도 준비 완료다.</summary>
public struct PowerDemand : IComponentData, IEnableableComponent
{
    public float RequestedEnergy;
    // 작업 요청에만 정격을 함께 넘긴다. 충전 수요는 정격 대신 실제 요청 에너지를 사용한다.
    internal float RequestedWorkPower;
}

/// <summary>Power에서 소비로 확정한 이번 틱 에너지. 후속 작업이 실행되지 않아도 환급하지 않는다.</summary>
public struct PowerSupplyResult : IComponentData
{
    public float SupplyRatio;
    public float AllocatedEnergy;
    // 조건부 행동의 착수 전용 비율이다. 작업 시간과 충전량은 실제 배정에서만 계산한다.
    public float StartSupplyRatio;

    public readonly bool MeetsStartPower(float minimumPowerRatio) =>
        AllocatedEnergy > 0f && SupplyRatio > 0f && StartSupplyRatio >= minimumPowerRatio;
}

/// <summary>Decision의 가용량과 Reservation의 확정 소비 계획. 활성은 준비 완료이며 정상 0도 준비 완료다.</summary>
public struct PowerGeneratorSupplyPlan : IComponentData, IEnableableComponent
{
    public float AvailableEnergy;
    public float AllocatedEnergy;
    // 가용량이 정격에 도달하면 착수 계산용 정격을 전달한다. 연료가 부족하면 0이다.
    internal float AvailableRatedPower;
    // Reservation이 잔량, 미반영분과 기준 용량을 함께 계획한다. Execution에서 대조한 뒤 한 번만 교체한다.
    public FuelEnergyState ExpectedFuel;
    public FuelEnergyState PlannedFuel;
}


/// <summary>
/// 소비자별 미게시 공급 예산이다. 예산 예약 진입 시 이전 값을 지우고 비활성화한다.
/// 검증 후 배정한 값은 공급량이 0이어도 활성이다.
/// Execution이 준비된 값을 PowerSupplyResult에 게시한다. 망 집계/연결 원본을 복제하지 않는다.
/// </summary>
public struct PowerSupplyReservation : IComponentData, IEnableableComponent
{
    public float SupplyRatio;
    public float AllocatedEnergy;
    public float StartSupplyRatio;
}


/// <summary>Reservation이 작성하는 이번 틱 슬롯별 연료 계획. Execution이 전체 검증 후 차감한다.</summary>
[InternalBufferCapacity(0)]
public struct PowerFuelSpend : IBufferElementData
{
    public int Slot;
    public ItemIndex ItemType;
    public int Quantity;
}
