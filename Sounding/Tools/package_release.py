"""Produce the release and verify a fresh, private Mods directory before Unity tests."""
import hashlib
import json
import re
import zipfile
from pathlib import Path
from html.parser import HTMLParser
from PIL import Image

root = Path(__file__).resolve().parents[1]
source = root / 'Mod' / 'sounding'
data = json.loads((source/'manifest.json').read_text(encoding='utf8'))
assert data['id']=='sounding' and data['format']==1
tables = ('items','buildings','fluids','biomes','recipes','researches')
png = [r['texture'] for group in tables[:3] for r in data[group]]
png += [v['texture'] for biome in data['biomes'] for v in biome['floorVariants']]
names = {'manifest.json','README.md','Handbook.html','Guide.md',*png}
assert names == set(f.name for f in source.iterdir()) and len(png)==len(set(png))
assert all(re.fullmatch('[A-Za-z0-9_-]{1,96}[.]png', n) for n in png)
assert all(f.is_file() and not f.is_symlink() for f in source.iterdir())
digest = lambda content: hashlib.sha256(content).hexdigest()
release = root / ('Sounding-'+data['version']+'.zip')
sha = {n:digest((source/n).read_bytes()) for n in sorted(names)}
release_id = digest(json.dumps(sha, sort_keys=True).encode())[:16]
dest = root / 'Evidence' / ('Release-' + release_id) / 'Mods'
base = json.loads((root.parent/'Assets/Resources/Config/ContentCatalog.json').read_text(encoding='utf-8-sig'))
keys = [r['id'] for t in tables for r in data[t]]
known = {r['key'] for r in base['entries']} | set(keys)
assert len(set(keys))==len(keys)<=512
contents = (source/'manifest.json').read_text(encoding='utf8')
assert len(contents.encode())<=262144
assert not set(re.findall(r'"([a-z0-9_]+:[a-z]+/[a-z0-9_]+)"', contents))-known
assert sorted(k for r in data['researches'] for k in r['unlocks'])==sorted(r['id'] for t in ['buildings','recipes'] for r in data[t])
owners = {k:r['id'] for r in data['researches'] for k in r['unlocks']}
for building in data['buildings']:
    assert owners[building['id']] == building['requiredResearch'], building['id']
installed = dest/'sounding'
for path in [source, root/'Evidence', dest.parent, dest, installed, release, root/'Evidence/Package.json']:
    assert path.resolve().is_relative_to(root) and not path.is_symlink() and not path.is_junction(), path
for f in (dest/'sounding').glob('*'):
    assert f.name in sha and not f.is_symlink() and digest(f.read_bytes())==sha[f.name], 'Changed extraction, preserve it'
dest.mkdir(parents=True, exist_ok=True)
assert set(f.name for f in dest.iterdir()) <= {'sounding'}
with zipfile.ZipFile(release,'w') as z:
    for n in sorted(names):
        ref = zipfile.ZipInfo('sounding/'+n,(2026,12,26,0,0,0))
        ref.create_system = 3
        ref.external_attr = 0o100644 << 16
        z.writestr(ref,(source/n).read_bytes(),zipfile.ZIP_DEFLATED,compresslevel=9)
with zipfile.ZipFile(release) as z:
    assert z.testzip() is None
    assert z.namelist()==['sounding/'+n for n in sorted(names)]
    z.extractall(dest)
assert {f.name:digest(f.read_bytes()) for f in installed.iterdir()}==sha
assert json.loads((installed/'manifest.json').read_text(encoding='utf8'))==data
sizes = []
for n in png:
    f = installed/n
    with Image.open(f) as i:
        i.load()
        assert i.format=='PNG' and max(i.size)<=2048 and f.stat().st_size<=4194304
        if not n.startswith(('shelf_','fault_')):
            assert i.getchannel('A').getextrema()==(0,255),n
        sizes.append((i.width*i.height,f.stat().st_size))
pixels, volume = map(sum,zip(*sizes))
assert pixels<=16777216 and volume<=33554432 and len(set(sha[n] for n in png))==len(png)

class Links(HTMLParser):
    def __init__(self):
        super().__init__()
        self.ids=set()
        self.links=[]
    def handle_starttag(self,tag,attrs):
        assert tag not in ('script','iframe','object')
        for key,val in attrs:
            if key=='id':
                assert val not in self.ids, val
                self.ids.add(val)
            elif key in ('href','src','for'):
                self.links.append(('#' if key=='for' else '')+val)

links=Links()
links.feed((installed/'Handbook.html').read_text(encoding='utf8'))
for ref in links.links:
    assert (ref[1:] in links.ids if ref.startswith('#') else ref in names), ref
for f in ['README.md','Guide.md']:
    for ref in re.findall(r'\]\(([^)]+)\)',(installed/f).read_text(encoding='utf8')):
        assert ref in names,ref
result = dict(zip=release.name, sha256=digest(release.read_bytes()),bytes=release.stat().st_size,
              extracted=installed.relative_to(root).as_posix(),files=len(names),images=len(png),pixels=pixels,pngBytes=volume,
              uniqueRewards=len(owners),buildingResearchPairs=len(data['buildings']),
              entries={t:len(data[t]) for t in tables},definitions=len(keys),handbookLinks=len(links.links),
              crc='OK',compared='All extracted SHA-256 hashes equal source',fileSha256=sha)
(root/'Evidence/Package.json').write_text(json.dumps(result,indent=2)+'\n',encoding='utf8')
print({k:v for k,v in result.items() if k!='fileSha256'})
