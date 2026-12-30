"""Attach a completion/save observer to the isolated V2 Play run. Preserve the original Play test."""
from hashlib import sha256
from pathlib import Path
import re
import subprocess
import sys

here = Path(__file__).resolve().parent
root = here.parent
if len(sys.argv) != 2 or not re.fullmatch(r'recipeplay[0-9]+', sys.argv[1]):
    raise SystemExit("run_recipe_play.py recipeplayNN")
label = sys.argv[1]
output = root / 'TestResults/SessionA' / label
source = here / 'Probes/SessionARecipePlay.cs'
target = root / 'Assets/Editor/Tests' / source.name
meta = target.with_suffix('.cs.meta')
lock = root / 'Temp/UnityLockfile'


def git(*args):
    return subprocess.check_output(['git', *args], cwd=root, encoding='utf-8').strip()


if (Path(git('rev-parse', '--show-toplevel')).resolve() != root or
        git('rev-parse', 'HEAD') != '8df579a3b4300d3c464fb17eb9d41cac4adb6f87' or
        git('branch', '--show-current') != 'Gentlet/planetminer-quality-audit'):
    raise SystemExit("Wrong workspace")
if (target.resolve() != target or output.resolve() != output or lock.exists() or output.exists() or
        target.exists() or meta.exists() or target.with_name('SessionAPlay.cs').exists() or
        target.with_name('SessionAPlay.cs.meta').exists()):
    raise SystemExit("Check editor lock, run label and probe files")
reference = root / 'TestResults/SessionARepairs/full03/input.txt'
fingerprint = reference.read_bytes()


def check_inputs():
    hashes = dict(line.split('  ', 1)[::-1] for line in fingerprint.decode('utf-8-sig').splitlines())
    paths = git('diff', '--name-only', 'HEAD', '--', 'Assets/Scripts', 'Assets/Editor').splitlines()
    extra = git('ls-files', '--others', '--exclude-standard', '--', 'Assets/Scripts', 'Assets/Editor')
    if extra or set(paths) != set(hashes) or git('hash-object', '--', *hashes).splitlines() != list(hashes.values()):
        raise SystemExit("Script inputs differ from full03")


check_inputs()
expected = source.read_bytes()
with target.open('xb') as file:
    file.write(expected)
completed = None
try:
    completed = subprocess.run([sys.executable, '-X', 'utf8', str(here / 'run.py'), 'scene', label], cwd=root)
finally:
    if completed is None or lock.exists() or not target.is_file() or target.read_bytes() != expected:
        print("Uncertain editor or file state. Check retained observer", target)
    else:
        target.unlink()
        if meta.is_file() and re.fullmatch(r'fileFormatVersion: 2\s+guid: [0-9a-f]{32}\s*', meta.read_text()):
            meta.unlink()
if output.is_dir():
    with (output / 'observer.sha256').open('x', encoding='utf-8') as file:
        file.write(f"{sha256(expected).hexdigest()}  {source.relative_to(root).as_posix()}\n")
    with (output / 'input.txt').open('xb') as file:
        file.write(fingerprint)
check_inputs()
trace = output / 'recipe.txt'
if (completed.returncode or not (output / 'success').is_file() or not trace.is_file() or
        not trace.read_text(encoding='utf-8-sig').strip().endswith('/ PASS') or
        (output / 'before.sha256').read_bytes() != (output / 'after.sha256').read_bytes()):
    raise SystemExit(f"Check {output}")
print(trace.read_text(encoding='utf-8-sig'))
