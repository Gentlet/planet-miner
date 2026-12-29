"""Verify the acceptance gate with in-memory substitutions, keeping source records intact."""
import json
from unittest.mock import patch

import BuildEvidence as checks


def reject_scene(report, field, invalid_value):
    read = checks.data

    def modified(path):
        item = read(path)
        if str(path) == report:
            item[field] = invalid_value
        return item

    try:
        with patch.object(checks, "data", modified):
            checks.trials()
    except ValueError as error:
        return dict(file=report, field=field, reason=str(error))
    raise AssertionError((report, field))


def reject_missing_class():
    """Remove a whole class from both summaries, so the fixed roster must detect the loss."""
    read = checks.data
    verify = checks.verified

    def omit_one(path):
        item = read(path)
        if path == 'Verified-Game.json':
            item['labels']['Game15']['runs'].pop()
        return item

    def omit_from_fresh_summary(name, labels):
        if name == "CheckRuns.py" and labels == ["Game15"]:
            return omit_one("Verified-Game.json")
        return verify(name, labels)

    try:
        with patch.object(checks, "data", omit_one), patch.object(checks, "verified", omit_from_fresh_summary):
            checks.editmode()
    except ValueError as error:
        if "Game15" not in str(error):
            raise
        return dict(file="Verified-Game.json", field="missing class", reason=str(error))
    raise AssertionError("Expected filter roster did not catch a missing class")


if __name__ == "__main__":
    valid_runs = checks.trials()
    normal = checks.editmode()
    substitutions = (
        ("Player7-Report.json", "editor", True),
        ("Player7Control-Report.json", "editor", True),
        ("Play10-Report.json", "editor", False),
        ("Player7Control-Isolation.json", "emptyMods", False),
        ("Player7Control-Process.json", "assemblySha256", "C" * 64),
        ("Player7-Process.json", "sha256", "C" * 64),
        ("Player7-Process.json", "exitCode", None),
        ("Player7-Isolation.json", "root", "changed"),
        ("Player7-Files-after.json", "total", 1),
        ("Player7-Build.json", "platform", "Other"),
        ("Inputs/Play10-after.json", "packet", "C" * 64),
    )
    failures = [reject_scene(*entry) for entry in substitutions] + [reject_missing_class()]
    result = dict(accepted=normal["counts"], scenes=[r["file"] for r in valid_runs], inMemoryRejections=failures)
    (checks.EVIDENCE/"IndexInputTests.json").write_bytes((json.dumps(result, indent=2) + "\n").encode("utf8"))
    print("Rejected", len(failures), "in-memory substitutions")
