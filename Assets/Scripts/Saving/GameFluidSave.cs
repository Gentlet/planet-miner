using System;
using System.Collections.Generic;
using System.IO;
using Unity.Entities;
using Unity.Mathematics;

internal sealed class SavedFluidWorld
{
    public List<FluidSourceElement> FluidSources = new();
    public ulong ConnectionSequence;
    public List<SavedFluidBuilding> Buildings = new();
    public List<SavedFluidPipeSite> PipeSites = new();
    public List<SavedFluidNetwork> Networks = new();
    public List<SavedFluidConnection> Connections = new();
}

internal struct SavedFluidBuilding
{
    public string Id;
    public int InitialPipeFluidId;
    public double IntakeProgress;
    public List<FluidInventoryElement> Inventory;
}

internal struct SavedFluidPipeSite
{
    public string Id;
    public int InitialPipeFluidId;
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

    internal static SavedFluidWorld Capture(EntityManager manager, Dictionary<Entity, string> ids)
    {
        var saved = new SavedFluidWorld();
        using var sources = manager.CreateEntityQuery(ComponentType.ReadOnly<FluidSourceElement>());
        if (sources.TryGetSingletonBuffer<FluidSourceElement>(out var cells, true) && !cells.IsEmpty)
        {
            foreach (var source in cells)
            {
                saved.FluidSources.Add(source);
            }
        }
        foreach (var entry in ids)
        {
            Entity entity = entry.Key;
            if (manager.HasComponent<ConstructionSite>(entity) && manager.HasComponent<PlannedBuildingSettings>(entity))
            {
                var planned = manager.GetComponentData<PlannedBuildingSettings>(entity);
                if (planned.InitialPipeFluidId != 0)
                {
                    saved.PipeSites.Add(new SavedFluidPipeSite
                    {
                        Id = entry.Value, InitialPipeFluidId = planned.InitialPipeFluidId
                    });
                }
                continue;
            }
            if (!manager.HasComponent<FluidBuilding>(entity))
            {
                continue;
            }
            var row = new SavedFluidBuilding { Id = entry.Value, Inventory = new List<FluidInventoryElement>() };
            if (manager.HasComponent<FluidPipeState>(entity))
            {
                row.InitialPipeFluidId = manager.GetComponentData<FluidPipeState>(entity).PendingFluidId;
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
        return saved.FluidSources.Count > 0 || saved.Buildings.Count > 0 || saved.PipeSites.Count > 0 ? saved : null;
    }

    internal static void Restore(EntityManager manager, Dictionary<string, Entity> ids, SavedFluidWorld saved,
        HashSet<int2> generatedChunks)
    {
        if (saved != null && saved.FluidSources.Count > 0)
        {
            using var sources = manager.CreateEntityQuery(ComponentType.ReadWrite<FluidSourceElement>());
            var cells = sources.GetSingletonBuffer<FluidSourceElement>();
            foreach (var source in saved.FluidSources)
            {
                if (!generatedChunks.Contains(ChunkUtility.ToChunkPosition(source.Cell)))
                    throw new InvalidDataException("생성이 완료되지 않은 청크에 저장된 수원이 있습니다.");

                if (!FluidConfigLoader.TryGetDefinition(manager, source.FluidId, out var definition) || definition.Phase != FluidPhase.Liquid)
                    throw new InvalidDataException($"저장된 유체원 ID를 등록된 액체로 복원할 수 없습니다: {source.FluidId}.");
                cells.Add(source);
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
                if (member.Capacity > float.MaxValue)
                {
                    if (!manager.HasComponent<UndergroundEndpoint>(building))
                        throw new InvalidDataException("일반 배관의 이전 용량이 설정 범위를 초과했습니다.");
                    var end = manager.GetComponentData<UndergroundEndpoint>(building);
                    var run = new UndergroundSegment(position, manager.GetComponentData<GridPosition>(end.Partner).Value);
                    if (member.Capacity > UndergroundSegment.CapacityPerEndpoint(float.MaxValue, run.Distance))
                        throw new InvalidDataException("지하파이프의 이전 용량이 저장된 길이의 설정 범위를 초과했습니다.");
                }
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
            if (row.InitialPipeFluidId != 0)
            {
                if (!manager.HasComponent<FluidPipeState>(building) ||
                    !FluidConfigLoader.TryGetDefinition(manager, row.InitialPipeFluidId, out _))
                {
                    throw new InvalidDataException("저장한 파이프의 첫 연결 유체가 현재 설정과 맞지 않습니다.");
                }

                manager.SetComponentData(building, new FluidPipeState { PendingFluidId = row.InitialPipeFluidId });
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
            if (!manager.HasComponent<ConstructionSite>(site) ||
                !FluidConfigLoader.TryGetDefinition(manager, row.InitialPipeFluidId, out _))
            {
                throw new InvalidDataException("저장한 파이프 공사 설정에 대상이 없습니다.");
            }
            var settings = manager.HasComponent<PlannedBuildingSettings>(site)
                ? manager.GetComponentData<PlannedBuildingSettings>(site) : default;
            settings.InitialPipeFluidId = row.InitialPipeFluidId;
            var construction = manager.GetComponentData<ConstructionSite>(site);
            using var definitions = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
            var catalog = manager.GetBuffer<BuildingConfigElement>(definitions.GetSingletonEntity(), true);
            var read = new BuildingSettingsUtility.SettingsReadContext(manager);
            if (!BuildingConfigLookupUtility.TryGetConfig(catalog, construction.TargetBuildingId, out var definition) ||
                !BuildingSettingsUtility.IsAllowed(definition, settings, ref read))
            {
                throw new InvalidDataException("저장한 첫 연결 유체를 이 공사 현장에 적용할 수 없습니다.");
            }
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
        var sourceCells = new HashSet<int2>();
        foreach (var source in saved.FluidSources)
        {
            if (!ConfigIdUtility.IsInCategory(source.FluidId, ConfigIdUtility.FluidCategory) || !sourceCells.Add(source.Cell))
                throw new InvalidDataException("저장한 유체원의 품목이나 좌표가 잘못되었습니다.");
        }
        if (saved.ConnectionSequence == ulong.MaxValue)
            throw new InvalidDataException("저장한 유체 연결 순번이 잘못되었습니다.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var building in saved.Buildings)
        {
            if (string.IsNullOrEmpty(building.Id) || !ids.Add(building.Id) ||
                (building.InitialPipeFluidId != 0 && !ConfigIdUtility.IsInCategory(building.InitialPipeFluidId, ConfigIdUtility.FluidCategory)) ||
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
            if (string.IsNullOrEmpty(site.Id) || !ids.Add(site.Id) ||
                !ConfigIdUtility.IsInCategory(site.InitialPipeFluidId, ConfigIdUtility.FluidCategory))
            {
                throw new InvalidDataException("저장한 파이프 공사 설정이 잘못되었습니다.");
            }
        }
        // 칸당 설정 상한을 양 끝에 나눠 담을 수 있는 최대 구간 길이로 환산한다.
        double maxMemberCapacity = UndergroundSegment.CapacityPerEndpoint(float.MaxValue, (long)int.MaxValue + 1);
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
                    !math.isfinite(member.Capacity) || member.Capacity <= 0 || member.Capacity > maxMemberCapacity)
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
        archive.List(ref row.FluidSources, (GameSnapshotArchive fields, ref FluidSourceElement source) =>
        {
            fields.Value(ref source.Cell);
            fields.Value(ref source.FluidId);
        });
        archive.Value(ref row.ConnectionSequence);
        archive.List(ref row.Buildings, TransferBuilding);
        archive.List(ref row.PipeSites, TransferPipeSite);
        archive.List(ref row.Networks, TransferNetwork);
        archive.List(ref row.Connections, TransferConnection);
    }

    private static void TransferBuilding(GameSnapshotArchive archive, ref SavedFluidBuilding row)
    {
        archive.Value(ref row.Id);
        archive.Value(ref row.InitialPipeFluidId);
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
        archive.Value(ref row.InitialPipeFluidId);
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
