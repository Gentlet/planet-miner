using Unity.Collections;
using Unity.Mathematics;

/// <summary>한 틱의 음이 아닌 전력 합계. 개별 배정은 최종 경계에서만 float로 내린다.</summary>
internal struct PowerBudgetAmount
{
    // 작은 항부터 더하며 매 덧셈에서 반올림된 부분을 별도 항으로 남긴다.
    // 팩 정격과 틱 곱은 2^-182의 배수다. 연료/충전은 float, 장치 수는 int이므로
    // 교차곱까지 2^-332 이상 2^287 미만의 자릿수를 쓴다. 정규화로 약 52비트씩 묶는다.
    private FixedList128Bytes<double> _terms;

    private readonly double Leading => _terms.Length == 0 ? 0d : _terms[_terms.Length - 1];
    internal readonly bool HasEnergy => Leading > 0d;

    // FastTwoSum은 절댓값이 큰 항에서 먼저 합을 빼야 두 항의 정확한 잔차를 얻는다.
    private static double AddWithError(ref double value, double term)
    {
        double sum = value + term;
        double lost = math.abs(value) >= math.abs(term) ? (value - sum) + term : (term - sum) + value;
        value = sum;
        return lost;
    }

    internal void Add(double energy)
    {
        if (energy == 0d) return;
        int previousCount = _terms.Length;
        int count = 0;
        for (int i = 0; i < _terms.Length; i++)
        {
            double lost = AddWithError(ref energy, _terms[i]);
            if (lost != 0d) _terms[count++] = lost;
        }
        _terms.Length = count;
        if (energy != 0d) _terms.Add(energy);
        if (previousCount > 1 && _terms.Length > 1) Normalize();
    }

    // 큰 항끼리 상쇄되면 이전 잔차가 새 선두 항에 들어갈 수 있다. 위에서부터 다시
    // 합쳐 서로 가까운 항을 묶는다. 다음 항은 앞 항의 반올림 잔차에서 시작한다.
    private void Normalize()
    {
        int end = _terms.Length - 1;
        int write = end;
        double value = _terms[end];
        for (int i = end - 1; i >= 0; i--)
        {
            double lost = AddWithError(ref value, _terms[i]);
            if (lost == 0d) continue;
            _terms[write--] = value;
            value = lost;
        }
        if (value != 0d) _terms[write--] = value;
        if (write < 0) return;
        int count = 0;
        for (int i = write + 1; i <= end; i++) _terms[count++] = _terms[i];
        _terms.Length = count;
    }

    internal readonly PowerBudgetAmount Min(in PowerBudgetAmount other)
    {
        return Compare(other) < 0 ? this : other;
    }

    internal readonly PowerBudgetAmount Subtract(in PowerBudgetAmount other)
    {
        var difference = this;
        for (int i = 0; i < other._terms.Length; i++) difference.Add(-other._terms[i]);
        return difference.HasEnergy ? difference : default;
    }

    private readonly int Compare(in PowerBudgetAmount other)
    {
        if (_terms.Length <= 1 && other._terms.Length <= 1) return (int)math.sign(Leading - other.Leading);
        return CompareScaled(1d, other, 1d);
    }

    internal readonly double Ratio(in PowerBudgetAmount total)
    {
        return total.HasEnergy ? math.min(1d, Leading / total.Leading) : 1d;
    }

    internal readonly float StartRatio(in PowerBudgetAmount requested)
    {
        if (!HasEnergy || !requested.HasEnergy) return 0f;
        if (Compare(requested) >= 0) return 1f;

        // 인접한 두 float의 중점과 정확히 같을 때는 마지막 비트가 짝수인 쪽을 택한다.
        double estimate = Leading / requested.Leading;
        float nearest = (float)estimate;
        uint lower = math.asuint(nearest);
        if (nearest > estimate) lower--;
        double midpoint = ((double)math.asfloat(lower) + math.asfloat(lower + 1u)) * 0.5d;
        int side = CompareScaled(1d, requested, midpoint);
        if (side > 0 || side == 0 && (lower & 1u) != 0) lower++;
        return math.min(math.asfloat(lower), math.asfloat(math.asuint(1f) - 1u));
    }

    internal readonly bool ExceedsLimit(float rated, in PowerBudgetAmount total, float limit)
    {
        return limit < rated && CompareScaled(rated, total, limit) > 0;
    }

    // 개별 몫을 넘지 않는 가장 큰 float를 고른다. 표시 공급률이 1로 보여도 실제 부족분은 차감한다.
    internal readonly float Allocate(float rated, in PowerBudgetAmount total, double ratio)
    {
        if (!HasEnergy || rated <= 0f) return 0f;
        if (Compare(total) >= 0) return rated;
        float candidate = (float)(rated * ratio);
        if (candidate > 0f && CompareScaled(rated, total, candidate) < 0)
        {
            candidate = math.asfloat(math.asuint(candidate) - 1u);
        }
        return candidate;
    }

    private readonly int CompareScaled(double factor, in PowerBudgetAmount other, double multiplier)
    {
        double left = Leading * factor;
        double right = other.Leading * multiplier;
        // 선두 항과 곱의 반올림 오차보다 멀리 떨어져 있으면 나머지 항을 펼칠 필요가 없다.
        if (math.abs(left - right) > math.max(left, right) * 2e-15d) return left < right ? -1 : 1;

        PowerBudgetAmount difference = default;
        difference.AddScaled(this, factor);
        difference.AddScaled(other, -multiplier);
        return (int)math.sign(difference.Leading);
    }

    // 정격과 인접 float의 중점은 최대 25비트다. 각 항을 상위 27비트와 하위 26비트로
    // 나누면 두 곱 모두 double에 정확히 들어가므로 내림/동률을 판정할 때 오차가 없다.
    private void AddScaled(in PowerBudgetAmount amount, double factor)
    {
        for (int i = 0; i < amount._terms.Length; i++)
        {
            double term = amount._terms[i];
            double high = math.asdouble(math.asulong(term) & ~((1UL << 26) - 1));
            Add(high * factor);
            Add((term - high) * factor);
        }
    }
}
