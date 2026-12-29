using System;
using Unity.Entities;

internal enum ModGoalStatusEnum
{
    None,
    Unavailable,
    Locked,
    AlreadyComplete,
    Waiting,
    Delivered,
    Completed
}

/// <summary>World당 하나의 보드에 마지막 처리 결과와 영속 진척 버퍼를 둔다. 요청은 한 번에 하나만 접수한다.</summary>
internal struct ModGoalBoard : IComponentData
{
    public int GoalId;
    public ModGoalStatusEnum Status;
    public int Accepted;

    // 기본 건물 ID를 유지해도 사전 등록한 기능에 따라 실제 목표 달성 자격이 달라진다.
    internal static void ValidateRegisteredBuildings(PackGoals goals, in DynamicBuffer<BuildingConfigElement> configs)
    {
        if (goals == null) return;
        foreach (var goal in goals.Definitions)
        {
            foreach (var condition in goal.Buildings)
            {
                if (!BuildingConfigLookupUtility.TryGetConfig(configs, condition.BuildingId, out var building))
                {
                    throw new InvalidOperationException($"{goal.Key} / 사전 등록 설정에 목표 건물 {condition.DisplayName}이 없습니다.");
                }
                if (condition.Powered && !building.Power.Work.IsPresent)
                {
                    throw new InvalidOperationException($"{goal.Key} / {condition.DisplayName}에 작업 전력 기능이 필요합니다.");
                }
                if (building.Placement.BootstrapOnly && condition.Count > 1)
                {
                    throw new InvalidOperationException($"{goal.Key} / 시작 전용 건물 {condition.DisplayName}은 한 동만 존재합니다.");
                }
            }
        }
    }

    internal static void Create(EntityManager manager, PackGoals goals)
    {
        if (goals == null) return;
        using var existing = manager.CreateEntityQuery(typeof(ModGoalBoard));
        if (!existing.IsEmptyIgnoreFilter)
        {
            throw new InvalidOperationException("이미 목표 보드를 가진 World입니다.");
        }
        var owner = manager.CreateEntity(typeof(ModGoalBoard), typeof(ModGoalProgressElement),
            typeof(ModGoalDeliveryElement), typeof(ModGoalDebit));
        try
        {
            manager.GetBuffer<ModGoalProgressElement>(owner).Resize(goals.Definitions.Count, Unity.Collections.NativeArrayOptions.ClearMemory);
            manager.GetBuffer<ModGoalDeliveryElement>(owner).Resize(goals.DeliveryCount, Unity.Collections.NativeArrayOptions.ClearMemory);
        }
        catch
        {
            manager.DestroyEntity(owner);
            throw;
        }
    }

    internal static bool TryGet(EntityManager manager, out Entity owner)
    {
        using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<ModGoalBoard>());
        return query.TryGetSingletonEntity<ModGoalBoard>(out owner);
    }

    internal static bool Pending(EntityManager manager, Entity owner) =>
        manager.HasComponent<ModGoalRequest>(owner) || manager.HasComponent<ModGoalPlan>(owner);

    internal static bool TrySubmit(EntityManager manager, Entity owner, int goalId)
    {
        if (!TryGet(manager, out var current) || current != owner || Pending(manager, owner) ||
            SimulationFailureUtility.HasFatalError(manager))
        {
            return false;
        }
        manager.AddComponentData(owner, new ModGoalRequest { GoalId = goalId });
        return true;
    }

    internal static bool Unlocked(PackGoals goals, PackGoals.Goal goal, DynamicBuffer<ModGoalProgressElement> progress)
    {
        foreach (int id in goal.Prerequisites)
        {
            if (!progress[goals.Find(id).Index].Completed) return false;
        }
        return true;
    }
}

// 버퍼 번호는 현재 World의 정의에만 유효하다. 저장할 때는 목표/품목의 영구 키를 함께 쓴다.
internal struct ModGoalProgressElement : IBufferElementData
{
    public bool Completed;
}

internal struct ModGoalDeliveryElement : IBufferElementData
{
    public int Quantity;
}

internal struct ModGoalRequest : IRequestComponent
{
    public int GoalId;
}

// EndCommand에서 승인한 한 건을 Decision과 Reservation이 채운다. EndBuilding에서 결과와 함께 제거한다.
internal struct ModGoalPlan : IComponentData
{
    public int GoalId;
    public bool Evaluated;
    public bool BuildingsReady;
    public Entity MainFacility;
    public bool Reserved;
}

[InternalBufferCapacity(0)]
internal struct ModGoalDebit : IBufferElementData
{
    public int DeliveryIndex;
    public ItemIndex Item;
    public int Slot;
    public int Quantity;
    public int BeltQuantity;
}
