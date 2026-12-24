using System;
using Unity.Mathematics;
using Unity.Collections;
using Unity.Entities;

/// <summary>설정된 연료의 가용 에너지와 슬롯 순서의 소비 계획을 계산한다.</summary>
public static class PowerFuelUtility
{
    internal static double CountAvailable(in FuelEnergyState fuel, in DynamicBuffer<StorageSlotElement> stored,
        in FuelStorageSlots range, in BuildingConfigElement config)
    {
        double energy = fuel.RemainingEnergy;
        double remainder = fuel.EnergyRemainder;
        for (int slot = range.Start; slot < range.Start + range.Count; slot++)
        {
            var item = stored[slot];
            energy = PowerFrameUtility.Accumulate(energy, item.Quantity * (double)ReadEnergyPerItem(config, item.ItemType), ref remainder);
        }
        return PowerFrameUtility.AvailableAmount(energy, remainder);
    }

    // 슬롯 자체가 선택 순서를 소유한다. 설정의 품목 목록은 에너지 조회에만 사용한다.
    internal static bool TryPlan(in FuelEnergyState fuel, float allocated, in DynamicBuffer<StorageSlotElement> stored,
        in FuelStorageSlots range, in BuildingConfigElement config, out FixedList4096Bytes<PowerFuelSpend> spends,
        out FuelEnergyState afterConsumption)
    {
        spends = default;
        afterConsumption = fuel;
        if (!math.isfinite(fuel.RemainingEnergy) || fuel.RemainingEnergy < 0d || !math.isfinite(fuel.EnergyRemainder) || !math.isfinite(allocated) || allocated < 0f ||
            range.Start < 0 || range.Count <= 0 || range.Count > stored.Length - range.Start)
            return false;

        double energy = fuel.RemainingEnergy;
        for (int slot = range.Start; slot < range.Start + range.Count; slot++)
        {
            double needed = (allocated - energy) - afterConsumption.EnergyRemainder;
            if (needed <= 0d) break;
            var item = stored[slot];
            float energyPerItem = ReadEnergyPerItem(config, item.ItemType);
            if (item.Quantity == 0)
                continue;
            if (item.Quantity < 0 || energyPerItem <= 0f)
                return false;

            int take = (int)Math.Min(item.Quantity, Math.Ceiling(needed / energyPerItem));
            double converted = take * (double)energyPerItem;
            // 정확히 한 연료 단위에 가까운 차이는 나눗셈에서 사라질 수 있다.
            if (take < item.Quantity && (allocated - energy) - converted > afterConsumption.EnergyRemainder)
            {
                take++;
                converted = take * (double)energyPerItem;
            }
            spends.Add(new PowerFuelSpend { Slot = slot, ItemType = item.ItemType, Quantity = take });
            afterConsumption.ActiveFuelCapacity = energyPerItem;
            energy = PowerFrameUtility.Accumulate(energy, converted, ref afterConsumption.EnergyRemainder);
        }
        afterConsumption.RemainingEnergy = PowerFrameUtility.Accumulate(energy, -(double)allocated, ref afterConsumption.EnergyRemainder);
        return afterConsumption.RemainingEnergy >= 0d && afterConsumption.RemainingEnergy <= float.MaxValue;
    }

    private static float ReadEnergyPerItem(in BuildingConfigElement config, ItemIndex itemType)
    {
        for (int i = 0; i < config.Power.Generation.FuelStorage.Fuels.Length; i++)
        {
            if (config.Power.Generation.FuelStorage.Fuels[i].ItemType == itemType)
                return config.Power.Generation.FuelStorage.Fuels[i].EnergyPerItem;
        }
        return 0f;
    }
}
