"""Find which Unity test names with a past failure occur in specified passing runs.

Only *-Final.json contains the observed cases. Neither Before nor a compile is
test evidence. A matching name does not prove identical code or input data.
"""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1] / "Evidence"
POWER = "PowerBudgetCasesTests.ExactFloatResultsMatchIndependentRationalReference"
CAPACITY = "PackGoalTests.ARecipeMustFitTheItemRegistryPublishedAfterCatalogLoad(41,False)"
REGISTERED = "PackGoalTests.PoweredGoalUsesRegisteredBuildingSettingsBeforeBoardPublication"
NUMBER = "Phase5RecipeConfigTests.NonFiniteStartCheckIsRejectedBeforePublicationAndInAnExistingRegistry"
SUCCESSORS = {
    POWER + "(False)": [POWER + '("PowerCases",1940,False)'],
    CAPACITY: ['PackGoalTests.PackMaterialsUseOneStackEvenWhenRegisteredAfterTheCatalog("ingredients",2)'],
    REGISTERED: [REGISTERED + "(True)", REGISTERED + "(False)"],
    NUMBER: [NUMBER + "(0)", NUMBER + "(1)"],
}
REPAIRS = ("Repairs", "RepairB7", "RepairB12")


def verified_passes(labels):
    process = subprocess.run([sys.executable, "-B", "-X", "utf8",
                              str(Path(__file__).with_name("CheckRuns.py")), *labels],
                             capture_output=True, check=False)
    if process.returncode:
        raise SystemExit("Only complete, passing labels can be used as confirmation: " + " ".join(labels))
    verified = json.loads(process.stdout)
    if not verified["ok"]:
        raise SystemExit("No complete confirmation")
    targets = {}
    for label, record in verified["labels"].items():
        for run in record["runs"]:
            name = label + "-" + run["filter"] + "-Final.json"
            for case in run["final"]["fullNames"]:
                targets.setdefault(case, []).append(name)
    return targets


def history(labels):
    earlier = [label for label in labels if label in REPAIRS]
    passes = verified_passes([label for label in labels if label not in earlier])
    repairs = verified_passes(earlier) if earlier else {}
    failed = {}
    files = {}
    for path in sorted(ROOT.glob("*-*-Final.json")):
        contents = path.read_bytes()
        data = json.loads(contents.decode("utf-8-sig"))
        for case in data.get("results", []):
            if case["status"] != "Failed":
                continue
            files[path.name] = hashlib.sha256(contents).hexdigest()
            failed.setdefault(case["fullName"], []).append({
                "file": path.name, "message": " ".join((case["message"] or "").split())[:240]})
    records = []
    for name, observations in sorted(failed.items()):
        destinations = [name]
        scope = "same name"
        if name in SUCCESSORS and name not in passes:
            destinations = SUCCESSORS[name]
            scope = "changed coverage or arguments, compare the inputs separately"
        elif name == "SessionBCheckpoints.InspectSavedFootprintsBeforePlay":
            scope = "same name, different fixture: overlapping Finite3 versus disjoint Finite4"
        matched = sorted({file for case in destinations for file in passes.get(case, [])})
        if not all(case in passes for case in destinations):
            matched = []
        original = repairs.get(name, []) if name in (CAPACITY, REGISTERED, NUMBER) else []
        records.append(dict(name=name, scope=scope, failures=observations,
                            testedAs=" / ".join(destinations), passingFiles=matched, earlierRepair=original))
    for name in {f for row in records for f in row["passingFiles"] + row["earlierRepair"]}:
        files[name] = hashlib.sha256((ROOT / name).read_bytes()).hexdigest()
    return dict(confirmationLabels=labels,
                scope="Name and result comparison only. Inputs and implementations may differ. No chronological inference.",
                failures=sum(len(row["failures"]) for row in records), names=len(records),
                sameName=sum(row["name"] == row["testedAs"] and bool(row["passingFiles"]) for row in records),
                unmatched=[r["name"] for r in records if not r["passingFiles"]],
                hashes=dict(sorted(files.items())), records=records)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("labels", nargs="+", help="passing CheckRuns labels")
    result = history(parser.parse_args().labels)
    print(json.dumps(result, ensure_ascii=False, indent=2))
    sys.exit(1 if result["unmatched"] else 0)
