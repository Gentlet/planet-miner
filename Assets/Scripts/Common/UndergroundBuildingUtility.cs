using Unity.Entities;
using Unity.Mathematics;

internal static class UndergroundBuildingUtility
{
    // 입구에서 출구를 향한 선분을 양 끝에서 같은 방향으로 읽는다.
    public static bool TryGetSegment(EntityManager manager, in UndergroundEndpoint endpoint, int2 origin,
        out UndergroundSegment segment)
    {
        segment = default;
        if (!manager.HasComponent<GridPosition>(endpoint.Partner))
        {
            return false;
        }
        int2 partner = manager.GetComponentData<GridPosition>(endpoint.Partner).Value;
        segment = endpoint.IsEntrance ? new UndergroundSegment(origin, partner) : new UndergroundSegment(partner, origin);
        return segment.IsStraight;
    }

    // 공사 완료와 복원은 양 끝의 참조를 함께 구성한다. 지하벨트의 화물 버퍼는 입구에만 둔다.
    public static void Attach(EntityCommandBuffer ecb, Entity entrance, Entity exit, UndergroundTransportConfig config)
    {
        ecb.AddComponent(entrance, new UndergroundEndpoint { IsEntrance = true, Partner = exit, Transport = config });
        ecb.AddComponent(exit, new UndergroundEndpoint { Partner = entrance, Transport = config });
        if (config.Kind != UndergroundTransportKind.Belt) return;
        float surfaceSpeed = math.min(config.Speed, GameConstants.MaxBeltSpeed);
        ecb.AddComponent(entrance, new BeltComponent(surfaceSpeed, UndergroundBeltPort.Entrance));
        ecb.AddComponent(exit, new BeltComponent(surfaceSpeed, UndergroundBeltPort.Exit));
        ecb.AddBuffer<UndergroundBeltCargo>(entrance);
        ecb.AddComponent<UndergroundBeltDecision>(entrance);
    }
}
