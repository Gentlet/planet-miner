"""Run the existing isolated menu Play test with a separate input observer."""
from pathlib import Path
import re
import subprocess
import sys
from check import digest, frozen, here, lock, no_editor, require, root, tests

require(len(sys.argv) == 2 and re.fullmatch(r'clip(before|after)[0-9]+', sys.argv[1]),
        'scene.py clipbeforeNN | clipafterNN')
label = sys.argv[1]
out = root / 'TestResults/SessionA' / label
src = here / 'Probes/SessionACScene.cs'
target = tests / src.name
meta = target.with_suffix('.cs.meta')
before = frozen()
no_editor()
require(out.resolve() == out and not out.exists() and target.resolve() == target and
        not any(p.exists() for p in (target, meta, tests/'SessionAPlay.cs', tests/'SessionAPlay.cs.meta')),
        'Check probes and output folder')
data = src.read_bytes()
with target.open('xb') as probe:
    probe.write(data)
result = subprocess.run([sys.executable, '-X', 'utf8', str(here.parent/'run.py'), 'scene', label], cwd=root)
no_editor()
require(target.is_file() and target.read_bytes() == data and not lock.exists()
        and (not meta.exists() or (meta.resolve() == meta and
             re.fullmatch(r'fileFormatVersion: 2\s+guid: [a-f0-9]{32}\s*', meta.read_text()))),
        'Unexpected probe files, inspect manually')
target.unlink()
if meta.exists():
    meta.unlink()
require(before == frozen(), 'Inputs changed')
with (out/'checked.txt').open('x') as file:
    file.write(before)
with (out/'SessionACScene.cs.txt').open('xb') as file:
    file.write(data)
with (out/'observer.sha256').open('x') as file:
    file.write(digest(out/'SessionACScene.cs.txt') + '  SessionACScene.cs.txt\n')
trace = out/'clipboard.txt'
if trace.is_file():
    print(trace.read_text('utf-8-sig'))
require(result.returncode == 0 and (out/'success').is_file() and trace.is_file()
        and (out/'before.sha256').read_bytes() == (out/'after.sha256').read_bytes(), 'Menu or observer incomplete')
require(trace.read_text('utf-8-sig').rstrip().endswith(' / PASS'), 'Inspect the independent clipboard outcome')
