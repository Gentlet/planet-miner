using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;

internal static class UndergroundPlacementUtility
{
    public static List<UndergroundSegment> ReadSegments(EntityManager manager, List<UndergroundSegment> accepted)
    {
        var segments = accepted == null ? new List<UndergroundSegment>() : new List<UndergroundSegment>(accepted);
        using var query = new EntityQueryBuilder(Allocator.Temp).WithAll<UndergroundEndpoint, GridPosition>()
            .WithOptions(EntityQueryOptions.IncludeDisabledEntities).Build(manager);
        using var ends = query.ToEntityArray(Allocator.Temp);
        foreach (var entity in ends)
        {
            var end = manager.GetComponentData<UndergroundEndpoint>(entity);
            if (end.IsEntrance)
                segments.Add(new UndergroundSegment(manager.GetComponentData<GridPosition>(entity).Value,
                    manager.GetComponentData<GridPosition>(end.Partner).Value));
        }
        return segments;
    }

    public static bool TryGetSegment(NativeArray<PlacementCandidate> candidates, int index, UndergroundTransportConfig config,
        PlacementFlags flags, out UndergroundSegment segment)
    {
        segment = default;
        var end = candidates[index];
        int other = end.PartnerIndexPlusOne - 1;
        if ((flags & PlacementFlags.AllowPartialPlacement) != 0 || (uint)other >= (uint)candidates.Length || other == index)
            return false;
        var mate = candidates[other];
        if (mate.BuildingId != end.BuildingId || mate.PartnerIndexPlusOne != index + 1 || mate.IsEntrance == end.IsEntrance)
            return false;
        segment = end.IsEntrance ? new UndergroundSegment(end.OriginPosition, mate.OriginPosition)
            : new UndergroundSegment(mate.OriginPosition, end.OriginPosition);
        return segment.IsStraight && segment.Distance - 1 <= config.MaximumGap && end.Direction == segment.Direction;
    }

    public static bool TryClaimSegment(List<UndergroundSegment> segments, UndergroundSegment segment)
    {
        foreach (var existing in segments)
            if (segment.Overlaps(existing)) return false;
        segments.Add(segment);
        return true;
    }
}
