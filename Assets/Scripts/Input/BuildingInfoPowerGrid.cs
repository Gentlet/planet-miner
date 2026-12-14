using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

internal struct BuildingInfoPowerGrid
{
    public bool IsConnected;
    public bool HasConfiguration;
    public float SampleDuration;
    public bool HasPowerSample => SampleDuration > 0f;
    public double MaximumGeneration;
    public double MaximumConsumption;
    public double CurrentGeneration;
    public double CurrentConsumption;
    public double RequestedEnergy;
    public double AllocatedEnergy;

    public double CurrentDemand => HasPowerSample ? RequestedEnergy / SampleDuration : 0d;

    public static float ReadSampleDuration(World world) =>
        world.GetExistingSystemManaged<EndPowerEntityCommandBufferSystem>()?.LastCommittedDeltaTime ?? 0f;

    public static bool IsConnectedToGrid(EntityManager manager, Entity building) =>
        ReadConnectedGrid(manager, building) != Entity.Null;

    private static Entity ReadConnectedGrid(EntityManager manager, Entity building)
    {
        if (!manager.HasComponent<PowerGridConnection>(building) || manager.HasComponent<PendingBuildingDemolition>(building))
        {
            return Entity.Null;
        }

        Entity grid = manager.GetComponentData<PowerGridConnection>(building).Grid;
        return manager.HasComponent<PowerGrid>(grid) ? grid : Entity.Null;
    }

    public static BuildingInfoPowerGrid Read(World world, Entity building, List<string> participantDetails = null)
    {
        var manager = world.EntityManager;
        Entity grid = ReadConnectedGrid(manager, building);
        float deltaTime = ReadSampleDuration(world);
        var summary = new BuildingInfoPowerGrid { IsConnected = grid != Entity.Null, SampleDuration = deltaTime };
        if (!summary.IsConnected)
        {
            return summary;
        }

        using var definitions = manager.CreateEntityQuery(typeof(BuildingConfig), typeof(BuildingConfigElement));
        if (!definitions.HasSingleton<BuildingConfig>())
        {
            return summary;
        }
        summary.HasConfiguration = true;

        var configs = manager.GetBuffer<BuildingConfigElement>(definitions.GetSingletonEntity(), true);
        using var charging = manager.CreateEntityQuery(typeof(DroneChargingConfig));
        float powerPerDrone = charging.HasSingleton<DroneChargingConfig>() ? charging.GetSingleton<DroneChargingConfig>().PowerPerDrone : 0f;
        using var participants = manager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<PowerGridConnection>(), ComponentType.ReadOnly<BuildingIdentity>() },
            Any = new[] { ComponentType.ReadOnly<PowerGenerator>(), ComponentType.ReadOnly<PowerConsumer>() },
            None = new[] { ComponentType.ReadOnly<PendingBuildingDemolition>() },
            Options = EntityQueryOptions.IgnoreComponentEnabledState
        });
        using var entities = participants.ToEntityArray(Allocator.Temp);
        foreach (Entity entity in entities)
        {
            if (manager.GetComponentData<PowerGridConnection>(entity).Grid != grid)
            {
                continue;
            }

            int buildingId = manager.GetComponentData<BuildingIdentity>(entity).BuildingId;
            if (!BuildingConfigLookupUtility.TryGetConfig(configs, buildingId, out var config))
            {
                continue;
            }

            float generationLimit = 0f;
            float consumptionLimit = 0f;
            if (manager.HasComponent<PowerGenerator>(entity))
            {
                generationLimit = config.Power.Generation.MaximumGeneration;
                summary.MaximumGeneration += generationLimit;
                if (summary.HasPowerSample && manager.HasComponent<PowerGeneratorSupplyPlan>(entity) &&
                    manager.IsComponentEnabled<PowerGeneratorSupplyPlan>(entity))
                {
                    summary.CurrentGeneration += (double)manager.GetComponentData<PowerGeneratorSupplyPlan>(entity).AllocatedEnergy / deltaTime;
                }
            }

            if (manager.HasComponent<PowerConsumer>(entity))
            {
                float chargingLimit = 0f;
                if (config.DroneCharging && manager.HasBuffer<DroneChargingPreparationElement>(entity))
                {
                    foreach (var request in manager.GetBuffer<DroneChargingPreparationElement>(entity, true))
                    {
                        if (request.RequestedEnergy > 0f)
                        {
                            chargingLimit += powerPerDrone;
                        }
                    }
                }
                consumptionLimit = math.max(config.Power.Work.MaximumConsumption, chargingLimit);
                summary.MaximumConsumption += consumptionLimit;
                if (summary.HasPowerSample && manager.HasComponent<PowerDemand>(entity) &&
                    manager.IsComponentEnabled<PowerDemand>(entity) && manager.HasComponent<PowerSupplyResult>(entity))
                {
                    var supply = manager.GetComponentData<PowerSupplyResult>(entity);
                    summary.RequestedEnergy += manager.GetComponentData<PowerDemand>(entity).RequestedEnergy;
                    summary.AllocatedEnergy += supply.AllocatedEnergy;
                }
            }
            if (participantDetails != null && (generationLimit > 0f || consumptionLimit > 0f))
            {
                string name = PlanetMinerUiNames.Building(config.DisplayName.ToString());
                if (manager.HasComponent<GridPosition>(entity))
                {
                    int2 position = manager.GetComponentData<GridPosition>(entity).Value;
                    name += $" ({position.x}, {position.y})";
                }
                string production = generationLimit > 0f ? $" / 생산 {generationLimit:0.##}" : string.Empty;
                string consumption = consumptionLimit > 0f ? $" / 소비 {consumptionLimit:0.##}" : string.Empty;
                participantDetails.Add($"{name}{production}{consumption} 에너지/초");
            }
        }
        if (summary.HasPowerSample)
        {
            summary.CurrentConsumption = summary.AllocatedEnergy / deltaTime;
        }
        return summary;
    }
}
