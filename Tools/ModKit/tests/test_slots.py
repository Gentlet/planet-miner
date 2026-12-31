"""Independent byte fixtures for the portable inspector. No user data or running game required."""
from contextlib import redirect_stdout, redirect_stderr
from hashlib import sha256
from io import StringIO
from pathlib import Path
from struct import pack
from unittest.mock import patch
import gzip
import json
import tempfile
import unittest

import SlotList
from modkit.exports import encode
from modkit.identity import profile
from modkit.slot_gui import Window, tk
from modkit.slot_report import inspect, summary


ROOT = Path(__file__).resolve().parents[3]


def manifest(name="line", token="0.25", png=b"a"):
    raw = ('{"format":1,"id":"NAME","version":"1.2.3","items":'
           '[{"id":"NAME:item/wire","displayName":"Wire","texture":"ore.png","maxStack":8}],'
           '"weight":TOKEN}').replace("NAME", name).replace("TOKEN", token).encode()
    return profile({name: json.loads(raw)}, {name: {"ore.png": png}}, raw_manifests={name: raw})


def text(value, short=False):
    raw = value.encode("ascii")
    return pack("<B" if short else "<i", len(raw)) + raw


def section(index, body):
    return pack("<Bi", index, len(body)) + body


def wrapper(raw):
    header = pack("<4sHq", b"PMGZ", 2, len(raw))
    return header + sha256(header + raw).digest() + raw


def save(value=None, *, files=True, schema=None, extra_key=None, transform=None, outer=None, generator=1):
    rows = value["packs"] if value else {}
    indices = bytearray([len(rows)])
    records = bytearray(pack("<i", len(rows)))
    keys = []
    for name, row in rows.items():
        indices += text(name, True) + text(row["version"], True)
        indices += (row["digest"] + row["manifestDigest"]).encode()
        indices += pack("<H", len(row["images"]))
        for filename, digest in row["images"].items():
            indices += text(filename, True) + digest.encode()
        records += text(name) + text(row["version"]) + text(row["digest"])
        keys.extend(row["keys"])
    if extra_key:
        keys.append(extra_key)
    records += pack("<i", len(keys)) + b"".join(text(k) for k in keys)
    version = schema or (value["saveSchema"] if rows else 15)
    source = pack("<4sHq", b"PMSV", version, 123) + text("v2-dev-1") + pack("<i", generator)
    if version in (19, 20):
        source += pack("<B", bool(rows))
    if rows:
        source += section(7, records)
    source += b"".join(section(i, b"unparsed world") for i in range(1, 7))
    if version == 18 or version in (19, 20) and any(":goal/" in k for k in keys):
        source += section(8, b"unparsed goals")
    if version in (19, 20):
        source += section(9, b"unparsed completions")
    if version == 20:
        source += section(10, b"unparsed cursors")
    if files and rows:
        source = bytes(indices) + source
    if transform:
        source = transform(source)
    data = gzip.compress(source)
    header = pack("<4sHq", b"PMGZ", outer or (2 if files and rows else 1), len(data))
    return header + sha256(header + data).digest() + data


class SlotInventoryTests(unittest.TestCase):
    def setUp(self):
        folder = ROOT / "Library/ModSystemValidation/SlotTemp"
        folder.mkdir(parents=True, exist_ok=True)
        scratch = tempfile.TemporaryDirectory(dir=folder)
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.slot = self.root / "copy.sav"
        self.other = self.root / "second.sav"
        self.profile = self.root / "profile.json"
        self.output = self.root / "list.json"
        self.record = manifest()
        self.original = save(self.record)
        self.slot.write_bytes(self.original)
        self.profile.write_bytes(encode(self.record))

    def cli(self, *args):
        with redirect_stdout(StringIO()), redirect_stderr(StringIO()):
            return SlotList.main([str(self.slot), *map(str, args)])

    def test_basic_pack_summary_does_not_leak_the_path_or_world(self):
        self.assertEqual(0, self.cli("--against", self.profile, "--json", self.output))
        result = json.loads(self.output.read_bytes())
        self.assertEqual("same", result["comparison"]["status"])
        self.assertEqual(["line"], result["comparison"]["fileIndexCompared"])
        self.assertEqual(16, result["saveSchema"])
        self.assertFalse(result["worldValidated"])
        data = str(result)
        for excluded in ("unparsed", "Wire", str(self.root), "copy.sav"):
            self.assertNotIn(excluded, data)
        self.assertEqual(self.original, self.slot.read_bytes())

    def test_base_profile_and_pack_order(self):
        self.other.write_bytes(save())
        empty = inspect(self.other)
        self.assertFalse(empty["packs"])
        self.assertEqual(15, empty["saveSchema"])
        self.assertIn("기본 게임", summary(empty))
        self.assertEqual(3, self.cli("--against", self.other))
        reverse = inspect(self.other, self.slot)["comparison"]
        self.assertEqual(["SCHEMA", "EXTRA"], [c["code"] for c in reverse["changes"]])
        self.record["packs"].update(manifest("rail")["packs"])
        self.other.write_bytes(save(self.record))
        comparison = inspect(self.other, self.slot)["comparison"]
        self.assertEqual("rail", comparison["changes"][0]["pack"])
        self.assertEqual("MISSING", comparison["changes"][0]["code"])

    def test_legacy_and_current_compare_only_the_recorded_fields(self):
        self.other.write_bytes(save(self.record, files=False))
        result = inspect(self.other, self.slot)
        self.assertNotIn("images", result["packs"]["line"])
        self.assertEqual("same", result["comparison"]["status"])
        self.assertEqual([], result["comparison"]["fileIndexCompared"])
        self.assertIn("파일별 지문 없음", summary(result))

    def test_image_change_at_same_version_names_the_file(self):
        changed = manifest(png=b"b")
        self.profile.write_bytes(encode(changed))
        self.assertEqual(3, self.cli("--against", self.profile, "--json", self.output))
        delta = json.loads(self.output.read_bytes())["comparison"]
        self.assertEqual(["digest", "ore.png"], [c["field"] for c in delta["changes"]])

    def test_numeric_precision_never_affirms_a_match(self):
        changed = manifest(token="0.4999999999999999723")
        self.profile.write_bytes(encode(changed))
        self.assertEqual(4, self.cli("--against", self.profile))
        self.slot.write_bytes(save(changed))
        self.assertEqual(4, self.cli("--against", self.profile))
        self.profile.write_bytes(encode(manifest(token="0.4999999999999999723", png=b"b")))
        self.assertEqual(3, self.cli("--against", self.profile))

    def test_missing_and_inconsistent_profile_rejected(self):
        self.record["packs"]["line"]["digest"] = "1" * 64
        for content in (b"{}", b'{"x":1,"x":1}', encode(self.record), b"\xff\xff"):
            with self.subTest(content=content[:8]):
                self.profile.write_bytes(content)
                self.assertEqual(1, self.cli("--against", self.profile, "--json", self.output))
                self.assertFalse(self.output.exists())
        self.assertEqual(1, self.cli("--against", self.root / "absent.json"))

    def test_unsupported_schema_keys_version_and_tables_rejected(self):
        for args in ({"schema": 14}, {"schema": 21}, {"schema": 15}, {"schema": 17},
                     {"schema": 18, "files": False, "extra_key": "line:goal/finish"},
                     {"schema": 19, "files": False, "extra_key": "line:goal/finish"},
                     {"outer": 3}, {"extra_key": "line:building/Bad"},
                     {"extra_key": "line:item/wire"}, {"extra_key": "missing:item/a"}):
            with self.subTest(args=args):
                self.other.write_bytes(save(self.record, **args))
                with self.assertRaises(ValueError):
                    inspect(self.other)
        for schema, key in ((17, "line:biome/dune"), (18, "line:goal/finish")):
            self.other.write_bytes(save(self.record, schema=schema, extra_key=key))
            self.assertEqual(schema, inspect(self.other)["saveSchema"])

    def test_pending_completion_schema_keeps_the_same_pack_requirements(self):
        self.other.write_bytes(save(schema=19))
        empty = inspect(self.other)
        self.assertEqual(19, empty["saveSchema"])
        self.assertFalse(empty["packs"])
        self.other.write_bytes(save(self.record, schema=19))
        self.assertEqual("same", inspect(self.other, self.slot)["comparison"]["status"])
        self.assertEqual("same", inspect(self.slot, self.other)["comparison"]["status"])
        self.slot.write_bytes(save(self.record, schema=18, extra_key="line:goal/finish"))
        self.other.write_bytes(save(self.record, schema=19, extra_key="line:goal/finish"))
        self.assertEqual("same", inspect(self.other, self.slot)["comparison"]["status"])
        broken = save(schema=19, transform=lambda b: b.replace(pack("<i", 1) + b"\x00", pack("<i", 1) + b"\x02", 1))
        self.other.write_bytes(broken)
        with self.assertRaises(ValueError):
            inspect(self.other)

    def test_output_cursor_schema_needs_both_extension_sections_and_keeps_pack_identity(self):
        self.other.write_bytes(save(schema=20, generator=2))
        self.assertEqual(2, inspect(self.other)["generator"])
        self.other.write_bytes(save(schema=20, generator=3))
        with self.assertRaises(ValueError):
            inspect(self.other)
        self.other.write_bytes(save(schema=20))
        self.assertFalse(inspect(self.other)["packs"])
        for key in (None, "line:goal/finish"):
            self.slot.write_bytes(save(self.record, schema=19, extra_key=key))
            self.other.write_bytes(save(self.record, schema=20, extra_key=key))
            self.assertEqual("same", inspect(self.other, self.slot)["comparison"]["status"])
        for missing in (section(9, b"unparsed completions"), section(10, b"unparsed cursors")):
            self.other.write_bytes(save(schema=20, transform=lambda body: body.replace(missing, b"")))
            with self.assertRaises(ValueError):
                inspect(self.other)

    def test_oversize_length_mismatch_duplicate_and_trailing_data_rejected(self):
        rows = [lambda b: b[:-1], lambda b: b + b"x",
                lambda b: b.replace(b"v2-dev-1", b"v2-dev-2"),
                lambda b: b.replace(b"line", b"rail", 1),
                lambda b: b.replace(b"ore.png", b"../.png"),
                lambda b: b.replace(b"\x01\x00\x07ore", b"\x01\x08\x07ore"),
                lambda b: b.replace(b"\x04\x00\x00\x00line", b"\xff\xff\xff\x7fline"),
                lambda b: b.replace(b"\x01\x0e\x00\x00\x00unparsed", b"\x01\xff\xff\xff\x7funparsed"),
                lambda b: b.replace(b"\x01\x0e\x00\x00\x00unparsed", b"\x02\x0e\x00\x00\x00unparsed")]
        for i, change in enumerate(rows):
            with self.subTest(case=i):
                self.other.write_bytes(save(self.record, transform=change))
                with self.assertRaises(ValueError):
                    inspect(self.other)

    def test_container_checksum_length_and_crc_rejected(self):
        inner = self.original[46:]
        for content in (self.original[:15], self.original[:-1], self.original + b"junk",
                        self.original[:14] + bytes(32) + inner, wrapper(inner[:-1]),
                        wrapper(inner[:-8] + bytes(8)), wrapper(b"x" * 40)):
            with self.subTest(length=len(content)):
                self.other.write_bytes(content)
                with self.assertRaises(ValueError):
                    inspect(self.other)
        with patch("modkit.slot_report.FILE_LIMIT", len(self.original) - 1):
            self.assertEqual(1, self.cli())

    def test_large_compressed_input_is_read_in_bounded_chunks(self):
        # An uncompressed gzip member crosses 64 MiB without holding the section in RAM.
        block = bytes(65536)
        blocks = 1025
        with self.other.open("w+b") as f:
            f.write(bytes(46))
            with gzip.GzipFile(fileobj=f, mode="wb", compresslevel=0, mtime=0) as data:
                data.write(pack("<4sHq", b"PMSV", 15, 123) + text("v2-dev-1") + pack("<i", 1))
                data.write(pack("<Bi", 1, blocks * len(block)))
                for _ in range(blocks):
                    data.write(block)
                for index in range(2, 7):
                    data.write(section(index, b"frame"))
            size = f.tell() - 46
            self.assertGreater(size, 64 * 1024**2)
            header = pack("<4sHq", b"PMGZ", 1, size)
            checksum = sha256(header)
            f.seek(46)
            while chunk := f.read(len(block)):
                checksum.update(chunk)
            f.seek(0)
            f.write(header + checksum.digest())
        self.assertEqual(15, inspect(self.other)["saveSchema"])

    def test_protected_output_and_input_preserved(self):
        self.output.write_bytes(b"existing")
        for path in (self.output, self.slot, self.root / "manifest.json", self.root / "disabled-mods.json",
                     self.root / "Controls.JSON", self.root / "controls.json",
                     self.root / "Saves" / "info.json", self.root / "Mods" / "info.json"):
            path.parent.mkdir(exist_ok=True)
            self.assertEqual(1, self.cli("--json", path))
        self.assertEqual(self.original, self.slot.read_bytes())
        self.assertEqual(b"existing", self.output.read_bytes())
        self.assertFalse(list((self.root / "Mods").iterdir()))
        self.assertFalse(list((self.root / "Saves").iterdir()))

    def test_window_exports_current_result_only(self):
        root = tk.Tk()
        root.withdraw()
        view = Window(root)
        try:
            view.select(view.slot, self.slot)
            view.select(view.against, self.profile)
            view.submit()
            self.assertEqual("disabled", str(view.export["state"]))
            view.select(view.slot, self.other)
            self.assertEqual(str(self.slot), view.slot.get())

            def finish():
                if view.work is None:
                    root.quit()
                else:
                    root.after(15, finish)

            root.after(15, finish)
            root.after(4000, root.quit)
            root.mainloop()
            self.assertIsNone(view.work)
            self.assertEqual("same", view.result["comparison"]["status"])
            with patch("modkit.slot_gui.filedialog.asksaveasfilename", return_value=str(self.output)):
                with redirect_stdout(StringIO()):
                    view.save()
                self.assertEqual(view.result, json.loads(self.output.read_bytes()))
                view.select(view.against, "")
                self.assertEqual("disabled", str(view.export["state"]))
                self.assertIsNone(view.result)
                view.save()
            self.assertEqual(self.original, self.slot.read_bytes())
        finally:
            view.close()
