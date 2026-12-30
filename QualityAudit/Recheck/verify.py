"""Verify the frozen review's evidence. 0 = clean, 1 = tests red, 2 = inconsistent evidence."""
from collections import Counter
from hashlib import sha256
import gzip
import json
from pathlib import Path
import re
import struct
import sys
import xml.etree.ElementTree as ET

from check import digest, evidence, frozen, full, here, require, root

audit = root / 'TestResults/SessionA'
repairs = root / 'TestResults/SessionARepairs'
index = evidence / 'recheck.sha256'
probes = {
    'binding01': 'Binding', 'toolbar01': 'Toolbar', 'range01': 'Range',
    'profileworld01': 'ProfileWorld',
    'claims01': 'Claims', 'completion04': 'Completion', 'gesture01': 'Gesture', 'home01': 'Home',
    'liverelay04': 'LiveRelay', 'network02': 'Network', 'overwrite01': 'Overwrite',
    'relay01': 'Relay', 'restore03': 'Restore', 'retarget01': 'Retarget',
}
rechecks = {'completion03': 'completion04', 'restore01': 'restore02', 'liverelay03': 'liverelay04',
            'network01': 'network02', 'restore02': 'restore03'}
play = ('clipbefore03', 'clipafter01', 'clipbefore04')
scene_inputs = {root / name for name in (
    'Assets/Scenes/V2 Test Scene.unity', 'Assets/Scenes/V2 Test Scene/sub.unity',
    'Examples/Mods/automation/manifest.json', 'Assets/UniversalRenderPipelineGlobalSettings.asset')}


def read(path):
    return path.read_text('utf-8-sig')


def verified_list(path):
    paths = set()
    for row in read(path).splitlines():
        h, name = row.split('  ', 1)
        p = root / name
        require(p.resolve() == p and root in p.parents and p.is_file() and p not in paths and digest(p) == h, name)
        paths.add(p)
    require(paths, 'Empty manifest')
    return paths


def seal():
    paths = set()
    for directory in [here, evidence, *sorted(audit.glob('clip*'))]:
        require(directory.resolve() == directory and directory.is_dir(), directory)
        for path in directory.rglob('*'):
            if not path.is_file() or path == index or path.suffix in ('.pyc', '.lock'):
                continue
            if 'tmp' in path.relative_to(directory).parts or '__pycache__' in path.parts:
                continue
            require(path.resolve() == path, path)
            paths.add(path)
    if sys.argv[1:] == ['--seal']:
        with index.open('x', encoding='utf-8', newline='\n') as file:
            for path in sorted(paths):
                file.write(f'{digest(path)}  {path.relative_to(root).as_posix()}\n')
    require(verified_list(index) == paths, 'Review evidence inventory mismatch')
    print('SHA-256 recheck', len(paths))


def cases(path):
    run = ET.parse(path).getroot()
    rows = list(run.iter('test-case'))
    require(len(rows) == int(run.get('total')) and rows, path)
    outcomes = Counter(t.get('result') for t in rows)
    require(set(outcomes) <= {'Passed', 'Failed'}, path)
    for key in ('Passed', 'Failed'):
        require(outcomes[key] == int(run.get(key.lower())), path)
    return Counter((t.get('fullname'), t.get('result')) for t in rows)


def suite(folder, expected, frozen_text):
    result = folder/'results.xml'
    args = read(folder/'options.txt').splitlines()
    for flag, value in (('test', str(root)), ('--mode', 'EditMode'), ('--editor-version', '6000.6.8f1'),
                        ('--output', str(result)), ('-logFile', str(folder/'editor.log'))):
        actual = args[args.index(flag) + 1]
        if flag in ('test', '--output', '-logFile'):
            require(Path(actual).is_absolute() and Path(actual).resolve() == Path(value), (folder, flag))
        else:
            require(actual == value, (folder, flag))
    cli = read(folder/'cli.txt')
    start = re.search(r'(?m)^\{\s*"success"', cli)
    require(start, folder)
    summary, _ = json.JSONDecoder().raw_decode(cli[start.start():])
    tests = cases(result)
    failed = sum(n for (_, status), n in tests.items() if status == 'Failed')
    require(summary['command'] == 'test' and summary['success'] == (failed == 0), folder)
    if failed:
        require(any(e['code'] == 'TESTS_FAILED' for e in summary['errors']), folder)
    else:
        data = summary['data']
        require(Path(data['projectPath']) == root and Path(data['reports']['nunit']) == result
                and Path(data['output']) == result, folder)
    require('error CS' not in read(folder/'editor.log'), folder)
    if expected:
        fixture = 'SessionAC' + expected
        require(args[args.index('--filter') + 1] == fixture and all(fixture in name for name, _ in tests), folder)
        require(int(read(folder/'exit.txt')) == (8 if failed else 0), folder)
        require(read(folder/'before.txt') == read(folder/'after.txt') == frozen_text, folder)
        source = here/'Probes'/f'{fixture}.cs'
        archived = folder / (source.name + '.txt')
        require(archived.read_bytes() == source.read_bytes() and
                read(folder/'probe.sha256').strip() == digest(archived) + '  ' + archived.name, folder)
    else:
        require('--filter' not in args and read(folder/'input.txt') == read(full), folder)
        if (folder/'exit.txt').exists():
            require(int(read(folder/'exit.txt')) == 0, folder)
        for n, coal in ((10, 1), (50, 15), (100, 30)):
            report = json.loads(read(folder/f'Task920/load-{n}.json'))
            actual = [report[key] for key in ('Drones', 'PeakActiveDrones', 'InitialItems', 'Ticks',
                                              'Systems', 'CompletedWaves', 'CoalConsumed', 'UnityVersion')]
            require(actual == [n, n, n * 20, 2000, 113, 4, coal, '6000.6.8f1'], (folder, actual))
    print(folder.name, 'passed', sum(tests.values()) - failed, 'failed', failed)
    return tests, failed


def slot(path):
    data = path.read_bytes()
    magic, version, length = struct.unpack('<4sHq', data[:14])
    require(magic == b'PMGZ' and version == 1 and length == len(data) - 46, path)
    require(data[14:46] == sha256(data[:14] + data[46:]).digest(), path)
    payload = gzip.decompress(data[46:])
    require(payload[:4] == b'PMSV', path)
    return int.from_bytes(payload[4:6], 'little')


def clipboard(trace, label):
    require('SETUP OR OBSERVATION ERROR' not in trace and 'FrameReady' in trace, label)
    require('TickCompleted source=0, target=13000001, paid=True' in trace, label)
    require(f'Attached before={label.startswith("clipbefore")},' in trace, label)
    result = re.findall(r'Next TickCompleted\. Settings=(\d+), target=(\d+), paid=(True|False),', trace)
    require(len(result) == 1, label)
    settings, target, paid = result[0]
    require('BuildingSettings=' + settings + '. Target recipe=13000001, active=True' in trace, label)
    success = settings == target == '13000001' and paid == 'True'
    status = 'PASS' if success else 'FAIL'
    require(trace.endswith(' / ' + status), f'{label}: final tick conflicts with observer')
    return status


def scene(label, frozen_text):
    directory = audit / label
    probe = here / 'Probes/SessionACScene.cs'
    archived = directory / (probe.name + '.txt')
    require(archived.read_bytes() == probe.read_bytes() and
            read(directory/'observer.sha256').strip() == digest(archived) + '  ' + archived.name, directory)
    require(read(directory/(label + '.sha256')).strip() ==
            digest(here.parent/'Probes/SessionAPlay.cs') + '  SessionAPlay.cs', directory)
    require(read(directory/'before.sha256') == read(directory/'after.sha256') and
            verified_list(directory/'after.sha256') == scene_inputs and read(directory/'checked.txt') == frozen_text, directory)
    menu = read(directory/'play.txt').strip()
    require(read(directory/'success') == 'PASS' and menu.endswith('PASS') and
            'ticks 120 / Restored ticks verified' in menu, directory)
    trace = read(directory/'clipboard.txt').strip()
    status = clipboard(trace, label)
    print(label, 'menu PASS, clipboard', status)
    return int(status == 'FAIL')


def verify():
    require(sys.argv[1:] in ([], ['--seal']), 'verify.py [--seal]')
    frozen_text = frozen()
    for directory in (audit, repairs):
        print(directory.name, 'previous SHA-256', len(verified_list(directory/'evidence-index.sha256')))
    old = cases(audit/'baseline.xml')
    full_run, red = suite(evidence/'full01', None, frozen_text)
    for repeat in ('full02', 'full03', 'full04'):
        repeated, _ = suite(evidence/repeat, None, frozen_text)
        require(repeated == full_run, f'{repeat}: Full EditMode repetition differs')
    for repeat in ('full03', 'full04'):
        require(int(read(evidence/repeat/'exit.txt')) == 0, f'{repeat}: Final CLI exit code')
    require(full_run == cases(full.parent/'results.xml') and not (old - full_run), 'Baseline cases changed')
    print('original', sum(old.values()), 'added', sum((full_run - old).values()), 'unique', len(full_run))
    collected = Counter()
    failures = 0
    for label, group in probes.items():
        cases_run, count = suite(evidence/label, group, frozen_text)
        failures += count
        collected.update(cases_run)
    total = sum(collected.values())
    require(len({name for name, _ in collected}) == total == 74, 'Missing or duplicate independent test')
    for early, final in rechecks.items():
        require(cases(evidence/early/'results.xml') == cases(evidence/final/'results.xml'), early)
        final_log = read(evidence/final/'editor.log')
        require('Leak Detected : Persistent' not in final_log and 'Allocations on the JobTempAlloc' not in final_log, final)
    print('Additional EditMode', total, 'failed', failures)
    scenes_red = sum(scene(label, frozen_text) for label in play)
    saves = [p for d in [*(evidence/k for k in probes), *(audit/k for k in play)]
             for p in d.rglob('*.sav') if 'tmp' not in p.relative_to(d).parts]
    print('Selected PMGZ length and checksum OK, PMSV counts', dict(Counter(slot(p) for p in saves)))
    seal()
    print('Evidence verified. Test outcome', 'FAILED' if red + failures + scenes_red else 'PASSED')
    return int(bool(red + failures + scenes_red))


if __name__ == '__main__':
    try:
        outcome = verify()
    except (Exception, SystemExit) as problem:
        print('Evidence verification failed:', problem, file=sys.stderr)
        sys.exit(2)
    sys.exit(outcome)
