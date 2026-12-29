"""Compare both releases and the ModKit loader replay with the original Unity observations."""
from hashlib import sha256
from collections import Counter
from pathlib import Path
from io import BytesIO
import json
import subprocess
import sys
import zipfile

from PIL import Image
from BuildPlus import build
from modkit.sources import file_bytes

HERE = Path(__file__).resolve().parents[1]
ROOT = HERE.parent
EVIDENCE = HERE / "Evidence"


def read(path):
    return json.loads((EVIDENCE / path).read_bytes())


def digest(data):
    return sha256(data).hexdigest()


def textures(row):
    if isinstance(row, dict):
        for key, val in row.items():
            if key == "texture":
                yield val
            else:
                yield from textures(val)
    elif isinstance(row, list):
        for val in row:
            yield from textures(val)


def pack():
    release = HERE / "Release/sounding"
    expanded = EVIDENCE / "Unpacked/Mods/sounding"
    original = read("ArchiveIntegrity.json")
    manifest = json.loads((release / "manifest.json").read_bytes())
    refs = Counter(textures(manifest))
    assert len(refs) == 56 and max(refs.values()) == 1
    assert set(refs) == {p.name for p in release.glob("*.png")}
    source = HERE / "Sounding-1.1.0.zip"
    assert digest(source.read_bytes()) == original["pack"]
    with zipfile.ZipFile(source) as z:
        assert z.testzip() is None and len(z.namelist()) == 60
        names = set(z.namelist())
        assert names == {"sounding/" + f.name for f in release.iterdir()}
        assert names == {"sounding/" + f.name for f in expanded.iterdir()}
        assert names == original["files"].keys()
        for name in z.namelist():
            filename = name.split("/")[1]
            data = z.read(name)
            assert digest(data) == original["files"][name]
            assert data == (release / filename).read_bytes() == (expanded / filename).read_bytes()
            if filename in refs:
                with Image.open(BytesIO(data)) as img:
                    img.load()
                    assert img.format == "PNG" and "A" in img.getbands()
                    assert img.getchannel("A").getextrema()[1] > 0
                    assert list(img.size) == original["pngSizes"][name]
    return dict(sha256=original["pack"], files=len(names), decoded=len(refs))


def tools():
    recorded = read("ArchiveIntegrity.json")
    old = HERE / "ModKit-1.1.0.zip"
    assert digest(old.read_bytes()) == recorded["kit"]
    checks = read("ModKit/Slots120/Report.json")
    standard = read("ModKit/Portable120/Report.json")
    assert checks["zip"] == standard["source"] == "ModKit-1.2.0.zip"
    binary = HERE / checks["zip"]
    regenerated, members = build()
    assert regenerated == binary.read_bytes() and len(regenerated) == checks["bytes"] == standard["bytes"]
    assert checks["members"] == {k: digest(raw) for k, raw in members.items()}
    assert digest(binary.read_bytes()) == checks["sha256"] == standard["sha256"]
    assert checks["profileRemoved"] is True and checks["portableUnchanged"] is True
    assert checks["verified"] == standard["files"] == 40
    assert checks["sourcesUnchanged"] == len(checks["inputs"]) == 19 and len(checks["runs"]) == 34
    lab = ROOT / "Library/ModSystemValidation"
    for item, expected in checks["inputs"].items():
        source = ROOT / item
        assert source.resolve().is_relative_to(lab) and source.suffix == ".sav"
        assert digest(file_bytes(source, 64 * 1024**2)) == expected
    saved = ROOT / standard["sandbox"]
    assert saved.resolve().is_relative_to(lab / "ToolTemp")
    assert file_bytes(saved / "replica.zip", 4 * 1024**2) == regenerated
    assert digest(file_bytes(saved / "Runtime.zip", 64 * 1024**2)) == standard["runtimeArchive"]
    assert len(standard["runs"]) == 18 and checks["reproduced"] and standard["reproduced"]
    assert len(checks["guideRuns"]) == 13 and sum(r["root"] for r in checks["guideRuns"]) == 2
    assert all(r["actual"] == r["expected"] for r in checks["guideRuns"])
    assert all(r["actual"] == r["expected"] for r in checks["runs"])
    assert all(r["code"] == r["expected"] for r in standard["runs"])
    with zipfile.ZipFile(old) as baseline, zipfile.ZipFile(binary) as current:
        assert not baseline.testzip() and not current.testzip()
        assert len(baseline.namelist()) == 34 and len(current.namelist()) == 40
        assert set(current.namelist()) == {"ModKit/" + name for name in checks["members"]}
        for name, h in recorded["kitFiles"].items():
            assert h == digest(baseline.read("ModKit/" + name))
        for name, h in checks["members"].items():
            data = current.read("ModKit/" + name)
            assert h == digest(data)
            if name == "Checksums.sha256":
                continue
            folder = ROOT / "Tools/ModKit"
            if name.startswith("Config/"):
                folder = ROOT / "Assets/Resources"
            if name.startswith(("Examples/Mods/automation/", "Examples/Mods/ironworks/")):
                folder = ROOT
            assert data == (folder / name).read_bytes(), name
    return dict(sha256=checks["sha256"], members=checks["verified"], links=len(checks["links"]),
                guideExamples=len(checks["guideRuns"]), checkedSaveCopies=len(checks["inputs"]),
                previous=recorded["kit"], extractedCommands=[len(standard["runs"]), len(checks["runs"])])


def tile():
    browser = read("TileStudio/Report.json")
    assert digest((ROOT / browser["tool"]).read_bytes()) == browser["toolSha256"]
    assert browser["offline"] and not browser["unexpected"] and not browser["errors"]
    decoded = read("TileStudioUnity.json")
    assert decoded["project"] == str(ROOT) and decoded["unity"] == "6000.6.8f1"
    rows = decoded["results"]
    assert {row["file"] for row in rows} == set(read("ModKit/Slots120/Report.json")["recompressed"][1:])
    assert len(rows) == 4
    for row in rows:
        filename = row["file"]
        assert row["different"] == 0 and row["pixels"] == 1024 * 1024
        assert row["browser"] == digest((EVIDENCE / "TileStudio/Exports" / filename).read_bytes())
        assert row["release"] == digest((HERE / "Release/sounding" / filename).read_bytes())
        assert row["browser"] != row["release"]
    return dict(tool=browser["toolSha256"], pngs=len(rows), pixels=sum(r["pixels"] for r in rows),
                mismatchingPixels=sum(r["different"] for r in rows), differentFiles=len(rows))


def replay():
    lab = ROOT / "Library/ModSystemValidation/ToolTemp/LoaderCases"
    observed = EVIDENCE / "LoaderMatrixB14"
    names = ("observations.json", "comparison.json", "cases.json", "tables.json")
    for name in names:
        assert (lab / name).read_bytes() == (observed / name).read_bytes()
    script = ROOT / "Tools/ModKit/tests/unity_cases.py"
    proc = subprocess.run([sys.executable, "-E", "-s", "-B", "-X", "utf8", str(script), "compare"],
                          capture_output=True, check=True, encoding="utf8", cwd=ROOT)
    results = {}
    for name in names:
        data = (lab / name).read_bytes()
        assert data == (observed / name).read_bytes()
        results[name] = digest(data)
    return {"command": "unity_cases.py compare", "newUnityRun": False, "verified": results,
            "output": proc.stdout.splitlines()}


if __name__ == "__main__":
    if not __debug__ or Path.cwd().resolve() != ROOT:
        raise RuntimeError("Use the project root and enable assertions.")
    result = dict(pack=pack(), kit=tools(), tiles=tile(), pythonAgainstArchivedUnity=replay())
    print(result["pack"], result["kit"], result["tiles"])
    print(result["pythonAgainstArchivedUnity"]["output"])
    target = EVIDENCE / "FinalDistribution.json"
    raw = (json.dumps(result, ensure_ascii=False, indent=2) + "\n").encode()
    if target.exists():
        assert target.read_bytes() == raw, "Earlier distribution evidence differs."
    else:
        with target.open("xb") as out:
            out.write(raw)
