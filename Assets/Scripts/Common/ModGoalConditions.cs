using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;

/// <summary>목표 화면과 건물 판단이 같은 원본을 읽는다. 화면에서 관찰한 수량으로 요청을 승인하지 않는다.</summary>
internal static class ModGoalConditions
{
    internal static int[] BuildingCounts(EntityManager manager, PackGoals.Goal goal)
    {
        var counts = new int[goal.Buildings.Count];
        if (counts.Length == 0) return counts;

        // 목표 안의 건물 ID는 유일하다. 제출 판정에서 화면에 표시됐던 수량을 재사용하지 않는다.
        var plain = new Dictionary<int, int>();
        var powered = new Dictionary<int, int>();
        for (int i = 0; i < counts.Length; i++)
        {
            var condition = goal.Buildings[i];
            var indices = condition.Powered ? powered : plain;
            indices.Add(condition.BuildingId, i);
        }

        if (plain.Count > 0)
        {
            using var builder = new EntityQueryBuilder(Allocator.Temp);
            using var buildings = builder.WithAll<BuildingIdentity>().WithNone<PendingBuildingDemolition>().Build(manager);
            using var types = buildings.ToComponentDataArray<BuildingIdentity>(Allocator.Temp);
            foreach (var type in types)
            {
                if (plain.TryGetValue(type.BuildingId, out int index)) counts[index]++;
            }
        }
        if (powered.Count > 0)
        {
            // 같은 쿼리의 세 배열은 활성 수요와 활성 소비자가 모두 있는 건물만 같은 순서로 담는다.
            using var builder = new EntityQueryBuilder(Allocator.Temp);
            using var buildings = builder.WithAll<BuildingIdentity, PowerDemand, PowerConsumer, PowerSupplyResult>()
                .WithNone<PendingBuildingDemolition>().Build(manager);
            using var types = buildings.ToComponentDataArray<BuildingIdentity>(Allocator.Temp);
            using var demands = buildings.ToComponentDataArray<PowerDemand>(Allocator.Temp);
            using var supplies = buildings.ToComponentDataArray<PowerSupplyResult>(Allocator.Temp);
            for (int i = 0; i < types.Length; i++)
            {
                if (!powered.TryGetValue(types[i].BuildingId, out int index)) continue;
                // 단순 연결과 정거장 충전을 제외하고 EndPower가 확정한 작업용 배정만 센다.
                var demand = demands[i];
                var supply = supplies[i];
                if (demand.RequestedWorkPower > 0 && demand.RequestedEnergy > 0 &&
                    supply.AllocatedEnergy > 0 && supply.SupplyRatio > 0)
                {
                    counts[index]++;
                }
            }
        }
        return counts;
    }

    internal static bool TryGetMainStorage(EntityManager manager, out Entity main, out int generalSlots)
    {
        main = Entity.Null;
        generalSlots = 0;
        using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<GameBootstrapState>());
        if (!query.TryGetSingleton<GameBootstrapState>(out var bootstrap)) return false;
        main = bootstrap.MainFacility;
        if (!manager.Exists(main) || !manager.HasComponent<GeneralItemStorage>(main) ||
            !manager.HasComponent<Storage>(main) || !manager.HasBuffer<StorageSlotElement>(main) ||
            manager.HasComponent<Disabled>(main) || manager.HasComponent<PendingBuildingDemolition>(main))
        {
            return false;
        }
        int all = manager.GetComponentData<Storage>(main).SlotCount;
        int nonFuel = StationStorageUtility.NonFuelSlotCount(manager, main, all);
        int dedicated = StationStorageUtility.ReadDedicatedCount(manager, main);
        if (all != manager.GetBuffer<StorageSlotElement>(main, true).Length ||
            nonFuel > all || dedicated < 0 || dedicated > nonFuel)
        {
            return false;
        }
        generalSlots = nonFuel - dedicated;
        return true;
    }

    // 철거 환급 등 드론 작업이 수납처로 확보한 칸은 현재 쌓인 재고까지 목표 납품에서 제외한다.
    internal static bool[] ReservedSlots(EntityManager manager, Entity main, int generalSlots)
    {
        var reserved = new bool[generalSlots];
        if (generalSlots == 0 || !manager.HasBuffer<DroneStationReservedSlotElement>(main)) return reserved;
        foreach (var claim in manager.GetBuffer<DroneStationReservedSlotElement>(main, true))
        {
            if ((uint)claim.SlotIndex < (uint)generalSlots) reserved[claim.SlotIndex] = true;
        }
        return reserved;
    }
}
