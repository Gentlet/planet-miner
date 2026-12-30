using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Transforms;

/// <summary>현재 건물 종료 원본으로 경로와 진행 중 이동 의도를 준비한다. 두 Job은 같은 임시 정거장/현장 자료만 빌린다.</summary>
[UpdateInGroup(typeof(DroneDecisionGroup))]
[UpdateAfter(typeof(DroneStationNetworkDecisionSystem))]
[UpdateBefore(typeof(DroneTaskDecisionSystem))]
public partial struct DroneFlightDecisionSystem : ISystem
{
    private EntityQuery _stations;
    private EntityQuery _sites;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        _stations = SystemAPI.QueryBuilder().WithAll<DroneStation, DroneStationNetworkDecision, GridPosition>().Build();
        _sites = SystemAPI.QueryBuilder().WithAll<ConstructionSite, GridPosition>().Build();
        state.RequireForUpdate<DroneMovementConfig>();
        state.RequireForUpdate<DroneBatteryConfig>();
    }

    // 스케줄링은 managed 경계에 두어 OnUpdate의 Burst 트램펄린에 Job 레이아웃을 내장하지 않는다.
    // 정거장 자료 준비/경로 평가/이동 판단의 실제 계산 Job은 모두 Burst로 유지한다.
    public void OnUpdate(ref SystemState state)
    {
        int siteCount = _sites.CalculateEntityCountWithoutFiltering();
        var construction = SystemAPI.GetComponentLookup<ConstructionSite>(true);
        var requests = DroneRouteKindEnum.None;
        var movementsNeeded = DroneRouteKindEnum.None;
        if (siteCount > 0)
        {
            state.EntityManager.CompleteDependencyBeforeRO<ConstructionSite>();
            requests = ConstructionRequestRoutes(ref state, construction);
            movementsNeeded = ConstructionMovementRoutes(ref state, construction);
        }
        var stationOwners = _stations.ToEntityListAsync(Allocator.TempJob, state.Dependency, out var stationOwnersReady);
        var siteOwners = _sites.ToEntityListAsync(Allocator.TempJob, state.Dependency, out var siteOwnersReady);
        var stations = new NativeList<DroneFlightStation>(Allocator.TempJob);
        var sites = new NativeList<DroneFlightSite>(Allocator.TempJob);
        int maximumStack = SystemAPI.TryGetSingletonBuffer<ItemConfigElement>(out var items, true)
            ? ItemRegistry.GetMaxStack(items, ItemIndex.Drone) : 0;
        int stationCount = _stations.CalculateEntityCountWithoutFiltering();
        var config = SystemAPI.GetSingleton<DroneMovementConfig>();
        // 생성 Job 한 곳에서 채운 후 의존성이 연결된 두 Reader가 같은 스냅샷을 읽는다.
        var returnCharges = requests != DroneRouteKindEnum.None || movementsNeeded != DroneRouteKindEnum.None
            ? new UnsafeParallelHashMap<Entity, float>(siteCount, state.WorldUpdateAllocator) : default;
        var build = new BuildFlightGeometryJob
        {
            StationOwners = stationOwners.AsDeferredJobArray(), SiteOwners = siteOwners.AsDeferredJobArray(),
            Stations = stations, Sites = sites, ReturnCharges = returnCharges, Rate = config.EnergyPerDistance,
            Positions = SystemAPI.GetComponentLookup<GridPosition>(true),
            Footprints = SystemAPI.GetComponentLookup<BuildingFootprint>(true),
            Directions = SystemAPI.GetComponentLookup<Direction>(true),
            Networks = SystemAPI.GetComponentLookup<DroneStationNetworkDecision>(true),
            Demolitions = SystemAPI.GetComponentLookup<PendingBuildingDemolition>(true),
            Preparing = SystemAPI.GetComponentLookup<PreparingStationDemolition>(true),
            Reserved = SystemAPI.GetBufferLookup<DroneStationReservedSlotElement>(true),
            Stamps = SystemAPI.GetComponentLookup<PlacementStamp>(true),
            Construction = construction,
            FuelSlots = SystemAPI.GetComponentLookup<FuelStorageSlots>(true),
            Dedicated = SystemAPI.GetComponentLookup<DroneStationStorage>(true), MaximumStack = maximumStack,
            Items = SystemAPI.GetBufferLookup<StorageSlotElement>(true), Docks = SystemAPI.GetBufferLookup<DockedDroneElement>(true)
        }.Schedule(JobHandle.CombineDependencies(state.Dependency, stationOwnersReady, siteOwnersReady));
        float maximum = SystemAPI.GetSingleton<DroneBatteryConfig>().MaximumCharge;
        var routes = new EvaluateFlightRoutesJob
        {
            SearchCache = requests == DroneRouteKindEnum.ViaSource
                ? new DroneFlightSearchCache(stationCount, siteCount, maximum, config.EnergyPerDistance, state.WorldUpdateAllocator) : default,
            ReturnCharges = returnCharges,
            Stations = stations, Sites = sites, Config = config, Maximum = maximum,
            Positions = SystemAPI.GetComponentLookup<GridPosition>(true),
            Footprints = SystemAPI.GetComponentLookup<BuildingFootprint>(true),
            Directions = SystemAPI.GetComponentLookup<Direction>(true),
            Batteries = SystemAPI.GetComponentLookup<DroneBatteryState>(true),
            Docks = SystemAPI.GetComponentLookup<DroneDocked>(true)
        }.ScheduleParallel(build);
        var movements = new PrepareMovementJob
        {
            SearchCache = movementsNeeded == DroneRouteKindEnum.ViaSource
                ? new DroneFlightSearchCache(stationCount, siteCount, maximum, config.EnergyPerDistance, state.WorldUpdateAllocator) : default,
            ReturnCharges = returnCharges,
            Stations = stations, Sites = sites, Config = config, Maximum = maximum,
            Positions = SystemAPI.GetComponentLookup<GridPosition>(true),
            Footprints = SystemAPI.GetComponentLookup<BuildingFootprint>(true),
            Directions = SystemAPI.GetComponentLookup<Direction>(true),
            Assignments = SystemAPI.GetComponentLookup<DroneTaskAssignment>(true),
            Relocations = SystemAPI.GetComponentLookup<DroneStationRelocation>(true)
        }.ScheduleParallel(build);
        var readers = JobHandle.CombineDependencies(routes, movements);
        var ownerDisposal = JobHandle.CombineDependencies(stationOwners.Dispose(build), siteOwners.Dispose(build));
        state.Dependency = JobHandle.CombineDependencies(stations.Dispose(readers), sites.Dispose(readers), ownerDisposal);
    }

    private DroneRouteKindEnum ConstructionRequestRoutes(ref SystemState state, ComponentLookup<ConstructionSite> sites)
    {
        var needed = DroneRouteKindEnum.None;
        foreach (var value in SystemAPI.Query<RefRO<DroneRouteEvaluationRequest>>().WithAll<DroneRouteEvaluationDecision>())
        {
            ref readonly var request = ref value.ValueRO;
            if (request.IsDropPositionSearch || !IsActiveSite(sites, request.Destination)) continue;
            if (request.Kind == DroneRouteKindEnum.ViaSource) return DroneRouteKindEnum.ViaSource;
            needed = DroneRouteKindEnum.Direct;
        }
        return needed;
    }

    private DroneRouteKindEnum ConstructionMovementRoutes(ref SystemState state, ComponentLookup<ConstructionSite> sites)
    {
        var needed = DroneRouteKindEnum.None;
        var assignments = SystemAPI.GetComponentLookup<DroneTaskAssignment>(true);
        state.EntityManager.CompleteDependencyBeforeRO<DroneTaskAssignment>();
        foreach (var link in SystemAPI.Query<RefRO<DroneWorkerAssignment>>()
                     .WithAll<DroneWorker, DroneMovementDecision, DroneMovementState>()
                     .WithAll<DroneMovementResult, LocalTransform, DroneBatteryState>().WithNone<DroneDocked, DroneStationRelocation>())
        {
            if (!assignments.TryGetComponent(link.ValueRO.Assignment, out var task)) continue;
            if (task.State == DroneTaskAssignmentStateEnum.AwaitingCollection ||
                task.State == DroneTaskAssignmentStateEnum.AwaitingDelivery ||
                task.State == DroneTaskAssignmentStateEnum.Retargeting || DroneSchedulingUtility.IsTerminal(task.State)) continue;
            if (task.NextAction == DroneActionKindEnum.DropCargo || !IsActiveSite(sites, task.Destination)) continue;
            if (IsCollecting(task)) return DroneRouteKindEnum.ViaSource;
            needed = DroneRouteKindEnum.Direct;
        }
        return needed;
    }

    private static bool IsActiveSite(ComponentLookup<ConstructionSite> sites, Entity destination) =>
        sites.TryGetComponent(destination, out var site) && (site.Flags & ConstructionSiteFlags.Cancelled) == 0;

    private static bool IsCollecting(in DroneTaskAssignment assignment) =>
        assignment.NextAction == DroneActionKindEnum.CollectFromStorage ||
        assignment.NextAction == DroneActionKindEnum.RecoverWorldItem ||
        (assignment.NextAction == DroneActionKindEnum.DemolishBuilding && assignment.ItemType != ItemIndex.None);

    private static float ReturnCharge(UnsafeParallelHashMap<Entity, float> charges, Entity destination) =>
        charges.IsCreated && charges.TryGetValue(destination, out float charge) ? charge : 0f;

    [BurstCompile]
    private struct BuildFlightGeometryJob : IJob
    {
        [ReadOnly] public NativeArray<Entity> StationOwners;
        [ReadOnly] public NativeArray<Entity> SiteOwners;
        public NativeList<DroneFlightStation> Stations;
        public NativeList<DroneFlightSite> Sites;
        public UnsafeParallelHashMap<Entity, float> ReturnCharges;
        public float Rate;
        [ReadOnly] public ComponentLookup<GridPosition> Positions;
        [ReadOnly] public ComponentLookup<BuildingFootprint> Footprints;
        [ReadOnly] public ComponentLookup<Direction> Directions;
        [ReadOnly] public ComponentLookup<DroneStationNetworkDecision> Networks;
        [ReadOnly] public ComponentLookup<PendingBuildingDemolition> Demolitions;
        [ReadOnly] public ComponentLookup<PreparingStationDemolition> Preparing;
        [ReadOnly] public BufferLookup<DroneStationReservedSlotElement> Reserved;
        [ReadOnly] public ComponentLookup<PlacementStamp> Stamps;
        [ReadOnly] public ComponentLookup<ConstructionSite> Construction;
        [ReadOnly] public ComponentLookup<DroneStationStorage> Dedicated;
        public int MaximumStack;
        [ReadOnly] public ComponentLookup<FuelStorageSlots> FuelSlots;
        [ReadOnly] public BufferLookup<StorageSlotElement> Items;
        [ReadOnly] public BufferLookup<DockedDroneElement> Docks;

        public void Execute()
        {
            for (int i = 0; i < StationOwners.Length; i++)
            {
                Entity entity = StationOwners[i];
                if (Demolitions.HasComponent(entity))
                {
                    continue;
                }
                int2 anchor = Positions[entity].Value;
                float2 position = anchor;
                if (Footprints.TryGetComponent(entity, out var footprint))
                {
                    var direction = BuildingFootprintUtility.GetFootprintDirection(Directions, entity);
                    position += (float2)footprint.GetEffectiveSize(direction) * 0.5f;
                }
                var network = Networks[entity];
                bool canDock = !network.ChargingUnavailable && Docks.HasBuffer(entity) && !Preparing.HasComponent(entity);
                bool canStore = false;
                if (canDock && MaximumStack > 0 && Dedicated.TryGetComponent(entity, out var dedicated) &&
                    Items.TryGetBuffer(entity, out var items))
                {
                    int total = FuelSlots.TryGetComponent(entity, out var fuel) ? fuel.Start : items.Length;
                    Reserved.TryGetBuffer(entity, out var reservations);
                    canStore = StationStorageUtility.CanStoreDrone(items, reservations, total, dedicated.DedicatedSlotCount, MaximumStack);
                }
                bool hasStamp = Stamps.TryGetComponent(entity, out var stamp);
                Stations.Add(new DroneFlightStation
                {
                    Entity = entity, Network = network.RepresentativeStation,
                    Bounds = network.ActivityBounds, Position = position, Anchor = anchor,
                    HasStamp = hasStamp, Stamp = stamp,
                    CanDock = canDock, CanStore = canStore
                });
            }
            for (int i = 0; i < SiteOwners.Length; i++)
            {
                Entity entity = SiteOwners[i];
                if ((Construction[entity].Flags & ConstructionSiteFlags.Cancelled) != 0)
                {
                    continue;
                }
                int2 anchor = Positions[entity].Value;
                float2 center = anchor;
                if (Footprints.TryGetComponent(entity, out var footprint))
                {
                    int2 size = footprint.GetEffectiveSize(BuildingFootprintUtility.GetFootprintDirection(Directions, entity));
                    center += (float2)size * 0.5f;
                    Sites.Add(new DroneFlightSite { Anchor = anchor, Size = size });
                }
                if (ReturnCharges.IsCreated)
                    ReturnCharges.Add(entity, DroneFlightPlanningUtility.ConstructionReturnCharge(center, Stations, Rate));
            }
        }
    }

    [BurstCompile]
    private partial struct EvaluateFlightRoutesJob : IJobEntity
    {
        [ReadOnly] public NativeList<DroneFlightStation> Stations;
        [ReadOnly] public NativeList<DroneFlightSite> Sites;
        [ReadOnly] public UnsafeParallelHashMap<Entity, float> ReturnCharges;
        public DroneFlightSearchCache SearchCache;
        public DroneMovementConfig Config;
        public float Maximum;
        [ReadOnly] public ComponentLookup<GridPosition> Positions;
        [ReadOnly] public ComponentLookup<BuildingFootprint> Footprints;
        [ReadOnly] public ComponentLookup<Direction> Directions;
        [ReadOnly] public ComponentLookup<DroneBatteryState> Batteries;
        [ReadOnly] public ComponentLookup<DroneDocked> Docks;

        private void Execute(in DroneRouteEvaluationRequest request, ref DroneRouteEvaluationDecision decision)
        {
            decision = default;
            if (!Batteries.TryGetComponent(request.Worker, out var battery))
            {
                return;
            }
            var result = new DroneRouteEvaluationResult
            {
                EvaluationRevision = request.EvaluationRevision,
                Status = DroneRouteEvaluationStatusEnum.Unreachable
            };
            float2 destination;
            if (request.IsDropPositionSearch)
            {
                if (!DroneFlightPlanningUtility.TryFindDrop(request.OriginPosition.xy, Stations, Sites, out var drop))
                {
                    decision = new DroneRouteEvaluationDecision { Ready = true, Result = result };
                    return;
                }
                destination = drop;
                result.HasDropPosition = true;
                result.DropPosition = drop;
            }
            else if (!DroneTargetPointUtility.TryGetTargetPoint(request.Destination, Positions, Footprints, Directions, out destination))
            {
                decision = new DroneRouteEvaluationDecision { Ready = true, Result = result };
                return;
            }
            float returnCharge = request.IsDropPositionSearch ? 0f : ReturnCharge(ReturnCharges, request.Destination);
            double charge = battery.AvailableFlightCharge;
            DroneFlightPlan plan;
            if (request.Kind == DroneRouteKindEnum.ViaSource)
            {
                if (!DroneTargetPointUtility.TryGetTargetPoint(request.Source, Positions, Footprints, Directions, out var source))
                {
                    decision = new DroneRouteEvaluationDecision { Ready = true, Result = result };
                    return;
                }
                plan = DroneFlightPlanningUtility.PlanViaSource(request.OriginPosition.xy, source, destination,
                    charge, Maximum, Config.EnergyPerDistance, Stations, returnCharge, SearchCache);
            }
            else
            {
                plan = DroneFlightPlanningUtility.Plan(request.OriginPosition.xy, destination,
                    charge, Maximum, Config.EnergyPerDistance, Stations, returnCharge);
            }
            result.Status = plan.Status;
            bool needsDockAtOrigin = false;
            if (request.Kind == DroneRouteKindEnum.Direct && !request.IsDropPositionSearch)
            {
                result.Status = GetRetargetDepartureStatus(request, plan, out needsDockAtOrigin);
            }
            if (result.Status == DroneRouteEvaluationStatusEnum.Reachable)
            {
                result.TotalDistance = plan.Distance;
            }
            decision = new DroneRouteEvaluationDecision
            {
                Ready = true, Result = result, NeedsDockAtOrigin = needsDockAtOrigin
            };
        }

        private DroneRouteEvaluationStatusEnum GetRetargetDepartureStatus(in DroneRouteEvaluationRequest request,
            in DroneFlightPlan plan, out bool needsDockAtOrigin)
        {
            needsDockAtOrigin = false;
            Entity originCharger = plan.GetChargingStationAtOrigin(request.OriginPosition.xy);
            if (originCharger == Entity.Null)
            {
                return plan.Status;
            }
            if (Docks.TryGetComponent(request.Worker, out var docked))
            {
                return docked.Station == originCharger ? DroneRouteEvaluationStatusEnum.WaitingForEnergy : plan.Status;
            }

            // 정박 해제 뒤 이 경로로 다시 정박할 수 있다. 곧바로 이동할 대안이 있으면 그쪽을 우선한다.
            needsDockAtOrigin = true;
            return plan.Status;
        }
    }

    [BurstCompile]
    [WithNone(typeof(DroneDocked))]
    private partial struct PrepareMovementJob : IJobEntity
    {
        [ReadOnly] public NativeList<DroneFlightStation> Stations;
        [ReadOnly] public NativeList<DroneFlightSite> Sites;
        [ReadOnly] public UnsafeParallelHashMap<Entity, float> ReturnCharges;
        public DroneFlightSearchCache SearchCache;
        public DroneMovementConfig Config;
        public float Maximum;
        [ReadOnly] public ComponentLookup<GridPosition> Positions;
        [ReadOnly] public ComponentLookup<BuildingFootprint> Footprints;
        [ReadOnly] public ComponentLookup<Direction> Directions;
        [ReadOnly] public ComponentLookup<DroneTaskAssignment> Assignments;
        [ReadOnly] public ComponentLookup<DroneStationRelocation> Relocations;

        private void Execute(Entity entity, in DroneWorker worker, in LocalTransform transform, in DroneBatteryState battery,
            in DroneWorkerAssignment link, in DroneMovementState movement, in DroneMovementResult previous,
            ref DroneMovementDecision decision)
        {
            // 재배치 개체의 의도는 전용 Decision만 작성한다. 실제 이동 Writer는 공유한다.
            if (Relocations.HasComponent(entity)) return;
            decision = new DroneMovementDecision { Ready = true, Target = transform.Position.xy };
            double charge = battery.AvailableFlightCharge;
            bool hasAssignment = Assignments.TryGetComponent(link.Assignment, out var assignment);
            bool failureSettled = !hasAssignment || assignment.Revision != previous.AssignmentRevision ||
                assignment.State == DroneTaskAssignmentStateEnum.Retargeting || DroneSchedulingUtility.IsTerminal(assignment.State);
            decision.ClearFailure = failureSettled;
            if (hasAssignment)
            {
                if (assignment.State == DroneTaskAssignmentStateEnum.AwaitingCollection ||
                    assignment.State == DroneTaskAssignmentStateEnum.AwaitingDelivery)
                {
                    decision.Assignment = link.Assignment;
                    decision.AssignmentRevision = assignment.Revision;
                    decision.Action = assignment.NextAction;
                    if (assignment.State == DroneTaskAssignmentStateEnum.AwaitingCollection)
                    {
                        // 도착의 공개와 픽업 시작은 다르다. 0 배터리는 새 픽업 대신 기존 중단/귀환 정산으로 보낸다.
                        if (charge <= 0d)
                        {
                            decision.Failure = DroneMovementFailureEnum.EnergyUnavailable;
                            PrepareReturn(transform.Position.xy, charge, link.Assignment, assignment, previous, ref decision);
                            return;
                        }
                        if (!DroneTargetPointUtility.TryGetTargetPoint(assignment.Source, Positions, Footprints, Directions, out var source) ||
                            math.any(transform.Position.xy != source))
                        {
                            decision.Failure = DroneMovementFailureEnum.InvalidGoal;
                            PrepareReturn(transform.Position.xy, charge, link.Assignment, assignment, previous, ref decision);
                            return;
                        }
                    }
                    decision.Purpose = DroneFlightPurposeEnum.AwaitingAction;
                    return;
                }
            }
            bool continuingEmergencyReturn = !movement.IsNormalReturn && movement.ReturnStation != Entity.Null;
            bool canStartNormalReturn = charge > 0d && !continuingEmergencyReturn && failureSettled &&
                (!hasAssignment || assignment.State == DroneTaskAssignmentStateEnum.Retargeting || DroneSchedulingUtility.IsTerminal(assignment.State));
            bool needsReturn = continuingEmergencyReturn ||
                (previous.Failure != DroneMovementFailureEnum.None && !failureSettled) || charge <= 0d;
            bool chargingStationActive = false;
            if (movement.ChargingStation != Entity.Null && (!movement.IsNormalReturn || charge <= 0d))
            {
                for (int i = 0; i < Stations.Length; i++)
                {
                    if (Stations[i].Entity == movement.ChargingStation)
                    {
                        if (movement.IsNormalReturn && math.any(transform.Position.xy != Stations[i].Position)) break;
                        if (!Stations[i].CanDock)
                        {
                            // 미정박 작업기도 새 Dock이 필요하다. 경유지가 입항을 닫으면 현재 에너지로 경로를 다시 판단한다.
                            break;
                        }
                        chargingStationActive = true;
                        if (charge <= 0d || canStartNormalReturn || (previous.Failure != DroneMovementFailureEnum.None && !failureSettled))
                        {
                            decision.Purpose = DroneFlightPurposeEnum.WaitingForCharge;
                            decision.Station = movement.ChargingStation;
                            return;
                        }
                        if (!hasAssignment)
                        {
                            return;
                        }
                        if (assignment.State == DroneTaskAssignmentStateEnum.Retargeting ||
                            DroneSchedulingUtility.IsTerminal(assignment.State))
                        {
                            return;
                        }
                        needsReturn = false;
                        break;
                    }
                }
            }
            if (canStartNormalReturn)
            {
                // 작업 선택보다 앞선 순수 fallback이다. Reservation이 배정/경로 대기와 경합을 중재한다.
                PrepareNormalReturn(transform.Position.xy, battery, movement.ReturnStation, ref decision);
                return;
            }
            if (needsReturn)
            {
                PrepareReturn(transform.Position.xy, charge, link.Assignment, assignment, previous, ref decision,
                    movement.ReturnStation, continuingEmergencyReturn);
                return;
            }
            if (!hasAssignment)
            {
                return;
            }
            if (assignment.State == DroneTaskAssignmentStateEnum.Retargeting ||
                DroneSchedulingUtility.IsTerminal(assignment.State))
            {
                return;
            }
            decision.Assignment = link.Assignment;
            decision.AssignmentRevision = assignment.Revision;
            decision.Action = assignment.NextAction;
            bool collecting = IsCollecting(assignment);
            Entity goal = collecting ? assignment.Source : assignment.Destination;
            float2 destination;
            bool valid;
            if (assignment.NextAction == DroneActionKindEnum.DropCargo)
            {
                destination = assignment.DropPosition;
                valid = !DroneFlightPlanningUtility.IsInsideSite(Sites, assignment.DropPosition);
            }
            else
            {
                valid = DroneTargetPointUtility.TryGetTargetPoint(goal, Positions, Footprints, Directions, out destination);
            }
            if (!valid)
            {
                decision.Failure = DroneMovementFailureEnum.InvalidGoal;
                PrepareReturn(transform.Position.xy, charge, link.Assignment, assignment, previous, ref decision);
                return;
            }
            DroneFlightPlan plan;
            float returnCharge = 0f;
            if (collecting &&
                DroneTargetPointUtility.TryGetTargetPoint(assignment.Destination, Positions, Footprints, Directions, out var delivery))
            {
                returnCharge = ReturnCharge(ReturnCharges, assignment.Destination);
                plan = DroneFlightPlanningUtility.PlanViaSource(transform.Position.xy, destination, delivery,
                    charge, Maximum, Config.EnergyPerDistance, Stations, returnCharge, SearchCache);
            }
            else
            {
                returnCharge = !collecting && assignment.NextAction != DroneActionKindEnum.DropCargo
                    ? ReturnCharge(ReturnCharges, goal) : 0f;
                plan = DroneFlightPlanningUtility.Plan(transform.Position.xy, destination,
                    charge, Maximum, Config.EnergyPerDistance, Stations, returnCharge);
            }
            if (plan.Status != DroneRouteEvaluationStatusEnum.Reachable)
            {
                if (chargingStationActive)
                {
                    // 실제 접속 전 슬롯/충전 공급 대기는 작업 중단이 아니다. 정거장 소실과 구분한다.
                    decision.Purpose = DroneFlightPurposeEnum.WaitingForCharge;
                    decision.Station = movement.ChargingStation;
                    return;
                }
                decision.Failure = DroneMovementFailureEnum.EnergyUnavailable;
                PrepareReturn(transform.Position.xy, charge, link.Assignment, assignment, previous, ref decision);
                return;
            }
            decision.Target = plan.NextPosition;
            decision.RequiredChargeAtTarget = plan.RequiredChargeAtTarget;
            decision.IsConstructionFlight = returnCharge > 0f;
            decision.Station = plan.ChargingStation;
            decision.Purpose = plan.ChargingStation == Entity.Null ? DroneFlightPurposeEnum.Task : DroneFlightPurposeEnum.ChargingStop;
        }

        private void PrepareNormalReturn(float2 origin, in DroneBatteryState battery, Entity previousStation,
            ref DroneMovementDecision decision)
        {
            float charge = battery.CurrentCharge;
            double planningCharge = battery.AvailableFlightCharge;
            int stationIndex = DroneFlightPlanningUtility.PlanReturn(origin, Stations, planningCharge, Maximum,
                Config.EnergyPerDistance, out var plan, allowChargingOnlyFallback: charge < Maximum);
            if (stationIndex < 0)
            {
                // 완충 기체가 정박 정거장에는 도달할 수 있다면 수납 공간을 기다린다.
                if (charge >= Maximum && DroneFlightPlanningUtility.PlanChargingReturn(origin, Stations,
                        charge, Maximum, Config.EnergyPerDistance, out _) >= 0)
                {
                    decision.Purpose = DroneFlightPurposeEnum.WaitingForStation;
                    return;
                }
                int recoveryStation = DroneFlightPlanningUtility.FindReturnStation(origin, Stations, previousStation);
                SetDirectReturn(recoveryStation, DroneFlightPurposeEnum.NormalReturn, ref decision);
                return;
            }
            decision.Purpose = DroneFlightPurposeEnum.NormalReturn;
            decision.Target = plan.NextPosition;
            decision.Station = plan.ChargingStation == Entity.Null ? Stations[stationIndex].Entity : plan.ChargingStation;
        }

        private void PrepareReturn(float2 origin, double charge, Entity assignmentEntity, in DroneTaskAssignment assignment,
            in DroneMovementResult previous, ref DroneMovementDecision decision, Entity previousStation = default,
            bool continuingEmergencyReturn = false)
        {
            if (assignmentEntity != Entity.Null)
            {
                if (decision.Failure == DroneMovementFailureEnum.None && previous.Failure == DroneMovementFailureEnum.None)
                {
                    decision.Failure = DroneMovementFailureEnum.EnergyUnavailable;
                }
                decision.Assignment = assignmentEntity;
                decision.AssignmentRevision = assignment.Revision;
                decision.Action = assignment.NextAction;
            }
            if (charge > 0d && !continuingEmergencyReturn)
            {
                // 양수 배터리의 작업 중단은 현재 위치에서 기존 Lifecycle 정산을 기다린다.
                // 정상 귀환 선택을 앞당겨 다음 작업/적재 재배정의 우선권을 빼앗지 않는다.
                decision.Purpose = DroneFlightPurposeEnum.None;
                return;
            }
            int station = DroneFlightPlanningUtility.FindReturnStation(origin, Stations, previousStation);
            SetDirectReturn(station, DroneFlightPurposeEnum.EmergencyReturn, ref decision);
        }

        private void SetDirectReturn(int stationIndex, DroneFlightPurposeEnum purpose, ref DroneMovementDecision decision)
        {
            if (stationIndex < 0)
            {
                decision.Purpose = DroneFlightPurposeEnum.WaitingForStation;
                return;
            }
            decision.Purpose = purpose;
            decision.Station = Stations[stationIndex].Entity;
            decision.Target = Stations[stationIndex].Position;
        }
    }
}
