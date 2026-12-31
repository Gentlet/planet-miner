"""저장소의 실제 설정 표와 복사한 팩 데이터를 사용하는 정적 진행 검사."""

from copy import deepcopy
from itertools import combinations
import json
from pathlib import Path
import unittest

from modkit.progression import analyze
from pack_fixtures import sounding_manifest


ROOT = Path(__file__).resolve().parents[3]


def load(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


class ProgressionTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tables = {p.stem: load(p) for p in (ROOT / "Assets/Resources/Config").glob("*.json")}
        cls.examples = {p.parent.name: load(p) for p in (ROOT / "Examples/Mods").glob("*/manifest.json")}
        cls.sounding = json.loads(sounding_manifest())

    def check(self, *packs, unavailable=(), excluded_biomes=()):
        self.notes = []
        data = {pack["id"]: pack for pack in packs}
        before = deepcopy(data)
        result = analyze(data, self.tables, lambda *msg: self.notes.append(msg), unavailable, excluded_biomes)
        self.assertEqual(before, data)
        self.assertEqual(result, json.loads(json.dumps(result, allow_nan=False)))
        self.assertTrue(set(result["reachable"]).isdisjoint(result["blocked"]))
        self.assertTrue(set(result["starterOnly"]).isdisjoint(result["reachable"]))
        self.assertTrue(set(result["starterOnly"]).isdisjoint(result["blocked"]))
        for pack, severity, code, path, message, hint in self.notes:
            self.assertIn(severity, ("warning", "info"))
            self.assertTrue(code.startswith("FLOW_") and message and hint)
            self.assertIsInstance(path, tuple)
            if pack == "base":
                self.assertEqual((), path)
                self.assertIn(code, ("FLOW_BASE_LIMITED", "FLOW_PLACEMENT"))
                continue
            point = data[pack]
            for step in path:
                point = point[step]
        self.codes = [m[2] for m in self.notes]
        return result

    def test_starter_cost_excludes_bootstrap_only_building(self):
        result = self.check()
        self.assertEqual(39, len(result["reachable"]))
        self.assertEqual(4, len(result["researchOrder"]))
        self.assertEqual(6, len(result["bootstrap"]))
        self.assertIn("base:building/main_facility", result["bootstrap"])
        self.assertEqual(20, result["remainingStock"]["base:item/iron"])
        self.assertEqual(26, result["remainingStock"]["base:item/copper"])
        self.assertFalse(result["starterOnly"] or result["blocked"] or self.notes)

    def test_links_keep_quantities_research_materials_and_alternatives_distinct(self):
        result = self.check(self.sounding)
        links = result["links"]
        self.assertEqual(set(links), set(result["reachable"]) | set(result["blocked"]) | set(result["starterOnly"]))
        self.assertIn("sounding:building/intake", links["sounding:fluid/brine"]["alternatives"])
        self.assertEqual(["base:item/coal"], links["base:building/coal_generator"]["fuelOptions"])
        self.assertEqual({"base:item/iron_ore":1}, links["base:recipe/iron"]["materials"])
        self.assertEqual({"base:item/iron":1}, links["base:recipe/iron"]["products"])
        for key, row in links.items():
            for edge in ("required", "alternatives", "materials", "products", "fuelOptions"):
                self.assertTrue(set(row[edge]) <= links.keys(), (key,edge))
        for study in self.sounding["researches"]:
            key = study["id"]
            for row in study["ingredients"]:
                self.assertEqual(row["amount"] * result["researchCycles"][key],links[key]["materials"][row["item"]])

    def test_restricted_miner_only_supplies_its_allowed_deposits(self):
        self.tables = deepcopy(self.tables)
        buildings = self.tables["BuildingDefinitions"]["buildingDefinitions"]
        miner = next(b for b in buildings if "mining" in b["features"])
        miner["features"]["mining"]["targets"] = [{"itemId": 12000003}]
        result = self.check()
        self.assertIn("base:building/miner", result["links"]["base:item/coal"]["alternatives"])
        self.assertNotIn("base:building/miner", result["links"]["base:item/iron_ore"]["alternatives"])
        blocked = self.check(unavailable=("base:item/coal",))
        self.assertEqual(["base:item/coal"], blocked["placementBlocked"]["base:building/miner"])

    def test_a_world_with_no_mineral_rows_does_not_charge_for_a_miner(self):
        self.tables = deepcopy(self.tables)
        world = self.tables["WorldGenerationConfig"]
        world["configs"] = [r for r in world["configs"] if r.get("fluidId")]
        self.assertTrue(world["configs"])
        result = self.check()
        self.assertNotIn("base:building/miner", result["bootstrap"])
        self.assertEqual([], result["placementBlocked"]["base:building/miner"])
        self.assertEqual(23, result["remainingStock"]["base:item/iron"])

    def test_generators_share_their_alternative_fuels(self):
        pack = deepcopy(self.examples["automation"])
        loads = {"crafting": {"speed": 1}, "workPower": {"maximumConsumption": 100}}
        pack["buildings"][1]["features"] = loads
        fuels = [{"item": "base:item/" + k, "energyPerItem": 1} for k in ("iron", "stone")]
        for n in ("a", "b"):
            pack["buildings"].append({
                "id": "automation:building/" + n, "displayName": n,
                "template": "base:building/coal_generator",
                "materials": [{"item": "base:item/copper", "amount": 1}],
                "features": {"powerGeneration": {"maximumGeneration": 1,
                    "fuelStorage": {"slots": 1, "beltOutput": False, "fuels": fuels}}},
            })
        recipe = pack["recipes"][0]["id"]
        absent = ["base:item/iron_ore", "base:item/coal", "base:item/stone"]
        self.assertIn(recipe, self.check(pack, unavailable=absent)["blocked"])
        self.assertTrue(any("발전 상한 60" in m[4] for m in self.notes))
        self.tables = deepcopy(self.tables)
        stone = next(r["legacyId"] for r in self.tables["ContentCatalog"]["entries"] if r["key"] == "base:item/stone")
        self.tables["StartingItemConfig"]["items"].append({"itemId": stone, "quantity": 30})
        loads["workPower"]["maximumConsumption"] = 132
        self.assertIn(recipe, self.check(pack, unavailable=absent)["blocked"])
        self.assertTrue(any("발전 상한 90" in m[4] for m in self.notes))
        loads["workPower"]["maximumConsumption"] = 100
        self.assertIn(recipe, self.check(pack, unavailable=absent)["starterOnly"])

    def test_all_examples_and_sounding_are_compatible_in_either_order(self):
        self.assertEqual(5, len(self.examples))
        result = self.check(*self.examples.values(), self.sounding)
        notes = self.notes
        self.assertEqual(result, self.check(self.sounding, *reversed(self.examples.values())))
        self.assertEqual(notes, self.notes)
        self.assertEqual(21, len(result["researchOrder"]))
        self.assertEqual(152, len(result["reachable"]))
        self.assertFalse(result["blocked"] or result["starterOnly"] or result["cycles"])
        self.assertEqual(["foundry:item/brass_rod", "saltworks:fluid/chlorine", "saltworks:item/salt"],
                         result["unused"])
        self.assertTrue(all(note[1] == "info" for note in self.notes))
        self.assertIn("sounding:building/beacon", result["reachable"])
        for pack in [*self.examples.values(), self.sounding]:
            order = result["researchOrder"]
            for row in pack.get("researches", []):
                for parent in row["prerequisites"]:
                    self.assertLess(order.index(parent), order.index(row["id"]))

    def test_four_unavailable_sources_use_real_synthesis(self):
        direct = self.check(self.sounding)
        self.assertEqual(17, len(direct["researchOrder"]))
        self.assertIn("sounding:building/intake", direct["routes"]["sounding:fluid/brine"])
        lost = ["sounding:fluid/brine", "sounding:item/quartz", "sounding:item/shale", "sounding:item/amber"]
        result = self.check(self.sounding, unavailable=lost)
        self.assertEqual(set(direct["reachable"]) - {"sounding:building/intake"}, set(result["reachable"]))
        self.assertEqual({"sounding:building/intake": ["sounding:fluid/brine"]}, result["placementBlocked"])
        self.assertEqual({"sounding:building/intake": []}, result["blocked"])
        self.assertEqual(17, len(result["researchOrder"]))
        self.assertIn("sounding:building/beacon", result["reachable"])
        self.assertFalse(result["cycles"] or result["starterOnly"])
        self.assertEqual(sorted(lost), result["unavailable"])
        for key in lost:
            self.assertFalse(result["direct"][key])
            self.assertEqual(1, len(result["routes"][key]))
            self.assertIn(":recipe/", result["routes"][key][0])
        self.assertEqual(["FLOW_PLACEMENT"], self.codes)
        self.assertEqual("info", self.notes[0][1])

    def test_missing_ores_block_miner_placement_before_spending_grants(self):
        minerals = ["base:item/iron_ore", "base:item/copper_ore", "base:item/coal", "base:item/stone"]
        result = self.check(unavailable=minerals)
        self.assertEqual({"base:building/miner": sorted(minerals)}, result["placementBlocked"])
        self.assertNotIn("base:building/miner", result["bootstrap"])
        self.assertNotIn("base:building/miner", result["reachable"])
        self.assertNotIn("base:building/miner", result["starterOnly"])
        self.assertEqual(23, result["remainingStock"]["base:item/iron"])
        self.assertTrue(result["direct"]["base:fluid/water"])
        self.assertIn("FLOW_PLACEMENT", self.codes)
        restored = self.check(self.examples["foundry"], unavailable=minerals)
        self.assertFalse(restored["placementBlocked"])
        self.assertIn("base:building/miner", restored["bootstrap"])
        self.assertEqual(20, restored["remainingStock"]["base:item/iron"])

    def test_removing_more_resources_never_opens_a_new_route(self):
        packs = {**self.examples, self.sounding["id"]: self.sounding}
        full = analyze(packs, self.tables, lambda *_: None)
        reached = {(): set(full["reachable"])}
        for count in (1, 2, 3):
            for absent in combinations(full["direct"], count):
                result = analyze(packs, self.tables, lambda *_: None, absent)
                reached[absent] = set(result["reachable"])
                for key in absent:
                    previous = tuple(k for k in absent if k != key)
                    self.assertLessEqual(reached[absent], reached[previous])
                covered = reached[absent].union(result["blocked"], result["starterOnly"])
                self.assertEqual(reached[()], covered)

    def test_zero_weight_override_restores_only_nonzero_fill(self):
        foundry = deepcopy(self.examples["foundry"])
        volcanic = deepcopy(self.examples["volcanic"])
        zinc = "foundry:item/zinc_ore"
        deposit = foundry["items"][0]["deposit"]
        deposit["weight"] = 0
        self.assertIn(zinc, self.check(foundry)["blocked"])
        self.assertIn("FLOW_ZERO_SOURCE", self.codes)
        volcanic["biomes"][0]["resources"].append({"resource": zinc, "weight": 0.2})
        result = self.check(foundry, volcanic)
        self.assertTrue(result["direct"][zinc])
        self.assertTrue(result["direct"]["base:fluid/water"])
        self.assertNotIn("FLOW_ZERO_SOURCE", self.codes)
        omitted = self.check(foundry, volcanic, excluded_biomes=["volcanic:biome/ash"])
        self.assertFalse(omitted["direct"][zinc])
        self.assertIn("FLOW_ZERO_SOURCE", self.codes)
        self.assertIn(zinc, omitted["blocked"])
        for value in (0, 1e-60):
            deposit["cellFillChance"] = value
            self.assertIn(zinc, self.check(foundry, volcanic)["blocked"])
            self.assertIn("FLOW_ZERO_SOURCE", self.codes)

    def test_spring_needs_matching_intake_or_an_alternate_recipe(self):
        salt = deepcopy(self.examples["saltworks"])
        brine = "saltworks:fluid/brine"
        self.assertEqual(2, len(self.check(salt)["routes"][brine]))
        salt["buildings"][0]["features"]["waterIntake"]["fluid"] = "base:fluid/water"
        result = self.check(salt)
        self.assertTrue(result["direct"][brine])
        self.assertEqual(["saltworks:recipe/brine"], result["routes"][brine])
        self.assertIn("FLOW_NO_EXTRACTOR", self.codes)
        result = self.check(salt, unavailable=["base:fluid/water"])
        self.assertIn("saltworks:fluid/chlorine", result["blocked"])
        self.assertIn("saltworks:item/salt", result["blocked"])

    def test_construction_cycle_and_alternate_external_supplier(self):
        foundry = deepcopy(self.examples["foundry"])
        ironworks = deepcopy(self.examples["ironworks"])
        brass = "foundry:item/brass_rod"
        press = "foundry:building/press"
        foundry["buildings"][0]["materials"] = [{"item": brass, "amount": 1}]
        result = self.check(foundry)
        self.assertIn("FLOW_CYCLE", self.codes)
        self.assertEqual([brass], result["blocked"][press])
        self.assertEqual({press, brass, "foundry:recipe/brass_rod"}, set(result["cycles"][0]))
        ironworks["recipes"][0]["output"]["item"] = brass
        resolved = self.check(foundry, ironworks)
        self.assertFalse(resolved["blocked"] or resolved["cycles"])
        self.assertEqual(2, len(resolved["routes"][brass]))
        self.assertFalse(resolved["unused"])

    def test_research_using_own_reward_is_a_progression_cycle(self):
        foundry = deepcopy(self.examples["foundry"])
        foundry["researches"][0]["ingredients"][0]["item"] = "foundry:item/brass_rod"
        result = self.check(foundry)
        self.assertIn("foundry:research/brass", result["cycles"][0])
        self.assertIn("FLOW_CYCLE", self.codes)
        for path in result["cycles"]:
            self.assertEqual(path[0], path[-1])
            for step, cause in zip(path, path[1:]):
                self.assertIn(cause, result["blocked"][step])

    def test_grant_only_supply_is_not_repeatable_and_cycle_cost_is_counted(self):
        iron = deepcopy(self.examples["ironworks"])
        research = iron["researches"][0]
        research["requiredProgress"] = 20
        result = self.check(iron, unavailable=["base:item/iron_ore"])
        self.assertIn("FLOW_STARTER_ONLY", self.codes)
        self.assertIn(research["id"], result["starterOnly"])
        self.assertNotIn(research["id"], result["researchOrder"])
        research["requiredProgress"] = 21
        result = self.check(iron, unavailable=["base:item/iron_ore"])
        self.assertEqual(["base:item/iron"], result["blocked"][research["id"]])
        self.assertIn("FLOW_BLOCKED", self.codes)

    def test_base_progression_loss_is_visible_without_external_rows(self):
        result = self.check(unavailable=["base:item/iron_ore"])
        self.assertIn("base:item/iron", result["starterOnly"])
        self.assertIn("base:recipe/iron", result["blocked"])
        self.assertEqual(["FLOW_BASE_LIMITED"], self.codes)
        self.check(unavailable=["base:item/stone"])
        self.assertFalse(self.notes)

    def test_float_research_boundary_is_reported_as_estimate(self):
        iron = deepcopy(self.examples["ironworks"])
        research = iron["researches"][0]
        research.update(requiredProgress=0.3, progressPerCycle=0.1)
        result = self.check(iron)
        self.assertEqual(4, result["researchCycles"][research["id"]])
        self.assertIn("FLOW_RESEARCH_ROUNDING", self.codes)
        research.update(requiredProgress=3, progressPerCycle=1)
        self.assertEqual(3, self.check(iron)["researchCycles"][research["id"]])
        self.assertNotIn("FLOW_RESEARCH_ROUNDING", self.codes)

    def test_full_definition_budget_forms_one_long_closed_path(self):
        foundry = deepcopy(self.examples["foundry"])
        product = foundry["items"][1]
        recipe = foundry["recipes"][0]
        foundry["items"], foundry["recipes"] = [], []
        rewards = foundry["researches"][0]["unlocks"]
        rewards.pop()
        for i in range(255):
            key = f"foundry:item/m{i:03}"
            parent = f"foundry:item/m{(i + 1) % 255:03}"
            recipe_id = f"foundry:recipe/m{i:03}"
            foundry["items"].append(dict(product, id=key))
            foundry["recipes"].append(dict(recipe, id=recipe_id,
                                            ingredients=[{"item": parent, "amount": 1}],
                                            output={"item": key, "amount": 1}))
            rewards.append(recipe_id)
        self.assertLess(len(json.dumps(foundry).encode()), 256 * 1024)
        result = self.check(foundry)
        self.assertEqual(510, len(result["blocked"]))
        self.assertEqual(1, len(result["cycles"]))
        self.assertEqual(511, len(result["cycles"][0]))
        foundry["recipes"][0]["ingredients"][0]["item"] = "base:item/stone"
        resolved = self.check(foundry)
        self.assertEqual(39 + 512, len(resolved["reachable"]))
        self.assertFalse(resolved["cycles"] or resolved["blocked"])

    def test_item_stack_and_preconsumption_rules_are_recipe_specific(self):
        automation = deepcopy(self.examples["automation"])
        behavior = automation["buildings"][1]["behavior"]
        recipe = automation["recipes"][0]["id"]
        self.assertIn(recipe, self.check(automation)["reachable"])
        for kind, item, amount in (("storedAtLeast", "iron", 1),
                                   ("storedAtLeast", "copper", 999),
                                   ("storedBelow", "copper", 1),
                                   ("outputAtLeast", "copper_stick", 1)):
            with self.subTest(kind=kind, item=item):
                behavior["when"] = [{"type": kind, "item": "base:item/" + item, "amount": amount}]
                self.assertIn(recipe, self.check(automation)["blocked"])
                self.assertIn("FLOW_BLOCKED", self.codes)

    def test_minimum_power_can_require_access_to_coal_generation(self):
        automation = deepcopy(self.examples["automation"])
        features = {"crafting": {"speed": 1}, "workPower": {"maximumConsumption": 100}}
        automation["buildings"][1]["features"] = features
        recipe = automation["recipes"][0]["id"]
        self.assertIn(recipe, self.check(automation)["reachable"])
        result = self.check(automation, unavailable=["base:item/coal"])
        self.assertEqual(["base:item/coal"], result["blocked"][recipe])
        features["workPower"]["maximumConsumption"] = 40
        self.assertIn(recipe, self.check(automation, unavailable=["base:item/coal"])["reachable"])

    def test_grant_funded_generators_have_a_shared_capacity_limit(self):
        scenario = deepcopy(self.examples["automation"])
        scenario["buildings"][1]["features"] = {
            "crafting": {"speed": 1}, "workPower": {"maximumConsumption": 100},
        }
        generator = {
            "id": "automation:building/backup", "displayName": "비상 전원",
            "template": "base:building/coal_generator",
            "materials": [{"item": "base:item/iron", "amount": 10}],
            "features": {"powerGeneration": {"maximumGeneration": 1}},
        }
        scenario["buildings"].append(generator)
        recipe = scenario["recipes"][0]["id"]
        absent = ["base:item/iron_ore", "base:item/coal"]
        result = self.check(scenario, unavailable=absent)
        self.assertIn(generator["id"], result["starterOnly"])
        self.assertIn(recipe, result["blocked"])
        self.assertNotIn(recipe, result["starterOnly"])
        self.assertTrue(any("발전 상한 42" in m[4] and "75" in m[4] for m in self.notes))
        generator["features"]["powerGeneration"]["maximumGeneration"] = 10
        scenario["buildings"].append(dict(generator, id="automation:building/backup_alt"))
        self.assertIn(recipe, self.check(scenario, unavailable=absent)["blocked"])
        generator["features"]["powerGeneration"]["maximumGeneration"] = 40
        self.assertIn(recipe, self.check(scenario, unavailable=absent)["starterOnly"])
        self.assertIn(recipe, self.check(scenario, unavailable=["base:item/coal"])["reachable"])

    def test_finite_processed_materials_and_fuel_do_not_give_unlimited_power(self):
        scenario = deepcopy(self.examples["automation"])
        scenario["buildings"][1]["features"] = {
            "crafting": {"speed": 1}, "workPower": {"maximumConsumption": 100},
        }
        generator = {
            "id": "automation:building/generator", "displayName": "비상 전원",
            "template": "base:building/coal_generator",
            "materials": [{"item": "base:item/iron_stick", "amount": 10}],
            "features": {"powerGeneration": {"maximumGeneration": 1}},
        }
        scenario["buildings"].append(generator)
        recipe = scenario["recipes"][0]["id"]
        absent = ["base:item/iron_ore", "base:item/coal"]
        result = self.check(scenario, unavailable=absent)
        self.assertIn(recipe, result["blocked"])
        generator["materials"][0]["item"] = "base:item/copper"
        generator["features"]["powerGeneration"]["fuelStorage"] = {
            "slots": 1, "beltOutput": False, "fuels": [{"item": "base:item/iron", "energyPerItem": 1}],
        }
        self.assertIn(recipe, self.check(scenario, unavailable=absent)["blocked"])
        self.assertIn("FLOW_FUEL", self.codes)
        self.assertTrue(any("발전 상한 60" in m[4] for m in self.notes))

    def test_grant_bound_counts_decimal_fluid_batches(self):
        sample = deepcopy(self.examples["saltworks"])
        mix, boil = sample["recipes"]
        mix["ingredients"] = [{"item": "base:item/iron", "amount": 11}]
        mix["fluidIngredients"] = []
        mix["fluidOutputs"][0]["amount"] = 0.1
        boil["fluidIngredients"][0]["amount"] = 0.1
        absent = ["base:item/iron_ore", "saltworks:fluid/brine"]
        result = self.check(sample, unavailable=absent)
        self.assertIn(boil["id"], result["starterOnly"])
        self.assertIn("saltworks:building/intake", result["placementBlocked"])
        boil["fluidIngredients"][0]["amount"] = 0.11
        self.assertIn(boil["id"], self.check(sample, unavailable=absent)["blocked"])

    def test_generator_construction_and_fuel_supply_are_separate(self):
        scenario = deepcopy(self.examples["foundry"])
        scenario["buildings"].append({
            "id": "foundry:building/backup", "displayName": "보조 발전기",
            "template": "base:building/coal_generator",
            "materials": [{"item": "base:item/iron", "amount": 1}],
            "features": {"powerGeneration": {"maximumGeneration": 30,
                "fuelStorage": {"slots": 1, "beltOutput": False,
                                "fuels": [{"item": "foundry:item/brass_rod", "energyPerItem": 10}]}}},
        })
        result = self.check(scenario, unavailable=["foundry:item/zinc_ore"])
        self.assertIn("foundry:building/backup", result["reachable"])
        self.assertIn("FLOW_FUEL", self.codes)
        self.assertNotIn("foundry:item/brass_rod", result["unused"])
        fuels = scenario["buildings"][-1]["features"]["powerGeneration"]["fuelStorage"]["fuels"]
        fuels.append({"item": "base:item/coal", "energyPerItem": 600})
        self.check(scenario, unavailable=["foundry:item/zinc_ore"])
        self.assertNotIn("FLOW_FUEL", self.codes)

    def test_template_does_not_supply_its_recipes(self):
        foundry = deepcopy(self.examples["foundry"])
        foundry["recipes"][0]["building"] = "base:building/crafter"
        self.check(foundry)
        self.assertIn("FLOW_IDLE_CRAFTER", self.codes)

    def test_idle_crafter_allows_construction_but_blocks_powered_goal_and_successor(self):
        pack = deepcopy(self.examples["ironworks"])
        mill = "ironworks:building/mill"
        pack["buildings"] = [dict(id=mill, displayName="판금기", template="base:building/crafter",
                                  materials=[dict(item="base:item/iron", amount=3)])]
        built, running, end = ("ironworks:goal/" + name for name in ("built", "running", "end"))
        pack["goals"] = [
            dict(id=built, displayName="완공", description="A", buildings=[dict(building=mill, count=3)]),
            dict(id=running, displayName="가동", description="B", prerequisites=[built],
                 buildings=[dict(building=mill, count=3, powered=True)]),
            dict(id=end, displayName="납품", description="C", prerequisites=[running],
                 deliveries=[dict(item="base:item/iron", amount=1)]),
        ]
        result = self.check(pack)
        self.assertIn(built, result["reachable"])
        self.assertIn(running, result["blocked"])
        self.assertEqual({mill: []}, result["links"][running]["poweredRecipes"])
        self.assertEqual([running], result["blocked"][end])
        self.assertTrue(any(code == "FLOW_BLOCKED" and running in msg and mill in msg and "공정" in msg
                            for _, _, code, _, msg, _ in self.notes))

    def test_each_powered_crafter_needs_one_available_recipe(self):
        pack = load(ROOT / "Tools/ModKit/Examples/Mods/condensate/manifest.json")
        line, supply = (row["id"] for row in pack["goals"])
        washer = pack["buildings"][0]["id"]
        pack["goals"][0]["buildings"].append(dict(building="base:building/crafter", count=1, powered=True))
        wash, press = pack["recipes"]
        press["when"] = [dict(type="outputAtLeast", item=press["output"]["item"], amount=1)]
        result = self.check(pack)
        self.assertIn(press["id"], result["blocked"])
        self.assertIn(line, result["reachable"])
        wash["when"].append(dict(type="outputAtLeast", item=wash["output"]["item"], amount=1))
        result = self.check(pack)
        self.assertIn("base:recipe/iron", result["reachable"])
        choices = result["links"][line]["poweredRecipes"]
        self.assertIn("base:recipe/iron", choices["base:building/crafter"])
        self.assertEqual(sorted([wash["id"], press["id"]]), choices[washer])
        self.assertEqual(choices[washer], result["blocked"][line])
        self.assertIn(line, result["blocked"][supply])
        self.assertTrue(any(line in msg and washer in msg and "공정" in msg for _, _, _, _, msg, _ in self.notes))

    def test_powered_goal_follows_research_unlock_and_starter_only_recipe(self):
        pack = deepcopy(self.examples["ironworks"])
        mill, running = "ironworks:building/mill", "ironworks:goal/running"
        pack["buildings"] = [dict(id=mill, displayName="판금기", template="base:building/crafter",
                                  materials=[dict(item="base:item/copper", amount=3)])]
        pack["goals"] = [dict(id=running, displayName="가동", description="A",
                              buildings=[dict(building=mill, count=1, powered=True)])]
        recipe = pack["recipes"][0]
        recipe.update(building=mill, ingredients=[dict(item="base:item/copper", amount=1)])
        research = pack["researches"][0]
        research["requiredProgress"] = 21
        absent = ["base:item/iron_ore"]
        result = self.check(pack, unavailable=absent)
        self.assertIn(mill, result["reachable"])
        self.assertEqual([research["id"]], result["blocked"][recipe["id"]])
        self.assertEqual([recipe["id"]], result["blocked"][running])
        research["requiredProgress"] = 20
        self.assertIn(running, self.check(pack, unavailable=absent)["starterOnly"])
        self.assertIn(running, self.check(pack)["reachable"])

    def test_no_generation_blocks_work_but_not_miner_construction(self):
        self.tables = deepcopy(self.tables)
        for row in self.tables["BuildingDefinitions"]["buildingDefinitions"]:
            row["features"].pop("powerGeneration", None)
        pack = deepcopy(self.examples["ironworks"])
        built, running = "ironworks:goal/built", "ironworks:goal/running"
        pack["goals"] = [
            dict(id=built, displayName="완공", description="A", buildings=[dict(building="base:building/miner", count=1)]),
            dict(id=running, displayName="가동", description="B",
                 buildings=[dict(building="base:building/miner", count=1, powered=True)]),
        ]
        result = self.check(pack)
        self.assertIn(built, result["reachable"])
        self.assertIn(running, result["blocked"])
        self.assertTrue(any(running in msg and "전력" in msg for _, _, _, _, msg, _ in self.notes))
        self.assertIn("base:item/iron_ore", result["blocked"])
        self.assertIn("base:item/iron", result["starterOnly"])
        self.assertIn("base:fluid/water", result["starterOnly"])
        self.assertFalse(result["researchOrder"])
        for key in result["links"]:
            if ":research/" in key or ":recipe/" in key:
                self.assertIn(key, result["blocked"])

    def test_starting_coal_cannot_power_mining_before_first_generator_is_fueled(self):
        self.tables = deepcopy(self.tables)
        for row in self.tables["BuildingDefinitions"]["buildingDefinitions"]:
            row["features"].pop("powerGeneration", None)
        coal = "base:item/coal"
        key = next(row["legacyId"] for row in self.tables["ContentCatalog"]["entries"] if row["key"] == coal)
        grant = dict(itemId=key, quantity=1)
        self.tables["StartingItemConfig"]["items"].append(grant)
        generator = dict(id="test:building/generator", displayName="발전기", template="base:building/coal_generator",
                         materials=[dict(item=coal, amount=1)])
        running = "test:goal/running"
        goal = dict(id=running, displayName="가동", description="A",
                    buildings=[dict(building="base:building/miner", count=1, powered=True)])
        pack = dict(id="test", format=1, version="1.0.0", buildings=[generator], goals=[goal])
        generator["features"] = {"powerGeneration": {"maximumGeneration": 10, "fuelStorage": {
            "slots": 1, "beltOutput": False, "fuels": [dict(item=coal, energyPerItem=100)]}}}
        self.assertIn(running, self.check(pack)["blocked"])
        grant["quantity"] = 2
        self.assertIn(running, self.check(pack)["starterOnly"])

    def test_powered_goal_charges_extra_construction_and_delivery_once(self):
        line = "ironworks:goal/line"
        row = dict(building="base:building/crafter", count=7, powered=True)
        goal = dict(id=line, displayName="가동", description="A", buildings=[row],
                    deliveries=[dict(item="base:item/iron", amount=2)])
        pack = dict(id="ironworks", format=1, version="1.0.0", goals=[goal])
        absent = ["base:item/iron_ore"]
        result = self.check(pack, unavailable=absent)
        self.assertEqual({"base:item/iron": 20}, result["links"][line]["materials"])
        self.assertIn(line, result["starterOnly"])
        row["count"] += 1
        self.assertEqual(["base:item/iron"], self.check(pack, unavailable=absent)["blocked"][line])


if __name__ == "__main__":
    unittest.main()
