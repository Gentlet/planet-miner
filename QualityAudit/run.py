"""Run isolated session probes. Temporary Editor scripts never replace existing files."""
from pathlib import Path
import os
import sys
import subprocess
import hashlib
import re

audit = Path(__file__).resolve().parent
root = audit.parent
out = root/'TestResults/SessionA'
os.chdir(root)
mode, label = sys.argv[1:]
if mode not in ('probe','scene','baseline','leak','control','extra','flow','release','empty','slot','cargo') or not re.fullmatch('[a-zA-Z0-9_-]+',label):
    raise SystemExit('run.py baseline|probe|scene|leak|control|extra|flow|release|empty|slot|cargo UNIQUE_RUN_LABEL')
if Path(subprocess.check_output(['git','rev-parse','--show-toplevel'], encoding='utf-8').strip()).resolve() != root or subprocess.check_output(['git','rev-parse','HEAD']).decode().strip() != '8df579a3b4300d3c464fb17eb9d41cac4adb6f87':
    raise SystemExit('This runner is pinned to Session A')
if mode == 'scene':
    editor = Path(os.environ.get('UNITY_EDITOR_PATH', '')).expanduser()
    if not editor.is_file():
        raise SystemExit('Set UNITY_EDITOR_PATH to the Unity 6000.6.8f1 Editor executable')
if (root/'Temp/UnityLockfile').exists():
    raise SystemExit('Editor lock present')
if out.resolve() != out or any(out.glob(label+'.*')):
    raise SystemExit('Check evidence directory and choose a new run label.')
out = out/label
try:
    out.mkdir(parents=True,exist_ok=False)
except FileExistsError:
    raise SystemExit('Keep prior evidence. Choose a new run label.')
tmp = out/'tmp'
tmp.mkdir(parents=True,exist_ok=True)
env = dict(os.environ, TEMP=str(tmp), TMP=str(tmp), UNITY_PROJECT_PATH=str(root), SESSION_A_RESULTS=str(out))
def inputs():
    paths = ['Assets/Scenes/V2 Test Scene.unity', 'Assets/Scenes/V2 Test Scene/sub.unity',
             'Examples/Mods/automation/manifest.json','Assets/UniversalRenderPipelineGlobalSettings.asset']
    return ''.join(hashlib.sha256((root/p).read_bytes()).hexdigest()+'  '+p+'\n' for p in paths)

before = inputs()
(out/'before.sha256').write_text(before)
log = out/(label+'.log')
xml = out/(label+'.xml')
cli = out/(label+'.cli.txt')
if any(p.exists() for p in (log,xml,cli)):
    raise SystemExit('Keep prior evidence. Choose a new run label.')
files = {'probe':'SessionAAuditTests.cs', 'scene':'SessionAPlay.cs','extra':'SessionAEdgeTests.cs','cargo':'SessionACargoTests.cs',
         'flow':'SessionAFlowTests.cs','release':'SessionAReleaseTests.cs','slot':'SessionASlotTests.cs'}
filters = {'probe':'SessionAAuditTests;DroneStationDemolitionTests.SessionARelocationDestination',
           'flow':'SessionAFlowTests', 'empty':'Phase3ItemConfigTests',
           'release':'SessionAReleaseTests', 'slot':'SessionASlotTests', 'cargo':'SessionACargoTests',
           'extra':'SessionAEdgeTests;DroneStationDemolitionTests.SessionACrossNetwork',
           'leak':'ModSelectionTests', 'control':'ContentSaveCompatibilityTests'}
args = ['unity','test',str(root),'--editor-version','6000.6.8f1','--mode','EditMode','--timeout','5400','--output',str(xml),'--format','json']
if mode in filters:
    args.extend(['--filter',filters[mode]])
args.extend(['--','-logFile',str(log),'-job-worker-count','6','-perfTestResults',str(out/(label+'.perf.json'))])
if mode == 'scene':
    args = [str(editor.resolve()),'-batchmode','-projectPath',str(root),
            '-executeMethod','SessionAPlay.Run','-logFile',str(log),'-job-worker-count','6','-sessionAAudit',label]
dest = None
if mode in files:
    src = audit/'Probes'/files[mode]
    dest = root/'Assets/Editor/Tests'/src.name
    meta = Path(str(dest)+'.meta')
    if dest.exists() or meta.exists():
        raise SystemExit('Existing test file or metadata. Nothing was replaced.')
    expected = src.read_bytes()
    (out/(label+'.sha256')).write_text(hashlib.sha256(expected).hexdigest()+'  '+src.name+'\n')
installed = False
completed = None
try:
    if dest:
        with dest.open('xb') as file:
            installed = True
            file.write(expected)
    with cli.open('xb') as stream:
        completed = subprocess.run(args,env=env,stdout=stream,stderr=subprocess.STDOUT)
finally:
    if installed:
        if completed is None or (root/'Temp/UnityLockfile').exists() or not dest.exists() or dest.read_bytes()!=expected:
            print('Check temporary script manually. Process, lock or content uncertain.', dest)
        else:
            dest.unlink()
            if meta.exists():
                if re.fullmatch(r'fileFormatVersion: 2\s+guid: [a-f0-9]{32}\s*',meta.read_text()):
                    meta.unlink()
                else:
                    print('Check retained metadata', meta)
    after = inputs()
    (out/'after.sha256').write_text(after)
    if before != after:
        print('Input changes detected. Compare before/after manifests.')
if completed.returncode == 0 and mode == 'scene' and not (out/'success').exists():
    raise SystemExit('Missing scene evidence')
if completed.returncode == 0 and (before != after or (dest and (dest.exists() or meta.exists()))):
    raise SystemExit('Check input differences and temporary scripts before using these results.')
print(mode,label,'exit',completed.returncode)
sys.exit(completed.returncode)
