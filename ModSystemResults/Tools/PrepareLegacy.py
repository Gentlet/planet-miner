"""Collect *only* six known synthetic Sounding test saves. Never scans user profiles."""
from hashlib import sha256
import json
from pathlib import Path
import re
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[2]
IDS = ("53e55dd2b9ff4d9b91b00b505887b16d", "5f403bdcc48841e5a10f021a429d3535",
       "6b1872bc2b5142c39495ebaa9f641b28", "7b7dd475ead54be39fa595a7a95253fb",
       "a9da549b339d482f8c0bcf24931c2c69", "d62419dfcdf34e048c55e0be405df95b")
PUBLIC = "07262c060f24cf625ac763c6e6bce8b0183f13b263d56275a9b091491552aef1"
DRAFT = "fcc52db70a94c514172193f4c13ac6920a75f258769fcebbfd192d4c1c8c3d85"
TARGET = ROOT / "Library/ModSystemValidation/Legacy"


def check(item):
    if not item.is_relative_to(ROOT):
        raise ValueError(item)
    for path in (item, *item.parents):
        if path.is_symlink() or getattr(path.lstat(), "st_file_attributes", 0) & 1024:
            raise ValueError(f"Link not permitted: {path}")
        if path == ROOT:
            return
    raise ValueError(item)


def read(item):
    check(item)
    return item.read_bytes()


def emit(path, data):
    if path.exists():
        if read(path) != data:
            raise ValueError(f"Input differs: {path}")
    else:
        check(path.parent)
        with path.open("xb") as f:
            f.write(data)


def folder(path):
    check(path.parent)
    path.mkdir(exist_ok=True)
    check(path)
    return path


def process():
    if Path.cwd().resolve() != ROOT:
        raise ValueError("Run from workspace")
    folder(TARGET)
    old_zip = ROOT / "Sounding/Sounding-1.0.0.zip"
    check(old_zip)
    with ZipFile(old_zip) as archive:
        if archive.testzip() is not None:
            raise ValueError(old_zip)
        public = {name.split("/")[1]: archive.read(name) for name in archive.namelist()
                  if re.fullmatch(r"sounding/(manifest\.json|[a-z0-9_]+\.png)", name)}
    versions = {PUBLIC: public}
    data = []
    for identifier in IDS:
        original = ROOT / "Library/SoundingTests" / identifier
        events = read(original / "events.txt").decode("utf-8-sig").splitlines()
        digest = events[1].removeprefix("sounding digest=")
        if events[0] != "UnlocksBuildsProducesEveryRecipeAndRestoresTheCampaign" or digest not in (PUBLIC, DRAFT):
            raise ValueError(original)
        pack = original / "Mods/sounding"
        check(pack)
        runtime = {file.name: read(file) for file in pack.iterdir()
                   if re.fullmatch(r"(manifest\.json|[a-z0-9_]+\.png)", file.name)}
        prev = versions.setdefault(digest, runtime)
        if runtime != prev or len(runtime) != 53:
            raise ValueError(pack)
        save = read(original / "Saves/slot-01.sav")
        if save[:6] != b"PMGZ\x01\x00" or not any("slot schema=17" in event for event in events):
            raise ValueError(identifier)
        version = "release" if digest == PUBLIC else "draft"
        dest = folder(folder(folder(TARGET / version) / "Mods") / "sounding")
        for name, body in prev.items():
            emit(dest / name, body)
        case = folder(TARGET / identifier)
        emit(case / "input.sav", save)
        emit(case / "source.txt", version.encode("ascii"))
        data.append(dict(id=identifier, pack=version, digest=digest, bytes=len(save),
                         sourceSHA256=sha256(save).hexdigest(), original=events[0]))
    emit(ROOT / "ModSystemResults/Evidence/LegacySources.json",
         (json.dumps(data, indent=2, ensure_ascii=False) + "\n").encode("utf8"))
    print("Verified", len(data), "inputs", [d["pack"] for d in data])


if __name__ == "__main__":
    process()
