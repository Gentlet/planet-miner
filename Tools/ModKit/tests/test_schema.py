"""Structural validation against the shipped packs and single-field mutations."""
import copy
import json
from pathlib import Path
import re
import unittest

from modkit.schema import validate
from pack_fixtures import sounding_manifest

ROOT = Path(__file__).resolve().parents[3]
EXAMPLES = ROOT / "Examples/Mods"


def load(pack):
    raw = sounding_manifest() if pack == "sounding" else (EXAMPLES / pack / "manifest.json").read_bytes()
    return json.loads(raw)


def issues(data):
    results = []
    validate(data, lambda *entry: results.append(entry))
    return results


def lookup(data, path):
    for part in path:
        data = data[part]
    return data


class ManifestSchemaTests(unittest.TestCase):
    def assert_issue(self, data, code, path):
        matches = [i for i in issues(data) if i[:3] == ("error", "SCHEMA_" + code, path)]
        self.assertEqual(len(matches), 1, (code, path, issues(data)[:3]))
        self.assertTrue(matches[0][3])
        self.assertTrue(matches[0][4])
        return matches[0]

    def check_changes(self, pack, changes):
        for path, value, code in changes:
            with self.subTest(pack=pack, path=path, value=value):
                data = load(pack)
                lookup(data, path[:-1])[path[-1]] = value
                self.assert_issue(data, code, path)

    def test_examples_and_expansion_are_accepted_without_changes(self):
        for name in ("ironworks", "foundry", "saltworks", "volcanic", "automation", "sounding"):
            with self.subTest(pack=name):
                data = load(name)
                original = copy.deepcopy(data)
                self.assertEqual(issues(data), [])
                self.assertEqual(data, original)

    def test_schema_only_references_local_definitions_and_declares_required_keys(self):
        schema = json.loads((Path(__file__).resolve().parents[1] / "manifest.schema.json").read_bytes())
        self.assertEqual(schema["$schema"], "http://json-schema.org/draft-07/schema#")
        refs = set()

        def visit(node):
            if isinstance(node, list):
                for item in node:
                    visit(item)
            if not isinstance(node, dict):
                return
            if "$ref" in node:
                self.assertEqual(set(node), {"$ref"})
                self.assertTrue(node["$ref"].startswith("#/definitions/"))
                refs.add(node["$ref"].split("/")[-1])
            if node.get("type") == "object" and "oneOf" not in node:
                self.assertIs(node["additionalProperties"], False)
                self.assertTrue(set(node.get("required", [])) <= set(node["properties"]))
            if node.get("type") == "string" and "pattern" in node:
                re.compile(node["pattern"])
            for child in node.values():
                visit(child)

        visit(schema)
        self.assertEqual(refs, set(schema["definitions"]))

    def test_root_identity_and_optional_fields(self):
        self.assert_issue([], "TYPE", ())
        self.check_changes("ironworks", [
            (("format",), True, "TYPE"), (("format",), 1.0, "TYPE"), (("format",), 2, "ENUM"),
            (("id",), "base", "PATTERN"), (("id",), "A", "PATTERN"), (("id",), "a" * 49, "SIZE"),
            (("version",), "1.0.0\n", "PATTERN"), (("version",), "0000000.1.2", "PATTERN"),
            (("version",), "1.2.한", "PATTERN"), (("dependencies",), None, "TYPE"),
            (("items",), None, "TYPE"), (("buildings",), {}, "TYPE"),
            (("recipes?",), [], "UNKNOWN"), (("$schema",), "manifest.schema.json", "UNKNOWN"),
        ])
        data = load("ironworks")
        data["dependencies"] = [{"id": "a" * 48, "version": "123456.000000.0"}]
        self.assertEqual(issues(data), [])
        data["dependencies"][0]["id"] = "base"
        self.assert_issue(data, "PATTERN", ("dependencies", 0, "id"))

    def test_production_tables_are_paired_and_at_least_one_definition_is_required(self):
        data = dict(id="sample", format=1, version="1.0.0", recipes=[], researches=[])
        self.assert_issue(data, "CHOICE", ())
        data["items"] = [load("foundry")["items"][1]]
        self.assertEqual(issues(data), [])
        del data["researches"]
        self.assert_issue(data, "REQUIRED", ("researches",))
        del data["recipes"]
        self.assert_issue(data, "CHOICE", ())
        data["fluids"] = []
        self.assertEqual(issues(data), [])
        data["researches"] = []
        self.assert_issue(data, "REQUIRED", ("recipes",))

    def test_missing_id_has_exact_position_and_bad_fields_suggest_supported_features(self):
        data = load("sounding")
        del data["recipes"][15]["id"]
        self.assert_issue(data, "REQUIRED", ("recipes", 15, "id"))
        data["recipes"][15]["conditions"] = []
        error = self.assert_issue(data, "UNKNOWN", ("recipes", 15, "conditions"))
        self.assertIn("behavior.when", error[4])
        data["recipes"][15]["crafttime"] = 1
        error = self.assert_issue(data, "UNKNOWN", ("recipes", 15, "crafttime"))
        self.assertIn("craftTime", error[4])

    def test_utf8_and_labels(self):
        data = load("ironworks")
        for path, size in [(("title",), 120), (("description",), 500),
                           (("researches", 0, "displayName"), 125), (("researches", 0, "description"), 509)]:
            with self.subTest(path=path):
                value = "한" * (size // 3) + "x" * (size % 3)
                row = lookup(data, path[:-1])
                row[path[-1]] = value
                self.assertEqual(issues(data), [])
                row[path[-1]] += "x"
                self.assert_issue(data, "UTF8", path)
                row[path[-1]] = value
        for value in ("", "  ", "\u3000", "안\x85녕", "a\tb", "<b>", "\x00"):
            data["title"] = value
            self.assert_issue(data, "TEXT", ("title",))
        data["title"] = "\ud800"
        self.assert_issue(data, "UTF8", ("title",))

    def test_item_and_biome_boundaries_and_texture_names(self):
        self.check_changes("foundry", [
            (("items", 0, "id"), "foundry:recipe/zinc_ore", "PATTERN"),
            (("items", 0, "id"), "x:item/" + "a" * 154, "SIZE"),
            (("items", 0, "template"), "mine:item/ore", "PATTERN"),
            (("items", 0, "texture"), "../ore.png", "PATTERN"),
            (("items", 0, "texture"), "ore.PNG", "PATTERN"),
            (("items", 0, "texture"), "z" * 97 + ".png", "SIZE"),
            (("items", 0, "maxStack"), 2147483648, "RANGE"),
            (("items", 0, "deposit", "weight"), 1.01, "RANGE"),
            (("items", 0, "deposit", "minPatchRadius"), -1, "RANGE"),
            (("items", 0, "deposit", "maxPatchRadius"), 6, "RANGE"),
            (("items", 0, "deposit", "maxAmount"), 2147483647, "RANGE"),
        ])
        data = load("foundry")
        data["items"][0].update(id="x:item/" + "a" * 153, texture="z" * 96 + ".png", maxStack=2147483647)
        data["items"][0]["deposit"].update(minPatchRadius=0, maxPatchRadius=5, maxAmount=2147483646)
        self.assertEqual(issues(data), [])
        self.check_changes("volcanic", [
            (("biomes", 0, "selectionWeight"), 0, "RANGE"),
            (("biomes", 0, "floorVariants"), [], "SIZE"),
            (("biomes", 0, "floorVariants", 0, "weight"), 0, "RANGE"),
            (("biomes", 0, "resources", 0, "resource"), "base:recipe/iron", "PATTERN"),
        ])

    def test_recipes_support_fluid_only_paths_and_input_and_output_are_required(self):
        data = load("ironworks")
        row = data["recipes"][0]
        row["ingredients"] = []
        self.assert_issue(data, "CHOICE", ("recipes", 0))
        row["fluidIngredients"] = [{"fluid": "base:fluid/water", "amount": 0.001}]
        del row["output"]
        self.assert_issue(data, "CHOICE", ("recipes", 0))
        row["fluidOutputs"] = [{"fluid": "base:fluid/steam", "amount": 1000000}]
        self.assertEqual(issues(data), [])
        row["fluidOutputs"] *= 8
        self.assert_issue(data, "SIZE", ("recipes", 0, "fluidOutputs"))
        self.check_changes("ironworks", [
            (("recipes", 0, "craftTime"), 0.009, "RANGE"), (("recipes", 0, "craftTime"), float("inf"), "RANGE"),
            (("recipes", 0, "building"), "base:item/iron", "PATTERN"),
            (("recipes", 0, "ingredients", 0, "amount"), 5.0, "TYPE"),
            (("recipes", 0, "ingredients", 0, "item"), "base:fluid/water", "PATTERN"),
            (("recipes", 0, "output", "amount"), 0, "RANGE"),
            (("researches", 0, "ingredients", 0, "amount"), 1073741824, "RANGE"),
            (("researches", 0, "unlocks"), [], "SIZE"),
            (("researches", 0, "unlocks", 0), "base:recipe/iron", "PATTERN"),
            (("researches", 0, "cycleDuration"), 61, "RANGE"),
        ])

    def test_fluid_templates_intakes_and_building_fields(self):
        self.check_changes("saltworks", [
            (("fluids", 0, "phase"), "liquid", "ENUM"),
            (("fluids", 0, "source", "template"), "pack:fluid/water", "PATTERN"),
            (("fluids", 0, "source", "minAmount"), 0, "UNKNOWN"),
            (("buildings", 0, "features", "waterIntake", "fluid"), "base:item/stone", "PATTERN"),
            (("buildings", 0, "features", "waterIntake", "cycleSeconds"), 0.001, "RANGE"),
            (("buildings", 1, "requiredResearch"), "base:research/mining", "PATTERN"),
            (("buildings", 1, "materials"), [], "SIZE"), (("buildings", 1, "footprint"), [1], "SIZE"),
            (("buildings", 1, "footprint", 1), 17, "RANGE"), (("buildings", 1, "features"), {}, "EMPTY"),
            (("buildings", 1, "features", "beltTransport"), {}, "UNKNOWN"),
            (("buildings", 1, "features", "crafting", "speed"), False, "TYPE"),
            (("buildings", 1, "features", "crafting", "fluidOutputPerSecond"), 0.0009, "RANGE"),
        ])

    def test_fuel_and_storage_limits(self):
        data = load("foundry")
        station = data["buildings"][0]
        fuels = [{"item": "base:item/coal", "energyPerItem": 1}]
        storage = {"slots": 1, "beltOutput": False, "fuels": fuels}
        station["features"] = {"powerGeneration": {"maximumGeneration": 1, "fuelStorage": storage}}
        self.assertEqual(issues(data), [])
        prefix = ("buildings", 0, "features", "powerGeneration", "fuelStorage")
        storage["fuels"] = fuels * 64
        self.assert_issue(data, "SIZE", prefix + ("fuels",))
        storage["fuels"] = []
        self.assert_issue(data, "SIZE", prefix + ("fuels",))
        storage["beltOutput"] = 1
        self.assert_issue(data, "TYPE", prefix + ("beltOutput",))

    def test_behavior_sequences_and_discriminated_conditions(self):
        prefix = ("buildings", 0, "behavior")
        self.check_changes("automation", [
            (prefix + ("actions",), [], "SIZE"),
            (prefix + ("actions", 0, "radius"), 17, "RANGE"),
            (prefix + ("actions", 1, "items", 1), "base:item/iron", "DUPLICATE"),
            (prefix + ("actions", 1, "items", 1), "base:fluid/water", "PATTERN"),
            (prefix + ("actions", 1, "mode"), "none", "ENUM"),
            (prefix + ("actions", 2, "type"), "produce", "ENUM"),
            (prefix + ("when", 0, "ratio"), 1.01, "RANGE"),
            (prefix + ("when", 0, "type"), [], "TYPE"),
            (prefix + ("when", 1, "type"), "unsupported", "ENUM"),
            (prefix + ("when", 1, "ratio"), 0.5, "UNKNOWN"),
            (("buildings", 0, "features", "itemStorage", "filterEditable"), "true", "TYPE"),
        ])
        data = load("automation")
        behavior = lookup(data, prefix)
        del behavior["actions"][1]
        self.assertEqual(issues(data), [])
        del behavior["when"][1]["type"]
        self.assert_issue(data, "REQUIRED", prefix + ("when", 1, "type"))


if __name__ == "__main__":
    unittest.main()
