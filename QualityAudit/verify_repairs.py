"""Read-only comparison of the repair run, original EditMode baseline and optional audit replay."""
import argparse
from collections import Counter
from hashlib import sha256
from pathlib import Path
import re
import subprocess
import xml.etree.ElementTree as ET

audit = Path(__file__).resolve().parent
root = audit.parent
before = root / 'TestResults/SessionA'
after = root / 'TestResults/SessionARepairs'
assets = {root / path for path in ('Assets/Scenes/V2 Test Scene.unity', 'Assets/Scenes/V2 Test Scene/sub.unity',
                                  'Examples/Mods/automation/manifest.json', 'Assets/UniversalRenderPipelineGlobalSettings.asset')}


def require(ok, message):
    if not ok:
        raise SystemExit(message)


def git(*args):
    return subprocess.check_output(['git', *args], cwd=root, encoding='utf-8').strip()


def check_manifest(path, expected=None):
    require(path.is_file(), f'Missing evidence index {path}')
    rows = path.read_text(encoding='utf-8-sig').splitlines()
    seen = set()
    for line in rows:
        digest, name = line.split('  ', 1)
        file = (root / name).resolve()
        require(root in file.parents and file.is_file(), name)
        require(file not in seen, f'Duplicate evidence entry {name}')
        seen.add(file)
        require(sha256(file.read_bytes()).hexdigest() == digest, f'Hash mismatch {name}')
    require(seen and (expected is None or seen == expected), f'Unexpected evidence list {path}')
    print(f'{path.relative_to(root)} = {len(rows)} verified')
    return seen


def cases(path):
    suite = ET.parse(path).getroot()
    items = list(suite.iter('test-case'))
    results = Counter(t.get('result') for t in items)
    require(items and len(items) == int(suite.get('total')), f'Incomplete suite {path}')
    for outcome in ('Failed', 'Passed', 'Skipped', 'Inconclusive'):
        require(int(suite.get(outcome.lower())) == results[outcome], f'Count mismatch {path}')
    return items


def check_full(label, indexed):
    folder = after / label
    required = [folder / name for name in ('input.txt', 'options.txt', 'editor.log', 'cli.txt', 'results.xml')]
    required += [folder / 'Task920' / f'load-{n}.json' for n in ('10', '50', '100', 'progress')]
    require(set(required) <= indexed, 'Missing full-run evidence entries')
    options = (folder / 'options.txt').read_text(encoding='utf-8-sig').splitlines()
    require(options[:2] == ['test', str(root)] and '--filter' not in options and
            options[options.index('--mode') + 1] == 'EditMode', 'Expected unfiltered workspace test')
    for flag, name in [('--output', 'results.xml'), ('-logFile', 'editor.log'), ('-perfTestResults', 'perf.json')]:
        require(Path(options[options.index(flag) + 1]) == folder / name, flag)
    snapshot = dict(line.split('  ', 1)[::-1] for line in
                    (folder / 'input.txt').read_text(encoding='utf-8-sig').splitlines())
    require({root / p for p in snapshot} <= indexed, 'Missing repaired source entries')
    changed = git('diff', '--name-only', 'HEAD', '--', 'Assets/Scripts', 'Assets/Editor').splitlines()
    created = git('ls-files', '--others', '--exclude-standard', '--', 'Assets/Scripts', 'Assets/Editor').splitlines()
    require(set(changed + created) == set(snapshot), 'Different changed file list')
    hashes = git('hash-object', '--', *snapshot).splitlines()
    require(hashes == list(snapshot.values()), 'Different script version')
    stats = git('diff', '--numstat', 'HEAD', '--', 'Assets/Editor/Tests')
    require(all(line.split('\t')[1] == '0' for line in stats.splitlines()), 'Existing test lines removed')
    old = cases(before / 'baseline.xml')
    new = cases(folder / 'results.xml')
    names = lambda tests: Counter(t.get('fullname') for t in tests)
    missing = names(old) - names(new)
    extra = names(new) - names(old)
    print(f'{label}: {len(new)} cases, {len(old)} original, {sum(extra.values())} added, {len(snapshot)} verified files')
    require(not missing, f'Baseline cases missing {missing}')
    require(all(t.get('result') == 'Passed' for t in old + new), 'Non-passing EditMode tests')
    return extra

def check_replay(prefix, indexed):
    runs = {'probe': 'probe3/probe3', 'extra': 'edge1', 'release': 'release1', 'flow': 'flow2/flow2',
            'slot': 'slot2/slot2', 'cargo': 'cargo1/cargo1', 'scene': 'scene2'}
    outcomes = Counter()
    for mode, original in runs.items():
        label = prefix + mode
        folder = before / label
        old = before / original
        new = folder / label
        files = [new.with_suffix(s) for s in ('.log', '.cli.txt', '.sha256')]
        files += [folder / 'after.sha256', folder / 'before.sha256']
        files += [folder / 'success', folder / 'play.txt'] if mode == 'scene' else [new.with_suffix('.xml')]
        require(set(files) <= indexed, f'Missing replay evidence {mode}')
        require((folder / 'before.sha256').read_bytes() == (folder / 'after.sha256').read_bytes(), label)
        check_manifest(folder / 'after.sha256', assets)
        digest, filename = new.with_suffix('.sha256').read_text().split()
        require((old.with_suffix('.sha256').read_text().split() == [digest, filename]) and
                sha256((audit / 'Probes' / filename).read_bytes()).hexdigest() == digest, filename)
        if mode == 'scene':
            require((folder / 'success').exists() and (folder / 'play.txt').stat().st_size, 'Scene Play evidence')
            continue
        initial = cases(old.with_suffix('.xml'))
        final = cases(new.with_suffix('.xml'))
        prior = {t.get('fullname'): t.get('result') for t in initial}
        require(len(initial) == len(final) == len(prior) and
                set(prior) == {t.get('fullname') for t in final}, f'Probe list differs {mode}')
        for t in final:
            name = t.get('fullname')
            result = t.get('result')
            require(result in ('Passed', 'Failed'), f'Probe did not run {name}')
            outcomes[prior[name], result] += 1
            if result != 'Passed':
                print(name, result, t.findtext('failure/message', '').strip().splitlines()[:2])
    print(f'Probe outcomes {dict(outcomes)}')
    require(not any(a == 'Passed' and b != 'Passed' for a, b in outcomes), 'New probe failure')


def check_recipe(label, full, indexed):
    folder = before / label
    files = [folder / n for n in ('observer.sha256', 'recipe.txt', 'play.txt', 'success', 'input.txt',
                                  'before.sha256', 'after.sha256', label + '.log', label + '.sha256')]
    require(set(files) <= indexed, 'Missing recipe Play evidence')
    require((folder / 'input.txt').read_bytes() == (after / full / 'input.txt').read_bytes(), 'Play script version')
    require((folder / 'before.sha256').read_bytes() == (folder / 'after.sha256').read_bytes(), 'Play asset changes')
    check_manifest(folder / 'after.sha256', assets)
    check_manifest(folder / 'observer.sha256', {audit / 'Probes/SessionARecipePlay.cs'})
    require((folder / (label + '.sha256')).read_text().split() == (before / 'scene2.sha256').read_text().split(),
            'Different base Play test')
    for name in ('play.txt', 'recipe.txt', 'success'):
        require((folder / name).read_text(encoding='utf-8-sig').strip().endswith('PASS'), name)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('full', help='Directory under TestResults/SessionARepairs, e.g. full03')
    parser.add_argument('--replay', help='Common prefix of the seven unchanged replay runs')
    parser.add_argument('--recipe', help='Additional isolated recipe Play run')
    parser.add_argument('--list-new', action='store_true')
    args = parser.parse_args()
    require(re.fullmatch(r'full[0-9]+', args.full) and
            (args.replay is None or re.fullmatch(r'[a-zA-Z0-9_-]+', args.replay)), 'Invalid label')
    require(git('rev-parse', 'HEAD') == '8df579a3b4300d3c464fb17eb9d41cac4adb6f87' and
            git('branch', '--show-current') == 'Gentlet/planetminer-quality-audit', 'Different checkout')
    require(not (root / 'Temp/UnityLockfile').exists(), 'Finish the workspace Editor run before comparing inputs')
    check_manifest(before / 'evidence-index.sha256')
    indexed = check_manifest(after / 'evidence-index.sha256')
    require({audit / p for p in ('Fixes.md', 'FixRuns.md', 'verify_repairs.py', 'run_recipe_play.py',
                                 'Probes/SessionARecipePlay.cs')} <= indexed, 'Missing repair report or tool entries')
    added = check_full(args.full, indexed)
    if args.replay:
        check_replay(args.replay, indexed)
    if args.recipe:
        require(re.fullmatch(r'recipeplay[0-9]+', args.recipe), 'Invalid recipe label')
        check_recipe(args.recipe, args.full, indexed)
    if args.list_new:
        print(*sorted(added.elements()), sep='\n')

