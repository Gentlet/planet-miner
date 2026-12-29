"""Create portable artifacts only from bytes already checked by the loader."""
from __future__ import annotations

from hashlib import sha256
import io
import json
from pathlib import Path
import zipfile

from .analysis import inspect
from .sources import GAME_JSON, RESERVED, check_name, check_path, file_bytes


def encode(data):
    return (json.dumps(data, ensure_ascii=False, indent=2, allow_nan=False) + "\n").encode("utf-8")


def check_destination(path, sources):
    """Reject output inside any selected pack or collection, even if a parent has a relative path."""
    path = Path(path)
    # The game enumerates every directory immediately below Mods, including report folders.
    if any(part.casefold() in ("mods","saves") for part in path.absolute().parent.parts):
        raise ValueError("Mods 또는 Saves 폴더 밖의 작업 경로를 지정하세요.")
    if path.name.casefold() in GAME_JSON:
        raise ValueError("게임이 사용하는 JSON 파일명은 결과 경로로 지정할 수 없습니다.")
    check_path(path.parent, directory=True)
    check_name(path.name)
    target = path.resolve()
    for source in sources:
        root = Path(source)
        if root.name == "manifest.json":
            root = root.parent
        if root.is_dir() and target.is_relative_to(root.resolve()):
            raise ValueError(f"검사할 팩이나 묶음 폴더 바깥에 결과를 저장하세요. {root}")


def _files(pack):
    # The separator cannot occur in a pack ID, so two IDs cannot map to one folder.
    folder = "pack-" + pack.id if RESERVED.fullmatch(pack.id) else pack.id
    check_name(folder)
    members = {"manifest.json": pack.raw, **pack.images}
    names = set()
    for name in sorted(members):
        check_name(name)
        if name.casefold() in names:
            raise ValueError(f"대소문자 구분이 없는 환경에서 파일명이 겹칩니다. {name}")
        names.add(name.casefold())
    return folder, members


def runtime_zip(pack):
    folder, members = _files(pack)
    stream = io.BytesIO()
    with zipfile.ZipFile(stream, "w") as archive:
        for name in sorted(members):
            info = zipfile.ZipInfo(folder + "/" + name)
            info.create_system = 3
            info.external_attr = 0o100644 << 16
            archive.writestr(info, members[name], compress_type=zipfile.ZIP_DEFLATED)
    with zipfile.ZipFile(stream) as z:
        for name, data in members.items():
            if z.read(folder + "/" + name) != data:
                raise ValueError(f"ZIP 검증 실패 / {name}")
    return stream.getvalue()


def validate_snapshot(path, sources):
    path = Path(path)
    check_destination(path, sources)
    if path.name.casefold() in ("mods", "saves") or path.suffix.lower() == ".sav":
        raise ValueError("보관용으로 사용할 새 폴더 이름을 지정하세요.")
    if path.exists() or path.is_symlink():
        raise ValueError(f"기존 폴더를 보호합니다. 새 보관 경로를 지정하세요. {path}")


def _new_file(target, data):
    with target.open("xb") as f:
        f.write(data)
    if file_bytes(target, len(data)) != data:
        raise ValueError(f"보관 파일의 바이트가 다릅니다. {target}")


def snapshot(path, result, *, sources, config=None):
    """Preserve one selected combination. A partial copy has no completed profile."""
    if result.status()==1 or not result.issues.packs:
        raise ValueError("검사를 통과한 외부 팩 조합이 필요합니다.")
    path = Path(path)
    validate_snapshot(path, sources)
    groups = [_files(pack) for _, pack in sorted(result.issues.packs.items())]
    path.mkdir()
    check_path(path, directory=True)
    mods = path/"Mods"
    mods.mkdir()
    hashes = {}
    for folder, members in groups:
        pack = mods/folder
        pack.mkdir()
        check_path(pack, directory=True)
        for name, data in sorted(members.items()):
            _new_file(pack/name, data)
            hashes["Mods/"+folder+"/"+name] = sha256(data).hexdigest()

    restored = inspect([], [mods], config=config)
    if (restored.status()!=0 or restored.profile!=result.profile
            or restored.report["tables"]!=result.report["tables"]):
        raise ValueError("보관본 재검사가 원래 팩 조합과 다릅니다. 완료되지 않은 폴더입니다.")
    _new_file(path/"Contents.json", encode(dict(format="planetminer-packset-v1",
                                               tables=restored.report["tables"], files=hashes)))
    _new_file(path/"Profile.json", encode(restored.profile))
    return len(hashes)
