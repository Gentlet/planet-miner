using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>검증된 한 이동 구간의 실제 거리만 소비한다. 위치/격자/렌더와 배터리는 이 Job이 함께 갱신한다.</summary>
[UpdateInGroup(typeof(DroneExecutionGroup))]
public partial struct DroneMovementExecutionSystem : ISystem
{
    private EntityQuery _candidates;
    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        _candidates = SystemAPI.QueryBuilder().WithAll<DroneTaskInvalidationDecisionElement>().Build();
        state.RequireForUpdate(_candidates);
        state.RequireForUpdate<DroneMovementConfig>();
        state.RequireForUpdate<DroneBatteryConfig>();
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        state.Dependency = new MoveDronesJob
        {
            Config = SystemAPI.GetSingleton<DroneMovementConfig>(), DeltaTime = SystemAPI.Time.DeltaTime,
            MaximumCharge = SystemAPI.GetSingleton<DroneBatteryConfig>().MaximumCharge,
            Candidates = _candidates.GetSingletonEntity(),
            Invalidations = SystemAPI.GetBufferLookup<DroneTaskInvalidationDecisionElement>(true),
            ReturnReservations = SystemAPI.GetBufferLookup<DroneReturnReservationElement>(true),
            Relocations = SystemAPI.GetComponentLookup<DroneStationRelocation>(true),
            RelocationMembers = SystemAPI.GetBufferLookup<DroneStationRelocationMemberElement>(true),
            PostTransforms = SystemAPI.GetComponentLookup<PostTransformMatrix>(true)
        }.ScheduleParallel(state.Dependency);
    }

    [BurstCompile]
    [WithNone(typeof(DroneDocked))]
    private partial struct MoveDronesJob : IJobEntity
    {
        public DroneMovementConfig Config;
        public float DeltaTime;
        public float MaximumCharge;
        public Entity Candidates;
        [ReadOnly] public BufferLookup<DroneTaskInvalidationDecisionElement> Invalidations;
        [ReadOnly] public BufferLookup<DroneReturnReservationElement> ReturnReservations;
        [ReadOnly] public ComponentLookup<DroneStationRelocation> Relocations;
        [ReadOnly] public BufferLookup<DroneStationRelocationMemberElement> RelocationMembers;
        [ReadOnly] public ComponentLookup<PostTransformMatrix> PostTransforms;

        private void Execute(Entity entity, in DroneWorker worker, in DroneWorkerAssignment link, in DroneMovementDecision decision,
            ref LocalTransform transform, ref GridPosition position, ref LocalToWorld world,
            ref DroneBatteryState battery, ref DroneActivityState activity,
            ref DroneMovementState movement, ref DroneMovementResult result)
        {
            bool normalReturn = decision.Purpose == DroneFlightPurposeEnum.NormalReturn;
            bool emergencyReturn = decision.Purpose == DroneFlightPurposeEnum.EmergencyReturn;
            bool returning = normalReturn || emergencyReturn;
            bool sameLeg = returning
                ? movement.ReturnStation == decision.Station && movement.IsNormalReturn == normalReturn
                : movement.PendingLeg.Matches(decision);
            double carriedDistance = sameLeg ? movement.PendingDistance : 0d;
            movement.PendingDistance = 0d;
            movement.PendingLeg = default;
            if (!decision.Ready)
            {
                return;
            }
            if (decision.RelocationDestination != Entity.Null &&
                Relocations.TryGetComponent(entity, out var relocation) &&
                RelocationMembers[relocation.Task][relocation.MemberIndex].Destination != decision.RelocationDestination)
            {
                movement = default;
                result = default;
                activity.Activity = DroneActivityKind.Idle;
                return;
            }
            // 이번 틱 승인된 취소만 멈춘다. 다음 판단에서 빈 드론 재배차/화물 복구를 재개한다.
            var invalidations = Invalidations[Candidates];
            foreach (var invalidation in invalidations)
            {
                if (invalidation.Kind == DroneTaskInvalidationDecisionKindEnum.CancelAssignment &&
                    invalidation.Target == link.Assignment)
                {
                    movement = default;
                    result = default;
                    activity.Activity = DroneActivityKind.Idle;
                    return;
                }
            }
            if (ReturnReservations.TryGetBuffer(Candidates, out var reservations))
            {
                for (int i = 0; i < reservations.Length; i++)
                {
                    if (reservations[i].Worker != entity)
                    {
                        continue;
                    }
                    if (!reservations[i].PreserveArrival)
                    {
                        movement = default;
                        activity.Activity = DroneActivityKind.Idle;
                        if (decision.ClearFailure) result = default;
                    }
                    return;
                }
            }
            if (decision.Purpose == DroneFlightPurposeEnum.Task || decision.Purpose == DroneFlightPurposeEnum.ChargingStop)
            {
                for (int i = 0; i < invalidations.Length; i++)
                {
                    var invalidation = invalidations[i];
                    if (invalidation.Kind == DroneTaskInvalidationDecisionKindEnum.InvalidateAssignment &&
                        invalidation.Target == decision.Assignment && invalidation.AssignmentRevision == decision.AssignmentRevision)
                    {
                        // 같은 틱 Task Decision의 무효화 의도를 재사용한다. 철거/비활성/소유권 검사를 이동 Job에 복제하지 않는다.
                        activity.Activity = DroneActivityKind.Idle;
                        return;
                    }
                }
            }
            if (decision.ClearFailure)
            {
                result = default;
            }
            if (decision.Failure != DroneMovementFailureEnum.None)
            {
                result = new DroneMovementResult
                {
                    Assignment = decision.Assignment, AssignmentRevision = decision.AssignmentRevision,
                    Action = decision.Action, Failure = decision.Failure
                };
            }
            if (decision.Purpose == DroneFlightPurposeEnum.None)
            {
                movement = default;
                activity.Activity = DroneActivityKind.Idle;
                return;
            }
            if (decision.Purpose == DroneFlightPurposeEnum.AwaitingAction)
            {
                activity.Activity = DroneActivityKind.Acting;
                return;
            }
            if (decision.Purpose == DroneFlightPurposeEnum.WaitingForCharge)
            {
                movement.ChargingStation = decision.Station;
                activity.Activity = DroneActivityKind.WaitingForCharge;
                return;
            }
            if (decision.Purpose == DroneFlightPurposeEnum.WaitingForStation)
            {
                movement = default;
                activity.Activity = DroneActivityKind.Idle;
                return;
            }
            movement.IsNormalReturn = normalReturn;
            movement.ReturnStation = returning ? decision.Station : Entity.Null;
            movement.ChargingStation = Entity.Null;
            float2 origin = transform.Position.xy;
            float speed = emergencyReturn ? Config.EmergencySpeed : Config.Speed;
            double timeBudget = carriedDistance + math.max(0d, (double)DeltaTime) * speed;
            bool preservePrecision = decision.IsConstructionFlight || normalReturn || battery.FlightChargeRemainder > 0d;
            double available = preservePrecision ? battery.AvailableFlightCharge : battery.CurrentCharge;
            double poweredDistance = emergencyReturn ? double.PositiveInfinity : available / Config.EnergyPerDistance;
            // 계획이 승인한 구간은 같은 float 비용으로 정산한다. 잔량을 거리로 역산할 때 생기는 반올림으로 도착을 막지 않는다.
            bool fundedLeg = !emergencyReturn && PlannedEnergyCost(origin, decision.Target) <= available;
            double budget = fundedLeg ? timeBudget : math.min(timeBudget, poweredDistance);
            float2 next = PositionWithinBudget(origin, decision.Target, budget, out double moved);
            double nextCharge = available;
            if (!emergencyReturn)
            {
                double cost = fundedLeg ? PlannedEnergyCost(origin, next) : moved * Config.EnergyPerDistance;
                nextCharge = math.max(0d, available - cost);
                if (!preservePrecision) nextCharge = (float)nextCharge;
            }
            // 반올림된 중간 좌표로 우회하면 현재 구간이나 수집 후 납품에 필요한 전력이 모자랄 수 있다.
            if (fundedLeg && math.any(next != origin) && math.any(next != decision.Target) &&
                nextCharge - PlannedEnergyCost(next, decision.Target) < decision.RequiredChargeAtTarget)
            {
                next = origin;
                moved = 0d;
                nextCharge = available;
            }
            double cellX = math.floor((double)next.x);
            double cellY = math.floor((double)next.y);
            if (cellX < int.MinValue || cellX > int.MaxValue || cellY < int.MinValue || cellY > int.MaxValue)
            {
                result = new DroneMovementResult
                {
                    Assignment = decision.Assignment, AssignmentRevision = decision.AssignmentRevision,
                    Action = decision.Action, Failure = DroneMovementFailureEnum.InvalidGoal
                };
                return;
            }
            if (math.any(next != decision.Target))
            {
                // 연료 한도까지 이동한 뒤 남은 전력으로 다음 좌표를 기록할 수 없으면 다음 틱부터 비상 귀환한다.
                if (normalReturn && !fundedLeg && poweredDistance <= timeBudget &&
                    math.all(PositionWithinBudget(next, decision.Target, nextCharge / Config.EnergyPerDistance, out _) == next))
                {
                    movement.IsNormalReturn = false;
                }
                else
                {
                    movement.PendingDistance = budget - moved;
                    if (!returning && movement.PendingDistance > 0d)
                    {
                        movement.PendingLeg = new DroneFlightLeg(decision);
                    }
                }
            }
            if (!emergencyReturn)
            {
                battery.CurrentCharge = preservePrecision
                    ? PowerFrameUtility.RoundEnergyDown(nextCharge, MaximumCharge) : (float)nextCharge;
                battery.FlightChargeRemainder = nextCharge - battery.CurrentCharge;
            }
            transform.Position = new float3(next, transform.Position.z);
            position.Value = new int2((int)cellX, (int)cellY);
            var post = PostTransforms.TryGetComponent(entity, out var postTransform) ? postTransform.Value : float4x4.identity;
            world.Value = math.mul(transform.ToMatrix(), post);
            activity.Activity = DroneActivityKind.Moving;
            if (math.all(next == decision.Target))
            {
                if (decision.Purpose == DroneFlightPurposeEnum.Task)
                {
                    result = new DroneMovementResult
                    {
                        Assignment = decision.Assignment, AssignmentRevision = decision.AssignmentRevision,
                        Action = decision.Action, Arrived = true
                    };
                    activity.Activity = DroneActivityKind.Acting;
                }
                else
                {
                    // 도착만 기록한다. 정박/수납 요청은 다음 Decision이 기존 정거장 소유자에게 전달한다.
                    movement.ChargingStation = decision.Station;
                    movement.ReturnStation = Entity.Null;
                    activity.Activity = normalReturn && battery.CurrentCharge >= MaximumCharge
                        ? DroneActivityKind.Idle : DroneActivityKind.WaitingForCharge;
                }
            }
        }

        private float PlannedEnergyCost(float2 origin, float2 target) => math.distance(origin, target) * Config.EnergyPerDistance;

        private static float2 PositionWithinBudget(float2 origin, float2 target, double budget, out double moved)
        {
            double2 direction = (double2)target - origin;
            double distance = math.length(direction);
            if (distance <= budget)
            {
                moved = distance;
                return target;
            }

            // 다음 float 좌표까지 한 틱보다 더 걸릴 수 있다. 실제로 이동한 거리만 차감한다.
            float2 next = (float2)((double2)origin + direction * (budget / distance));
            moved = math.distance((double2)origin, (double2)next);
            if (moved > budget)
            {
                float2 outside = next;
                next = origin;
                moved = 0d;
                while (true)
                {
                    float2 middle = math.lerp(next, outside, 0.5f);
                    if (math.all(middle == next) || math.all(middle == outside))
                    {
                        break;
                    }
                    double candidateDistance = math.distance((double2)origin, (double2)middle);
                    if (candidateDistance <= budget)
                    {
                        next = middle;
                        moved = candidateDistance;
                    }
                    else
                    {
                        outside = middle;
                    }
                }
            }
            return next;
        }
    }
}
