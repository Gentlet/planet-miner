using Unity.Entities;

// 망은 이 틱 동안 구성원 건물로 찾는다. 재고 버퍼는 양수 유체 ID와 입출력 방향으로 구분한다.
internal readonly struct FluidTransferEndpoint
{
    public readonly Entity Building;
    public readonly int FluidId;
    public readonly FluidInventoryMode Mode;

    public bool IsNetwork => FluidId == 0;

    public FluidTransferEndpoint(Entity building, int fluidId = 0, FluidInventoryMode mode = default)
    {
        Building = building;
        FluidId = fluidId;
        Mode = mode;
    }
}

// 다음 버퍼는 유체 설정 엔티티에 붙는다. 각 작성자가 이번 틱 내용을 초기화하며 저장에는 포함하지 않는다.
// Decision이 공개한 수량은 Reservation의 한도를 정한다. 이후 재고가 변해도 이 한도는 늘어나지 않는다.
[InternalBufferCapacity(0)]
internal struct FluidTransferEndpointSnapshotElement : IBufferElementData
{
    public FluidTransferEndpoint Endpoint;
    public int FluidId;
    public double Amount;
    public double Capacity;
}

// Decision → Reservation. 양쪽 인덱스는 이번 틱의 FluidTransferEndpointSnapshotElement를 가리킨다.
[InternalBufferCapacity(0)]
internal struct FluidTransferCandidateElement : IBufferElementData
{
    public int SourceIndex;
    public int TargetIndex;
    public ulong ConnectionOrder;
    public double Limit;
    public double CompleteInputAt;
}

// Reservation → Execution. 재고가 그대로면 예약의 전후 수량을 그대로 쓰고, 달라지면 차감/증가 한도를 적용한다.
[InternalBufferCapacity(0)]
internal struct FluidTransferReservationElement : IBufferElementData
{
    public int SourceIndex;
    public int TargetIndex;
    public double Debit;
    public double Credit;
    public double CompleteInputAt;
    public double SourceBefore;
    public double TargetBefore;
    public double SourceAfter;
    public double TargetAfter;
}

// Execution → StateApply. 같은 Group은 재고를 공유하므로 함께 확인한 뒤 최종값을 반영한다.
[InternalBufferCapacity(0)]
internal struct FluidTransferApplyPlanElement : IBufferElementData
{
    public FluidTransferEndpoint Endpoint;
    public int Group;
    public int BeforeFluidId;
    public int AfterFluidId;
    public double BeforeAmount;
    public double AfterAmount;
}

// 취수 생산 Decision이 확정한 공간 기준의 최대 주기 수다. 생산 Execution이 완료 주기를 계산할 때 사용한다.
[InternalBufferCapacity(0)]
internal struct WaterIntakeProductionDecisionElement : IBufferElementData
{
    public Entity Building;
    public double MaximumCycles;
}

// Execution이 확정한 주기 수를 StateApply가 이송 후 잔량에 반영한다. 새 생산분은 다음 틱부터 출고한다.
[InternalBufferCapacity(0)]
internal struct WaterIntakeProductionResult : IBufferElementData
{
    public Entity Building;
    public int FluidId;
    public double CompletedCycles;
    public double ElapsedSeconds;
}
