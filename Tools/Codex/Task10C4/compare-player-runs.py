import argparse
import json
import math
import statistics
from collections import defaultdict
from pathlib import Path


TIERS = {100: 3000, 250: 7000, 500: 10000}
MODES = ("on", "off", "default")
ENVIRONMENT = (
    "initialItems", "unity", "scene", "gpu", "cpu", "graphicsApi", "quality",
    "screenWidth", "screenHeight", "simulationFramesPerSecond", "warmupFrames",
    "sampleFrames", "development", "validationEnabled", "checkIntervalFrames",
)
WORKLOAD = (
    "activeDrones", "assignedDrones", "movingDrones", "chargingDrones", "dockedDrones",
    "items", "buildings", "belts", "resources", "delivered", "craftedIron",
    "sourceIron", "beltItems",
)


def read_runs(directory, prefixes):
    groups = defaultdict(list)
    for prefix in prefixes:
        for path in sorted(directory.glob(f"{prefix}-*.json")):
            run = json.loads(path.read_text(encoding="utf-8-sig"))
            drones, mode = run["targetDrones"], run["validation"]
            if (run["status"] != "completed" or run["errors"] or run["violations"]
                    or run["start"]["activeDrones"] != drones or run["end"]["activeDrones"] != drones
                    or run["initialItems"] != TIERS[drones] or mode not in MODES
                    or not all(value > 0 for value in run["frameMs"])
                    or len(run["frameMs"]) != run["sampleFrames"]):
                raise ValueError(f"Invalid Player sample {path}")
            groups[(drones, mode)].append((path, run))
    return groups


def signature(run):
    return tuple(run[key] for key in ENVIRONMENT) + tuple(
        run[boundary][key] for boundary in ("start", "end") for key in WORKLOAD
    )


def measure(records):
    per_run = []
    for path, run in records:
        frames = sorted(run["frameMs"])
        p95 = frames[math.ceil(len(frames) * .95) - 1]
        per_run.append({
            "file": path.name, "medianMs": statistics.median(frames), "p95Ms": p95,
            "start": {key: run["start"][key] for key in WORKLOAD},
            "end": {key: run["end"][key] for key in WORKLOAD},
            "workingSetBytes": run["end"]["processWorkingSetBytes"],
            "privateBytes": run["end"]["processPrivateBytes"],
        })
    return {
        "medianMs": statistics.median(record["medianMs"] for record in per_run),
        "p95Ms": statistics.median(record["p95Ms"] for record in per_run),
        "runs": per_run,
    }


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("before", type=Path)
    parser.add_argument("after", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    before = read_runs(args.before, ("baseline-final", "c4-before"))
    after = read_runs(args.after, ("baseline",))
    results = {}
    for drones in TIERS:
        for mode in MODES:
            old = before[(drones, mode)]
            new = after[(drones, mode)]
            if len(new) != 3 or len({signature(run) for _, run in new}) != 1:
                raise ValueError(f"Need three matching after runs for {drones}/{mode}")
            match = signature(new[0][1])
            accepted = [entry for entry in old if signature(entry[1]) == match]
            rejected = [path.name for path, run in old if signature(run) != match]
            if len(accepted) != 3:
                raise ValueError(f"Need three matching before runs for {drones}/{mode}: {rejected}")
            previous, current = measure(accepted), measure(new)
            results[f"{drones}-{mode}"] = {
                "before": previous,
                "after": current,
                "mismatchedBeforeRuns": rejected,
                "p95ReductionPercent": 100 * (1 - current["p95Ms"] / previous["p95Ms"]),
            }
    args.output.write_text(json.dumps(results, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
