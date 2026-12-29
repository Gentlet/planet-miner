"""Cross-check the game budget helper and the portable ModKit with exact arithmetic on binary32 data."""
from fractions import Fraction
from pathlib import Path
from random import Random
import json
import struct
import sys

root = Path(__file__).resolve().parents[2]
assert root == Path.cwd().resolve()
sys.path.insert(0, str(root/'Tools/ModKit'))
from modkit.analysis import power_probe

rng = Random(24681357)


def bits(value):
    return struct.unpack('<I', struct.pack('<f', value))[0]


def number(pattern):
    return struct.unpack('<f', struct.pack('<I', pattern))[0]


def exact(v):
    return Fraction(number(bits(v)))


def floor32(value):
    index = bits(value)
    if Fraction(number(index)) > value:
        index -= 1
    assert Fraction(number(index)) <= value < Fraction(number(index+1))
    return index


def nearest32(value):
    index = floor32(value)
    middle = (Fraction(number(index))+Fraction(number(index+1))) / 2
    return index + (value > middle or (value == middle and index % 2 == 1))


def series():
    yield [40], [], [36, 14]
    yield [40], [50, 100], [100]
    yield [number(bits(28)-1)], [], [5, 23]
    for shift in (-1, 0, 1):
        yield [524288, 524287.96875, .001953125], [], [524288]*4 + [.001953125, number(bits(.001953125)+shift)]
        yield [524288, 524287.96875], [], [524288]*3 + [524287.96875, .029296875, number(bits(.001953125)+shift)]
        yield [838860.75]*2 + [.03125, .0234375, .0048828125, .00146484375, number(bits(.00146484375)+shift)], [], [524288]*4
    for small in (.001, 1/8192*10, .0078125, .3):
        for i in range(1, 11):
            for shift in (-1, 0, 1):
                yield [1e6], [number(bits(small)+i)], [1e6,number(bits(small)+i+shift)]
    for _ in range(256):
        def values(n):
            return [number(bits(10 ** rng.uniform(-2.999, 5.999))) for _ in range(n)]
        yield values(rng.randint(1, 7)), values(rng.randint(0, 6)), values(rng.randint(1, 17))


def reference(inputs, dt):
    base, fuel, loads = inputs
    rates = [[exact(v) * exact(dt) for v in group] for group in inputs]
    tick = [[exact(v) for v in group] for group in rates]
    supply = sum(rates[0]+rates[1])
    start = sum(rates[2])
    threshold = bits(1) if supply >= start else min(nearest32(supply/start),bits(1)-1)
    primary, secondary, required = map(sum,tick)
    reserved = min(required, primary)
    plans = [floor32(v * reserved / primary) for v in tick[0]]
    plans += [floor32(v * min(secondary, required-reserved) / secondary) for v in tick[1]]
    paid = sum(Fraction(number(i)) for i in plans)
    published = [floor32(v * paid / required) for v in tick[2]]
    assert sum(Fraction(number(i)) for i in published) <= paid <= required
    return dict(base=list(map(bits,base)),fuel=list(map(bits,fuel)),loads=list(map(bits,loads)),
                dt=bits(dt),generation=plans,allocations=published,start=threshold)


def generate():
    records = []
    times = (1/16, 0.1, 0.05, 1/60, 0.0037)
    for params in series():
        base,fuel,loads = params
        probe = power_probe(base[0],loads,.8,times,generators=base[1:],fuel_generators=fuel)
        for row,dt in zip(probe['rows'],times):
            check = reference(params,dt)
            assert check['start'] == bits(row['startRatio']), (check,row)
            assert check['generation'] == list(map(bits,row['generation'])), (check,row)
            assert check['allocations'] == list(map(bits,row['allocations'])), (check,row)
            records.append(check)
    dest = root/'ModSystemResults/Evidence/PowerCases.json'
    encoded = json.dumps(records,separators=(',',':')).encode('ascii')
    if dest.exists():
        assert dest.read_bytes()==encoded
    else:
        dest.write_bytes(encoded)
    print(len(records),'grids',sum(len(r['generation']) for r in records),'sources',
          sum(len(r['allocations']) for r in records),'consumers',dest)

if __name__ == '__main__':
    generate()
