using System.Collections.Generic;
using System.Text;
using Unity.Entities;

/// <summary>회전된 외곽 접속 면과 EndBuilding에 공개된 직전 유체망 상태를 읽는다.</summary>
internal static class BuildingFluidPortText
{
    internal static void Append(StringBuilder text, EntityManager manager, Entity building, FluidNetworkWorldState state)
    {
        if (!manager.HasComponent<BuildingFluidPorts>(building)) return;
        var origin = manager.GetComponentData<GridPosition>(building).Value;
        var size = manager.GetComponentData<BuildingFootprint>(building).Size;
        var direction = BuildingFootprintUtility.GetFootprintDirection(manager, building);
        state.ConnectionsByBuilding.TryGetValue(building, out var connections);
        foreach (var port in manager.GetComponentData<BuildingFluidPorts>(building).Entries)
        {
            var (cell, face) = port.WorldFace(origin, size, direction);
            string side = face switch
            {
                DirectionEnum.Up => "북쪽",
                DirectionEnum.Right => "동쪽",
                DirectionEnum.Down => "남쪽",
                DirectionEnum.Left => "서쪽",
                _ => "방향 미정"
            };
            string mode = port.Mode == FluidInventoryMode.Input ? "입력" : "출력";
            string name = FluidConfigLoader.TryGetDefinition(manager, port.FluidId, out var fluid)
                ? fluid.DisplayName.ToString() : "유체 정보 준비 중";
            string status = ReadConnection(manager, state, connections, port);
            text.AppendLine($"{mode} 포트  {name} / ({cell.x}, {cell.y}) {side} / {status}");
        }
    }

    private static string ReadConnection(EntityManager manager, FluidNetworkWorldState state,
        List<FluidBuildingConnection> connections, in BuildingFluidPort port)
    {
        if (connections == null) return "미연결";
        foreach (var connection in connections)
        {
            if (connection.Port.Face != port.Face || !connection.Port.Cell.Equals(port.Cell)) continue;
            if (manager.HasComponent<PendingBuildingDemolition>(connection.Storage)) return "철거 대기";
            if (!state.Topology.NetworkByBuilding.TryGetValue(connection.Storage, out var network)) return "망 확인 중";
            if (network.ExceedsSpan) return "망 범위 초과";
            if (network.Amount == 0) return "빈 망";
            if (network.FluidId == port.FluidId) return "연결됨";
            return FluidConfigLoader.TryGetDefinition(manager, network.FluidId, out var fluid)
                ? $"유체 불일치 ({fluid.DisplayName})" : "유체 불일치";
        }
        return "미연결";
    }
}
