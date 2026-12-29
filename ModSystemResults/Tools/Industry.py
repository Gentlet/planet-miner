"""Replay integer orders from the edited mod and the actual base tables, without running Unity."""
from collections import Counter, defaultdict
from dataclasses import dataclass
from fractions import Fraction as F
from pathlib import Path
from math import ceil
import hashlib
import json

root = Path(__file__).resolve().parents[1]
base = root.parent / 'Assets/Resources/Config'
release = root / 'Release/sounding'
evidence = root / 'Evidence/Balance'
evidence.mkdir(exist_ok=True, parents=True)
hashes = {}


def read(path):
    hashes[path.relative_to(root.parent).as_posix()] = hashlib.sha256(path.read_bytes()).hexdigest()
    return json.loads(path.read_text(encoding='utf-8-sig'), parse_float=F)


def table(name):
    return read(base / (name + '.json'))


def short(key):
    return key.split('/')[-1]


def key(group, suffix):
    return 'sounding:' + group + '/' + suffix


def amount(rows):
    result = Counter()
    for row in rows:
        k = (legacy[row.get('itemId', row.get('fluidId'))] if 'itemId' in row or 'fluidId' in row
             else row.get('item', row.get('fluid')))
        result[k] += row.get('amount', row.get('quantity'))
    return result


def scale(stock, count):
    return Counter({k: v * count for k, v in stock.items()})


def liquids(items):
    return Counter({k: v for k, v in items.items() if ':fluid/' in k})


def number(v):
    return f'{float(v):,.3f}'.rstrip('0').rstrip('.')


def text(stock):
    return ' / '.join(f'{name[k]} {number(v)}' for k, v in sorted(stock.items()) if v) or '없음'


@dataclass
class Job:
    owner: str
    used: Counter
    produced: Counter
    retained: Counter
    seconds: F
    input_seconds: F = F(0)
    output_seconds: F = F(0)

    @property
    def period(self):
        return max(self.seconds, self.input_seconds, self.output_seconds)

    @property
    def power(self):
        return features[self.owner].get('workPower', {}).get('maximumConsumption', 0)


pack = read(release / 'manifest.json')
legacy = {e['legacyId']: e['key'] for e in table('ContentCatalog')['entries']}
name = {k: short(k) for k in legacy.values()}
items = ('iron_ore', 'copper_ore', 'coal', 'stone', 'iron', 'copper', 'iron_stick', 'copper_stick', 'drone')
name.update({'base:item/' + k: v for k, v in zip(items, '철광석 구리광석 석탄 돌 철 구리 철막대 구리막대 드론'.split(), strict=True)})
miner, crafter, lab, pole, belt = ('base:building/' + k for k in ('miner','crafter','research_building','power_pole','belt'))
name.update({miner:'채굴기', crafter:'기본 제작기', lab:'연구 시설', pole:'전신주', belt:'벨트',
             'base:fluid/water':'물', 'base:fluid/steam':'증기'})
named = {r['id']:r for t in ('items','fluids','buildings','biomes','recipes','researches','goals') for r in pack[t]}
name.update({k:r['displayName'] for k, r in named.items()})
assert len(named) == 100 and all(k in pack['translations']['en'] for k in named)
starter = amount(table('StartingItemConfig')['items'])
deposits = {legacy[x.get('itemId', x.get('fluidId'))]:x for x in table('WorldGenerationConfig')['configs']}
for x in pack['items'] + pack['fluids']:
    if 'deposit' in x or 'source' in x:
        deposits[x['id']] = x.get('deposit', x.get('source'))
features, costs, unlock, size = {}, defaultdict(Counter), {}, {}
for b in table('BuildingDefinitions')['buildingDefinitions']:
    k = legacy[b['buildingId']]
    features[k], size[k] = b['features'], b['footprint']
    if not b['isUnlockedByDefault']:
        unlock[k] = legacy[b['requiredResearchId']]
for row in table('BuildingConstructionMaterials')['buildingConstructionMaterials']:
    costs[legacy[row['buildingId']]].update(amount([row]))
for row in pack['buildings']:
    k, t = row['id'], row['template']
    features[k] = row.get('features', features[t])
    size[k] = row.get('footprint', size[t])
    costs[k] = amount(row['materials'])
    if 'requiredResearch' in row:
        unlock[k] = row['requiredResearch']

study, parents, rewards, cycles, fees = {}, {}, {}, {}, {}
for r in table('ResearchConfig')['researches']:
    k = legacy[r['researchId']]
    study[k] = r
    parents[k] = [legacy[p] for p in r['prerequisiteIds']]
    rewards[k] = [legacy[x.get('recipeId', x.get('buildingId'))] for x in r['rewards']]
for r in pack['researches']:
    study[r['id']] = r
    parents[r['id']], rewards[r['id']] = r['prerequisites'],r['unlocks']
for k,r in study.items():
    name[k] = r['displayName']
    cycles[k] = ceil(F(r['requiredProgress']) / r['progressPerCycle'])
    fees[k] = scale(amount(r['ingredients']), cycles[k])
    for child in rewards[k]:
        if ':building/' in child:
            assert unlock[child] == k
        else:
            assert child not in unlock
            unlock[child] = k

jobs = {}
for row in table('CrafterRecipeConfig')['recipes'] + pack['recipes']:
    used = amount(row.get('ingredients', []) + row.get('fluidIngredients', []))
    made = amount(row.get('fluidOutputs', []) + row.get('byproducts', []))
    fixed = amount(row.get('catalysts', []))
    if isinstance(row['id'], int):
        k, owner = legacy[row['id']], legacy[row['buildingId']]
        if 'outputItemId' in row:
            made[legacy[row['outputItemId']]] += row.get('outputAmount',1)
        name[k] = '기본 / ' + text(made)
    else:
        k, owner = row['id'], row['building']
        if 'output' in row:
            made.update(amount([row['output']]))
    craft = features[owner]['crafting']
    jobs[k] = Job(owner, used, made, fixed, F(row['craftTime']) / craft['speed'],
                  F(liquids(used).total()) / craft.get('fluidInputPerSecond', 4),
                  F(liquids(made).total()) / craft.get('fluidOutputPerSecond', 4))
sources = {}
for k, row in deposits.items():
    if ':item/' in k:
        sources[k] = Job(miner, Counter(), Counter({k:1}), Counter(), F(1) / features[miner]['mining']['speed'])
for b, row in features.items():
    if 'waterIntake' in row:
        a = row['waterIntake']
        k = a['fluid'] if 'fluid' in a else legacy[a['fluidId']]
        n = a['amountPerCycle']
        sources[k] = Job(b, Counter(), Counter({k:n}), Counter(), F(a['cycleSeconds']), F(0),
                         F(n) / a['maximumTransferPerSecond'])
process = jobs | sources
normal = {}
for k,j in process.items():
    if len(j.produced) == 1:
        normal.setdefault(next(iter(j.produced)), k)
normal.update({k:k for k in sources})
substitute = {key('item', k):key('recipe','sift_' + k) for k in ('quartz','shale','amber')}
brine = key('fluid','brine')
substitute[brine] = key('recipe','brine')
co, duplex = key('recipe','coetch'),key('recipe','duplex')
beacon, assembly, intake = [key('building', v) for v in ('beacon','assembly','intake')]
assert len(pack['goals']) == 4


class Ledger:
    """A finite sequential stock, not a model of belt or cell placement. Every debit has a prior credit."""
    def __init__(self, campaign=False, dry=False):
        self.campaign, self.dry = campaign, dry
        self.routes = normal | (substitute if dry else {})
        self.built = Counter()
        self.done = set()
        self.completed = set()
        self.stock = starter.copy() if campaign else Counter()
        self.starting = self.stock.copy()
        self.cost = defaultdict(Counter)
        self.batches, self.held, self.made, self.raw = Counter(), Counter(), Counter(), Counter()
        self.running = set()
        self.trace, self.stages = [], []
        self.stage = 'order'
        self.lab_seconds = F(0)
        self.lab_cycles = 0

    def take(self, kind, stock):
        for k,qty in stock.items():
            if qty > self.stock[k]:
                maker = self.routes[k]
                shortage = qty - self.stock[k]
                self.run(maker, ceil(F(shortage) / process[maker].produced[k]))
            assert qty <= self.stock[k], (self.stage, k, qty, self.stock[k])
            self.stock[k] -= qty
            self.cost[kind][k] += qty

    def run(self, k, count):
        if not count:
            return
        assert count > 0 and int(count) == count and k not in self.running, (k, self.running)
        job = process[k]
        if self.campaign:
            assert self.built[job.owner] and (k not in unlock or unlock[k] in self.done), (self.stage, k, job.owner)
        self.running.add(k)
        if job.retained and not self.batches[k]:
            self.take('catalyst', job.retained)
            self.held.update(job.retained)
        self.take('production', scale(job.used, count))
        self.batches[k] += count
        made = scale(job.produced,count)
        self.made.update(made)
        if k in sources:
            self.raw.update(made)
        self.stock.update(made)
        self.trace.append((self.stage, k, count))
        self.running.remove(k)

    def build(self, building, count=1):
        if building in unlock:
            assert unlock[building] in self.done, (building, self.done)
        self.take('construction', scale(costs[building], count))
        self.built[building] += count

    def learn(self, k):
        self.stage = k
        assert self.built[lab] == 1 and set(parents[k]) <= self.done and k not in self.done
        self.take('research',fees[k])
        self.lab_seconds += cycles[k] * F(study[k]['cycleDuration']) / features[lab]['research']['speed']
        self.lab_cycles += cycles[k]
        self.done.add(k)
        for building in rewards[k]:
            if building in named and ':building/' in building and building != beacon:
                if self.dry and building == intake:
                    continue
                self.build(building, 2 if building == assembly else 1)

    def deliver(self,index):
        row = pack['goals'][index]
        self.stage = row['id']
        assert set(row['prerequisites']) <= self.completed
        for condition in row['buildings']:
            assert self.built[condition['building']] >= condition['count']
        self.take('delivery',amount(row['deliveries']))
        self.completed.add(row['id'])

    def checkpoint(self, label):
        self.stages.append(dict(stage=label,raw=dict(self.raw),study=len(self.done), completed=len(self.completed),
                                cycles=self.lab_cycles,seconds=self.lab_seconds,energy=self.energy,
                                batches=dict(self.batches), inventory=dict(+self.stock)))

    @property
    def energy(self):
        return sum(n * process[k].seconds * process[k].power for k,n in self.batches.items()) + \
            self.lab_seconds * features[lab]['workPower']['maximumConsumption']

    @property
    def seconds(self):
        return sum(n * process[k].seconds for k,n in self.batches.items()) + self.lab_seconds

    def validate(self):
        debit = sum(self.cost.values(), Counter())
        assert self.starting + self.made == debit + self.stock
        assert self.held == self.cost['catalyst']
        assert all(v >= 0 for v in self.stock.values())
        assert all(self.batches[m] for m in self.raw)
        return self

    def result(self):
        return dict(batches=self.batches, sources=self.raw, buildings=self.built, costs=dict(self.cost),
                    starting=self.starting, produced=self.made, leftover=+self.stock, catalyst=self.held,
                    energy=self.energy, ideal_machine_seconds=self.seconds, lab_seconds=self.lab_seconds,
                    lab_cycles=self.lab_cycles, stages=self.stages, orders=self.trace)


def order(n, pairs=0, dual=0, dry=False, target=None):
    run = Ledger(dry=dry)
    run.run(co,pairs)
    run.run(duplex,dual)
    run.take('order',scale(costs[beacon],n) if target is None else target)
    return run.validate()


def tech(code):
    if code in ('logistics_distribution','material_processing','coal_power','drone_logistics'):
        return 'base:research/' + code
    return key('research', code)


plan = [tech(k) for k in ('survey material_processing strata springfield wind logistics_distribution salvage '
                         'coal_power heat phase reflux damping readout drone_logistics downhole uplink lock array').split()]
assert set(study) == set(plan)


def campaign(pairs=0, dual=0, dry=False, extra_study=True):
    run = Ledger(True,dry)
    run.stage = 'bootstrap'
    for b in (pole,belt,miner,crafter,lab):
        run.build(b)
    assert not run.batches
    run.checkpoint(run.stage)
    for k in plan:
        if k == tech('reflux') and not extra_study:
            continue
        run.learn(k)
        if k == tech('survey'):
            run.deliver(0)
        if k == tech('phase'):
            run.deliver(1)
        if k == tech('reflux'):
            run.run(co,pairs)
            run.run(duplex,dual)
        if k == tech('lock'):
            # The player submits during the first gyro job. This ledger only verifies physical inputs.
            run.run(key('recipe','gyro'),1)
            run.deliver(2)
        if k == tech('array'):
            run.build(beacon,3)
            run.deliver(3)
        run.checkpoint(k)
    assert len(run.completed) == 4
    assert len(run.done) == len(plan) - int(not extra_study)
    return run.validate()


def acceptable(run):
    # End with less than one normal batch of every co-product. Avoid planning stockpiled output.
    for job in (co,duplex):
        for k in jobs[job].produced:
            if run.stock[k] >= jobs[normal[k]].produced[k]:
                return False
    return True


def scenarios():
    values = {}
    for a in range(37):
        for b in range(37):
            run = campaign(a,b)
            if not acceptable(run):
                continue
            n = sum(run.batches[k] for k in jobs)
            values[a,b] = dict(coetch=a,duplex=b,raw=run.raw,energy=run.energy,
                               craft_batches=n,seconds=run.seconds,held=run.held,remaining=+run.stock)
    assert not any(a == 36 or b == 36 for a,b in values)
    return values


def write_json(filename, obj):
    def scalar(value):
        if isinstance(value,F):
            return value.numerator if value.denominator == 1 else float(value)
        raise TypeError(type(value))
    (evidence / filename).write_text(json.dumps(obj, default=scalar, ensure_ascii=False, indent=2, sort_keys=True) + '\n',
                                     encoding='utf8',newline='\n')


def compare():
    options = scenarios()
    both = [k for k in options if 0 not in k]
    by_time = lambda pair: (options[pair]['seconds'],options[pair]['energy'],pair)
    by_energy = lambda pair: (options[pair]['energy'],options[pair]['seconds'],pair)
    by_water = lambda pair: (options[pair]['raw'][brine], by_time(pair))
    picks = dict(lowestEnergy=min(options,key=by_energy),shortest=min(options,key=by_time),
                 lowestWater=min(options,key=by_water),bothShortest=min(both,key=by_time),
                 mostDual=min(both,key=lambda pair:(-pair[1],by_time(pair))))
    print(len(options),'admissible')
    for code,pair in picks.items():
        result = options[pair]
        print(code,pair,number(result['energy']),number(result['seconds']),text(result['raw']))
    write_json('Choices.json', dict(bounds=[0,36], tried=37**2, kept=len(options),best=picks,
                                     candidates=list(options.values())))
    return picks


if __name__ == '__main__':
    picks = compare()
    runs = dict(one=order(1), three=order(3), dry=campaign(dry=True), all=campaign(), standard=campaign(extra_study=False),
                paired=campaign(*picks['bothShortest']), water=campaign(*picks['lowestWater']),
                lowEnergy=campaign(*picks['lowestEnergy']), strongDual=campaign(*picks['mostDual']))
    assert sum(v for k,v in runs['one'].batches.items() if k in jobs) == 357
    assert {short(k):v for k,v in runs['one'].raw.items()} == dict(iron_ore=44,copper_ore=75,coal=6,
                                                                quartz=42,shale=24,amber=30,brine=120)
    assert not set(substitute) & runs['dry'].raw.keys()
    assert runs['all'].lab_cycles == 99
    write_json('Orders.json',dict(inputs=hashes,plan=plan, chosen=picks,
                                  runs={k:r.result() for k,r in runs.items()}))
