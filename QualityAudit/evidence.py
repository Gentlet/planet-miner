"""Check saved reports and generate per-case, fixture and transport summaries without running Unity."""
from pathlib import Path
from collections import Counter
import csv
import hashlib
import math
import re
import xml.etree.ElementTree as ET

here = Path(__file__).resolve().parent
evidence = here.parent/'TestResults/SessionA'
labels = ['baseline', 'noScene', 'saveOnly', 'modOnly', 'probe1', 'probe2', 'probe3/probe3', 'edge1', 'release1', 'flow1', 'flow2/flow2']
labels.extend(['slot1/slot1','slot2/slot2','cargo1/cargo1'])
active = ['probe3/probe3', 'edge1', 'release1', 'flow2/flow2','slot2/slot2','cargo1/cargo1']
for run in ('probe3','flow2','slot1','slot2','cargo1'):
    assert (evidence/run/'before.sha256').read_bytes()==(evidence/run/'after.sha256').read_bytes()
for line in (evidence/'slot2/before.sha256').read_text().splitlines():
    digest, name = line.split('  ')
    assert hashlib.sha256((here.parent/name).read_bytes()).hexdigest()==digest, name
rows = ['# 실제 실행 내역', '', '원본은 TestResults/SessionA 아래에 있다. 각 실행명에 .xml 또는 .log를 붙인다. 시간은 XML의 초 단위 duration이다. 경고 열은 해당 Editor 종료 로그에 기록된 수이며 살아 있는 객체의 누적량은 알 수 없다. –는 로그에 해당 표기가 없다는 뜻이다.', '',
        '|실행|통과|실패|기타|초|Preview|Persistent 또는 스택 합계|','|---|---:|---:|---:|---:|---:|---:|']
results = {}
for label in labels+['scene1','scene2']:
    stem = evidence/label
    log = stem.with_suffix('.log').read_text(encoding='utf-8',errors='replace')
    preview = re.findall(r'Leak detected: (\d+) preview',log)
    found = re.findall(r'Found (\d+) leak\(s\) from callstack',log)
    allocations = re.findall(r'Persistent allocates (\d+) individual',log)
    summary = str(sum(map(int,found))) if found else ','.join(allocations) or '–'
    values = '–|–|–|–'
    if label in labels:
        suite = ET.parse(stem.with_suffix('.xml')).getroot()
        tests = list(suite.iter('test-case'))
        counts = Counter(t.get('result') for t in tests)
        assert len(tests)==int(suite.get('total')) and tests
        assert all(counts[k]==int(suite.get(k.lower())) for k in ['Passed','Failed','Skipped','Inconclusive'])
        values = f"{counts['Passed']}|{counts['Failed']}|{len(tests)-counts['Passed']-counts['Failed']}|{float(suite.get('duration')):.3f}"
        results[label] = tests
    if label in active+['scene2']:
        digest, source = stem.with_suffix('.sha256').read_text().split()
        assert hashlib.sha256((here/'Probes'/source).read_bytes()).hexdigest()==digest
    rows.append(f"|{label}|{values}|{','.join(preview) or '–'}|{summary}|")
for old, new in [('probe2', 'probe3/probe3'), ('flow1','flow2/flow2')]:
    def signatures(label):
        return sorted((t.get('fullname'),t.get('result')) for t in results[label])
    assert signatures(old)==signatures(new)
rows += ['', '## 중복을 뺀 추가 시험', '', '|실행|케이스|판정|첫 실패 메시지|','|---|---|---|---|']
unique = {}
for label in active:
    for t in results[label]:
        name = t.get('fullname')
        assert name not in unique
        unique[name] = t.get('result')
        message = t.findtext('failure/message','').strip().split('\n')[0].replace('|','/')
        rows.append(f'|{label}|{name}|{unique[name]}|{message}|')
rows += ['', '## 운송 관측', '', 'nearest rank, 단위 ms. ecsMs는 fixture의 Tick 계측 시간이다. updateIntervalMs는 CSV 작성, 검사, yield 대기를 포함한 Editor 코루틴 반복 시작 간격이다. 간격의 첫 행은 이전 시각이 없어 제외한다.', '',
         '|실행/항목|표본|중앙|P95|P99|최대|>16.67|>33.33|','|---|---:|---:|---:|---:|---:|---:|---:|']
for label, path in [('flow1',evidence/'transport-aa7d9f2701eb4d759b226f1e156d48a4.csv'), ('flow2', evidence/'flow2/transport.csv')]:
    data = list(csv.DictReader(path.read_text(encoding='utf-8-sig').splitlines()))
    assert [int(d['tick']) for d in data]==list(range(2000))
    assert {int(d['totalIron']) for d in data}=={1800}
    for field in ['ecsMs','updateIntervalMs']:
        seq = sorted(float(d[field]) for d in data[int(field=='updateIntervalMs'):])
        points = [seq[math.ceil(p*len(seq))-1] for p in [.5,.95,.99,1]]
        stats = points+[sum(v>t for v in seq) for t in [16.67,33.33]]
        rows.append(f"|{label}/{field}|{len(seq)}|"+'|'.join(map(str, stats))+'|')
    memory = [int(d['managedBytes']) for d in data]
    print(label, 'managed',min(memory),max(memory),'waves',data[-1]['completedWaves'],'peak',max(int(d['workers']) for d in data))
rows += ['', '## 기존 EditMode fixture별 통과 수', '', 'baseline의 실제 test-case 기준이다. 파라미터 조합을 각각 센다. 라인 커버리지는 측정하지 않았다.', '', '|테스트 클래스|통과|','|---|---:|']
assert all(t.get('result')=='Passed' for t in results['baseline'])
fixtures = Counter(t.get('classname') for t in results['baseline'])
for name,n in sorted(fixtures.items()):
    rows.append(f'|{name}|{n}|')
print('fixtures',len(fixtures),'additional',Counter(unique.values()))
(here/'Cases.md').write_text('\n'.join(rows)+'\n',encoding='utf-8')

