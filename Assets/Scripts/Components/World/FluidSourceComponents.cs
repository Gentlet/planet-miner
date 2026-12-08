using Unity.Entities;
using Unity.Mathematics;

/// <summary>유체원의 좌표와 유체 ID 원본. 청크 Tracker의 EndCommand 공개와 저장 복원이 같은 버퍼에 기록한다.</summary>
public struct FluidSourceElement : IBufferElementData
{
    public int2 Cell;
    public int FluidId;

    public static bool TryGetFluidId(in DynamicBuffer<FluidSourceElement> sources, int2 cell, out int fluidId)
    {
        fluidId = 0;
        if (!sources.IsCreated)
        {
            return false;
        }

        for (int i = 0; i < sources.Length; i++)
        {
            if (math.all(sources[i].Cell == cell))
            {
                fluidId = sources[i].FluidId;
                return true;
            }
        }
        return false;
    }
}

/// <summary>이번 Command에 선택한 유체원 셀. 생성 시스템이 매 호출 초기화하며 일반 건설 충돌에만 사용한다. 실제 공개는 EndCommand다.</summary>
public struct FluidSourcePendingElement : IBufferElementData
{
    public int2 Cell;
}
