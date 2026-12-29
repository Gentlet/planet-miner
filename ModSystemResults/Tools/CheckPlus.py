"""Exercise an extracted ModKit Plus against explicitly named session B fixtures."""
import base64
from hashlib import sha256
import json
import os
import re
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

from BuildPlus import HERE, ROOT, build
from modkit.sources import file_bytes, check_path


LAB = ROOT / "Library/ModSystemValidation"
ARCHIVE = HERE / "ModKit-1.2.0.zip"
EVIDENCE = HERE / "Evidence"
CURRENT = "5bbfc0f6cced4dea6b1facd6dd8f46a0a64b996ef58dd98368b4e0933c5c8a0b"


def read(path):
    return json.loads(path.read_bytes())


def hashfile(path):
    return sha256(file_bytes(path, 64 * 1024**2)).hexdigest()


def legacy_files():
    originals = {entry["id"]: entry for entry in read(EVIDENCE / "LegacySources.json")}
    results = read(EVIDENCE / "Legacy14RoundTrips.json")
    assert len(results) == len(originals) == 6
    for entry in results:
        tag, run = entry["id"], entry["run"]
        assert all(re.fullmatch(r"[0-9a-f]{32}", key) for key in (tag, run))
        folder = LAB / "Legacy" / tag
        source = folder / "input.sav"
        newer = folder / run / "Saves/slot-02.sav"
        assert hashfile(source) == originals[tag]["sourceSHA256"]
        for path, key in ((source, "Identity"), (newer, "updated")):
            raw = file_bytes(path, 65536)
            assert base64.b64encode(raw[14:46]).decode("ascii") == entry[key]
        yield source, newer, entry


def check(label):
    assert __debug__ and Path.cwd().resolve() == ROOT and re.fullmatch(r"[A-Za-z0-9_-]+", label)
    out = EVIDENCE / "ModKit" / label
    check_path(out.parent, directory=True)
    assert not out.exists() and not out.is_symlink()
    raw, members = build()
    assert ARCHIVE.read_bytes() == raw
    stats = {"zip": ARCHIVE.name, "sha256": sha256(raw).hexdigest(), "bytes": len(raw), "reproduced": True,
             "members": {name: sha256(body).hexdigest() for name, body in members.items()}, "runs": [], "inputs": {}}
    check_path(LAB / "ToolTemp", directory=True)
    with tempfile.TemporaryDirectory(prefix="plus-", dir=LAB / "ToolTemp") as temp:
        scratch = Path(temp)
        assert scratch.resolve().is_relative_to(LAB)
        with zipfile.ZipFile(ARCHIVE) as z:
            assert z.testzip() is None and sorted(z.namelist()) == sorted("ModKit/" + key for key in members)
            assert all((scratch / name).resolve().is_relative_to(scratch / "ModKit") for name in z.namelist())
            z.extractall(scratch)
        kit = scratch / "ModKit"
        for name, expected in stats["members"].items():
            assert hashfile(kit / name) == expected
        listing = (kit / "Checksums.sha256").read_text(encoding="ascii").splitlines()
        assert len(listing) == len(members) - 1
        for line in listing:
            digest, name = line.split("  ", 1)
            assert stats["members"][name] == digest
        stats["verified"] = len(members)
        links = []
        for doc in ("StartHere.md", "README.md"):
            for target in re.findall(r"\[[^\]]*\]\(([^)\n]+)\)", (kit / doc).read_text(encoding="utf8")):
                if target.startswith(("https://", "http://")):
                    continue
                path = (kit / target.split("#", 1)[0]).resolve()
                assert path.is_relative_to(kit) and path.exists(), target
                links.append([doc, target])
        stats["links"] = links
        stats["guideRuns"] = []
        env = {**os.environ, "TMP": temp, "TEMP": temp, "TMPDIR": temp}
        env.pop("PYTHONPATH", None)

        def run(script, *args, expect=0):
            cmd = [script, *map(str, args)]
            # Python caches a directory's __main__ before it runs. Exercise SlotList directly without -B.
            flags = ["-B"] if script == "ModKit" else []
            proc = subprocess.run([sys.executable, "-E", "-s", *flags, "-X", "utf8", *cmd],
                                  cwd=scratch, capture_output=True, env=env, timeout=60)
            stats["runs"].append({"arguments": [arg.replace(str(ROOT), "<workspace>") for arg in cmd],
                                  "interpreter": ["-E", "-s", *flags, "-X", "utf8"],
                                  "expected": expect, "actual": proc.returncode})
            assert proc.returncode == expect, (script, proc.returncode, proc.stderr.decode()[:300],
                                                proc.stdout.decode()[:240])

        def compare(tag, path, against, expect=0):
            assert path.resolve().is_relative_to(LAB)
            for item in [path, against]:
                if isinstance(item, Path):
                    assert item.resolve().is_relative_to(LAB)
                    stats["inputs"][item.relative_to(ROOT).as_posix()] = hashfile(item)
            run("ModKit/SlotList.py", path, "--against", against, "--json", tag + ".json", expect=expect)
            result = read(scratch / (tag + ".json"))
            status = result["comparison"]["status"]
            assert status == {0: "same", 3: "different"}[expect] and result["worldValidated"] is False
            stats["runs"][-1].update(schema=result["saveSchema"], container=result["container"], status=status)
            return result

        run("ModKit", "check", "--base-only", "--profile", "base.json")
        run("ModKit", "check", HERE / "Sounding-1.1.0.zip", "--profile", "current.json")
        run("ModKit", "check", ROOT / "Sounding/Sounding-1.0.0.zip", "--profile", "old.json")
        logs = {}
        for label, slots in (("Play10", (1, 2, 3)), ("Player7", (1, 2, 3)), ("Player7Control", (2,))):
            for n in slots:
                label_id = f"{label}-{n}"
                folder = LAB / ("History-" + label) / "Saves"
                source = folder / f"slot-{n:02d}.sav"
                item = compare(label_id, source, "base.json" if n == 2 else "current.json")
                if n == 2:
                    assert not item["packs"] and item["saveSchema"] == 15
                else:
                    pack = item["packs"]["sounding"]
                    assert len(pack["keys"]) == 100 and len(pack["images"]) == 56
                    assert item["saveSchema"] == 18 and pack["digest"] == CURRENT
                logs[label_id] = item
        assert logs["Player7-3"] == logs["Play10-1"] == logs["Play10-3"] == logs["Player7-1"]
        assert logs["Player7Control-2"] == logs["Play10-2"] == logs["Player7-2"]
        for i, (source, newer, entry) in enumerate(legacy_files()):
            older = compare(f"old-{i}", source, "old.json", 0 if entry["type"] == "release" else 3)
            pack = older["packs"]["sounding"]
            assert "images" not in pack and older["container"] == 1 and older["saveSchema"] == 17
            assert pack["digest"] == entry["Digest"] and len(pack["keys"]) == 93
            against = compare(f"pair-{i}", newer, source)
            assert against["container"] == 2 and not against["comparison"]["fileIndexCompared"]
            assert len(against["packs"]["sounding"]["images"]) == 52
            difference = compare(f"new-{i}", source, "current.json", 3)
            assert {"SCHEMA", "VERSION", "KEY"} <= {c["code"] for c in difference["comparison"]["changes"]}
        original = LAB / "History-Player7/Saves/slot-03.sav"
        run("ModKit/SlotList.py", original, "--json", "Player7-3.json", expect=1)
        assert logs["Player7-3"] == read(scratch / "Player7-3.json")
        assert len(stats["inputs"]) == 19
        assert all(hashfile(ROOT / p) == h for p, h in stats["inputs"].items())
        for name in ("controls.json", "disabled-mods.json", "manifest.json"):
            run("ModKit/SlotList.py", original, "--json", name, expect=1)
            assert not (scratch / name).exists()
        # Keep the release files immutable while checking the direct output of the browser tool.
        variant = scratch / "variant"
        variant.mkdir()
        exports = EVIDENCE / "TileStudio/Exports"
        for item in (HERE / "Release/sounding").iterdir():
            if item.suffix not in {".json", ".png"}:
                continue
            tile = exports / item.name
            source = tile if tile.is_file() else item
            (variant / item.name).write_bytes(file_bytes(source, 4 * 1024**2))
        run("ModKit", "check", "variant", "--profile", "variant.json")
        different = compare("recompressed", original, "variant.json", 3)
        changes = different["comparison"]["changes"]
        assert [c["field"] for c in changes if c["code"] == "PNG"] == sorted(p.name for p in exports.glob("*.png"))
        assert len(changes) == 5 and changes[0]["field"] == "digest"
        stats["recompressed"] = [c["field"] for c in changes]
        # Run only these fixed example commands after comparing them with the documentation.
        # Keep all example outputs within a separate copy of the extracted package.
        demo = scratch / "guide"
        demo.mkdir()
        with zipfile.ZipFile(ARCHIVE) as z:
            z.extractall(demo)
        commands = [
            ("ModKit check ModKit/Examples/Mods/ironworks --html First.html --profile First.json", 0),
            ("ModKit check ModKit/Examples/Mods/condensate --strict --html Line.html --zip Line.zip", 0),
            ("ModKit check --mods ModKit/Examples/Mods --against First.json --json Check.json --profile Next.json --html Next.html", 3),
            ("ModKit diff First.json Next.json --json Change.json", 3),
            ("ModKit check --mods ModKit/Examples/Mods --zip Rods.zip --pack-id ironworks --strict", 0),
            ("ModKit check Rods.zip --against First.json", 0),
            ("ModKit check --mods ModKit/Examples/Mods --snapshot MySet", 0),
            ("ModKit check --mods MySet/Mods --against MySet/Profile.json", 0),
            ("ModKit check --base-only --profile Base.json", 0),
            ("ModKit power 40 36 14 --ratio 0.8 --tick 0.1 --tick 0.0625 --tick 60", 0),
            ("ModKit power 40 100 --fuel-generator 50 --fuel-generator 100 --ratio 1", 0),
            ("Tools/ModKit check Examples/Mods/ironworks", 0),
            ("Tools/ModKit check Examples/Mods/ironworks Examples/Mods/automation Tools/ModKit/Examples/Mods/condensate --strict", 0),
        ]
        text = (kit / "README.md").read_text("utf8")
        section = text.split("## 명령행에서 재현하기", 1)[1].split("## 확장 예제 직접 따라가기", 1)[0]
        assert [s for s in section.splitlines() if s.startswith("python ")] == [
            "python -B -X utf8 " + command for command, _ in commands]
        for command, expected in commands:
            at_root = command.startswith("Tools/")
            proc = subprocess.run([sys.executable, "-B", "-X", "utf8", *command.split()], env=env,
                                  cwd=ROOT if at_root else demo, capture_output=True, timeout=60)
            assert proc.returncode == expected, (command, proc.returncode, proc.stderr.decode()[:420])
            stats["guideRuns"].append({"root": at_root, "command": command, "expected": expected,
                                       "actual": proc.returncode})
        assert set(read(demo / "Next.json")["packs"]) == {"ironworks", "automation", "condensate"}
        assert read(demo / "MySet/Profile.json") == read(demo / "Next.json")
        extracted = {p.relative_to(kit).as_posix(): hashfile(p) for p in kit.rglob("*") if p.is_file()}
        assert extracted == stats["members"], [name for name in sorted(extracted.keys() | members.keys())
                                               if extracted.get(name) != stats["members"].get(name)]
        assert not list(kit.rglob("__pycache__"))
        stats["portableUnchanged"] = True
        stats["sourcesUnchanged"] = len(stats["inputs"])
        out.mkdir()
        (out / "Sample.json").write_bytes((scratch / "Player7-3.json").read_bytes())
        (out / "Changed.json").write_bytes((scratch / "new-0.json").read_bytes())
        (out / "Recompressed.json").write_bytes((scratch / "recompressed.json").read_bytes())
    stats["profileRemoved"] = not scratch.exists()
    (out / "Report.json").write_bytes((json.dumps(stats, ensure_ascii=False, indent=2) + "\n").encode())
    print(stats["verified"], "members", len(stats["runs"]), "commands",
          len(stats["guideRuns"]), "guide examples", len(stats["inputs"]), "saves")


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Checks require assertions.")
    check(sys.argv[1])
