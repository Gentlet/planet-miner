"""Capture the reviewed files and check their identities on the same worktree."""
import hashlib
import json
import re
import subprocess
import sys
from pathlib import Path

root = Path(__file__).resolve().parents[2]
assert Path.cwd().resolve() == root


def git(*args):
    return subprocess.check_output(["git", *args], cwd=root, encoding="utf-8").strip()


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def snapshot():
    files = {}
    for directory in ("Assets/Scripts", "Assets/Editor", "Assets/UI Toolkit", "Assets/Resources/Config", "Assets/Resources/UI",
                      "Examples/Mods", "Docs", "Tools/ModKit", "ModSystemResults/Release/sounding"):
        for file in (root / directory).rglob("*"):
            if not file.is_file() or file.suffix.lower() not in {".cs", ".uxml", ".uss", ".md", ".json", ".py", ".asmdef", ".pyw", ".js", ".html", ".css"}:
                continue
            if file.name in {"ExpandedCampaignTests.cs", "ModKitLoaderTests.cs", "SessionBSceneProbe.cs", "SessionBAtlasBuilder.cs", "SessionBBuild.cs", "SessionBWriterRaceTests.cs", "PowerBudgetCasesTests.cs", "ReleaseSurveyTests.cs", "SessionBCheckpoints.cs", "SessionBLegacyTests.cs"}:
                continue
            files[file.relative_to(root).as_posix()] = digest(file)
    for file in [root / "AGENTS.md", root / "Packages/manifest.json", root / "Packages/packages-lock.json",
                 root / "ProjectSettings/ProjectVersion.txt", *(root / "ModSystemResults").glob("*.md")]:
        files[file.relative_to(root).as_posix()] = digest(file)
    return dict(workspace=str(root), branch=git("branch", "--show-current"), head=git("rev-parse", "HEAD"),
                diff=[p for p in git("diff", "HEAD", "--name-only").splitlines() if p in files],
                added=[p for p in git("ls-files", "--others", "--exclude-standard").splitlines() if p in files],
                files=dict(sorted(files.items())))


review = sys.argv[1]
assert re.fullmatch(r"[A-Za-z0-9_-]+", review)
path = root / "ModSystemResults/Evidence/Review" / (review + ".json")
current = snapshot()
if not path.exists():
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("x", encoding="utf8", newline="\n") as file:
        json.dump(current, file, indent=2, ensure_ascii=False)
    print(review, len(current["files"]), digest(path))
else:
    old = json.loads(path.read_text(encoding="utf8"))
    assert current["workspace"] == old["workspace"] and current["head"] == old["head"] and current["branch"] == old["branch"]
    print(review, digest(path))
    for filename in sorted(set(current["files"]) | set(old["files"])):
        if old["files"].get(filename) != current["files"].get(filename):
            print(filename)
