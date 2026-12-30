"""Dedicated, source-pinned EditMode / saved scene probes for this workspace only."""
import os
import re
import subprocess
import sys
from collections import Counter
from xml.etree import ElementTree
from snapshot import here, root, evidence, sources, inventory, require, digest, no_editor, tests
import verify as previous


# Short substrings can also select the load fixture, which writes four fixed paths in Logs.
focused_suites = {
    'ConstructionToolTests', 'ContentSaveCompatibilityTests', 'ModSelectionTests',
    'DroneStationDemolitionTests', 'DroneStationWorldTests', 'DroneStationLifecycleTests',
    'PackBehaviorTests', 'UndergroundTransportTests', 'WorldInputPipelineTests', 'DroneReturnTests',
    'GameSessionStartViewTests', 'DroneDemolitionTests', 'DroneRetargetingTests', 'DroneTaskPlanningTests',
}


def protect_inputs():
    return ''.join(digest(p) + '  ' + p.relative_to(root).as_posix() + '\n' for p in sorted(previous.scene_inputs))


def repeat_history(data):
    # Vary only the NUnit case number and its slot directory. Keep the menu steps and all assertions.
    signature = b'TwoRejectedFiles_KeepIndependentWarningsWhenTheFirstReturns('
    base = b'"history");'
    require(data.count(signature + b')') == 1 and data.count(base) == 1, 'Unexpected history probe')
    param = b'[Values(' + b', '.join(str(i).encode() for i in range(1, 33)) + b')] int trial'
    return data.replace(signature, signature + param).replace(base, b'"history" + trial);')


def run(revision, label, mode, selection=''):
    require(re.fullmatch(r'rev[0-9]+', revision) and re.fullmatch('[a-z][a-z0-9_-]+', label), 'Label')
    require(mode in ('scene', 'probes', 'fixtures', 'edge', 'focus', 'history', 'io', 'menu', 'selection'), 'Mode')
    require(re.fullmatch('[A-Za-z0-9_.;]*', selection), 'Filter')
    frozen = (evidence/revision/'input.txt').read_bytes()
    require(inventory(sources()[1]).encode() == frozen, 'Recheck revision')
    no_editor()
    originals = here.parent/'Recheck/Probes'
    scene = mode == 'scene'
    if scene:
        editor = Path(os.environ.get('UNITY_EDITOR_PATH', '')).expanduser()
        require(editor.is_file(), 'Set UNITY_EDITOR_PATH to the Unity 6000.6.8f1 Editor executable')
        require(re.fullmatch(r'clip(before|after)[0-9]+', label), 'Scene label')
        files = [here.parent/'Probes/SessionAPlay.cs', originals/'SessionACScene.cs']
    elif mode in ('probes', 'fixtures'):
        # "valid" and "rejected" directories are reused in the old individual fixtures.
        files = [file for file in sorted(originals.glob('SessionAC*.cs')) if file.stem != 'SessionACScene'
                 and ((file.stem in ('SessionACClaims', 'SessionACRestore')) == (mode == 'fixtures'))]
        require(len(files) == (12 if mode == 'probes' else 2), 'Fixture inventory')
    elif mode == 'history':
        require(not selection and re.fullmatch('history[0-9]+', label), 'History label or filter')
        files = [here/'Probes/S11RejectionHistory.cs']
    elif mode == 'io':
        require(not selection and re.fullmatch('io[0-9]+', label), 'IO label or filter')
        files = [here/'Diagnostics/SlotPublicationExperiment.cs']
    elif mode == 'menu':
        require(not selection and re.fullmatch('menu[0-9]+', label), 'Menu label or filter')
        files = [here/'Diagnostics/RejectedOverwriteMenu.cs']
    elif mode == 'selection':
        require(not selection and re.fullmatch('selection[0-9]+', label), 'Selection label or filter')
        files = [here/'Diagnostics/SelectionButtonTrace.cs']
    elif mode == 'edge':
        files = sorted((here/'Probes').glob('S11*.cs'))
        if selection:
            names = set(selection.split(';'))
            files = [f for f in files if f.stem in names]
            require(names == {f.stem for f in files}, 'Unknown edge fixture')
        require(files, 'No edge cases')
    else:
        require(set(selection.split(';')) <= focused_suites, 'Use only the isolated focused test suites')
        files = []
    if files and not scene:
        selection = ';'.join(file.stem for file in files)
    out = evidence / label
    out.mkdir(exist_ok=False)
    tmp = out / 'tmp'
    tmp.mkdir()
    env = dict(os.environ, TEMP=str(tmp), TMP=str(tmp), UNITY_PROJECT_PATH=str(root), SESSION_A_RESULTS=str(out))
    args = ['unity', 'test', str(root), '--editor-version', '6000.6.8f1', '--mode', 'EditMode',
            '--timeout', '5400', '--output', str(out/'results.xml'), '--format', 'json',
            '--filter', selection, '--', '-logFile', str(out/'editor.log'), '-job-worker-count', '6',
            '-perfTestResults', str(out/'perf.json')]
    if scene:
        args = [str(editor.resolve()), '-batchmode', '-projectPath', str(root),
                '-executeMethod', 'SessionAPlay.Run', '-logFile', str(out/'editor.log'),
                '-job-worker-count', '6', '-sessionAAudit', label]
    (out/'options.txt').write_bytes('\n'.join(args).encode())
    (out/'input.txt').write_bytes(frozen)
    (out/'before.sha256').write_bytes(protect_inputs().encode())
    pending = {}
    for file in files:
        dest = tests / file.name
        meta = dest.with_suffix('.cs.meta')
        require(file.resolve() == file and not dest.exists() and not meta.exists() and
                dest.resolve() == dest and meta.resolve() == meta, 'Probe file collision')
        data = file.read_bytes()
        if mode == 'history':
            data = repeat_history(data)
        if scene:
            require(data.count(b'"TestResults", "SessionA",') == 1, 'Missing isolation point')
            data = data.replace(b'"TestResults", "SessionA",', b'"TestResults", "SessionAResolution",')
        (out/(file.name + '.txt')).write_bytes(data)
        pending[dest] = data
    installed = []
    try:
        for dest, data in pending.items():
            with dest.open('xb') as script:
                script.write(data)
                installed.append(dest)
        with (out/'cli.txt').open('xb') as log:
            result = subprocess.run(args, env=env, stdout=log, stderr=subprocess.STDOUT)
        (out/'exit.txt').write_text(str(result.returncode))
    finally:
        no_editor()
        for dest in installed:
            meta = dest.with_suffix('.cs.meta')
            require(dest.resolve() == dest and dest.read_bytes() == pending[dest], 'Probe was modified')
            require(not meta.exists() or (meta.resolve() == meta and
                    re.fullmatch(r'fileFormatVersion: 2\s+guid: [a-f0-9]{32}\s*', meta.read_text())),
                    'Unexpected probe metadata')
            dest.unlink()
            if meta.exists():
                meta.unlink()
    (out/'after.sha256').write_bytes(protect_inputs().encode())
    (out/'after.txt').write_bytes(inventory(sources()[1]).encode())
    require((out/'after.txt').read_bytes() == frozen and
            (out/'before.sha256').read_bytes() == (out/'after.sha256').read_bytes(), 'Inputs have changed')
    print(revision, label, mode, result.returncode)
    if scene:
        print((out/'play.txt').read_text(encoding='utf-8')[-500:])
        trace = (out/'clipboard.txt').read_text(encoding='utf-8').strip()
        print(trace[-650:])
        require((out/'success').read_text() == 'PASS' and previous.clipboard(trace, label) == 'PASS',
                'Play or clipboard failed')
    else:
        if not (out/'results.xml').exists():
            if (out/'editor.log').exists():
                for line in (out/'editor.log').read_text('utf-8', errors='replace').splitlines():
                    if 'error CS' in line:
                        print(line[:320])
            raise SystemExit('Missing NUnit XML')
        cases = list(ElementTree.parse(out/'results.xml').iter('test-case'))
        print(Counter(c.get('result') for c in cases))
        for c in cases:
            if c.get('result') != 'Passed':
                print(c.get('fullname'), c.get('result'), c.findtext('failure/message', '')[:320],
                      c.findtext('failure/stack-trace', '')[:210])
        require(cases and all(any(p in c.get('fullname') for p in selection.split(';')) for c in cases), 'Selection')
    return result.returncode


if __name__ == '__main__':
    sys.exit(run(*sys.argv[1:]))
