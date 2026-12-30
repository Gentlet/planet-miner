"""Regenerate the audit inventory against the saved Session A observations."""
from pathlib import Path
import re
import hashlib
from collections import Counter
import xml.etree.ElementTree as ET

here = Path(__file__).resolve().parent
root = here.parent
evidence = root / 'TestResults/SessionA'
order_file = evidence / 'probe3/order.tsv'
order = {}
if not order_file.is_file():
    raise SystemExit('Missing probe3 order evidence. Existing inventory preserved.')
if order_file.exists():
    assert (evidence/'order.tsv').read_bytes()==order_file.read_bytes(), 'Different observations'
    assert hashlib.sha256((here/'Probes/SessionAAuditTests.cs').read_bytes()).hexdigest()==(evidence/'probe3/probe3.sha256').read_text().split()[0]
    assert any(t.get('name')=='RecordDefaultWorldOrder' and t.get('result')=='Passed'
               for t in ET.parse(evidence/'probe3/probe3.xml').iter('test-case'))
    for n, line in enumerate(order_file.read_text(encoding='utf-8-sig').splitlines(), 1):
        parent, name = line.split('\t')
        assert name not in order, name
        order[name] = (n, parent)

def read(p):
    return p.read_text(encoding='utf-8-sig')

def code(text):
    return re.sub(r'//[^\n]*|/\*.*?\*/', lambda m: '\n'*m[0].count('\n'), text, flags=re.S)

def names(pattern, body):
    return sorted(set(re.findall(pattern, body)))

cs = sorted((root/'Assets/Scripts').rglob('*.cs'))
tests = {f.stem:set(re.findall(r'\b\w+\b',code(read(f)))) for f in sorted((root/'Assets/Editor/Tests').rglob('*.cs')) if f.stem.endswith('Tests') and not f.stem.startswith('SessionA')}
sources = {f:code(read(f)) for f in cs}
components = set()
for body in sources.values():
    components.update(names(r'(?:struct|class)\s+(\w+)\s*:\s*(?:IComponentData|IBufferElementData|ICleanupComponentData|ISharedComponentData)', body))
decl = re.compile(r'partial\s+(?:struct|class)\s+(\w+)\s*:\s*(ISystem|SystemBase|ComponentSystemGroup|FatalGuardedSimulationGroup|(?:RuntimePrefab)?EntityCommandBufferSystem)\b')
systems = {}
for f, body in sources.items():
    matches = list(decl.finditer(body))
    for i, m in enumerate(matches):
        name, base = m.groups()
        if 'abstract' in body[body.rfind('\n',0,m.start()):m.start()]:
            continue
        head = body[:m.start()].rsplit('}',1)[-1]
        parent = names(r'UpdateInGroup\(typeof\((\w+)\)',head)
        parent = parent[0] if parent else ('Baking' if 'BakingSystem' in head else '?')
        end = matches[i+1].start() if i+1<len(matches) else len(body)
        portion = body[m.start():end]
        after = names(r'UpdateAfter\(typeof\((\w+)\)',head)
        before = names(r'UpdateBefore\(typeof\((\w+)\)',head)
        flags = names(r'(OrderFirst|OrderLast)\s*=\s*true',head)
        anchor = body.count('\n',0,m.start())+1
        assert name not in systems, name
        systems[name] = (parent,base,portion,f.relative_to(root).as_posix(),anchor,after,before,flags)
lines = ['# 등록 및 점검 범위', '',
    f'Assets/Scripts C# 파일 {len(cs)}개 / 구체 시스템과 그룹 {len(systems)}개 / 정렬 관측 {len(order)}개. 추상 기반 클래스는 제외했다.',
    '번호는 기본 Game World의 Initialization / Simulation / Presentation 그룹을 정렬한 후 프로젝트 어셈블리만 순회한 순번이다. 같은 그룹에서 제약이 없는 두 시스템의 상대 순서는 보장하지 않는다. 등록 관측은 각 분기의 실행 증명이 아니다. Baking은 이 World에서 실행되지 않는다.',
    '각 행은 소스의 부모, 순서 제약, 주요 접근 후보와 호출 흔적을 점검한 범위다. R/W는 해당 선언부터 다음 시스템까지 같은 파일의 명시적 조회/시그니처 일부만 추출했다. 별도 Job/간접 유틸리티/동적 버퍼/별칭은 누락되거나 다른 타입의 참조가 섞일 수 있다. 전체 권한 목록으로 사용하지 않는다. J는 Schedule 계열, F는 AddReader/SetWriter, E는 AddJobHandleForProducer 호출 수다. 직접 언급은 기존 *Tests.cs 파일에서 이름을 찾은 수이며 0이어도 그룹을 통한 간접 실행이 가능하다.',
    '', '|순번|선언 위치|부모 / 순서 조건|명시적 접근 후보|J/F/E|직접 언급|','|---:|---|---|---|---:|---:|']
errors = []
unchecked = set()
compared = 0
rank = {}
for name in sorted(systems,key=lambda x:order.get(x,(999,x))):
    parent,base,body,path,anchor,after,before,flags = systems[name]
    pos, actual = order.get(name,('–',''))
    if actual and actual != parent or order and not actual and 'Baking' not in parent:
        errors.append((name,parent,actual))
    if actual:
        bucket = -1 if 'OrderFirst' in flags else 1 if 'OrderLast' in flags else 0
        if bucket < rank.get(actual,-1):
            errors.append((name,actual,'OrderFirst/OrderLast'))
        rank[actual] = bucket
    for target in before+after:
        if name not in order or target not in order:
            unchecked.add(name+' → '+target)
            continue
        compared += 1
        if actual!=order[target][1] or (order[name][0]<order[target][0]) != (target in before):
            errors.append((name,target,'order'))
    cond = flags + ['after '+x for x in after]+['before '+x for x in before]
    reads = names(r'(?:RefRO<|EnabledRefRO<|ReadOnly<|GetComponentData<|GetSingleton<|\bin\s+)(\w+)',body)
    writes = names(r'(?:RefRW<|EnabledRefRW<|ReadWrite<|GetSingletonRW<|\bref\s+|SetComponentEnabled<|RemoveComponent<)(\w+)',body)
    for t,ro in re.findall(r'Get(?:Buffer|Component)Lookup<(\w+)>\((true|false)?\)',body):
        (reads if ro=='true' else writes).append(t)
    access = []
    for kind,values in (('R',reads),('W',writes)):
        found = sorted(set(values)&components)
        if found:
            access.append(kind+' '+', '.join(found))
    if base.endswith('Group'): access = ['그룹']
    if base.endswith('CommandBufferSystem'): access = ['Playback']
    marks = '/'.join(str(len(re.findall(pattern,body))) for pattern in [r'\.Schedule\w*\(',r'\.(?:AddReader|SetWriter)\(',r'\.AddJobHandleForProducer\('])
    refs = sum(name in s for s in tests.values())
    lines.append(f"|{pos}|[{name}](../{path}#L{anchor})|{' / '.join([parent]+cond)}|{'<br>'.join(access) or '별도 확인 필요'}|{marks}|{refs}|")
lines += ['', '## 대조 결과', '', f'관측에만 존재하는 시스템 {sorted(set(order)-set(systems))}', '',
          f'정규식으로 추출한 조건 중 양쪽이 관측된 before/after {compared}개에 대해 공통 부모와 상대 순서를 확인했다. 관측된 프로젝트 자식들 사이의 OrderFirst/기본/OrderLast 순서와 소스 부모도 확인했다.',
          '',f'부모/순서/미등록 차이 {errors if order else "관측 전"}', '',
          '대조에서 제외된 참조(선언 → 대상) ' + ', '.join(sorted(unchecked)),
          '', '## 소스 구성', '', '|경로|C# 파일|줄 수|','|---|---:|---:|']
for sub in sorted({p.relative_to(root).parts[2] for p in cs}):
    subset = [p for p in cs if p.relative_to(root).parts[2]==sub]
    lines.append(f'|{sub}|{len(subset)}|{sum(len(read(p).splitlines()) for p in subset)}|')
print(len(systems),Counter(v[0] for v in systems.values()),errors)
evidence.mkdir(exist_ok=True,parents=True)
paths = [f for name in ['Assets/Scripts','Assets/Editor','Docs','Packages','ProjectSettings'] for f in (root/name).rglob('*') if f.is_file() and 'SessionA' not in f.name]
digest = ''.join(hashlib.sha256(f.read_bytes()).hexdigest()+'  '+f.relative_to(root).as_posix()+'\n' for f in sorted(paths))
baseline = evidence/'inputs.sha256'
assert read(baseline)==digest, 'Input changed'
assert not errors and set(order)<=set(systems) and len(order)==131 and len(systems)==134, 'Audit registration changed'
(here/'Systems.md').write_text('\n'.join(lines)+'\n', encoding='utf-8')
for xml in sorted([*evidence.glob('*.xml'), *evidence.glob('*/*.xml')]):
    suite = ET.parse(xml).getroot()
    cases = list(suite.iter('test-case'))
    print(xml.name, len(cases), Counter(c.get('result') for c in cases))
    for case in cases:
        if case.get('result')!='Passed':
            print(case.get('fullname'),case.findtext('failure/message','')[:160])

