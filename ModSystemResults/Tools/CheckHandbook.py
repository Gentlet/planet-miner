"""Exercise the released handbook from file URLs using a fresh, offline Chromium profile."""
from collections import Counter
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import sys
import tempfile

from playwright.sync_api import expect, sync_playwright


root = Path(__file__).resolve().parents[1]
assert sys.argv[1:] in ([], ['--unpacked'])
installed = '--unpacked' in sys.argv
release = root / ('Evidence/Unpacked/Mods/sounding' if installed else 'Release/sounding')
handbook = release / 'Handbook.html'
orders = root / 'Evidence/Balance/Orders.json'
evidence = root / ('Evidence/InstalledHandbook' if installed else 'Evidence/Handbook')
scratch = root.parent / 'Library/ModSystemValidation/HandbookTemp'
edge = Path(os.environ['ProgramFiles(x86)']) / 'Microsoft/Edge/Application/msedge.exe'
chrome = Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe'
browser = next(path for path in (edge, chrome) if path.is_file())
counts = {'목표':4, '품목':26, '유체':4, '지층':2, '설비':16, '공정':34, '연구':18}
report = {'browser':browser.name, 'offline':True, 'captures':{}, 'views':[], 'searches':[]}


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def inspect(page, view, capture=None):
    in_view = """img => {
        const box = img.getBoundingClientRect()
        return box.height > 0 && box.top < innerHeight && box.bottom > 0
    }"""
    page.wait_for_function(f"""() => [...document.images].filter({in_view})
        .every(img => img.complete && img.naturalWidth > 0)""")
    info = page.evaluate("""async () => {
        await document.fonts.ready
        const images = [...document.images].filter(""" + in_view + """)
        await Promise.all(images.map(img => img.decode()))
        const bounds = document.documentElement
        const overflow = [...document.querySelectorAll('article, .panel, .hero, .top, .toolbar, .pair')].filter(node =>
            node.clientWidth && node.scrollWidth > node.clientWidth + 1).map(node => node.id || node.className)
        return {width:innerWidth, height:innerHeight, visibleImages:images.length, y:scrollY,
            pageOverflow:bounds.scrollWidth - bounds.clientWidth, overflow}
    }""")
    assert not info['overflow'] and info['pageOverflow'] == 0, (view, info)
    report['views'].append(dict(name=view, **info))
    if capture:
        path = evidence / (capture + '.jpg')
        page.screenshot(path=str(path), type='jpeg', quality=88, full_page=False)
        report['captures'][path.name] = digest(path)


def check_references(page):
    snapshot = page.evaluate("""async () => {
        const cards = [...document.querySelectorAll('article')]
        const refs = [...document.links].map(link => link.getAttribute('href'))
        const art = [...new Set([...document.images].map(img => img.getAttribute('src')))]
        await Promise.all(art.map(src => {
            const picture = new Image()
            picture.src = src
            return picture.decode()
        }))
        return {
            ids:cards.map(card => card.id),
            kinds:cards.map(card => card.dataset.kind),
            unlinked:cards.filter(card => card.querySelector('.open')?.hash !== '#' + card.id).map(card => card.id),
            internal:refs.filter(x => x.startsWith('#')).length,
            broken:refs.filter(x => x.startsWith('#') && !document.getElementById(x.slice(1))),
            relative:[...new Set(refs.filter(x => !x.startsWith('#')))],
            related:document.querySelectorAll('article .related a').length,
            images:art.sort()
        }
    }""")
    manifest = json.loads((release / 'manifest.json').read_text(encoding='utf8'))
    ids = {row['id'].replace(':', '-').replace('/', '-') for group in
           ('goals','items','fluids','biomes','buildings','recipes','researches') for row in manifest[group]}
    card_ids = set(snapshot.pop('ids'))
    assert len(card_ids) == 104 and ids.issubset(card_ids)
    assert all(card_id.startswith('base-research-') for card_id in card_ids - ids)
    assert Counter(snapshot.pop('kinds')) == counts
    assert not snapshot['broken'] and not snapshot['unlinked']
    assert set(snapshot['relative']) == {'README.md', 'Guide.md'}
    assert all((release / path).is_file() for path in snapshot['relative'])
    assert snapshot['images'] == sorted(path.name for path in release.glob('*.png'))
    report['referenceCheck'] = dict(cards=len(card_ids), manifestCards=len(ids), counts=counts, **snapshot)


def check_search(page):
    visible = page.locator('article:visible')
    query = page.locator('#query')
    for label, total in counts.items():
        button = page.locator(f'.filters button[value="{label}"]')
        button.click()
        expect(button).to_have_attribute('aria-pressed', 'true')
        expect(visible).to_have_count(total)
        expect(page.locator('#count')).to_have_text(str(total))
    page.locator('.filters button[value=""]').click()
    page.keyboard.press('/')
    expect(query).to_be_focused()
    for text, expected in [('공명수', 'sounding-fluid-brine'), ('  PhAsE   CrYsTaL ', 'sounding-item-seed'),
                           ('sounding:recipe/coetch', 'sounding-recipe-coetch'),
                           ('습식식각대  촉매', 'sounding-recipe-coetch'),
                           ('위상 결정 병행', 'sounding-recipe-coetch')]:
        query.fill(text)
        actual = visible.first.get_attribute('id')
        assert actual == expected, (text, actual)
        report['searches'].append({'query':text, 'top':actual, 'found':visible.count()})
    query.press('Enter')
    expect(page.locator('#sounding-recipe-coetch')).to_be_focused()
    page.go_back()
    expect(query).to_be_focused()
    expect(query).to_have_value('위상 결정 병행')
    page.locator('.filters button[value="공정"]').click()
    query.fill('없는공정123')
    expect(visible).to_have_count(0)
    expect(page.locator('#empty')).to_be_visible()
    page.locator('#clear').click()
    expect(visible).to_have_count(counts['공정'])
    expect(query).to_be_focused()
    query.fill('없는공정123')
    page.locator('#reset').click()
    expect(visible).to_have_count(104)
    expect(page.locator('#kind')).to_have_value('')
    expect(query).to_have_value('')
    expect(query).to_be_focused()
    report['emptyState'] = {'clearRetainsCategory':True, 'resetRestoresAll':True}


def check_history(page):
    page.locator('.filters button[value="공정"]').click()
    page.locator('#query').fill('공정')
    source = page.locator('#sounding-recipe-coetch .open')
    source.scroll_into_view_if_needed()
    initial_y = page.evaluate('window.scrollY')
    assert initial_y > 0
    source.click()
    recipe = page.locator('#sounding-recipe-coetch')
    expect(recipe).to_be_focused()
    inspect(page, 'recipe desktop')
    link = recipe.locator('footer [href="#sounding-research-reflux"]')
    link.click()
    expect(page.locator('#sounding-research-reflux')).to_be_focused()
    page.go_back()
    expect(link).to_be_focused()
    page.go_forward()
    expect(page.locator('#sounding-research-reflux')).to_be_focused()
    page.locator('#back').click()
    expect(link).to_be_focused()
    page.locator('#to-list').click()
    expect(source).to_be_focused()
    expect(page.locator('#kind')).to_have_value('공정')
    expect(page.locator('#query')).to_have_value('공정')
    expect(page.locator('article:visible')).to_have_count(counts['공정'])
    restored_y = page.evaluate('window.scrollY')
    assert abs(restored_y - initial_y) <= 1, (restored_y, initial_y)
    page.locator('.back-top').click()
    expect(page.locator('#query')).to_be_focused()
    report['history'] = dict(fromCard='sounding-recipe-coetch', toCard='sounding-research-reflux',
                             previousFocusRestored=True, forwardFocusRestored=True,
                             restoredQuery='공정', restoredKind='공정', yBefore=initial_y, yRestored=restored_y)


def check_comparisons(page):
    page.locator('nav [href="#compare"]').click()
    base = page.locator('#base')
    alternative = page.locator('#alternative')
    expect(base).to_have_value('all')
    expect(alternative).to_have_value('lowEnergy')
    inspect(page, 'compare', 'Compare')
    names = {'base:item/coal':'석탄', 'base:item/copper_ore':'구리광석', 'base:item/iron_ore':'철광석',
             'base:item/stone':'돌', 'sounding:fluid/brine':'공명수', 'sounding:item/amber':'지중 호박',
             'sounding:item/quartz':'청명석', 'sounding:item/shale':'줄무늬 이판암'}
    inputs = json.loads(orders.read_text(encoding='utf8'))['runs']
    cases = ['one','three','standard','all','lowEnergy','paired','strongDual','dry']
    expected = {}
    for key in cases:
        row = inputs[key]
        expected[key] = {'작업 에너지':row['energy'], '연구 주기':row['lab_cycles'],
                         '제작 횟수':sum(n for source, n in row['batches'].items() if ':recipe/' in source)}
        expected[key].update({name:row['sources'].get(source, 0) for source, name in names.items()})
    for choice in (base, alternative):
        assert choice.locator('option').evaluate_all('options => options.map(o => o.value)') == cases

    def verify(a, b):
        table = page.locator('.comparison tbody tr').evaluate_all("""rows => rows.map(row =>
            [...row.cells].map(cell => cell.textContent))""")
        actual = {label:[int(n.replace(',', '')) for n in cells] for label, *cells in table}
        target = {label:[left, expected[b][label], expected[b][label]-left] for label,left in expected[a].items()}
        assert actual == target, (a, b, actual, target)

    for a in cases:
        base.select_option(a)
        for b in cases:
            alternative.select_option(b)
            verify(a,b)
    alternative.select_option('one')
    page.locator('#swap').click()
    verify('one','dry')
    page.locator('.comparison a[href="#sounding-fluid-brine"]').click()
    expect(page.locator('#sounding-fluid-brine')).to_be_focused()
    page.go_back()
    expect(base).to_have_value('one')
    expect(alternative).to_have_value('dry')
    verify('one','dry')
    page.locator('#defaults').click()
    verify('all','lowEnergy')
    report['comparison'] = dict(cases=cases, checkedPairs=64, metricsPerPair=len(expected['one']),
                                swapped=True, restored=True, source='Evidence/Balance/Orders.json')


def check_mobile(page):
    page.set_viewport_size({'width':390, 'height':844})
    page.locator('nav [href="#catalog"]').click()
    inspect(page, 'catalog mobile')
    page.locator('#kind').select_option('공정')
    expect(page.locator('article:visible')).to_have_count(counts['공정'])
    page.locator('#query').fill('위상 결정 병행')
    page.locator('#sounding-recipe-coetch .open').click()
    inspect(page, 'recipe mobile', 'Recipe')
    target = page.locator('.chosen .related a[href="#sounding-item-seed"]')
    target.click()
    expect(page.locator('#sounding-item-seed')).to_be_focused()
    page.go_back()
    expect(target).to_be_focused()
    page.locator('#to-list').click()
    expect(page.locator('#kind')).to_have_value('공정')
    expect(page.locator('#query')).to_have_value('위상 결정 병행')
    page.locator('#clear').click()
    page.locator('#kind').select_option('')
    page.locator('nav [href="#start"]').click()
    inspect(page, 'installation mobile')
    page.locator('.samples a[href="#sounding-biome-fault"]').click()
    expect(page.locator('#sounding-biome-fault')).to_be_focused()
    page.go_back()
    page.locator('.seams a[href="#sounding-item-quartz"]').click()
    expect(page.locator('#sounding-item-quartz')).to_be_focused()
    page.goto(handbook.as_uri() + '#sounding-building-beacon')
    expect(page.locator('#sounding-building-beacon')).to_be_focused()
    page.reload()
    expect(page.locator('#sounding-building-beacon')).to_be_focused()
    inspect(page, 'direct building link')
    assert page.evaluate('window.scrollY') == 0
    for width in (320, 560, 768, 1024):
        page.set_viewport_size({'width':width, 'height':820})
        for route in ('catalog', 'compare', 'start'):
            page.locator(f'nav [href="#{route}"]').click()
            if route == 'compare':
                page.locator('#alternative').select_option('dry')
            inspect(page, route)
    report['mobile'] = dict(category=True, search=True, backFocus=True, biomeLink=True, depositLink=True)


def check_card_layouts(context, ids):
    report['cardLayouts'] = {}
    for width in (320, 1400):
        failures = []
        visited = []
        # 한 탭에서 짧은 시간에 방문 기록을 대량으로 추가하지 않도록 구간을 나눈다.
        for start in range(0, len(ids), 24):
            page = context.new_page()
            page.set_default_timeout(4000)
            page.set_viewport_size({'width':width, 'height':820})
            page.goto(handbook.as_uri())
            for card_id in ids[start:start+24]:
                source = page.locator('#' + card_id + ' .open')
                source.click()
                result = page.evaluate("""() => {
                    const card = document.querySelector('.chosen')
                    const overflow = [...card.querySelectorAll('header, dd, .related a, img')].some(node =>
                        node.clientWidth && node.scrollWidth > node.clientWidth + 1)
                    return {id:card.id, focused:document.activeElement === card,
                        overflow:overflow || document.documentElement.scrollWidth > innerWidth}
                }""")
                if result['id'] != card_id or not result['focused'] or result['overflow']:
                    failures.append((card_id, result))
                visited.append(card_id)
                page.go_back()
                expect(source).to_be_focused()
            page.close()
        assert not failures, failures
        assert visited == ids
        report['cardLayouts'][width] = dict(cards=len(visited), failed=failures, focusRestored=len(visited))


def check(page):
    page.set_default_timeout(4000)
    page.goto(handbook.as_uri())
    page.locator('#cards.list').wait_for()
    ids = page.locator('article').evaluate_all('rows => rows.map(row => row.id)')
    check_references(page)
    inspect(page, 'catalog', 'Catalog')
    check_search(page)
    check_history(page)
    check_comparisons(page)
    page.goto(handbook.as_uri())
    page.reload()
    check_mobile(page)
    check_card_layouts(page.context, ids)


def run():
    for folder in (scratch, evidence):
        assert folder.resolve().is_relative_to(root.parent)
        folder.mkdir(parents=True, exist_ok=True)
    errors = []
    local = set()
    remote = []
    with tempfile.TemporaryDirectory(prefix='run-', dir=scratch) as workspace:
        tmp = Path(workspace)
        for key in ('TMP', 'TEMP', 'TMPDIR'):
            os.environ[key] = workspace
        with sync_playwright() as playwright:
            context = playwright.chromium.launch_persistent_context(
                user_data_dir=tmp / 'Profile', executable_path=browser, headless=True,
                downloads_path=tmp / 'Downloads', accept_downloads=False, offline=True, service_workers='block',
                viewport={'width':1400, 'height':940}, locale='ko-KR',
                env={**os.environ, 'LOCALAPPDATA':str(tmp / 'Local'), 'APPDATA':str(tmp / 'Roaming')},
                args=['--disable-background-networking', '--disable-sync', '--disable-component-update',
                      '--host-resolver-rules=MAP * ~NOTFOUND', '--disk-cache-dir=' + str(tmp / 'Cache')])
            try:
                report['version'] = context.browser.version
                page = context.pages[0]
                context.on('weberror', lambda exc: errors.append(str(exc.error)))
                context.on('console', lambda msg: errors.append(msg.text) if msg.type == 'error' else None)
                prefix = release.as_uri() + '/'
                context.on('request', lambda req: local.add(req.url[len(prefix):]) if req.url.startswith(prefix)
                           else remote.append(req.url))
                check(page)
            finally:
                context.close()
    assert not errors and not remote, (errors, remote)
    report.update(checkedAt=datetime.now(timezone.utc).isoformat(), errors=errors, nonReleaseRequests=remote,
                  lastRunProfileRemoved=not tmp.exists(), requests=sorted(local))
    assert report['lastRunProfileRemoved']
    inputs = [Path(__file__).resolve(), root / 'Tools/HandbookTemplate.html', root / 'Tools/Guide.py',
              handbook, release / 'Guide.md', release / 'manifest.json', orders]
    report['inputs'] = {path.relative_to(root).as_posix():digest(path) for path in inputs}
    (evidence / 'Report.json').write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf8')
    print(browser.name, report['version'], len(report['views']), 'views, no external requests or script errors')


if __name__ == '__main__':
    run()
