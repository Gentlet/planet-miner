"""Reuse the loader test's exact sampler against the extracted 1.1.0 release."""
from pathlib import Path
import shutil
import sys

tools = Path(__file__).resolve().parent
root = tools.parents[1]
assert Path.cwd().resolve() == root
sys.path.insert(0, str(root/'Tools/ModKit'))
from modkit.sources import check_path
from modkit.catalog import read_tables
import json

lab = root/'Library/ModSystemValidation/ToolTemp/ReleaseSurvey'
kit = root/'Tools/ModKit'
check_path(lab.parent, directory=True)
lab.mkdir()
rows = read_tables(root/'Assets/Resources/Config')[1]
(lab/'tables.json').write_text(json.dumps(rows), encoding='utf8')
for name in ('sounding', 'combined'):
    path = lab/name/'Mods'
    path.mkdir(parents=True)
    for src in [tools.parent/'Evidence/Unpacked/Mods/sounding', *(
            (root/'Examples/Mods').iterdir() if name == 'combined' else [])]:
        if src.is_dir():
            check_path(src, directory=True)
            for file in src.rglob('*'):
                check_path(file, directory=file.is_dir())
            shutil.copytree(src, path/src.name)
source = (kit/'tests/ModKitLoaderTests.cs').read_text(encoding='utf8')
first = source.index('    private static JObject PackDigests')
text = source[:source.index('\n    }',first)+6] + '\n\n' + source[source.index('    [UnityTest]\n    public IEnumerator SampleSinglePack'):].lstrip('\n')
text = text.replace('ModKitLoaderTests', 'ReleaseSurveyTests').replace('"LoaderCases"', '"ReleaseSurvey"')
target = tools/'ReleaseSurveyTests.cs'
if target.exists():
    assert target.read_text(encoding='utf8') == text
else:
    target.write_text(text, encoding='utf8', newline='\n')
print(lab, target.name)
