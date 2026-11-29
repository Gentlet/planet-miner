using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

public enum FluidBuildingRole : byte
{
    None,
    Pipe,
    Tank,
    Pump,
    WaterIntake,
    Crafter
}

public enum FluidInventoryMode : byte
{
    Input,
    Output
}

/// <summary>건물의 유체 역할과 이송 한도. 실제 접속은 완공 건물의 점유 칸에서 계산한다.</summary>
public struct BuildingFluidConfig
{
    public FluidBuildingRole Role;
    public double NetworkCapacity;
    public double InputPerSecond;
    public double OutputPerSecond;
    public double OutputCapacity;
    public double MaximumTransferPerSecond;
    public int ProducedFluidId;
    public double CycleSeconds;
    public double AmountPerCycle;

    public bool CanRotate => Role is FluidBuildingRole.Pump or FluidBuildingRole.Tank or FluidBuildingRole.Crafter;
}

/// <summary>완공 건물의 유체 역할. 공통 건물 생성이 설정을 복사하고 연결 계산과 이송이 읽는다.</summary>
public struct FluidBuilding : IComponentData
{
    public BuildingFluidConfig Config;
}

/// <summary>공사에서 완공으로 전달하는 파이프 면 설정. 저장 복원이 함께 게시하고 EndBuilding이 이웃의 실제 연결을 계산한다.</summary>
public struct FluidPipeConnections : IComponentData
{
    public bool UseManualFaces;
    public byte OpenFaces;
}

/// <summary>취수 생산 진행도. WaterIntakeProductionApplySystem이 이송 뒤 갱신하며 저장/복원으로 보존한다.</summary>
public struct WaterIntakeState : IComponentData
{
    public double ElapsedSeconds;
}

/// <summary>건물 소유 유체 재고. 이송 Apply가 입출고를, WaterIntakeProductionApplySystem이 물 생산분을 기록한다. 제작 Execution은 재료를 소비하고 ItemLifecycleApplySystem은 생산분을 넣는다. 레시피 Command는 레시피가 바뀌면 비운다.</summary>
public struct FluidInventoryElement : IBufferElementData
{
    public int FluidId;
    public FluidInventoryMode Mode;
    public double Amount;
}

/// <summary>제작 Execution이 승인된 완성 수량을 기록하고 생산 결과 Apply가 아이템과 함께 소비한다.</summary>
public struct FluidProductionResult : IComponentData
{
    public FixedList128Bytes<FluidRecipeAmount> Amounts;
}

public struct FluidRecipeAmount
{
    public int FluidId;
    public double Amount;
}
