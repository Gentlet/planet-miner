using Unity.Entities;

/// <summary>이미 완료된 목표와 잠긴 목표는 EndCommand에서 거절한다. 유효한 요청만 건물 도메인에 넘긴다.</summary>
[UpdateInGroup(typeof(CommandGroup))]
internal partial class ModGoalCommandSystem : SystemBase
{
    protected override void OnCreate() => RequireForUpdate<ModGoalRequest>();

    protected override void OnUpdate()
    {
        var owner = SystemAPI.GetSingletonEntity<ModGoalRequest>();
        var request = EntityManager.GetComponentData<ModGoalRequest>(owner);
        var goals = World.GetExistingSystemManaged<ContentCatalogInitializationSystem>()?.Goals;
        var goal = goals?.Find(request.GoalId);
        var commands = World.GetOrCreateSystemManaged<EndCommandEntityCommandBufferSystem>().CreateCommandBuffer();
        var progress = EntityManager.GetBuffer<ModGoalProgressElement>(owner, true);
        commands.RemoveComponent<ModGoalRequest>(owner);
        var status = goal == null ? ModGoalStatusEnum.Unavailable :
            progress[goal.Index].Completed ? ModGoalStatusEnum.AlreadyComplete :
            !ModGoalBoard.Unlocked(goals, goal, progress) ? ModGoalStatusEnum.Locked : ModGoalStatusEnum.None;
        if (status != ModGoalStatusEnum.None)
        {
            commands.SetComponent(owner, new ModGoalBoard { GoalId = request.GoalId, Status = status });
            return;
        }
        commands.AddComponent(owner, new ModGoalPlan { GoalId = goal.Id });
    }
}
