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
    // 완공된 배관의 PendingFluidId와 취수 주기에서 이미 경과한 초를 저장한다.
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

/// <summary>공동 잔량과 연결 순서를 건물의 저장 ID로 기록한다. 복원된 위치와 크기, 저장 당시 구성원 용량으로 이전 망을 재구성한다.</summary>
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
        var networkMembers = new HashSet<string>(StringComparer.Ordinal);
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
            if (IsNetworkMember(manager, entity))
            {
                networkMembers.Add(entry.Value);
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
                    // 메모리 후보와 디스크 왕복 모두 공개 수량에서 새로 합산을 시작한다.
                    var stored = amount;
                    stored.ProductionRoundoff = 0;
                    row.Inventory.Add(stored);
                }
            }
            saved.Buildings.Add(row);
        }

        using var config = manager.CreateEntityQuery(typeof(FluidConfig));
        if (!config.IsEmptyIgnoreFilter && manager.HasComponent<FluidNetworkWorldState>(config.GetSingletonEntity()))
        {
            var state = manager.GetComponentObject<FluidNetworkWorldState>(config.GetSingletonEntity());
            ValidateNetworkConnectivity(manager, state.Topology.Networks, restoring: false);
            CaptureNetworks(saved, state, ids);
        }
        ValidateNetworkMembers(saved, networkMembers);
        return saved.FluidSources.Count > 0 || saved.Buildings.Count > 0 || saved.PipeSites.Count > 0 ? saved : null;
    }

    internal static void Restore(EntityManager manager, Dictionary<string, Entity> ids, SavedFluidWorld saved)
    {
        using var config = manager.CreateEntityQuery(typeof(FluidConfig));
        using var buildings = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<FluidBuilding>() },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        if (buildings.CalculateEntityCount() != (saved?.Buildings.Count ?? 0))
        {
            throw new InvalidDataException("저장한 유체 설비 기록 수가 복원된 설비 수와 다릅니다.");
        }
        if (saved != null)
        {
            var networkMembers = RestoreBuildings(manager, ids, saved);
            ValidateNetworkMembers(saved, networkMembers);
            RestoreNetworks(manager, config.GetSingletonEntity(), ids, saved);
        }
        FluidNetworkPublication.Publish(manager, config);
    }

    private static bool IsNetworkMember(EntityManager manager, Entity building)
    {
        // FluidNetworkPublication은 비활성 지하 끝의 잔량도 독립 망으로 보존한다.
        var role = manager.GetComponentData<FluidBuilding>(building).Config.Role;
        return role is FluidBuildingRole.Pipe or FluidBuildingRole.Tank &&
            (!manager.HasComponent<Disabled>(building) || manager.HasComponent<UndergroundEndpoint>(building));
    }

    private static void ValidateNetworkMembers(SavedFluidWorld saved, HashSet<string> expected)
    {
        foreach (var network in saved.Networks)
        {
            foreach (var member in network.Members)
            {
                if (!expected.Remove(member.BuildingId))
                {
                    throw new InvalidDataException("배관망 구성원이 중복되거나 저장 설비와 맞지 않습니다.");
                }
            }
        }
        if (expected.Count != 0)
        {
            throw new InvalidDataException("배관망에 저장 설비 기록이 누락되었습니다.");
        }
    }

    private static void ValidateNetworkConnectivity(EntityManager manager, List<FluidNetwork> networks, bool restoring)
    {
        if (networks.Count == 0)
        {
            return;
        }

        // 다른 망의 구성원은 경로로 쓸 수 없다. 이번 망에 속한 설비만 한 번씩 방문한다.
        var adjacency = FluidNetworkPublication.ReadStorageAdjacency(manager, allowPreviousMaximumGap: restoring);
        var pending = new Queue<Entity>();
        foreach (var network in networks)
        {
            if (network.Members.Count == 0)
            {
                throw new InvalidDataException("구성원이 없는 배관망입니다.");
            }
            var remaining = new HashSet<Entity>();
            foreach (var member in network.Members)
            {
                remaining.Add(member.Building);
            }
            foreach (var member in network.Members)
            {
                if (manager.HasComponent<UndergroundEndpoint>(member.Building) &&
                    !remaining.Contains(manager.GetComponentData<UndergroundEndpoint>(member.Building).Partner))
                {
                    throw new InvalidDataException("지하파이프의 양 끝이 같은 배관망에 속하지 않습니다.");
                }
                if (manager.HasComponent<FluidPipeState>(member.Building) &&
                    manager.GetComponentData<FluidPipeState>(member.Building).PendingFluidId != 0 &&
                    (network.Members.Count != 1 || network.Amount != 0))
                {
                    throw new InvalidDataException("첫 연결을 기다리는 배관은 빈 독립 망이어야 합니다.");
                }
            }

            Entity first = network.Members[0].Building;
            remaining.Remove(first);
            pending.Enqueue(first);
            while (pending.TryDequeue(out Entity current))
            {
                if (!adjacency.TryGetValue(current, out var neighbors))
                {
                    throw new InvalidDataException("배관망 구성원에 해당하는 저장 설비가 없습니다.");
                }
                foreach (var neighbor in neighbors)
                {
                    if (remaining.Remove(neighbor.Building))
                    {
                        pending.Enqueue(neighbor.Building);
                    }
                }
            }
            if (remaining.Count != 0)
            {
                throw new InvalidDataException("같은 배관망 안에 서로 연결되지 않은 저장 설비가 있습니다.");
            }
        }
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
                var position = manager.GetComponentData<GridPosition>(building).Value;
                var footprint = manager.GetComponentData<BuildingFootprint>(building).Size;
                // 지하 배관 양 끝의 용량에는 구간 길이가 반영되므로 일반 구성원의 설정 한도를 넘을 수 있다.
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
        ValidateNetworkConnectivity(manager, state.Topology.Networks, restoring: true);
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
        int2 aSize = manager.GetComponentData<BuildingFootprint>(building)
            .GetEffectiveSize(BuildingFootprintUtility.GetFootprintDirection(manager, building));
        int2 bSize = manager.GetComponentData<BuildingFootprint>(storage)
            .GetEffectiveSize(BuildingFootprintUtility.GetFootprintDirection(manager, storage));
        long ar = (long)a.x + aSize.x;
        long at = (long)a.y + aSize.y;
        long br = (long)b.x + bSize.x;
        long bt = (long)b.y + bSize.y;
        return ((ar == b.x || br == a.x) && a.y < bt && b.y < at) ||
            ((at == b.y || bt == a.y) && a.x < br && b.x < ar);
    }

    private static HashSet<string> RestoreBuildings(EntityManager manager, Dictionary<string, Entity> ids, SavedFluidWorld saved)
    {
        var restored = new HashSet<Entity>();
        var networkMembers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in saved.Buildings)
        {
            Entity building = Resolve(ids, row.Id);
            if (!manager.HasComponent<FluidBuilding>(building) || !restored.Add(building))
            {
                throw new InvalidDataException("저장한 유체 설비가 현재 건물 정의와 맞지 않습니다.");
            }
            if (IsNetworkMember(manager, building))
            {
                networkMembers.Add(row.Id);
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
                if (!manager.HasBuffer<FluidInventoryElement>(building))
                {
                    throw new InvalidDataException("유체 재고를 보관할 수 없는 설비입니다.");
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
        return networkMembers;
    }

    private static Entity Resolve(Dictionary<string, Entity> ids, string id)
    {
        if (string.IsNullOrEmpty(id) || !ids.TryGetValue(id, out var entity) || entity == Entity.Null)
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
            fields.ContentId(ref source.FluidId, ContentKindEnum.Fluid);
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
        archive.ContentId(ref row.InitialPipeFluidId, ContentKindEnum.Fluid);
        archive.Value(ref row.IntakeProgress);
        archive.List(ref row.Inventory, (GameSnapshotArchive fields, ref FluidInventoryElement item) =>
        {
            fields.ContentId(ref item.FluidId, ContentKindEnum.Fluid);
            fields.EnumValue(ref item.Mode);
            fields.Value(ref item.Amount);
        });
    }

    private static void TransferPipeSite(GameSnapshotArchive archive, ref SavedFluidPipeSite row)
    {
        archive.Value(ref row.Id);
        archive.ContentId(ref row.InitialPipeFluidId, ContentKindEnum.Fluid);
    }

    private static void TransferNetwork(GameSnapshotArchive archive, ref SavedFluidNetwork row)
    {
        archive.ContentId(ref row.FluidId, ContentKindEnum.Fluid);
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
