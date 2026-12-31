"""검증된 팩 조합에서 새 게임의 연구, 건설과 재료 조달 순서를 계산한다."""

from collections import Counter, defaultdict
from dataclasses import dataclass, field
from fractions import Fraction
from itertools import chain
from math import ceil, inf

from .catalog import cycles as dependency_cycles
from .rules import single


@dataclass
class Rule:
    """필수 조건은 모두, 대체 경로는 하나 이상 필요하다. 빈 경로 집합은 획득법이 없음을 뜻한다."""

    required: set[str] = field(default_factory=set)
    alternatives: set[str] | None = None
    amounts: dict[str, int | Fraction] = field(default_factory=dict)
    products: dict[str, int | Fraction] = field(default_factory=dict)
    catalysts: dict[str, int] = field(default_factory=dict)
    minimums: dict[str, int | Fraction] = field(default_factory=dict)
    needs_power: bool = False
    startup_power: float = 0
    powered_recipes: dict[str, set[str]] = field(default_factory=dict)
    stock_conflict: bool = False
    # None은 배치 가능, 빈 튜플은 고체 광맥 정의 자체가 없는 경우다.
    placement_blocked: tuple[str, ...] | None = None

    def missing(self, known, supply, units):
        """None은 충족, 빈 집합은 조건을 풀어도 공급원이 없거나 첫 작업이 막힌 경우다."""
        if self.stock_conflict or self.placement_blocked is not None:
            return set()
        missing = self.required - known
        for material, amount in chain(self.amounts.items(), self.catalysts.items()):
            if material not in known or units(material) < max(amount, self.minimums.get(material, 0)):
                missing.add(material)
        if self.alternatives is not None and known.isdisjoint(self.alternatives):
            return missing | self.alternatives
        if (self.needs_power and supply[0] <= 0) or self.startup_power > supply[0]:
            return missing | supply[1]
        # 가동 대상 제작기마다 한 공정이 필요하다. 등록 공정이 전혀 없는 건물도 미도달이다.
        if self.powered_recipes:
            unavailable = [options for options in self.powered_recipes.values() if known.isdisjoint(options)]
            if unavailable:
                return missing.union(*unavailable)
        return missing or None


def _material(row, legacy):
    if "item" in row:
        return row["item"]
    if "fluid" in row:
        return row["fluid"]
    return legacy[row.get("itemId", row.get("fluidId"))]


def _direct_sources(world, external, legacy, unavailable, excluded_biomes):
    deposits = {_material(row, legacy): row for row in world["configs"]}
    for row in external["items"] + external["fluids"]:
        source = row.get("deposit") or row.get("source")
        if source:
            deposits[row["id"]] = source

    # 기본 바이옴에는 기본 가중치가 남는다. 외부 지형은 가중치를 보완할 수 있지만
    # ResourcePatchSettings.IsEnabled의 셀 확률 양수 조건은 대체하지 못한다.
    enabled = {k for k, row in deposits.items() if single(row["weight"]) > 0}
    for biome in external["biomes"]:
        if biome["id"] in excluded_biomes:
            continue
        for override in biome.get("resources", []):
            if single(override["weight"]) > 0:
                enabled.add(override["resource"])
    return {k: k in enabled and k not in unavailable and single(row["cellFillChance"]) > 0
            for k, row in sorted(deposits.items())}


def _mining_targets(machine, solids, legacy):
    targets = machine["mining"].get("targets")
    if targets is None:
        return solids
    return tuple(t if isinstance(t, str) else _material(t, legacy) for t in targets)


def _placement(features, rules, direct, legacy):
    # BuildingPlacementValidationUtility는 채굴기의 점유 칸에 고체 광맥이 하나라도
    # 있는지, 취수기 원점에 같은 유체의 샘이 있는지 검사한다. 합성품은 이 조건을 채우지 못한다.
    solids = tuple(k for k in direct if ":item/" in k)
    for key, machine in features.items():
        if "mining" in machine:
            targets = _mining_targets(machine, solids, legacy)
            if not any(direct[k] for k in targets):
                rules[key].placement_blocked = targets
        if "waterIntake" in machine:
            fluid = _material(machine["waterIntake"], legacy)
            if not direct[fluid]:
                rules[key].placement_blocked = (fluid,)


def _foundation(buildings, features, rules, stock):
    # 주 시설은 공사비 없이 주어진다. 초기 설비는 건설비를 한 번만 차감한다.
    placed = {k for k, f in features.items()
              if f.get("placement", {}).get("mode") == "BootstrapOnly"}
    for capability in ("powerGrid", "beltTransport", "mining", "crafting", "research"):
        for k in buildings:
            rule = rules[k]
            if k in placed or capability not in features[k] or rule.required or rule.placement_blocked is not None:
                continue
            if all(stock[material] >= amount for material, amount in rule.amounts.items()):
                stock.subtract(rule.amounts)
                placed.add(k)
                break
    return placed


def _quantities(known, initial, stock, rules, has_power):
    """지급 잔량과 이미 열린 가공 경로에서 얻을 수 있는 품목별 상한을 계산한다."""
    if not stock:
        return lambda key: inf if key in known else 0
    cache = {}

    def units(key):
        if key in initial:
            return inf
        if key not in known:
            return 0
        if key in cache:
            return cache[key]
        # 이미 열린 재투입 고리는 상한을 확정하지 않는다. 서로 다른 공정에서
        # 같은 잔량을 중복으로 쓸 수도 있으므로 여기서 산정한 양은 실행 보장이 아니다.
        cache[key] = inf
        total = stock.get(key, 0)
        for source in sorted(rules[key].alternatives & known):
            recipe = rules[source]
            if not recipe.products:
                # 지급 광물은 전력 없이도 보유할 수 있지만 채굴로 보충할 수는 없다.
                if rules[key].needs_power and not has_power:
                    continue
                return inf
            net = recipe.products[key] - recipe.amounts.get(key, 0)
            if net <= 0:
                continue
            batches = inf
            for material, amount in recipe.amounts.items():
                if material == key:
                    continue
                available = units(material)
                if available != inf:
                    # storedAtLeast 중 이번 묶음에서 소비하지 않는 잔량은 남겨 둔다.
                    reserved = max(0, recipe.minimums.get(material, 0) - amount)
                    batches = min(batches, max(0, available - reserved) // amount)
            if batches == inf:
                return inf
            total += batches * net
        cache[key] = total
        return total

    return units


def _shared_supply_limit(limited, units):
    """같은 재료나 대체 연료 묶음을 여러 종류의 발전기에 중복 배정하지 않는다."""
    pools = {frozenset((key,)) for costs, _, _, _ in limited for key in costs if units(key) != inf}
    groups = {fuels for _, fuels, _, _ in limited if fuels}
    if groups:
        pools.update(groups)
        pools.add(frozenset().union(*groups))
    upper = sum(power * count for _, _, power, count in limited)
    for pool in pools:
        # 이 집합을 전혀 쓰지 않는 발전기는 별도 계산한다. 나머지는 자재 한 개당
        # 최대 출력과 사용 가능한 총량으로 공급 상한을 더 낮출 수 있다.
        independent, rate = 0, 0
        for costs, fuels, power, count in limited:
            cost = sum(amount for k, amount in costs.items() if k in pool)
            if fuels and fuels <= pool:
                cost += 1
            if not cost:
                independent += power * count
            elif count:
                rate = max(rate, power / cost)
        upper = min(upper, independent + rate * sum(units(key) for key in pool))
    return upper


def _supply(known, generators, rules, units):
    """동시 수요와 연결 거리를 제외한 단독 착수 전력의 상한을 구한다."""
    fixed = 0
    missing = set()
    limited = []
    for building, (fuels, capacity, singleton) in generators.items():
        if building not in known:
            missing.add(building)
        elif fuels and known.isdisjoint(fuels):
            missing.update(fuels)
        elif singleton:
            fixed += capacity
        else:
            # 한 대를 지을 수 있어도 같은 비용을 무한히 지불할 수 있는 것은 아니다.
            costs = Counter(rules[building].amounts)
            count = inf
            options = frozenset()
            if fuels and all(units(k) != inf for k in fuels):
                options = frozenset(k for k in fuels if units(k) > 0)
                if len(options) == 1:
                    costs.update(options)
                    options = frozenset()
                else:
                    count = sum(units(k) for k in options)
            for material, amount in costs.items():
                available = units(material)
                if available != inf:
                    count = min(count, available // amount)
            if count == inf:
                return inf, set()
            limited.append((costs, options, capacity, count))
            missing.update(k for k in costs.keys() | fuels if units(k) != inf)

    return fixed + _shared_supply_limit(limited, units), missing


def _apply_behavior(rule, conditions, features, stacks):
    # 새 설비의 산출 칸은 비어 있다. 재료 소모 전에 같은 입력 칸에서
    # 재고 조건과 레시피 요구 수량을 동시에 충족해야 한다.
    upper = {}
    for check in conditions:
        kind = check["type"]
        item = check.get("item") or check.get("fluid")
        if kind == "powerAtLeast":
            power = features["workPower"]["maximumConsumption"]
            rule.startup_power = max(rule.startup_power, single(single(check["ratio"]) * single(power)))
        elif kind == "outputAtLeast":
            rule.stock_conflict = True
        elif kind == "storedBelow":
            upper[item] = min(upper.get(item, inf), Fraction(str(check["amount"])))
        elif kind == "storedAtLeast":
            amount = rule.amounts.get(item, rule.catalysts.get(item))
            capacity = stacks[item]
            if "fluid" in check and amount is not None:
                capacity = amount if item in rule.products else ceil(amount / capacity) * capacity
            minimum = Fraction(str(check["amount"]))
            if amount is None or minimum > capacity:
                rule.stock_conflict = True
            else:
                rule.minimums[item] = max(rule.minimums.get(item, 0), minimum)
    for item, maximum in upper.items():
        if max(rule.amounts.get(item, 0), rule.catalysts.get(item, 0), rule.minimums.get(item, 0)) >= maximum:
            rule.stock_conflict = True


def _closure(rules, generators, initial, stock):
    """도달성의 한 단계가 모두 끝난 뒤 새 키를 공개한다. 단계 수는 게임 틱과 무관하다."""
    known = initial | set(stock)
    order = []
    has_power = False
    while True:
        units = _quantities(known, initial, stock, rules, has_power)
        supply = _supply(known, generators, rules, units)
        if not has_power and supply[0] > 0:
            has_power = True
            # 지급한 광물이 있으면 첫 발전을 확인한 뒤 채굴을 포함해 공급 상한을 다시 계산한다.
            if any(rules[k].needs_power for k in stock):
                continue
        missing = {}
        step = set()
        for key, rule in rules.items():
            if key in known:
                continue
            need = rule.missing(known, supply, units)
            if need is None:
                step.add(key)
            else:
                missing[key] = need
        if not step:
            return known, order, {k: sorted(v) for k, v in sorted(missing.items())}, supply[0]
        known.update(step)
        order.extend(sorted(k for k in step if ":research/" in k))


def _cycles(blocked):
    """건설 재료와 산출 관계까지 포함한 막힌 경로에서 대표 고리를 추린다."""
    seen = set()
    for cycle in dependency_cycles(blocked):
        if not seen.isdisjoint(cycle):
            continue
        seen.update(cycle)
        ring = cycle[:-1]
        first = next((i for i, k in enumerate(ring) if not k.startswith("base:")), 0)
        path = ring[first:] + ring[:first]
        yield path + path[:1]


def _inputs(rows, legacy):
    # 소수 유체량을 작성한 비율로 비교한다. 같은 0.1을 투입하고도
    # 이진 소수와 유리수의 차이로 한 묶음이 부족해지지 않게 한다.
    return {_material(row, legacy): Fraction(str(row["amount"])) if isinstance(row["amount"], float)
            else row["amount"] for row in rows}


def _buildings(tables, external, legacy, rules, direct):
    base = {legacy[row["buildingId"]]: row for row in tables["BuildingDefinitions"]["buildingDefinitions"]}
    features = {k: row["features"] for k, row in base.items()}
    for k, row in base.items():
        rules[k] = Rule()
        if not row.get("isUnlockedByDefault", True):
            rules[k].required.add(legacy[row["requiredResearchId"]])
    for row in tables["BuildingConstructionMaterials"]["buildingConstructionMaterials"]:
        rules[legacy[row["buildingId"]]].amounts[legacy[row["itemId"]]] = row["quantity"]

    conditions = {}
    for row in external["buildings"]:
        key = row["id"]
        features[key] = row.get("features", features[row["template"]])
        conditions[key] = row.get("behavior", {}).get("when", [])
        rules[key] = Rule(amounts=_inputs(row["materials"], legacy))
        if "requiredResearch" in row:
            rules[key].required.add(row["requiredResearch"])

    _placement(features, rules, direct, legacy)
    stock = Counter({legacy[x["itemId"]]: x["quantity"] for x in tables["StartingItemConfig"]["items"]})
    initial = _foundation(base, features, rules, stock)
    return features, conditions, initial, +stock


def _facilities(features, direct, fluids, legacy, rules):
    generators = {}
    labs = set()
    extractors = defaultdict(set)
    for k, machine in features.items():
        if "research" in machine:
            labs.add(k)
        if "powerGeneration" in machine:
            power = machine["powerGeneration"]
            fuels = {_material(x, legacy) for x in power.get("fuelStorage", {}).get("fuels", [])}
            singleton = machine.get("placement", {}).get("mode") == "BootstrapOnly"
            generators[k] = (fuels, Fraction(single(power["maximumGeneration"])), singleton)
        if "mining" in machine:
            for item in _mining_targets(machine, direct.keys() - fluids, legacy):
                extractors[item].add(k)
        if "waterIntake" in machine:
            extractors[_material(machine["waterIntake"], legacy)].add(k)
    for k, machines in extractors.items():
        if direct[k]:
            rules[k].alternatives.update(machines)
            # 채굴은 작업 전력을 쓰고 취수는 전력 없이도 가능하다.
            rules[k].needs_power = k not in fluids
    return generators, extractors, labs


def _research(tables, external, legacy, rules, labs, report):
    owners = {}
    cycle_counts = {}
    for row in tables["ResearchConfig"]["researches"] + external["researches"]:
        if "researchId" in row:
            key = legacy[row["researchId"]]
            parents = {legacy[p] for p in row["prerequisiteIds"]}
            rewards = [legacy[x["recipeId"]] for x in row["rewards"] if "recipeId" in x]
        else:
            key = row["id"]
            parents = set(row["prerequisites"])
            rewards = row["unlocks"]
        for reward in rewards:
            owners[reward] = key
        # ResearchConfigLoader의 두 float를 ResearchProgressApplySystem이 double로 누적한다.
        # 단일 연구실에서 주기별로 기여한다고 가정한 명목 소요량이다.
        goal, step = row["requiredProgress"], row["progressPerCycle"]
        authored = ceil(Fraction(str(goal)) / Fraction(str(step)))
        count = ceil(Fraction(single(goal)) / Fraction(single(step)))
        cycle_counts[key] = count
        if authored != count:
            report(key, "warning", "RESEARCH_ROUNDING", ("requiredProgress",),
                   f"작성한 비율로는 {authored}주기, 단정밀도 설정값으로는 {count}주기가 예상됩니다.",
                   "단일 연구 시설에서의 이론치입니다. 진척값을 같은 비율의 정수로 쓰거나 실제 완료 주기를 확인하세요.")
        total = {k: n * count for k, n in _inputs(row["ingredients"], legacy).items()}
        rules[key] = Rule(required=parents, alternatives=labs, amounts=total, needs_power=True)
    return owners, cycle_counts


def _recipes(tables, external, legacy, rules, features, conditions, stacks, owners):
    by_crafter = {k: set() for k, f in features.items() if "crafting" in f}
    for row in tables["CrafterRecipeConfig"]["recipes"] + external["recipes"]:
        if "buildingId" in row:
            key = legacy[row["id"]]
            machine = legacy[row["buildingId"]]
            product = legacy.get(row.get("outputItemId"))
            output = row.get("outputAmount", 1)
        else:
            key = row["id"]
            machine = row["building"]
            product = row.get("output", {}).get("item")
            output = row.get("output", {}).get("amount")
        by_crafter[machine].add(key)
        required = {machine}
        if key in owners:
            required.add(owners[key])
        amounts = _inputs(row.get("ingredients", []), legacy)
        amounts.update(_inputs(row.get("fluidIngredients", []), legacy))
        products = _inputs(row.get("fluidOutputs", []), legacy)
        if product:
            products[product] = output
        products.update(_inputs(row.get("byproducts", []), legacy))
        rules[key] = Rule(required=required, amounts=amounts, products=products,
                          catalysts=_inputs(row.get("catalysts", []), legacy), needs_power=True)
        _apply_behavior(rules[key], conditions.get(machine, []) + row.get("when", []), features[machine], stacks)
        for product in products:
            rules[product].alternatives.add(key)

    return by_crafter


def _goals(external, legacy, rules, initial, by_crafter):
    """목표별 신규 건설 재료와 누적 납품량을 함께 확인한다. 다른 목표와의 공유는 계산하지 않는다."""
    for goal in external["goals"]:
        rule = Rule(required=set(goal.get("prerequisites", [])))
        amounts = Counter(_inputs(goal.get("deliveries", []), legacy))
        for requirement in goal.get("buildings", []):
            key = requirement["building"]
            rule.required.add(key)
            if requirement.get("powered"):
                rule.needs_power = True
                if key in by_crafter:
                    rule.powered_recipes[key] = by_crafter[key]
            count = requirement["count"] - int(key in initial)
            for item, cost in rules[key].amounts.items():
                if count:
                    amounts[item] += count * cost
        rule.amounts = dict(amounts)
        rules[goal["id"]] = rule


def _source_issues(direct, excluded, extractors, report):
    for key, active in direct.items():
        kind = "source" if ":fluid/" in key else "deposit"
        if not active and key not in excluded:
            report(key, "warning", "ZERO_SOURCE", (kind,),
                   "추첨 가능한 지형에서 자원 가중치가 0이거나 셀 채움 확률이 0입니다.",
                   "기본값과 바이옴별 가중치, cellFillChance를 확인하세요.")
        elif active and not extractors[key]:
            report(key, "warning", "NO_EXTRACTOR", (kind,),
                   "이 자원을 직접 확보할 채굴기나 취수기가 없습니다.",
                   "대응 설비를 추가하거나 합성 경로만 쓰는 경우 원천의 필요성을 검토하세요.")


def _progress_issues(rules, cycles, blocked, finite, supply, report):
    for path in cycles:
        shown = path if len(path) <= 7 else path[:3] + [f"… {len(path) - 5}개 경유 …"] + path[-2:]
        report(path[0], "warning", "CYCLE", ("id",),
               "초기 진입 경로 없는 의존 고리 " + " → ".join(shown),
               "첫 연구나 건설 비용을 앞 단계에서 공급하거나 별도 획득법을 추가하세요.")
    for key, needs in blocked.items():
        if rules[key].placement_blocked is not None:
            sources = rules[key].placement_blocked
            required = "같은 유체의 샘" if sources and ":fluid/" in sources[0] else "점유 범위 안의 고체 광맥"
            report(key, "info", "PLACEMENT", ("id",),
                   f"배치에 필요한 {required}이 없습니다. " + ", ".join(sources[:4]),
                   "합성 경로와 설비의 배치 조건은 별개입니다. 탐색 범위를 넓히거나 자원 생성 조건을 확인하세요.")
            continue
        rule = rules[key]
        idle = [machine for machine, recipes in rule.powered_recipes.items() if recipes <= blocked.keys()]
        if rule.stock_conflict:
            detail = "빈 설비의 착수 조건과 한 묶음의 재료를 동시에 만족할 수 없습니다."
        elif rule.needs_power and supply <= 0:
            detail = "작업 전력을 공급할 수 없습니다."
        elif rule.startup_power > supply:
            detail = f"발전 상한 {float(supply):g}이 단독 착수에 필요한 {rule.startup_power:g}보다 낮습니다."
        elif idle:
            detail = "가동 목표에 필요한 제작 공정을 시작할 수 없습니다. " + ", ".join(sorted(idle))
        elif needs:
            detail = "기초 배치 후 확보할 수 없는 조건 " + ", ".join(needs)
        else:
            detail = "사용 가능한 직접 채취나 생산 경로가 없습니다."
        report(key, "warning", "BLOCKED", ("id",), detail,
               "자원 제외 목록, 생산 설비, 재료, 해금 연구와 첫 착수 조건을 확인하세요.")
    for key in sorted(finite):
        report(key, "warning", "STARTER_ONLY", ("id",),
               "초기 지급 잔량을 허용할 때만 경로가 열립니다.",
               "초기 지급품 소진 전에 재생산할 수 있는지 확인하세요. 경로별 중복 지출은 계산하지 않습니다.")


def _usage_issues(generators, reached, possible, idle, unused, report):
    for key in sorted(generators):
        fuels = generators[key][0]
        if fuels and key in possible and fuels.isdisjoint(reached):
            report(key, "warning", "FUEL", ("id",),
                   "건설은 가능해도 반복 공급할 수 있는 연료가 없습니다. " + ", ".join(sorted(fuels)),
                   "설비 건설비와 별개로 발전 연료의 생산 및 해금 경로를 확보하세요.")
    for key in sorted(idle):
        report(key, "info", "IDLE_CRAFTER", ("id",),
               "이 제작 건물을 지정한 레시피가 없습니다.",
               "템플릿 건물의 레시피는 자동 상속되지 않습니다. 별도 제작처를 지정하세요.")
    for key in unused:
        report(key, "info", "UNUSED", ("id",),
               "연결된 소비처가 없습니다.",
               "수집용 완제품이라면 유지할 수 있습니다. 필요하면 재료, 건설, 연구, 발전 연료에 연결하세요.")


def _links(rules, generators):
    """검사에 사용한 관계를 그대로 노출한다. 가공 묶음, 건설 1동, 연구 전 주기의 수량이다."""
    def amount(value):
        if isinstance(value, Fraction) and value.denominator != 1:
            return float(value)
        return str(int(value)) if value > 2**53 - 1 else int(value)

    links = {}
    for key in sorted(rules):
        rule = rules[key]
        links[key] = dict(required=sorted(rule.required),
                          alternatives=sorted(rule.alternatives or ()),
                          materials={k:amount(v) for k,v in rule.amounts.items()},
                          catalysts=rule.catalysts,
                          products={k:amount(v) for k,v in rule.products.items()},
                          fuelOptions=sorted(generators[key][0]) if key in generators else [],
                          startupPower=rule.startup_power,
                          stockConflict=rule.stock_conflict)
        if rule.powered_recipes:
            links[key]["poweredRecipes"] = {k: sorted(ids) for k, ids in rule.powered_recipes.items()}
    return links


def analyze(packs, tables, emit, unavailable=(), excluded_biomes=()):
    """이미 형식과 참조를 검증한 팩 조합의 진행 위험을 알린다. 등록 거부를 뜻하지 않는다."""
    external = {k: [] for k in ("buildings", "researches", "recipes", "items", "fluids", "biomes", "goals")}
    locations = {}
    for owner in sorted(packs):
        for group, rows in external.items():
            for index, row in enumerate(packs[owner].get(group, [])):
                locations[row["id"]] = owner, (group, index)
                rows.append(row)

    def report(key, level, code, path, detail, hint):
        if key in locations:
            owner, prefix = locations[key]
            emit(owner, level, "FLOW_" + code, prefix + path, f"{key} / {detail}", hint)
        elif code == "PLACEMENT":
            emit("base", level, "FLOW_" + code, (), f"{key} / {detail}", hint)

    legacy = {r["legacyId"]: r["key"] for r in tables["ContentCatalog"]["entries"]}
    excluded = set(unavailable)
    direct = _direct_sources(tables["WorldGenerationConfig"], external, legacy, excluded, set(excluded_biomes))
    stacks = {legacy[row["ItemId"]]: row["MaxStack"] for row in tables["ItemConfig"]["Items"]}
    stacks.update({row["id"]: row["maxStack"] for row in external["items"]})
    fluids = {legacy[row["fluidId"]] for row in tables["FluidConfig"]["fluids"]}
    fluids.update(row["id"] for row in external["fluids"])
    goods = set(stacks) | fluids
    stacks.update({legacy[row["fluidId"]]:row["maxStack"] for row in tables["FluidConfig"]["fluids"]})
    stacks.update({row["id"]:row["maxStack"] for row in external["fluids"]})
    rules = {k: Rule(alternatives=set()) for k in sorted(goods)}
    features, conditions, initial, stock = _buildings(tables, external, legacy, rules, direct)
    placement = {k: list(rule.placement_blocked) for k, rule in rules.items() if rule.placement_blocked is not None}
    generators, extractors, labs = _facilities(features, direct, fluids, legacy, rules)
    owners, counts = _research(tables, external, legacy, rules, labs, report)
    by_crafter = _recipes(tables, external, legacy, rules, features, conditions, stacks, owners)
    idle = {k for k, recipes in by_crafter.items() if not recipes}
    _goals(external, legacy, rules, initial, by_crafter)

    reached, order, _, _ = _closure(rules, generators, initial, {})
    possible, _, blocked, supply = _closure(rules, generators, reached, stock)
    finite = possible - reached
    routes = {k: sorted(rules[k].alternatives & reached) for k in sorted(goods)}
    consumed = {key for rule in rules.values() for key in chain(rule.amounts, rule.catalysts)}
    for fuels, _, _ in generators.values():
        consumed.update(fuels)
    unused = sorted((goods & locations.keys()) - consumed)
    cycles = list(_cycles(blocked))
    # 수동으로 제외한 기본 광맥 자체는 의도한 결과다. 그 밖의 기본 콘텐츠까지
    # 막히면 외부 팩의 행에 귀속하지 않고 시나리오 전체에 한 번 알린다.
    base_limits = sorted(k for k in (set(blocked) | finite) - excluded - placement.keys() if k.startswith("base:"))
    if base_limits:
        emit("base", "warning", "FLOW_BASE_LIMITED", (),
             f"제외한 자원 외 기본 콘텐츠 {len(base_limits)}개가 막히거나 초기 지급에 의존합니다. " + ", ".join(base_limits[:4]),
             "기본 광맥과 샘의 채취 제외 조건 및 대체 공급 경로를 확인하세요.")
    _source_issues(direct, excluded, extractors, report)
    _progress_issues(rules, cycles, blocked, finite, supply, report)
    _usage_issues(generators, reached, possible, idle, unused, report)

    return {
        "researchOrder": order,
        "researchCycles": counts,
        "reachable": sorted(reached),
        "blocked": blocked,
        "placementBlocked": placement,
        "starterOnly": sorted(finite),
        "unused": unused,
        "cycles": cycles,
        "unavailable": sorted(excluded),
        "direct": direct,
        "routes": routes,
        "links": _links(rules, generators),
        "bootstrap": sorted(initial),
        "remainingStock": dict(sorted(stock.items())),
        "limits": [
            "주 시설 외 초기 기반 건물은 종류별 한 동씩 지급품으로 건설한 예시입니다. 건물 도달은 건설 가능성을 뜻합니다.",
            "지급 잔량에 의존하는 경로는 낙관적 상한입니다. 개별 비용을 대조하며 여러 공정의 지출 합계는 차감하지 않습니다.",
            "유한 자재와 연료로 늘릴 수 있는 발전기 수를 제한합니다. 이미 열린 순환 가공은 공급 상한을 과대평가할 수 있습니다.",
            "양수 가중치와 채움 확률만 검사합니다. 샘과 광맥 결손으로 배치할 수 없는 건물도 미도달에 포함합니다. 실제 위치, 선점과 매장량을 보장하지 않습니다.",
            "연구 순서는 의존 관계의 한 예입니다. 주기 수는 단일 연구 시설의 단정밀도 설정값 비율을 올린 추정치입니다.",
            "빈 설비의 첫 착수와 단독 정격 부하를 가정합니다. 유량과 배관 경합, 물류, 배치, 발전 연료 소모율과 틱별 반올림은 계산하지 않습니다.",
            "촉매는 착수 재고만 요구합니다. 목표별로 추가 건설비와 납품량을 합산합니다. 여러 목표 간 건물 재사용과 누적 지출은 계산하지 않습니다.",
            "가동 목표는 발전 가능성과 제작기 종류별로 시작 가능한 공정이 있는지 검사합니다. 실제 작업 수요와 동시 전력 배정, 여러 대의 착수 재고와 지속 운전은 보장하지 않습니다.",
            "중복되지 않는 대표 순환 경로만 표시합니다. 소비처는 도달 여부와 별개로 전 팩의 재료, 건설, 연구, 연료 선언을 봅니다.",
        ],
    }
