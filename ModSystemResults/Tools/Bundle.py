"""Create a direct-install pack and verify an independent extraction under this workspace."""
import hashlib
import json
from pathlib import Path
import re
import sys
import zipfile

home = Path(__file__).resolve().parents[1]
source = home / "Release/sounding"
preview = "--trial" in sys.argv
name = "Sounding-1.1.0.zip"
archive = home / name if not preview else home.parent / "Library/ModSystemValidation/Trial" / name
archive.parent.mkdir(exist_ok=True, parents=True)
target = archive.parent / ("Unpacked" if preview else "Evidence/Unpacked") / "Mods"
files = sorted(source.iterdir())
manifest = json.loads((source / "manifest.json").read_text(encoding="utf8"))
assert manifest["id"] == "sounding" and manifest["version"] == "1.1.0"


def references(value):
    if isinstance(value, list):
        for item in value:
            yield from references(item)
    if isinstance(value, dict):
        for key, child in value.items():
            if key == "texture":
                yield child
            yield from references(child)


def sha(data):
    return hashlib.sha256(data).hexdigest()


art = set(references(manifest))
assert art == {p.name for p in files if p.suffix == ".png"} and len(art) == 56
allowed = art | {"manifest.json", "README.md", "Guide.md", "Handbook.html"}
assert all(p.is_file() and p.name in allowed and not p.is_symlink() for p in files)
if not preview:
    assert allowed == {p.name for p in files}
assert all(re.fullmatch(r"[a-z0-9_]+\.png", p) for p in art)
assert not target.exists() and not archive.exists(), "choose a fresh output or verify the previous evidence first"
with zipfile.ZipFile(archive, "x", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for file in files:
        info = zipfile.ZipInfo("sounding/" + file.name, date_time=(2026, 12, 26, 0, 0, 0))
        info.create_system = 3
        info.external_attr = 0o100644 << 16
        z.writestr(info, file.read_bytes(), compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)
with zipfile.ZipFile(archive) as z:
    assert z.testzip() is None and z.namelist() == ["sounding/" + p.name for p in files]
    target.mkdir(parents=True)
    z.extractall(target)
restored = target / "sounding"
verified = {}
for file in files:
    data = (restored / file.name).read_bytes()
    assert data == file.read_bytes()
    if file.name in art:
        assert data.startswith(b"\x89PNG\r\n\x1a\n")
    verified[file.name] = sha(data)
result = dict(sha256=sha(archive.read_bytes()), size=archive.stat().st_size, entries=len(files), images=len(art),
              relative_manifest="Mods/sounding/manifest.json", verified=verified)
(target.parent / "Archive.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf8")
print(archive, result["sha256"], len(files), "verified")
