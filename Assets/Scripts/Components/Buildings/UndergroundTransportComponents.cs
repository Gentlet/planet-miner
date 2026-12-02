using Unity.Entities;
using Unity.Mathematics;

public enum UndergroundBeltPort : byte { None, Entrance, Exit }

public enum UndergroundTransportKind : byte { None, Belt, Pipe }

public struct UndergroundTransportConfig
{
    public UndergroundTransportKind Kind;
    public int MaximumGap;
    public float Speed;
}

// 두 현장이 함께 완공될 때 상대 참조도 새 완공 건물로 함께 교체한다.
public struct UndergroundEndpoint : IComponentData
{
    public Entity Partner;
    public bool IsEntrance;
    public UndergroundTransportConfig Transport;
}

// 입구가 도착 순서와 품목을 소유한다. Distance는 입구 중심부터 이동한 칸 수다.
public struct UndergroundBeltCargo : IBufferElementData
{
    public ItemTypeEnum Type;
    public double Distance;
}

public struct UndergroundBeltDecision : IComponentData
{
    public Entity Incoming;
    public bool Release;
    public bool RecoverAtEntrance;
    public double Travel;
    public double HeadLimit;
}

public readonly struct UndergroundSegment
{
    public readonly int2 Start;
    public readonly int2 End;
    public UndergroundSegment(int2 start, int2 end) { Start = start; End = end; }

    public long Distance => System.Math.Abs((long)End.x - Start.x) + System.Math.Abs((long)End.y - Start.y);
    public static double CapacityPerEndpoint(double perCell, long distance) => perCell * ((distance + 1) * 0.5d);

    public bool IsStraight => (Start.x == End.x) != (Start.y == End.y);
    public DirectionEnum Direction => End.x > Start.x ? DirectionEnum.Right : End.x < Start.x ? DirectionEnum.Left :
        End.y > Start.y ? DirectionEnum.Up : DirectionEnum.Down;

    // 같은 축의 점유 구간만 경합하며 수직으로 교차하는 통로는 따로 연결한다.
    public bool Overlaps(UndergroundSegment other)
    {
        bool horizontal = Start.y == End.y;
        if (horizontal != (other.Start.y == other.End.y) ||
            (horizontal ? Start.y != other.Start.y : Start.x != other.Start.x)) return false;
        int a = horizontal ? Start.x : Start.y;
        int b = horizontal ? End.x : End.y;
        int c = horizontal ? other.Start.x : other.Start.y;
        int d = horizontal ? other.End.x : other.End.y;
        return math.max(math.min(a,b), math.min(c,d)) <= math.min(math.max(a,b), math.max(c,d));
    }
}
