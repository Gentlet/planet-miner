"""Build the local verification index from checked JSON. Uses only the standard library."""
from collections import Counter
from hashlib import sha256
import json
from pathlib import Path
import re
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
EVIDENCE = ROOT / "Evidence"
TOOLS = ROOT / "Tools"
REPORTS = ("Verified-Game", "Verified-External")
HEAD = "8df579a3b4300d3c464fb17eb9d41cac4adb6f87"
EXPECTED = json.loads((TOOLS / "ExpectedFilters.json").read_text("utf8"))
CODE = "ea587ad49add58896b71c00dea68917ffd0935b871802304a7e611be581495cb"


def data(path):
    return json.loads((EVIDENCE / path).read_text("utf-8-sig"))


def confirm(condition, path):
    if not condition:
        raise ValueError(f"Evidence mismatch: {path}")


def digest(path):
    return sha256(path.read_bytes()).hexdigest()


def verified(name, arguments):
    result = subprocess.run([sys.executable, "-B", "-X", "utf8", str(TOOLS / name), *arguments],
                            capture_output=True, check=True)
    return json.loads(result.stdout)


def check_inputs(label):
    paths = [f"Inputs/{label}-{suffix}.json" for suffix in ("before", "after")]
    before, after = map(data, paths)
    confirm(before["files"] == after["files"] and before["packet"] == after["packet"], label)
    packet = EVIDENCE / "Review" / (after["packetName"] + ".json")
    confirm(digest(packet) == after["packet"], packet)
    source = data(packet.relative_to(EVIDENCE))
    scoped = {p: h for p, h in source["files"].items() if p.startswith("Assets/")}
    for item in (before, after):
        confirm(item["head"] == source["head"] == HEAD and item["root"] == source["workspace"], label)
        confirm(item["branch"] == source["branch"] == "Gentlet/planetminer-content-mod", label)
        confirm(item["reviewed"] == len(scoped) and all(item["files"].get(p) == h for p,h in scoped.items()), label)
        scripts = {p:h for p,h in item["files"].items() if p.startswith("Assets/Scripts/")
                   and p.endswith(".cs") and not p.endswith("SessionBSceneProbe.cs")}
        code = sha256(json.dumps(scripts, sort_keys=True).encode()).hexdigest()
        confirm(item["code"] == CODE == code and not item["differentFromReview"] and not item["changedSinceStart"], label)
    return after


def domain(name):
    categories = [
        ("별도 검증", r"SessionB|ExpandedCampaign|ModKitLoader|PowerBudgetCases"),
        ("저장 및 시작", r"Save|Game|ModSelection|ContentCompatibility"),
        ("전력 및 드론", r"Power|Drone"),
        ("유체", r"Fluid"),
        ("지도 및 채굴", r"WorldResource|Chunk|Resource|Biome|Phase4"),
        ("연구 및 목표", r"Research|PackGoal"),
        ("제작 및 투입", r"Phase5|Phase3Storage|Behavior|StartingItem"),
        ("화면 및 입력", r"Overview|BuildingInfo|WorldInput|Guide|Localization"),
        ("건설 및 물류", r"Construction|Phase7|Spatial|Underground"),
    ]
    return next((title for title, pattern in categories if re.search(pattern, name)), "등록 및 설정")


def editmode():
    groups, names = [], set()
    count = Counter()
    for report in REPORTS:
        summary = data(report + ".json")
        labels = summary["labels"]
        confirm(set(labels) == set(EXPECTED[report]), report)
        confirm(summary["ok"] and summary == verified("CheckRuns.py", list(labels)), report)
        for label, section in labels.items():
            check_inputs(label)
            confirm(sorted(row["filter"] for row in section["runs"]) == sorted(EXPECTED[report][label]), label)
            for run in section["runs"]:
                for f, h in run["sha256"].items():
                    confirm(digest(EVIDENCE / f) == h, f)
                path = f"{label}-{run['filter']}-Final.json"
                result = run["final"]
                tests = result["fullNames"]
                confirm(len(tests) == result["counts"]["total"] == result["counts"]["passed"], path)
                confirm(not (set(tests) & names) and len(set(tests)) == len(tests), path)
                names.update(tests)
                count[report] += len(tests)
                groups.append(dict(filter=run["filter"], type=domain(run["filter"]),
                                   file=path, names=tests, seconds=result["durationSeconds"]))
    return dict(groups=groups, counts=count)


def trials():
    runs = []
    binary = None
    built = check_inputs("Build7")
    build = data("Player7-Build.json")
    prior, post = [data("Player7-Files-" + phase + ".json") for phase in ("before","after")]
    confirm(prior["files"] == post["files"] and not post["changed"] and
            prior["total"] == post["total"] == len(post["files"]), "player file inventory")
    binaries = (post["files"]["Probe.exe"], post["files"]["Probe_Data/Managed/Assembly-CSharp.dll"])
    confirm(build["run"] == "Player7" and build["status"] == "Succeeded" and build["errors"] == 0 and
            build["platform"] == "StandaloneWindows64" and build["unchangedProfile"], "build")
    installed = digest(ROOT / "Release/sounding/manifest.json")
    for label, file, title in (("Play10", "Play10", "저장 장면 Play"), ("Player7", "Player7", "Windows Player"),
                               ("Player7", "Player7Control", "미설치 Player")):
        inputs = check_inputs(label)
        if label == "Player7":
            confirm(inputs["files"] == built["files"], "build and run inputs")
        trial = data(file + "-Report.json")
        editor = file == "Play10"
        control = file == "Player7Control"
        folder = "EditorProfile" if editor else "ControlProfile" if control else "PlayerProfile"
        profile = Path(inputs["root"]) / "Library" / "ModSystemValidation" / folder
        start = data(file + "-Isolation.json")
        confirm(trial["editor"] is editor and trial["batch"] is True and trial["graphics"] == "Direct3D12", file)
        confirm(trial["profile"] == start["root"] == str(profile) and start["name"] == file, file)
        confirm(trial["company"] == "SessionB26b713c4" and trial["product"] == "ModProbe18e6af97", file)
        confirm(trial["scene"] == build["scene"] == "Assets/Scenes/V2 Test Scene.unity", file)
        confirm(trial["unity"] == build["unity"] == "6000.6.8f1", file)
        events = trial["events"]
        confirm(trial["status"] == "passed" and not trial["errors"] and not trial["warnings"]
                and events[-1]["step"] == "completed", file)
        confirm(any(x["step"] == "base restored" for x in events), file)
        if control:
            confirm(start["emptyMods"] and not start["filesChecked"] and trial["seed"] == 13579246, file)
            confirm(not any(x["step"] == "active pack" for x in events), file)
        else:
            confirm(start["filesChecked"] == 60 and start["manifest"].lower() == installed and trial["seed"] == 24681357, file)
            confirm(any(x["step"] == "active pack" and "sounding 1.1.0" in x["detail"] for x in events), file)
            confirm(any(x["step"] == "final checkpoint restored" and "4 / 4" in x["detail"] for x in events), file)
        if not editor:
            process = data(file + "-Process.json")
            confirm(process["selfExited"] and process["exitCode"] == 0 and process["profile"] == trial["profile"], file)
            confirm(process["run"] == file and process["build"] == label and process["path"] == build["target"], file)
            confirm(process["company"] == trial["company"] and process["product"] == trial["product"], file)
            identity = (process["sha256"], process["assemblySha256"])
            confirm(all(re.fullmatch(r"[a-fA-F0-9]{64}", h) for h in identity), file)
            confirm(tuple(h.lower() for h in identity) == binaries, file)
            confirm(binary is None or identity == binary, file)
            binary = identity
        runs.append(dict(file=file, title=title, control=control, editor=trial["editor"], seconds=trial["seconds"],
                         events=events))
    return runs


def sources():
    sources = {}
    for name in ("sounding", "combined"):
        result = data("ReleaseSurvey/" + name + "-survey.json")
        records = {}
        for sample in result["samples"]:
            key = str(sample["seed"]) + "/" + str(sample["radius"])
            confirm(key not in records, key)
            records[key] = [sample["counts"]["sounding:" + field] for field in
                            ("item/quartz", "item/shale", "item/amber", "fluid/brine")]
        confirm(set(records) == {f"{i}/{r}" for i in range(1, 17) for r in (1, 4)}, name)
        sources[name] = records
    return sources


def payload():
    history = data("RegressionIndex.json")
    confirm(verified("TraceFailures.py", history["confirmationLabels"]) == history, "failure history")
    confirm(not history["unmatched"], "unmatched failures")
    report = editmode()
    report.update(runs=trials(), sources=sources(), history=history["records"])
    report["code"] = CODE
    return report


def build():
    content = payload()
    template = (TOOLS / "EvidenceTemplate.html").read_text("utf8")
    confirm(template.count("@@DATA@@") == 1, "template")
    raw = json.dumps(content, ensure_ascii=False, separators=(",", ":"), allow_nan=False)
    result = template.replace("@@DATA@@", raw.replace("<", "\\u003c").replace(">", "\\u003e").replace("&", "\\u0026"))
    destination = ROOT / "Verification.html"
    destination.write_bytes(result.encode("utf8"))
    print(destination, len(content["groups"]), content["counts"], digest(destination))


if __name__ == "__main__":
    build()
