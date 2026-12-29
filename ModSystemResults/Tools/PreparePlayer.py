"""Make a temporary Windows build profile with independent native identity, from this workspace only."""
from pathlib import Path
import hashlib
import json
import uuid

root = Path(__file__).resolve().parents[2]
assert Path.cwd().resolve() == root and root.name == "planetminer-content-mod"
home = root / "ModSystemResults"
src = root / "Assets/Settings/Build Profiles/Windows.asset"
copy = root / "Assets/SessionBWindows.asset"
meta = copy.with_suffix(".asset.meta")
log = home / "Evidence/TemporaryBuildProfile.json"
assert not any(path.exists() or path.is_symlink() for path in (copy,meta,log))
assert hashlib.sha256(src.read_bytes()).hexdigest() == 'a88a651473f1616cd70f97a51fb12baba36afcd36701dc1e660398940078ae91'
yaml = src.read_text(encoding="utf8")
for before, after in {
    "m_Name: Windows":"m_Name: SessionBWindows",
    "productGUID: 1b7005073397d5a4b813b327509d38fd":"productGUID: 26b713c418e6af97de498415d09ab107",
    "companyName: Lee WonHyuck":"companyName: SessionB26b713c4",
    "productName: planet miner":"productName: ModProbe18e6af97",
    "Standalone: com.DefaultCompany.2D-URP":"Standalone: com.sessionb26b713c4.modprobe18e6af97",
    "Standalone: ARCHITECTURE_V2":"Standalone: ARCHITECTURE_V2;MOD_SYSTEM_PROBE",
    "m_Development: 0":"m_Development: 1",
}.items():
    assert yaml.count(before) == 1
    yaml = yaml.replace(before,after)
assert yaml.count('m_path:') == 1 and 'm_path: Assets/Scenes/V2 Test Scene.unity' in yaml
metadata = ('fileFormatVersion: 2\nguid: ' + uuid.uuid4().hex +
            '\nNativeFormatImporter:\n  externalObjects: {}\n  mainObjectFileID: 11400000\n'
            '  userData: \n  assetBundleName: \n  assetBundleVariant: \n')
for target, data in ((meta,metadata),(copy,yaml)):
    with target.open('x',encoding='utf8',newline='\n') as f:
        f.write(data)
info = {path.relative_to(root).as_posix():hashlib.sha256(path.read_bytes()).hexdigest() for path in
        (src,copy,meta,root / "ProjectSettings/ProjectSettings.asset",root / "Assets/Scenes/V2 Test Scene.unity",
         root / "ProjectSettings/EditorBuildSettings.asset")}
with log.open('x',encoding='utf8',newline='\n') as f:
    json.dump(info, f,indent=2)
print(info)
