import argparse
import csv
import json
import statistics
from collections import defaultdict
from pathlib import Path


def summarize(path):
    main = defaultdict(lambda: defaultdict(int))
    workers = defaultdict(lambda: defaultdict(int))
    frames = set()
    with path.open(encoding="utf-8-sig", newline="") as stream:
        for row in csv.DictReader(stream):
            frame = int(row["frame"])
            duration = int(row["nanoseconds"])
            name = row["sample"]
            if row["thread"] == "Main Thread":
                frames.add(frame)
                phase = row["phase"]
                scope = row["scope"]
                if "WaitForJobGroup" in name:
                    name = f"{phase}/{scope or '(other)'}/{name}"
                main[name][frame] += duration
            else:
                workers[name][frame] += duration
    if not frames:
        raise ValueError(f"No main thread frames in {path}")

    def statistics_for(samples):
        return {
            "framesWithSamples": len(samples),
            "meanMsPerFrame": round(sum(samples.values()) / len(frames) / 1e6, 4),
            "medianMsWhenPresent": round(statistics.median(samples.values()) / 1e6, 4),
            "maxMsWhenPresent": round(max(samples.values()) / 1e6, 4),
        }

    return {
        "frames": len(frames),
        "mainThread": {key: statistics_for(values) for key, values in main.items()},
        "workerThreadCpuSum": {key: statistics_for(values) for key, values in workers.items()},
    }


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("run_directory", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--prefix", default="trace")
    args = parser.parse_args()
    results = {
        path.name: summarize(path)
        for path in sorted(args.run_directory.glob(f"{args.prefix}-*.timeline.csv"))
    }
    if not results:
        raise ValueError("No exported Unity Profiler timeline CSVs")
    args.output.write_text(json.dumps(results, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
