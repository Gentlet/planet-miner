"""Emulate a local sync client ignoring the advisory lock, within a new isolated trial."""
import hashlib
import json
import os
from pathlib import Path
import re
import sys
import time

ws = Path(__file__).resolve().parents[2]
assert str(ws) == r'C:\Users\cyc07\orca\workspaces\planet miner\planetminer-content-mod'
assert Path.cwd().resolve() == ws
run = sys.argv[1]
assert re.fullmatch('Race[0-9]{1,2}',run)
base = ws/'Library/ModSystemValidation'
root = base/run
ready = base/'WriterRace.ready'
record = ws/'ModSystemResults/Evidence'/(run+'-External.json')
assert not ready.exists() and not record.exists() and not root.exists()


def guard(path):
    assert path.is_relative_to(ws) and path.resolve() == path
    for parent in (path,*path.parents):
        if parent.exists():
            assert not parent.is_symlink() and not parent.is_junction()


def wait(condition):
    end = time.monotonic()+180
    while not condition():
        if time.monotonic()>end:
            raise RuntimeError('Timeout in '+run)
        time.sleep(0.005)


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


guard(root)
guard(ready)
guard(record.parent)
root.mkdir()
ready.write_text(run,encoding='ascii')
log = {}
for case in ('same','different','unreadable','removed'):
    folder = root/case
    saves = folder/'Saves'
    slot = saves/'slot-01.sav'
    foreign = folder/'sync.new'
    wait(lambda:(folder/'armed').is_file())
    for path in (saves,slot,foreign):
        guard(path)
    before,after = sha(slot),sha(foreign)
    assert before != after
    (folder/'watching').touch(exist_ok=False)
    def during():
        return list(saves.glob('slot-01.sav.*.tmp'))
    wait(during)
    assert len(during())==1 and (saves/'slot-01.sav.lock').is_file()
    if case=='removed':
        os.rename(slot,folder/'relocated.sav')
    else:
        os.replace(foreign,slot)
    assert len(during())==1
    log[case]=dict(process=os.getpid(),replacedWhileWriting=True,first=before,external=after)
    wait(lambda:(folder/'done').is_file())
    log[case]['final'] = sha(slot) if slot.exists() else None
    log[case]['observedStatus'] = (folder/'done').read_text(encoding='utf-8-sig')
    log[case]['protected'] = log[case]['final']==(None if case=='removed' else after)
    print(case,log[case]['observedStatus'],log[case]['protected'])
assert ready.read_text(encoding='ascii') == run
ready.rename(root/'trial.txt')
record.write_text(json.dumps(log,indent=2)+'\n',encoding='utf-8')
