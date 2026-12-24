using System;

internal static class FluidQuantityMath
{
    internal const double MaximumSettlementRoundoff = 1e-9;
    private const double RelativeSettlementTolerance = 1e-9;

    internal static double SettlementLossLimit(double quantity) =>
        Math.Min(MaximumSettlementRoundoff, quantity * RelativeSettlementTolerance);

    // TwoSum 잔차를 반올림된 합에 더하면 덧셈의 정확한 결과가 된다.
    internal static double AdditionRoundoff(double left, double right, double sum)
    {
        double roundedRight = sum - left;
        return (left - (sum - roundedRight)) + (right - roundedRight);
    }

    // double 비트 순서의 이동 방향은 부호에 따라 반대다.
    internal static double AdjacentAmount(double amount, long bitOffset) =>
        BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(amount) + bitOffset);

    internal static double AddWithoutRoundingUp(double left, double right)
    {
        double sum = left + right;
        if (AdditionRoundoff(left, right, sum) >= 0)
        {
            return sum;
        }
        return sum > 0 ? AdjacentAmount(sum, -1) : AdjacentAmount(sum, 1);
    }

    internal static void Accumulate(ref double sum, ref double roundoff, double amount)
    {
        double next = sum + amount;
        roundoff = AddWithoutRoundingUp(roundoff, AdditionRoundoff(sum, amount, next));
        sum = next;
    }
}
