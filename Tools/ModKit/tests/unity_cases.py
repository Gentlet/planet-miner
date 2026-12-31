"""Build isolated, reproducible fixtures or compare their actual Unity observations."""
import json
import re
from pathlib import Path
import sys
from copy import deepcopy, copy

TOOL = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(TOOL))
from modkit.analysis import inspect
from modkit.catalog import read_tables, config_path
from modkit.cli import encode
from modkit.diagnostics import Pack
from modkit.sources import check_path
from test_extensions import _png
from pack_fixtures import EXPANSION, SOUNDING

ROOT = TOOL.parent.parent
LAB = ROOT / "Library/ModSystemValidation/ToolTemp/LoaderCases"
EXAMPLES = ROOT / "Examples/Mods"
MISSING = object()


def matrices():
    packs = inspect([SOUNDING], [EXAMPLES])
    assert not packs.issues.has_errors()
    sources = packs.issues.packs
    for name in sorted(sources):
        yield name, [sources[name]], True
    yield "combined", list(sources.values()), True
    latest = inspect([EXPANSION], [EXAMPLES])
    assert latest.status(strict=True) == 0
    yield "sounding_expansion", [latest.issues.packs["sounding"]], True
    yield "combined_expansion", list(latest.issues.packs.values()), True

    def change(name, pack, path, value=MISSING, accepted=False):
        new_pack = copy(sources[pack])
        new_pack.data = deepcopy(new_pack.data)
        row = new_pack.data
        for part in path[:-1]:
            row = row[part]
        if value is MISSING:
            del row[path[-1]]
        else:
            row[path[-1]] = value
        new_pack.raw = encode(new_pack.data)
        return name, [new_pack], accepted

    recipe = ("recipes", 0)
    research = ("researches", 0)
    press = ("buildings", 1)
    first = ("buildings", 0)
    intake = first + ("features", "waterIntake")
    yield change("missing_id", "sounding", ("recipes", 15, "id"))
    yield change("bad_stack", "ironworks", recipe + ("ingredients", 0, "amount"), 9999)
    yield change("stack_fraction", "ironworks", recipe + ("ingredients", 0, "amount"), 1.0)
    yield change("unknown_item", "ironworks", recipe + ("ingredients", 0, "item"), "base:item/ironn")
    yield change("wrong_type", "ironworks", recipe + ("building",), "base:item/iron")
    yield change("not_crafter", "ironworks", recipe + ("building",), "base:building/storage")
    yield change("recipe_condition", "ironworks", recipe + ("conditions",), [])
    yield change("missing_reward", "ironworks", research + ("unlocks",), [])
    yield change("research_self", "ironworks", research + ("prerequisites",), ["ironworks:research/rolling"])
    yield change("research_cycle", "sounding", research + ("prerequisites",), ["sounding:research/array"])
    yield change("tiny_duration", "ironworks", recipe + ("craftTime",), 0.00999)
    yield change("boundary_duration", "ironworks", recipe + ("craftTime",), 0.01, True)
    yield change("too_many_bytes", "ironworks", research + ("displayName",), "강"*42)
    yield change("utf8_boundary", "ironworks", research + ("displayName",), "강"*41+"12", True)
    yield change("missing_dependency", "ironworks", ("dependencies",), [{"id":"brass","version":"1.0.0"}])
    yield change("reserved", "ironworks", ("id",), "base")
    yield change("charging", "foundry", first + ("features", "droneCharging"), {})
    yield change("shared_slots", "foundry", first + ("features","itemStorage"), {"slots":1,"filterEditable":True})
    yield change("no_power", "foundry", first + ("features","workPower"))
    yield change("two_workers", "foundry", first + ("features","mining"), {"speed":1})
    yield change("mineral_range", "foundry", ("items",0,"deposit","minAmount"), 2147483646)
    yield change("unsupported_template", "foundry", first + ("template",), "base:building/belt")
    yield change("pipe_template", "foundry", first + ("template",), "base:building/fluid_pipe")
    yield change("png_missing", "foundry", first + ("texture",), "absent.png")
    yield change("building_pair", "automation", press + ("requiredResearch",))
    yield change("collector_shape", "automation", first + ("behavior","actions",0,"type"), "produce")
    yield change("collector_no_last", "automation", first + ("behavior","actions",2))
    yield change("collector_slot", "automation", first + ("features","itemStorage","slots"), 121)
    yield change("collector_duplicate_filter", "automation", first + ("behavior","actions",1,"items",1), "base:item/iron")
    yield change("collector_limit", "automation", first + ("behavior","actions",2,"limit"), 120, True)
    yield change("duplicate_condition", "automation", first + ("behavior","when",1), {"type":"powerAtLeast","ratio":0.8})
    yield change("conflicting_stock", "automation", press + ("behavior","when",1),
                 {"type":"storedBelow","item":"base:item/copper","amount":3})
    yield change("empty_output_start", "automation", press + ("behavior","when",1,"type"), "outputAtLeast", True)
    yield change("tank_footprint", "saltworks", ("buildings",2,"footprint"), [1,1])
    yield change("intake_power", "saltworks", first + ("features","workPower"), {"maximumConsumption":2})
    yield change("intake_capacity", "saltworks", intake + ("amountPerCycle",), 13)
    yield change("intake_gas", "saltworks", intake + ("fluid",), "base:fluid/steam")
    yield change("source_gas", "saltworks", ("fluids",0,"phase"), "Gas")
    yield change("intake_boundary", "saltworks", intake + ("amountPerCycle",), 12, True)
    yield change("large_input", "saltworks", recipe + ("fluidIngredients",0,"amount"), 101, True)
    yield change("pipe_picture", "saltworks", ("buildings",4,"texture"), sources["saltworks"].data["fluids"][0]["texture"])
    yield change("biome_repeat", "volcanic", ("biomes",0,"resources",1,"resource"), "base:item/iron_ore")
    yield change("biome_metal", "volcanic", ("biomes",0,"resources",0,"resource"), "base:item/iron")
    yield change("biome_range", "volcanic", ("biomes",0,"resources",0,"weight"), 1.001)
    # 이 Editor의 로더는 두 값을 읽지만 단정밀도로 저장한 누적 가중치는 변하지 않는다.
    yield change("ordered", "volcanic", ("biomes",0,"floorVariants"),
                 [{"texture":"ash.png","weight":1000000},{"texture":"ash.png","weight":0.001}], True)
    yield change("narrow", "volcanic", ("biomes",0,"floorVariants"),
                 [{"texture":"ash.png","weight":v} for v in [1000000, 0.0625, 999998]], True)
    _, half, _ = change("half", "ironworks", recipe + ("craftTime",), 0.5)
    yield "half", half, True
    precise = copy(half[0])
    precise.raw = precise.raw.replace(b'"craftTime": 0.5', b'"craftTime": 0.4999999999999999723')
    if precise.raw == half[0].raw:
        raise ValueError("Expected a fractional craftTime.")
    yield "precise", [precise], True
    _, cross, _ = change("cross", "ironworks", recipe + ("building",), "foundry:building/press")
    yield "hidden_dependency", cross + [sources["foundry"]], True
    example = inspect([TOOL/"Examples/Mods/condensate"])
    assert example.status(strict=True) == 0
    yield "condensate", list(example.issues.packs.values()), True
    yield "extended_set", [*sources.values(),*example.issues.packs.values()], True
    sources.update(example.issues.packs)
    yield from extensions(sources, change)


def extensions(sources, change):
    recipe = ("recipes",0)
    first = ("buildings",0)
    port = first + ("fluidPorts",0)
    label = ("translations","en","condensate:recipe/wash")
    goal = ("goals",0)
    line = "condensate:goal/line"
    water, sol = "base:fluid/water", "condensate:fluid/sol"
    iron, stone = "base:item/iron", "base:item/stone"
    sample = sources["condensate"].data

    def fixture(name, data, accepted=True, **images):
        return name, [Pack(source=name,folder=data["id"],data=data,raw=encode(data),images=images)], accepted

    for count in (58, 59):
        data = deepcopy(sources["ironworks"].data)
        data["items"] = [dict(id=f"ironworks:item/sample_{i}", displayName=f"Sample {i}",
                              maxStack=1, template=stone) for i in range(count)]
        data["researches"][0]["ingredients"] = [dict(item=row["id"], amount=1) for row in data["items"]]
        yield fixture(f"research_slots_{4+2*count}", data, count == 58)
    for name, targets, accepted in (
        ("mining_deposits", ["base:item/iron_ore", "foundry:item/zinc_ore"], True),
        ("mining_processed", ["base:item/iron"], False),
        ("mining_duplicate", ["base:item/coal"] * 2, False),
        ("mining_empty", [], False),
    ):
        drill = dict(id="foundry:building/drill", displayName="시추기", template="base:building/miner",
                     features=dict(mining=dict(speed=1, targets=targets), workPower=dict(maximumConsumption=5)),
                     materials=[dict(item="base:item/iron", amount=1)])
        yield change(name, "foundry", ("buildings",), sources["foundry"].data["buildings"] + [drill], accepted)
    yield change("bad_route_mode","foundry",first+("features",),dict(beltRouting=dict(mode="Splitt")))
    yield change("bad_fluid_kind","foundry",first+("features",),dict(fluidStorage=dict(kind="Tankk",capacity=24)))

    for name,path,value in [
        ("port_missing",port+("direction",),"Output"),
        ("port_interior",port+("cell",),[1,0]),
        ("port_empty",first+("fluidPorts",),[]),
        ("port_duplicate",first+("fluidPorts",),sample["buildings"][0]["fluidPorts"]*2),
        ("port_wrong_axis",port+("side",),"west"),
        ("port_unknown_fluid",port+("fluid",),"condensate:fluid/unknown"),
        ("bad_catalyst",recipe+("catalysts",0,"item"),stone),
        ("catalyst_stack",recipe+("catalysts",0,"amount"),1000000),
        ("bad_byproduct",recipe+("byproducts",0,"item"),"condensate:item/silica"),
        ("byproduct_without_primary",recipe+("output",),MISSING),
        ("byproduct_no_wait",recipe+("waitForOutputs",),False),
        ("bad_wait_type",recipe+("waitForOutputs",),1),
        ("recipe_check_fluid",recipe+("when",1,"fluid"),sol),
        ("recipe_check_item",recipe+("when",2,"item"),iron),
        ("recipe_check_duplicate",recipe+("when",1),dict(type="powerAtLeast",ratio=0.6)),
        ("recipe_check_mixed",recipe+("when",1,"item"),iron),
        ("recipe_check_empty",recipe+("when",2),dict(type="storedBelow",fluid=water,amount=4)),
        ("recipe_check_fraction",recipe+("when",2,"amount"),2.5),
        ("recipe_missing_name",recipe+("displayName",),MISSING),
        ("translation_language",("translations","ja"),{}),
        ("translation_unknown",("translations","en","condensate:item/unknown"),dict(displayName="Missing")),
        ("translation_no_source",label+("description",),"No description on original"),
        ("translation_empty",label,{}),
        ("translation_too_long",label+("displayName",),"빛"*42),
        ("translation_pack_too_long",("translations","en","@pack","displayName"),"빛"*41),
        ("translation_wrong_field",label+("craftTime",),0.5),
        ("goal_empty",("goals",),[]),
        ("goal_missing_requirement",goal+("buildings",),MISSING),
        ("goal_duplicate_building",goal+("buildings",),sample["goals"][0]["buildings"]*2),
        ("goal_unpowered_type",goal+("buildings",0,"building"),"base:building/storage"),
        ("goal_bootstrap",goal+("buildings",0),dict(building="base:building/main_facility",count=2)),
        ("goal_drone",goal+("deliveries",),[dict(item="base:item/drone",amount=1)]),
        ("goal_duplicate_delivery",goal+("deliveries",),[dict(item=iron,amount=1)]*2),
        ("goal_cycle",goal+("prerequisites",),["condensate:goal/supply"]),
        ("goal_self",goal+("prerequisites",),[line]),
        ("goal_duplicate_prerequisite",("goals",1,"prerequisites"),[line,line]),
        ("goal_unknown_prerequisite",goal+("prerequisites",),["condensate:goal/missing"]),
        ("goal_too_many",goal+("deliveries",),[dict(item=iron,amount=1_000_001)]),
    ]:
        yield change(name,"condensate",path,value)
    yield change("recipe_check_catalyst","condensate",recipe+("when",1),dict(type="storedAtLeast",item=iron,amount=1),True)
    yield change("recipe_wait_explicit","condensate",recipe+("waitForOutputs",),True,True)
    yield change("translation_boundary","condensate",label+("displayName",),"빛"*41+"ab",True)
    yield change("goal_split_delivery","condensate",goal+("deliveries",),[dict(item=iron,amount=1_000_000)],True)
    yield change("intake_port","saltworks",first+("fluidPorts",),
                 [dict(cell=[0,0],side="South",direction="Output",fluid="saltworks:fluid/brine")],True)
    yield change("intake_bad_port","saltworks",first+("fluidPorts",),
                 [dict(cell=[0,0],side="South",direction="Output",fluid=water)])
    pump = [dict(cell=[0,0],side="South",direction="Input",fluid=water),
            dict(cell=[0,0],side="North",direction="Output",fluid=water)]
    yield change("pump_ports","saltworks",("buildings",3,"fluidPorts"),pump,True)
    yield change("pump_bad_ports","saltworks",("buildings",3,"fluidPorts"),[pump[0],dict(pump[1],side="East")])
    yield change("tank_bad_ports","saltworks",("buildings",2,"fluidPorts"),[pump[0]])

    data = deepcopy(sample)
    del data["recipes"][0]["ingredients"],data["recipes"][0]["fluidIngredients"]
    data["recipes"][0]["when"] = []
    yield fixture("catalyst_only",data,False)
    # 고체의 입력 종류, 산출 종류, 재고 조건의 상한을 각각 검증한다.
    data = deepcopy(sample)
    data["items"].extend(dict(id=f"condensate:item/raw{i}",template=stone,displayName=f"분말 {i}",maxStack=20)
                         for i in range(120))
    parts = [dict(item=f"condensate:item/raw{i}",amount=1) for i in range(120)]
    row = data["recipes"][0]
    row.update(catalysts=parts[:119],byproducts=parts[:119],when=[dict(type="powerAtLeast",ratio=1)])
    row["when"].extend(dict(part,type=kind,amount=amount) for part in parts[:8]
                       for kind,amount in (("storedAtLeast",1),("storedBelow",2)))
    yield fixture("max_recipe",deepcopy(data))
    yield fixture("max_inputs_overflow",dict(data,recipes=[dict(row,catalysts=parts),data["recipes"][1]]),False)
    yield fixture("max_outputs_overflow",dict(data,recipes=[dict(row,byproducts=parts),data["recipes"][1]]),False)
    checks = [dict(parts[8],type="storedBelow",amount=3),*row["when"][1:]]
    yield fixture("max_checks_overflow",dict(data,recipes=[dict(row,when=checks),data["recipes"][1]]),False)
    faces = [dict(cell=cell,side=side,direction="Input",fluid=water)
             for i in range(4) for cell,side in (([0,i],"West"),([i,3],"North"),([3,i],"East"),([i,0],"South"))]
    faces[1].update(direction="Output",fluid=sol)
    faces[2]["fluid"] = sol
    for count in (15,16):
        machine = dict(sample["buildings"][0],footprint=[4,4],fluidPorts=faces[:count])
        yield fixture(f"ports_{count}",dict(sample,buildings=[machine]),count==15)

    goals = [dict(id=f"archive:goal/g{i}",displayName=f"목표 {i}",description="납품",
                  deliveries=[dict(item=iron,amount=10)]) for i in range(65)]
    goals[63]["prerequisites"] = [row["id"] for row in goals[:63]]
    pack = dict(format=1,id="archive",version="1.0.0",goals=goals[:64])
    yield fixture("goals_64",pack)
    yield fixture("goals_65",dict(pack,goals=goals),False)
    yield "goals_combined_overflow", [*fixture("many",pack)[1],sources["condensate"]], False
    cross = dict(pack,goals=[dict(goals[0],prerequisites=[line])],
                 dependencies=[dict(id="condensate",version=sample["version"])])
    yield "goals_cross_pack", [*fixture("cross",cross)[1],sources["condensate"]], True
    items = [dict(id=f"archive:item/raw{i}",template=stone,displayName=f"광물 {i}",maxStack=50) for i in range(449)]
    for count in (512,513):
        yield fixture(f"definitions_{count}",dict(pack,items=items[:count-64]),count==512)

    data = deepcopy(sample)
    natural = dict(weight=0.4,minPatchRadius=1,maxPatchRadius=3,cellFillChance=0.8)
    data["items"][0].update(texture="icon.png",template="base:item/iron_ore",
                            deposit=dict(natural,texture="deposit.png",minAmount=10,maxAmount=20))
    data["items"][1]["texture"] = "icon.png"
    data["fluids"][0]["source"] = dict(natural,template=water,texture="source.png")
    images = {"icon.png":_png(16,(10,20,30,255)),"deposit.png":_png(672,(12,22,34,255)),
              "source.png":_png(1024,(13,21,31,255))}
    yield fixture("atlases",deepcopy(data),**images)
    yield fixture("atlas_missing",deepcopy(data),False,**{k:v for k,v in images.items() if k!="source.png"})
    data["items"][0]["deposit"]["texture"] = "icon.png"
    yield fixture("atlas_reused_icon",data,False,**images)


def stage():
    LAB.parent.mkdir(parents=True,exist_ok=True)
    check_path(LAB.parent, directory=True)
    fixtures = list(matrices())
    LAB.mkdir(exist_ok=True)
    check_path(LAB, directory=True)
    if (LAB/"cases.json").exists():
        raise ValueError("An existing test matrix must be preserved.")
    cases = {}
    for name, packs, expected in fixtures:
        root = LAB/name/"Mods"
        for p in packs:
            folder = root/p.id
            for directory in [LAB/name, root, folder]:
                directory.mkdir(exist_ok=True)
                check_path(directory, directory=True)
            for n, data in {"manifest.json":p.raw, **p.images}.items():
                destination = folder/n
                if destination.exists():
                    check_path(destination)
                    if destination.read_bytes() != data:
                        raise ValueError(f"Unexpected file {destination}")
                else:
                    with destination.open("xb") as handle:
                        handle.write(data)
        cases[name] = expected
    with (LAB/"tables.json").open("xb") as handle:
        handle.write(encode(read_tables(config_path())[1]))
    with (LAB/"cases.json").open("xb") as handle:
        handle.write(encode(cases))
    print(f"Staged {len(cases)} cases in {LAB}")


def evaluate(require_unity):
    cases = json.loads((LAB/"cases.json").read_bytes())
    if not cases or any(type(v) is not bool for v in cases.values()):
        raise ValueError("Expected a nonempty test matrix.")
    actual = json.loads((LAB/"observations.json").read_bytes()) if require_unity else {}
    if require_unity and (actual.keys() != cases.keys() or any(
            type(row.get("accepted")) is not bool or not isinstance(row.get("digests"), dict)
            or not isinstance(row.get("keys"), list) or type(row.get("goalCount")) is not int
            for row in actual.values())):
        raise ValueError("Missing or malformed observations for the current test matrix.")
    required = {"ordered":"WEIGHT_PRECISION", "narrow":"WEIGHT_UNREACHABLE", "precise":"DIGEST_UNCERTAIN"}
    records = []
    mismatches = []
    verified, uncertain = 0, []
    references = {}
    for name, expected in cases.items():
        result = inspect([], [LAB/name/"Mods"])
        observed = actual.get(name, {})
        accepted = not result.issues.has_errors()
        errors = [i["code"] for i in result.issues.entries if i["severity"] == "error"]
        warnings = [i["code"] for i in result.issues.entries if i["severity"] == "warning"]
        digests = {k:r["digest"] for k,r in result.report.get("packs", {}).items()}
        keys = sorted(key for record in (result.profile or {}).get("packs", {}).values() for key in record["keys"])
        goals = len(result.report.get("goals",{}))
        certain = "DIGEST_UNCERTAIN" not in warnings
        references[name] = dict(accepted=accepted, digests=digests, keys=keys, goalCount=goals, certain=certain)
        match = observed["digests"] == digests if require_unity else None
        definitions = (observed["keys"] == keys and observed["goalCount"] == goals) if require_unity else None
        records.append(dict(name=name, expected=expected, offline=accepted, errors=errors,
                            warnings=warnings, digests=digests, certain=certain, match=match,
                            definitionsMatch=definitions, keyCount=len(keys), goalCount=goals, unity=observed))
        if not certain:
            uncertain.append(name)
        elif match:
            verified += len(digests)
        if ((name in required and required[name] not in warnings) or (not certain and name != "precise")
                or accepted != expected or require_unity and (
                    observed["accepted"] != accepted or not definitions or certain and not match)):
            mismatches.append(name)
            print(name, accepted, expected, errors, observed.get("failure"),"definitions",definitions,"digest",match)
    print(len(records), "cases / mismatches", mismatches, "/ Unity observations", len(actual))
    if mismatches:
        raise SystemExit(1)
    if require_unity:
        print(f"Compared {verified} certain digests / uncertain {uncertain}")
        path = LAB/"comparison.json"
        if path.exists():
            check_path(path)
            if path.read_bytes() != encode(records):
                raise ValueError("Preserve the previous comparison before creating a new one.")
        else:
            with path.open("xb") as handle:
                handle.write(encode(records))
    return references


if __name__ == "__main__":
    if len(sys.argv) == 3 and sys.argv[1] == "editmode" and re.fullmatch("[0-9a-f]{32}", sys.argv[2]):
        LAB = ROOT / "Temp" / ("ModKit-" + sys.argv[2])
        if LAB.exists():
            raise ValueError("EditMode fixtures require a fresh directory.")
        stage()
        references = evaluate(False)
        with (LAB / "references.json").open("xb") as handle:
            handle.write(encode(references))
        raise SystemExit(0)
    if sys.argv[1:] == ["stage"]:
        stage()
    elif sys.argv[1:] != ["compare"]:
        raise SystemExit("usage: unity_cases.py stage|compare|editmode <guid>")
    evaluate(sys.argv[1] == "compare")
