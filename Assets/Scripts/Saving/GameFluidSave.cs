using System;
using System.Collections.Generic;
using System.IO;
using Unity.Entities;
using Unity.Mathematics;

internal sealed class SavedFluidWorld
{
    public bool HasWaterSources;
    public List<int2> WaterSources = new();
    public ulong ConnectionSequence;
    public List<SavedFluidBuilding> Buildings = new();
    public List<SavedFluidPipeSite> PipeSites = new();
    public List<SavedFluidNetwork> Networks = new();
    public List<SavedFluidConnection> Connections = new();
    // 스키마 6 복원에서 펌프 방향을 계산할 때만 사용한다. 현재 형식은 보정한 건물 방향을 저장한다.
    public List<(string Building, string Storage, int Index)> LegacyPorts;
}

internal struct SavedFluidBuilding
{
    public string Id;
    public bool ManualFaces;
    public byte OpenFaces;
    public double IntakeProgress;
    public List<FluidInventoryElement> Inventory;
}

internal struct SavedFluidPipeSite
{
    public string Id;
    public bool ManualFaces;
    public byte OpenFaces;
}

internal struct SavedFluidNetwork
{
    public int FluidId;
    public double Amount;
    public ulong Order;
    public List<SavedFluidNetworkMember> Members;
}

internal struct SavedFluidNetworkMember
{
    public string BuildingId;
    public double Capacity;
}

internal struct SavedFluidConnection
{
    public string BuildingId;
    public string StorageId;
    public ulong Order;
}

/// <summary>공동 잔량과 연결 순서를 건물의 저장 ID로 기록하고, 현재 배치와 용량으로 망을 다시 구성한다.</summary>
internal static class GameFluidSave
{
    internal static void Transfer(GameSnapshotArchive archive, ref GameWorldSnapshot snapshot)
    {
        archive.OptionalRecord(ref snapshot.Fluids, TransferWorld);
        if (snapshot.Fluids != null)
        {
            Validate(snapshot.Fluids);
        }
    }

    internal static void ReadLegacyPorts(GameSnapshotArchive archive, ref GameWorldSnapshot snapshot)
    {
        archive.OptionalRecord(ref snapshot.Fluids, TransferLegacyWorld);
        if (snapshot.Fluids != null)
        {
            Validate(snapshot.Fluids);
        }
    }

    internal static Dictionary<string, DirectionEnum> ReadLegacyPumpDirections(GameWorldSnapshot snapshot,
        in DynamicBuffer<BuildingConfigElement> configs)
    {
        var directions = new Dictionary<string, DirectionEnum>(StringComparer.Ordinal);
        if (snapshot.Fluids?.LegacyPorts == null)
        {
            return directions;
        }

        var buildings = new Dictionary<string, SavedBuilding>(StringComparer.Ordinal);
        foreach (var building in snapshot.Buildings)
        {
            buildings.Add(building.Id, building);
        }
        foreach (var (buildingId, storageId, index) in snapshot.Fluids.LegacyPorts)
        {
            if (!buildings.TryGetValue(buildingId, out var building) ||
                !BuildingConfigLookupUtility.TryGetConfig(configs, building.BuildingTypeId, out var config) ||
                config.Fluid.Role != FluidBuildingRole.Pump)
            {
                continue;
            }
            if (index >= 2 || !buildings.TryGetValue(storageId, out var storage) ||
                !BuildingConfigLookupUtility.TryGetConfig(configs, storage.BuildingTypeId, out var storageConfig) ||
                storageConfig.Fluid.Role is not (FluidBuildingRole.Pipe or FluidBuildingRole.Tank) ||
                !TryFindLegacyPumpFace(building, storage, storageConfig.Footprint, out var face))
            {
                throw new InvalidDataException("이전 저장의 펌프 접속 위치가 잘못되었습니다.");
            }

            // 스키마 6은 포트 모드를 기록하지 않는다. 배포된 Table의 0=입력, 1=출력 순서로 면을 복원한다.
            DirectionEnum direction = index == 0 ? FluidConnectionGeometry.OppositeFace(face) : face;
            if (directions.TryGetValue(buildingId, out var previous) && previous != direction)
            {
                throw new InvalidDataException("이전 저장의 펌프 입력과 출력이 마주 보지 않습니다.");
            }
            directions[buildingId] = direction;
        }
        return directions;
    }

    private static bool TryFindLegacyPumpFace(SavedBuilding pump, SavedBuilding storage, int2 footprint, out DirectionEnum face)
    {
        int2 pumpCell = GameWorldSnapshot.ReadCell(pump.Origin);
        int2 storageOrigin = GameWorldSnapshot.ReadCell(storage.Origin);
        int2 size = BuildingFootprintUtility.GetEffectiveSize(footprint, storage.Direction);
        for (int side = 0; side < (int)DirectionEnum.Count; side++)
        {
            face = (DirectionEnum)side;
            if (FluidConnectionGeometry.TryGetAdjacentCell(pumpCell, face, out int2 cell) &&
                cell.x >= storageOrigin.x && (long)cell.x < (long)storageOrigin.x + size.x &&
                cell.y >= storageOrigin.y && (long)cell.y < (long)storageOrigin.y + size.y)
            {
                return true;
            }
        }
        face = default;
        return false;
    }

    internal static SavedFluidWorld Capture(EntityManager manager, Dictionary<Entity, string> ids)
    {
        var saved = new SavedFluidWorld();
        using var sources = manager.CreateEntityQuery(typeof(WaterSourceWorldState));
        if (sources.TryGetSingleton(out WaterSourceWorldState sourceState))
        {
            saved.HasWaterSources = true;
            for (int i = 0; i < sourceState.Cells.Length; i++)
            {
                saved.WaterSources.Add(sourceState.Cells[i]);
            }
        }
        foreach (var entry in ids)
        {
            Entity entity = entry.Key;
            if (manager.HasComponent<ConstructionSite>(entity) && manager.HasComponent<PlannedBuildingSettings>(entity))
            {
                var planned = manager.GetComponentData<PlannedBuildingSettings>(entity);
                if (planned.HasPipeConnections)
                {
                    saved.PipeSites.Add(new SavedFluidPipeSite
                    {
                        Id = entry.Value, ManualFaces = planned.PipeConnections.UseManualFaces, OpenFaces = planned.PipeConnections.OpenFaces
                    });
                }
                continue;
            }
            if (!manager.HasComponent<FluidBuilding>(entity))
            {
                continue;
            }
            var row = new SavedFluidBuilding { Id = entry.Value, Inventory = new List<FluidInventoryElement>() };
            if (manager.HasComponent<FluidPipeConnections>(entity))
            {
                var pipe = manager.GetComponentData<FluidPipeConnections>(entity);
                row.ManualFaces = pipe.UseManualFaces;
                row.OpenFaces = pipe.OpenFaces;
            }
            if (manager.HasComponent<WaterIntakeState>(entity))
            {
                row.IntakeProgress = manager.GetComponentData<WaterIntakeState>(entity).ElapsedSeconds;
            }
            if (manager.HasBuffer<FluidInventoryElement>(entity))
            {
                foreach (var amount in manager.GetBuffer<FluidInventoryElement>(entity, true))
                {
                    row.Inventory.Add(amount);
                }
            }
            saved.Buildings.Add(row);
        }

        using var config = manager.CreateEntityQuery(typeof(FluidConfig));
        if (!config.IsEmptyIgnoreFilter && manager.HasComponent<FluidNetworkWorldState>(config.GetSingletonEntity()))
        {
            CaptureNetworks(saved, manager.GetComponentObject<FluidNetworkWorldState>(config.GetSingletonEntity()), ids);
        }
        return saved.HasWaterSources || saved.Buildings.Count > 0 || saved.PipeSites.Count > 0 ? saved : null;
    }

    internal static void Restore(EntityManager manager, in ResourceGenerationSettings settings, Entity facility,
        Dictionary<string, Entity> ids, SavedFluidWorld saved)
    {
        if (saved?.HasWaterSources == true)
        {
            var sourceState = new WaterSourceWorldState();
            foreach (int2 cell in saved.WaterSources)
            {
                sourceState.Cells.Add(cell);
            }
            WaterSourcePlacementUtility.Publish(manager, sourceState);
        }
        else if (saved == null && settings.StartingWaterSourceCount > 0)
        {
            var sources = WaterSourcePlacementUtility.Select(manager, settings, facility);
            WaterSourcePlacementUtility.Publish(manager, sources);
            if (sources.Cells.Length < settings.StartingWaterSourceCount)
            {
                UnityEngine.Debug.LogWarning($"기존 저장의 시작 지역에 샘 {sources.Cells.Length}곳을 추가했습니다.");
            }
        }

        using var config = manager.CreateEntityQuery(typeof(FluidConfig));
        if (saved != null)
        {
            RestoreBuildings(manager, ids, saved);
            RestoreNetworks(manager, config.GetSingletonEntity(), ids, saved);
        }
        FluidNetworkPublication.Publish(manager, config);
    }

    private static void CaptureNetworks(SavedFluidWorld saved, FluidNetworkWorldState state, Dictionary<Entity, string> ids)
    {
        saved.ConnectionSequence = state.NextConnectionOrder;
        foreach (var network in state.Topology.Networks)
        {
            var row = new SavedFluidNetwork
            {
                FluidId = network.FluidId, Amount = network.Amount, Order = network.FirstConnectionOrder,
                Members = new List<SavedFluidNetworkMember>(network.Members.Count)
            };
            foreach (var member in network.Members)
            {
                row.Members.Add(new SavedFluidNetworkMember { BuildingId = ids[member.Building], Capacity = member.Capacity });
            }
            saved.Networks.Add(row);
        }
        foreach (var item in state.ConnectionOrders)
        {
            saved.Connections.Add(new SavedFluidConnection
            {
                BuildingId = ids[item.Key.Building],
                StorageId = ids[item.Key.Storage], Order = item.Value
            });
        }
    }

    private static void RestoreNetworks(EntityManager manager, Entity configEntity, Dictionary<string, Entity> ids, SavedFluidWorld saved)
    {
        var state = new FluidNetworkWorldState { NextConnectionOrder = saved.ConnectionSequence };
        foreach (var row in saved.Networks)
        {
            if (row.FluidId != 0 && !FluidConfigLoader.TryGetDefinition(manager, row.FluidId, out _))
            {
                throw new InvalidDataException("저장한 배관망 유체가 현재 설정에 없습니다.");
            }
            var network = new FluidNetwork { FluidId = row.FluidId, Amount = row.Amount, FirstConnectionOrder = row.Order };
            foreach (var member in row.Members)
            {
                Entity building = Resolve(ids, member.BuildingId);
                if (!manager.HasComponent<FluidBuilding>(building) ||
                    manager.GetComponentData<FluidBuilding>(building).Config.Role is not (FluidBuildingRole.Pipe or FluidBuildingRole.Tank))
                {
                    throw new InvalidDataException("저장한 배관망 구성원이 파이프나 탱크가 아닙니다.");
                }
                var position = manager.GetComponentData<GridPosition>(building).Value;
                var footprint = manager.GetComponentData<BuildingFootprint>(building).Size;
                network.Members.Add(new FluidStorageMember(building, position, footprint, member.Capacity));
                network.Capacity += member.Capacity;
                state.Topology.NetworkByBuilding.Add(building, network);
            }
            state.Topology.Networks.Add(network);
        }
        foreach (var connection in saved.Connections)
        {
            Entity building = Resolve(ids, connection.BuildingId);
            Entity storage = Resolve(ids, connection.StorageId);
            if (!IsValidConnectionReference(manager, building, storage))
            {
                throw new InvalidDataException("저장한 유체 연결이 유효한 인접 저장 설비를 가리키지 않습니다.");
            }
            state.ConnectionOrders.Add((building, storage), connection.Order);
        }
        manager.AddComponentObject(configEntity, state);
    }

    private static bool IsValidConnectionReference(EntityManager manager, Entity building, Entity storage)
    {
        if (!manager.HasComponent<FluidBuilding>(building) || !manager.HasComponent<FluidBuilding>(storage))
        {
            return false;
        }
        var source = manager.GetComponentData<FluidBuilding>(building).Config;
        var target = manager.GetComponentData<FluidBuilding>(storage).Config;
        if (source.Role is not (FluidBuildingRole.Crafter or FluidBuildingRole.WaterIntake or FluidBuildingRole.Pump) ||
            target.Role is not (FluidBuildingRole.Pipe or FluidBuildingRole.Tank))
        {
            return false;
        }

        // 실제 접속은 복원 뒤 다시 찾는다. 이 기록의 두 설비는 배치상 서로 맞닿아 있어야 한다.
        int2 a = manager.GetComponentData<GridPosition>(building).Value;
        int2 b = manager.GetComponentData<GridPosition>(storage).Value;
        int2 aSize = manager.GetComponentData<BuildingFootprint>(building).GetEffectiveSize(manager.GetComponentData<Direction>(building).dir);
        int2 bSize = manager.GetComponentData<BuildingFootprint>(storage).GetEffectiveSize(manager.GetComponentData<Direction>(storage).dir);
        long ar = (long)a.x + aSize.x;
        long at = (long)a.y + aSize.y;
        long br = (long)b.x + bSize.x;
        long bt = (long)b.y + bSize.y;
        return ((ar == b.x || br == a.x) && a.y < bt && b.y < at) ||
            ((at == b.y || bt == a.y) && a.x < br && b.x < ar);
    }

    private static void RestoreBuildings(EntityManager manager, Dictionary<string, Entity> ids, SavedFluidWorld saved)
    {
        foreach (var row in saved.Buildings)
        {
            Entity building = Resolve(ids, row.Id);
            if (!manager.HasComponent<FluidBuilding>(building))
            {
                throw new InvalidDataException("저장한 유체 설비가 현재 건물 정의와 맞지 않습니다.");
            }
            if (manager.HasComponent<FluidPipeConnections>(building))
            {
                manager.SetComponentData(building, new FluidPipeConnections { UseManualFaces = row.ManualFaces, OpenFaces = row.OpenFaces });
            }
            if (manager.HasComponent<WaterIntakeState>(building))
            {
                manager.SetComponentData(building, new WaterIntakeState { ElapsedSeconds = row.IntakeProgress });
            }
            if (row.Inventory.Count > 0)
            {
                foreach (var amount in row.Inventory)
                {
                    if (!FluidConfigLoader.TryGetDefinition(manager, amount.FluidId, out _))
                    {
                        throw new InvalidDataException("저장한 건물의 유체가 현재 설정에 없습니다.");
                    }
                }
                var inventory = manager.GetBuffer<FluidInventoryElement>(building);
                foreach (var amount in row.Inventory)
                {
                    inventory.Add(amount);
                }
            }
        }
        foreach (var row in saved.PipeSites)
        {
            Entity site = Resolve(ids, row.Id);
            if (!manager.HasComponent<ConstructionSite>(site))
            {
                throw new InvalidDataException("저장한 파이프 공사 설정에 대상이 없습니다.");
            }
            var settings = manager.HasComponent<PlannedBuildingSettings>(site)
                ? manager.GetComponentData<PlannedBuildingSettings>(site) : default;
            settings.HasPipeConnections = true;
            settings.PipeConnections = new FluidPipeConnections { UseManualFaces = row.ManualFaces, OpenFaces = row.OpenFaces };
            if (manager.HasComponent<PlannedBuildingSettings>(site))
            {
                manager.SetComponentData(site, settings);
            }
            else
            {
                manager.AddComponentData(site, settings);
            }
        }
    }

    private static Entity Resolve(Dictionary<string, Entity> ids, string id)
    {
        if (!ids.TryGetValue(id, out var entity) || entity == Entity.Null)
        {
            throw new InvalidDataException("유체 기록이 존재하지 않는 건물이나 공사 현장을 참조합니다.");
        }
        return entity;
    }

    private static void Validate(SavedFluidWorld saved)
    {
        if (saved.WaterSources.Count > 2 || !saved.HasWaterSources && saved.WaterSources.Count > 0 ||
            new HashSet<int2>(saved.WaterSources).Count != saved.WaterSources.Count || saved.ConnectionSequence == ulong.MaxValue)
        {
            throw new InvalidDataException("저장한 수원 수 또는 유체 연결 순번이 잘못되었습니다.");
        }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var building in saved.Buildings)
        {
            if (string.IsNullOrEmpty(building.Id) || !ids.Add(building.Id) || building.OpenFaces > 15 ||
                !math.isfinite(building.IntakeProgress) || building.IntakeProgress < 0)
            {
                throw new InvalidDataException("저장한 유체 설비 기록이 잘못되었습니다.");
            }
            var fluidTypes = new HashSet<(int, FluidInventoryMode)>();
            foreach (var amount in building.Inventory)
            {
                if (!ConfigIdUtility.IsInCategory(amount.FluidId, ConfigIdUtility.FluidCategory) || amount.Mode > FluidInventoryMode.Output ||
                    !math.isfinite(amount.Amount) || amount.Amount <= 0 || !fluidTypes.Add((amount.FluidId, amount.Mode)))
                {
                    throw new InvalidDataException("저장한 건물 유체 수량이 잘못되었습니다.");
                }
            }
        }
        foreach (var site in saved.PipeSites)
        {
            if (string.IsNullOrEmpty(site.Id) || !ids.Add(site.Id) || site.OpenFaces > 15)
            {
                throw new InvalidDataException("저장한 파이프 공사 설정이 잘못되었습니다.");
            }
        }
        var members = new HashSet<string>(StringComparer.Ordinal);
        foreach (var network in saved.Networks)
        {
            if (network.Order == 0 || network.Order > saved.ConnectionSequence || !math.isfinite(network.Amount) || network.Amount < 0 ||
                (network.Amount == 0 ? network.FluidId != 0 : !ConfigIdUtility.IsInCategory(network.FluidId, ConfigIdUtility.FluidCategory)) ||
                network.Members.Count == 0)
            {
                throw new InvalidDataException("저장한 유체망 기록이 잘못되었습니다.");
            }
            foreach (var member in network.Members)
            {
                if (string.IsNullOrEmpty(member.BuildingId) || !members.Add(member.BuildingId) ||
                    !math.isfinite(member.Capacity) || member.Capacity <= 0 || member.Capacity > float.MaxValue)
                {
                    throw new InvalidDataException("저장한 배관망 구성원 기록이 잘못되었습니다.");
                }
            }
        }
        var connections = new HashSet<(string, string)>();
        foreach (var connection in saved.Connections)
        {
            ValidateConnection(connection, saved.ConnectionSequence);
            if (!connections.Add((connection.BuildingId, connection.StorageId)))
            {
                throw new InvalidDataException("저장한 유체 연결이 중복되었습니다.");
            }
        }
    }

    private static void ValidateConnection(in SavedFluidConnection connection, ulong sequence)
    {
        if (string.IsNullOrEmpty(connection.BuildingId) || string.IsNullOrEmpty(connection.StorageId) ||
            connection.Order == 0 || connection.Order > sequence)
        {
            throw new InvalidDataException("저장한 유체 연결 순번이 잘못되었습니다.");
        }
    }

    private static void TransferWorld(GameSnapshotArchive archive, ref SavedFluidWorld row)
    {
        TransferWorldContents(archive, ref row);
        archive.List(ref row.Connections, TransferConnection);
    }

    private static void TransferLegacyWorld(GameSnapshotArchive archive, ref SavedFluidWorld row)
    {
        TransferWorldContents(archive, ref row);
        ulong sequence = row.ConnectionSequence;
        var records = new HashSet<(string Building, int Port, string Storage)>();
        var legacyPorts = new List<(string Building, string Storage, int Index)>();
        archive.List(ref row.Connections, (GameSnapshotArchive fields, ref SavedFluidConnection connection) =>
        {
            int portIndex = 0;
            fields.Value(ref connection.BuildingId);
            fields.Value(ref portIndex);
            fields.Value(ref connection.StorageId);
            fields.Value(ref connection.Order);
            ValidateConnection(connection, sequence);
            if ((uint)portIndex >= 4 || !records.Add((connection.BuildingId, portIndex, connection.StorageId)))
            {
                throw new InvalidDataException("이전 저장의 유체 포트 기록이 잘못되었습니다.");
            }
            legacyPorts.Add((connection.BuildingId, connection.StorageId, portIndex));
        });
        row.LegacyPorts = legacyPorts;

        // 여러 과거 포트가 같은 저장 설비에 닿았으면 새 접속 하나에 가장 이른 순번을 보존한다.
        var earliest = new Dictionary<(string Building, string Storage), SavedFluidConnection>();
        foreach (var connection in row.Connections)
        {
            var key = (connection.BuildingId, connection.StorageId);
            if (!earliest.TryGetValue(key, out var previous) || connection.Order < previous.Order)
            {
                earliest[key] = connection;
            }
        }
        row.Connections = new List<SavedFluidConnection>(earliest.Values);
    }

    private static void TransferWorldContents(GameSnapshotArchive archive, ref SavedFluidWorld row)
    {
        archive.Value(ref row.HasWaterSources);
        archive.List(ref row.WaterSources, (GameSnapshotArchive fields, ref int2 cell) => fields.Value(ref cell));
        archive.Value(ref row.ConnectionSequence);
        archive.List(ref row.Buildings, TransferBuilding);
        archive.List(ref row.PipeSites, TransferPipeSite);
        archive.List(ref row.Networks, TransferNetwork);
    }

    private static void TransferBuilding(GameSnapshotArchive archive, ref SavedFluidBuilding row)
    {
        archive.Value(ref row.Id);
        archive.Value(ref row.ManualFaces);
        archive.Value(ref row.OpenFaces);
        archive.Value(ref row.IntakeProgress);
        archive.List(ref row.Inventory, (GameSnapshotArchive fields, ref FluidInventoryElement item) =>
        {
            fields.Value(ref item.FluidId);
            fields.EnumValue(ref item.Mode);
            fields.Value(ref item.Amount);
        });
    }

    private static void TransferPipeSite(GameSnapshotArchive archive, ref SavedFluidPipeSite row)
    {
        archive.Value(ref row.Id);
        archive.Value(ref row.ManualFaces);
        archive.Value(ref row.OpenFaces);
    }

    private static void TransferNetwork(GameSnapshotArchive archive, ref SavedFluidNetwork row)
    {
        archive.Value(ref row.FluidId);
        archive.Value(ref row.Amount);
        archive.Value(ref row.Order);
        archive.List(ref row.Members, (GameSnapshotArchive fields, ref SavedFluidNetworkMember member) =>
        {
            fields.Value(ref member.BuildingId);
            fields.Value(ref member.Capacity);
        });
    }

    private static void TransferConnection(GameSnapshotArchive archive, ref SavedFluidConnection row)
    {
        archive.Value(ref row.BuildingId);
        archive.Value(ref row.StorageId);
        archive.Value(ref row.Order);
    }
}
