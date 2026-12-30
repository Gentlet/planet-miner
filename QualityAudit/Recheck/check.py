"""Run one additional EditMode fixture against the frozen Session A repair, keeping all evidence."""
import hashlib
import os
from pathlib import Path
import re
import subprocess
import sys
import xml.etree.ElementTree as xml
from collections import Counter

here = Path(__file__).resolve().parent
root = here.parents[1]
evidence = root / 'TestResults/SessionARecheck'
full = root / 'TestResults/SessionARepairs/full03/input.txt'
scope = evidence / 'scope.txt'
tests = root / 'Assets/Editor/Tests'
lock = root / 'Temp/UnityLockfile'


def require(value, msg):
    if not value:
        raise SystemExit(msg)


def git(*args, stdin=None):
    return subprocess.check_output(['git', *args], input=stdin, encoding='utf-8').strip()


def digest(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def no_editor():
    require(not lock.exists(), 'Editor lock present')
    code = """$ErrorActionPreference = 'Stop'
    $root = (Get-Location).Path
    if (Get-CimInstance -ClassName Win32_Process -Filter "Name='Unity.exe'" |
        Where-Object { $_.CommandLine -and $_.CommandLine.Contains($root) }) { exit 1 }"""
    subprocess.run(['powershell.exe', '-NoProfile', '-NonInteractive', '-Command', code], check=True)


def frozen():
    require(Path.cwd() == root == Path(git('rev-parse', '--show-toplevel')).resolve(),
            'This runner is pinned to the existing Session A workspace')
    require(all(p.resolve() == p for p in (evidence, tests, scope, full)), 'Unexpected directory redirect')
    require(git('branch', '--show-current') == 'Gentlet/planetminer-quality-audit'
            and git('rev-parse', 'HEAD') == '8df579a3b4300d3c464fb17eb9d41cac4adb6f87'
            and not git('diff', '--cached', '--name-only'), 'Workspace has changed')
    require(digest(scope) == '38f1a20f2b1a494d789282d2ab472d89aad2a204eab29d3cdee61b7b37019ca0'
            and digest(full) == 'fca178d7abef557725993e7c30b873016b2e3e07a5cf18f3878166a87a3238d2',
            'Fingerprint mismatch')
    selected = dict(row.split('  ', 1)[::-1] for row in full.read_text('utf-8-sig').splitlines())
    files = dict(row.split('  ', 1)[::-1] for row in scope.read_text('utf-8').splitlines())
    require(set(git('diff', '--name-only', 'HEAD').splitlines()) == set(selected)
            and not git('ls-files', '--others', '--exclude-standard', '--', 'Assets/Scripts', 'Assets/Editor')
            and all(files[k] == v for k, v in selected.items()), 'Changed script inventory')
    hashes = git('hash-object', '--stdin-paths', stdin='\n'.join(files) + '\n').splitlines()
    require(list(files.values()) == hashes, 'Changed inputs')
    return f'{len(files)} {digest(scope)}  scope.txt\n{len(selected)} {digest(full)}  full03/input.txt\n'


def run(group, label):
    require(re.fullmatch('[A-Z][A-Za-z0-9]+', group) and re.fullmatch('[a-z][a-z0-9_-]*', label),
            'Use the fixture suffix and a unique lower-case label')
    before = frozen()
    no_editor()
    name = 'SessionAC' + group
    probe = here / 'Probes' / (name + '.cs')
    dest = tests / probe.name
    meta = dest.with_suffix('.cs.meta')
    data = probe.read_bytes()
    require(probe.resolve() == probe and not dest.exists() and not meta.exists(), 'Check probe paths')
    out = evidence / label
    out.mkdir(exist_ok=False)
    tmp = out / 'tmp'
    tmp.mkdir()
    env = dict(os.environ, TEMP=str(tmp), TMP=str(tmp), UNITY_PROJECT_PATH=str(root), SESSION_A_RESULTS=str(out))
    args = ['unity', 'test', str(root), '--editor-version', '6000.6.8f1', '--mode', 'EditMode',
            '--timeout', '5400', '--output', str(out/'results.xml'), '--format', 'json',
            '--filter', name, '--', '-logFile', str(out/'editor.log'), '-job-worker-count', '6',
            '-perfTestResults', str(out/'perf.json')]
    (out/'options.txt').write_text('\n'.join(args), encoding='utf-8')
    (out/'before.txt').write_text(before, encoding='utf-8')
    (out/(probe.name + '.txt')).write_bytes(data)
    (out/'probe.sha256').write_text(hashlib.sha256(data).hexdigest() + '  ' + probe.name + '.txt\n')
    with dest.open('xb') as script:
        script.write(data)
    with (out/'cli.txt').open('xb') as log:
        result = subprocess.run(args, env=env, stdout=log, stderr=subprocess.STDOUT)
    (out/'exit.txt').write_text(str(result.returncode))
    no_editor()
    require(dest.resolve() == dest and dest.read_bytes() == data, 'Probe changed while Unity ran')
    require(not meta.exists() or (meta.resolve() == meta and
            re.fullmatch(r'fileFormatVersion: 2\s+guid: [a-f0-9]{32}\s*', meta.read_text())),
            'Unexpected .meta, manual inspection required')
    dest.unlink()
    if meta.exists():
        meta.unlink()
    (out/'after.txt').write_text(frozen(), encoding='utf-8')
    print(label, 'Unity CLI exit', result.returncode)
    if not (out/'results.xml').exists():
        if (out/'editor.log').exists():
            for line in (out/'editor.log').read_text('utf-8', errors='replace').splitlines():
                if 'error CS' in line:
                    print(line[:400])
        raise SystemExit('No NUnit XML')
    cases = list(xml.parse(out/'results.xml').iter('test-case'))
    require(cases and all(name in c.get('fullname', '') for c in cases), 'Unexpected test selection')
    print(Counter(c.get('result') for c in cases))
    for c in cases:
        print(c.get('fullname'), c.get('result'), c.findtext('failure/message', '')[:450],
              c.findtext('failure/stack-trace', '')[:205])
    return result.returncode or int(any(c.get('result') != 'Passed' for c in cases))


if __name__ == '__main__':
    if sys.argv[1:] == ['--check']:
        print(frozen())
    else:
        require(len(sys.argv) == 3, 'check.py FIXTURE_SUFFIX UNIQUE_LABEL | --check')
        sys.exit(run(*sys.argv[1:]))
