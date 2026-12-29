"""Check the standalone authoring tool in a clean folder using only shipped packs and survey evidence."""
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

here = Path(__file__).resolve().parents[1]
root = here.parent
assert Path.cwd().resolve() == root
work = root/'Library/ModSystemValidation/ToolTemp'
evidence = here/'Evidence'
surveys = evidence/'ReleaseSurvey'
archive = here/'ModKit-1.2.0.zip'
pack = here/'Sounding-1.1.0.zip'
base = root/'Sounding/Sounding-1.0.0.zip'


def checksum(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def read(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def check(label):
    assert label.isalnum()
    out = evidence/'ModKit'/label
    assert not out.exists()
    sandbox = Path(tempfile.mkdtemp(prefix='portable-', dir=work))
    env = dict(os.environ, TMP=str(sandbox), TEMP=str(sandbox), TMPDIR=str(sandbox), PYTHONDONTWRITEBYTECODE='1')
    result = dict(source=archive.name, sha256=checksum(archive), bytes=archive.stat().st_size,
                  sandbox=sandbox.relative_to(root).as_posix(), runs=[])
    replica = sandbox/'replica.zip'
    subprocess.run([sys.executable,'-B','-X','utf8',str(root/'Tools/ModKit/release.py'),str(replica)],
                   cwd=root, check=True, env=env)
    assert archive.read_bytes() == replica.read_bytes()
    result['reproduced'] = True
    with zipfile.ZipFile(archive) as z:
        assert z.testzip() is None and len(z.namelist()) == len(set(z.namelist()))
        assert all((sandbox/name).resolve().is_relative_to(sandbox/'ModKit') for name in z.namelist())
        z.extractall(sandbox)
        result['files'] = len(z.namelist())
    listing = (sandbox/'ModKit/Checksums.sha256').read_text('utf8').splitlines()
    assert len(listing) == result['files'] - 1
    for line in listing:
        digest, name = line.split('  ', 1)
        assert digest == checksum(sandbox/'ModKit'/name)

    def run(*args, code=0):
        args = list(map(str,args))
        proc = subprocess.run([sys.executable,'-I','-B','-X','utf8','ModKit',*args],
                              cwd=sandbox, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        lines = proc.stdout.decode('utf8').strip().splitlines()
        print(' '.join(args[:3]), proc.returncode)
        result['runs'].append(dict(args=[s.replace(str(root),'<workspace>') for s in args],
                                   code=proc.returncode, expected=code, output=lines))
        if proc.returncode != code:
            print('\n'.join(lines[:10]))
            raise RuntimeError(f'unexpected exit {proc.returncode} in {sandbox}')

    run('check','--base-only','--profile','base.json')
    run('check','--mods','ModKit/Examples/Mods','--strict','--profile','examples.json')
    run('check','ModKit/Examples/Mods/condensate','--strict','--json','condensate.json','--html','condensate.html')
    run('check',base,'--profile','old.json','--strict')
    run('check',pack,'--strict','--survey',surveys/'sounding-survey.json','--profile','sound.json',
        '--json','check.json','--html','check.html','--zip','Runtime.zip')
    run('check',here/'Release/sounding','--against','sound.json','--profile','folder.json')
    run('check','Runtime.zip','--against','sound.json','--zip','Roundtrip.zip')
    assert (sandbox/'Runtime.zip').read_bytes() == (sandbox/'Roundtrip.zip').read_bytes()
    with zipfile.ZipFile(sandbox/'Runtime.zip') as z:
        assert len(z.namelist()) == 57
        for name in z.namelist():
            assert z.read(name) == (here/'Release'/name).read_bytes()
    run('diff','old.json','sound.json','--json','delta.json',code=3)
    run('diff','folder.json','sound.json')
    run('check',pack,'--strict','--mods',root/'Examples/Mods','--against','sound.json',
        '--survey',surveys/'combined-survey.json','--profile','all.json',
        '--json','all-check.json','--snapshot','AllPacks',code=3)
    run('check','--mods','AllPacks/Mods','--strict','--against','AllPacks/Profile.json','--profile','copied.json')
    run('diff','all.json','copied.json')
    run('power','40','36','14','--ratio','0.8','--json','threshold.json')
    run('power','40','100','--fuel-generator','50','--fuel-generator','100','--ratio','1','--json','priority.json')
    run('power','1000000','1000000','0.0010000005131587386','--ratio','1',
        '--fuel-generator','0.0010000003967434168','--json','precision.json')
    assert all(row['eligible'] for row in read(sandbox/'threshold.json')['rows'])
    assert read(sandbox/'priority.json')['rows'][0]['generation'] == [4,2,4]
    assert not any(row['eligible'] for row in read(sandbox/'precision.json')['rows'])
    old = checksum(sandbox/'sound.json')
    run('check','Runtime.zip','--profile','sound.json',code=2)
    assert old == checksum(sandbox/'sound.json')
    run('check',pack,'--survey',evidence/'LoaderMatrixFinalKit/sounding-survey.json',code=2)
    mutant = sandbox/'mutant'
    shutil.copytree(here/'Release/sounding',mutant)
    raw = read(mutant/'manifest.json')
    del raw['recipes'][15]['id']
    (mutant/'manifest.json').write_text(json.dumps(raw, indent=2, ensure_ascii=False),encoding='utf8')
    run('check','mutant','--zip','bad.zip','--json','bad.json',code=1)
    assert not (sandbox/'bad.zip').exists()
    assert '$.recipes[15].id' in (sandbox/'bad.json').read_text('utf8')
    out.mkdir()
    for name in ['sound.json','delta.json','threshold.json','precision.json','priority.json','check.html','check.json',
                 'all-check.json','bad.json','all.json']:
        shutil.copyfile(sandbox/name,out/name)
    result['runtimeArchive'] = checksum(sandbox/'Runtime.zip')
    (out/'Report.json').write_text(json.dumps(result,indent=2,ensure_ascii=False),encoding='utf8')
    print(len(result['runs']), 'checks /', out)


if __name__ == '__main__':
    check(sys.argv[1])
