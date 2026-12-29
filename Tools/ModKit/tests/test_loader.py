"""Contract checks for authoring errors and multi-pack validation."""
import io
import json
import os
import subprocess
import sys
import struct
import tempfile
import unittest
import zipfile
import zlib
from pathlib import Path
from contextlib import redirect_stderr, redirect_stdout

from modkit.analysis import inspect, power_probe, read_json, analyze_survey
from modkit.identity import compare
from modkit.cli import main, runtime_zip
from modkit.diagnostics import ManifestReader, SyntaxProblem
from modkit.exports import snapshot
from modkit.report import render
from modkit.textures import png_size

from pack_fixtures import SOUNDING

ROOT = Path(__file__).resolve().parents[3]
EXAMPLES = ROOT / "Examples/Mods"


def fixture(name):
    return json.loads((EXAMPLES/name/"manifest.json").read_bytes())


def png(width=1, height=1, stream=None):
    def chunk(name, payload):
        return struct.pack(">I",len(payload))+name+payload+struct.pack(">I",zlib.crc32(name+payload))
    header = struct.pack(">IIBBBBB",width,height,8,6,0,0,0)
    payload = zlib.compress(b"\x00\x11\x22\x33\xff" if stream is None else stream)
    return b"\x89PNG\r\n\x1a\n"+chunk(b"IHDR",header)+chunk(b"IDAT",payload)+chunk(b"IEND",b"")


class TestReader(unittest.TestCase):
    def test_positions_and_escaped_keys(self):
        reader = ManifestReader('{\r\n "recipes": [\n   {"id":"x\\u003a1", "t":0.4}\r\n ]}')
        self.assertEqual("x:1", reader.read()["recipes"][0]["id"])
        self.assertEqual((3,4), reader.position(("recipes",0,"missing")))
        self.assertEqual((3,5), reader.position(("recipes",0,"id")))

    def test_invalid_inputs(self):
        for text in ['{"x":1,"\\u0078":2}',"1 2","[0,]","[1e400]",'{"a":"\\udfff"}',
                     '{"z":-Infinity}', "[true false]", "]","["*13+"]"*13,"", "NaN", "1"*5000]:
            with self.subTest(text=text[:40]), self.assertRaises(SyntaxProblem):
                ManifestReader(text).read()
        self.assertIsInstance(ManifestReader("["*12+"]"*12).read(), list)

    def test_png_container_and_deflate(self):
        self.assertEqual((1,1),png_size(png()))
        data = png()
        for image in [png(0),png(2049),png(1,2),data+b"x",data[:44],data[:-1]+b"_",
                      png(stream=b"\x05"+b"x"*4),png(stream=b"x"*1000000)]:
            with self.assertRaises(ValueError):
                png_size(image)


class TestPack(unittest.TestCase):
    def setUp(self):
        tmp = ROOT/"Library/ModSystemValidation/ToolTemp"
        tmp.mkdir(parents=True,exist_ok=True)
        self.sandbox = tempfile.TemporaryDirectory(dir=tmp)
        self.addCleanup(self.sandbox.cleanup)
        self.root = Path(self.sandbox.name)
        self.folder = self.root/"example"
        self.folder.mkdir()
        self.path = self.folder/"manifest.json"
        self.pack = fixture("ironworks")

    def write(self, pack=None):
        self.path.write_text(json.dumps(self.pack if pack is None else pack, indent=2,ensure_ascii=False),encoding="utf8")

    def check(self, *others):
        self.write()
        return inspect([self.folder,*others])

    def codes(self, *others):
        return [i["code"] for i in self.check(*others).issues.entries]

    def call(self, *args):
        with redirect_stdout(io.StringIO()), redirect_stderr(io.StringIO()):
            return main(list(map(str,args)))

    def test_zip_profiler_and_sounding(self):
        direct = inspect([SOUNDING])
        self.assertEqual(0, direct.status(strict=True))
        self.assertEqual(52, direct.report["images"]["files"])
        self.assertEqual(2451840, direct.report["images"]["pixels"])
        self.assertEqual(22, sum(direct.report["researchSlots"].values()))
        self.assertEqual(93, sum(direct.report["definitions"].values()))
        self.assertEqual(17, direct.report["saveSchema"])
        pack = direct.issues.packs["sounding"]
        z = runtime_zip(pack)
        self.assertEqual(z, runtime_zip(pack))
        out = self.root/"fresh.zip"
        out.write_bytes(z)
        with zipfile.ZipFile(out) as archive:
            self.assertEqual(53,len(archive.namelist()))
            self.assertIsNone(archive.testzip())
        self.assertEqual(direct.profile, inspect([out]).profile)

    def test_png_sharing_and_reference_spelling(self):
        self.pack["items"] = [dict(id=f"ironworks:item/i{i}",displayName="금속",template="base:item/iron",
                                   maxStack=10,texture="tile.png") for i in range(3)]
        (self.folder/"tile.png").write_bytes(png())
        result = self.check()
        self.assertFalse(result.issues.has_errors())
        self.assertEqual(1,result.report["images"]["files"])
        self.pack["items"][1]["texture"]="Tile.png"
        self.assertIn("PNG_INVALID", self.codes())

    def test_reject_unsafe_or_ambiguous_archives_without_extraction(self):
        path = self.root/"bad.zip"
        for illegal in ["pack/../z", "pack/./z", "pack//z", "pack/c:stream", "pack/CON.png", "pack/PRN",
                        "pack/Manifest.json", "other/manifest.json", "readme.md","pack\\readme", "/abs", "pack/z."]:
            with zipfile.ZipFile(path, "w") as archive:
                archive.writestr("pack/manifest.json",json.dumps(self.pack))
                archive.writestr(illegal,b"")
            if illegal == "pack\\readme":
                # Windows normalizes separators when writing ZIP entries. Mutate both names on disk.
                path.write_bytes(path.read_bytes().replace(b"pack/readme", b"pack\\readme"))
            with self.subTest(name=illegal):
                self.assertTrue(inspect([path]).issues.has_errors())
        with zipfile.ZipFile(path,"w") as archive:
            archive.writestr("pack/manifest.json",json.dumps(self.pack))
            info = zipfile.ZipInfo("pack/link")
            info.create_system = 3
            info.external_attr = 0o120777 << 16
            archive.writestr(info, "target")
        self.assertTrue(inspect([path]).issues.has_errors())
        self.assertFalse((self.root/"pack").exists())
        self.assertFalse((self.root/"z").exists())

    def test_invalid_utf8_bom_size_and_duplicate_fields(self):
        self.path.write_bytes(b"\xef\xbb\xbf" + json.dumps(self.pack).encode())
        self.assertFalse(inspect([self.path]).issues.has_errors())
        for raw,code in [(b"\xff","ENCODING"),(b" "*262145,"SOURCE"),(b'{"id":1,"id":2}',"JSON")]:
            self.path.write_bytes(raw)
            self.assertEqual(code,inspect([self.path]).issues.entries[0]["code"])

    def test_empty_directories_cannot_be_descendants_of_files(self):
        path = self.root/"collision.zip"
        for child in ("pack/manifest.json/empty/","pack/MANIFEST.JSON/dir/","pack/notes/inside/"):
            with zipfile.ZipFile(path,"w") as archive:
                archive.writestr("pack/manifest.json",json.dumps(self.pack))
                archive.writestr("pack/notes",b"annotation")
                archive.writestr(child,b"")
            with self.subTest(child=child):
                result = inspect([path])
                self.assertEqual(1,result.status())
                self.assertIn("충돌",result.issues.entries[0]["message"])

    def test_pack_folder_collisions_warn_without_changing_runtime_ids(self):
        paths=[]
        for folder,key in [("pack","ironworks"),("PACK","automation")]:
            path = self.root/(key+".zip")
            paths.append(path)
            with zipfile.ZipFile(path,"w") as archive:
                archive.writestr(folder+"/manifest.json",json.dumps(fixture(key)))
                archive.writestr(folder+"/empty/",b"")
        check=inspect(paths)
        self.assertEqual(0,check.status())
        self.assertEqual(1,check.status(strict=True))
        self.assertEqual(["INSTALL_FOLDER"],[i["code"] for i in check.issues.entries])
        saved=self.root/"new"
        self.assertEqual(2,snapshot(saved,check,sources=paths))
        recovered=inspect([], [saved/"Mods"])
        self.assertEqual(0,recovered.status(strict=True))
        self.assertEqual(recovered.profile,check.profile)

    def test_malformed_baseline_differs_from_invalid_profile(self):
        self.write()
        base=self.root/"profile.json"
        out=self.root/"failure.json"
        for raw in ("{", '{"format":1,"format":1}'):
            base.write_text(raw,encoding="utf8")
            self.assertEqual(2,self.call("check",self.path,"--against",base,"--json",out))
            self.assertFalse(out.exists())
        base.write_text("{}",encoding="utf8")
        self.assertEqual(1,self.call("check",self.path,"--against",base,"--json",out))
        self.assertEqual("PROFILE_INVALID",read_json(out)["issues"][0]["code"])

    def test_field_location(self):
        del self.pack["recipes"][0]["id"]
        issue = self.check().issues.entries[0]
        self.assertEqual(("SCHEMA_REQUIRED","$.recipes[0].id"), (issue["code"],issue["path"]))
        self.assertTrue(issue["line"] and issue["column"])
        self.assertTrue(issue["file"].endswith("manifest.json"))

    def test_cross_pack_declaration(self):
        self.pack["recipes"][0]["building"]="foundry:building/press"
        self.assertIn("UNKNOWN_KEY", self.codes())
        self.assertIn("HIDDEN_DEPENDENCY", self.codes(EXAMPLES/"foundry"))
        self.pack["dependencies"]=[{"id":"foundry","version":"1.0.0"}]
        self.assertNotIn("HIDDEN_DEPENDENCY", self.codes(EXAMPLES/"foundry"))
        self.pack["dependencies"][0]["version"]="1.1.0"
        self.assertIn("DEPENDENCY_VERSION", self.codes(EXAMPLES/"foundry"))
        self.assertIn("DUPLICATE_PACK", self.codes(EXAMPLES/"ironworks"))

    def test_cycle_reports_route(self):
        recipes,studies=self.pack["recipes"],self.pack["researches"]
        for name in ("a","b"):
            r = f"ironworks:recipe/{name}"
            recipes.append(dict(recipes[0],id=r))
            studies.append(dict(studies[0],id=f"ironworks:research/{name}",unlocks=[r]))
        for i,study in enumerate(studies):
            study["prerequisites"]=[studies[(i+1)%len(studies)]["id"]]
        result=self.check()
        issue=next(i for i in result.issues.entries if i["code"]=="RESEARCH_CYCLE")
        self.assertTrue(all(row["id"] in issue["message"] for row in studies))

    def test_fuel_and_slots(self):
        def incoming(n):
            return {"itemStorage":{"slots":n,"filterEditable":True},"droneStation":{"rangeInChunks":1,"droneSlots":10},
                    "powerGeneration":{"maximumGeneration":20,"fuelStorage":{"slots":1,"beltOutput":False,
                    "fuels":[{"item":"base:item/drone","energyPerItem":9}]}}}
        building=dict(id="ironworks:building/power",template="base:building/coal_generator",displayName="전기",
                      materials=[{"item":"base:item/iron","amount":1}],features=incoming(110))
        self.pack["buildings"]=[building]
        self.assertTrue({"FUEL","STORAGE_SLOTS"}.issubset(self.codes()))
        building["features"]=incoming(109)
        building["features"]["powerGeneration"]["fuelStorage"]["fuels"][0]["item"]="base:item/coal"
        self.assertFalse(self.check().issues.has_errors())

    def test_research_global_slots(self):
        self.pack["items"]=[dict(id=f"ironworks:item/a{i}",maxStack=1,displayName=f"원료 {i}",template="base:item/stone")
                            for i in range(59)]
        self.pack["researches"][0]["ingredients"]=[dict(item=i["id"],amount=1) for i in self.pack["items"]]
        self.assertIn("RESEARCH_SLOTS",self.codes())
        self.pack["researches"][0]["ingredients"].pop()
        self.assertNotIn("RESEARCH_SLOTS",self.codes())

    def test_mixed_fluids_and_limits(self):
        recipe = self.pack["recipes"][0]
        recipe["fluidIngredients"]=[dict(fluid="base:fluid/water",amount=101)]
        recipe["fluidOutputs"]=[dict(fluid="base:fluid/steam",amount=100)]
        limits = self.check().report["fluids"][recipe["id"]]
        self.assertEqual(200,limits["inputCapacity"]["base:fluid/water"])
        recipe["fluidOutputs"][0]["fluid"]="base:fluid/water"
        limits = self.check().report["fluids"][recipe["id"]]
        self.assertEqual(101,limits["inputCapacity"]["base:fluid/water"])
        recipe["fluidOutputs"][0]["amount"]=101
        self.assertIn("STACK",self.codes())

    def test_behavior_and_research_gate(self):
        self.pack=fixture("automation")
        self.pack["buildings"][1]["behavior"]["when"][1]["type"]="outputAtLeast"
        result = self.check()
        self.assertEqual(0,result.status())
        self.assertEqual(1,result.status(strict=True))
        self.assertIn("START_CONDITION",self.codes())
        self.pack["buildings"][1].pop("requiredResearch")
        self.assertIn("REWARD_OWNER",self.codes())

    def test_no_implicit_overwrite_or_zip_on_failure(self):
        self.write()
        baseline = self.root/"baseline.json"
        self.assertEqual(0,self.call("check",self.path,"--profile",baseline))
        before = baseline.read_bytes()
        self.assertEqual(2,self.call("check",self.path,"--profile",baseline))
        self.assertEqual(before,baseline.read_bytes())
        self.assertEqual(0,self.call("check",self.path,"--against",baseline))
        self.assertEqual(3,self.call("check","--base-only","--against",baseline))
        self.path.write_text("{}",encoding="utf8")
        self.assertEqual(1,self.call("check",self.path,"--zip",self.root/"bad.zip"))
        self.assertFalse((self.root/"bad.zip").exists())

    def test_snapshot_round_trip_omits_unreferenced_files_and_keeps_exact_bytes(self):
        self.write()
        original=self.path.read_bytes()
        (self.folder/"unused.png").write_bytes(b"unrelated")
        sources=[self.path,SOUNDING]
        result=inspect(sources)
        self.path.write_text("{}", encoding="utf8")
        dest=self.root/"set"
        self.assertEqual(54,snapshot(dest,result,sources=sources))
        self.assertEqual(original,(dest/"Mods/ironworks/manifest.json").read_bytes())
        self.assertFalse((dest/"Mods/ironworks/unused.png").exists())
        self.assertEqual(54,len(read_json(dest/"Contents.json")["files"]))
        self.assertEqual(result.profile,inspect([], [dest/"Mods"]).profile)
        self.assertEqual(0,self.call("check","--mods",dest/"Mods","--against",dest/"Profile.json"))
        with self.assertRaises(ValueError):
            snapshot(dest,result,sources=sources)
        self.assertEqual(1,self.call("check",self.path,"--snapshot",self.root/"failed"))
        self.assertFalse((self.root/"failed").exists())

    def test_snapshot_and_reports_stay_outside_the_input(self):
        self.write()
        for rel in ["Mods","Saves","slot-01.sav","manifest.json","example/out"]:
            out=self.root/rel
            self.assertEqual(2,self.call("check",self.path,"--snapshot",out))
            self.assertFalse(out.exists())
        self.assertEqual(2,self.call("check","--mods",self.root,"--json",self.root/"report.json"))
        self.assertEqual(2,self.call("check",self.path,"--zip",self.folder/"out.zip"))
        self.assertEqual(2,self.call("check","--base-only","--snapshot",self.root/"empty"))
        self.assertFalse((self.root/"report.json").exists())
        self.assertFalse((self.folder/"out.zip").exists())

    def test_no_output_in_game_directory_names_when_selecting_one_pack(self):
        for folder in ("Mods","saVes"):
            parent = self.root/folder
            pack = parent/"chosen"
            pack.mkdir(parents=True)
            (pack/"manifest.json").write_text(json.dumps(self.pack),encoding="utf8")
            self.assertEqual(2,self.call("check",pack,"--snapshot",parent/"MySet"))
            self.assertEqual(2,self.call("check",pack,"--json",parent/"Check.json"))
            self.assertEqual(2,self.call("power",40,50,"--ratio",0.8,"--json",parent/"Power.json"))
            self.assertEqual([pack],list(parent.iterdir()))

    def test_untrusted_diagnostics_do_not_escape_payload(self):
        bad="</script><script>alert(42)</script>"
        self.pack[bad]=True
        html = render(self.check())
        self.assertNotIn(bad,html)
        self.assertIn("connect-src 'none'",html)
        self.assertEqual(2,html.count("</script>"))

    def test_repeated_html_uses_the_same_key_order_across_processes(self):
        self.write()
        files = []
        for seed in ("17","214"):
            target = self.root/(seed+".html")
            subprocess.run([sys.executable,"-B","-X","utf8",str(ROOT/"Tools/ModKit"),
                            "check",str(self.path),"--html",str(target)],capture_output=True,
                           env=dict(os.environ,PYTHONHASHSEED=seed),check=True,timeout=30)
            files.append(target.read_bytes())
        self.assertEqual(files[0],files[1])

    def test_power_budget(self):
        probe=power_probe(40,[36,14],.8)
        self.assertEqual([True,True,True],[r["eligible"] for r in probe["rows"]])
        self.assertFalse(probe["sensitive"])
        self.assertTrue(all(r["startRatio"] == r["threshold"] for r in probe["rows"]))
        self.assertAlmostEqual(.7999999523162842,probe["rows"][0]["ratio"])
        self.assertFalse(power_probe(41,[36,14],.8)["sensitive"])
        clamped = power_probe(40,[36,14],.8,[60])["rows"][0]
        self.assertEqual(.1,clamped["effectiveSeconds"])
        self.assertEqual(probe["rows"][0]["ratio"],clamped["ratio"])

    def test_filename_safeguards(self):
        self.write()
        for name in ("save.sav", "manifest.json", "disabled-mods.json", "script.ps1"):
            out = self.root/name
            self.assertEqual(2,self.call("check",self.path,"--profile",out))
            self.assertFalse(out.exists())
            with self.assertRaises(ValueError):
                read_json(out)
        out = self.root/"same.json"
        self.assertEqual(2,self.call("check",self.path,"--profile",out,"--json",out))
        self.assertEqual(2,self.call("check",self.path,"--pack-id","ironworks"))
        self.assertEqual(2,self.call("check",self.path,"--json",out,"--zip",self.root/"data.zip","--pack-id","other"))
        self.assertFalse(out.exists())
        self.pack=json.loads(json.dumps(self.pack).replace("ironworks","aux"))
        data=self.check()
        self.assertEqual(0,data.status())
        with zipfile.ZipFile(io.BytesIO(runtime_zip(data.issues.packs["aux"]))) as z:
            self.assertEqual(["pack-aux/manifest.json"],z.namelist())
        self.pack=json.loads(json.dumps(self.pack).replace("aux","pack_aux"))
        with zipfile.ZipFile(io.BytesIO(runtime_zip(self.check().issues.packs["pack_aux"]))) as z:
            self.assertEqual(["pack_aux/manifest.json"],z.namelist())

    def test_numeric_warning_reaches_profile(self):
        self.pack["recipes"][0]["craftTime"]=0.5
        before=self.check()
        legacy=dict(before.profile, format="planetminer-mod-profile-v1")
        self.assertEqual("invalid",compare(legacy, before.profile)["status"])
        self.path.write_bytes(self.path.read_bytes().replace(b'"craftTime": 0.5',b'"craftTime": 0.4999999999999999723'))
        after=inspect([self.path])
        self.assertIn("DIGEST_UNCERTAIN",[i["code"] for i in after.issues.entries])
        self.assertEqual("uncertain",compare(before.profile,after.profile)["status"])

    def test_weight_precision_and_draw_resolution_are_distinct(self):
        self.pack=fixture("volcanic")
        (self.folder/"ash.png").write_bytes(png())
        for weights,expected in [([1000000,.001],"WEIGHT_PRECISION"),([1000000,.0625,999998],"WEIGHT_UNREACHABLE")]:
            self.pack["biomes"][0]["floorVariants"]=[{"texture":"ash.png","weight":v} for v in weights]
            data=self.check()
            self.assertEqual(0,data.status())
            self.assertEqual(1,data.status(strict=True))
            self.assertIn(expected,[i["code"] for i in data.issues.entries])
            self.assertEqual(set(),data.catalog.excluded_biomes)

    def test_survey_requires_the_same_combination_and_complete_unique_cells(self):
        data=inspect([SOUNDING])
        counts={k:int(k!="sounding:fluid/brine") for k in data.catalog.resources}
        sample=dict(format="planetminer-survey-v1",tables=data.report["tables"],
                    digests={k:v["digest"] for k,v in data.profile["packs"].items()},
                    samples=[dict(seed=11,radius=1,counts=counts)])
        def survey(row):
            return analyze_survey(row,data.profile,data.report["tables"],data.catalog)
        self.assertEqual(["sounding:building/intake"],survey(sample)[0]["placementBlocked"])
        self.assertEqual([],survey(sample)[0]["limited"])
        for change in [dict(tables={}),dict(digests={}),dict(samples=sample["samples"]*2),
                       dict(samples=[dict(seed=1,radius=0,counts={})]),
                       dict(samples=[dict(seed=1,radius=0,counts={k:1000 for k in counts})])]:
            with self.assertRaises(ValueError):
                survey({**sample, **change})


if __name__=="__main__":
    unittest.main()
