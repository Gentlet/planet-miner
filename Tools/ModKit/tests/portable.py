"""Verify the allowlisted ZIP and run its unpacked entry point in a fresh isolated directory."""
import argparse
from hashlib import sha256
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile

TOOL = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(TOOL))
from release import archive, contents, verify, ROOT
from pack_fixtures import FIXTURES, SOUNDING
from modkit.cli import encode
from modkit.sources import check_path, file_bytes

LAB = ROOT/"Library/ModSystemValidation/ToolTemp"


def require(ok, message):
    if not ok:
        raise ValueError(message)


def exercise(source):
    members = contents()
    raw = file_bytes(source,16*1024**2)
    verify(raw, members)
    require(archive(members)==raw, "Portable ZIP did not reproduce.")
    LAB.mkdir(parents=True,exist_ok=True)
    check_path(LAB,directory=True)
    work = Path(tempfile.mkdtemp(dir=LAB,prefix="portable-"))
    portable = work/"ModKit"
    portable.mkdir()
    with zipfile.ZipFile(io.BytesIO(raw)) as z:
        for name in members:
            target=portable/name
            target.parent.mkdir(parents=True,exist_ok=True)
            check_path(target.parent,directory=True)
            with target.open("xb") as f:
                f.write(z.read("ModKit/"+name))
            require(target.read_bytes()==members[name],name)
    report = dict(source=source.name,sha256=sha256(raw).hexdigest(),bytes=len(raw),members=len(members),
                  reproduced=True,unpacked=work.relative_to(ROOT).as_posix(),runs=[])
    environment = dict(os.environ, TEMP=str(work),TMP=str(work),TMPDIR=str(work),PYTHONDONTWRITEBYTECODE="1")
    def run(*args, code=0):
        # -I excludes user packages and PYTHONPATH. Only the unpacked directory supplies modkit.
        check=subprocess.run([sys.executable,"-I","-B","-X","utf8",str(portable),*map(str,args)],
                             cwd=work,env=environment,capture_output=True,encoding="utf-8",timeout=90)
        require(check.returncode==code,check.stdout+check.stderr)
        report["runs"].append(dict(args=[str(x).replace(str(ROOT),".") for x in args],code=code,
                                   output=check.stdout.replace(str(ROOT),".").splitlines()[:12]))
    def read(name):
        return json.loads((work/name).read_bytes())

    run("check","--base-only","--profile","base.json")
    require(read("base.json")["saveSchema"]==15,"base schema")
    run("check","--mods","ModKit/Examples/Mods","--strict","--profile","examples.json")
    require(read("examples.json")["saveSchema"]==18,"examples schema")
    run("check","ModKit/Examples/Mods/condensate","--strict","--json","condensate.json","--html","condensate.html")
    example=read("condensate.json")
    require(example["recipes"][0]["waitForOutputs"] and len(example["goals"])==2 and
            len(example["fluidPorts"]["condensate:building/washer"]["ports"])==3,"extended example")
    run("check",SOUNDING,"--survey",FIXTURES/"sounding-survey.json","--strict",
        "--profile","sound.json","--json","check.json","--zip","Runtime.zip","--html","check.html")
    run("check","Runtime.zip","--against","sound.json","--zip","Roundtrip.zip")
    require((work/"Runtime.zip").read_bytes()==(work/"Roundtrip.zip").read_bytes(),"runtime ZIP did not reproduce")
    compare=read("check.json")
    require("sounding" in compare["packs"] and len(compare["survey"])==32,"single pack")
    before = read("sound.json")
    require(before["saveSchema"]==17,"Sounding schema")
    run("check",SOUNDING,"--mods",ROOT/"Examples/Mods","--against","sound.json",
        "--survey",FIXTURES/"combined-survey.json","--profile","all.json","--json","all-check.json",
        "--snapshot","AllPacks",code=3)
    run("check","--mods","AllPacks/Mods","--strict","--against","AllPacks/Profile.json","--profile","copied.json")
    require(read("copied.json")==read("all.json"),"combination did not round-trip")
    index=read("AllPacks/Contents.json")
    expected={}
    for pack,row in read("all.json")["packs"].items():
        for name in ("manifest.json", *row["images"]):
            if pack=="sounding":
                with zipfile.ZipFile(SOUNDING) as original:
                    data=original.read("sounding/"+name)
            else:
                data=file_bytes(ROOT/"Examples/Mods"/pack/name,4*1024**2)
            expected[f"Mods/{pack}/{name}"]=sha256(data).hexdigest()
    actual={p.relative_to(work/"AllPacks").as_posix():sha256(file_bytes(p,4*1024**2)).hexdigest()
            for p in (work/"AllPacks/Mods").rglob("*") if p.is_file()}
    require(actual==expected==index["files"],"snapshot file list or SHA-256 mismatch")
    require(index["tables"]==read("all-check.json")["tables"],"snapshot table hashes")
    report["snapshotFiles"]=len(actual)
    report["snapshotChecksums"]=dict(sorted(actual.items()))
    other=read("all-check.json")
    require(len(other["packs"])==6 and other["comparison"]["status"]=="different","expected 6-pack difference")
    run("diff","sound.json","all.json","--json","delta.json",code=3)
    require(other["comparison"]==read("delta.json"),"diff disagrees with --against")
    run("diff","sound.json","sound.json")
    run("power",40,36,14,"--ratio",0.8,"--json","power.json")
    probe = read("power.json")
    require(not probe["sensitive"] and all(r["eligible"] for r in probe["rows"]) and
            probe["rows"][0]["ratio"] < probe["rows"][0]["startRatio"],"power rounding")
    invalid=work/"mutant"
    invalid.mkdir()
    copy=read("ModKit/Examples/Mods/ironworks/manifest.json")
    del copy["recipes"][0]["id"]
    (invalid/"manifest.json").write_bytes(encode(copy))
    run("check","mutant","--zip","bad.zip","--json","bad.json",code=1)
    require(not (work/"bad.zip").exists() and read("bad.json")["issues"][0]["path"]=="$.recipes[0].id",
            "failure did not prevent packaging")
    run("check","Runtime.zip","--profile","sound.json",code=2)
    require(before==read("sound.json"),"an existing profile changed")
    # The game only needs manifest.json and the referenced PNGs. Extract by these verified names.
    names=["manifest.json",*before["packs"]["sounding"]["images"]]
    runtime=work/"Mods/sounding"
    runtime.mkdir(parents=True)
    with zipfile.ZipFile(work/"Runtime.zip") as z, zipfile.ZipFile(SOUNDING) as original:
        expected=sorted("sounding/"+name for name in names)
        require(z.namelist()==expected and z.testzip() is None,"runtime ZIP has unexpected members")
        for name in names:
            raw=z.read("sounding/"+name)
            require(raw==original.read("sounding/"+name),name)
            with (runtime/name).open("xb") as output:
                output.write(raw)
            require((runtime/name).read_bytes()==raw,name)
    run("check","--mods","Mods","--strict","--against","sound.json","--profile","after.json")
    require(read("after.json")==before,"profile differs after extraction")
    recorded=json.loads((FIXTURES/"observations.json").read_bytes())
    for case,file in [("sounding","sound.json"),("combined","all.json")]:
        require({k:v["digest"] for k,v in read(file)["packs"].items()}==recorded[case]["digests"],case)
    files=[p for p in portable.rglob("*") if p.is_file()]
    require(len(files)==len(members) and all((portable/p).read_bytes()==d for p,d in members.items()),
            "Portable installation changed")
    report.update(runtimeFiles=len(names),runtimeSha256=sha256((work/"Runtime.zip").read_bytes()).hexdigest(),
                  identicalRuntimeInputs=True,matchedUnityDigests=["sounding","combined"],portableUnchanged=True)
    return report


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("source",type=Path)
    parser.add_argument("evidence",type=Path)
    args=parser.parse_args()
    result=exercise(args.source)
    with args.evidence.open("xb") as f:
        f.write(encode(result))
    print(result["sha256"],result["members"],"files /",len(result["runs"]),"runs /",result["runtimeFiles"],"runtime files")
