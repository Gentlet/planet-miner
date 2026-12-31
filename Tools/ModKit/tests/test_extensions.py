"""ModKit 1.1의 공정, 포트, 목표, 번역, 이미지 지문 및 전력 경계 회귀."""
from fractions import Fraction
from hashlib import sha256
import json
from pathlib import Path
import re
import struct
import tempfile
import unittest
import zlib

from modkit.analysis import inspect, power_probe
from modkit.cli import runtime_zip
from modkit.identity import compare
from modkit.report import render

TOOL = Path(__file__).resolve().parents[1]
ROOT = TOOL.parents[1]
EXAMPLE = TOOL/"Examples/Mods/condensate/manifest.json"
WASH = "condensate:recipe/wash"
PRESS = "condensate:recipe/press"
LINE = "condensate:goal/line"
SUPPLY = "condensate:goal/supply"
WASHER = "condensate:building/washer"
SOL = "condensate:fluid/sol"
WATER = "base:fluid/water"
STONE = "base:item/stone"
IRON = "base:item/iron"


def _png(side, pixel):
    # PNG 필터 0, RGBA. 레이아웃과 바이트 지문 검증 전용이다.
    def chunk(name, data):
        return struct.pack(">I",len(data))+name+data+struct.pack(">I",zlib.crc32(name+data))
    header = struct.pack(">IIBBBBB",side,side,8,6,0,0,0)
    rows = (b"\0" + bytes(pixel)*side)*side
    return b"\x89PNG\r\n\x1a\n"+chunk(b"IHDR",header)+chunk(b"IDAT",zlib.compress(rows))+chunk(b"IEND",b"")


def _payload(result):
    html = render(result)
    pattern = r'<script id="payload" type="application/json">(.*?)</script>'
    return json.loads(re.search(pattern,html).group(1))


class ModKitExtensionTests(unittest.TestCase):
    def setUp(self):
        folder = ROOT/"Library/ModSystemValidation/ToolTemp"
        folder.mkdir(parents=True, exist_ok=True)
        scratch = tempfile.TemporaryDirectory(dir=folder)
        self.addCleanup(scratch.cleanup)
        self.path = Path(scratch.name)
        self.data = json.loads(EXAMPLE.read_bytes())
        self.recipe = self.data["recipes"][0]
        self.ports = self.data["buildings"][0]["fluidPorts"]
        self.goal = self.data["goals"][0]
        self.labels = self.data["translations"]["en"]

    def check(self, data=None, *others):
        pack = self.data if data is None else data
        source = self.path/pack["id"]
        source.mkdir(exist_ok=True)
        (source/"manifest.json").write_text(json.dumps(pack,ensure_ascii=False),encoding="utf-8")
        return inspect([source,*others])

    def invalid(self, code, data=None):
        result = self.check(data)
        self.assertTrue(result.issues.has_errors(),result.issues.entries)
        self.assertIn(code, [entry["code"].removeprefix("SCHEMA_") for entry in result.issues.entries],result.issues.entries)
        self.assertNotIn("progression",result.report)
        self.assertIsNone(result.profile)

    def test_mining_targets_require_unique_registered_deposits(self):
        mining = {"speed": 1, "targets": ["base:item/iron_ore", "base:item/coal"]}
        pack = {"format": 1, "id": "mine", "version": "1.0.0", "recipes": [], "researches": [], "buildings": [{
            "id": "mine:building/drill", "template": "base:building/miner", "displayName": "시추기",
            "features": {"mining": mining, "workPower": {"maximumConsumption": 5}},
            "materials": [{"item": "base:item/iron", "amount": 1}]}]}
        result = self.check(pack)
        self.assertFalse(result.issues.has_errors(), result.issues.entries)
        for targets, code in [(None, "TYPE"), ([], "SIZE"), (["base:item/coal"] * 2, "DUPLICATE"),
                              (["base:item/iron"], "MINING_TARGET"), (["base:item/unknown"], "UNKNOWN_KEY")]:
            mining["targets"] = targets
            self.invalid(code, pack)

    def test_item_io_is_optional_but_cannot_be_null_or_the_only_feature(self):
        building = self.data["buildings"][0]
        building["features"]["itemIO"] = None
        self.invalid("TYPE")
        del building["fluidPorts"]
        closed = {"belt": False, "drone": False}
        building["features"] = {"itemIO": {"input": closed, "output": closed}}
        self.invalid("NO_FEATURE")

    def test_closed_item_io_still_conflicts_with_exclusive_transport_features(self):
        building = self.data["buildings"][0]
        del building["fluidPorts"]
        closed = {"belt": False, "drone": False}
        for features in (
            {"beltRouting": {"mode": "Split"}},
            {"fluidStorage": {"kind": "Tank", "capacity": 24}},
            {"fluidPump": {"maximumTransferPerSecond": 1}, "workPower": {"maximumConsumption": 1}},
            {"waterIntake": {"fluid": "base:fluid/water", "cycleSeconds": 1, "amountPerCycle": 1,
                             "outputCapacity": 4, "maximumTransferPerSecond": 1}},
        ):
            with self.subTest(features=features):
                building["footprint"] = [2, 2] if "fluidStorage" in features else [1, 1]
                building["features"] = dict(features, itemIO={"input": closed, "output": closed})
                self.invalid("ROUTER" if "beltRouting" in features else "FLUID_FEATURES")

    def test_item_io_requires_four_booleans_and_supported_routes(self):
        features = self.data["buildings"][0]["features"]
        flags = {"input": {"belt": True, "drone": False}, "output": {"belt": False, "drone": True}}
        features["itemIO"] = flags
        result = self.check()
        self.assertFalse(result.issues.has_errors(), result.issues.entries)
        for invalid in (None, "false", 1):
            flags["input"]["belt"] = invalid
            self.assertTrue(self.check().issues.has_errors())
        del flags["input"]["belt"]
        self.assertTrue(self.check().issues.has_errors())
        flags["input"]["belt"] = True
        del self.data["buildings"][0]["fluidPorts"]
        self.data["buildings"][0]["features"] = {"mining": {"speed": 1}, "workPower": {"maximumConsumption": 1}, "itemIO": flags}
        self.invalid("ITEM_IO")

    def test_shipped_example_and_runtime_zip_roundtrip(self):
        result = inspect([EXAMPLE.parent])
        self.assertEqual(0,result.status(strict=True),result.issues.entries)
        self.assertEqual("1.2.1",result.report["modkitVersion"])
        self.assertEqual(18,result.report["saveSchema"])
        self.assertEqual(9,sum(result.report["definitions"].values()))
        self.assertEqual([],list(result.report["progression"]["blocked"]))
        serialized = _payload(result)
        self.assertEqual(self.ports,serialized["report"]["fluidPorts"][WASHER]["ports"])
        self.assertEqual(self.labels,serialized["report"]["translations"]["condensate"]["en"])
        self.assertEqual(self.goal,serialized["report"]["goals"][LINE])
        self.assertEqual("규산 세척",serialized["labels"][WASH])
        archive = self.path/"Runtime.zip"
        archive.write_bytes(runtime_zip(result.issues.packs["condensate"]))
        self.assertEqual(result.profile,inspect([archive]).profile)

    def test_recipe_report_separates_catalysts_and_consumables(self):
        report = self.check().report
        wash, press = report["recipes"]
        self.assertTrue(wash["waitForOutputs"])
        self.assertTrue(press["waitForOutputs"])
        self.assertEqual(4,len(wash["condition"]))
        self.assertEqual(1,len(wash["buildingConditions"]))
        links = report["progression"]["links"]
        self.assertEqual({IRON:1},links[WASH]["catalysts"])
        self.assertEqual({STONE:2,WATER:4},links[WASH]["materials"])
        self.assertEqual({STONE:1,SOL:2,"condensate:item/silica":1},links[WASH]["products"])
        self.assertAlmostEqual(9.6,links[WASH]["startupPower"],places=5)
        self.assertEqual(6,links[PRESS]["startupPower"])
        self.assertEqual({IRON:6},links[LINE]["materials"])
        self.assertIn(LINE,links[SUPPLY]["required"])

    def test_multi_output_requires_primary_and_automatic_wait(self):
        self.recipe["waitForOutputs"] = False
        self.invalid("OUTPUT_WAIT")
        del self.recipe["output"]
        self.invalid("REQUIRED")
        self.recipe["byproducts"] = []
        self.invalid("REQUIRED")

    def test_catalyst_cannot_be_only_input(self):
        del self.recipe["ingredients"],self.recipe["fluidIngredients"]
        self.invalid("CHOICE")

    def test_directional_duplicates_rejected_across_slot_groups(self):
        self.recipe["catalysts"] = [dict(item=STONE,amount=1)]
        self.invalid("RECIPE_DUPLICATE")
        self.recipe["catalysts"] = []
        self.recipe["byproducts"] = [self.recipe["output"]]
        self.invalid("RECIPE_DUPLICATE")

    def test_local_checks_must_match_direction_and_type(self):
        for field, value in (("item",IRON),("fluid",WATER)):
            with self.subTest(field=field):
                self.recipe["when"] = [{"type":"outputBelow",field:value,"amount":2}]
                self.invalid("RECIPE_CHECK_TARGET")
        self.recipe["when"] = [dict(type="storedBelow",item=IRON,fluid=WATER,amount=2)]
        self.invalid("UNKNOWN")
        self.recipe["when"] = [dict(type="storedBelow",item=IRON,amount=1.5)]
        self.invalid("TYPE")

    def test_empty_interval_and_duplicate_local_power(self):
        self.recipe["when"].append(dict(type="storedBelow",fluid=WATER,amount=4))
        self.invalid("RECIPE_CHECK_EMPTY")
        self.recipe["when"] = [dict(type="powerAtLeast",ratio=0.6)]*2
        self.invalid("RECIPE_CHECK_DUPLICATE")

    def test_sixteen_stock_checks_and_one_power(self):
        checks = [dict(type="powerAtLeast",ratio=0.6)]
        self.recipe["ingredients"] += [dict(item="base:item/copper",amount=1),dict(item="base:item/coal",amount=1)]
        for kind, fields in (("stored",["ingredients","catalysts","fluidIngredients"]),
                             ("output",["byproducts","fluidOutputs"])):
            for field in fields:
                for part in self.recipe[field]:
                    checks.extend([dict(part,type=kind+"AtLeast"),dict(part,type=kind+"Below",amount=20)])
        # 산출 조건은 유효하지만 산출 칸이 빈 첫 묶음은 시작할 수 없다.
        self.recipe["when"] = checks + [dict(self.recipe["output"],type="outputBelow"),
                                         dict(item="condensate:item/silica",type="outputAtLeast",amount=1)]
        self.recipe["when"][-2]["amount"] = 2
        self.assertEqual(17,len(self.recipe["when"]))
        result = self.check()
        self.assertEqual(0,result.status(),result.issues.entries)
        self.assertIn(WASH,result.report["progression"]["blocked"])
        self.recipe["when"][0] = dict(type="storedAtLeast",item=STONE,amount=2)
        self.invalid("RECIPE_CHECK_COUNT")

    def test_unobtainable_catalyst_blocks_recipe_and_goal(self):
        self.recipe["catalysts"] = [dict(item="condensate:item/membrane",amount=1)]
        result = self.check()
        self.assertEqual(0,result.status(),result.issues.entries)
        self.assertIn(WASH,result.report["progression"]["blocked"])
        self.assertIn(SUPPLY,result.report["progression"]["blocked"])
        # 여과막을 얻지 못하면 세척과 압착이 모두 막혀 작업 전력을 받는 두 대를 만들 수 없다.
        self.assertIn(LINE,result.report["progression"]["blocked"])

    def test_fluid_and_common_threshold_conflicts_block_first_batch(self):
        self.recipe["when"] = [dict(type="storedBelow",fluid=WATER,amount=4)]
        self.assertIn(WASH,self.check().report["progression"]["blocked"])
        self.recipe["when"] = [dict(type="storedBelow",item=IRON,amount=4)]
        self.data["buildings"][0]["behavior"]["when"].append(dict(type="storedAtLeast",item=IRON,amount=4))
        self.assertIn(WASH,self.check().report["progression"]["blocked"])

    def test_port_requires_outward_unique_face_and_all_recipe_fluids(self):
        self.ports[0]["cell"] = [1,0]
        self.invalid("PORT_FACE")
        self.ports[0]["cell"] = [0,0]
        self.ports.append(self.ports[0])
        self.invalid("PORT_DUPLICATE")
        self.ports.pop()
        self.ports[1]["direction"] = "Input"
        self.invalid("PORT_MISSING")

    def test_port_count_role_and_case_constraints(self):
        self.ports[0]["side"] = "west"
        self.invalid("ENUM")
        self.ports[:] = []
        self.invalid("SIZE")
        self.ports.extend([dict(cell=[0,0],side="West",direction="Input",fluid=WATER)]*16)
        self.invalid("SIZE")

    def test_intake_and_pump_direction_and_fluid(self):
        data = json.loads((ROOT/"Examples/Mods/saltworks/manifest.json").read_bytes())
        for fluid in data["fluids"]:
            del fluid["texture"]
        brine = "saltworks:fluid/brine"
        intake, _, tank, pump, _ = data["buildings"]
        intake["fluidPorts"] = [dict(cell=[0,0],side="West",direction="Output",fluid=brine)]
        pump["fluidPorts"] = [dict(cell=[0,0],side="South",direction="Input",fluid=brine),
                              dict(cell=[0,0],side="North",direction="Output",fluid=brine)]
        result = self.check(data)
        self.assertEqual(0,result.status(),result.issues.entries)
        intake["fluidPorts"][0]["fluid"] = WATER
        self.invalid("PORT_ROLE",data)
        intake["fluidPorts"][0]["fluid"] = brine
        pump["fluidPorts"][0]["fluid"] = WATER
        self.invalid("PORT_ROLE",data)
        pump["fluidPorts"][0]["fluid"] = brine
        pump["fluidPorts"][0]["side"] = "East"
        self.invalid("PORT_ROLE",data)
        del pump["fluidPorts"]
        tank["fluidPorts"] = intake["fluidPorts"]
        self.invalid("PORT_ROLE",data)

    def test_goal_only_pack_and_split_deliveries(self):
        data = dict(format=1,id="pilot",version="1.0.0",goals=[
            dict(id="pilot:goal/iron",displayName="철 납품",description="분할 납품",
                 deliveries=[dict(item=IRON,amount=1_000_000)])])
        result = self.check(data)
        self.assertEqual(0,result.status(strict=True),result.issues.entries)
        self.assertEqual(18,result.report["saveSchema"])
        self.assertEqual(1_000_000,result.report["progression"]["links"]["pilot:goal/iron"]["materials"][IRON])
        data["goals"][0]["deliveries"][0]["amount"] += 1
        self.invalid("RANGE",data)

    def test_goal_dependencies_across_two_packs(self):
        data = dict(format=1,id="pilot",version="1.0.0",dependencies=[dict(id="condensate",version="1.0.0")],
                    goals=[dict(id="pilot:goal/end",displayName="최종 검사",description="선행 보급 후 납품",
                                prerequisites=[SUPPLY],deliveries=[dict(item=IRON,amount=1)])])
        result = self.check(data,EXAMPLE.parent)
        self.assertEqual(0,result.status(strict=True),result.issues.entries)
        self.assertIn(SUPPLY,result.report["progression"]["links"]["pilot:goal/end"]["required"])

    def test_goal_maximum_combined_count(self):
        data = dict(format=1,id="pilot",version="1.0.0",goals=[
            dict(id=f"pilot:goal/g{i}",displayName="검사",description="철 납품",
                 deliveries=[dict(item=IRON,amount=1)]) for i in range(63)])
        self.assertEqual(0,self.check(data).status())
        result = self.check(data,EXAMPLE.parent)
        self.assertIn("GOAL_COUNT",[e["code"] for e in result.issues.entries])

    def test_goal_rejects_cycles_and_duplicate_prerequisites(self):
        self.goal["prerequisites"] = [SUPPLY]
        self.invalid("GOAL_CYCLE")
        self.goal["prerequisites"] = [LINE]
        self.invalid("GOAL_CYCLE")
        self.goal["prerequisites"] = [SUPPLY,SUPPLY]
        self.invalid("DUPLICATE")

    def test_goal_conditions_require_distinct_eligible_targets(self):
        self.goal["buildings"] *= 2
        self.invalid("GOAL_BUILDING")
        self.goal["buildings"] = [dict(building="base:building/storage",count=1,powered=True)]
        self.invalid("GOAL_POWER")
        self.goal["buildings"] = [dict(building="base:building/main_facility",count=2)]
        self.invalid("GOAL_BOOTSTRAP")
        del self.goal["buildings"]
        self.invalid("CHOICE")
        self.goal["deliveries"] = [dict(item="base:item/drone",amount=1)]
        self.invalid("GOAL_DELIVERY")
        self.goal["deliveries"] = [dict(item=STONE,amount=2)]*2
        self.invalid("GOAL_DELIVERY")
        self.data["goals"] = []
        self.invalid("SIZE")

    def test_translation_language_target_and_source(self):
        self.data["translations"]["ja"] = {}
        self.invalid("UNKNOWN")
        del self.data["translations"]["ja"]
        self.labels["foreign:item/stone"] = dict(displayName="Stone")
        self.invalid("TRANSLATION_TARGET")
        del self.labels["foreign:item/stone"]
        del self.recipe["displayName"]
        self.invalid("TRANSLATION_SOURCE")
        self.labels[WASH] = {}
        self.invalid("EMPTY")

    def test_translation_selected_or_not_obeys_its_own_byte_limits(self):
        self.data["translations"]["ko"] = {"@pack":dict(displayName="가"*40),WASH:dict(displayName="가"*41+"ab")}
        self.assertEqual(0,self.check().status())
        self.labels["@pack"]["displayName"] = "a"*121
        self.invalid("UTF8")
        self.labels["@pack"]["displayName"] = "a"*120
        self.labels[LINE]["description"] = "가"*170
        self.invalid("UTF8")
        self.labels[LINE]["description"] = "<unsafe>"
        self.invalid("TEXT")

    def test_translation_change_affects_profile_while_language_choice_does_not_enter_it(self):
        before = self.check().profile
        self.labels[WASH]["displayName"] = "Wash and reclaim"
        after = self.check().profile
        self.assertEqual("different",compare(before,after)["status"])
        self.assertEqual(before["packs"]["condensate"]["keys"],after["packs"]["condensate"]["keys"])

    def set_atlases(self):
        folder = self.path/"condensate"
        folder.mkdir()
        files = {"icon.png":_png(16,(12,27,33,255)), "deposit.png":_png(672,(10,11,14,255)),
                 "source.png":_png(1024,(1,2,3,255))}
        for name,raw in files.items():
            (folder/name).write_bytes(raw)
        natural = dict(weight=0.4,minPatchRadius=1,maxPatchRadius=3,cellFillChance=0.8)
        self.data["items"][0].update(texture="icon.png",template="base:item/iron_ore",
            deposit=dict(natural,texture="deposit.png",minAmount=10,maxAmount=20))
        self.data["items"][1]["texture"] = "icon.png"
        self.data["fluids"][0]["source"] = dict(natural,texture="source.png",template=WATER)
        return files

    def test_atlas_without_icon_and_repeated_reference_digest_order(self):
        files = self.set_atlases()
        result = self.check()
        self.assertEqual(0,result.status(),result.issues.entries)
        self.assertEqual(3,result.report["images"]["files"])
        self.assertEqual(16**2+672**2+1024**2,result.report["images"]["pixels"])
        expected = sha256(json.dumps(self.data,ensure_ascii=False,separators=(",",":")).encode())
        for name in ["icon.png","deposit.png","icon.png","source.png"]:
            expected.update(("\n"+sha256(files[name]).hexdigest()).encode())
        self.assertEqual(expected.hexdigest(),result.profile["packs"]["condensate"]["digest"])
        payload = _payload(result)
        self.assertEqual(["deposit","source"],[c["atlas"] for c in payload["cards"] if c["atlas"]])
        self.assertNotIn(SOL,payload["attachments"])
        archive = self.path/"Atlas.zip"
        archive.write_bytes(runtime_zip(result.issues.packs["condensate"]))
        self.assertEqual(result.profile,inspect([archive]).profile)

    def test_atlas_reusing_tiny_icon_is_checked_at_each_reference(self):
        self.set_atlases()
        self.data["items"][0]["deposit"]["texture"] = "icon.png"
        self.invalid("ATLAS_LAYOUT")
        self.data["items"][0]["deposit"]["texture"] = "deposit.png"
        self.data["fluids"][0]["source"]["texture"] = "missing.png"
        self.invalid("PNG_INVALID")


class ModKitPowerTests(unittest.TestCase):
    @staticmethod
    def float_from_bits(bits):
        return struct.unpack("<f", struct.pack("<I", bits))[0]

    @staticmethod
    def float_bits(value):
        return struct.unpack("<I", struct.pack("<f", value))[0]

    def neighbor(self, value, offset):
        return self.float_from_bits(self.float_bits(value) + offset)

    def tick_energy(self, rate, seconds):
        rate = self.neighbor(rate, 0)
        seconds = self.neighbor(seconds, 0)
        return self.neighbor(rate * seconds, 0)

    def test_partial_start_ratio_rounds_exact_midpoints_to_even(self):
        large = 524288
        half_piece = 0.001953125
        eighty_piece = 0.00146484375
        intervals = (0.1, 0.05, 1 / 16, 0.2, 1e-9)
        for offset in (-1, 0, 1):
            cases = (
                ("half", 0.5, [large, 524287.96875],
                 [large] * 3 + [524287.96875, 0.029296875, self.neighbor(half_piece, offset)], -offset),
                ("half with demand remainder", 0.5, [large, 524287.96875, half_piece],
                 [large] * 4 + [half_piece, self.neighbor(half_piece, offset)], -1 if offset > 0 else 1),
                ("eighty percent", 0.8, [838860.75, 838860.75, 0.03125, 0.0234375, 0.0048828125, eighty_piece,
                       self.neighbor(eighty_piece, offset)],
                 [large] * 4, offset),
            )
            for name, threshold, supplies, loads, midpoint_side in cases:
                with self.subTest(case=name, offset=offset):
                    upper_bits = self.float_bits(threshold)
                    values = [(self.float_from_bits(bits), bits) for bits in (upper_bits - 1, upper_bits)]
                    lower, upper = (Fraction(value) for value, _ in values)
                    exact_ratio = sum(map(Fraction, supplies)) / sum(map(Fraction, loads))
                    midpoint = (lower + upper) / 2
                    self.assertEqual(midpoint_side, (exact_ratio > midpoint) - (exact_ratio < midpoint))
                    expected, _ = min(values, key=lambda pair: (abs(exact_ratio - Fraction(pair[0])), pair[1] & 1))
                    report = power_probe(supplies[0], loads, threshold, intervals, generators=supplies[1:])
                    for row in report["rows"]:
                        self.assertEqual(expected, row["startRatio"], row)
                        self.assertEqual(expected == upper, row["eligible"], row)
                    self.assertFalse(report["sensitive"])

    def test_small_fuel_assignment_obeys_the_exact_remaining_demand(self):
        large = 1_000_000
        fuel = 0.0010000003967434168
        tick = 0.1
        for demand in (fuel, 0.001000000280328095):
            with self.subTest(demand=demand):
                row = power_probe(large, [large, demand], 1, [tick], fuel_generators=[fuel])["rows"][0]
                expected = [self.tick_energy(large, tick), self.tick_energy(demand, tick)]
                self.assertEqual(expected, row["generation"])
                self.assertEqual(expected, row["allocations"])

    def test_actual_allocations_round_down_even_when_the_supply_ratio_displays_as_full(self):
        large = 1_000_000
        supply, demand = 0.0012207030085846782, 0.001220703125
        tick = 0.1
        row = power_probe(large, [large, demand], 1, [tick], generators=[supply])["rows"][0]
        capacities = [self.tick_energy(rate, tick) for rate in (large, supply)]
        requested = [self.tick_energy(rate, tick) for rate in (large, demand)]
        self.assertEqual(capacities, row["generation"])
        self.assertEqual(self.neighbor(requested[1], -1), capacities[1])
        self.assertEqual(1, row["ratio"])
        share = sum(map(Fraction, capacities)) / sum(map(Fraction, requested))
        for load, allocation in zip(requested, row["allocations"]):
            expected = Fraction(load) * share
            self.assertLessEqual(Fraction(allocation), expected)
            self.assertLess(expected, Fraction(self.neighbor(allocation, 1)))

    def test_small_fuel_source_next_to_large_passive_source_does_not_erase_missing_energy(self):
        demand = 0.0010000005131587386
        for extra, full in ((0.0010000003967434168, False), (demand, True)):
            for fuel in (True, False):
                options = {"fuel_generators" if fuel else "generators": [extra]}
                report = power_probe(1_000_000, [1_000_000, demand], 1, **options)
                self.assertFalse(report["sensitive"])
                for row in report["rows"]:
                    self.assertEqual(full, row["eligible"], row)
                    self.assertEqual(full, row["startRatio"] == 1)
                    self.assertLessEqual(sum(row["allocations"]), row["assigned"])

    def test_generation_uses_passive_first_then_fuel_in_proportion_to_rating(self):
        low = power_probe(40, [20], 1, fuel_generators=[100])["rows"][0]
        self.assertEqual([2, 0], low["generation"])
        high = power_probe(40, [100], 1, fuel_generators=[50, 100])["rows"][0]
        self.assertEqual([4, 2, 4], high["generation"])
        for extra in (0, -1, 1_000_001, float("nan"), float("inf")):
            with self.assertRaises(ValueError):
                power_probe(40, [20], 1, generators=[extra])

    def test_rounded_actual_energy_does_not_admit_a_below_rated_grid(self):
        result = power_probe(27.999998092651367, [5, 23], 1)
        self.assertFalse(result["sensitive"])
        self.assertEqual(1, result["rows"][0]["ratio"])
        for row in result["rows"]:
            self.assertLess(row["startRatio"], 1)
            self.assertFalse(row["eligible"])

    def test_nominal_threshold_neighbors_and_full_allocation(self):
        for supply,threshold,eligible in [(39.999996185302734,0.8,False),(40,0.8,True),
                                          (40.000003814697266,0.8,True),(49.999996185302734,1,False),(50,1,True)]:
            with self.subTest(supply=supply,threshold=threshold):
                report = power_probe(supply,[36,14],threshold,(0.1,0.05,1/16,0.2))
                self.assertFalse(report["sensitive"])
                for row in report["rows"]:
                    self.assertEqual(eligible,row["eligible"],row)
                    self.assertLessEqual(sum(row["allocations"]),row["assigned"])
                    self.assertLessEqual(row["assigned"],min(row["requested"],row["available"]))
                    self.assertLessEqual(row["effectiveSeconds"],0.1)

    def test_start_never_overwrites_physical_energy_even_for_tiny_load(self):
        row = power_probe(40,[36,14],0.8)["rows"][0]
        self.assertLess(row["ratio"],row["startRatio"])
        self.assertTrue(row["eligible"])
        tiny = power_probe(0.001,[0.001],1,(1e-9,0.05,0.1))
        for row in tiny["rows"]:
            self.assertTrue(row["eligible"])
            self.assertGreater(row["allocations"][0],0)
            self.assertLessEqual(row["allocations"][0],row["available"])
