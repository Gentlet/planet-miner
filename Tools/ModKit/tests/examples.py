"""Produce the report set using only the two explicit sources and staged regression examples."""
import csv
import json
from pathlib import Path
import subprocess
import sys

from pack_fixtures import FIXTURES, SOUNDING

TOOL = Path(__file__).resolve().parents[1]
ROOT = TOOL.parents[1]
LAB = Path("Library/ModSystemValidation/ToolTemp/LoaderCases")
DEFAULT = LAB.parent/"Examples"


def run(destination):
    if Path.cwd()!=ROOT:
        raise ValueError("Run from the workspace root.")
    calls = []
    out = destination
    records = out/"Evidence"
    records.mkdir(parents=True, exist_ok=True)
    def execute(*args, expect=0):
        args = list(map(str,args))
        test = subprocess.run([sys.executable,"-B","-X","utf8","Tools/ModKit",*args],
                              capture_output=True,text=True,encoding="utf-8",timeout=60)
        calls.append(dict(arguments=args,status=test.returncode,stdout=test.stdout,stderr=test.stderr))
        if test.returncode!=expect:
            raise ValueError(str(calls[-1]))
        print(test.returncode, test.stdout.strip().splitlines()[0])

    def load(file):
        return json.loads((out/file).read_bytes())

    def show(name, *args, profile=False, status=0):
        extra = ["--profile",out/(name+".profile.json")] if profile else []
        execute("check",*args,"--json",out/(name+".json"),"--html",out/(name+".html"),*extra,expect=status)

    execute("check","--base-only","--profile",records/"Base.profile.json")
    show("Condensate","Tools/ModKit/Examples/Mods/condensate","--strict",profile=True)
    show("Atlases","--mods",LAB/"atlases/Mods")
    show("Sounding",SOUNDING,"--survey",FIXTURES/"sounding-survey.json","--strict",profile=True)
    show("Combined",SOUNDING,"--mods","Examples/Mods","--survey",FIXTURES/"combined-survey.json",
         "--against",out/"Sounding.profile.json","--strict",profile=True,status=3)
    execute("diff",out/"Sounding.profile.json",out/"Combined.profile.json","--json",records/"Changes.json",expect=3)
    execute("check",LAB/"sounding/Mods/sounding","--against",out/"Sounding.profile.json","--strict")
    show("Diagnostics","--mods",LAB/"missing_id/Mods",status=1)
    show("Cycle","--mods",LAB/"research_cycle/Mods",status=1)
    show("Blocked","Examples/Mods/foundry","--without","foundry:item/zinc_ore","--strict",status=1)
    show("FirstBatch","--mods",LAB/"empty_output_start/Mods","--strict",status=1)
    execute("check","--mods",LAB/"half/Mods","--profile",records/"Half.profile.json")
    show("Precision","--mods",LAB/"precise/Mods","--against",records/"Half.profile.json",status=3)
    execute("power",40,36,14,"--ratio",.8,"--tick",.1,"--tick",.0625,"--tick",.05,
            "--tick",60,"--json",out/"Power.json")
    for key in ("narrow","ordered","hidden_dependency","intake_power"):
        execute("check","--mods",LAB/key/"Mods","--strict","--json",records/(key+".json"),expect=1)
    extra = ["--without", "sounding:fluid/brine"]
    for item in ("amber","quartz","shale"):
        extra += ["--without","sounding:item/"+item]
    execute("check",SOUNDING,"--strict",*extra,"--json",records/"Synthetic.json")
    execute("check","--base-only","--against",out/"Sounding.profile.json","--json",records/"Disabled.json",expect=3)
    if load("Combined.json")["comparison"]!=load("Evidence/Changes.json"):
        raise ValueError("difference reports disagree")
    if load("Precision.json")["comparison"]["status"]!="uncertain":
        raise ValueError("numeric source ambiguity")
    counts={}
    for name in ("Sounding","Combined"):
        report=load(name+".json")
        flow=report["progression"]
        rows=report["survey"]
        observations = json.loads((FIXTURES/"observations.json").read_bytes())
        if {k:v["digest"] for k,v in report["packs"].items()}!=observations[name.lower()]["digests"]:
            raise ValueError(name+" digests")
        stats = dict(definitions=report["definitions"],images=report["images"],issues=report["counts"],
                     research=len(flow["researchOrder"]),slots=sum(report["researchSlots"].values()),
                     blocked=len(flow["blocked"]),reachable=len(flow["reachable"]),unused=flow["unused"])
        for radius in (1,4):
            sample=[row for row in rows if row["radius"]==radius]
            stats[str(radius)]=dict(total=len(sample),missing=[s["seed"] for s in sample if s["missing"]],
                frequency={key:sum(s["counts"][key]>0 for s in sample) for key in sample[0]["counts"]},
                placement={str(s["seed"]):s["placementBlocked"] for s in sample if s["placementBlocked"]},
                limited={str(s["seed"]):s["limited"] for s in sample if s["limited"]})
        counts[name]=stats
    with (FIXTURES/"starting-regions.csv").open(encoding="utf-8-sig",newline="") as f:
        previous={int(row["seed"]):row for row in csv.DictReader(f)}
    compared=0
    for row in load("Sounding.json")["survey"]:
        if row["radius"]!=1:
            continue
        for name,amount in row["counts"].items():
            if int(previous[row["seed"]][name.split("/")[-1]])!=amount:
                raise ValueError("previous cell count "+name)
            compared+=1
    if compared!=144:
        raise ValueError(str(compared))
    counts["previousCellCountsMatched"]=compared
    for name, data in [("Commands",calls),("Statistics",counts)]:
        with (records/(name+".json")).open("x",encoding="utf-8") as f:
            json.dump(data,f,ensure_ascii=False,indent=2,allow_nan=False)
    print(f"{len(calls)} invocations / {compared} resource counts matched")


if __name__=="__main__":
    run(Path(sys.argv[1]) if len(sys.argv)>1 else DEFAULT)
