"""Record the Windows development player immediately before and after both executions."""
from pathlib import Path
import datetime
import hashlib
import json
import sys

ROOT = Path(__file__).resolve().parents[2]
PLAYER = ROOT / "Builds" / "SessionB26b713c4" / "Player7"
OUT = ROOT / "ModSystemResults" / "Evidence"


def snapshot():
    files = {}
    for file in PLAYER.rglob("*"):
        if file.is_symlink() or file.is_junction() or file.resolve() != file:
            raise ValueError(file)
        if file.is_dir():
            continue
        with file.open("rb") as stream:
            h = hashlib.file_digest(stream, "sha256").hexdigest()
        files[file.relative_to(PLAYER).as_posix()] = h
    return dict(sorted(files.items()))


def main():
    phase = sys.argv[1]
    if phase not in ("before", "after") or Path.cwd() != ROOT:
        raise SystemExit("Run before or after in the project root")
    build = json.loads((OUT/"Player7-Build.json").read_text("utf-8-sig"))
    if build["status"] != "Succeeded" or build["errors"] or Path(build["target"]) != PLAYER / "Probe.exe":
        raise ValueError("Unexpected target")
    files = snapshot()
    core = (files["Probe.exe"], files["Probe_Data/Managed/Assembly-CSharp.dll"])
    report = dict(utc=datetime.datetime.now(datetime.timezone.utc).isoformat(),
                  total=len(files), root=str(PLAYER), files=files)
    if phase == "after":
        previous = json.loads((OUT/"Player7-Files-before.json").read_text("utf8"))
        report["changed"] = [k for k in sorted(set(files) | set(previous["files"]))
                             if files.get(k) != previous["files"].get(k)]
        for name in ("Player7", "Player7Control"):
            run = json.loads((OUT/(name+"-Process.json")).read_text("utf-8-sig"))
            if (run["sha256"].lower(), run["assemblySha256"].lower()) != core:
                raise ValueError(name)
    with (OUT/f"Player7-Files-{phase}.json").open("x",encoding="utf8",newline="\n") as stream:
        json.dump(report, stream, indent=2)
        stream.write("\n")
    print(phase,len(files),core, report.get("changed",[])[:5])
    if report.get("changed"):
        raise SystemExit(1)


if __name__ == "__main__":
    main()
