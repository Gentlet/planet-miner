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
}

/// <summary>완공 건물의 유체 역할. 공통 건물 생성이 설정을 복사하고 연결 계산과 이송이 읽는다.</summary>
public struct FluidBuilding : IComponentData
{
    public BuildingFluidConfig Config;
}

/// <summary>회전 전 외곽 칸의 한 면에 허용할 유체와 방향. 원점과 방향은 건물의 배치 상태에서 읽는다.</summary>
internal readonly struct BuildingFluidPort
{
    internal readonly int FluidId;
    internal readonly FluidInventoryMode Mode;
    private readonly byte _x;
    private readonly byte _y;
    private readonly byte _face;
    internal int2 Cell => new int2(_x, _y);
    internal DirectionEnum Face => (DirectionEnum)_face;

    internal BuildingFluidPort(int2 cell, DirectionEnum face, FluidInventoryMode mode, int fluidId)
    {
        _x = checked((byte)cell.x);
        _y = checked((byte)cell.y);
        _face = checked((byte)face);
        Mode = mode;
        FluidId = fluidId;
    }

    internal bool IsOuterFace(int2 size) => _x < size.x && _y < size.y && (Face switch
    {
        DirectionEnum.Up => _y == size.y - 1,
        DirectionEnum.Right => _x == size.x - 1,
        DirectionEnum.Down => _y == 0,
        DirectionEnum.Left => _x == 0,
        _ => false
    });

    // 회전한 점유 사각형의 좌하단이 항상 GridPosition이다.
    internal (int2 Cell, DirectionEnum Face) WorldFace(int2 origin, int2 size, DirectionEnum direction)
    {
        int2 offset = direction switch
        {
            DirectionEnum.Right => new int2(_y, size.x - 1 - _x),
            DirectionEnum.Down => size - 1 - Cell,
            DirectionEnum.Left => new int2(size.y - 1 - _y, _x),
            _ => Cell
        };
        return (origin + offset, RoutingDirectionUtility.RotateQuarterTurns(Face, (int)direction));
    }
}

/// <summary>설정에 지정한 건물에만 공통 생성/복원이 부착한다. EndBuilding의 접속 계산과 정보 화면에서 읽는다.</summary>
internal struct BuildingFluidPorts : IComponentData
{
    internal FixedList128Bytes<BuildingFluidPort> Entries;

    internal readonly bool Allows(int fluidId, FluidInventoryMode mode)
    {
        foreach (var port in Entries)
            if (port.FluidId == fluidId && port.Mode == mode) return true;
        return false;
    }

    internal readonly bool SupportsRole(FluidBuildingRole role, int producedFluidId)
    {
        if (Entries.Length == 0 || role == FluidBuildingRole.Crafter) return true;
        if (role == FluidBuildingRole.WaterIntake)
        {
            foreach (var port in Entries)
                if (port.Mode != FluidInventoryMode.Output || port.FluidId != producedFluidId) return false;
            return true;
        }
        if (role != FluidBuildingRole.Pump || Entries.Length != 2 || Entries[0].FluidId != Entries[1].FluidId)
            return false;

        // 펌프의 회전 전 이송 축은 남쪽에서 북쪽이다. 필터는 이송 축을 재정의하지 않는다.
        foreach (var port in Entries)
        {
            if (port.Face != (port.Mode == FluidInventoryMode.Input ? DirectionEnum.Down : DirectionEnum.Up))
                return false;
        }
        return true;
    }
}

/// <summary>지상 파이프의 첫 연결 목표와 실제 접속 면. 완공/복원에서 초기화하고 EndBuilding에서 갱신한다.</summary>
public struct FluidPipeState : IComponentData
{
    public int PendingFluidId;
    public byte ConnectedFaces;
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
    // 연속 생산 합산용 잔차다. 이송 가능한 실물과 저장 수량은 Amount뿐이고, 잔량을 교체하면 보정을 새로 시작한다.
    internal double ProductionRoundoff;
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
