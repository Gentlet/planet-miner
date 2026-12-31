using Unity.Burst;
using Unity.Entities;

/// <summary>EndBuilding 원본의 요청별 자격을 병렬 판단한다. 실물/슬롯을 선점하지 않는다.</summary>
[UpdateInGroup(typeof(DroneDecisionGroup))]
public partial struct DroneStationLifecycleDecisionSystem : ISystem
{
    private EntityQueryMask _stationMask;
    private EntityQueryMask _workerMask;
    private DroneStationEligibility _eligibility;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        DroneStationEligibility.CreateMasks(ref state, out _stationMask, out _workerMask);
        _eligibility = DroneStationEligibility.Create(ref state, _stationMask, _workerMask);
        state.RequireForUpdate<PrefabDatabaseReady>();
        state.RequireForUpdate<DroneBatteryConfig>();
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        _eligibility.Update(ref state);
        state.Dependency = new DroneStationLifecycleDecisionJob
        {
            Eligibility = _eligibility,
            Automatic = SystemAPI.GetComponentLookup<DroneAutomaticStationRequest>(true),
            RelocationRequests = SystemAPI.GetComponentLookup<DroneStationRelocationRequest>(true),
            MaximumCharge = SystemAPI.GetSingleton<DroneBatteryConfig>().MaximumCharge
        }.ScheduleParallel(state.Dependency);
    }
}

[BurstCompile]
internal partial struct DroneStationLifecycleDecisionJob : IJobEntity
{
    [Unity.Collections.ReadOnly] public DroneStationEligibility Eligibility;
    [Unity.Collections.ReadOnly] public ComponentLookup<DroneAutomaticStationRequest> Automatic;
    [Unity.Collections.ReadOnly] public ComponentLookup<DroneStationRelocationRequest> RelocationRequests;
    public float MaximumCharge;

    public void Execute(Entity entity, in DroneStationRequest request, ref DroneStationDecision decision)
    {
        bool relocationRequest = RelocationRequests.HasComponent(entity);
        bool automaticRequest = Automatic.HasComponent(entity);
        var status = automaticRequest && relocationRequest
            ? DroneStationRequestStatus.Rejected
            : Eligibility.Validate(request, MaximumCharge, automaticRequest || relocationRequest, relocationRequest);
        if (relocationRequest && status == DroneStationRequestStatus.Applied &&
            request.Operation is DroneStationOperation.ActivateStored or DroneStationOperation.Activate)
        {
            // 자격 검사를 통과한 이관 요청은 유효한 멤버가 있다. 새 요청은 이후 Relocation Apply에서 명부에 기록한다.
            // 명부에 있던 요청은 최초 출발 기체들의 경로 또는 경유지 충전을 다시 확인하도록 결과를 돌려준다.
            var member = Eligibility.Members[request.RelocationTask][request.RelocationMemberIndex];
            if (member.Request == entity)
            {
                status = DroneStationRequestStatus.Busy;
            }
        }
        decision = new DroneStationDecision
        {
            ActivationOptionOwner = decision.ActivationOptionOwner,
            IdlePlan = decision.IdlePlan,
            Eligible = status == DroneStationRequestStatus.Applied, Status = status, SlotIndex = -1,
            IsRelocationRequest = relocationRequest, IsAutomaticRequest = automaticRequest
        };
    }
}
