using Unity.Entities;
using Unity.Mathematics;

/// <summary>수원 좌표 원본. 청크 Tracker의 버퍼에 EndCommand에서 추가하고 저장 복원에서도 같은 버퍼를 채운다.</summary>
public struct WaterSourceElement : IBufferElementData
{
    public int2 Cell;

    public static bool Contains(in DynamicBuffer<WaterSourceElement> sources, int2 cell)
    {
        if (!sources.IsCreated)
            return false;

        for (int i = 0; i < sources.Length; i++)
        {
            if (math.all(sources[i].Cell == cell))
                return true;
        }
        return false;
    }
}

/// <summary>이번 Command에 선택한 수원 셀. 생성 시스템이 매 호출 초기화하며 일반 건설 충돌에만 사용한다. 실제 공개는 EndCommand다.</summary>
public struct WaterSourcePendingElement : IBufferElementData
{
    public int2 Cell;
}
