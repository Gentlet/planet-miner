using NUnit.Framework;
using PlanetMiner.Tests;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

public class DroneConstructionReturnTests : EcsWorldTestFixture
{
    [TestCase(false)]
    [TestCase(true)]
    public void BentRoute_WithCollinearChargingStop_KeepsExactBudgetThroughPickup(bool useCache)
    {
        var origin = float2.zero;
        var pickup = new float2(8f, 16f);
        var site = new float2(16f, 0f);
        using var stations = new NativeList<DroneFlightStation>(2, Allocator.Temp);
        stations.Add(new DroneFlightStation { Entity = _station, Position = origin, CanDock = true });
        stations.Add(new DroneFlightStation { Entity = Station(7), Position = new float2(7f, 14f), CanDock = true });
        using var cache = useCache ? new DroneFlightSearchCache(2, 1, 100f, 1f, Allocator.Temp) : default;
        float reserve = DroneFlightPlanningUtility.ConstructionReturnCharge(site, stations, 1f);
        double cost = (double)math.distance(origin, pickup) + math.distance(pickup, site) + reserve;
        Assert.AreEqual(cost, (double)(float)cost);
        var plan = DroneFlightPlanningUtility.PlanViaSource(origin, pickup, site, (float)cost, 100f, 1f, stations, reserve, cache);
        Assert.AreEqual(DroneRouteEvaluationStatusEnum.Reachable, plan.Status);
        Assert.AreEqual(pickup, plan.NextPosition);
        Assert.AreEqual(Entity.Null, plan.ChargingStation);
        Assert.AreEqual((double)reserve, plan.RemainingCharge);
        Assert.AreEqual((double)math.distance(pickup, site) + reserve, plan.RequiredChargeAtTarget);
    }

    [Test]
    public void ConstructionAt144HzPaysForTheRecordedDisplacementOnADiagonal()
    {
        const float deltaTime = 1f / 144f;
        const float initialCharge = 100f;
        using var configurations = _entityManager.CreateEntityQuery(typeof(DroneMovementConfig));
        _entityManager.SetComponentData(configurations.GetSingletonEntity(), new DroneMovementConfig
        {
            Speed = 4f, EmergencySpeed = 1f, EnergyPerDistance = 1f
        });
        DroneSchedulingUtility.GetOrCreateCandidates(_entityManager);
        Entity worker = _entityManager.CreateEntity(typeof(DroneWorker), typeof(DroneWorkerAssignment), typeof(DroneMovementDecision),
            typeof(LocalTransform), typeof(GridPosition), typeof(LocalToWorld), typeof(DroneBatteryState), typeof(DroneActivityState),
            typeof(DroneMovementState), typeof(DroneMovementResult));
        var origin = new float2(262144.46875f, 262144.3125f);
        var target = new float2(262144.5f, 262144.5f);
        _entityManager.SetComponentData(worker, LocalTransform.FromPosition(new float3(origin, 0f)));
        _entityManager.SetComponentData(worker, new DroneBatteryState { CurrentCharge = initialCharge });
        _entityManager.SetComponentData(worker, new DroneMovementDecision
        {
            Ready = true, Purpose = DroneFlightPurposeEnum.Task, Target = target,
            IsConstructionFlight = true, RequiredChargeAtTarget = 8d
        });
        var execution = _world.GetOrCreateSystem<DroneMovementExecutionSystem>();
        for (int tick = 1; tick <= 2; tick++)
        {
            _world.SetTime(new Unity.Core.TimeData(tick * (double)deltaTime, deltaTime));
            Simulation.UpdateAndComplete(execution);
            if (tick == 1)
            {
                Assert.AreEqual(origin, _entityManager.GetComponentData<LocalTransform>(worker).Position.xy);
                Assert.AreEqual(initialCharge, _entityManager.GetComponentData<DroneBatteryState>(worker).CurrentCharge);
            }
        }
        float2 next = _entityManager.GetComponentData<LocalTransform>(worker).Position.xy;
        float displacement = math.distance(origin, next);
        Assert.AreEqual(0.03125f, displacement);
        Assert.AreNotEqual(math.distance(origin, target) - math.distance(next, target), displacement);
        Assert.AreEqual(displacement, initialCharge - _entityManager.GetComponentData<DroneBatteryState>(worker).CurrentCharge);
        Assert.AreEqual(initialCharge - (double)displacement, _entityManager.GetComponentData<DroneBatteryState>(worker).AvailableFlightCharge);
    }

    [Test]
    public void SegmentCache_DistinguishesArrivalChargesThatRoundToTheSameFloat()
    {
        using var stations = new NativeList<DroneFlightStation>(1, Allocator.Temp);
        stations.Add(new DroneFlightStation { Entity = _station, Position = new float2(1000f, 0f), CanDock = true });
        using var cache = new DroneFlightSearchCache(1, 1, 100f, 1f, Allocator.Temp);
        var site = new float2(2f, 0f);
        const double below = 10d - 1e-8;
        const double above = 10d + 1e-8;
        Assert.AreEqual((float)below, (float)above);
        var waiting = cache.PlanSegment(float2.zero, site, below, 100f, 1f, stations, 8f);
        var reachable = cache.PlanSegment(float2.zero, site, above, 100f, 1f, stations, 8f);
        Assert.AreEqual(DroneRouteEvaluationStatusEnum.WaitingForEnergy, waiting.Status);
        Assert.AreEqual(DroneRouteEvaluationStatusEnum.Reachable, reachable.Status);
        Assert.Greater(reachable.RemainingCharge, 8d);
    }

    private Entity _station;
    private Entity _site;
    private SystemHandle _flight;

    public override void SetUp()
    {
        base.SetUp();
        var configuration = _entityManager.CreateEntity(typeof(DroneMovementConfig), typeof(DroneBatteryConfig));
        _entityManager.SetComponentData(configuration, new DroneMovementConfig { Speed = 1f, EmergencySpeed = 1f, EnergyPerDistance = 1f });
        _entityManager.SetComponentData(configuration, new DroneBatteryConfig { MaximumCharge = 100f });
        _station = Station(0);
        _site = At(10);
        _entityManager.AddComponent<ConstructionSite>(_site);
        _flight = _world.GetOrCreateSystem<DroneFlightDecisionSystem>();
    }

    [TestCase(12f, DroneRouteEvaluationStatusEnum.WaitingForEnergy)]
    [TestCase(19.999f, DroneRouteEvaluationStatusEnum.WaitingForEnergy)]
    [TestCase(20f, DroneRouteEvaluationStatusEnum.Reachable)]
    public void DockedConstructionRoute_RequiresEnoughChargeForDeliveryAndReturn(float charge, DroneRouteEvaluationStatusEnum expected)
    {
        var decision = EvaluateDockedTarget(_site, charge);
        Assert.AreEqual(expected, decision.Result.Status);
        if (expected == DroneRouteEvaluationStatusEnum.Reachable) Assert.AreEqual(10f, decision.Result.TotalDistance);
    }

    [Test]
    public void StorageAtSamePosition_CanUseOneWayCharge()
    {
        Assert.AreEqual(DroneRouteEvaluationStatusEnum.Reachable, EvaluateDockedTarget(At(10), 12f).Result.Status);
    }

    [Test]
    public void SiteCenterMatchesFlightTarget_IncludingFootprint()
    {
        _entityManager.SetComponentData(_site, new GridPosition { Value = new int2(8, -1) });
        _entityManager.AddComponentData(_site, new BuildingFootprint(2, 2));
        _entityManager.AddComponentData(_site, new Direction(DirectionEnum.Right));
        Assert.AreEqual(DroneRouteEvaluationStatusEnum.WaitingForEnergy, EvaluateDockedTarget(_site, 17.5f).Result.Status);
        var exact = EvaluateDockedTarget(_site, 18f);
        Assert.AreEqual(DroneRouteEvaluationStatusEnum.Reachable, exact.Result.Status);
        Assert.AreEqual(9f, exact.Result.TotalDistance);
    }

    [Test]
    public void SlotlessReturnDockIsEligible_UntilItsDemolitionStarts()
    {
        Entity near = Station(14);
        Assert.AreEqual(DroneRouteEvaluationStatusEnum.Reachable, EvaluateDockedTarget(_site, 14f).Result.Status);
        _entityManager.AddComponent<PreparingStationDemolition>(near);
        Assert.AreEqual(DroneRouteEvaluationStatusEnum.WaitingForEnergy, EvaluateDockedTarget(_site, 14f).Result.Status);
        _entityManager.AddComponent<PendingBuildingDemolition>(_station);
        Assert.AreEqual(DroneRouteEvaluationStatusEnum.Unreachable, EvaluateDockedTarget(_site, 100f).Result.Status);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void AirborneWorkerWithOneWayCharge_DetoursBeforeCollectionOrDelivery(bool collecting)
    {
        Entity pickup = At(3);
        Entity assignment = _entityManager.CreateEntity(typeof(DroneTaskAssignment));
        Entity worker = _entityManager.CreateEntity(typeof(DroneWorker), typeof(LocalTransform), typeof(DroneWorkerAssignment),
            typeof(DroneBatteryState), typeof(DroneMovementState), typeof(DroneMovementResult), typeof(DroneMovementDecision));
        _entityManager.SetComponentData(assignment, new DroneTaskAssignment {
            Worker = worker, Source = pickup, Destination = _site, Revision = 1,
            State = collecting ? DroneTaskAssignmentStateEnum.MovingToSource : DroneTaskAssignmentStateEnum.MovingToDestination,
            NextAction = collecting ? DroneActionKindEnum.CollectFromStorage : DroneActionKindEnum.SupplyConstructionSite
        });
        _entityManager.SetComponentData(worker, new DroneWorkerAssignment { Assignment = assignment });
        _entityManager.SetComponentData(worker, LocalTransform.FromPosition(new float3(collecting ? 2 : 3, 0, 0)));
        _entityManager.SetComponentData(worker, new DroneBatteryState { CurrentCharge = 10f });
        Simulation.UpdateAndComplete(_flight);
        var detour = _entityManager.GetComponentData<DroneMovementDecision>(worker);
        Assert.AreEqual(DroneFlightPurposeEnum.ChargingStop, detour.Purpose);
        Assert.AreEqual(_station, detour.Station);
        _entityManager.SetComponentData(worker, new DroneBatteryState { CurrentCharge = collecting ? 18f : 17f });
        Simulation.UpdateAndComplete(_flight);
        var direct = _entityManager.GetComponentData<DroneMovementDecision>(worker);
        Assert.AreEqual(DroneFlightPurposeEnum.Task, direct.Purpose);
        Assert.AreEqual(new float2(collecting ? 3 : 10, 0), direct.Target);
    }

    private DroneRouteEvaluationDecision EvaluateDockedTarget(Entity target, float charge)
    {
        Entity worker = _entityManager.CreateEntity(typeof(DroneBatteryState), typeof(DroneDocked));
        _entityManager.SetComponentData(worker, new DroneBatteryState { CurrentCharge = charge });
        _entityManager.SetComponentData(worker, new DroneDocked { Station = _station });
        Entity evaluation = _entityManager.CreateEntity(typeof(DroneRouteEvaluationRequest), typeof(DroneRouteEvaluationDecision));
        _entityManager.SetComponentData(evaluation, new DroneRouteEvaluationRequest {
            Kind = DroneRouteKindEnum.Direct, Worker = worker, Destination = target, OriginPosition = float3.zero
        });
        Simulation.UpdateAndComplete(_flight);
        var decision = _entityManager.GetComponentData<DroneRouteEvaluationDecision>(evaluation);
        Assert.IsTrue(decision.Ready);
        return decision;
    }

    private Entity Station(int x)
    {
        Entity station = At(x);
        _entityManager.AddComponent<DroneStation>(station);
        _entityManager.AddComponent<DroneStationNetworkDecision>(station);
        _entityManager.AddBuffer<DockedDroneElement>(station);
        return station;
    }

    private Entity At(int x)
    {
        Entity entity = _entityManager.CreateEntity(typeof(GridPosition));
        _entityManager.SetComponentData(entity, new GridPosition { Value = new int2(x, 0) });
        return entity;
    }
}
