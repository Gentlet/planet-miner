"""Exercise the local report in a dedicated headless browser. No installed user profile is used."""
import argparse
import json
import os
import struct
import sys
from pathlib import Path
from tempfile import TemporaryDirectory
from playwright.sync_api import sync_playwright


POWER_TICKS = (0.1, 0.0625, 0.05, 1/60)


def power_boundary_cases(page):
    from modkit.analysis import power_probe

    def neighbor(value, offset):
        bits = struct.unpack("<I", struct.pack("<f", value))[0]
        return struct.unpack("<f", struct.pack("<I", bits+offset))[0]

    half, eighty, large = 0.001953125, 0.00146484375, 524288
    small_fuel = 0.0010000003967434168
    cases = [
        ("eighty", [40], [], [36, 14], .8),
        ("below-eighty", [neighbor(40, -1)], [], [36, 14], .8),
        ("rounded-energy-full", [neighbor(28, -1)], [], [5, 23], 1),
        ("full", [28], [], [5, 23], 1),
        ("passive-priority", [40, 20], [100], [20], 1),
        ("fuel-proportional", [40], [50, 100], [100], 1),
        ("small-fuel-short", [1e6], [small_fuel], [1e6, neighbor(small_fuel, 1)], 1),
        ("small-fuel-full", [1e6], [small_fuel], [1e6, small_fuel], 1),
        ("small-passive-short", [1e6, neighbor(.001220703125, -1)], [], [1e6, .001220703125], 1),
        ("small-fuel-surplus", [1e6], [small_fuel], [1e6, neighbor(small_fuel, -1)], 1),
    ]
    for offset in (-1, 0, 1):
        cases.extend((
            (f"half-midpoint-{offset}", [large, 524287.96875], [],
             [large] * 3 + [524287.96875, .029296875, neighbor(half, offset)], .5),
            (f"half-remainder-{offset}", [large, 524287.96875, half], [],
             [large] * 4 + [half, neighbor(half, offset)], .5),
            (f"eighty-midpoint-{offset}", [838860.75, 838860.75, .03125, .0234375, .0048828125, eighty],
             [neighbor(eighty, offset)], [large] * 4, .8),
        ))
    supply = page.get_by_label("공급", exact=True)
    fuel = page.get_by_label("연료 발전", exact=True)
    demand = page.get_by_label("수요", exact=True)
    ratio = page.get_by_label("하한", exact=True)
    page.get_by_text("발전기와 소비자별 틱 에너지", exact=True).click()
    observations = {}
    for name, passive, fueled, loads, threshold in cases:
        for field, text in ((supply, ", ".join(map(str, passive))), (fuel, "， ".join(map(str, fueled))),
                            (demand, ", ".join(map(str, loads))), (ratio, str(100*threshold))):
            if field.input_value() != text:
                field.fill(text)
        expected = power_probe(passive[0], loads, threshold, POWER_TICKS, generators=passive[1:], fuel_generators=fueled)
        observed = page.evaluate(
            "([passive, fuel, loads, limit, ticks]) => powerProbe(passive, fuel, loads, limit, ticks)",
            [passive, fueled, loads, threshold, POWER_TICKS])
        fields = ("seconds", "ratio", "startRatio", "threshold", "generation", "allocations", "eligible")
        assert observed["rows"] == [{field:row[field] for field in fields} for row in expected["rows"]], name
        assert observed["sensitive"] == expected["sensitive"], name
        assert page.get_by_text("틱 간격에 따라", exact=False).count() == int(expected["sensitive"]), name
        status = page.locator("table.power-ratios tbody tr").all()
        energies = page.locator("table.energy-values tbody tr").all()
        assert len(status) == len(energies) == len(POWER_TICKS), name
        for row, cells, energy in zip(expected["rows"], status, energies):
            assert cells.locator("td").all_inner_texts()[1:] == [
                f"{row['ratio']:.10f}", f"{row['startRatio']:.10f}", f"{row['threshold']:.10f}",
                "하한 충족" if row["eligible"] else "대기"], name
            visible = energy.locator("td").all_inner_texts()[1:]
            values = [[float(piece) for piece in cell.split(", ")] if cell != "—" else [] for cell in visible]
            assert values == [row["generation"][:len(passive)], row["generation"][len(passive):], row["allocations"]], name
        assert page.locator("details.power-energies").evaluate("(details) => details.open"), name
        observations[name] = observed["rows"]
    invalid = [(supply, ""), (supply, "40,, 20"), (fuel, "1e309"), (fuel, "<img src=x>"),
               (demand, "0x10"), (demand, "40,"), (ratio, "100.01")]
    for field, bad in invalid:
        original = field.input_value()
        field.fill(bad)
        assert page.get_by_text("장치별 범위는", exact=False).count() == 1, bad
        assert page.locator("table.power-ratios").count() == 0, bad
        field.fill(original)
    for field, text in ((supply, "40"), (fuel, "50, 100"), (demand, "100"), (ratio, "100")):
        field.fill(text)
    page.get_by_text("발전기와 소비자별 틱 에너지", exact=True).click()
    return dict(cases=observations, invalidInputs=len(invalid))


def power_only(page, report, output, width):
    page.set_viewport_size({"width":width, "height":880})
    errors, requests = [], []
    page.on("pageerror", lambda error:errors.append(str(error)))
    page.on("console", lambda msg:errors.append(msg.text[:200]) if msg.type == "error" else None)
    page.on("request", lambda request:requests.append(request.url) if not request.url.startswith(("file:", "data:")) else None)
    page.goto(report.resolve().as_uri())
    page.locator("[data-view=power]").click()
    observations = power_boundary_cases(page)
    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    page.screenshot(path=output/f"{width}-power.png", full_page=True)
    assert not errors and not requests, (errors, requests)
    return dict(width=width, errors=errors, externalRequests=requests, **observations)


def run(page, report, out, width):
    page.set_viewport_size({"width":width, "height":880})
    errors, requests = [], []
    page.on("pageerror",lambda error:errors.append(str(error)))
    page.on("console",lambda msg:errors.append(msg.text[:200]) if msg.type=="error" else None)
    page.on("request",lambda request:requests.append(request.url[:80]) if not request.url.startswith(("file:", "data:")) else None)
    page.goto(report.resolve().as_uri())
    page.wait_for_selector("nav button",timeout=5000)
    checks = {}
    for name in ["summary", "network", "recipes", "research", "resources", "pictures", "power"]:
        page.locator("[data-view="+name+"]").click()
        if name == "network":
            checks["nodes"] = page.locator("select option").count()
            page.get_by_label("경로 검색").fill("sounding:building/beacon")
            assert page.locator(".focus code").inner_text()=="sounding:building/beacon"
            page.locator("button.edge").first.click()
            assert page.locator(".focus code").inner_text()!="sounding:building/beacon"
            page.get_by_text("이전",exact=True).click()
            assert page.locator(".focus code").inner_text()=="sounding:building/beacon"
            page.get_by_label("경로 검색").fill("sounding:fluid/brine")
            assert page.locator("button.edge").filter(has_text="sounding:building/intake").count()==1
            page.get_by_label("경로 검색").fill("sounding:building/beacon")
        elif name == "recipes":
            checks["recipes"] = page.locator(".card").count()
            page.locator("input[type=search]").fill("자이로")
            checks["search"] = page.locator(".card").count()
            assert 0 < checks["search"] < checks["recipes"]
            page.locator("input[type=search]").fill("")
            page.locator("select").select_option("sounding:building/calibrator")
            assert page.locator(".card").count() == 1
            page.locator("select").select_option("")
        elif name == "pictures":
            checks["sprites"] = page.locator(".gallery article").count()
            page.get_by_text("밝은 배경").click()
            assert page.locator(".gallery.light").count() == 1
            page.get_by_text("어두운 배경").click()
            page.locator("select").select_option("buildings")
            checks["footprints"] = page.locator(".footprint img").count()
            assert checks["footprints"] >= 14
        elif name == "research":
            checks["research"] = page.locator(".card").count()
        elif name == "resources":
            page.locator("select").select_option("4")
            checks["survey"] = page.locator("table.heat tbody tr").count()-1
            assert checks["survey"] == 16
            assert page.locator("td.zero").count() == 0
            page.locator("select").select_option("1")
            assert page.get_by_text("시드 11 / 자연 자원", exact=False).count() == 1
        elif name == "power":
            assert page.get_by_text("하한 충족",exact=True).count() == 4
            assert page.get_by_text("0.7999999523",exact=True).count() >= 2
            page.get_by_label("공급",exact=True).fill("39.999996185302734")
            assert page.get_by_text("대기",exact=True).count() == 4
            assert not page.get_by_text("틱 간격에 따라",exact=False).count()
            page.get_by_label("공급",exact=True).fill("40")
        page.evaluate("Promise.all([...document.images].map(i=>i.decode()))")
        assert page.evaluate("document.documentElement.scrollWidth <= innerWidth"), name
        if name in ("summary","network","recipes","pictures","resources","power"):
            page.evaluate("window.scrollTo(0,0)")
            page.screenshot(path=out/f"{width}-{name}.png")
    checks.update(width=width, errors=errors, externalRequests=requests)
    print(checks)
    assert not errors and not requests
    return checks


def diagnostics(context, directory, output):
    checks = []
    for name, required in [("Diagnostics","$.recipes[15].id"),("Cycle","RESEARCH_CYCLE"),
                           ("Blocked","FLOW_BLOCKED"),("FirstBatch","START_CONDITION"),
                           ("Precision","판정 보류")]:
        path = directory/(name+".html")
        page = context.new_page()
        page.set_viewport_size({"width":390,"height":880})
        errors, requests = [], []
        page.on("pageerror",lambda error:errors.append(str(error)))
        page.on("console",lambda msg:errors.append(msg.text[:200]) if msg.type=="error" else None)
        page.on("request",lambda r:requests.append(r.url[:100]) if not r.url.startswith(("file:","data:")) else None)
        page.goto(path.resolve().as_uri())
        page.wait_for_selector("nav button",timeout=5000)
        assert required in page.locator("main").inner_text(), name
        if name in ("Diagnostics","Cycle"):
            assert page.locator("nav button").count()==1
        else:
            page.locator("[data-view=network]").click()
            assert page.locator(".focus").count()==1
            page.locator("[data-view=summary]").click()
        assert page.evaluate("document.documentElement.scrollWidth <= innerWidth"), name
        if name in ("Diagnostics","Blocked"):
            page.screenshot(path=output/(name+".png"))
        assert not errors and not requests, (name,errors,requests)
        checks.append(dict(name=name,required=required,errors=errors,externalRequests=requests))
        page.close()
    return checks


def extensions(context, directory, output, width):
    page = context.new_page()
    page.set_viewport_size({"width":width,"height":880})
    errors, requests = [], []
    page.on("pageerror",lambda error:errors.append(str(error)))
    page.on("console",lambda msg:errors.append(msg.text[:200]) if msg.type=="error" else None)
    page.on("request",lambda r:requests.append(r.url[:100]) if not r.url.startswith(("file:","data:")) else None)
    page.goto((directory/"Condensate.html").resolve().as_uri())
    page.locator("[data-view=design]").click()
    assert page.get_by_text("Supply membranes",exact=True).count()==1
    assert page.get_by_text("납품",exact=False).count()
    table=page.locator("table").first
    ports=[]
    for index,(cell,face) in enumerate([("[0, 0]","서쪽"),("[0, 2]","북쪽"),("[2, 1]","동쪽"),("[1, 0]","남쪽")]):
        page.get_by_label("건물 회전").select_option(str(index))
        port=table.locator("tbody tr").first.inner_text()
        assert cell in port and face in port,port
        ports.append(port)
    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    page.screenshot(path=output/f"{width}-design.png")
    page.locator("[data-view=recipes]").click()
    assert page.locator(".card").count()==2
    page.locator("input[type=search]").fill("base:item/iron")
    assert page.locator(".card").count()==1
    card=page.locator(".card").inner_text()
    assert all(token in card for token in ["규산 세척","부산물","소모 없음","공정 조건","건물 조건"]),card
    assert "undefined" not in card
    page.locator("[data-view=power]").click()
    page.get_by_role("button",name="규산 세척 / 12 / 80%").click()
    assert page.get_by_label("하한",exact=True).input_value()=="80"
    page.get_by_role("button",name="여과막 압착 / 12 / 50%").click()
    assert page.get_by_label("하한",exact=True).input_value()=="50"
    page.locator("[data-view=network]").click()
    page.get_by_label("경로 검색").fill("condensate:goal/supply")
    assert page.locator(".edge").filter(has_text="condensate:goal/line").count()==1
    page.goto((directory/"Atlases.html").resolve().as_uri())
    page.locator("[data-view=pictures]").click()
    page.wait_for_function("Array.from(document.querySelectorAll('canvas')).every(c=>c.getContext('2d').getImageData(0,0,1,1).data[3]===255)")
    assert page.locator("canvas").count()==6
    page.get_by_label("규산 분말 타일 번호").select_option("15")
    page.get_by_label("규산 졸 타일 번호").select_option("46")
    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    page.screenshot(path=output/f"{width}-atlas.png")
    page.close()
    assert not errors and not requests, (errors,requests)
    return dict(width=width,rotations=ports,canvasCount=6,errors=errors,externalRequests=requests)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("report",type=Path)
    parser.add_argument("output",type=Path)
    parser.add_argument("--chrome", required=True)
    parser.add_argument("--power-only",action="store_true")
    parser.add_argument("--diagnostics",action="store_true")
    parser.add_argument("--extensions",action="store_true")
    args = parser.parse_args()
    args.output.mkdir(parents=True,exist_ok=False)
    temporary = Path(__file__).resolve().parents[3]/"Library/ModSystemValidation/ToolTemp"
    temporary.mkdir(parents=True,exist_ok=True)
    os.environ.update(TEMP=str(temporary), TMP=str(temporary), TMPDIR=str(temporary))
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
    with TemporaryDirectory(prefix="ModKitBrowser-", dir=temporary) as sandbox, sync_playwright() as playwright:
        context = playwright.chromium.launch_persistent_context(str(Path(sandbox)/"Profile"),
            headless=True, offline=True, executable_path=args.chrome,
            args=["--disable-background-networking","--disable-component-update","--no-first-run","--disable-sync",
                  "--disable-breakpad","--no-default-browser-check","--disk-cache-dir="+str(Path(sandbox)/"Cache")])
        try:
            observations = []
            for width in [1240,390]:
                page = context.new_page()
                check = power_only if args.power_only else run
                observations.append(check(page,args.report,args.output,width))
                page.close()
            if args.extensions:
                extra=[extensions(context,args.report.parent,args.output,width) for width in (1240,390)]
                (args.output/"extensions.json").write_text(json.dumps(extra,ensure_ascii=False,indent=2),encoding="utf-8")
            if args.diagnostics:
                extra=diagnostics(context,args.report.parent,args.output)
                (args.output/"diagnostics.json").write_text(json.dumps(extra,ensure_ascii=False,indent=2),encoding="utf-8")
                print("Checked",len(extra),"error/warning reports")
            output_name = "power.json" if args.power_only else "browser.json"
            (args.output/output_name).write_text(json.dumps(observations, indent=2),encoding="utf-8")
        finally:
            context.close()
