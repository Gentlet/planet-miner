"""PowerBudgetCasesTests inputs for registered buildings, independent of content-pack limits."""
from collections import Counter
from fractions import Fraction
from functools import lru_cache
from hashlib import sha256
from pathlib import Path
from random import Random
import json
import struct


def power(exponent):
    """Positive binary32 power of two, encoded as uint."""
    assert -126 <= exponent <= 127
    return (exponent + 127) << 23


@lru_cache(maxsize=None)
def exact(pattern):
    return Fraction(struct.unpack("<f", struct.pack("<I", pattern))[0])


def floor32(value):
    # A binary32 number has an integer count of 2^-149 units and at most 24 significant bits.
    units = (value.numerator << 149) // value.denominator
    shift = max(units.bit_length() - 24, 0)
    pattern = (shift << 23) + (units >> shift)
    assert 0 <= pattern < 0x7f7fffff
    assert exact(pattern) <= value < exact(pattern + 1)
    return pattern


def nearest32(value):
    lower = floor32(value)
    middle = (exact(lower) + exact(lower + 1)) / 2
    return lower + int(value > middle or value == middle and lower & 1)


TIMES = (power(-4), nearest32(Fraction(1, 10)))
MINIMUM = power(-124)
ONE = power(0)


def reference(groups, dt):
    rates = [[exact(v) * exact(dt) for v in group] for group in groups]
    available = sum(rates[0]) + sum(rates[1])
    requested = sum(rates[2])
    ratio = available / requested
    threshold = ONE if available >= requested else min(nearest32(ratio), ONE - 1)
    side = None
    if available < requested:
        lower = floor32(ratio)
        difference = 2 * available - requested * (exact(lower) + exact(lower + 1))
        side = (difference > 0) - (difference < 0)
        assert threshold == min(ONE - 1, lower + int(side > 0 or side == 0 and lower & 1))

    base, fuel, loads = [[exact(nearest32(v)) for v in group] for group in rates]
    primary, secondary, demand = map(sum, (base, fuel, loads))
    free = min(primary, demand)
    paid = min(secondary, demand - free)
    excluded = set()

    def check_positive(kind, amount, pattern):
        if amount > 0 and pattern < MINIMUM:
            reason = "zero" if not pattern else "subnormal" if pattern < power(-126) else "guard"
            excluded.add(f"{kind}_{reason}")

    def distribute(members, budget, total):
        if not members:
            assert budget == total == 0
            return []
        assert 0 <= budget <= total
        share = budget / total
        check_positive("share", share, nearest32(share))
        result = []
        for energy in members:
            pattern = floor32(energy * share)
            assert exact(pattern) * total <= energy * budget < exact(pattern + 1) * total
            check_positive("unit", energy * budget, pattern)
            result.append(pattern)
        assert sum(map(exact, result)) <= budget
        return result

    check_positive("start", ratio, threshold)
    generation = distribute(base, free, primary) + distribute(fuel, paid, secondary)
    assigned = sum(map(exact, generation))
    assert 0 < assigned <= free + paid <= demand
    allocations = distribute(loads, assigned, demand)
    row = dict(base=groups[0], fuel=groups[1], loads=groups[2], dt=dt,
               generation=generation, allocations=allocations, start=threshold)
    return row, excluded, side


def candidates(family, rng):
    # Differences hidden beneath two large powers, including a missing whole load.
    if family == "balance":
        a, b = power(114), power(59)
        yield [a, b], [], [a, b, power(4)]
        yield [a, b, power(4)], [], [a, b]
        yield [power(124), power(68), power(12), power(-44), power(-100)], [], [
            power(124), power(68), power(12), power(-44), power(-100)]
        for index in range(2000):
            rates = ladder(rng, -99)
            delta = (-1, 0, 1)[index % 3]
            yield rates, [], rates[:-1] + [rates[-1] + delta]

    elif family == "fuel":
        # Subtracting the main plants must preserve the entire small fuel budget.
        for index in range(2000):
            rates = ladder(rng, -99)
            base, small = rates[:-1], rates[-1]
            fuel = [small] if index % 2 else [small, small + (1 << 23), small + 7]
            extra = ([small - 1], [small], [small + 1], [], fuel, [small, small + 3])[index % 6]
            yield base, fuel, base + extra

    elif family == "midpoint":
        # Each demand element has two generators whose summed rate is precisely
        # the same binary32 midpoint times the load. Perturb only the last one.
        for index in range(2000):
            drop = rng.choice([1, 1, 2, 3, 11, 19])
            mantissa = (rng.randrange(1 << 22) << 1) | (index & 1)
            powers = sorted(rng.sample(range(-75 + drop, 125), rng.randint(3, 6)), reverse=True)
            main = [power(e - drop) + mantissa for e in powers]
            tail = [power(e - drop - 24) for e in powers]
            tail[-1] += (-1, -1, 0, 0, 1, 1)[index % 6]
            yield main, tail, [power(e) for e in powers]

    elif family == "skew":
        # Wide, biased groups, including ratios close to and outside the FTZ guard.
        for index in range(2000):
            low, high = power(-100), power(124)
            if index == 0:
                yield [low] * 3, [], [high, high - 1, high - 2]
            count = 27 if index % 4 == 0 else rng.randint(3, 27)
            size = 27 if index % 4 == 0 else rng.randint(3, 27)
            split = rng.randint(1, count)
            peak = rng.randint(40, 124)
            other = rng.choice([rng.randint(-100, 124), peak, peak - rng.randint(90, 130)])

            def group(n, ceiling):
                choices = [low, power(ceiling), power(ceiling)]
                return [rng.choice(choices) if rng.randrange(2) else rng.randint(low, power(ceiling))
                        for _ in range(n)]

            supplies, loads = group(count, peak), group(size, other)
            if index % 2:
                supplies, loads = loads, supplies
                split = rng.randint(1, len(supplies))
            yield supplies[:split], supplies[split:], loads


def ladder(rng, bottom):
    size = rng.randint(3, 6)
    high = rng.randint(105, 123)
    gap = rng.randint(31, min(65, (high - bottom) // (size - 1)))
    return [power(high - gap * i) + rng.choice([-1, 0, 1, rng.randrange(1 << 23)])
            for i in range(size)]


def variants(groups, rng):
    descending = [sorted(group, reverse=True) for group in groups]
    ascending = [sorted(group) for group in groups]
    for _ in range(15):
        mixed = [rng.sample(group, len(group)) for group in groups]
        if mixed != descending and mixed != ascending:
            return [descending, ascending, mixed]
    return []


def normalized(row):
    count = len(row["base"])
    return (row["start"], sorted(zip(row["base"], row["generation"][:count])),
            sorted(zip(row["fuel"], row["generation"][count:])),
            sorted(zip(row["loads"], row["allocations"])))


def generate():
    rng = Random(920071)
    records, seen = [], set()
    excluded, sides = Counter(), Counter()
    skipped = 0
    for family in ("balance", "fuel", "midpoint", "skew"):
        accepted = 0
        for groups in candidates(family, rng):
            base, fuel, loads = groups
            assert 1 <= len(base) + len(fuel) <= 27 and 1 <= len(loads) <= 27
            assert all(power(-100) <= v <= power(124) for v in base + fuel + loads)
            orders = variants(groups, rng)
            if not orders:
                continue
            key = tuple(map(tuple, orders[0]))
            if key in seen:
                continue
            seen.add(key)
            original = [reference(orders[0], dt) for dt in TIMES]
            reasons = set.union(*(reason for _, reason, _ in original))
            if reasons:
                skipped += 1
                excluded.update(reasons)
                continue
            records.extend(row for row, _, _ in original)
            for ordered in orders[1:]:
                for expected, _, side in original:
                    actual, reasons, check_side = reference(ordered, expected["dt"])
                    assert not reasons and check_side == side and normalized(expected) == normalized(actual)
                    records.append(actual)
            if family == "midpoint":
                assert original[0][2] == original[1][2]
                sides[original[0][2]] += 1
            accepted += 1
            if accepted == 100:
                break
        assert accepted == 100, family

    assert len(records) == 2400 and set(sides) == {-1, 0, 1}
    assert records[0]["base"] == [power(114), power(59)]
    assert records[0]["loads"] == records[0]["base"] + [power(4)]
    assert records[0]["dt"] == power(-4) and records[0]["start"] == ONE - 1
    assert records[0]["allocations"] == [power(e) - 1 for e in (110, 55, 0)]
    print("Rejected input sets (both ticks and all orders omitted):", skipped, dict(sorted(excluded.items())))
    print("Midpoint input sets, side:", dict(sorted(sides.items())))
    print(len(records), "grids,", sum(len(r["generation"]) for r in records), "sources,",
          sum(len(r["allocations"]) for r in records), "consumers")
    return json.dumps(records, separators=(",", ":")).encode("ascii")


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError('Enable assertions when generating reference data')
    root = Path(__file__).resolve().parents[2]
    assert root == Path.cwd().resolve()
    data = generate()
    dest = root / "ModSystemResults/Evidence/WidePowerCases.json"
    if not dest.exists():
        with dest.open("xb") as output:
            output.write(data)
    assert dest.read_bytes() == data
    print(dest.name, len(data), "bytes, SHA256", sha256(data).hexdigest())
