"""Read the shipped base tables and the external pack. No Unity or installed mods required."""
from collections import Counter, defaultdict
from dataclasses import dataclass
from decimal import Decimal
from fractions import Fraction as F
from graphlib import TopologicalSorter
from hashlib import sha256
import heapq
import json
from math import ceil
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
PACK = ROOT / "Mod" / "sounding" / "manifest.json"
BASE = ROOT.parent / "Assets" / "Resources" / "Config"
REPORT = ROOT / "Reports" / "Balance.md"
MINER = "base:building/miner"
LAB = "base:building/research_building"
COAL_PLANT = "base:building/coal_generator"
MAIN = "base:building/main_facility"
COAL = "base:item/coal"
BEACON = "sounding:building/beacon"
PROBE = "sounding:item/probe"
RECEIVER = "sounding:item/receiver"
DYNAMO = "sounding:building/dynamo"
NOMINAL = Counter({PROBE: 1, RECEIVER: 1})


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"), parse_float=F)


def table(name):
    return read(BASE / (name + ".json"))


def scaled(items, scale):
    return Counter({k: scale * v for k, v in items.items()})


def load_counts(rows):
    counts = Counter()
    for row in rows:
        if "itemId" in row or "fluidId" in row:
            key = legacy[row.get("itemId", row.get("fluidId"))]
        else:
            key = row.get("item", row.get("fluid"))
        counts[key] += row.get("amount", row.get("quantity"))
    return counts


def fluid(amounts):
    return Counter({k: v for k, v in amounts.items() if ":fluid/" in k})


def short(key):
    return key.split("/")[-1]


def number(x):
    fraction = F(x)
    return f"{Decimal(fraction.numerator) / fraction.denominator:.4f}".rstrip("0").rstrip(".")


def listing(amounts):
    return " / ".join(f"{names.get(k, short(k))} {number(v)}" for k, v in amounts.items() if v) or "없음"


@dataclass
class Process:
    machine: str
    inputs: Counter
    outputs: Counter
    seconds: F
    in_seconds: F
    out_seconds: F

    @property
    def period(self):
        return max(self.seconds, self.in_seconds, self.out_seconds)

    @property
    def power(self):
        return features[self.machine].get("workPower", {}).get("maximumConsumption", 0)


legacy = {row["legacyId"]: row["key"] for row in table("ContentCatalog")["entries"]}
names = {v: short(v) for v in legacy.values()}
names.update({
    "base:building/crafter": "기본 제작기",
    "base:building/miner": "기본 채굴기",
    "base:building/water_intake": "취수기",
    "base:building/coal_generator": "석탄 발전기",
    "base:building/research_building": "기본 연구 시설",
    "base:building/belt": "벨트",
    "base:building/power_pole": "전신주",
    "base:item/stone": "돌",
    "base:item/iron": "철",
    "base:item/copper": "구리",
    "base:item/iron_ore": "철광석",
    "base:item/copper_ore": "구리 광석",
    "base:item/iron_stick": "철 막대",
    "base:item/copper_stick": "구리 막대",
    "base:item/drone": "드론",
    "base:item/coal": "석탄",
    "base:fluid/water": "물",
    "base:fluid/steam": "증기",
})
stack = {legacy[r["ItemId"]]: r["MaxStack"] for r in table("ItemConfig")["Items"]}
stack.update({legacy[r["fluidId"]]: r["maxStack"] for r in table("FluidConfig")["fluids"]})
pack = read(PACK)
world = table("WorldGenerationConfig")
deposits = {legacy[r.get("itemId", r.get("fluidId"))]: r for r in world["configs"]}
for obj in pack["items"] + pack["fluids"]:
    names[obj["id"]] = obj["displayName"]
    stack[obj["id"]] = obj["maxStack"]
    if "deposit" in obj or "source" in obj:
        deposits[obj["id"]] = obj.get("deposit", obj.get("source"))

features, costs, requires = {}, defaultdict(Counter), {}
for row in table("BuildingDefinitions")["buildingDefinitions"]:
    key = legacy[row["buildingId"]]
    features[key] = row["features"]
    if not row["isUnlockedByDefault"]:
        requires[key] = legacy[row["requiredResearchId"]]
for row in table("BuildingConstructionMaterials")["buildingConstructionMaterials"]:
    costs[legacy[row["buildingId"]]].update(load_counts([row]))
for obj in pack["buildings"]:
    key = obj["id"]
    names[key] = obj["displayName"]
    features[key] = obj.get("features", features[obj["template"]])
    costs[key] = load_counts(obj["materials"])
    if "requiredResearch" in obj:
        requires[key] = obj["requiredResearch"]

research, parents, rewards = {}, {}, {}
base_study = table("ResearchConfig")
for row in base_study["researches"]:
    key = legacy[row["researchId"]]
    research[key] = row
    parents[key] = [legacy[x] for x in row["prerequisiteIds"]]
    rewards[key] = [legacy[r.get("recipeId", r.get("buildingId"))] for r in row["rewards"]]
for row in pack["researches"]:
    key = row["id"]
    research[key] = row
    parents[key] = row["prerequisites"]
    rewards[key] = row["unlocks"]
for key, row in research.items():
    names[key] = row["displayName"]
    for unlock in rewards[key]:
        if ":building/" in unlock:
            assert requires[unlock] == key
        else:
            assert unlock not in requires
            requires[unlock] = key
cycles = {k: ceil(F(v["requiredProgress"]) / v["progressPerCycle"]) for k, v in research.items()}
study_costs = {k: scaled(load_counts(v["ingredients"]), cycles[k]) for k, v in research.items()}

recipes = {}
for row in table("CrafterRecipeConfig")["recipes"] + pack["recipes"]:
    key = row["id"]
    ins = load_counts(row.get("ingredients", []) + row.get("fluidIngredients", []))
    outs = load_counts(row.get("fluidOutputs", []))
    if isinstance(key, int):
        machine = legacy[row["buildingId"]]
        if "outputItemId" in row:
            outs[legacy[row["outputItemId"]]] = row.get("outputAmount", 1)
        assert not row.get("conditions") and not row.get("byproducts")
        assert (key in base_study["initiallyUnlockedRecipeIds"]) == (legacy[key] not in requires)
        key = legacy[key]
    else:
        machine = row["building"]
        assert key in requires
        if "output" in row:
            outs.update(load_counts([row["output"]]))
    craft = features[machine]["crafting"]
    recipes[key] = Process(machine, ins, outs, F(row["craftTime"]) / craft["speed"],
                           F(fluid(ins).total()) / craft.get("fluidInputPerSecond", 4),
                           F(fluid(outs).total()) / craft.get("fluidOutputPerSecond", 4))

sources = {}
for key, row in deposits.items():
    if ":item/" in key:
        sources[key] = Process(MINER, Counter(), Counter({key: 1}),
                               F(1) / features[MINER]["mining"]["speed"], 0, 0)
for machine, feats in features.items():
    if "waterIntake" in feats:
        intake = feats["waterIntake"]
        key = intake["fluid"] if "fluid" in intake else legacy[intake["fluidId"]]
        volume = intake["amountPerCycle"]
        assert volume <= intake["outputCapacity"]
        sources[key] = Process(machine, Counter(), Counter({key: volume}), F(intake["cycleSeconds"]),
                               0, F(volume) / intake["maximumTransferPerSecond"])


starter = load_counts(table("StartingItemConfig")["items"])
bootstrap = Counter({MINER: 1, "base:building/crafter": 1, "base:building/power_pole": 2,
                     "base:building/belt": 5, LAB: 1})
bootstrap_cost = sum((scaled(costs[k], n) for k, n in bootstrap.items()), Counter())
assert bootstrap_cost <= starter and all(k not in requires for k in bootstrap)


def closure(completed, blocked=()):
    """Infinite-horizon reachability by repeated production and construction. No finite starter stock."""
    known = {MAIN, *bootstrap} | completed
    previous_size = 0
    while previous_size != len(known):
        previous_size = len(known)
        for building in features:
            if requires.get(building) in completed | {None} and costs[building].keys() <= known:
                known.add(building)
        for key, process in sources.items():
            if (key not in blocked and process.machine in known
                    and deposits[key]["weight"] and deposits[key]["cellFillChance"]):
                known.add(key)
        for key, process in recipes.items():
            if (requires.get(key) in completed | {None} and process.machine in known
                    and process.inputs.keys() <= known):
                known.add(key)
                known.update(process.outputs)
    return known


def ancestors(key):
    return {key}.union(*(ancestors(parent) for parent in parents[key]))


def progression(blocked=()):
    order = list(TopologicalSorter(parents).static_order())
    survey = "sounding:research/survey"
    order.insert(0, order.pop(order.index(survey)))
    done, plan, gaps = set(), [], {}
    for key in order:
        prior = ancestors(key) - {key}
        missing = study_costs[key].keys() - closure(prior, blocked)
        if missing:
            gaps[key] = sorted(missing)
    while len(plan) < len(order):
        available = closure(done, blocked)
        assert LAB in available, "No renewable lab access"
        key = next((k for k in order if k not in done and set(parents[k]) <= done
                    and study_costs[k].keys() <= available), None)
        assert key, f"Unreachable research {set(order) - done}"
        done.add(key)
        plan.append(key)
    missing = (set(features) | set(recipes) | set(stack)) - closure(done, blocked)
    assert not missing, f"Unreachable definitions {missing}"
    for key, unlocks in rewards.items():
        if key.startswith("sounding:"):
            pending = set(unlocks) - closure(ancestors(key), blocked)
            assert not pending, f"Unlocks need another branch: {key}, {pending}"
    return plan, gaps


processes = recipes | sources
choices = defaultdict(list)
for key, task in processes.items():
    for output in task.outputs:
        choices[output].append(key)


def preferred_routes():
    """Prefer ores and wells over substitutes, and dry bar rolling over steam-assisted rolling."""
    return {out: out if out in sources else options[0] for out, options in choices.items()}


class Demand:
    def __init__(self, target, *, lots=False, routes=None):
        """Accumulate demand before rounding shared ingredients. Count each co-output once."""
        self.target = Counter(target)
        self.need, self.produced, self.batches = Counter(target), Counter(), Counter()
        selected = preferred_routes() | (routes or {})
        self.dependencies = {}

        def visit(product):
            producer = selected[product]
            assert product in processes[producer].outputs
            if producer not in self.dependencies:
                self.dependencies[producer] = set()
                for ing in processes[producer].inputs:
                    self.dependencies[producer].add(visit(ing))
            return producer

        for k in target:
            visit(k)
        # Co-products are credited before an independent top-up producer runs.
        for producer in self.dependencies:
            for k in processes[producer].outputs:
                top_up = selected[k]
                if producer != top_up and top_up in self.dependencies:
                    self.dependencies[producer].add(top_up)
        graph = {k: sorted(v) for k, v in self.dependencies.items()}
        for producer in reversed(tuple(TopologicalSorter(graph).static_order())):
            task = processes[producer]
            count = max(F(self.need[k] - self.produced[k]) / qty
                        for k, qty in task.outputs.items() if selected[k] == producer)
            if count <= 0:
                continue
            n = ceil(count) if lots else count
            self.batches[producer] = n
            self.need.update(scaled(task.inputs, n))
            self.produced.update(scaled(task.outputs, n))
        assert self.need <= self.produced, "Unsatisfied demand"
        self.excess = self.produced - self.need
        self.raw = Counter({k: n * sources[k].outputs[k] for k, n in self.batches.items() if k in sources})
        self.energy = sum(n * processes[k].seconds * processes[k].power for k, n in self.batches.items())

    def loads(self, seconds):
        return Counter({k: n * processes[k].period / F(seconds) for k, n in self.batches.items()})

    def equipment(self, seconds):
        counts = Counter()
        for k, load in self.loads(seconds).items():
            counts[processes[k].machine] += ceil(load)
        return counts


def build_materials(buildings):
    rows = Counter()
    for k, n in buildings.items():
        rows.update(scaled(costs[k], n))
    return rows


def verify_orders():
    """Independently re-order individual batches against a retained surplus inventory."""
    substitutes = {k: next(r for r in choices[k] if r in recipes)
                   for k in deposits if k.startswith("sounding:")}
    for options in ({}, {"base:item/iron_stick": "sounding:recipe/die_rod"}, substitutes):
        routes = preferred_routes() | options
        stock, orders = Counter(), Counter()

        def withdraw(item, quantity):
            key = routes[item]
            task = processes[key]
            while stock[item] < quantity:
                for material, amount in task.inputs.items():
                    withdraw(material, amount)
                stock.update(task.outputs)
                orders[key] += 1
            stock[item] -= quantity

        for n in range(1, 11):
            for k, amount in costs[BEACON].items():
                withdraw(k, amount)
            if n in (1, 3, 10):
                result = Demand(scaled(costs[BEACON], n), lots=True, routes=options)
                assert result.batches == orders and result.excess == +stock


def condition_check():
    cases = []
    for key, task in recipes.items():
        for amounts in (task.inputs, task.outputs):
            for k, n in amounts.items():
                assert 0 < n <= stack[k], f"{key} exceeds {k} stack"
        if not key.startswith("base:"):
            notes = []
            building = next((b for b in pack["buildings"] if b["id"] == task.machine), {})
            for row in building.get("behavior", {}).get("when", []):
                kind = row["type"]
                if kind == "powerAtLeast":
                    notes.append("공급률 ≥ " + number(row["ratio"] * 100) + "%")
                    continue
                item, amount = row["item"], row["amount"]
                if kind == "storedAtLeast":
                    assert item in task.inputs and amount <= stack[item], key
                    notes.append(f"{names[item]} ≥ {amount} (소모 {task.inputs[item]})")
                elif kind == "storedBelow":
                    assert task.inputs[item] < amount, key
                    notes.append(f"{names[item]} < {amount}")
                elif kind == "outputBelow":
                    assert item in task.outputs and amount > 0, key
                    notes.append(f"{names[item]} 출력 < {amount}")
                else:
                    raise ValueError(f"Check cold-start condition manually for {key} / {kind}")
            if notes:
                cases.append((short(key), " / ".join(notes)))
    return cases


def period(k, hz=None):
    task = processes[k]
    if not hz or k not in recipes:
        return task.period
    return max(F(ceil(task.seconds * hz) + 1, hz), task.in_seconds, task.out_seconds)


def schedule(demand, lines, hz=None):
    """Ideal lot scheduler, one dedicated queue per process and one shared store per good."""
    inventory, idle, left, queue = Counter(), Counter(lines), Counter(demand.batches), []
    now = peak = 0
    while left.total() or queue:
        for k in sorted(left):
            task = processes[k]
            while left[k] and idle[k] and all(inventory[i] >= n for i, n in task.inputs.items()):
                inventory.subtract(task.inputs)
                heapq.heappush(queue, (now + period(k, hz), k))
                idle[k] -= 1
                left[k] -= 1
        assert queue, f"Stuck at {left} with {inventory}"
        peak = max(peak, sum(processes[k].power for _, k in queue))
        now = queue[0][0]
        while queue and queue[0][0] == now:
            _, k = heapq.heappop(queue)
            idle[k] += 1
            inventory.update(processes[k].outputs)
    assert inventory == demand.target + demand.excess
    return now, peak


def study_slots():
    worst = Counter()
    for row in research.values():
        worst |= load_counts(row["ingredients"])
    return sum(ceil(F(2 * amount, stack[k])) for k, amount in worst.items())


def power_plan(equipment):
    """Peak capacity on the main grid, including extra miners feeding coal generators."""
    peak = sum(features[k].get("workPower", {}).get("maximumConsumption", 0) * n
               for k, n in equipment.items())
    base = features[MAIN]["powerGeneration"]["maximumGeneration"]
    plant = features[COAL_PLANT]["powerGeneration"]
    output = plant["maximumGeneration"]
    fuel = next(f["energyPerItem"] for f in plant["fuelStorage"]["fuels"] if legacy[f["itemId"]] == COAL)
    n = 0
    while True:
        burn = F(n * output) / fuel
        miners = ceil(burn * sources[COAL].period)
        total_power = peak + miners * sources[COAL].power
        if base + n * output >= total_power:
            return peak, total_power, n, miners, burn * 60, base + n * output
        n += 1


def table_lines(header, rows):
    def line(cols):
        return "| " + " | ".join(map(str, cols)) + " |"
    return [line(header), line(["---"] * len(header)), *(line(r) for r in rows), ""]


def studies_report(plan, gaps):
    report = ["## 연구와 건설의 시작 조건", "",
              f"기본 게임의 초기 지급은 {listing(starter)}. 시험용 기초 배치는 {listing(bootstrap)}로 잡았다. "
              f"건설 소요량은 {listing(bootstrap_cost)}, 잔량은 {listing(starter - bootstrap_cost)}다. "
              "벨트 수와 전신주 수는 자재 여유를 확인하는 예시다. 원점에서 광맥까지 닿는다고 가정하지 않는다. 아래 첫 세 연구에는 철 23개가 든다. 이 배치의 잔량 16개에 더해 철 7개 이상을 제련해 일반 창고나 주 시설로 빼 둔다. 채굴 10 + 제련 20 + 연구 20은 주 시설 40을 넘으므로 제련을 먼저 하거나 연구 지연을 감수한다. 연구 시설은 두 주기분씩 공급하고 연구 전환 때 잔여물 회수를 기다린다.", "",
              "주 시설과 기초 배치에서 출발해 확인한 광맥/샘을 사용할 수 있다고 가정했다. "
              "잠금 해제와 건설 재료 확보, 채취 가능 여부, 제작 재료 확보를 변화가 없을 때까지 반복했다. "
              "건설과 연구에는 일회성 지급품을 빼고 재생산 가능한 재료만 허용했다. "
              "다음은 재료 확보가 가능한 한 가지 순서다. 해금에 필요한 모든 선행 연구를 포함한다.", ""]
    rows = []
    total_time = 0
    for i, key in enumerate(plan, 1):
        seconds = F(cycles[key] * research[key]["cycleDuration"]) / features[LAB]["research"]["speed"]
        total_time += seconds
        rows.append((i, names[key], ", ".join(names[p] for p in parents[key]) or "없음",
                     cycles[key], listing(study_costs[key]), number(seconds)))
    report += table_lines(["순서", "연구", "선행", "주기 수", "총 재료", "초"], rows)
    base_seconds = sum(F(cycles[k] * row["cycleDuration"]) / features[LAB]["research"]["speed"]
                       for k, row in research.items() if k.startswith("base:"))
    report += [f"기본 연구 시설 1대, 전력 100%, 물류 대기 0 기준 기본 {number(base_seconds)}초 + "
               f"신규 {number(total_time - base_seconds)}초 = 총 {number(total_time)}초, "
               f"연구 자체 에너지 {number(total_time * features[LAB]['workPower']['maximumConsumption'])}. "
               f"재료별 최대 주기분을 두 번 저장할 고정 슬롯은 {study_slots()}/120칸이다. "
               "중간 전환과 여러 연구실의 초과 기여, 불필요한 재료 회수는 계산에서 뺐다.", ""]
    if gaps:
        report += ["명시된 선행 연구만 완료하면 아직 제작할 수 없는 재료가 있다. "
                   "위 권장 순서로 다른 분기도 진행해야 한다.", ""]
        report += table_lines(["연구", "부족한 재료"],
                              [(names[k], ", ".join(names[i] for i in miss)) for k, miss in gaps.items()])
    else:
        report += ["각 연구의 선행 연구만 완료해도 그 연구 재료를 생산할 수 있다. "
                   "신규 연구별로 해당 노드와 선행 노드만 완료했을 때 보상 건물을 지을 수 있고 "
                   "보상 레시피의 입력도 확보할 수 있었다. 연구 순환과 제작/건설 잠금으로 인한 "
                   "도달 불능 항목은 검출되지 않았다.", ""]
    return report


def reserve(counts):
    """Count one-time storage thresholds beyond the recipe's consumption."""
    stash = Counter()
    for obj in pack["buildings"]:
        for rule in obj.get("behavior", {}).get("when", []):
            if rule["type"] != "storedAtLeast":
                continue
            item = rule["item"]
            for k, count in counts.items():
                task = processes[k]
                if task.machine == obj["id"]:
                    stash[item] += max(0, rule["amount"] - task.inputs[item]) * count
    return +stash


def throughput_report(run):
    assert not run.excess, "Steady state requires co-product outlets"
    loads = run.loads(60)
    equipment = run.equipment(60)
    peak, total, plants, coal_miners, burn, supply = power_plan(equipment)
    max_load = max(loads.values())
    tight = [short(k) for k, v in loads.items() if v == max_load]
    ideal_rate = min(F(ceil(v)) / v for v in loads.values())
    lines = Counter({k: ceil(v) for k, v in loads.items()})
    buffers = reserve(lines)
    report = ["## 두 제품을 각각 분당 1개씩 만드는 상시 라인", "",
              "분수 묶음을 허용한 장기 평균이다. 최종품과 중간품을 함께 만드는 경우 해당 생산량을 합쳤다. "
              "건물 한 대에 레시피 하나, 채굴기 한 대에 광종 하나를 배정하고 공정별 필요 대수를 올림했다. "
              "유체 여러 종은 같은 방향의 초당 전송 예산을 공유한다.", "",
              f"- 분당 투입 원료는 {listing(run.raw)}.",
              f"- 분당 소비 유체는 {listing(fluid(run.need))}. 다른 유체로 바뀌는 중간 단계도 따로 센다.",
              f"- 소요 설비 {equipment.total()}대는 {listing(equipment)}.",
              f"- 묶음당 소비량을 넘는 착수용 입력 재고는 {listing(buffers)}. 출력을 계속 비운다.",
              f"- 모두 한 대씩일 때 최대 부하 공정은 {', '.join(tight)}. "
              f"표의 배치로 분당 각 {number(ideal_rate)}개가 이론 상한이다.", ""]
    rows = []
    for k, load in sorted(loads.items(), key=lambda kv: (-kv[1], kv[0])):
        task = processes[k]
        n = run.batches[k]
        rows.append((short(k), names[task.machine], number(n), listing(scaled(task.outputs, n)),
                     number(task.seconds), number(task.in_seconds), number(task.out_seconds),
                     number(load), ceil(load), number(task.power * ceil(load))))
    report += table_lines(["공정/채취원", "건물", "묶음/분", "총 산출/분", "작업 초/회", "유입 초/회",
                           "유출 초/회", "대수 환산", "배치", "정격 합"], rows)
    report += ["시간은 작업/유입/유출 중 가장 긴 값을 적용했다. 취수기는 샘에서 취수한 뒤 배관으로 전송한다. "
               "입출력 중첩과 충분한 버퍼를 가정한 이론 상한이다. "
               "제작기 내부 용량, 빈 망 혼합, 첫 주기 충전과 틱 경계 때문에 실제 생산은 느려질 수 있다.", "",
               "### 전력과 연료", "",
               f"작업 자체의 분당 에너지는 {number(run.energy)}, 평균 전력은 {number(run.energy/60)} 에너지/초다. "
               f"모든 표의 설비가 동시에 요청하면 {number(peak)}까지 뛴다. "
               f"주 시설 {features[MAIN]['powerGeneration']['maximumGeneration']}과 석탄 발전기 {plants}대, "
               f"연료 전용 채굴기 {coal_miners}대를 더하면 총 수요 {number(total)}, 공급 {number(supply)}. "
               f"발전기 정격을 모두 채울 경우 석탄은 분당 {number(burn)}개가 든다. "
               "이는 발전 설비의 연료 공급 설계치다. 실제 연료량은 무연료 발전을 우선하고 남은 수요에 따라 달라진다.", "",
               "연구/부가 설비/장거리 펌프/드론 충전은 별도다. 전체 공급률이 낮으면 생산 개시 조건이 있는 설비에 "
               "전력은 배정되지만 작업을 시작하지 못할 수 있다. 조건부 라인을 별도 망으로 분리하거나 발전 여유를 둔다.", ""]
    return report


def goal_report(run):
    target = costs[BEACON]
    one = Demand(target, lots=True)
    three = Demand(scaled(target, 3), lots=True)
    per_min = Demand(scaled(target, F(1, 6)))
    nominal_lines = Counter({k: ceil(v) for k, v in run.loads(60).items()})
    lines = Counter({k: ceil(v) for k, v in per_min.loads(60).items()})
    report = ["## 관측소 한 기와 세 기", "",
              f"한 곳의 건설 재료는 {listing(target)}. "
              "창고에 남는 중간품은 다음 현장으로 넘긴다. 세 기를 모아 만들 때는 전체 수요를 합산한 뒤 "
              "공정별 묶음을 올림했다. 채굴/취수도 같은 규칙을 썼다.", "",
              f"- 한 기의 채취량은 {listing(one.raw)}. 작업 에너지는 {number(one.energy)}.",
              f"- 한 기의 공정 잔량은 {listing(one.excess)}.",
              f"- 세 기의 채취량은 {listing(three.raw)}. 작업 에너지는 {number(three.energy)}.",
              f"- 세 기를 따로 만드는 경우보다 작업 에너지를 {number(3*one.energy - three.energy)} 절약한다.",
              "", "아래 표의 필요량은 최종 건설과 하위 공정 소비를 함께 센다.", ""]
    rows = []
    for k in sorted(three.batches):
        task = processes[k]
        for item, volume in task.outputs.items():
            rows.append((names[item], short(k), number(volume), number(one.need[item]),
                         number(one.batches[k]), number(three.need[item]), number(three.batches[k]),
                         number(three.produced[item]), number(three.excess[item])))
    report += table_lines(["품목/유체", "출처", "회당", "1기 필요", "1기 횟수", "3기 필요", "3기 횟수",
                           "3기 생산", "3기 잔량"], rows)
    peak, total, plants, miners, _, supply = power_plan(per_min.equipment(60))
    report += ["### 연속 증설과 묶음 일정", "",
               "6분에 관측소 한 기분을 공급할 때는 최종 두 제품 외에 건설에 직접 쓰이는 재료도 따로 분기한다. "
               f"추가 설비는 {listing(per_min.equipment(60) - run.equipment(60))}. "
               f"추가 전담 공정은 {listing(lines - nominal_lines)}. 구리 생산은 분당 10.25개에서 12개로, 삼축 감지기는 1개에서 1.5개로 늘린다. "
               f"이 경우 원재료는 분당 {listing(per_min.raw)}, 전력은 평균 {number(per_min.energy/60)}, "
               f"정격 합은 {number(peak)}이다. 석탄 발전기 {plants}대와 연료 채굴기 {miners}대를 더하면 "
               f"공급 {number(supply)}, 정격 수요 {number(total)}, 여유 {number(supply-total)}.", "",
               "제작기는 작업 완료 틱의 다음 판단에서야 출력을 승인한다. 그래서 배출 한 틱을 따로 더한 경우도 비교했다. "
               "제작 시간을 틱 수로 환산해 올림한 뒤 한 틱을 더하며, 배출 틱은 작업 에너지에서 뺐다. "
               "초당 10회와 60회는 감도 분석용 가정이다. 실제 고정 틱률이나 측정한 프레임 속도가 아니다. "
               "아래 수치는 작업 완료 시점의 부동소수점 오차와 입출력 지연을 제외한다.", ""]
    rates = []
    for label, stream in (("탐침 1 + 수신기 1", run), ("탐침 1 + 수신기 1 + 자이로 0.5", per_min)):
        for hz in (None, 10, 60):
            loads = Counter({k:n*period(k, hz) / 60 for k, n in stream.batches.items()})
            first, second = loads.most_common(2)
            rates.append((label, f"{hz}회/초" if hz else "연속", short(first[0]),
                          number(1 / first[1]), short(second[0]), number(1 / second[1])))
    report += table_lines(["제품 비율", "배출 가정", "병목", "쌍/분 상한", "다음 병목", "첫 병목 제거 시 상한"], rates)
    report += ["관측소를 연속으로 증설할 때는 구리 제련용 제작기 한 대부터 추가한다. "
               "6분 설계의 목표인 분당 한 쌍에는 한 대로 충분하다. "
               "분당 다섯 쌍에 도전한다면 두 대를 병렬 배치한 뒤 삼축 감지기 재고를 확인한다. "
               "관측소 한 기분 감지기 중 여섯 개는 탐침, 세 개는 자이로가 쓴다. "
               "자이로가 두 개 쌓이면 위상 교정대가 멈추므로 출력 창고를 비워 둔다.", ""]
    report += [
               "설비와 착수용 여유 재고를 준비한 뒤, 공정별 주문을 전부 걸고 빈 공용 창고에서 생산을 시작한다고 가정했다. "
               "모든 설비는 완성된 묶음만 넘기고 재료가 충분한 주문부터 공정 키 순으로 가져간다. "
               "공정별 생산 한도를 정해 불필요한 초과 생산을 막았다. 전력 100%, 운반/운송 지연 0, "
               "무제한 임시 창고를 가정한 독립 계산이다. 연구와 공사 시간은 제외했다.", ""]
    rows = []
    for goals, lot in ((1, one), (3, three), (10, Demand(scaled(target, 10), lots=True))):
        for mode, hz in (("연속", None), ("10틱/초", 10), ("60틱/초", 60),
                         ("60틱/초 + 구리 증설", 60)):
            counts = lines.copy()
            if "증설" in mode:
                counts["base:recipe/copper"] += 1
            duration, peak = schedule(lot, counts, hz)
            rows.append((goals, mode, counts.total(), number(duration), number(duration / (60 * goals)), number(peak)))
    report += table_lines(["기수", "배출 가정", "대수", "총 초", "분/기", "점유 설비 정격의 최대 합"], rows)
    report += ["실제 수요가 없는 배출 틱에도 설비는 점유된다. 마지막 열은 그 설비의 정격까지 포함한 "
               "상한이다. 묶음 공급 시각이 바뀌면 경쟁 순서도 바뀌므로 유한 주문은 더 긴 주기에서 "
               "간혹 먼저 끝날 수 있다. 표의 완료 시간은 최적해가 아니다.", ""]
    return report


def alternate_report():
    new_raw = [r for r in deposits if r.startswith("sounding:")]
    report = ["## 광맥과 샘을 찾기 어려울 때", "",
              "표의 가중치는 후보 패치의 추첨에 쓰인다. 셀 발견 확률이 아니다. "
              "실제 자원은 반경, 채움, 다른 자원의 선점과 혼합 바이옴 판정에 따라 달라진다. "
              "필요 셀 수는 관측소 세 기용으로, 모든 셀에 최대량이 있는 경우와 최소량인 경우의 범위다. "
              "발전 연료와 설비 건설은 제외했다.", ""]
    rows = []
    goal = scaled(costs[BEACON], 3)
    three = Demand(goal, lots=True)
    for k, d in deposits.items():
        regional = [number(next((r["weight"] for r in b.get("resources", []) if r["resource"] == k), d["weight"]))
                    for b in pack["biomes"]]
        need = three.raw[k]
        if "minAmount" in d:
            cells = f"{ceil(F(need,d['maxAmount']))}~{ceil(F(need,d['minAmount']))}"
            size = f"{d['minAmount']}~{d['maxAmount']}"
        else:
            size = "샘"
            cells = 1 if need else 0
        rows.append((names[k], number(d["weight"]), *regional, number(d["cellFillChance"]),
                     f"{d['minPatchRadius']}~{d['maxPatchRadius']}", size, number(need), cells))
    report += table_lines(["자원", "기본", *[b["displayName"] for b in pack["biomes"]], "채움", "반경",
                           "셀당 매장량", "3기 채취", "필요 셀"], rows)
    alternate = {k: next(r for r in choices[k] if r in recipes) for k in new_raw}
    fallback_plan, gaps = progression(new_raw)
    report += ["신규 광맥과 샘을 모두 채취 불가로 두고 건설과 연구의 접근성을 다시 검사했다. "
               "기본 자원으로 합성하면 관측소까지 도달한다. "
               f"가능한 연구 순서는 {' → '.join(names[k] for k in fallback_plan)}.", ""]
    if gaps:
        report += ["대체 경로에서 명시 선행 연구만으로 재료를 만들 수 없는 노드는 "
                   + ", ".join(names[k] for k in gaps) + "이다. 위 순서처럼 다른 분기를 먼저 연다.", ""]
    rows = []
    for k, r in alternate.items():
        process = recipes[r]
        rows.append((names[k], short(r), names[requires[r]], listing(process.inputs), listing(process.outputs)))
    report += table_lines(["대체 대상", "레시피", "필요 연구", "회당 투입", "회당 산출"], rows)
    rows = []
    for label, routes in [("모두 채취", {})] + [(names[k] + "만 합성", {k:r}) for k, r in alternate.items()] + [
            ("모두 합성", alternate)]:
        run = Demand(goal, lots=True, routes=routes)
        rows.append((label, listing(run.raw), number(run.energy), number(run.energy/three.energy),
                     run.equipment(18*60).total()))
    report += table_lines(["3기 기준", "채취 원재료", "작업 에너지", "에너지 배율", "18분 평균 부하 대수"], rows)
    report += ["18분 평균 부하 대수는 주문량을 18분으로 나눠 공정별로 올린 값이다. "
               "첫 생산 지연이 있어 18분 내 완료를 보장하지 않는다. 광맥이 멀면 원거리 운송과 합성 설비를 비교한다. "
               "공정별로 배관을 분리하고 이송이 긴 경우 망 범위를 확인한다. "
               f"기본 한 망의 최대 연결 폭과 높이는 각각 {table('FluidConfig')['maximumNetworkSpan']}칸이다.", ""]
    return report


def generator_report(run):
    gen = features[DYNAMO]["powerGeneration"]
    capacity = gen["maximumGeneration"]
    fuel = gen["fuelStorage"]["fuels"][0]
    k, energy = fuel["item"], fuel["energyPerItem"]
    feed = Demand({k: 1})
    assert energy > feed.energy, "Fuel consumes at least as much energy as it provides"
    per_min = F(60 * capacity) / energy
    full = Demand({k: per_min})
    base_power = features[MAIN]["powerGeneration"]["maximumGeneration"]
    core, _, coal_count, _, _, _ = power_plan(run.equipment(60))
    report = ["## 전용 연료를 자급할 때", "",
              f"{names[DYNAMO]}의 정격은 {number(capacity)} 에너지/초다. "
              f"{names[k]} 1개를 만들려면 장기 평균 {listing(feed.raw)}가 들고, "
              f"채취와 가공에 드는 에너지는 {number(feed.energy)}다. "
              f"연소 에너지 {number(energy)}에서 뺀 순 에너지는 {number(energy - feed.energy)}다. "
              f"실제 제작은 한 묶음에 {recipes[preferred_routes()[k]].outputs[k]}개씩이다.", "",
              f"한 대를 정격으로 1분 가동하면 연료 {number(per_min)}개, "
              f"채취량 {listing(full.raw)}, 연료 생산 평균 전력 {number(full.energy/60)}이 필요하다. "
              f"자급 후 평균 공급 여력은 {number(capacity - full.energy/60)}이다.", ""]
    rows = []
    for count in range(1, 129):
        pipeline = Demand({k: count * per_min})
        feed_peak = power_plan(pipeline.equipment(60))[0]
        total = core + feed_peak
        available = base_power + count * capacity
        if count == 1 or available >= total:
            rows.append((count, number(available), listing(pipeline.equipment(60)), number(feed_peak),
                         number(total), number(available - total)))
        if available >= total:
            break
    else:
        raise ValueError("No stand-alone dynamo plan with up to 128 units")
    report += [f"분당 각 1개 라인(정격 합 {number(core)})에 석탄 발전기 {coal_count}대 대신 전용 발전기로 공급할 때의 "
               "보수적 설계다. 주 시설을 합치고 연료만 만드는 독립 설비를 모두 추가했다. "
               "설비를 공유하거나 연료를 미리 생산하면 동시에 요청할 전력은 달라진다.", ""]
    report += table_lines(["전용 발전기", "공급", "연료 생산 전용 설비", "연료 설비 정격 합", "총수요", "여유"], rows)
    bonus = features[BEACON]["powerGeneration"]["maximumGeneration"]
    report += [f"심층 관측소는 한 기당 무연료 발전 {bonus}을 보탠다. "
               f"세 기를 같은 망에 연결하면 추가 공급 {3 * bonus}, "
               f"전용 발전기 {number(F(3 * bonus, capacity))}대의 정격과 같다. "
               "위 표에는 이 효과를 선반영하지 않았다.", ""]
    report += ["정지한 망에서 자체 재시동하려면 미리 만든 연료를 넣거나 독립된 기초 전력망으로 "
               "연료 라인부터 가동한다. 연료 고갈과 조건부 제작의 전력 부족이 겹치지 않게 한다.", ""]
    return report


def capital_report():
    production = Demand(scaled(costs[BEACON], F(1, 6)))
    equipment = production.equipment(60)
    _, _, plants, miners, _, _ = power_plan(equipment)
    equipment[MINER] += miners
    equipment[COAL_PLANT] += plants
    equipment[LAB] += 1
    materials = build_materials(equipment)
    base = sum((v for k, v in study_costs.items() if k.startswith("base:")), Counter())
    added = sum((v for k, v in study_costs.items() if not k.startswith("base:")), Counter())
    report = ["## 연구/설비 자재의 별도 예산", "",
              "최종품의 원가만 보면 공장 증설 비용이 가려진다. "
              "관측소 한 기분을 6분마다 생산하는 공정과 석탄 발전 설비, 연료 채굴기, "
              f"기본 연구실 한 대를 포함한다. 설비별 대수는 {listing(equipment)}. "
              "벨트, 전신주, 창고, 파이프, 펌프, 드론, 부가 시설, 연구실 동시 운영용 추가 발전은 현장별로 더한다.", "",
              "표는 초기 재고를 차감하지 않은 조달 시나리오다. 모든 자재를 기본 채취 경로로 만들고, "
              "각 행에서만 묶음을 공유한다. 연구와 공사를 따로 진행하면 남은 재료를 재사용할 때까지 "
              "추가 생산이 필요할 수 있다. 에너지는 자재 생산분만 계산했다.", ""]
    rows = []
    for label, required in (("기본 연구 전체", base), ("추가 연구 전체", added), ("설비 건설", materials),
                            ("연구 전체 + 설비 + 관측소 3기", base + added + materials + scaled(costs[BEACON], 3))):
        run = Demand(required, lots=True)
        rows.append((label, listing(required), listing(run.raw), number(run.energy)))
    report += table_lines(["범위", "직접 소요", "채취량", "자재 생산 에너지"], rows)
    return report


def audit_report():
    graph = defaultdict(set)
    for task in recipes.values():
        for output in task.outputs:
            graph[output].update(task.inputs)
    tuple(TopologicalSorter(graph).static_order())
    sinks = sum(costs.values(), Counter()) + sum(study_costs.values(), Counter())
    sinks["base:item/drone"] += 1
    for feats in features.values():
        for fuel in feats.get("powerGeneration", {}).get("fuelStorage", {}).get("fuels", []):
            sinks[fuel["item"] if "item" in fuel else legacy[fuel["itemId"]]] += 1
    useful = set(sinks)
    active = set()
    while True:
        before = len(active)
        for key, process in recipes.items():
            if useful.intersection(process.outputs):
                useful.update(process.inputs)
                active.add(key)
        if before == len(active):
            break
    orphans = sorted(k for k in (set(stack) - useful) | (set(recipes) - active) if k.startswith("sounding:"))
    unused_machine = [b["id"] for b in pack["buildings"]
                      if b["id"] not in {p.machine for p in processes.values()}]
    report = ["## 연결성과 선택 생산법", "",
              "모든 레시피의 산출물에서 재료로 가는 방향을 합쳐 위상 정렬했다. "
              "기본과 대체 생산법을 모두 포함해도 원료를 되먹이는 순환은 없다.", "",
              "건설/연구/연료와 기본 드론의 정거장 투입(DroneStationLifecycleApplySystem)을 "
              "최종 수요로 잡고 모든 대체 레시피까지 역추적했다. "
              "단순 필터 참조는 수요로 세지 않았다. "
              "이 수요에 닿지 않는 신규 품목/유체/레시피는 "
              + (", ".join(orphans) + "." if orphans else "없다."), "",
              "직접 채취나 레시피를 맡지 않는 건물은 "
              + ", ".join(names[k] + " (" + ", ".join(features[k]) + ")" for k in unused_machine)
              + "이다. 보조 설비와 목표물은 같은 생산량을 내는 데 반드시 필요한 설비와 구별한다.", ""]
    rows = []
    for item, variants in choices.items():
        if not item.startswith("base:") or not any(k.startswith("sounding:") for k in variants):
            continue
        for r in variants:
            run = Demand({item: 1}, routes={item:r})
            rows.append((names[item], short(r), listing(run.raw), number(run.energy)))
    if rows:
        report += ["기본 품목을 만드는 경로도 장기 평균 한 개당 기준으로 비교했다. "
                   "원료의 희소성과 기초 제품의 생산 속도를 보고 전환한다.", ""]
        report += table_lines(["기본 산출물", "선택 경로", "채취량", "작업 에너지"], rows)
        target = scaled(costs[BEACON], 3)
        main = Demand(target, lots=True)
        variant = Demand(target, lots=True, routes={"base:item/iron_stick": "sounding:recipe/die_rod"})
        delta = scaled(main.raw, 1)
        delta.subtract(variant.raw)
        report += [f"관측소 세 기분의 철 막대을 내압 프레스로 바꾸면 {listing(+delta)}을 아끼는 대신 "
                   f"{listing(-delta)}이 더 든다. 총 작업 에너지는 {number(main.energy)}에서 "
                   f"{number(variant.energy)}로 줄어든다. 철광석이 멀다면 프레스를 늘리고 "
                   "여분의 기본 제작기를 구리 제련에 돌리는 편이 낫다. 드론은 구축한 회로/권선 라인을 "
                   "공유할 때 묶음 제작의 장점이 커진다.", ""]
    cases = condition_check()
    if cases:
        report += ["조건부 제작은 처음에 빈 출력으로도 시작할 수 있고, "
                   "입력 요구량은 각 품목의 한 스택 안에 들어간다. "
                   "출력 상한은 착수 전에만 적용한다. 자이로는 한 개씩 생산하므로 두 개가 되면 다음 착수가 막힌다.", ""]
        report += table_lines(["레시피", "착수 조건"], cases)
    return report


def main():
    if not __debug__:
        raise SystemExit("Run without -O. Validation depends on assertions.")
    plan, gaps = progression()
    run = Demand(NOMINAL)
    report = [f"# {pack['title']} / 생산과 진행 검산", "",
              f"팩 {pack['id']} {pack['version']} / manifest SHA-256 `{sha256(PACK.read_bytes()).hexdigest()}`", "",
              "저장소 루트에서 `python Sounding/Tools/balance.py`로 다시 계산한다. "
              "입력은 `Sounding/Mod/sounding/manifest.json`과 `Assets/Resources/Config`의 기본 JSON이다. "
              "이 수치는 모드 제작자의 배치 제안과 독립 계산 결과다. 기본 게임의 확정 수치 변경이나 "
              "실제 플레이 소요 시간 측정으로 해석하지 않는다.", "",
              "제작 한 묶음의 작업 시간은 craftTime을 건물 speed로 나눈 값이다. "
              "방향별 유체량 합을 그 방향의 전송률로 나누어 입출력 시간을 구한다. "
              "광물 하나는 기본 채굴 속도의 역수만큼 시간이 걸린다. "
              "작업 에너지는 작업 시간과 maximumConsumption을 곱한 뒤 합산한다. "
              "채취 우선, 일반 철 막대/구리 막대 우선이며 합성법은 별도 비교한다. "
              "계산은 유리수로 수행하고 표의 소수는 네 자리까지 표시한다.", ""]
    report += throughput_report(run)
    report += goal_report(run)
    report += studies_report(plan, gaps)
    report += capital_report()
    report += alternate_report()
    report += generator_report(run)
    report += audit_report()
    verify_orders()
    report += ["## 검산 범위와 제외한 요소", "",
               "수요를 합산한 뒤 공정별로 올림하는 방식과 관측소를 한 기씩 주문하며 남은 자재를 다시 쓰는 방식을 "
               "교차 검산했다. 기본 채취/프레스 철 막대/신규 자원 전량 합성 각각 1기, 3기, 10기에서 "
               "공정별 묶음 수와 최종 잔량이 모두 일치했다.", "",
               "검산 근거는 `MinerExecutionSystem`, `CrafterDecisionSystem`, `CrafterExecutionSystem`, "
               "`BuildingPowerDemandPreparationSystem`, `ResearchMaterialUtility`, "
               "`RecipeConfigLoader`, `GameConstants`와 `Docs/Systems`의 Production, Research, Fluids, "
               "World, Power 계약이다. 틱별 진행도/반올림, 실제 시드의 탐색 거리와 경합, "
               "입출력 슬롯 정체, 벨트 간격, 드론 예약, 망 재구성, 배관 손실, 저장 복원은 모사하지 않았다. "
               "게임에서 확인한 범위는 별도 검증 보고서를 따른다.", ""]
    REPORT.write_text("\n".join(report), encoding="utf-8")
    print(f"Validated {len(plan)} studies and {len(recipes)} recipes. Wrote {REPORT.name}")


if __name__ == "__main__":
    main()
