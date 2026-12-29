"""Summarize <label>-<filter>-<stage>.json records from ModSystemResults/Evidence."""

import argparse
from collections import Counter, defaultdict
import hashlib
import json
import math
from pathlib import Path
import re


STAGES = ("Before", "Compile", "Job", "Receipt", "Final")
OUTCOMES = {name: name.lower() for name in ("Passed", "Failed", "Skipped", "Inconclusive")}


def read_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"duplicate JSON key: {key}")
        result[key] = value
    return result


def finite_number(value):
    number = float(value)
    if not math.isfinite(number):
        raise ValueError(f"non-finite JSON number: {value}")
    return number


def read_record(evidence, filename, files, issues):
    path = evidence / filename
    try:
        if path.resolve() != path:
            raise ValueError("expected a regular file in the evidence directory")
        raw = path.read_bytes()
        files[filename] = hashlib.sha256(raw).hexdigest()
        record = json.loads(raw, object_pairs_hook=read_object, parse_float=finite_number,
                            parse_constant=finite_number)
        if not isinstance(record, dict):
            raise ValueError("expected a JSON object")
        return record
    except FileNotFoundError:
        issues.append(f"{filename}: missing")
        return {}
    except (OSError, RuntimeError, ValueError) as error:
        issues.append(f"{filename}: {error}")
        return {}


def read_submission(receipt, job, issues):
    received = receipt.get("data")
    received = received if isinstance(received, dict) else {}
    completed = job.get("data")
    completed = completed if isinstance(completed, dict) else {}
    receipt_id = received.get("jobId")
    job_id = completed.get("jobId")
    receipt_ok = (
        receipt.get("success") is True and receipt.get("command") == "command"
        and receipt.get("errors") == [] and received.get("command") == "test run"
        and received.get("detached") is True and received.get("state") == "queued"
        and isinstance(receipt_id, str) and bool(receipt_id.strip())
    )
    job_ok = (
        job.get("success") is True and job.get("command") == "job status"
        and job.get("errors") == [] and completed.get("command") == "test run"
        and completed.get("state") == "completed" and completed.get("error") is None
        and completed.get("cancellationRequested") is False
    )
    if not receipt_ok:
        issues.append("Receipt: detached test submission was not confirmed")
    if not job_ok:
        issues.append("Job: successful completion was not confirmed")
    if receipt_ok and job_id != receipt_id:
        issues.append("Receipt/Job: job IDs differ")
    return {
        "receipt": {"state": received.get("state"), "jobId": receipt_id, "valid": receipt_ok},
        "job": {"state": completed.get("state"), "jobId": job_id, "completed": job_ok},
    }


def read_final(final, test_filter, issues):
    counts = {"total": 0, **dict.fromkeys(OUTCOMES.values(), 0)}
    names = defaultdict(set)
    failures = []
    duration = final.get("duration")
    if type(duration) not in (int, float) or not 0 <= duration < math.inf:
        issues.append("Final: invalid duration")
        duration = None
    rows = final.get("results")
    if not isinstance(rows, list) or not rows:
        issues.append("Final: no test results")
        rows = []
    counts["total"] = len(rows)
    for row in rows:
        if not isinstance(row, dict):
            issues.append("Final: invalid result entry")
            continue
        name, status = row.get("fullName"), row.get("status")
        if not isinstance(name, str) or not name.strip() or not isinstance(status, str) or status not in OUTCOMES:
            issues.append("Final: invalid fullName or result status")
            continue
        outcome = OUTCOMES[status]
        counts[outcome] += 1
        if name in names:
            issues.append(f"Final: duplicate fullName {name}")
        names[name].add(outcome)
        if name != test_filter and not name.startswith((test_filter + ".", test_filter + "(")):
            issues.append(f"Final: fullName falls outside filter {test_filter}: {name}")
        if outcome != "passed":
            failures.append({"fullName": name, "outcome": outcome, "message": row.get("message")})
    summary = final.get("summary")
    if not isinstance(summary, dict) or any(type(summary.get(key)) is not int or summary[key] != count
                                             for key, count in counts.items()):
        issues.append("Final: summary counts do not match result entries")
    if final.get("status") != "completed":
        issues.append("Final: completion was not confirmed")
    return {"status": final.get("status"), "durationSeconds": duration, "counts": counts,
            "fullNames": sorted(names), "nonPassingResults": failures}, names


def check_filter(evidence, label, test_filter):
    issues = []
    files = {}
    before, compile_status, job, receipt, final = (
        read_record(evidence, f"{label}-{test_filter}-{stage}.json", files, issues) for stage in STAGES
    )
    if before and before == final:
        issues.append("Before/Final: unchanged shared test status cannot establish freshness")
    compile_ok = (compile_status.get("status") in ("completed", "up_to_date")
                  and compile_status.get("failed") is False and compile_status.get("errors") == []
                  and compile_status.get("compilationFailed", False) is False)
    if not compile_ok:
        issues.append("Compile: successful completion was not confirmed")
    submission = read_submission(receipt, job, issues)
    results, names = read_final(final, test_filter, issues)
    return {"filter": test_filter, "compile": {"status": compile_status.get("status"), "valid": compile_ok},
            **submission, "final": results, "issues": issues, "sha256": files}, names


def summarize(runs, names):
    counts = Counter(dict.fromkeys(("total", *OUTCOMES.values()), 0))
    unique = Counter(dict.fromkeys(OUTCOMES.values(), 0))
    statuses = {stage: Counter() for stage in ("compile", "receipt", "job", "final")}
    durations = []
    for run in runs:
        counts.update(run["final"]["counts"])
        for stage, field in (("compile", "status"), ("receipt", "state"), ("job", "state"), ("final", "status")):
            value = run[stage][field]
            statuses[stage][value if isinstance(value, str) else "missing_or_invalid"] += 1
        duration = run["final"]["durationSeconds"]
        if duration is not None:
            durations.append(duration)
    for outcomes in names.values():
        unique.update(outcomes)
    return {"runs": len(runs), "counts": counts, "uniqueFullNames": sorted(names),
            "uniqueFullNameCount": len(names), "uniqueNamesByOutcome": unique,
            "mixedOutcomes": {name: sorted(outcomes) for name, outcomes in sorted(names.items()) if len(outcomes) > 1},
            "statuses": statuses, "durationSeconds": math.fsum(durations)}


def merge_names(target, source):
    for name, outcomes in source.items():
        target[name].update(outcomes)


def main():
    parser = argparse.ArgumentParser(
        description=__doc__,
        epilog="Final is shared Unity test status. It contains no job ID. Each filter needs at least one record to be discovered.",
    )
    parser.add_argument("labels", nargs="+", help="required filename labels before the first hyphen")
    labels = list(dict.fromkeys(parser.parse_args().labels))
    if any(not re.fullmatch(r"[A-Za-z0-9_]+", label) for label in labels):
        parser.error("labels may contain only letters, digits and underscores")
    evidence = Path(__file__).resolve().parents[1] / "Evidence"
    if evidence.resolve() != evidence or not evidence.is_dir():
        parser.error("expected ModSystemResults/Evidence beside the Tools directory")
    stage_suffix = "|".join(STAGES)
    pattern = re.compile(rf"([A-Za-z0-9_]+)-(.+)-(?:{stage_suffix})\.json")
    filters = {label: set() for label in labels}
    for path in evidence.iterdir():
        match = pattern.fullmatch(path.name)
        if match and match[1] in filters:
            filters[match[1]].add(match[2])

    labels_report = {}
    all_runs = []
    all_names = defaultdict(set)
    job_runs = defaultdict(list)
    issues = []
    for label, selected in filters.items():
        runs = []
        names = defaultdict(set)
        if not selected:
            issues.append(f"{label}: no per-filter records found")
        for test_filter in sorted(selected):
            run, run_names = check_filter(evidence, label, test_filter)
            runs.append(run)
            if run["receipt"]["valid"]:
                job_runs[run["receipt"]["jobId"]].append(f"{label}-{test_filter}")
            merge_names(names, run_names)
        labels_report[label] = {"summary": summarize(runs, names), "runs": runs}
        all_runs.extend(runs)
        merge_names(all_names, names)
    for job_id, run_names in job_runs.items():
        if len(run_names) > 1:
            issues.append(f"Receipt: job ID {job_id} is shared by {', '.join(run_names)}")

    ok = not issues and all(not run["issues"] and not run["final"]["nonPassingResults"] for run in all_runs)
    print(json.dumps({"ok": ok, "issues": issues, "summary": summarize(all_runs, all_names),
                      "labels": labels_report}, indent=2, ensure_ascii=False, allow_nan=False))
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
