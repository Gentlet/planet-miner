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

            string name = participantDetails == null ? null : PlanetMinerUiNames.Building(config.DisplayName.ToString());
            if (name != null && manager.HasComponent<GridPosition>(entity))
            {
                int2 position = manager.GetComponentData<GridPosition>(entity).Value;
                name += $" ({position.x}, {position.y})";
            }
            if (manager.HasComponent<PowerGenerator>(entity))
            {
                float maximum = config.Power.Generation.MaximumGeneration;
                summary.MaximumGeneration += maximum;
                participantDetails?.Add($"{name} / 생산 최대 {maximum:0.##} 에너지/초");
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
                float maximum = math.max(config.Power.Work.MaximumConsumption, chargingLimit);
                summary.MaximumConsumption += maximum;
                participantDetails?.Add($"{name} / 소비 최대 {maximum:0.##} 에너지/초");
                if (summary.HasPowerSample && manager.HasComponent<PowerDemand>(entity) &&
                    manager.IsComponentEnabled<PowerDemand>(entity) && manager.HasComponent<PowerSupplyResult>(entity))
                {
                    var supply = manager.GetComponentData<PowerSupplyResult>(entity);
                    summary.RequestedEnergy += manager.GetComponentData<PowerDemand>(entity).RequestedEnergy;
                    summary.AllocatedEnergy += supply.AllocatedEnergy;
                }
            }
        }
        if (summary.HasPowerSample)
        {
            summary.CurrentConsumption = summary.AllocatedEnergy / deltaTime;
        }
        return summary;
    }
}
