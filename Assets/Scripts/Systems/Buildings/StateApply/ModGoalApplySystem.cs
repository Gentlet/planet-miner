using Unity.Entities;

/// <summary>주 시설 일반 슬롯의 계획분만 차감한다. 이번 입고와 새 완공은 쓰지 않고 실제 납품량만 누적한다.</summary>
[UpdateInGroup(typeof(BuildingStateApplyGroup))]
[UpdateBefore(typeof(BuildingItemStorageApplySystem))]
internal partial class ModGoalApplySystem : SystemBase
{
    protected override void OnCreate() => RequireForUpdate<ModGoalPlan>();

    protected override void OnUpdate()
    {
        var commands = World.GetOrCreateSystemManaged<EndBuildingEntityCommandBufferSystem>().CreateCommandBuffer();
        var owner = SystemAPI.GetSingletonEntity<ModGoalPlan>();
        var plan = EntityManager.GetComponentData<ModGoalPlan>(owner);
        var result = new ModGoalBoard { GoalId = plan.GoalId, Status = ModGoalStatusEnum.Unavailable };
        var debits = EntityManager.GetBuffer<ModGoalDebit>(owner);
        if (plan.Reserved && ModGoalConditions.TryGetMainStorage(EntityManager, out var main, out int generalSlots) &&
            plan.MainFacility == main)
        {
            var goal = World.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Goals.Find(plan.GoalId);
            var progress = EntityManager.GetBuffer<ModGoalProgressElement>(owner);
            if (!progress[goal.Index].Completed)
            {
                var deliveries = EntityManager.GetBuffer<ModGoalDeliveryElement>(owner);
                var storage = EntityManager.GetBuffer<StorageSlotElement>(main);
                result.Accepted = Deliver(debits, storage, generalSlots, deliveries);
                bool completed = plan.BuildingsReady;
                foreach (var required in goal.Deliveries)
                {
                    completed &= deliveries[required.Index].Quantity == required.Amount;
                }
                progress[goal.Index] = new ModGoalProgressElement { Completed = completed };
                result.Status = completed ? ModGoalStatusEnum.Completed :
                    result.Accepted > 0 ? ModGoalStatusEnum.Delivered : ModGoalStatusEnum.Waiting;
            }
        }
        debits.Clear();
        commands.SetComponent(owner, result);
        commands.RemoveComponent<ModGoalPlan>(owner);
    }

    private static int Deliver(DynamicBuffer<ModGoalDebit> debits, DynamicBuffer<StorageSlotElement> storage,
        int generalSlots, DynamicBuffer<ModGoalDeliveryElement> deliveries)
    {
        int accepted = 0;
        foreach (var debit in debits)
        {
            if ((uint)debit.Slot >= (uint)generalSlots ||
                storage[debit.Slot].Quantity < debit.Quantity + debit.BeltQuantity)
            {
                continue;
            }
            int taken = InventorySlotUtility.Take(storage, debit.Slot, debit.Item, debit.Quantity);
            var progress = deliveries[debit.DeliveryIndex];
            progress.Quantity += taken;
            deliveries[debit.DeliveryIndex] = progress;
            accepted += taken;
        }
        return accepted;
    }
}
