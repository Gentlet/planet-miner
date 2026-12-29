"""Verify the portable source list before building a new ModKit 1.2.0 archive."""
from hashlib import sha256
from pathlib import Path
import sys
import zipfile

HERE = Path(__file__).resolve().parents[1]
ROOT = HERE.parent
KIT = ROOT / "Tools/ModKit"
sys.path.insert(0, str(KIT))
import release


def build():
    members = release.contents()
    with zipfile.ZipFile(HERE / "ModKit-1.1.0.zip") as previous:
        baseline = {name.removeprefix("ModKit/") for name in previous.namelist()}
        additions = {"SlotList.py", "SlotList.pyw", "modkit/slot_report.py", "modkit/slot_gui.py",
                     "StartHere.md", "TileStudio.html"}
        if baseline | additions != members.keys() or additions & baseline:
            raise ValueError("Missing original entry or unexpected additions.")
        for name in baseline:
            if name.startswith(("Examples/", "Config/")) or name == "manifest.schema.json":
                if previous.read("ModKit/" + name) != members[name]:
                    raise ValueError(f"Unexpected change to reference data: {name}")
    return release.archive(members), members


if __name__ == "__main__":
    if Path.cwd().resolve() != ROOT:
        raise RuntimeError("Run at the project root.")
    data, files = build()
    dest = HERE / "ModKit-1.2.0.zip"
    if dest.exists():
        if dest.read_bytes() != data:
            raise FileExistsError(dest)
    else:
        with dest.open("xb") as stream:
            stream.write(data)
    print(dest.name, len(files), len(data), sha256(data).hexdigest())
