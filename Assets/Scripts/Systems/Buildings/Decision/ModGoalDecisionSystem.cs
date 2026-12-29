using Unity.Entities;

/// <summary>EndPower 이후의 완공 건물만 평가한다. 이번 EndBuilding에 완공될 현장은 다음 요청부터 보인다.</summary>
[UpdateInGroup(typeof(BuildingDecisionGroup))]
internal partial class ModGoalDecisionSystem : SystemBase
{
    protected override void OnCreate() => RequireForUpdate<ModGoalPlan>();

    protected override void OnUpdate()
    {
        var owner = SystemAPI.GetSingletonEntity<ModGoalPlan>();
        var plan = EntityManager.GetComponentData<ModGoalPlan>(owner);
        var goal = World.GetExistingSystemManaged<ContentCatalogInitializationSystem>().Goals.Find(plan.GoalId);
        var counts = ModGoalConditions.BuildingCounts(EntityManager, goal);
        plan.BuildingsReady = true;
        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] >= goal.Buildings[i].Count) continue;
            plan.BuildingsReady = false;
            break;
        }
        plan.Evaluated = true;
        EntityManager.SetComponentData(owner, plan);
    }
}
