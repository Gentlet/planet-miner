import argparse
import json
import math
import statistics
from collections import defaultdict
from pathlib import Path


def percentile(values, fraction):
    return sorted(values)[math.ceil(len(values) * fraction) - 1]


def frame_statistics(values):
    return {
        "samples": len(values),
        "median": statistics.median(values),
        "p95": percentile(values, .95),
        "p99": percentile(values, .99),
        "maximum": max(values),
    }


def median_fields(records):
    return {key: round(statistics.median(record[key] for record in records), 4) for key in records[0]}


def summarize(group):
    frame_stats = []
    marker_stats = defaultdict(list)
    for _, run in group:
        frames = run["frameMs"]
        if len(frames) != run["sampleFrames"] or any(value <= 0 for value in frames):
            raise ValueError(f"Invalid frame data: {run['targetDrones']}/{run['validation']}")
        frame_stats.append(frame_statistics(frames))
        by_name = defaultdict(list)
        for marker in run["markers"]:
            if sum(marker["counts"]) > 0:
                by_name[(marker["name"], marker["unit"])].append(marker)
        for (name, unit), markers in by_name.items():
            lengths = {len(marker["values"]) for marker in markers}
            if len(lengths) != 1:
                raise ValueError(f"Cannot align duplicate profiler markers: {name}")
            values = [sum(samples) for samples in zip(*(marker["values"] for marker in markers))]
            counts = [sum(samples) for samples in zip(*(marker["counts"] for marker in markers))]
            observed = [value for value, count in zip(values, counts) if count > 0]
            if not observed:
                continue
            factor = 1e6 if unit == "TimeNanoseconds" else 1
            marker_stats[name].append({
                "observedFrames": len(observed),
                "meanPerSampleFrame": sum(values) / factor / len(frames),
                "medianWhenPresent": statistics.median(observed) / factor,
                "p95WhenPresent": percentile(observed, .95) / factor,
            })
    return {
        "frameMs": median_fields(frame_stats),
        "runFrameMs": frame_stats,
        "markers": {
            name: {"recordedRuns": len(samples), **median_fields(samples)}
            for name, samples in marker_stats.items()
        },
        "environment": {key: group[0][1][key] for key in (
            "unity", "scene", "gpu", "cpu", "graphicsApi", "quality", "screenWidth",
            "screenHeight", "simulationFramesPerSecond", "development", "validation", "checkIntervalFrames",
            "validationEnabled")},
        "runs": [
            {"file": path.name, "activationFrames": run["activationFrames"],
             "initialItems": run["initialItems"], "start": run["start"], "end": run["end"],
             "errors": run["errors"], "warnings": run["warnings"], "violations": run["violations"],
             "unavailableMarkers": run["unavailableMarkers"]}
            for path, run in group
        ],
    }


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("run_directory", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--prefix", default="baseline")
    parser.add_argument("--require-full-matrix", action="store_true")
    args = parser.parse_args()
    groups = defaultdict(list)
    for path in sorted(args.run_directory.glob(f"{args.prefix}-*.json")):
        run = json.loads(path.read_text(encoding="utf-8-sig"))
        if run["status"] != "completed":
            raise ValueError(f"Failed run in baseline group: {path}")
        groups[(run["targetDrones"], run["validation"])].append((path, run))
    if not groups:
        raise ValueError("No matching Player samples")
    if args.require_full_matrix:
        tiers = {100: 3000, 250: 7000, 500: 10000}
        expected = {(size, mode) for size in tiers for mode in ("on", "off", "default")}
        if set(groups) != expected or any(len(group) != 3 for group in groups.values()):
            raise ValueError("Expected three repetitions for all nine baseline cases")
        for (size, mode), group in groups.items():
            for path, run in group:
                if (run["initialItems"] != tiers[size] or run["sampleFrames"] != 240
                        or run["start"]["activeDrones"] != size or run["end"]["activeDrones"] != size
                        or run["errors"] != 0 or run["violations"] != 0
                        or run["development"] != (mode != "default")
                        or run["validationEnabled"] != (mode == "on")
                        or run["checkIntervalFrames"] != 1):
                    raise ValueError(f"Invalid baseline workload or build configuration: {path}")
    result = {f"{drones}-{mode}": summarize(group) for (drones, mode), group in groups.items()}
    args.output.write_text(json.dumps(result, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
