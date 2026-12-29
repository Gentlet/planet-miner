"""Package this specific ModKit checkout, without the game, tests or local reports."""
import argparse
from hashlib import sha256
import io
from pathlib import Path
import zipfile

from modkit.catalog import TABLES
from modkit.cli import save_new
from modkit.sources import file_bytes

TOOL = Path(__file__).resolve().parent
ROOT = TOOL.parents[1]
CONFIG = ROOT / "Assets/Resources/Config"
FILES = ("__main__.py", "ModKit.pyw", "manifest.schema.json", "README.md", "SlotList.py", "SlotList.pyw",
         "TileStudio.html", "StartHere.md")
MODULES = ("__init__.py", "analysis.py", "catalog.py", "cli.py", "diagnostics.py", "exports.py", "gui.py",
           "identity.py", "progression.py", "report.py", "rules.py", "schema.py", "sources.py",
           "slot_report.py", "slot_gui.py", "textures.py", "view.css", "view.html", "view.js")


def contents():
    paths = {name: TOOL/name for name in FILES}
    paths.update({"modkit/"+name: TOOL/"modkit"/name for name in MODULES})
    paths.update({"Config/"+k+".json": CONFIG/(k+".json") for k in TABLES})
    for name in ("ironworks", "automation"):
        path = "Examples/Mods/"+name+"/manifest.json"
        paths[path] = ROOT/path
    example = "Examples/Mods/condensate/manifest.json"
    paths[example] = TOOL/example
    members = {name:file_bytes(path, 4 * 1024**2) for name,path in paths.items()}
    checks = "".join(f"{sha256(members[name]).hexdigest()}  {name}\n" for name in sorted(members))
    members["Checksums.sha256"] = checks.encode("utf-8")
    return members


def archive(members):
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w") as result:
        for name in sorted(members):
            info = zipfile.ZipInfo("ModKit/"+name)
            info.create_system = 3
            info.external_attr = 0o100644 << 16
            result.writestr(info, members[name], compress_type=zipfile.ZIP_DEFLATED)
    verify(buffer.getvalue(), members)
    return buffer.getvalue()


def verify(raw, members):
    with zipfile.ZipFile(io.BytesIO(raw)) as z:
        if z.namelist() != ["ModKit/"+name for name in sorted(members)] or z.testzip() is not None:
            raise ValueError("The portable ZIP has unexpected members or CRC errors.")
        for name,data in members.items():
            if z.read("ModKit/"+name) != data:
                raise ValueError(f"Byte difference in {name}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Create a new portable ModKit ZIP and compare its contents.")
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    payload = contents()
    raw = archive(payload)
    save_new(args.output, raw, ".zip")
    verify(file_bytes(args.output, 16 * 1024**2), payload)
    print(f"{len(payload)} files / {len(raw)} bytes / SHA256 {sha256(raw).hexdigest()}")
