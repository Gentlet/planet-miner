using Unity.Entities;
using Unity.Mathematics;

/// <summary>확정 전력 공급에 따른 작업 자격/시간과 에너지 반올림 계산. 상태/집계는 각 소유 시스템이 작성한다.</summary>
public static class PowerFrameUtility
{
    /// <summary>
    /// 정상 공급이고 미처리 채굴량이 없을 때만 호출자가 preserveCadence를 켠다.
    /// 누적 오차가 이번 틱 작업량의 절반 미만인 동안 기존 단정밀도 완료 틱을 유지한다.
    /// 실제 배정량과의 차이는 버리지 않는다. 부분 공급이나 정밀 작업으로 바뀔 때 잔차를 함께 정산한다.
    /// </summary>
    public static double AccumulateWork(double current, float increment, ref double remainder, bool preserveCadence)
    {
        if (preserveCadence && current == (float)current && increment > 0f)
        {
            double rounded = (float)current + increment;
            double correction = remainder + (increment - (rounded - current));
            if (rounded > current && math.abs(correction) < increment * 0.5d)
            {
                remainder = correction;
                return rounded;
            }
        }

        double next = Accumulate(current, increment, ref remainder);
        // 확정 전력이 0이어도 이전 틱에서 넘긴 반올림 차이는 전부 반영한다.
        // 완료 비교에는 실제 배정량 이하인 값만 넘기고 나머지는 다음 틱에 인계한다.
        double available = AvailableAmount(next, remainder);
        remainder -= available - next;
        return available;
    }

    // 큰 잔량에 미세한 배정량을 더하거나 뺄 때 반올림으로 반영하지 못한 부분은 다음 유효 배정에 합산한다.
    internal static double Accumulate(double current, double increment, ref double remainder)
    {
        if (increment == 0d) return current;
        // 원본과 같은 크기의 차감이 들어와도 작은 잔여분을 큰 차감량과 먼저 합쳐 잃지 않는다.
        double subtotal = current + increment;
        double lost = math.abs(current) >= math.abs(increment)
            ? (current - subtotal) + increment
            : (increment - subtotal) + current;
        double adjustment = remainder + lost;
        double next = subtotal + adjustment;
        remainder = adjustment - (next - subtotal);
        return next;
    }

    // 합산 결과가 원본보다 작아야 하는데도 같은 표현으로 반올림되면 바로 아래의 양수 표현을 사용한다.
    internal static double AvailableAmount(double amount, double remainder)
    {
        double sum = amount + remainder;
        return sum > 0d && sum - amount > remainder ? math.asdouble(math.asulong(sum) - 1UL) : sum;
    }

    public static bool HasAllocatedPower(Entity entity,
        ComponentLookup<PowerDemand> demands, ComponentLookup<PowerSupplyResult> supplies, out float powerTimeRatio)
    {
        powerTimeRatio = 0f;
        if (!demands.TryGetComponent(entity, out var demand) || !supplies.TryGetComponent(entity, out var supply))
        {
            return false;
        }
        if (!demands.IsComponentEnabled(entity))
        {
            return false;
        }
        float requested = demand.RequestedEnergy;
        if (!(requested <= 0f || supply.AllocatedEnergy <= 0f || supply.SupplyRatio <= 0f))
        {
            powerTimeRatio = math.min(supply.SupplyRatio, supply.AllocatedEnergy / requested);
        }
        return requested > 0f && supply.AllocatedEnergy > 0f && supply.SupplyRatio > 0f;
    }

    /// <summary>공통 시간에 확정 공급률과 배정/요청 비율을 반영한 진행 가능 시간.</summary>
    public static float GetPoweredDeltaTime(Entity entity, float deltaTime,
        ComponentLookup<PowerDemand> demands, ComponentLookup<PowerSupplyResult> supplies)
    {
        if (!demands.TryGetComponent(entity, out var demand) || !supplies.TryGetComponent(entity, out var supply))
        {
            return 0f;
        }
        if (!demands.IsComponentEnabled(entity))
        {
            return 0f;
        }
        float requested = demand.RequestedEnergy;
        if (requested <= 0f || supply.AllocatedEnergy <= 0f || supply.SupplyRatio <= 0f)
        {
            return 0f;
        }
        return deltaTime * math.min(supply.SupplyRatio, supply.AllocatedEnergy / requested);
    }

    /// <summary>요청량은 위로 반올림해 마지막 충전 단위의 에너지가 부족해지지 않게 한다.</summary>
    public static float RoundEnergyUp(double energy)
    {
        if (energy <= 0d)
        {
            return 0f;
        }
        float result = math.min((float)energy, float.MaxValue);
        if ((double)result < energy && result < float.MaxValue)
        {
            result = math.asfloat(math.asuint(result) + 1u);
        }
        return result;
    }

    /// <summary>음이 아닌 double 목표량과 limit을 넘지 않는 float 값으로 내림한다.</summary>
    public static float RoundEnergyDown(double energy, float limit)
    {
        if (energy <= 0d)
        {
            return 0f;
        }
        float result = math.min((float)energy, limit);
        if ((double)result > energy)
        {
            result = math.asfloat(math.asuint(result) - 1u);
        }
        return result;
    }
}
