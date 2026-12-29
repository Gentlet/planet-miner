using Unity.Entities;
using Unity.Mathematics;

/// <summary>한 요청의 남은 목표량과 주 시설의 일반 실물만 대조한다. 이미 승인된 벨트 출고 한 개를 우선한다.</summary>
[UpdateInGroup(typeof(BuildingReservationGroup))]
[UpdateAfter(typeof(BeltDestinationReservationSystem))]
internal partial class ModGoalReservationSystem : SystemBase
{
    protected override void OnCreate() => RequireForUpdate<ModGoalPlan>();

    protected override void OnUpdate()
    {
        var owner = SystemAPI.GetSingletonEntity<ModGoalPlan>();
        var plan = EntityManager.GetComponentData<ModGoalPlan>(owner);
        var debits = EntityManager.GetBuffer<ModGoalDebit>(owner);
        debits.Clear();
        if (!plan.Evaluated || !ModGoalConditions.TryGetMainStorage(EntityManager, out var main, out int generalSlots))
        {
            return;
        }
        var goal = World.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Goals.Find(plan.GoalId);
        var deliveries = EntityManager.GetBuffer<ModGoalDeliveryElement>(owner, true);
        var storage = EntityManager.GetBuffer<StorageSlotElement>(main, true);
        var reserved = ModGoalConditions.ReservedSlots(EntityManager, main, generalSlots);
        var output = EntityManager.HasComponent<BuildingItemOutputDecision>(main) &&
            EntityManager.IsComponentEnabled<BuildingItemOutputDecision>(main)
            ? EntityManager.GetComponentData<BuildingItemOutputDecision>(main) : default;
        foreach (var delivery in goal.Deliveries)
        {
            int remaining = delivery.Amount - deliveries[delivery.Index].Quantity;
            for (int slot = 0; slot < generalSlots && remaining > 0; slot++)
            {
                var stack = storage[slot];
                if (reserved[slot] || stack.ItemType != delivery.Item) continue;
                int belt = output.CanOutput && !output.FromProduct && output.SourceSlotIndex == slot &&
                    output.ItemType == stack.ItemType ? 1 : 0;
                int quantity = math.min(remaining, stack.Quantity - belt);
                if (quantity <= 0) continue;
                debits.Add(new ModGoalDebit
                {
                    DeliveryIndex = delivery.Index,
                    Item = stack.ItemType,
                    Slot = slot,
                    Quantity = quantity,
                    BeltQuantity = belt
                });
                remaining -= quantity;
            }
        }
        plan.MainFacility = main;
        plan.Reserved = true;
        EntityManager.SetComponentData(owner, plan);
    }
}
