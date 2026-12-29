"""심층 측선의 순차 장부를 역산하고 관측소 세 곳의 생산 부하를 비교한다."""
from collections import Counter, defaultdict
from fractions import Fraction
from graphlib import TopologicalSorter
from math import ceil
import json

import Industry as data


SECONDS = 360
COUNT = 3
DIE = data.key('recipe', 'die_rod')
ROD = 'base:item/iron_stick'


def load(filename):
    return json.loads((data.evidence / filename).read_text(encoding='utf-8'), parse_float=Fraction)


def weighted(rows, amounts):
    total = Counter()
    for key, count in amounts.items():
        total.update(data.scale(rows[key], count))
    return total


def reverse(target, routes, pairs, dual, die_batches=0):
    """필요한 완제품부터 원료 쪽으로 역산한다. 선택 공정의 양쪽 산출을 먼저 공제한다."""
    demand = Counter(target)
    batches = Counter()

    def include(key, count):
        if count:
            job = data.process[key]
            batches[key] += count
            demand.update(data.scale(job.used, count))
            demand.update(job.retained)
            demand.subtract(data.scale(job.produced, count))

    include(data.co, pairs)
    include(data.duplex, dual)
    include(DIE, die_batches)
    dependencies = {item: set(data.process[key].used) for item, key in routes.items()}
    for item in reversed(list(TopologicalSorter(dependencies).static_order())):
        if demand[item] > 0:
            key = routes[item]
            include(key, ceil(Fraction(demand[item], data.process[key].produced[item])))
    assert not +demand
    return batches, -demand


def audit(orders, choices):
    assert orders['inputs'] == data.hashes
    assert orders['chosen'] == choices['best'] and orders['plan'] == data.plan
    initial = {data.legacy[x] for x in data.table('ResearchConfig')['initiallyUnlockedRecipeIds']}
    assert set(data.jobs) - data.unlock.keys() == initial
    assert set(TopologicalSorter(data.parents).static_order()) == set(data.plan)
    ancestry = {data.tech('array')}
    for key in reversed(data.plan):
        if key in ancestry:
            ancestry.update(data.parents[key])
    assert set(data.plan) - ancestry == {data.tech('reflux')}
    delivery = sum((data.amount(g['deliveries']) for g in data.pack['goals']), Counter())
    targets = {}
    for label, result in orders['runs'].items():
        costs = result['costs']
        if result['buildings']:
            learned = set(data.plan) if label != 'standard' else ancestry
            schedule = data.campaign(result['batches'].get(data.co, 0), result['batches'].get(data.duplex, 0),
                                     dry=label == 'dry', extra_study=label != 'standard')
            assert schedule.trace == [tuple(v) for v in result['orders']] and schedule.stages == result['stages']
            assert schedule.built == result['buildings'] and schedule.done == learned
            assert costs['research'] == sum((data.fees[k] for k in learned), Counter())
            assert costs['construction'] == weighted(data.costs, result['buildings'])
            assert result['starting'] == data.starter and costs['delivery'] == delivery
            target = delivery + Counter(costs['construction']) + Counter(costs['research'])
            target.subtract(data.starter)
        else:
            target = data.scale(data.costs[data.beacon], 1 if label == 'one' else COUNT)
            assert target == costs['order'] and not result['starting']
        targets[label] = target
        routes = data.normal | (data.substitute if label == 'dry' else {})
        batches = Counter(result['batches'])
        expected, left = reverse(target, routes, batches[data.co], batches[data.duplex])
        assert expected == batches and left == result['leftover'], label
        assert result['produced'] == weighted({k: j.produced for k, j in data.process.items()}, batches)
        assert costs['production'] == weighted({k: j.used for k, j in data.process.items()}, batches)
        assert result['sources'] == {k: result['produced'][k] for k in data.sources if k in batches}
        work = {k: n * data.process[k].seconds for k, n in batches.items()}
        assert sum(work.values()) + result['lab_seconds'] == result['ideal_machine_seconds']
        lab_power = data.features[data.lab]['workPower']['maximumConsumption']
        assert result['energy'] == sum(t * data.process[k].power for k, t in work.items()) + lab_power * result['lab_seconds']

    checked = set()
    for row in choices['candidates']:
        pair = (row['coetch'], row['duplex'])
        assert pair not in checked
        checked.add(pair)
        batches, left = reverse(targets['all'], data.normal, *pair)
        assert left == row['remaining'] and sum(batches[k] for k in data.jobs) == row['craft_batches']
        assert row['raw'] == {k: data.sources[k].produced[k] * batches[k] for k in data.sources if batches[k]}
        assert row['held'] == sum((data.jobs[k].retained for k in (data.co, data.duplex) if batches[k]), Counter())
        lab_time = orders['runs']['all']['lab_seconds']
        assert row['seconds'] == lab_time + sum(data.process[k].seconds * n for k, n in batches.items())
        lab_energy = lab_time * data.features[data.lab]['workPower']['maximumConsumption']
        assert row['energy'] == lab_energy + sum(data.process[k].seconds * n * data.process[k].power for k, n in batches.items())
    assert len(checked) == choices['kept']
    uses = set(delivery)
    for stock in [*data.fees.values(), *data.costs.values()]:
        uses.update(stock)
    for job in data.jobs.values():
        uses.update(job.used)
        uses.update(job.retained)
    for building in data.pack['buildings']:
        fuel = data.features[building['id']].get('powerGeneration', {}).get('fuelStorage', {})
        uses.update(x['item'] for x in fuel.get('fuels', []))
    unused = [r['id'] for r in data.pack['items'] + data.pack['fluids'] if r['id'] not in uses]
    assert not unused
    omitted = [r['id'] for r in data.pack['recipes']
               if not any(r['id'] in run['batches'] for run in orders['runs'].values())]
    return dict(ordersChecked=len(targets), candidatesChecked=len(checked), unused=unused,
                outsideOrders=omitted, requiredResearch=sorted(ancestry))


def capacity(run):
    """한 공정이 한 종류의 설비를 전용한다. 채굴은 자원별로 분리한다."""
    owners = defaultdict(Counter)
    loads = {}
    fluids = defaultdict(Counter)
    for key, count in run.batches.items():
        job = data.process[key]
        limit = SECONDS // job.period
        assert limit > 0
        units = ceil(Fraction(count, limit))
        owner = owners[job.owner]
        owner['dedicated'] += units
        owner['busySeconds'] += job.seconds * count
        owner['ratedPower'] += job.power * units
        owner['energy'] += job.power * job.seconds * count
        loads[key] = dict(batches=count, seconds=job.seconds * count, limitEach=limit, dedicated=units,
                          inputSeconds=job.input_seconds, outputSeconds=job.output_seconds, period=job.period)
        for direction, stock in (('used', job.used), ('made', job.produced)):
            for fluid, amount in data.liquids(stock).items():
                fluids[fluid][direction] += amount * count
                fluids[fluid][direction + 'PerSecond'] += Fraction(amount * count, SECONDS)
                fluids[fluid][direction + 'AtFullRate'] += amount * units / job.period

    for key, owner in owners.items():
        owner['pooledLowerBound'] = (ceil(owner['busySeconds'] / SECONDS)
                                     if 'crafting' in data.features[key] else owner['dedicated'])
        owner['pooledPower'] = owner['pooledLowerBound'] * owner['ratedPower'] // owner['dedicated']
    totals = sum(owners.values(), Counter())
    assert totals['energy'] == run.energy and totals['busySeconds'] == run.seconds
    totals['meanPower'] = run.energy / SECONDS
    totals['craftBatches'] = sum(run.batches[k] for k in data.jobs)
    units = {key: value['dedicated'] for key, value in owners.items()}
    return dict(totals=totals, machines=dict(owners), processes=loads, fluids=dict(fluids), raw=run.raw,
                produced=run.made, held=run.held, left=+run.stock, separateBuildCost=weighted(data.costs, units))


def mixed_rods(single, pair):
    """금형 성형으로 세 개씩 먼저 만들고 나머지만 기본 공정으로 채운다."""
    run = data.Ledger()
    run.run(DIE, single.cost['production'][ROD] // data.jobs[DIE].produced[ROD])
    run.run(data.co, pair[0])
    run.run(data.duplex, pair[1])
    run.take('order', single.cost['order'])
    return run.validate()


def main():
    orders, choices = load('Orders.json'), load('Choices.json')
    verified = audit(orders, choices)
    low, high = choices['bounds']
    eligible = {}
    for a in range(low, high + 1):
        for b in range(low, high + 1):
            candidate = data.order(COUNT, a, b)
            if data.acceptable(candidate):
                eligible[a, b] = (candidate.energy, candidate.seconds)
    pair = min(eligible, key=lambda k: (eligible[k], k))
    assert pair == min(eligible, key=lambda k: (eligible[k][1], eligible[k][0], k))
    assert max(a for a, b in eligible) < high and max(b for a, b in eligible) < high
    die = data.Ledger()
    die.routes[ROD] = DIE
    die.take('order', data.scale(data.costs[data.beacon], COUNT))
    runs = dict(single=data.order(COUNT), etch=data.order(COUNT, pair[0]), combo=data.order(COUNT, *pair),
                dry=data.order(COUNT, dry=True), dryCombo=data.order(COUNT, *pair, dry=True), die=die.validate())
    runs['mixed'] = mixed_rods(runs['single'], (0, 0))
    runs['mixedCombo'] = mixed_rods(runs['combo'], pair)
    routes = {}
    for label, run in runs.items():
        fixed = run.batches[DIE] if run.routes[ROD] != DIE else 0
        expected, left = reverse(run.cost['order'], run.routes, run.batches[data.co], run.batches[data.duplex], fixed)
        assert run.batches == expected and +run.stock == left, label
        routes[label] = capacity(run)
        print(label, dict(routes[label]['totals']))
    result = dict(inputs=orders['inputs'], audit=verified, target=COUNT, windowSeconds=SECONDS,
                  search=dict(bounds=[low, high], tried=(high - low + 1)**2, kept=len(eligible),
                              lowestEnergy=pair, shortest=pair), routes=routes)
    data.write_json('Lines.json', result)
    print(verified, result['search'])


if __name__ == '__main__':
    main()
