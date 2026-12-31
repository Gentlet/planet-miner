"""Cross-field checks that require the resolved catalogue or inherited features."""
from __future__ import annotations

import math
import struct

SIMPLE = {"itemIO", "mining", "crafting", "research", "workPower", "itemStorage", "powerGrid", "powerGeneration",
          "droneStation", "droneCharging", "beltRouting", "fluidStorage", "fluidPump", "waterIntake"}


def single(value):
    return struct.unpack("<f", struct.pack("<f", value))[0]


def check_world(c):
    for d in c.defs.values():
        row = d.row
        if d.group == "items":
            if row["template"] not in c.base:
                c.error(d, ("template",), "ITEM_TEMPLATE", "품목 원형이 기본 키가 아닙니다.", "기본 품목을 선택하세요.")
            elif "deposit" in row and row["template"] not in c.resources:
                c.error(d, ("template",), "MINERAL_TEMPLATE", "광맥 원형으로 쓸 수 없는 품목입니다.",
                        "iron_ore, copper_ore, coal, stone 중 하나의 기본 키를 쓰세요.")
        if "source" in row:
            key = row["source"]["template"]
            if row["phase"] != "Liquid" or key not in c.base or key not in c.resources:
                c.error(d, ("source", "template"), "SOURCE", "액체와 기본 유체원 원형이 필요합니다.",
                        "phase는 Liquid, 원형은 base:fluid/water를 사용하세요.")
        for field in ("deposit", "source"):
            if field in row:
                res = row[field]
                for low, high in (("minPatchRadius", "maxPatchRadius"), ("minAmount", "maxAmount")):
                    if low in res and res[low] > res[high]:
                        c.error(d, (field, low), "RESOURCE_RANGE", f"{low}가 {high}보다 큽니다.", "최소와 최대를 확인하세요.")
    total = 0.0
    for biome in c.tables["WorldGenerationConfig"]["floor"]["biomes"]:
        total = single(total + single(biome["selectionWeight"]))
    biomes = []
    tiles = 0
    for d in sorted(c.rows("biomes"), key=lambda d: d.key):
        seen = set()
        for i, resource in enumerate(d.row.get("resources", [])):
            key = resource["resource"]
            if key not in c.resources or key in seen:
                c.error(d, ("resources", i, "resource"), "BIOME_RESOURCE", f"중복이거나 광맥/샘이 없는 자원 {key}",
                        "광맥이나 유체원이 있는 키를 한 번씩 선언하세요.")
            seen.add(key)
        variants = d.row["floorVariants"]
        if tiles <= 512 and tiles + len(variants) > 512:
            c.error(d, ("floorVariants",), "FLOOR_LIMIT", "외부 바닥 변형이 전체 512장을 넘습니다.",
                    "활성 팩의 바닥 변형 수를 줄이세요. 이미지 재사용도 변형 수에 포함됩니다.")
        tiles += len(variants)
        before = total
        total = single(total + single(d.row["selectionWeight"]))
        biomes.append((d, ("selectionWeight",), before, total))
        subtotal = 0.0
        intervals = []
        for i, variant in enumerate(variants):
            start = subtotal
            subtotal = single(start + single(variant["weight"]))
            intervals.append((d, ("floorVariants", i, "weight"), start, subtotal))
        _check_intervals(c, intervals, subtotal)
    c.excluded_biomes = _check_intervals(c, biomes, total)


def _first_draw(total, edge):
    # FloorBiomeSampler.HashToUnitFloat uses the low 24 bits. Find the first
    # represented threshold at or beyond this boundary, including float rounding.
    lo, hi = 0, 1 << 24
    while lo < hi:
        mid = (lo + hi) // 2
        if single((mid / (1 << 24)) * total) < edge:
            lo = mid + 1
        else:
            hi = mid
    return lo


def _check_intervals(c, intervals, total):
    excluded = set()
    for i, (d, path, start, end) in enumerate(intervals):
        first = _first_draw(total, start)
        # The final row also receives the sampler's fallback.
        stop = 1 << 24 if i == len(intervals) - 1 else _first_draw(total, end)
        if start == end:
            c.warn(d, path, "WEIGHT_PRECISION", f"단정밀도 누적값 {start:g}가 증가하지 않습니다.",
                   "로더에서 거부되거나 선택 구간이 사라질 수 있습니다. 순서와 가중치 비율을 조절하세요.")
        elif first == stop:
            c.warn(d, path, "WEIGHT_UNREACHABLE", f"24비트 추첨값이 [{start:.10g}, {end:.10g}) 구간에 들어가지 않습니다.",
                   "전체 가중치 대비 이 행의 비율을 높이거나 극단적인 가중치를 나누세요.")
        if first == stop:
            excluded.add(d.key)
    return excluded


def check_building(c, d):
    row = d.row
    template = c.base_buildings.get(row["template"])
    if not template or not set(template["features"]) <= SIMPLE:
        c.error(d, ("template",), "BUILDING_TEMPLATE", "단일 외형의 기본 건물만 원형으로 쓸 수 있습니다.",
                "주 시설, 벨트, 지하 터널 또는 다른 팩 건물은 원형으로 사용할 수 없습니다.")
        return
    for i, key in enumerate(row.get("features", {}).get("mining", {}).get("targets", [])):
        if key not in c.resources:
            c.error(d, ("features", "mining", "targets", i), "MINING_TARGET", "광맥으로 등록되지 않은 품목입니다.",
                    "기본 광물 또는 deposit이 있는 품목의 키를 지정하세요.")
    f = c.features(d.key)
    footprint = row.get("footprint", template["footprint"])
    fuel = f.get("powerGeneration", {}).get("fuelStorage", {})
    collector = _behavior(c, d, f)
    roles = len({"crafting", "research", "mining", "fluidPump"} & f.keys()) + int(collector)
    if not f or set(f) <= {"workPower", "droneCharging", "itemIO"}:
        c.error(d, ("features",), "NO_FEATURE", "건물에 독립적으로 작동할 기능이 없습니다.",
                "원형을 그대로 쓰려면 features를 생략하세요. 지정하면 전체를 교체합니다.")
    if roles > 1:
        c.error(d, ("features",), "WORKER", "작업 기능을 둘 이상 사용할 수 없습니다.",
                "채굴, 제작, 연구, 수집, 펌프 기능을 별도 건물로 나누세요.")
    if bool(roles) != ("workPower" in f):
        c.error(d, ("features", "workPower"), "WORK_POWER", "작업 기능과 작업 전력의 조합이 맞지 않습니다.",
                "채굴, 제작, 연구, 수집, 펌프에만 workPower를 함께 지정하세요. 취수기는 전력을 쓰지 않습니다.")
    if ("crafting" in f or "research" in f) and ("itemStorage" in f or "droneStation" in f or fuel):
        c.error(d, ("features",), "INPUT_OWNER", "제작/연구 입력 슬롯과 일반 창고, 드론 또는 연료 슬롯이 겹칩니다.",
                "동적 입력 슬롯이 필요한 제작/연구 기능과 다른 보관 기능을 분리하세요.")
    if "droneCharging" in f and ("droneStation" not in f or roles):
        c.error(d, ("features", "droneCharging"), "CHARGING", "충전에는 작업 기능이 없는 정거장이 필요합니다.",
                "droneStation과 함께 쓰고 작업 기능을 분리하세요.")
    if "itemIO" in f:
        _item_io(c, d, f, bool(fuel))
    slots = (f.get("itemStorage", {}).get("slots", 0) + f.get("droneStation", {}).get("droneSlots", 0)
             + fuel.get("slots", 0))
    if slots > 120:
        c.error(d, ("features",), "STORAGE_SLOTS", f"일반/드론/연료 합계 {slots}칸", "한 건물에 합계 120칸까지 가능합니다.")
    seen = set()
    for i, entry in enumerate(fuel.get("fuels", [])):
        key = entry["item"] if "item" in entry else c.legacy[entry["itemId"]]
        if key == "base:item/drone" or key in seen:
            c.error(d, ("features", "powerGeneration", "fuelStorage", "fuels", i, "item"), "FUEL",
                    f"중복 또는 드론 연료 {key}", "드론을 제외하고 각 품목을 한 번만 지정하세요.")
        seen.add(key)
    if "beltRouting" in f and (len(f) != 1 or footprint != [1, 1]):
        c.error(d, ("features", "beltRouting"), "ROUTER", "분배/합류 기능은 1×1 단독 건물이어야 합니다.",
                "다른 기능을 제거하고 footprint를 [1, 1]로 지정하세요.")
    _fluid_features(c, d, f, footprint, template["features"])
    if "fluidPorts" in row:
        _fluid_ports(c, d, f, footprint)


def _item_io(c, d, features, has_fuel):
    io = features["itemIO"]
    storage = "itemStorage" in features or has_fuel
    station = "droneStation" in features
    inputs = storage or "crafting" in features or "research" in features
    products = storage or "crafting" in features or "mining" in features
    allowed = {
        "input": {"belt": inputs or station, "drone": inputs},
        "output": {"belt": products or station, "drone": products or "research" in features},
    }
    for direction, modes in allowed.items():
        for mode, supported in modes.items():
            if io[direction][mode] and not supported:
                c.error(d, ("features", "itemIO", direction, mode), "ITEM_IO",
                        "해당 입출고 경로를 지원하는 재고가 없습니다.", "기능을 확인하고 이 값을 false로 바꾸세요.")


def _fluid_ports(c, d, features, footprint):
    ports = d.row["fluidPorts"]
    seen = set()
    width, height = footprint
    for i, port in enumerate(ports):
        x, y = port["cell"]
        side = port["side"]
        exterior = {"North":y == height-1, "South":y == 0, "East":x == width-1, "West":x == 0}
        if x >= width or y >= height or not exterior[side]:
            c.error(d, ("fluidPorts", i), "PORT_FACE", f"[{x}, {y}] {side}는 {width}×{height} 건물의 외곽면이 아닙니다.",
                    "회전 전 왼쪽 아래를 [0, 0]으로 놓고 바깥을 향한 면을 지정하세요.")
        if (x, y, side) in seen:
            c.error(d, ("fluidPorts", i), "PORT_DUPLICATE", "같은 칸의 같은 면을 다시 지정했습니다.",
                    "각 면에는 한 유체와 한 방향만 지정할 수 있습니다.")
        seen.add((x, y, side))
    if "crafting" in features:
        return
    if "waterIntake" in features:
        source = features["waterIntake"]
        fluid = source["fluid"] if "fluid" in source else c.legacy[source["fluidId"]]
        if all(p["fluid"] == fluid and p["direction"] == "Output" for p in ports):
            return
        hint = f"취수기는 {fluid} 출력만 지정하세요."
    elif "fluidPump" in features:
        axis = {(p["side"], p["direction"]) for p in ports}
        if (len(ports) == 2 and len({p["fluid"] for p in ports}) == 1
                and axis == {("South", "Input"), ("North", "Output")}):
            return
        hint = "펌프에는 동일한 유체의 South 입력과 North 출력 한 쌍을 지정하세요."
    else:
        hint = "제작기, 취수기, 펌프에만 지정할 수 있습니다."
    c.error(d, ("fluidPorts",), "PORT_ROLE", "설비와 맞지 않는 유체 포트입니다.", hint)


def _fluid_features(c, d, f, footprint, template):
    kind = f.get("fluidStorage", {}).get("kind")
    pipe = kind == "Pipe"
    if pipe != (template.get("fluidStorage", {}).get("kind") == "Pipe") or pipe and "texture" in d.row:
        c.error(d, ("template",), "PIPE_TEMPLATE", "기본 파이프 원형 및 연결별 외형이 필요합니다.",
                "파이프끼리만 연결하고 별도 texture를 제거하세요.")
    for feature in ("waterIntake", "fluidStorage", "fluidPump"):
        if feature not in f:
            continue
        required = {feature, "workPower"} if feature == "fluidPump" else {feature}
        if set(f) != required:
            c.error(d, ("features", feature), "FLUID_FEATURES", "유체 설비의 기능 조합이 잘못됐습니다.",
                    "펌프에만 workPower를 붙이고 취수기와 저장 기능은 단독으로 쓰세요.")
        size = 2 if feature == "fluidStorage" and kind == "Tank" else 1
        if footprint != [size, size]:
            c.error(d, ("footprint",), "FLUID_SIZE", f"{feature} 점유 크기가 맞지 않습니다.",
                    f"footprint를 [{size}, {size}]로 지정하세요.")
    if "waterIntake" in f:
        source = f["waterIntake"]
        key = source["fluid"] if "fluid" in source else c.legacy[source["fluidId"]]
        if key not in c.resources:
            c.error(d, ("features", "waterIntake", "fluid"), "INTAKE_SOURCE", f"{key}에 유체원이 없습니다.",
                    "source가 등록된 액체를 쓰세요.")
        if source["amountPerCycle"] > source["outputCapacity"]:
            c.error(d, ("features", "waterIntake", "outputCapacity"), "INTAKE_CAPACITY",
                    "취수기 한 주기 분량을 보관할 수 없습니다.", "outputCapacity를 amountPerCycle 이상으로 설정하세요.")


def _behavior(c, d, f):
    behavior = d.row.get("behavior")
    if not behavior:
        return False
    actions = behavior["actions"]
    collect = actions[0]["type"] == "scanGround"
    if collect and set(f) - {"itemIO"} != {"itemStorage", "workPower"}:
        c.error(d, ("behavior", "actions", 0), "COLLECTOR", "수집기 기능 조합이 맞지 않습니다.",
                "itemStorage와 workPower를 지정하세요. itemIO만 추가할 수 있습니다.")
    if not collect and "crafting" not in f:
        c.error(d, ("behavior", "actions", 0), "PRODUCE", "제작 기능이 없는 건물의 produce 행동입니다.",
                "crafting과 workPower를 지정하세요.")
    stock = 0
    seen = {}
    for i, condition in enumerate(behavior.get("when", [])):
        path = ("behavior", "when", i)
        kind = condition["type"]
        key = condition.get("item")
        if (kind, key) in seen:
            c.error(d, path, "CONDITION_DUPLICATE", f"{kind} 조건 중복", "같은 칸과 품목에는 하한과 상한 각각 하나만 가능합니다.")
        seen[kind, key] = condition.get("amount")
        if kind == "powerAtLeast":
            continue
        stock += 1
        if collect and kind.startswith("output"):
            c.error(d, path, "COLLECT_OUTPUT", "수집기는 산출 칸이 없습니다.", "storedBelow 또는 storedAtLeast를 쓰세요.")
        prefix = "output" if kind.startswith("output") else "stored"
        if seen.get((prefix + "AtLeast", key), 0) >= seen.get((prefix + "Below", key), 2**31):
            c.error(d, path, "CONDITION_EMPTY", f"{key} 조건을 동시에 만족하는 수량이 없습니다.", "미만 상한은 이상 하한보다 커야 합니다.")
    if stock > 5:
        c.error(d, ("behavior", "when"), "STOCK_COUNT", "재고 조건 초과", "전력 외 조건을 다섯 개 이내로 줄이세요.")
    return collect


def check_recipe(c, d):
    key = d.row["building"]
    if "crafting" not in c.features(key):
        c.error(d, ("building",), "NOT_CRAFTER", f"{key}에 제작 기능이 없습니다.", "crafting이 있는 건물 키를 쓰세요.")
        return
    building = c.building(key)
    ports = {(p["direction"], p["fluid"]) for p in building.get("fluidPorts", [])}
    for field, direction in (("fluidIngredients", "Input"), ("fluidOutputs", "Output")):
        for i, part in enumerate(d.row.get(field, [])):
            if ports and (direction, part["fluid"]) not in ports:
                c.error(d, (field, i, "fluid"), "PORT_MISSING", f"{key}에 {part['fluid']} {direction} 포트가 없습니다.",
                        "제작기의 fluidPorts에 이 공정에 맞는 유체와 방향을 추가하세요.")
    inputs = {p["item"]:p["amount"] for p in d.row.get("ingredients", [])}
    outputs = {d.row["output"]["item"]:d.row["output"]["amount"]} if "output" in d.row else {}
    if len(d.row.get("ingredients", [])) + len(d.row.get("catalysts", [])) > 120:
        c.error(d, ("catalysts",), "CATALYST_SLOTS", "제작 입력 슬롯 초과", "재료와 촉매를 합해 120종까지 지정하세요.")
    for group, values in (("catalysts", inputs), ("byproducts", outputs)):
        for i, part in enumerate(d.row.get(group, [])):
            if part["item"] in values:
                c.error(d, (group, i, "item"), "RECIPE_DUPLICATE", f"같은 방향의 {part['item']} 중복",
                        "재료와 촉매, 주산출물과 부산물은 방향별로 서로 다른 품목을 지정하세요.")
            values[part["item"]] = part["amount"]
    if d.row.get("byproducts") and d.row.get("waitForOutputs") is False:
        c.error(d, ("waitForOutputs",), "OUTPUT_WAIT", "부산물 공정은 출력 대기를 끌 수 없습니다.",
                "true로 지정하거나 필드를 생략하세요.")
    inputs.update({p["fluid"]:p["amount"] for p in d.row.get("fluidIngredients", [])})
    outputs.update({p["fluid"]:p["amount"] for p in d.row.get("fluidOutputs", [])})
    local = d.row.get("when", [])
    _recipe_conditions(c, d, inputs, outputs, local)
    common = building.get("behavior", {}).get("when", [])
    when = common + local
    capacities = fluid_limits(c, d.row)["inputCapacity"]
    for i, condition in enumerate(when):
        kind, item = condition["type"], condition.get("item") or condition.get("fluid")
        if kind == "powerAtLeast":
            continue
        amount = condition["amount"]
        reason = ""
        if kind == "outputAtLeast":
            reason = "비어 있는 산출 칸에서 첫 묶음을 시작할 수 없습니다."
            if item in outputs and amount + outputs[item] > c.stack[item]:
                reason += " 조건 수량과 새 산출량의 합이 한 스택을 넘습니다."
        elif kind == "storedAtLeast" and (item not in inputs or amount > capacities.get(item, c.stack[item])):
            reason = "입력 슬롯이 없거나 입력 용량을 넘는 재고가 필요합니다."
        elif kind == "storedBelow" and inputs.get(item, 0) >= amount:
            reason = "한 묶음분의 입력을 넣으면 미만 조건을 만족할 수 없습니다."
        elif kind == "outputBelow" and item not in outputs or kind == "storedBelow" and item not in inputs:
            reason = "해당 슬롯에 이 품목이 없어 미만 조건이 항상 참일 수 있습니다."
        if reason:
            path = ("building",) if i < len(common) else ("when", i - len(common))
            origin = f"{key} behavior.when[{i}]" if i < len(common) else f"when[{i - len(common)}]"
            c.warn(d, path, "START_CONDITION", f"{origin} / {item} / {reason}",
                   "건물 공통 조건과 공정별 조건을 동시에 충족할 수 있는지 확인하세요.")


def _recipe_conditions(c, d, inputs, outputs, checks):
    seen = {}
    for i, check in enumerate(checks):
        kind = check["type"]
        key = check.get("item") or check.get("fluid")
        path = ("when", i)
        if (kind, key) in seen:
            c.error(d, path, "RECIPE_CHECK_DUPLICATE", f"{kind} 조건 중복", "같은 대상의 같은 조건은 한 번만 지정하세요.")
        seen[kind, key] = check.get("amount")
        if kind == "powerAtLeast":
            continue
        output = kind.startswith("output")
        if key not in (outputs if output else inputs):
            c.error(d, path, "RECIPE_CHECK_TARGET", f"해당 방향에 없는 재고 {key}", "이 공정의 실제 입출력 칸을 선택하세요.")
        prefix = "output" if output else "stored"
        if seen.get((prefix+"AtLeast", key), 0) >= seen.get((prefix+"Below", key), 2**31):
            c.error(d, path, "RECIPE_CHECK_EMPTY", f"{key} 조건 범위가 비어 있습니다.", "미만 상한은 이상 하한보다 커야 합니다.")
    if sum(r["type"] != "powerAtLeast" for r in checks) > 16:
        c.error(d, ("when",), "RECIPE_CHECK_COUNT", "공정별 재고 조건 초과", "전력 외 조건은 16개 이내로 줄이세요.")


def fluid_limits(c, recipe):
    """Describe per-batch input prefill and shared port limits, not a throughput simulation."""
    f = c.features(recipe["building"])["crafting"]
    inputs = {p["fluid"]:p["amount"] for p in recipe.get("fluidIngredients", [])}
    outputs = {p["fluid"]:p["amount"] for p in recipe.get("fluidOutputs", [])}
    return dict(inputCapacity={k:v if k in outputs else math.ceil(v / c.stack[k]) * c.stack[k] for k,v in inputs.items()},
                outputCapacity={k:c.stack[k] for k in outputs},
                inputSeconds=sum(inputs.values()) / f.get("fluidInputPerSecond", 4),
                outputSeconds=sum(outputs.values()) / f.get("fluidOutputPerSecond", 4),
                craftSeconds=recipe["craftTime"] / f["speed"])


def validate(c):
    c.collect()
    c.references()
    if c.issues.has_errors():
        return
    c.research()
    c.goals()
    c.translations()
    c.materials()
    check_world(c)
    for d in c.rows("buildings"):
        check_building(c, d)
    for d in c.rows("recipes"):
        check_recipe(c, d)
