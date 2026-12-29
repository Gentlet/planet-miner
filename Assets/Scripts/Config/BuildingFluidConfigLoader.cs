using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Unity.Mathematics;

internal static class BuildingFluidConfigLoader
{
    internal sealed class StorageRow
    {
        public string Kind { get; set; }
        public double Capacity { get; set; }
    }

    internal sealed class PumpRow
    {
        public double MaximumTransferPerSecond { get; set; }
    }

    internal sealed class IntakeRow
    {
        public int FluidId { get; set; }
        public double CycleSeconds { get; set; }
        public double AmountPerCycle { get; set; }
        public double OutputCapacity { get; set; }
        public double MaximumTransferPerSecond { get; set; }
    }

    internal static BuildingFluidConfig Decode(StorageRow storage, PumpRow pump, IntakeRow intake,
        bool crafts, double inputPerSecond, double outputPerSecond)
    {
        int roles = (storage != null ? 1 : 0) + (crafts ? 1 : 0) + (pump != null ? 1 : 0) + (intake != null ? 1 : 0);
        if (roles > 1)
        {
            throw new JsonSerializationException("A building may define one fluid role.");
        }

        if (storage != null)
        {
            return new BuildingFluidConfig
            {
                Role = storage.Kind switch
                {
                    "Pipe" => FluidBuildingRole.Pipe,
                    "Tank" => FluidBuildingRole.Tank,
                    _ => throw new JsonSerializationException($"Invalid fluid storage kind '{storage.Kind}'.")
                },
                NetworkCapacity = storage.Capacity
            };
        }
        if (pump != null)
        {
            return new BuildingFluidConfig { Role = FluidBuildingRole.Pump, MaximumTransferPerSecond = pump.MaximumTransferPerSecond };
        }
        if (intake != null)
        {
            return new BuildingFluidConfig
            {
                Role = FluidBuildingRole.WaterIntake,
                ProducedFluidId = intake.FluidId,
                CycleSeconds = intake.CycleSeconds,
                AmountPerCycle = intake.AmountPerCycle,
                OutputCapacity = intake.OutputCapacity,
                MaximumTransferPerSecond = intake.MaximumTransferPerSecond
            };
        }
        return crafts
            ? new BuildingFluidConfig { Role = FluidBuildingRole.Crafter, InputPerSecond = inputPerSecond, OutputPerSecond = outputPerSecond }
            : default;
    }

    internal static bool IsValid(in BuildingConfigElement building)
    {
        var config = building.Fluid;
        if (building.Crafting.IsPresent && config.Role is not (FluidBuildingRole.Crafter or FluidBuildingRole.None))
        {
            return false;
        }
        if (!building.FluidPorts.SupportsRole(config.Role, config.ProducedFluidId)) return false;
        var ports = building.FluidPorts.Entries;
        for (int i = 0; i < ports.Length; i++)
        {
            var port = ports[i];
            if (!port.IsOuterFace(building.Footprint) ||
                port.Mode is not (FluidInventoryMode.Input or FluidInventoryMode.Output) ||
                !ConfigIdUtility.IsInCategory(port.FluidId, ConfigIdUtility.FluidCategory))
            {
                return false;
            }
            for (int j = 0; j < i; j++)
            {
                if (ports[j].Face == port.Face && ports[j].Cell.Equals(port.Cell)) return false;
            }
        }

        bool singleTile = math.all(building.Footprint == new int2(1));
        return config.Role switch
        {
            FluidBuildingRole.None => true,
            FluidBuildingRole.Pipe => singleTile && IsPositive(config.NetworkCapacity),
            FluidBuildingRole.Tank => math.all(building.Footprint == new int2(2)) && IsPositive(config.NetworkCapacity),
            FluidBuildingRole.Pump => singleTile && IsPositive(config.MaximumTransferPerSecond),
            FluidBuildingRole.WaterIntake => singleTile &&
                ConfigIdUtility.IsInCategory(config.ProducedFluidId, ConfigIdUtility.FluidCategory) &&
                IsPositive(config.CycleSeconds) && IsPositive(config.AmountPerCycle) && IsPositive(config.OutputCapacity) &&
                config.AmountPerCycle <= config.OutputCapacity && IsPositive(config.MaximumTransferPerSecond),
            FluidBuildingRole.Crafter => building.Crafting.IsPresent &&
                IsPositive(config.InputPerSecond) && IsPositive(config.OutputPerSecond),
            _ => false
        };
    }

    // 합산 및 주기 계산에서 double 범위를 지키도록 Table과 같은 양의 single 설정 범위를 사용한다.
    private static bool IsPositive(double value) => value >= float.Epsilon && value <= float.MaxValue;
}
