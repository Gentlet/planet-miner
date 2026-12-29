"""Read selected local files. Never extract archives or discover game profiles."""
from __future__ import annotations

from bisect import bisect_left
import os
import re
import stat
import zipfile
import zlib
from pathlib import Path

from . import schema
from .diagnostics import KINDS, MAX_MANIFEST, ManifestReader, Pack, SyntaxProblem
from .textures import TextureBudget

MAX_PACKS = 64
GAME_JSON = frozenset(("controls.json", "disabled-mods.json", "manifest.json"))
MAX_ENTRIES = 4096
MAX_ARCHIVE = 64 * 1024**2
RESERVED = re.compile(r"(?:con|prn|aux|nul|conin\$|conout\$|com[1-9¹²³]|lpt[1-9¹²³])(?:\..*)?", re.I)
ARCHIVE_ERRORS = (zipfile.BadZipFile, NotImplementedError, RuntimeError, EOFError, zlib.error, OverflowError)


def check_name(name):
    if (not name or name.endswith((" ", ".")) or re.search(r'[\x00-\x1f\\/:*?"<>|]', name)
            or RESERVED.fullmatch(name)):
        raise ValueError(f"이식할 수 없는 파일명 또는 경로 {name!r}")


def check_path(path, *, directory=False):
    path = Path(path).absolute()
    for component in [*reversed(path.parents), path]:
        if component.name and component.name != "..":
            check_name(component.name)
        info = component.lstat()
        if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise ValueError(f"링크 경로를 사용할 수 없습니다. {component}")
    if not (stat.S_ISDIR if directory else stat.S_ISREG)(info.st_mode):
        raise ValueError(f"일반 {'폴더' if directory else '파일'}가 필요합니다. {path}")
    return info.st_size


def file_bytes(path, limit):
    if check_path(path) > limit:
        raise ValueError(f"{limit:,}바이트 한도를 초과했습니다.")
    with path.open("rb") as stream:
        data = stream.read(limit + 1)
    if len(data) > limit:
        raise ValueError(f"{limit:,}바이트 한도를 초과했습니다.")
    return data


def _archive_index(z):
    files, seen, roots = {}, set(), set()
    size = 0
    if len(z.infolist()) > MAX_ENTRIES:
        raise ValueError("ZIP 항목이 너무 많습니다.")
    for entry in z.infolist():
        name = entry.filename
        if entry.orig_filename != name or "\\" in name:
            raise ValueError("ZIP 경로에는 '/'만 사용할 수 있습니다.")
        parts = name.removesuffix("/").split("/")
        for part in parts:
            check_name(part)
        if len(parts) < 2 and not entry.is_dir():
            raise ValueError("ZIP 최상위에 팩 폴더 하나가 필요합니다.")
        roots.add(parts[0])
        canonical = name.removesuffix("/").casefold()
        if canonical in seen:
            raise ValueError(f"ZIP 경로가 중복됩니다. {name}")
        seen.add(canonical)
        mode = stat.S_IFMT(entry.external_attr >> 16)
        if (mode not in (0, stat.S_IFDIR if entry.is_dir() else stat.S_IFREG)
                or entry.external_attr & stat.FILE_ATTRIBUTE_REPARSE_POINT or entry.flag_bits & 1):
            raise ValueError(f"링크, 특수 파일 또는 암호화된 ZIP 항목입니다. {name}")
        if entry.compress_type not in (zipfile.ZIP_STORED, zipfile.ZIP_DEFLATED):
            raise ValueError("저장 또는 Deflate 방식으로 압축하세요.")
        size += entry.file_size
        if size > MAX_ARCHIVE or entry.is_dir() and entry.file_size:
            raise ValueError("도구에서 허용하는 해제 크기 64 MiB를 초과했거나 폴더에 데이터가 있습니다.")
        if not entry.is_dir():
            files["/".join(parts[1:])] = entry
    if len(roots) != 1 or "manifest.json" not in files:
        raise ValueError("ZIP에 팩 폴더 하나와 바로 아래의 manifest.json이 필요합니다.")
    # Include explicit directories, even empty ones. A file cannot also be their parent.
    paths = sorted(seen)
    for entry in files.values():
        prefix = entry.filename.casefold() + "/"
        index = bisect_left(paths, prefix)
        if index < len(paths) and paths[index].startswith(prefix):
            raise ValueError(f"파일과 폴더 이름이 충돌합니다. {entry.filename}")
    return roots.pop(), files


def _load_manifest(pack, read, issues, budget):
    pack.raw = read("manifest.json", MAX_MANIFEST)
    try:
        text = pack.raw.decode("utf-8-sig")
    except UnicodeDecodeError as exc:
        issues.add(pack, "error", "ENCODING", (), f"잘못된 UTF-8 바이트 위치 {exc.start}", "UTF-8로 다시 저장하세요.")
        return
    pack.reader = ManifestReader(text)
    try:
        pack.data = pack.reader.read()
    except SyntaxProblem as exc:
        issues.add(pack, "error", "JSON", exc.path, str(exc),
                   "표준 JSON으로 작성하고 중복 키, 주석, 끝 쉼표를 제거하세요.", offset=exc.offset)
        return
    prev = issues.counts["error"]
    schema.validate(pack.data, lambda *args: issues.add(pack, *args))
    if prev != issues.counts["error"]:
        return
    if pack.id in issues.packs:
        issues.add(pack, "error", "DUPLICATE_PACK", ("id",),
                   f"같은 팩 ID가 있습니다. {issues.packs[pack.id].source}", "한 버전만 선택하세요.")
        return
    if sum(len(data.get(t, [])) for data in [p.data for p in issues.packs.values()] + [pack.data] for t in KINDS) > 512:
        issues.add(pack, "error", "DEFINITION_COUNT", (), "활성 팩의 정의가 512개를 넘습니다.",
                   "사용할 팩의 조합이나 정의 수를 줄이세요.")
        return
    issues.packs[pack.id] = pack
    budget.load(pack, read, issues)


def _load_zip(path, issues, budget):
    if check_path(path) > MAX_ARCHIVE:
        raise ValueError("검사용 ZIP의 크기 한도는 64 MiB입니다.")
    with zipfile.ZipFile(path) as z:
        folder, index = _archive_index(z)
        pack = Pack(f"{path}!/{folder}/manifest.json", folder)
        used = set()

        def read(name, limit):
            if name not in index:
                raise ValueError(f"ZIP에 {name} 파일이 없습니다.")
            item = index[name]
            if item.file_size > limit:
                raise ValueError(f"{name} 파일이 {limit:,}바이트 한도를 초과했습니다.")
            used.add(name)
            return z.read(item)

        _load_manifest(pack, read, issues, budget)
        # Also read the non-game members to verify CRCs without ever extracting them.
        for member in z.infolist():
            if member.filename.removeprefix(folder + "/") not in used:
                with z.open(member) as stream:
                    while stream.read(64 * 1024):
                        pass


def _load_directory(folder, issues, budget):
    check_path(folder, directory=True)
    pack = Pack(str(folder / "manifest.json"), folder.name)
    names = set()
    with os.scandir(folder) as entries:
        for entry in entries:
            if len(names) >= MAX_ENTRIES:
                raise ValueError("팩 폴더 항목이 4096개를 초과했습니다.")
            names.add(entry.name)

    def read(name, limit):
        if name not in names:
            raise ValueError(f"{name} 파일을 팩 폴더에서 찾지 못했습니다.")
        return file_bytes(folder / name, limit)

    _load_manifest(pack, read, issues, budget)


def read_packs(inputs, collections, issues):
    """A collection is an explicitly chosen parent of immediate pack directories."""
    budget = TextureBudget()
    paths = [Path(p) for p in inputs]
    for parent in map(Path, collections):
        try:
            check_path(parent, directory=True)
            children = []
            with os.scandir(parent) as entries:
                for entry in entries:
                    if entry.is_symlink() or entry.is_dir(follow_symlinks=False):
                        children.append(Path(entry.path))
                    if len(children) > MAX_PACKS:
                        raise ValueError("팩 폴더가 64개를 초과했습니다.")
            if not children:
                raise ValueError("팩 하위 폴더가 없습니다.")
            paths.extend(sorted(children))
        except (OSError, ValueError) as exc:
            issues.add(None, "error", "COLLECTION", (), str(exc), "각 팩이 들어 있는 상위 폴더를 지정하세요.", source=str(parent))
    if len(paths) > MAX_PACKS:
        issues.add(None, "error", "PACK_COUNT", (), "활성 팩은 최대 64개입니다.", "대상 폴더를 개별 지정하세요.")
        return budget
    for path in paths:
        try:
            if path.is_dir():
                _load_directory(path, issues, budget)
            elif path.name == "manifest.json":
                check_path(path)
                _load_directory(path.parent.absolute(), issues, budget)
            elif path.suffix.lower() == ".zip":
                _load_zip(path, issues, budget)
            else:
                raise ValueError("팩 폴더, manifest.json 또는 ZIP이 필요합니다.")
        except (OSError, ValueError, *ARCHIVE_ERRORS) as exc:
            issues.add(None, "error", "SOURCE", (), str(exc),
                       "경로, 이름, 링크, ZIP 손상 및 단일 폴더 구조를 확인하세요.", source=str(path))
    targets = {}
    for pack in issues.packs.values():
        first = targets.setdefault(pack.folder.casefold(), pack)
        if first is not pack:
            issues.add(pack, "warning", "INSTALL_FOLDER", ("id",),
                       f"{first.id} / {pack.id} 두 팩의 설치 폴더 이름이 겹칩니다. {pack.folder}",
                       "한 위치에 함께 풀기 전에 폴더 이름을 구분하거나 조합 전체 보관으로 팩별 폴더를 만드세요.")
    return budget
