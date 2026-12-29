"""Record the scoped Unity inputs on both sides of a local run. No Unity/OS state changes."""
from datetime import datetime, timezone
from hashlib import sha256
import json
from pathlib import Path
import re
import subprocess
import sys


ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "ModSystemResults" / "Evidence" / "Inputs"


def digest(path):
    return sha256(path.read_bytes()).hexdigest()


def current():
    sources = []
    for folder in ("Assets/Scripts", "Assets/Editor", "Assets/Resources/Config", "Assets/Resources/UI",
                   "Assets/UI Toolkit", "Examples/Mods", "ModSystemResults/Release/sounding"):
        sources.extend(p for p in (ROOT / folder).rglob("*") if p.is_file() and p.suffix.lower() != ".meta")
    sources.extend(ROOT / name for name in (
        "Packages/manifest.json", "Packages/packages-lock.json", "ProjectSettings/ProjectVersion.txt",
        "Assets/Scenes/V2 Test Scene.unity", "Assets/Scenes/V2 Test Scene/sub.unity",
        "Library/ScriptAssemblies/Assembly-CSharp.dll", "Library/ScriptAssemblies/Assembly-CSharp-Editor.dll",
        "ModSystemResults/Sounding-1.1.0.zip", "ModSystemResults/ModKit-1.1.0.zip"))
    for name in ("Assets/SessionBWindows.asset", "Library/ModSystemValidation/Bridge/slot-03.sav",
                 "Library/ModSystemValidation/RejectedBridge-Finite3/slot-03.sav"):
        if (ROOT / name).exists():
            sources.append(ROOT / name)
    if any(not path.resolve().is_relative_to(ROOT) for path in sources):
        raise ValueError("Input points outside the workspace")
    return {p.relative_to(ROOT).as_posix(): digest(p) for p in sorted(sources)}


def stamp(label, phase, packet):
    if Path.cwd().resolve() != ROOT or not re.fullmatch(r"[A-Za-z0-9]+", label + packet):
        raise ValueError("Check repository root, label and review name")
    if phase not in ("before", "after"):
        raise ValueError("Use before or after")
    out = OUT / f"{label}-{phase}.json"
    reference = OUT.parent / "Review" / f"{packet}.json"
    snapshot = json.loads(reference.read_text("utf8"))
    if str(ROOT) != snapshot["workspace"]:
        raise ValueError("Review hints refer to a different workspace")
    for key, command in (("head", ["rev-parse", "HEAD"]), ("branch", ["branch", "--show-current"])):
        if subprocess.check_output(["git", *command], encoding="utf8").strip() != snapshot[key]:
            raise ValueError(key)
    files = current()
    reviewed = {p: h for p, h in snapshot["files"].items() if p.startswith("Assets/")}
    different = [p for p, h in reviewed.items() if files.get(p) != h]
    changed = []
    if phase == "after":
        before = json.loads((OUT / f"{label}-before.json").read_text("utf8"))
        if before["packet"] != digest(reference):
            raise ValueError("Review packet changed")
        old = before["files"]
        changed = [p for p in sorted(set(files) | set(old)) if files.get(p) != old.get(p)]
    report = dict(utc=datetime.now(timezone.utc).isoformat(), root=str(ROOT), branch=snapshot["branch"],
                  head=snapshot["head"], packetName=packet, packet=digest(reference), reviewed=len(reviewed),
                  differentFromReview=different, changedSinceStart=changed,
                  code=sha256(json.dumps({p: h for p, h in files.items() if p.startswith("Assets/Scripts/")
                                         and p.endswith(".cs") and not p.endswith("SessionBSceneProbe.cs")},
                                        sort_keys=True).encode()).hexdigest(), files=files)
    OUT.mkdir(exist_ok=True)
    with out.open("x", encoding="utf8", newline="\n") as writer:
        json.dump(report, writer, indent=2, ensure_ascii=False)
        writer.write("\n")
    print(label, phase, len(files), report["code"], different[:4], changed[:4])
    if different or changed:
        raise SystemExit(1)


if __name__ == "__main__":
    stamp(*sys.argv[1:])
