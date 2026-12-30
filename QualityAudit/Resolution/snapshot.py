"""Compare the fixed source with the saved pre-resolution diff without a checkout or a Git write."""
from pathlib import Path
import difflib
import hashlib
import re
import subprocess
import sys

here = Path(__file__).resolve().parent
root = here.parents[1]
evidence = root / 'TestResults/SessionAResolution'
before = evidence / 'before.patch'
scope = root / 'TestResults/SessionARecheck/scope.txt'
HEAD = '8df579a3b4300d3c464fb17eb9d41cac4adb6f87'
sys.path.insert(0, str(here.parent / 'Recheck'))
from check import require, git, digest, no_editor, tests


def rows(data):
    return {row.split('  ', 1)[1]: row.split('  ', 1)[0] for row in data.splitlines()}


def blob(data):
    return hashlib.sha1(b'blob %d\x00' % len(data) + data).hexdigest()


def sources():
    require(Path.cwd() == root == Path(git('rev-parse', '--show-toplevel')).resolve(),
            'Unexpected workspace')
    require(all(p.resolve() == p for p in (evidence, tests, scope, before, here)), 'Redirected path')
    require(git('branch', '--show-current') == 'Gentlet/planetminer-quality-audit'
            and git('rev-parse', 'HEAD') == HEAD and not git('diff', '--cached', '--name-only'),
            'Workspace changed')
    require(digest(scope) == '38f1a20f2b1a494d789282d2ab472d89aad2a204eab29d3cdee61b7b37019ca0' and
            digest(before) == 'daa680f321de9e246643e0686a518bafc2108984eafba9db44ccb713f8fafa49',
            'Source evidence changed')
    reference = rows(scope.read_text(encoding='utf-8'))
    paths = [p for p in git('diff', '--name-only', 'HEAD').splitlines() if p]
    require(not git('ls-files', '--others', '--exclude-standard', '--', 'Assets/Scripts', 'Assets/Editor')
            and all(p in reference and p.endswith('.cs') and p.startswith(('Assets/Scripts/', 'Assets/Editor/Tests/'))
                    and (root/p).resolve() == root/p for p in paths), 'Unexpected Assets or worktree changes')
    hashes = git('hash-object', '--stdin-paths', stdin='\n'.join(reference) + '\n').splitlines()
    require(len(hashes) == len(reference), 'Missing file fingerprints')
    return reference, dict(zip(reference, hashes))


def materialize(path, expected):
    base = subprocess.check_output(['git', 'show', 'HEAD:' + path])
    if blob(base) == expected:
        return base
    body = before.read_bytes().split(b'diff --git a/' + path.encode() + b' b/' + path.encode() + b'\n', 1)[1]
    body = re.split(rb'(?m)^diff --git ', body, maxsplit=1)[0]
    old = base.splitlines(keepends=True)
    output = []
    index = 0
    for part in re.split(rb'(?m)^@@ -', body)[1:]:
        start, fragment = part.split(b'\n', 1)
        first = int(start.split(b' ', 1)[0].split(b',')[0])
        end = first if start.startswith(str(first).encode() + b',0 ') else first-1
        output.extend(old[index:end])
        index = end
        for line in fragment.splitlines(keepends=True):
            marker, contents = line[:1], line[1:]
            if marker in (b' ', b'-'):
                require(contents.rstrip(b'\n') == old[index].rstrip(b'\n'), 'Mismatched hunk ' + path)
                index += 1
            if marker in (b' ', b'+'):
                output.append(contents)
            if marker == b'\\' and output:
                output[-1] = output[-1].rstrip(b'\n')
    rebuilt = b''.join(output + old[index:])
    if blob(rebuilt) != expected and blob(rebuilt+b'\n') == expected:
        rebuilt += b'\n'
    require(blob(rebuilt) == expected, 'Pre-resolution blob mismatch ' + path)
    return rebuilt


def inventory(files):
    return ''.join(h + '  ' + p + '\n' for p, h in files.items())


def snapshot(label):
    require(re.fullmatch('[a-z][a-z0-9_-]*', label), 'Invalid label')
    original, current = sources()
    diff = []
    changed = {}
    for path, value in current.items():
        if original[path] == value:
            continue
        changed[path] = value
        a = materialize(path, original[path])
        b = (root / path).read_bytes().replace(b'\r\n', b'\n')
        require(blob(b) == value, 'Encoding or concurrent change ' + path)
        diff.extend(difflib.unified_diff(a.decode('utf-8').splitlines(True), b.decode('utf-8').splitlines(True),
                                         'a/' + path, 'b/' + path))
    out = evidence / label
    out.mkdir(exist_ok=False)
    (out/'input.txt').write_bytes(inventory(current).encode())
    (out/'delta.txt').write_bytes(inventory(changed).encode())
    (out/'changes.patch').write_bytes(''.join(diff).encode())
    print(label, len(current), digest(out/'input.txt'), len(changed), digest(out/'changes.patch'))


if __name__ == '__main__':
    snapshot(sys.argv[1])
