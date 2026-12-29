"""Run the standalone evidence index with an offline browser and an ephemeral local profile."""
from hashlib import sha256
import json
import os
from pathlib import Path
import tempfile
from urllib.parse import unquote

from playwright.sync_api import sync_playwright


ROOT = Path(__file__).resolve().parents[1]
INDEX = ROOT / "Verification.html"
OUT = ROOT / "Evidence" / "IndexBrowser"
LAB = ROOT.parent / "Library" / "ModSystemValidation" / "EvidenceTemp"
EDGE = Path(os.environ["ProgramFiles(x86)"]) / "Microsoft/Edge/Application/msedge.exe"
CHROME = Path(os.environ["ProgramFiles"]) / "Google/Chrome/Application/chrome.exe"
BROWSER = next(p for p in (EDGE, CHROME) if p.is_file())
REPORT = {"sha256": sha256(INDEX.read_bytes()).hexdigest(), "views": [], "offline": True}


def check_layout(page, name, screenshot=False):
    page.evaluate("async () => Promise.all([...document.images].map(i=>i.decode()))")
    width, scroll = page.evaluate("() => [innerWidth, document.documentElement.scrollWidth]")
    assert width == scroll, (width, scroll, name)
    REPORT["views"].append((width, name))
    if screenshot:
        page.evaluate("window.scrollTo(0,0)")
        page.screenshot(path=OUT / f"{width}-{name}.png", animations="disabled")


def check(page, width, height):
    page.set_viewport_size({"width":width, "height":height})
    page.goto(INDEX.as_uri(), wait_until="load")
    counts = page.evaluate("data.counts")
    groups = page.evaluate("data.groups.length")
    cases = page.evaluate("data.history.length")
    assert int(page.inner_text("#gameCount").replace(",","")) == counts["Verified-Game"]
    assert int(page.inner_text("#otherCount")) == counts["Verified-External"]
    assert page.locator("#groups details").count() == groups and groups >= 71
    assert page.locator("#records details").count() == cases and cases > 0
    check_layout(page, "priorities", True)
    for n, size in enumerate((9, 5, 3, 1)):
        page.locator("#priorities button").nth(n).click()
        assert page.locator("#tasks article").count() == size
    page.locator("#priorities button").nth(0).click()
    for i in range(9):
        page.locator("#tasks button").nth(i).click()
        assert page.locator("#groups details[open]").count() == 1
        assert page.locator("#groups details").count() == 1
        page.locator('[data-to="work"]').click()
    page.locator('[data-to="tests"]').click()
    page.fill("#query", "InvalidSlotCalculation")
    assert page.locator("#groups li").count() >= 2
    page.locator("#groups details").first.evaluate("d=>d.open=true")
    check_layout(page, "tests")
    page.fill("#query", "")
    page.select_option("#kind", label="별도 검증")
    assert page.locator("#groups li").count() == counts["Verified-External"]
    page.fill("#query", "not_in_any_test_453682")
    assert page.locator("#groups details").count() == 0
    page.select_option("#kind", value="")
    page.fill("#query", "")
    page.locator('[data-to="old"]').click()
    page.fill("#past", "WarningsMatchPublishedVariantIntervalsAndSeededLayout")
    assert page.locator("#records details").count() >= 2
    page.locator("#records details").first.evaluate("d=>d.open=true")
    check_layout(page, "regressions")
    page.fill("#past","")
    page.locator('[data-to="map"]').click()
    for mixture, radius, gaps in [("sounding","1",7), ("combined","1",4), ("combined","4",0), ("sounding","4",0)]:
        page.select_option("#mix", value=mixture)
        page.select_option("#radius", value=radius)
        assert page.locator("#seeds article").count() == 16
        assert page.locator("#seeds .missing").count() == gaps
        check_layout(page, f"{mixture}-{radius}", width > 1000 and mixture=="sounding" and radius=="1")
    page.locator('[data-to="play"]').click()
    for i, amount in enumerate(page.evaluate("data.runs.map(r=>r.events.length)")):
        page.locator("#runTabs button").nth(i).click()
        page.select_option("#detail",value="all")
        assert page.locator("#events .event").count() == amount and amount >= 12
        check_layout(page, f"events-{i}")
        page.fill("#eventSearch", "base restored")
        assert page.locator("#events .event").count() == 1
        page.fill("#eventSearch", "")
        page.select_option("#detail",value="key")
    links = page.locator("a").evaluate_all("links=>links.map(a=>a.getAttribute('href'))")
    for rel in links:
        file = (ROOT / unquote(rel)).resolve()
        assert file.is_relative_to(ROOT) and file.is_file(), rel
    REPORT["links"] = len(links)


def run():
    for folder in (LAB,OUT):
        assert folder.resolve().is_relative_to(ROOT.parent)
        folder.mkdir(parents=True, exist_ok=True)
    errors, external = [], []
    with tempfile.TemporaryDirectory(prefix="check-",dir=LAB) as work:
        tmp = Path(work)
        for key in ("TMP","TEMP","TMPDIR"):
            os.environ[key] = work
        with sync_playwright() as e:
            context = e.chromium.launch_persistent_context(
                user_data_dir=tmp / "Profile", executable_path=BROWSER, headless=True,
                downloads_path=tmp / "Downloads", accept_downloads=False, offline=True, service_workers="block",
                locale="ko-KR", env={**os.environ,"LOCALAPPDATA":str(tmp/"Local"),"APPDATA":str(tmp/"Roaming")},
                args=["--disable-background-networking","--disable-sync","--disable-component-update",
                      "--host-resolver-rules=MAP * ~NOTFOUND", "--disk-cache-dir="+str(tmp/"Cache")])
            try:
                REPORT["version"] = context.browser.version
                context.on("weberror", lambda e: errors.append(str(e.error)))
                context.on("console",lambda msg: errors.append(msg.text) if msg.type=="error" else None)
                context.on("request",lambda req: external.append(req.url) if not req.url.startswith(ROOT.as_uri()+"/") else None)
                page = context.pages[0]
                page.set_default_timeout(6500)
                for width,height in ((1400,960),(320,800)):
                    check(page,width,height)
            finally:
                context.close()
    REPORT.update(profileRemoved=not tmp.exists(), unexpected=external, errors=errors)
    assert not external and not errors, (external,errors[:5])
    (OUT/"Report.json").write_bytes((json.dumps(REPORT,ensure_ascii=False,indent=2)+"\n").encode("utf8"))
    print(REPORT["version"], len(REPORT["views"]), "views", REPORT["links"],"links")


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Checks require assertions.")
    run()
