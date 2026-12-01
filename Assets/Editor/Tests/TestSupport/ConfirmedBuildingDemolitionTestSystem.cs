using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace PlanetMiner.Tests
{
    /// <summary>
    /// 건물/전력/기존 물류의 격리 테스트에 이미 공개된 드론 확인을 입력으로 제공한다.
    /// 실제 드론 수행 검증에는 설치하지 않으며 승인 검증을 통과한 일반 건물만 입력으로 사용한다.
    /// </summary>
    [DisableAutoCreation]
    [UpdateInGroup(typeof(BuildingStateApplyGroup), OrderFirst = true)]
    public partial class ConfirmedBuildingDemolitionTestSystem : SystemBase
    {
        public bool PrepareRefundCrew { get; set; }
        protected override void OnUpdate() => ConfirmApproved(EntityManager, PrepareRefundCrew);

        public static void ConfirmApproved(EntityManager manager, bool prepareRefundCrew = false)
        {
            using var query = manager.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<PendingBuildingDemolition>() },
                Options = EntityQueryOptions.IncludeDisabledEntities
            });
            using var buildings = query.ToEntityArray(Allocator.Temp);
            foreach (Entity building in buildings)
            {
                var pending = manager.GetComponentData<PendingBuildingDemolition>(building);
                if (pending.Task == Entity.Null)
                {
                    Entity counter = WorldSequenceUtility.GetOrCreate(manager, new DroneTaskSequence { NextValue = 1 });
                    var sequence = manager.GetComponentData<DroneTaskSequence>(counter);
                    using var ecb = new EntityCommandBuffer(Allocator.Temp);
                    DroneTaskCreationUtility.CreateBuildingDemolitionTask(ecb, building, ref sequence);
                    ecb.Playback(manager);
                    manager.SetComponentData(counter, sequence);
                    pending = manager.GetComponentData<PendingBuildingDemolition>(building);
                }
                if (manager.HasComponent<BuildingDemolitionExecutionRequest>(pending.Task) ||
                    HasInventory(manager, building) ||
                    !DroneTargetPointUtility.TryGetTargetPoint(manager, building, out float2 point)) continue;

                using var costs = ReadCosts(manager, building);
                if (costs.IsEmpty)
                    ArrivedWorker(manager, pending.Task, Entity.Null, building, point, ItemTypeEnum.None, 1);
                else if (prepareRefundCrew)
                    AddPreparedRefundCrew(manager, pending.Task, building, point, costs);
                else
                    continue;

                var task = manager.GetComponentData<DroneLogisticsTask>(pending.Task);
                task.State = DroneLogisticsTaskStateEnum.ExecutionConfirmed;
                manager.SetComponentData(pending.Task, task);
                manager.AddComponent<BuildingDemolitionExecutionRequest>(pending.Task);
            }
        }

        private static bool HasInventory(EntityManager manager, Entity building)
        {
            if (manager.HasBuffer<StorageSlotElement>(building))
                foreach (var slot in manager.GetBuffer<StorageSlotElement>(building, true))
                    if (slot.Quantity > 0) return true;
            if (manager.HasBuffer<ProductSlotElement>(building))
                foreach (var slot in manager.GetBuffer<ProductSlotElement>(building, true))
                    if (slot.Quantity > 0) return true;
            return false;
        }

        private static NativeList<BuildingConstructionMaterialElement> ReadCosts(EntityManager manager, Entity building)
        {
            var costs = new NativeList<BuildingConstructionMaterialElement>(Allocator.Temp);
            using var config = manager.CreateEntityQuery(typeof(BuildingConstructionMaterialElement));
            if (config.IsEmptyIgnoreFilter || !manager.HasComponent<BuildingIdentity>(building)) return costs;
            int id = manager.GetComponentData<BuildingIdentity>(building).BuildingId;
            foreach (var cost in manager.GetBuffer<BuildingConstructionMaterialElement>(config.GetSingletonEntity(), true))
                if (cost.BuildingId == id && cost.Quantity > 0) costs.Add(cost);
            return costs;
        }

        private static void AddPreparedRefundCrew(EntityManager manager, Entity root, Entity building, float2 point,
            NativeList<BuildingConstructionMaterialElement> costs)
        {
            Entity capacityEntity = WorldSequenceUtility.GetOrCreate(manager, new DroneCapacityState { CarryingCapacity = 3 });
            int capacity = manager.GetComponentData<DroneCapacityState>(capacityEntity).CarryingCapacity;
            WorldSequenceUtility.GetOrCreate(manager, new DroneBatteryConfig { MaximumCharge = 100 });
            WorldSequenceUtility.GetOrCreate(manager, new DroneMovementConfig { Speed = 4, EnergyPerDistance = 1 });
            Entity warehouse = manager.CreateEntity(typeof(BuildingIdentity), typeof(GridPosition), typeof(BuildingFootprint),
                typeof(Direction), typeof(Storage), typeof(StorageSlotElement), typeof(DroneStationReservedSlotElement));
            TestEntityFactory.SetBuildingIdentity(manager, warehouse, TestBuildingIds.Storage);
            int2 grid = manager.GetComponentData<GridPosition>(building).Value + new int2(20, 0);
            manager.SetComponentData(warehouse, new GridPosition(grid));
            manager.SetComponentData(warehouse, new BuildingFootprint(new int2(1, 1)));
            manager.SetComponentData(warehouse, new Storage(costs.Length));
            manager.GetBuffer<StorageSlotElement>(warehouse).ResizeUninitialized(costs.Length);
            for (int slot = 0; slot < costs.Length; slot++)
            {
                var storage = manager.GetBuffer<StorageSlotElement>(warehouse);
                storage[slot] = default;
                var cost = costs[slot];
                for (int remaining = cost.Quantity; remaining > 0; remaining -= capacity)
                {
                    int quantity = math.min(capacity, remaining);
                    Entity worker = ArrivedWorker(manager, root, building, warehouse, point, cost.ItemType, quantity);
                    manager.GetBuffer<DroneStationReservedSlotElement>(warehouse).Add(new DroneStationReservedSlotElement
                    {
                        Task = root, TransportWorker = worker, MemberIndex = -1, SlotIndex = slot,
                        ItemType = cost.ItemType, Quantity = quantity
                    });
                }
            }
        }

        private static Entity ArrivedWorker(EntityManager manager, Entity root, Entity source,
            Entity destination, float2 point, ItemTypeEnum type, int quantity)
        {
            var worker = manager.CreateEntity(typeof(LocalTransform), typeof(DroneWorkerObservation),
                typeof(DroneWorkerAssignment), typeof(DroneCargoState), typeof(DroneBatteryState));
            var assignment = manager.CreateEntity(typeof(DroneTaskAssignment));
            manager.SetComponentData(worker, LocalTransform.FromPosition(new float3(point, 0)));
            manager.SetComponentData(worker, new DroneWorkerObservation { Position = new float3(point, 0), Revision = 1 });
            manager.SetComponentData(worker, new DroneBatteryState { CurrentCharge = 100 });
            manager.SetComponentData(worker, new DroneWorkerAssignment { Assignment = assignment });
            manager.SetComponentData(assignment, new DroneTaskAssignment
            {
                Worker = worker, Task = root, Source = source, Destination = destination, Revision = 1,
                ItemType = type, AssignedQuantity = quantity,
                State = DroneTaskAssignmentStateEnum.AwaitingDelivery, NextAction = DroneActionKindEnum.DemolishBuilding
            });
            return worker;
        }
    }
}
