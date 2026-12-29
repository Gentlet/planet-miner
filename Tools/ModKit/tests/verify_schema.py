"""Independent Draft 7 check for the staged differential fixtures, outside the portable runtime."""
from importlib.metadata import version
import json
from pathlib import Path
import sys

TOOL = Path(__file__).resolve().parents[1]
ROOT = TOOL.parents[1]
LAB = ROOT/"Library/ModSystemValidation/ToolTemp/LoaderCases"
sys.path.insert(0, str(ROOT/"Library/ModKitValidation/SchemaCheck/Packages"))
sys.path.insert(0, str(TOOL))
from jsonschema import Draft7Validator
from modkit.schema import validate
from modkit.exports import encode


def run(offline=False):
    data = json.loads((TOOL/"manifest.schema.json").read_bytes())
    Draft7Validator.check_schema(data)
    validator = Draft7Validator(data)
    records = []
    cases = json.loads((LAB/"cases.json").read_bytes())
    observations = {} if offline else json.loads((LAB/"observations.json").read_bytes())
    if not offline and observations.keys() != cases.keys():
        raise ValueError("The Unity observations must cover the whole matrix.")
    for case in cases:
        unity = observations.get(case,{}).get("accepted")
        entries = []
        for path in sorted((LAB/case/"Mods").glob("*/manifest.json")):
            manifest = json.loads(path.read_bytes())
            failures = list(validator.iter_errors(manifest))
            local = []
            validate(manifest, lambda *args: local.append(args[1]))
            entries.append(dict(pack=path.parent.name, draft7=[e.validator for e in failures], modkit=local))
        if not entries:
            raise ValueError("Missing staged pack in "+case)
        accepted = all(not row["draft7"] for row in entries)
        structure = all(not row["modkit"] for row in entries)
        if not accepted and (unity or structure):
            raise ValueError(f"Schema rejected a valid example or a rule is missing locally. {case}")
        records.append(dict(case=case, accepted=accepted, structure=structure, unity=unity, entries=entries))
    mismatches = [r["case"] for r in records if r["accepted"]!=r["structure"]]
    if set(mismatches)!={"stack_fraction","too_many_bytes","translation_too_long","translation_pack_too_long"}:
        raise ValueError(f"Review custom byte/token checks. {mismatches}")
    return dict(library=version("jsonschema"),draft=7,metaSchema=True,cases=len(records),
                manifests=sum(len(row["entries"]) for row in records),
                accepted=sum(row["accepted"] for row in records),
                extraChecks=mismatches, casesDetail=records)


if __name__=="__main__":
    result=run("--offline" in sys.argv[2:])
    with Path(sys.argv[1]).open("xb") as f:
        f.write(encode(result))
    print({k:v for k,v in result.items() if k!="casesDetail"})
