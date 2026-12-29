"""Build a readable field manual and an offline, searchable reference from the released data."""
from html import escape
from Industry import (Counter, F, amount, beacon, costs, cycles, deposits, evidence, features, fees, hashes,
                      jobs, json, key, name, named, number, order, pack, parents, plan, release, rewards,
                      short, size, study, text, unlock)
from pathlib import Path

name.update({'base:building/'+k:v for k,v in zip(
    ('splitter','merger','coal_generator','drone_station'),('분배기','합류기','석탄 발전기','드론 스테이션'), strict=True)})
orders = json.loads((evidence/'Orders.json').read_text(encoding='utf8'))
assert hashes == orders['inputs']
runs = orders['runs']
en = pack['translations']['en']
md, cards = [], []
category = {'items':'품목', 'fluids':'유체', 'biomes':'지층', 'buildings':'설비',
            'recipes':'공정', 'researches':'연구', 'goals':'목표'}
types = {row['id']:t for t in category for row in pack[t]}
types.update(dict.fromkeys(plan,'researches'))
made = lambda stock: ' / '.join(f'{name[k]} {number(q)}' for k,q in stock.items()) or '없음'
labels = lambda refs: ' / '.join(name[k] for k in refs) or '없음'
rows = lambda t: [r['id'] for r in pack[t]]
tech_name = lambda k: name[unlock[k]] if k in unlock else '시작'
def title(k):
    return f'{name[k]} `{short(k)}`'


def table(headers, values):
    md.extend(['', '| ' + ' | '.join(headers) + ' |', '| ' + ' | '.join(['---'] * len(headers)) + ' |'])
    for line in values:
        assert len(headers) == len(line)
        md.append('| ' + ' | '.join(str(v).replace('|',r'\|') for v in line) + ' |')
    md.append('')


def register(k, image, fields, links):
    anchor = lambda item: item.replace(':','-').replace('/','-')
    extra = en[k]['displayName'] if k in en else '기본 연구'
    related = [item for item in dict.fromkeys(links) if item in types and item != k]
    group = category[types[k]]
    words = ' '.join([group, name[k], extra, k] + [str(v) for a,v in fields] +
                     [n for item in related for n in (name[item],en.get(item,{}).get('displayName',''),item)])
    icon = (f'<img loading="lazy" alt="" width="56" height="56" src="{escape(image)}">' if image else
            '<span class="index">' + f'{list(types).index(k)+1:02d}' + '</span>')
    body = ''.join(f'<div><dt>{escape(str(a))}</dt><dd>{escape(str(v))}</dd></div>' for a,v in fields)
    tags = ''.join(f'<a href="#{anchor(item)}">{escape(name[item])}</a>' for item in related)
    cards.append(f'<article id="{anchor(k)}" tabindex="-1" data-kind="{group}" data-q="{escape(words.lower())}">'
                 f'<header>{icon}<div><small>{group} / {escape(extra)}</small><h3>{escape(name[k])}</h3></div></header>'
                 f'<code>{escape(k)}</code><dl>{body}</dl><footer>{tags}</footer></article>')


def icon(k):
    if k in named and named[k].get('texture'):
        return named[k]['texture']
    if k in jobs:
        return icon(next(iter(jobs[k].produced))) or icon(jobs[k].owner)
    return None


def conditions(entries):
    parts = []
    for row in entries:
        t = row['type']
        if t == 'powerAtLeast':
            parts.append('전력 '+number(row['ratio']*100)+'% 이상')
        else:
            location = '산출 ' if t.startswith('output') else '투입 '
            operator = ' 미만' if t.endswith('Below') else ' 이상'
            parts.append(location + name[row.get('item',row.get('fluid'))] + ' ' + number(row['amount']) + operator)
    return parts


def generation(k):
    src = deposits.get(k)
    if not src:
        return ''
    volume = f" / 칸당 {src['minAmount']}~{src['maxAmount']}" if 'minAmount' in src else ''
    return (f"가중치 {number(src['weight'])} / 반경 {src['minPatchRadius']}~{src['maxPatchRadius']}"
            f" / 채움 {number(src['cellFillChance']*100)}%{volume}")


def uses(k):
    links = []
    for j in rows('recipes'):
        if k in jobs[j].used or k in jobs[j].retained:
            links.append(j)
    links += [b for b in rows('buildings') if k in costs[b]]
    links += [s for s in plan if k in fees[s]]
    links += [g['id'] for g in pack['goals'] if k in amount(g['deliveries'])]
    if k == key('item','fuel'):
        links += [key('building','dynamo')]
    assert links, k
    return links


def building_info(k):
    traits = features[k]
    behavior = named[k].get('behavior',{})
    details = []
    if 'crafting' in traits:
        craft = traits['crafting']
        details.append('제작 ×'+number(craft['speed']))
        if named[k].get('fluidPorts'):
            details.append(f"초당 유체 입력 {craft['fluidInputPerSecond']} / 출력 {craft['fluidOutputPerSecond']}")
    if 'waterIntake' in traits:
        a = traits['waterIntake']
        details.append(f"{name[a['fluid']]} {a['cycleSeconds']}초에 {a['amountPerCycle']} / 저장 {a['outputCapacity']} / 초당 출력 {a['maximumTransferPerSecond']}")
    if 'fluidStorage' in traits:
        details.append('유체 저장 '+number(traits['fluidStorage']['capacity']))
    if 'itemStorage' in traits:
        a,b,c = behavior['actions']
        details.append(f"창고 {traits['itemStorage']['slots']}칸 / 반경 {a['radius']} 이내 가까운 바닥 물품부터 최대 {c['limit']}개")
        details.append(labels(b['items']))
    if 'powerGeneration' in traits:
        g = traits['powerGeneration']
        details.append(f"발전 {g['maximumGeneration']}")
        if 'fuelStorage' in g:
            f = g['fuelStorage']['fuels'][0]
            details.append(f"{name[f['item']]} 한 개당 에너지 {f['energyPerItem']}")
        else:
            grid = traits['powerGrid']
            details.append(f"무연료 / 공급 거리 {grid['supplyRange']} / 연결 거리 {grid['connectionRange']}")
    details += conditions(behavior.get('when',[]))
    return ' / '.join(details)


def ports(k):
    result = []
    for p in named[k].get('fluidPorts',[]):
        flow = '입력' if p['direction']=='Input' else '출력'
        side = dict(North='북',South='남',East='동',West='서')[p['side']]
        x,y = p['cell']
        result.append(f"({x},{y}) {side} {name[p['fluid']]} {flow}")
    return ' / '.join(result)


md.extend([f"# {pack['title']} / 현장 수첩 {pack['version']}", '',
           '[설치와 첫 표본](README.md) / [검색 가능한 공정 수첩](Handbook.html) / [모드 원본](manifest.json)', '',
           '지하에 묻힌 층을 세 관측소로 읽으려면 탐침, 수신기, 자이로를 서로 다른 비율로 공급해야 한다. '
           '광맥 채굴과 돌 선별, 한 종류씩 만드는 단일 공정과 두 산출구를 관리하는 병행 공정 사이에서 현장에 맞는 배치를 고른다. '
           '여기서 제시하는 수치와 경로는 외부 시나리오의 제안이다.', '',
           '## 네 번의 관측', '',
           '선행 목표를 완료하면 주 시설의 일반 보관칸에 물품을 넣고 납품 버튼을 누른다. 설비를 짓기 전에 먼저 납품하거나 여러 번 나눠 내도 된다. '
           '남은 수량만 차감하며 완료 시점에 필요한 건물을 다시 확인한다. 03의 교정대는 작업 전력을 받고 있어야 한다.'])
values = []
for k in rows('goals'):
    g = named[k]
    need = ' / '.join(f"{name[b['building']]} {b['count']}"+(' 가동' if b.get('powered') else ' 완공') for b in g['buildings'])
    payment = amount(g['deliveries'])
    values.append([title(k),labels(g['prerequisites']),need,made(payment)])
    register(k, icon(g['buildings'][0]['building']), [('선행',labels(g['prerequisites'])),('설비',need),
             ('납품',made(payment)),('확인',g['description'])],g['prerequisites']+[b['building'] for b in g['buildings']]+list(payment))
table(['목표','선행','설비','주 시설 납품'],values)
md.extend(['## 생산 경로', '',
           '화살표는 주요 합류 지점이다. 미량 투입과 원료 수량은 아래 전체 공정표에서 확인한다.',
           '', '```mermaid', 'flowchart LR',
           '  A[돌과 석탄 선별] --> B[청명석 / 이판암 / 지중 호박]',
           '  C[광맥 채굴] --> B', '  B --> D[압전 모래 / 층판 / 정제 수지]',
           '  D --> E[건식 공명수]', '  F[공명수 취수] --> G[식각]', '  E --> G',
           '  D --> H[분극 기체 / 결합 젤]', '  H --> G', '  G --> I[웨이퍼 / 판독 기판]',
           '  I --> J[위상 결정]', '  J -. 병행 식각 촉매 .-> G',
           '  D --> K[애자 / 프레임 / 바니시]', '  K --> L[코일 / 도광 섬유 / 스프링]',
           '  K --> M[소리굽쇠]', '  M -. 이중 분극 촉매 .-> H',
           '  N[철 / 구리 / 막대] --> L', '  N --> K', '  N --> G',
           '  L --> O[감지기 / 기록계]', '  J --> O', '  I --> O',
           '  O --> P[탐침 6 / 수신기 6 / 자이로 3]', '  H --> P', '  P --> Q[관측소 하나]', '```', '',
           '점선 공정은 선택지다. 단일 웨이퍼와 분극 기체부터 만들면 선행 촉매가 필요 없다. '
           '위상 결정을 식각대에, 소리굽쇠를 분극기에 두고 나서 원하는 분기만 바꾼다. '
           '첫 소리굽쇠를 모두 촉매로 묶기 전에 감지기용 분량을 빼 둔다.', '',
           '## 채굴과 유체', '',
           '수치는 팩 단독 설정값이다. 분포 가중치는 청크에 반드시 생길 확률을 뜻하지 않는다. '
           '자원 이음새와 운반 아이콘은 별도 이미지다.'])
for t,caption in [('items','품목'),('fluids','유체')]:
    values = []
    for k in rows(t):
        n = named[k]
        suppliers = [r for r in rows('recipes') if k in jobs[r].produced]
        if k in deposits:
            suppliers.insert(0,'base:building/miner' if t=='items' else key('building','intake'))
        consumers = uses(k)
        source = generation(k)
        info = str(n['maxStack']) + ((' / '+('기체' if n['phase']=='Gas' else '액체')) if t=='fluids' else '')
        values.append([title(k),info,labels(suppliers),labels(consumers)])
        fields = [('스택',info),('공급',labels(suppliers)),('사용',labels(consumers))]
        if source:
            fields += [('분포',source)]
        register(k,icon(k),fields,suppliers+consumers)
    table([caption,'스택','공급','사용'],values)
table(['자연 자원','기본 분포','연결 이미지'],[[name[k],generation(k),f"[{short(k)}]({deposits[k]['texture']})"]
      for k in deposits if k in named])
values = []
for k in rows('biomes'):
    row = named[k]
    weights = ' / '.join(f"{name[e['resource']]} {number(e['weight'])}" for e in row['resources'])
    floor = ' / '.join(str(e['weight']) for e in row['floorVariants'])
    values.append([title(k),number(row['selectionWeight']),weights,floor])
    register(k,row['floorVariants'][0]['texture'],[('선택 가중치',number(row['selectionWeight'])),('자원 가중치',weights),('바닥 비율',floor)],
             [e['resource'] for e in row['resources']])
table(['지층','선택 가중치','자원 가중치','바닥 비율'],values)

md.extend(['## 설비와 배관', '',
           '전력은 가동 시 정격 소모다. 발전은 기능 열에서 따로 표시한다. 좌표는 회전 전 점유 격자의 원점에서 센다. '
           '회전하면 방향과 접점이 함께 돌아간다. 탱크는 같은 종류의 유체가 연결된 쪽에 두고 서로 다른 유체는 배관을 분리한다.'])
values=[]
for k in rows('buildings'):
    meta = features[k]
    floor = '×'.join(map(str,size[k]))
    load = number(meta.get('workPower',{}).get('maximumConsumption',0))
    detail = building_info(k)
    cost = text(costs[k])
    values.append([title(k),floor,load,cost,detail,tech_name(k)])
    fields = [('해금',tech_name(k)),('크기 / 작업 전력',floor+' / '+load),('건설',cost),('기능',detail)]
    if ports(k):
        fields.append(('접점',ports(k)))
    register(k,icon(k),fields,[unlock.get(k)]+[j for j in rows('recipes') if jobs[j].owner==k]+
             list(costs[k])+[p['fluid'] for p in named[k].get('fluidPorts',[])])
table(['설비','칸','전력','건설 재료','기능과 착수 조건','연구'],values)
table(['설비','지정 접점 / 회전 전'],[[name[k],ports(k)] for k in rows('buildings') if ports(k)])
md.extend(['## 공정표', '',
           '수량은 한 묶음 기준이다. 촉매는 투입칸에 두되 소모하지 않는다. 녹색 신호가 뜨지 않을 때는 투입량, '
           '설비 조건과 공정 조건, 두 산출 재고와 배관을 순서대로 확인한다. 아래 초 수는 정격 전력에서의 작업량이다. '
           '입출고, 전력 부족, 틱 단위 반올림과 대기 시간은 별도다.'])
values = []
for k in rows('recipes'):
    j = jobs[k]
    r = named[k]
    producer = name[j.owner]
    length = number(j.seconds)
    rules = conditions(named.get(j.owner,{}).get('behavior',{}).get('when',[])) + conditions(r.get('when',[]))
    if r.get('waitForOutputs'):
        rules += ['전체 산출 공간 필요']
    detail = ' / '.join(rules) or '기본'
    output = amount([r['output']] if 'output' in r else [])
    output.update(amount(r.get('byproducts',[])+r.get('fluidOutputs',[])))
    assert output == j.produced
    values.append([title(k),producer,length,text(j.used),text(j.retained),made(output),detail,tech_name(k)])
    fields=[('설비',f"{producer} / {length}초"),('소비',text(j.used))]
    if j.retained:
        fields.append(('촉매 유지',text(j.retained)))
    fields.extend([('산출',made(output)),('착수',detail),('해금',tech_name(k))])
    register(k,icon(k),fields,[j.owner,unlock.get(k)]+list(j.used)+list(output)+list(j.retained))
table(['공정','설비','초','소비','유지','산출','착수','연구'],values)
md.extend(['## 연구 순서', '',
           '아래는 두 선택 공정까지 사용하는 추천 순서다. 연구 재료는 모든 주기의 합계다. '
           '노두 조사 후 첫 표본부터 납품하고 결정 분극 후에는 반향 분리로 넘어간다. '
           '위상 환류는 선택 연구다. 위상 동기 후에는 교정 창을, 삼각 측선 후에는 세 관측소와 예비품을 준비한다.',
           '', '```mermaid', 'flowchart TD'])
for k in plan:
    md.append(f'  {short(k)}["{name[k]}"]')
for k in plan:
    for p in parents[k]:
        md.append('  '+short(p)+' --> '+short(k))
md.extend(['```',''])
values = []
for i,k in enumerate(plan,1):
    duration = number(study[k]['cycleDuration'])
    schedule = f"{cycles[k]}회 × {duration}초"
    targets = labels(rewards[k])
    values.append([i,title(k),labels(parents[k]),schedule,text(fees[k]),targets])
    register(k,next((icon(x) for x in rewards[k] if icon(x)),None),
             [('선행',labels(parents[k])),('주기',schedule),('전체 소모',text(fees[k])),('해금',targets)],
             parents[k]+rewards[k]+list(fees[k]))
table(['차례','연구','선행','주기','전체 재료','해금'],values)

md.extend(['## 현장별 조달 비교', '',
           '관측소 주문은 설비와 연구가 준비된 시점부터 새로 제작하는 자재만 센다. '
           '전 과정은 시작 지급품을 받고 채굴기, 기본 제작기, 전신주, 연구 시설, 벨트 각 하나를 지은 다음 '
           '위의 연구, 팩 건물 각 하나와 조립실 한 곳 추가, 관측소 세 곳, 목표 네 개까지 포함한다. '
           '대체 경로에서는 취수기를 생략한다. '
           '석탄은 제작 재료만 세었다. 에너지는 채굴, 제작과 연구의 정격 작업 시간에 실제 데이터의 정격 소비를 곱한 값이다. '
           '운송망의 건설 자재, 발전용 연료와 보조 전력, 배치 및 유휴 시간을 따로 잡는다.'])
scenarios = [('one','관측소 한 곳 주문'),('three','관측소 세 곳 일괄 주문'),
             ('standard','전 과정 / 환류 연구 생략'),('all','전 과정 / 단일 생산'),
             ('lowEnergy','전 과정 / 병행 식각 27회'),('paired','전 과정 / 병행 27회와 이중 3회'),
             ('strongDual','전 과정 / 병행 27회와 이중 35회'),('dry','전 과정 / 새 광맥과 샘 없이 진행')]
values = []
for k,label in scenarios:
    s = runs[k]
    values.append([label,s['lab_cycles'],sum(v for j,v in s['batches'].items() if j in jobs),number(s['energy']),text(s['sources'])])
table(['경로','연구 주기','제작 횟수','작업 에너지','자연 원료'],values)
md.extend(['병행 식각 27회를 적용하면 같은 연구 범위에서 공명수 채취량이 600에서 455로 줄어든다. '
           '대신 청명석 8개와 지중 호박 2개, 석탄 1개가 더 필요하다. '
           '이중 분극은 두 종류의 배관 부하를 한 설비로 묶기 좋다. 젤과 기체의 주문량이 다르면 남는 쪽 때문에 정지할 수 있다. '
           '두 망의 양을 따로 보고 모자라는 쪽에 단일 공정을 보탠다.', '',
           '아래는 관측소 자재를 만들 때 돌리는 전체 제작표다. 세 곳을 일괄 주문하면 한 곳씩 따로 생산할 때의 남는 재료를 다시 쓸 수 있다.'])
values = []
for k,j in jobs.items():
    n = runs['one']['batches'].get(k,0)
    t = runs['three']['batches'].get(k,0)
    if n or t:
        values.append([name[k],name[j.owner],n,t,number(j.period*t)])
table(['공정','설비','한 곳','세 곳','세 곳 / 정격 설비 초'],values)

assert len(cards)==104 and len(set(types))==104
(release/'Guide.md').write_text('\n'.join(md)+'\n',encoding='utf8')
def options(values):
    return ''.join(f'<option value="{value}">{escape(label)}</option>' for value,label in values)


template = Path(__file__).with_name('HandbookTemplate.html').read_text(encoding='utf8')
schema = {k:dict(label=label, energy=runs[k]['energy'], cycles=runs[k]['lab_cycles'],
                 batches=sum(v for j,v in runs[k]['batches'].items() if j in jobs),
                 raw={name[x]:v for x,v in sorted(runs[k]['sources'].items())}) for k,label in scenarios}
for placeholder,value in [('CARDS','\n'.join(cards)),('SCENARIOS',options(scenarios)),
                          ('FILTERS',options([(v,v) for v in category.values()])),
                          ('DATA',json.dumps(schema,ensure_ascii=False))]:
    assert '@@'+placeholder+'@@' in template
    template=template.replace('@@'+placeholder+'@@',value)
(release/'Handbook.html').write_text(template,encoding='utf8')
print('Validated',len(cards),'cards,',len(md),'manual lines,',len(schema),'scenarios')
