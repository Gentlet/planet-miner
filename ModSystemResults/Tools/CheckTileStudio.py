"""Check the offline tile workshop against the pack's Unity atlases. Pillow only reads PNGs."""
from hashlib import sha256
from io import BytesIO
import json
import os
from pathlib import Path
import runpy
import tempfile
from types import SimpleNamespace

from PIL import Image
from playwright.sync_api import sync_playwright


ROOT = Path(__file__).resolve().parents[1]
STUDIO = ROOT.parent / "Tools/ModKit/TileStudio.html"
ART = ROOT / "Art"
PACK = ROOT / "Release/sounding"
OUT = ROOT / "Evidence/TileStudio"
LAB = ROOT.parent / "Library/ModSystemValidation/TileTemp"
EDGE = Path(os.environ["ProgramFiles(x86)"]) / "Microsoft/Edge/Application/msedge.exe"
REPORT = {"tool":STUDIO.relative_to(ROOT.parent).as_posix(), "toolSha256":sha256(STUDIO.read_bytes()).hexdigest(),
          "views":[], "atlases":{}, "rejections":[]}
STEP = ((0,-1),(1,0),(0,1),(-1,0),(1,-1),(1,1),(-1,1),(-1,-1))
SIDE = 120
WIDTH = 1024


def selector(mask):
    # Match ResourceTileSelector.SelectConnected independently of the tool's shape enumeration.
    sides = mask & 15
    position = (0,1,2,3,5,6,7,9,13,14,16,17,21,23,27,31)[sides]
    offset = 1
    for i in range(4):
        if (1 << i) & sides and (1 << ((i + 1) % 4)) & sides:
            if mask & (16 << i):
                position += offset
            offset *= 2
    return (position + 1) % 47


def joined_pairs(horizontal):
    # A 4x3 or 3x4 neighborhood contains 10 optional cells around the two selected cells.
    first = (0,0)
    second = (1,0) if horizontal else (0,1)
    around = [[(cx + x,cy + y) for x,y in STEP] for cx,cy in (first,second)]
    choices = sorted(set(around[0] + around[1]) - {first,second})
    assert len(choices) == 10
    for choice in range(1 << len(choices)):
        occupied = {first, second} | {cell for i,cell in enumerate(choices) if choice & (1 << i)}
        yield tuple(selector(sum(1 << i for i,p in enumerate(cells) if p in occupied)) for cells in around)


def rgba(blob):
    with Image.open(BytesIO(blob)) as image:
        assert image.format == "PNG" and image.mode == "RGBA" and image.size == (WIDTH,WIDTH)
        return image.tobytes()


def tile_edges(data):
    pixels = memoryview(data).cast("I")
    edges = []
    for i in range(64):
        left, top = i % 8 * 128, i // 8 * 128
        if i >= 47:
            for row in range(128):
                start = (top+row)*WIDTH+left
                assert not any(pixels[start:start+128]), ("unused", i)
            continue
        for row in range(128):
            start = (top+row)*WIDTH+left
            clamped = (top+max(4,min(123,row)))*WIDTH+left
            if row < 4 or row > 123:
                assert pixels[start:start+128] == pixels[clamped:clamped+128], ("padding", i, row)
            assert all(value == pixels[start+4] for value in pixels[start:start+4])
            assert all(value == pixels[start+123] for value in pixels[start+124:start+128])
        start = (top+4)*WIDTH+left+4
        n = tuple(pixels[start:start+SIDE])
        e = tuple(pixels[start+SIDE-1+j*WIDTH] for j in range(SIDE))
        s = tuple(pixels[start+(SIDE-1)*WIDTH:start+(SIDE-1)*WIDTH+SIDE])
        w = tuple(pixels[start+j*WIDTH] for j in range(SIDE))
        edges.append((n,e,s,w))
    checks = 0
    for horizontal in (True, False):
        previous, following = (1,3) if horizontal else (2,0)
        for a,b in joined_pairs(horizontal):
            assert edges[a][previous] == edges[b][following], ("join",a,b,horizontal)
            checks += 1
    return checks


def compare(name, blob):
    assert 0 < len(blob) <= 4 * 1024 * 1024
    reference = (PACK / (name + "_seam.png")).read_bytes()
    expected, actual = rgba(reference), rgba(blob)
    assert actual[3::4] == expected[3::4], ("alpha",name,sum(a!=b for a,b in zip(actual[3::4],expected[3::4])))
    checks = tile_edges(actual)
    changed = 0
    largest = 0
    sample = []
    for n,(a,b) in enumerate(zip(actual,expected)):
        if a != b:
            changed += 1
            largest = max(largest,abs(a-b))
            if len(sample) < 4:
                sample.append((n//4%WIDTH,n//4//WIDTH,n%4,a,b))
    print(name,len(blob),"changed channels",changed,"max",largest,"sample",sample,flush=True)
    assert largest == 0, (name,largest,sample)
    REPORT["atlases"][name] = dict(inputSha256=sha256((ART/(name+"-surface.png")).read_bytes()).hexdigest(),
                                   referenceSha256=sha256(reference).hexdigest(),
                                   downloadSha256=sha256(blob).hexdigest(),bytes=len(blob),
                                   size=[WIDTH,WIDTH],alphaMismatches=0,changedRgbChannels=changed,
                                   maxRgbDelta=largest,paddedTiles=47,unusedTransparent=17,
                                   joinConfigurations=checks,matchingEdgePixels=checks*SIDE)


def ready(page):
    page.wait_for_selector('#status[data-state="ready"],#status[data-state="error"]')
    assert page.get_attribute("#status","data-state") == "ready", page.inner_text("#status")
    assert page.get_attribute("#save","aria-disabled") == "false"


def check_view(page, name, width, height, capture=False):
    page.set_viewport_size({"width":width,"height":height})
    bounds = page.evaluate("""() => {
      const over=[...document.querySelectorAll("body *")].filter(n=>{
        const r=n.getBoundingClientRect();
        return r.width>0 && (r.left<-.5 || r.right>innerWidth+.5);
      }).map(n=>n.tagName+'#'+n.id);
      return [innerWidth,document.documentElement.scrollWidth,over];
    }""")
    assert bounds == [width,width,[]], (name,width,bounds)
    REPORT["views"].append([width,height,name])
    if capture:
        page.evaluate("window.scrollTo(0,0)")
        if name=="masks":
            page.locator("#inspect").evaluate("e=>e.scrollIntoView({block:'start'})")
        page.screenshot(path=OUT / f"{width}-{name}.png",animations="disabled")


def match_ui(page):
    expected = [selector(i) for i in range(256)]
    assert page.evaluate("Array.from(indexOfMask)") == expected
    assert page.evaluate("representative") == [expected.index(i) for i in range(47)]
    assert page.locator("#tiles button").count() == 47
    assert page.locator("#neighbors button").count() == 8
    for name in ("ring","pool","manual","branch"):
        page.click(f'[data-preset="{name}"]')
        mask = int(page.inner_text("#maskText"),16)
        assert int(page.inner_text("#index")) == selector(mask)
    page.check("#grid")
    check_view(page,"grid",1400,960)
    page.uncheck("#grid")
    page.uncheck("#mark")
    assert page.locator("#key").is_hidden()
    check_view(page,"unmarked",1400,960)
    page.check("#mark")
    # UI and mask dropdowns must remain synchronized for every tile.
    page.evaluate("""() => {
      for (const [i,button] of [...document.querySelectorAll('#tiles button')].entries()) {
        button.click();
        if (Number(document.querySelector('#index').textContent)!==i ||
            document.querySelectorAll('#tiles button[aria-pressed=true]').length!==1 ||
            button.getAttribute('aria-pressed')!=='true') throw Error("Tile "+i);
      }
    }""")
    for action,expected_id in (("full",0),("cross",32),("none",1)):
        page.click("#"+action)
        assert int(page.inner_text("#index")) == expected_id
    page.get_by_role("button",name="북동쪽 이웃",exact=True).click()
    assert int(page.inner_text("#index"))==1 and page.locator('[data-ignored="true"]').count()==1
    page.get_by_role("button",name="북쪽 이웃",exact=True).click()
    assert int(page.inner_text("#index"))==2
    page.get_by_role("button",name="동쪽 이웃",exact=True).click()
    assert int(page.inner_text("#index"))==5 and page.locator('[data-ignored="true"]').count()==0
    check_view(page,"masks",1400,960,True)
    page.check("#pale")
    assert page.locator("#tiles .pale").count()==47
    check_view(page,"masks",320,840,True)
    page.uncheck("#pale")
    page.click('[data-preset="branch"]')
    REPORT["selector"] = {"rawMasks":256,"tileButtons":47,"neighborButtons":8,"presets":4,"backgrounds":2}


def set_png(page,path):
    page.set_input_files("#file",path)
    ready(page)


def download(page,name):
    expected=name+"_seam.png"
    assert page.get_attribute("#save","download")==expected
    assert page.inner_text("#fragment")=='"texture": "'+expected+'"'
    with page.expect_download() as pending:
        page.click("#save")
    item = pending.value
    assert item.suggested_filename==expected and item.failure() is None
    assert item.path().resolve().is_relative_to(LAB.resolve())
    data = item.path().read_bytes()
    compare(name,data)
    return data


def pack_check(downloads):
    # Feed the four proposed files to the release checker in memory, preserving both source trees.
    path = STUDIO.parent / "modkit/textures.py"
    checker = runpy.run_path(str(path))
    budget = checker["TextureBudget"]()
    manifest = (PACK / "manifest.json").read_bytes()
    pack = SimpleNamespace(data=json.loads(manifest.decode("utf-8-sig")), images={}, dimensions={})

    def read(name, limit):
        source = (PACK/name).resolve()
        assert source.parent == PACK.resolve() and source.is_file()
        data = downloads[name] if name in downloads else source.read_bytes()
        assert len(data) <= limit
        return data

    def fail(_pack, severity, issue, where, message, advice):
        raise AssertionError((severity,issue,where,message,advice))

    budget.load(pack,read,SimpleNamespace(add=fail))
    assert budget.files == len(pack.images) == 56
    assert len(downloads) == 4 and all(pack.images[k] == b for k,b in downloads.items())
    assert all(pack.dimensions[k] == (WIDTH,WIDTH) for k in downloads)
    REPORT["modKit"] = dict(checker=path.relative_to(ROOT.parent).as_posix(),checkerSha256=sha256(path.read_bytes()).hexdigest(),
                             manifestSha256=sha256(manifest).hexdigest(),inMemoryReplacements=sorted(downloads),
                             files=budget.files,bytes=budget.size,pixels=budget.pixels,issues=[])


def failures(page):
    valid = (ART/"brine-surface.png").read_bytes()
    invalid = [
        ("signature",b"not a png","형식"),
        ("truncated",valid[:100],"손상"),
        ("size",b"A"*(4*1024*1024+1),"4 MiB"),
        ("side",(PACK/"assembly.png").read_bytes(),"정사각형"),
        ("alpha",(PACK/"amber.png").read_bytes(),"투명"),
    ]
    for issue,data,message in invalid:
        page.set_input_files("#file",dict(name="surface.png",mimeType="image/png",buffer=data))
        page.wait_for_selector('#status[data-state="error"]')
        assert message in page.inner_text("#status"),(issue,page.inner_text("#status"))
        assert page.get_attribute("#save","href") is None and page.locator("#outputName").is_disabled()
        assert page.evaluate("result === null")
        REPORT["rejections"].append(issue)
        page.click("#demo")
        ready(page)
    page.evaluate("""() => {
      const dt=new DataTransfer();
      dt.items.add(new File(['a'],'a.png')); dt.items.add(new File(['b'],'b.png'));
      document.querySelector('#drop').dispatchEvent(new DragEvent('drop',{bubbles:true,dataTransfer:dt}));
    }""")
    assert "한 장씩" in page.inner_text("#status")
    assert page.get_attribute("#save","href") is None
    REPORT["rejections"].append("multipleDroppedFiles")
    # Submit a later bad input while the valid source is decoding. Stale work must not re-enable saving.
    page.evaluate("""async () => {
      const raw=Uint8Array.from(atob(document.getElementById('sample').textContent), c=>c.charCodeAt(0));
      await Promise.all([choose([new File([raw],'old.png',{type:'image/png'})]),choose([])]);
    }""")
    assert page.get_attribute("#save","href") is None and page.evaluate("result===null")
    REPORT["rejections"].append("obsoleteDecode")
    set_png(page,ART/"amber-surface.png")
    for n in ("","A b","../world","CON","com1","Lpt9","한글","x"*97,"AMBER-surface"):
        page.fill("#outputName",n)
        assert page.get_attribute("#save","href") is None and page.inner_text("#nameError")
        REPORT["rejections"].append("fileName="+n[:10])
    page.fill("#outputName","Q"*96)
    assert page.get_attribute("#save","download")=="Q"*96+".png"
    page.fill("#outputName","shale-13_site")
    assert page.inner_text("#fragment")=='"texture": "shale-13_site.png"'
    check_view(page,"longname",320,840)
    page.click("#demo")
    ready(page)


def boundaries(page):
    # Browser-generated opaque calibration swatches exercise off-size rejection and resampling.
    for width in (119,120,137,160,2048,2049):
        status,dimensions,bytes_out = page.evaluate("""async side => {
          const swatch=document.createElement('canvas');
          swatch.width=swatch.height=side;
          const context=swatch.getContext('2d');
          const scale=context.createLinearGradient(0,0,side,side);
          scale.addColorStop(0,'#112233');
          scale.addColorStop(1,'#ffeecc');
          context.fillStyle=scale;
          context.fillRect(0,0,side,side);
          const png=await new Promise(resolve=>swatch.toBlob(resolve,'image/png'));
          await choose([new File([png],'ramp.png',{type:'image/png'})]);
          return [document.querySelector('#status').dataset.state,
                  result?.width || 0,result?.blob.size || 0];
        }""",width)
        if 120 <= width <= 2048:
            assert status=="ready" and dimensions==width and 0<bytes_out<=4*1024*1024
        else:
            assert status=="error" and not dimensions and not bytes_out
            assert "정사각형" in page.inner_text("#status")
            REPORT["rejections"].append(f"side={width}")
        REPORT.setdefault("dimensionCases",[]).append(dict(input=width,status=status,downloadBytes=bytes_out))


def verify(page):
    page.set_default_timeout(8000)
    page.goto(STUDIO.as_uri(),wait_until="load")
    ready(page)
    assert page.get_attribute("#save","download")=="quartz_example.png"
    for width in (1400,991,990,840,781,780,715,581,580,390,320):
        check_view(page,"sample",width,960 if width>850 else 840,width in (1400,320))
    page.set_viewport_size({"width":1400,"height":960})
    downloads = {}
    for name in ("quartz","amber","brine","shale"):
        set_png(page,ART/(name+"-surface.png"))
        downloads[name+"_seam.png"] = download(page,name)
    pack_check(downloads)
    # Keep the exact browser downloads for an independent Texture2D.LoadImage comparison.
    folder = OUT / "Exports"
    assert folder.resolve().parent == OUT.resolve()
    folder.mkdir(exist_ok=True)
    for filename, png in downloads.items():
        path = folder / filename
        assert path.resolve().parent == folder.resolve() and not path.is_symlink()
        if path.exists():
            assert path.read_bytes() == png
        else:
            with path.open("xb") as stream:
                stream.write(png)
    page.click("#demo")
    ready(page)
    match_ui(page)
    failures(page)
    boundaries(page)


def run():
    for folder in (LAB,OUT):
        assert folder.resolve().is_relative_to(ROOT.parent)
        folder.mkdir(parents=True,exist_ok=True)
    errors, external, internal = [], [], []
    def monitor(req):
        if req.url.startswith("edge://"):
            internal.append(req.url.split("/")[2])
        elif not req.url.startswith("blob:") and req.url != STUDIO.as_uri():
            external.append(req.url)
    with tempfile.TemporaryDirectory(prefix="studio-",dir=LAB) as work:
        temp=Path(work)
        for key in ("TMP","TEMP","TMPDIR"):
            os.environ[key]=work
        with sync_playwright() as p:
            context=p.chromium.launch_persistent_context(
                user_data_dir=temp/"Profile", executable_path=EDGE, headless=True,
                accept_downloads=True, downloads_path=temp/"Downloads",offline=True,
                service_workers="block",locale="ko-KR",
                env={**os.environ,"LOCALAPPDATA":str(temp/"Local"),"APPDATA":str(temp/"Roaming")},
                args=["--disable-background-networking","--disable-sync","--disable-component-update",
                      "--host-resolver-rules=MAP * ~NOTFOUND", "--disk-cache-dir="+str(temp/"Cache")])
            try:
                REPORT.update(browser="Edge",version=context.browser.version)
                context.on("weberror",lambda err:errors.append(str(err.error)))
                context.on("console",lambda msg:errors.append(msg.text) if msg.type=="error" else None)
                context.on("request",monitor)
                verify(context.pages[0])
            finally:
                context.close()
                if errors or external:
                    print("errors",errors[:5],"requests",external[:5])
    REPORT.update(offline=True,profileRemoved=not temp.exists(),errors=errors,unexpected=external,
                  browserUi=sorted(set(internal)))
    assert not errors and not external and not temp.exists()
    (OUT/"Report.json").write_bytes((json.dumps(REPORT,ensure_ascii=False,indent=2)+"\n").encode("utf8"))
    print(REPORT["version"],len(REPORT["views"]),"views,",len(REPORT["rejections"]),"rejections,",
          len(REPORT["atlases"]),"downloads")


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Checks require enabled assertions.")
    run()
