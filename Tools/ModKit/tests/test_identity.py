"""조합 지문, 배포판 차이와 잘못된 외부 프로필의 처리."""

import copy
from hashlib import sha256
import json
from pathlib import Path
import unittest
from zipfile import ZipFile

from modkit.identity import compare, profile
from pack_fixtures import SOUNDING


ROOT = Path(__file__).resolve().parents[3]
EXAMPLES = ROOT / "Examples" / "Mods"


def _read(folder):
    data = json.loads((folder / "manifest.json").read_text(encoding="utf-8-sig"))
    images = {path.name: path.read_bytes() for path in folder.glob("*.png")}
    return data, images


def _sample():
    return {
        "format": 1, "id": "shape", "version": "01.0.002",
        "title": "2026-12-26T00:00:00+09:00",
        "description": "a \u2028 b \u2029 c / 한글 궤도 \U0001fab4",
        "fluids": [{
            "id": "shape:fluid/clear", "displayName": "Clear", "phase": "Liquid",
            "maxStack": 7,
            "source": {
                "template": "base:fluid/water", "weight": 1.2e-7,
                "cellFillChance": 0.0, "minPatchRadius": 0, "maxPatchRadius": 4,
            },
        }],
    }


def _single(data, images=None):
    return profile({data["id"]: data}, {data["id"]: images or {}})


def _with_weight(token):
    raw = json.dumps(_sample(), ensure_ascii=False).replace("1.2e-07", token).encode("utf-8-sig")
    return profile({"shape": json.loads(raw)}, {}, raw_manifests={"shape": raw})


class FingerprintTests(unittest.TestCase):
    def test_five_examples_match_newtonsoft_digest_vectors(self):
        # 프로젝트의 Newtonsoft.Json 3.2.2 패키지에서 날짜 변환을 끄고 압축 표기한 결과.
        expected = {
            "automation": "32eea455d162409f233b22bb6bc2fd4dfe9b4404e12ec7b343741b88de4cff82",
            "foundry": "8e48e3198e02bfa1667785ff8833b44714b78bd278764ef3738340f31ba7ce83",
            "ironworks": "08335d8aad82aaf6ea62ed44fdd610c33b8578f3e451c878f26f0ea9fcf0cef6",
            "saltworks": "71e52b7c20e79157434e692d246e95ad8a5fe758f33de9524d8089be006eead1",
            "volcanic": "cb88808f0e08228ae0c43de97681e582d010f3ed71e881e9f0e010a682fffc45",
        }
        packs, images, originals = {}, {}, {}
        for pack in expected:
            data, files = _read(EXAMPLES / pack)
            packs[pack], images[pack] = data, files
            originals[pack] = (EXAMPLES / pack / "manifest.json").read_bytes()
            result = _single(data, files)
            self.assertEqual(expected[pack], result["packs"][pack]["digest"])
            self.assertEqual(17 if pack in ("saltworks", "volcanic") else 16, result["saveSchema"])
        original = profile(packs, images)
        self.assertEqual(original, profile(packs, images, raw_manifests=originals))
        self.assertEqual(original, profile(dict(reversed(packs.items())), images))
        self.assertEqual(23, sum(len(p["keys"]) for p in original["packs"].values()))
        self.assertEqual([], original["warnings"])

    def test_sounding_matches_unity_selection_log_and_detects_one_png(self):
        with ZipFile(SOUNDING) as pack:
            raw = {"sounding": pack.read("sounding/manifest.json")}
            images = {Path(name).name: pack.read(name) for name in pack.namelist() if name.endswith(".png")}
        data = json.loads(raw["sounding"])
        baseline = _single(data, images)
        self.assertEqual(baseline, profile({"sounding": data}, {"sounding": images}, raw_manifests=raw))
        self.assertEqual([], baseline["warnings"])
        record = baseline["packs"]["sounding"]
        self.assertEqual(52, len(record["images"]))
        self.assertEqual(93, len(record["keys"]))
        self.assertEqual(17, baseline["saveSchema"])
        self.assertEqual("07262c060f24cf625ac763c6e6bce8b0183f13b263d56275a9b091491552aef1", record["digest"])
        changed = _single(data, {**images, "beacon.png": images["probe.png"]})
        result = compare(baseline, changed)
        self.assertEqual("different", result["status"])
        self.assertEqual([("PNG", "beacon.png")], [(c["code"], c["path"]) for c in result["changes"]])

    def test_newtonsoft_date_unicode_and_exponent_escaping(self):
        result = _single(_sample())
        record = result["packs"]["shape"]
        self.assertEqual("77bee64127f6496f6cc7520b3827c24596a295fcc45f42e4c67546822d175fd6", record["digest"])
        self.assertEqual(record["manifestDigest"], record["digest"])
        self.assertEqual([], result["warnings"])

    def test_raw_precision_cannot_collapse_into_apparently_identical_half(self):
        # 로컬 Newtonsoft.Json의 압축 결과는 각각 0.5와 0.49999999999999994다.
        token = "0.4999999999999999723"
        self.assertEqual(0.5, float(token))
        half = _with_weight("0.5")
        borderline = json.loads(json.dumps(_with_weight(token), sort_keys=True))
        self.assertIn(token, borderline["packs"]["shape"]["manifest"])
        self.assertNotEqual(half["combinationDigest"], borderline["combinationDigest"])
        self.assertEqual("uncertain", compare(borderline, borderline)["status"])
        for left, right in ((half, borderline), (borderline, half)):
            result = compare(left, right)
            self.assertEqual("uncertain", result["status"])
            self.assertEqual("NUMERIC_LITERAL", result["changes"][0]["code"])
            self.assertEqual("manifest.json/fluids/0/source/weight", result["changes"][0]["path"])
            self.assertIn(token, result["changes"][0]["message"])
        row = borderline["packs"]["shape"]
        row["manifest"] = row["manifest"].replace(token, "0.4999999999999999724")
        self.assertEqual("invalid", compare(half, borderline)["status"])

    def test_equivalent_decimal_and_exponent_spelling_without_precision_loss(self):
        baseline = _with_weight("0.5")
        for token in ("0.50000000000000000000000", "5e-1", "5000.00e-4"):
            with self.subTest(token=token):
                self.assertEqual(baseline, _with_weight(token))
        tiny = _with_weight("1e-999999999")
        self.assertEqual("uncertain", compare(tiny, _with_weight("0.0"))["status"])

    def test_raw_input_must_correspond_to_validated_pack_mapping_and_field_order(self):
        data = _sample()
        wrong_order = json.dumps(data, sort_keys=True).encode()
        for raw in ({}, {"other": b"{}"}, {"shape": wrong_order}, {"shape": b"{}"}, {"shape": b"{"}):
            with self.assertRaises(ValueError):
                profile({"shape": data}, {}, raw_manifests=raw)

    def test_texture_order_and_repeated_references(self):
        data = _sample()
        data["fluids"][0]["texture"] = "shared.png"
        data["items"] = [{"id": "shape:item/ore", "texture": "ore.png"}]
        data["buildings"] = [{"id": "shape:building/press", "texture": "shared.png"}]
        data["biomes"] = [{"id": "shape:biome/dust", "floorVariants": [
            {"texture": "tile.png", "weight": 3}, {"texture": "shared.png", "weight": 1},
        ]}]
        files = {"shared.png": b"A", "tile.png": b"B", "ore.png": b"C", "extra.png": b"D"}
        record = _single(data, files)["packs"]["shape"]
        sequence = (b"C", b"A", b"A", b"B", b"A")
        compact = record["manifest"].replace("e-07", "E-07").replace("\u2028", "\\u2028").replace("\u2029", "\\u2029")
        expected = compact + "".join("\n" + sha256(image).hexdigest() for image in sequence)
        self.assertEqual(sha256(expected.encode()).hexdigest(), record["digest"])
        self.assertEqual(3, len(record["images"]))
        files["extra.png"] = b"unused"
        self.assertEqual(record, _single(data, files)["packs"]["shape"])
        del files["shared.png"]
        with self.assertRaisesRegex(ValueError, "shared[.]png"):
            _single(data, files)

    def test_profile_is_a_snapshot_and_independent_of_outer_json_key_order(self):
        data = _sample()
        original = _single(data)
        external = json.loads(json.dumps(original, sort_keys=True, indent=1))
        data["version"] = "1.2.3"
        self.assertEqual("same", compare(original, external)["status"])
        self.assertEqual("01.0.002", original["packs"]["shape"]["version"])
        self.assertEqual("different", compare(original, _single(data))["status"])

    def test_base_combination_and_pack_presence(self):
        base = profile({}, {})
        self.assertEqual(15, base["saveSchema"])
        self.assertEqual("same", compare(base, base)["status"])
        full = _single(_sample())
        self.assertEqual("PACK_MISSING", compare(full, base)["changes"][0]["code"])
        self.assertEqual("PACK_ADDED", compare(base, full)["changes"][0]["code"])

    def test_missing_profile_entry_is_not_treated_as_a_real_pack_change(self):
        sample = _sample()
        other = copy.deepcopy(sample)
        other["id"] = "other"
        other["fluids"][0]["id"] = "other:fluid/clear"
        full = profile({"shape": sample, "other": other}, {})
        partial = _single(sample)
        self.assertEqual(full["saveSchema"], partial["saveSchema"])
        self.assertNotEqual(full["combinationDigest"], partial["combinationDigest"])
        self.assertEqual("different", compare(full, partial)["status"])
        del full["packs"]["other"]
        self.assertEqual("invalid", compare(full, partial)["status"])


class DifferenceTests(unittest.TestCase):
    def setUp(self):
        self.data = _sample()
        self.base = _single(self.data)

    def changes(self):
        result = compare(self.base, _single(self.data))
        self.assertEqual("different", result["status"])
        return [(c["code"], c["path"]) for c in result["changes"]]

    def test_version_metadata_and_field_detail(self):
        self.data["version"] = "1.0.2"
        self.data["title"] = "새 이름"
        self.data["fluids"][0]["source"]["cellFillChance"] = 0
        self.assertCountEqual([
            ("VERSION", "manifest.json/version"), ("METADATA", "manifest.json/title"),
            ("FIELD", "manifest.json/fluids/0/source/cellFillChance"),
        ], self.changes())

    def test_metadata_removal_and_new_dependent_pack(self):
        self.data.pop("title")
        self.data["dependencies"] = [{"id": "other", "version": "1.2.3"}]
        self.assertCountEqual([
            ("METADATA", "manifest.json/title"), ("METADATA", "manifest.json/dependencies"),
        ], self.changes())

    def test_same_definition_ids_reordered(self):
        other = {**self.data["fluids"][0], "id": "shape:fluid/washed"}
        self.data["fluids"].append(other)
        self.base = _single(self.data)
        self.data["fluids"].reverse()
        self.assertEqual([("ORDER", "manifest.json/fluids")], self.changes())
        self.data["fluids"][1]["maxStack"] += 1
        self.assertCountEqual([
            ("ORDER", "manifest.json/fluids"), ("FIELD", "manifest.json/fluids/1/maxStack"),
        ], self.changes())

    def test_definition_added_reports_key_without_renumbering_other_diffs(self):
        other = {**self.data["fluids"][0], "id": "shape:fluid/washed"}
        self.data["fluids"].insert(0, other)
        self.assertCountEqual([("KEYS", "manifest.json"), ("FIELD", "manifest.json/fluids/0")], self.changes())

    def test_property_order_is_significant_at_every_level(self):
        self.data["title"] = self.data.pop("title")
        row = self.data["fluids"][0]
        row["phase"] = row.pop("phase")
        self.assertCountEqual([
            ("ORDER", "manifest.json"), ("ORDER", "manifest.json/fluids/0"),
        ], self.changes())

    def test_ambiguous_numbers_are_not_certified_identical(self):
        for number in (0.12345678901234568, -0.0, 1e-320, 0.15063, 0.965835736):
            with self.subTest(number=number):
                self.data["fluids"][0]["source"]["weight"] = number
                ambiguous = _single(self.data)
                self.assertTrue(ambiguous["warnings"])
                self.assertEqual("uncertain", compare(ambiguous, ambiguous)["status"])
                self.assertEqual("different", compare(ambiguous, profile({}, {}))["status"])

    def test_partial_or_inconsistent_external_profiles_are_rejected(self):
        variants = [None, [], {}, "", {"format": {}, "saveSchema": 15}, {"format": "v2"}]
        for key, value in (("digest", "f" * 64), ("keys", []), ("images", {"extra.png": "a" * 64}),
                           ("manifest", "[]"), ("manifest", "{"), ("manifest", "[" * 1100 + "]" * 1100),
                           ("manifest", ""), ("manifest", "a" * 1048577), ("title", {})):
            bad = copy.deepcopy(self.base)
            bad["packs"]["shape"][key] = value
            variants.append(bad)
        for index, bad in enumerate(variants):
            with self.subTest(index=index):
                for left, right in ((bad, self.base), (self.base, bad)):
                    result = compare(left, right)
                    self.assertEqual("invalid", result["status"])
                    self.assertEqual("PROFILE_INVALID", result["changes"][0]["code"])

    def test_many_changes_have_a_bounded_report(self):
        self.data["fluids"] = [dict(self.data["fluids"][0], id=f"shape:fluid/f{i}") for i in range(310)]
        self.base = _single(self.data)
        for row in self.data["fluids"]:
            row["maxStack"] += 1
        result = compare(self.base, _single(self.data))
        self.assertEqual("different", result["status"])
        self.assertEqual(256, len(result["changes"]))
        self.assertTrue(result["warnings"])

    def test_warning_in_one_pack_does_not_hide_changes_in_another(self):
        other = copy.deepcopy(self.data)
        other["id"] = "zulu"
        other["fluids"][0]["id"] = "zulu:fluid/other"
        self.data["fluids"][0]["source"]["weight"] = 0.15063
        packs = {"shape": self.data, "zulu": other}
        baseline = profile(packs, {})
        self.assertEqual("uncertain", compare(baseline, baseline)["status"])
        other["title"] = "조사 기록"
        result = compare(baseline, profile(packs, {}))
        self.assertEqual("different", result["status"])
        self.assertEqual("zulu", result["changes"][0]["pack"])
        self.assertEqual("METADATA", result["changes"][0]["code"])

    def test_warning_does_not_mask_independent_changes_in_the_same_pack(self):
        self.data["fluids"][0]["source"]["weight"] = 0.15063
        baseline = _single(self.data)
        for change in ("title", "integer", "float", "order"):
            with self.subTest(change=change):
                copy_data = copy.deepcopy(self.data)
                if change == "title":
                    copy_data["title"] = "관측망"
                elif change == "integer":
                    copy_data["fluids"][0]["maxStack"] = 4
                elif change == "float":
                    copy_data["fluids"][0]["source"]["cellFillChance"] = 0.5
                else:
                    copy_data["title"] = copy_data.pop("title")
                self.assertEqual("different", compare(baseline, _single(copy_data))["status"])

    def test_version_difference_after_many_ambiguous_changes_still_counts(self):
        other = copy.deepcopy(self.data)
        other["id"] = "zulu"
        other["fluids"][0]["id"] = "zulu:fluid/other"
        row = self.data["fluids"][0]
        self.data["fluids"] = [dict(row, id=f"shape:fluid/f{i}",
                                     source={**row["source"], "weight": 0.15063}) for i in range(257)]
        packs = {"shape": self.data, "zulu": other}
        baseline = profile(packs, {})
        for row in self.data["fluids"]:
            row["source"]["weight"] = 0.39501
        self.assertEqual("uncertain", compare(baseline, profile(packs, {}))["status"])
        other["version"] = "2.0.0"
        result = compare(baseline, profile(packs, {}))
        self.assertEqual("different", result["status"])
        self.assertEqual(256, len(result["changes"]))
        self.assertEqual("VERSION", result["changes"][0]["code"])
        self.assertTrue(any("256" in warning for warning in result["warnings"]))
        for row in self.data["fluids"]:
            row["source"]["weight"] = 0.15063
            row["displayName"] = "투명 액체"
        result = compare(baseline, profile(packs, {}))
        self.assertEqual("different", result["status"])
        self.assertEqual(256, len(result["changes"]))
        self.assertEqual("VERSION", result["changes"][0]["code"])


if __name__ == "__main__":
    unittest.main()
