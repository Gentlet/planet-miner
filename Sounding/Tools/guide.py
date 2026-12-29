"""Generate the two offline guides from the approved pack and default game tables."""
from html import escape
from pathlib import Path
import balance as b

root = Path(__file__).resolve().parents[1]
mod = b.PACK.parent
p, names, qty = b.pack, b.names, b.listing
assets = {r['id']: r['texture'] for group in ['items','fluids','buildings'] for r in p[group]}
study = {r['id']: r for r in p['researches']}
stations = {r['id']: r for r in p['buildings']}
formulas = {r['id']: b.recipes[r['id']] for r in p['recipes']}
plan, gaps = b.progression()
assert not gaps
info = {
    'intake':'공명수원 전용 / 초당 5 / 내부 15 / 이송 10',
    'tank':'망 용량 +180 / 한 망에 한 유체',
    'collector':'반경 6 / 가까운 순 / 8품목 / 최대 3개 매 틱 / 공급률 50% 이상',
    'dynamo':'축열 탄봉 1개당 2400 / 최대 발전 180',
    'beacon':'발전 60 / 공급 범위 9 / 연결 범위 14',
    'calibrator':'젤과 분극 기체를 분리 / 출력 2 미만 / 공급률 80% 이상'
}
category = {k: ('유체' if b.short(k) in ('intake','tank') else '전력' if b.short(k) in ('beacon','dynamo')
                else '물류' if b.short(k)=='collector' else '생산') for k in stations}
name = lambda key: names[key] if key in names else b.short(key)


def icon(key, size=34):
    if key not in assets:
        return ''
    return f'<img src="{assets[key]}" width="{size}" height="{size}" alt="{names[key]}">'


def tag(key, amount=None):
    n = f' × {amount}' if amount else ''
    if key not in assets:
        return f'<span class="tag">{names[key]}{n}</span>'
    ref = '#'+b.short(key)
    return f'<a class="tag" href="{ref}">{icon(key,29)}{names[key]}{n}</a>'


def fmt(rows):
    return ' '.join(tag(k,v) for k,v in rows.items())


def output(key):
    if key in b.recipes:
        return next(iter(b.recipes[key].outputs))
    return key


def labels(values):
    return ', '.join(names[output(k)] for k in values) or '없음'


def detail(key):
    return info.get(b.short(key), ' / '.join(names[output(r)] for r, v in formulas.items() if v.machine == key))


def table(headers, rows):
    return ['| '+' | '.join(headers)+' |','| '+' | '.join(['---']*len(headers))+' |',
            *['| '+' | '.join(map(str,row))+' |' for row in rows],'']


def uses(key):
    consumers = [names[output(k)] for k,v in formulas.items() if key in v.inputs]
    consumers += [names[k]+' 건설' for k in stations if key in b.costs[k]]
    consumers += [names[k]+' 연구' for k in study if key in b.study_costs[k]]
    if key.endswith('/fuel'):
        consumers.append('축열 터빈 연료')
    assert consumers, key
    return ' / '.join(consumers)


def power(key):
    return b.features[key].get('workPower',{}).get('maximumConsumption','-')


catalog = p['items'] + p['fluids']
md = ['# 심층 측선 / 현장 도감', '', '[시작과 저장](README.md) / [그림 도감과 주문량 비교](Handbook.html)', '',
      '수량은 한 묶음 기준이다. 요구 전력은 가동 중 최대치다. 초당 6의 유체 입력 예산은 같은 제작기의 여러 입력이 나눠 쓴다. 기본 제작기와 추가 제작기의 이송률은 서로 다르다.', '',
      '## 품목과 유체', '']
rows=[]
cards=[]
for r in catalog:
    k = r['id']
    kind = '광맥' if 'deposit' in r else '샘' if 'source' in r else '액체' if r.get('phase')=='Liquid' else '기체' if 'phase' in r else '품목'
    dest = uses(k)
    rows.append((b.short(k),names[k],kind,r['maxStack'],dest))
    cards.append(f'<article id="{b.short(k)}">{icon(k,60)}<div><small>{kind} / 스택 {r["maxStack"]}</small><h3>{names[k]}</h3><p>{dest}</p></div></article>')
md += table(['키 끝부분','명칭','구분','스택','사용처'],rows)
md += ['## 건물','','모든 추가 제작기의 제작 속도는 1이다. 취수와 완충조에는 작업 전력이 필요 없다.','']
machines=[]
rows=[]
for k,r in stations.items():
    size='×'.join(map(str,r['footprint']))
    gate=names[b.requires[k]]
    rows.append((b.short(k), names[k], category[k], size, power(k), qty(b.costs[k]),gate,detail(k)))
    machines.append(f'<article id="{b.short(k)}">{icon(k,84)}<div><small>{category[k]} / {size} / 작업 전력 {power(k)}</small><h3>{names[k]}</h3><p>{detail(k)}</p><p class="cost">{qty(b.costs[k])}</p><a href="#tech-{b.short(b.requires[k])}">{gate} ↗</a></div></article>')
md += table(['키','건물','탭','크기','전력','건설비','해금','용도'],rows)
md += ['## 제작표', '']
recipes=[]
rows=[]
for k,r in formulas.items():
    out=output(k)
    gate=names[b.requires[k]]
    rows.append((b.short(k), names[r.machine], qty(r.inputs), qty(r.outputs), b.number(r.seconds),gate))
    recipes.append(f'<section class="line"><div>{fmt(r.inputs)}</div><div class="via">{icon(r.machine,40)}<b>{names[r.machine]} / {b.number(r.seconds)}초</b><small>{gate}</small></div><div>{fmt(r.outputs)}</div></section>')
md += table(['키','제작처','투입','산출','초','해금'], rows)
md += ['## 연구 트리','','아래 재료는 연구 전체 합계다. 주기 수로 나누면 한 주기의 투입량이다. 해금은 건물명 또는 산출물 이름으로 적었다.','']
tech=[]
rows=[]
for i,k in enumerate(plan,1):
    r = b.research[k]
    text = r['description'] if k in study else '기본 게임 연구'
    cost = qty(b.study_costs[k])
    time = f'{b.cycles[k]}회 × {r["cycleDuration"]}초'
    rows.append((i,names[k],labels(b.parents[k]),time,cost,labels(b.rewards[k])))
    tech.append(f'<article id="tech-{b.short(k)}"><strong>{i:02}</strong><div><small>선행 / {labels(b.parents[k])}</small><h3>{names[k]}</h3><p>{text}</p><p class="cost">{cost} / {time}</p><p>해금 / {labels(b.rewards[k])}</p></div></article>')
md += table(['순서','연구','선행','주기','총 소모','해금'],rows)
(mod/'Guide.md').write_text('\n'.join(md),encoding='utf-8')
orders=[]
alt = {k:next(r for r in b.choices[k] if r in b.recipes) for k in b.deposits if k.startswith('sounding:')}
for mode, routes in [('채취',{}),('합성',alt)]:
    for count in [1,3,10]:
        target = b.scaled(b.costs[b.BEACON],count)
        d = b.Demand(target,lots=True,routes=routes)
        orders.append((f'{mode} {count}기',f'<b>작업 에너지 {int(d.energy):,}</b><p>{fmt(target)}</p><p>{fmt(d.raw)}</p>'))
toggles=''.join(f'<input type="radio" name="order" id="o{i}" {"checked" if i==1 else ""}><label for="o{i}">{t}</label>' for i,(t,_) in enumerate(orders))
boxes=''.join(f'<div class="batch b{i}">{s}</div>' for i,(_,s) in enumerate(orders))
style=''.join(f'#o{i}:checked ~ .b{i}{{display:block}}' for i in range(len(orders)))
page = (root/'Tools/handbook.tpl').read_text(encoding='utf-8')
for place, content in {'TECH':tech, 'CARDS':cards, 'MACHINES':machines, 'RECIPES':recipes,
                       'CHOICE':[toggles,boxes], 'RULES':[style]}.items():
    page=page.replace('@@'+place+'@@','\n'.join(content))
assert '@@' not in page
(mod/'Handbook.html').write_text(page, encoding='utf-8')
