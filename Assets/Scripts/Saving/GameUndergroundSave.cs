using System;
using System.Collections.Generic;
using System.IO;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

internal sealed class SavedUndergroundPair
{
    public string Entrance;
    public string Exit;
    public List<SavedUndergroundCargo> Cargo = new();
}

internal struct SavedUndergroundCargo
{
    public int ItemId;
    public double Distance;
}

internal static class GameUndergroundSave
{
    internal static void Transfer(GameSnapshotArchive archive, ref GameWorldSnapshot snapshot)
    {
        archive.List(ref snapshot.Underground, (GameSnapshotArchive data, ref SavedUndergroundPair pair) =>
            data.Record(ref pair, (GameSnapshotArchive fields, ref SavedUndergroundPair row) =>
            {
                fields.Value(ref row.Entrance);
                fields.Value(ref row.Exit);
                fields.List(ref row.Cargo, (GameSnapshotArchive itemFields, ref SavedUndergroundCargo item) =>
                {
                    itemFields.ContentId(ref item.ItemId, ContentKindEnum.Item);
                    itemFields.Value(ref item.Distance);
                });
            }));
    }

    internal static List<SavedUndergroundPair> Capture(EntityManager manager, Dictionary<Entity, string> ids,
        DynamicBuffer<ItemConfigElement> items)
    {
        var pairs = new List<SavedUndergroundPair>();
        foreach (var building in ids)
        {
            if (!manager.HasComponent<UndergroundEndpoint>(building.Key)) continue;
            var end = manager.GetComponentData<UndergroundEndpoint>(building.Key);
            if (!ids.TryGetValue(end.Partner, out string other) || !manager.HasComponent<UndergroundEndpoint>(end.Partner))
                throw new InvalidDataException("연결 상대가 없는 지하 설비입니다.");
            var mate = manager.GetComponentData<UndergroundEndpoint>(end.Partner);
            if (mate.Partner != building.Key || mate.IsEntrance == end.IsEntrance)
                throw new InvalidDataException("지하 연결 관계가 일치하지 않습니다.");
            if (!end.IsEntrance) continue;
            var pair = new SavedUndergroundPair { Entrance = building.Value, Exit = other };
            if (manager.HasBuffer<UndergroundBeltCargo>(building.Key))
                foreach (var item in manager.GetBuffer<UndergroundBeltCargo>(building.Key, true))
                    pair.Cargo.Add(new SavedUndergroundCargo { ItemId = GameWorldCapture.ReadItemId(items, item.Type), Distance = item.Distance });
            pairs.Add(pair);
        }
        return pairs;
    }

    internal static DirectionEnum CapturePipeDirection(EntityManager manager, Entity entity, int2 origin)
    {
        if (!manager.HasComponent<UndergroundEndpoint>(entity))
        {
            throw new InvalidDataException("저장할 지하파이프에 연결 관계가 없습니다.");
        }
        var endpoint = manager.GetComponentData<UndergroundEndpoint>(entity);
        if (!UndergroundBuildingUtility.TryGetSegment(manager, endpoint, origin, out var segment))
        {
            throw new InvalidDataException("저장할 지하파이프 경로가 유효하지 않습니다.");
        }
        return segment.Direction;
    }

    internal static void Restore(EntityManager manager, GameWorldSnapshot snapshot, Dictionary<string, Entity> ids,
        IReadOnlyDictionary<int, ItemIndex> itemTypes)
    {
        using var query = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        var configs = manager.GetBuffer<BuildingConfigElement>(query.GetSingletonEntity(), true);
        var savedDirections = new Dictionary<string, DirectionEnum>();
        if (snapshot.Underground.Count != 0)
        {
            foreach (var building in snapshot.Buildings)
            {
                savedDirections.Add(building.Id, building.Direction);
            }
            foreach (var site in snapshot.ConstructionSites)
            {
                savedDirections.Add(site.Id, site.Direction);
            }
        }
        using var commands = new EntityCommandBuffer(Allocator.Temp);
        var endpoints = new HashSet<Entity>();
        var segments = new List<UndergroundSegment>();
        foreach (var pair in snapshot.Underground)
        {
            if (pair?.Entrance == null || pair.Exit == null || !ids.TryGetValue(pair.Entrance, out Entity entrance) ||
                !ids.TryGetValue(pair.Exit, out Entity exit) || !endpoints.Add(entrance) || !endpoints.Add(exit))
                throw new InvalidDataException("지하 설비 저장 ID가 없거나 중복됩니다.");
            bool site = manager.HasComponent<ConstructionSite>(entrance);
            int id = ReadBuildingId(manager, entrance);
            if (id != ReadBuildingId(manager, exit) || site != manager.HasComponent<ConstructionSite>(exit) ||
                !BuildingConfigLookupUtility.TryGetConfig(configs, id, out var building) ||
                building.Underground.Kind == UndergroundTransportKind.None)
                throw new InvalidDataException("지하 설비의 종류 또는 공사 단계가 일치하지 않습니다.");
            var segment = new UndergroundSegment(manager.GetComponentData<GridPosition>(entrance).Value, manager.GetComponentData<GridPosition>(exit).Value);
            if (!segment.IsStraight || segment.Distance - 1 > int.MaxValue || segments.Exists(segment.Overlaps) ||
                savedDirections[pair.Entrance] != segment.Direction || savedDirections[pair.Exit] != segment.Direction)
                throw new InvalidDataException("지하 설비의 방향 또는 경로가 유효하지 않습니다.");
            segments.Add(segment);
            if (site)
            {
                commands.AddComponent(entrance, new UndergroundEndpoint { Partner = exit, IsEntrance = true, Transport = building.Underground });
                commands.AddComponent(exit, new UndergroundEndpoint { Partner = entrance, Transport = building.Underground });
            }
            else
            {
                UndergroundBuildingUtility.Attach(commands, entrance, exit, building.Underground);
                if (building.Underground.Kind == UndergroundTransportKind.Pipe)
                {
                    // 공통 건물 복원이 기록한 기본 행렬에 출구의 시각 방향만 합성한다.
                    var postTransform = manager.HasComponent<PostTransformMatrix>(exit)
                        ? manager.GetComponentData<PostTransformMatrix>(exit).Value
                        : float4x4.identity;
                    commands.AddComponent(exit, new PostTransformMatrix
                    {
                        Value = BuildingFootprintUtility.RotateVisualHalfTurn(postTransform)
                    });
                }
            }

            if (pair.Cargo.Count == 0) continue;
            if (site || building.Underground.Kind != UndergroundTransportKind.Belt)
                throw new InvalidDataException("지하벨트 이외의 설비에 운송품이 있습니다.");
            var cargo = commands.SetBuffer<UndergroundBeltCargo>(entrance);
            double previous = double.PositiveInfinity;
            foreach (var item in pair.Cargo)
            {
                if (!itemTypes.TryGetValue(item.ItemId, out var type) || !math.isfinite(item.Distance) ||
                    item.Distance < 0 || item.Distance > segment.Distance || previous - item.Distance < GameConstants.ItemSpacing - GameConstants.AlignmentEpsilon)
                    throw new InvalidDataException("지하벨트의 화물 순서 또는 이동 거리가 유효하지 않습니다.");
                cargo.Add(new UndergroundBeltCargo { Type = type, Distance = item.Distance });
                previous = item.Distance;
            }
        }
        foreach (var entry in ids)
        {
            int id = ReadBuildingId(manager, entry.Value);
            if (id != 0 && BuildingConfigLookupUtility.TryGetConfig(configs, id, out var building) &&
                building.Underground.Kind != UndergroundTransportKind.None && !endpoints.Contains(entry.Value))
                throw new InvalidDataException("짝이 누락된 지하 설비입니다.");
        }
        commands.Playback(manager);
    }

    private static int ReadBuildingId(EntityManager manager, Entity entity)
    {
        if (manager.HasComponent<ConstructionSite>(entity)) return manager.GetComponentData<ConstructionSite>(entity).TargetBuildingId;
        return manager.HasComponent<BuildingIdentity>(entity) ? manager.GetComponentData<BuildingIdentity>(entity).BuildingId : 0;
    }
}
