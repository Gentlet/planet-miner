"""Read a user-selected copy of a Planet Miner save and report only its pack requirements."""
from __future__ import annotations

from hashlib import sha256
from io import BytesIO
from pathlib import Path
import gzip
import re
import struct
import zlib

from .analysis import read_json
from .identity import _read as validate_profile
from .sources import check_path

PACK_LIMIT = 256 * 1024
SECTION_LIMIT = 128 * 1024**2
HEADER = struct.Struct("<4sHq32s")
FILE_LIMIT = HEADER.size + 520 * 1024**2
DIGEST = r"[0-9a-f]{64}"
KEY = r"([a-z][a-z0-9_]*):(item|building|fluid|recipe|research|biome|goal)/[a-z][a-z0-9_]*"
PENDING_SCHEMA = 19
CURSOR_SCHEMA = 20
EXTENDED_SCHEMAS = (PENDING_SCHEMA, CURSOR_SCHEMA)
SCHEMAS = (15, 16, 17, 18, *EXTENDED_SCHEMAS)


def require(value, reason):
    if not value:
        raise ValueError(reason)


class Reader:
    def __init__(self, stream):
        self.stream = stream

    def take(self, count):
        data = self.stream.read(count)
        require(len(data) == count, "저장 기록이 도중에 끝났습니다.")
        return data

    def number(self, size=4, signed=True):
        return int.from_bytes(self.take(size), "little", signed=signed)

    def byte(self):
        return self.number(1, False)

    def short(self):
        return self.number(2, False)

    def text(self, size, syntax, label):
        value = self.take(size).decode("ascii")
        require(re.fullmatch(syntax, value), label + " 형식이 잘못되었습니다.")
        return value

    def string(self, limit, syntax, label, compact=False):
        length = self.byte() if compact else self.number()
        require(1 <= length <= limit, label + " 길이가 잘못되었습니다.")
        return self.text(length, syntax, label)

    def identity(self, compact=False):
        name = self.string(48, r"[a-z][a-z0-9_]{0,47}", "팩 ID", compact)
        require(name != "base", "base는 외부 팩으로 등록할 수 없습니다.")
        version = self.string(20, r"[0-9]{1,6}\.[0-9]{1,6}\.[0-9]{1,6}", "버전", compact)
        digest = self.text(64, DIGEST, "팩 지문") if compact else self.string(64, DIGEST, "팩 지문")
        return name, {"version": version, "digest": digest}

    def section(self, expected):
        require(self.byte() == expected, f"저장 섹션 {expected}의 순서가 다릅니다.")
        size = self.number()
        limit = PACK_LIMIT if expected in (7, 8) else SECTION_LIMIT
        require(1 <= size <= limit, f"저장 섹션 {expected}의 크기가 잘못되었습니다.")
        return size


def _file_index(reader):
    remaining = 2048
    count = reader.byte()
    require(1 <= count <= 64, "파일별 지문 표의 팩 수가 잘못되었습니다.")
    files = {}
    for _ in range(count):
        name, row = reader.identity(compact=True)
        require(name not in files, "파일별 지문 표에 팩이 중복됩니다.")
        row["manifestDigest"] = reader.text(64, DIGEST, "설정 지문")
        size = reader.short()
        require(size <= remaining, "전체 이미지가 2,048개를 초과했습니다.")
        remaining -= size
        images = {}
        for _ in range(size):
            key = reader.string(100, r"[a-zA-Z0-9_-]{1,96}\.png", "PNG 이름", compact=True)
            require(key not in images, "파일별 지문 표에 같은 이름의 이미지가 있습니다.")
            images[key] = reader.text(64, DIGEST, "PNG 지문")
        row["images"] = dict(sorted(images.items()))
        files[name] = row
    return files


def _pack_schema(packs):
    """Schema the game chooses from pack definitions alone, when no completion work is pending."""
    kinds = {re.fullmatch(KEY, key).group(2) for row in packs.values() for key in row["keys"]}
    return 15 if not packs else 18 if "goal" in kinds else 17 if {"fluid", "biome"} & kinds else 16


def _packs(reader, files, schema):
    present = schema != 15
    if schema in EXTENDED_SCHEMAS:
        flag = reader.byte()
        require(flag in (0, 1), "팩 유무 표시가 잘못되었습니다.")
        present = flag == 1
    if not present:
        require(files is None, "기본 게임에 외부 파일 지문 표가 있습니다.")
        return {}
    rows = Reader(BytesIO(reader.take(reader.section(7))))
    count = rows.number()
    require(1 <= count <= 64, "외부 팩 수가 잘못되었습니다.")
    packs = {}
    for _ in range(count):
        name, row = rows.identity()
        require(name not in packs, "같은 팩 ID가 두 번 사용됐습니다.")
        packs[name] = row
    packs = dict(sorted(packs.items()))
    if files is not None:
        require(list(files) == list(packs), "파일별 지문 표와 본문의 팩 순서 또는 수가 다릅니다.")
        for name, row in packs.items():
            require(all(files[name][k] == v for k, v in row.items()), f"{name}의 두 기록이 다릅니다.")
        packs = files
    length = rows.number()
    require(1 <= length <= 512, "정의 수가 잘못되었습니다.")
    keys = set()
    for row in packs.values():
        row["keys"] = []
    for _ in range(length):
        key = rows.string(160, KEY, "정의 키")
        owner = re.fullmatch(KEY, key).group(1)
        require(key not in keys and owner in packs, "중복 키이거나 팩이 없는 정의입니다.")
        keys.add(key)
        packs[owner]["keys"].append(key)
    require(not rows.stream.read(1), "팩 섹션에 사용하지 않는 데이터가 있습니다.")
    expected = _pack_schema(packs)
    require(schema == expected or schema in EXTENDED_SCHEMAS, "PMSV 버전과 정의 종류가 다릅니다.")
    require(expected != 18 or files is not None, "목표 저장에 필수인 파일별 지문이 없습니다.")
    for row in packs.values():
        row["keys"].sort()
    return packs


def _payload(stream, version):
    reader = Reader(stream)
    files = _file_index(reader) if version == 2 else None
    require(reader.take(4) == b"PMSV", "PMSV 헤더를 찾을 수 없습니다.")
    schema = reader.short()
    require(schema in SCHEMAS, f"지원하지 않는 PMSV {schema}입니다.")
    require(0 <= reader.number(8) <= 3155378975999999999, "저장 시간이 잘못되었습니다.")
    content = reader.string(4096, "v2-dev-1", "콘텐츠 버전")
    generator = reader.number()
    require(generator in (1, 2), "지원하지 않는 월드 생성 버전입니다.")
    packs = _packs(reader, files, schema)
    # Validate framing and gzip CRC without interpreting or retaining any world section.
    sections = [1, 2, 3, 4, 5, 6] + [8] * (_pack_schema(packs) == 18)
    if schema in EXTENDED_SCHEMAS:
        sections.append(9)
    if schema == CURSOR_SCHEMA:
        sections.append(10)
    for index in sections:
        remaining = reader.section(index)
        while remaining:
            size = min(remaining, 65536)
            reader.take(size)
            remaining -= size
    require(not stream.read(1), "마지막 섹션 이후의 데이터가 있습니다.")
    return {"format": "planetminer-slot-list/1", "container": version, "saveSchema": schema,
            "content": content, "generator": generator, "packs": packs, "worldValidated": False}


class CheckedPayload:
    """Hash exactly the compressed bytes consumed by GzipFile from a single open handle."""
    def __init__(self, source, header):
        self.source = source
        self.remaining = HEADER.unpack(header)[2]
        self.digest = sha256(header[:HEADER.size - 32])

    def read(self, size=-1):
        count = self.remaining if size < 0 else min(size, self.remaining)
        data = self.source.read(count)
        self.digest.update(data)
        self.remaining -= len(data)
        return data


def read_slot(path):
    path = Path(path)
    require(path.suffix.lower() == ".sav", "복사해 둔 .sav 파일을 선택하세요.")
    length = check_path(path)
    require(length <= FILE_LIMIT, "압축 본문이 520 MiB를 초과했습니다.")
    with path.open("rb") as source:
        header = source.read(HEADER.size)
        require(len(header) == HEADER.size, "PMGZ 헤더가 잘렸습니다.")
        magic, version, size, checksum = HEADER.unpack(header)
        require(magic == b"PMGZ" and version in (1, 2), "PMGZ 1 또는 2 형식이 필요합니다.")
        require(0 < size == length - HEADER.size, "압축 길이가 기록과 다릅니다.")
        payload = CheckedPayload(source, header)
        try:
            with gzip.GzipFile(fileobj=payload, mode="rb") as stream:
                result = _payload(stream, version)
        except (gzip.BadGzipFile, zlib.error, EOFError, UnicodeError) as exc:
            raise ValueError("저장 압축 또는 문자열을 읽을 수 없습니다.") from exc
        require(not payload.remaining and not source.read(1), "검사 중 파일 길이가 달라졌습니다.")
        require(payload.digest.digest() == checksum, "저장 바이트와 SHA-256이 일치하지 않습니다.")
        return result


def _candidate(path):
    if Path(path).suffix.lower() == ".sav":
        return read_slot(path), set(), "slot"
    try:
        candidate = read_json(path)
        _, uncertain = validate_profile(candidate)
    except (ValueError, KeyError, TypeError, AttributeError, OverflowError, RecursionError) as exc:
        raise ValueError("대조할 ModKit 프로필의 원문 또는 지문이 잘못되었습니다. 다시 생성하세요.") from exc
    return candidate, uncertain, "profile"


def compare_to(saved, path):
    candidate, uncertain, source = _candidate(path)
    changes = []
    old, new = saved["packs"], candidate["packs"]

    def change(code, pack, field, left, right):
        changes.append({"code": code, "pack": pack, "field": field, "saved": left, "candidate": right})

    # Pending completion work is transient. It does not change which packs the save requires.
    schemas = [_pack_schema(row["packs"]) if row["saveSchema"] in EXTENDED_SCHEMAS else row["saveSchema"]
               for row in (saved, candidate)]
    if schemas[0] != schemas[1]:
        change("SCHEMA", "", "PMSV", *schemas)
    for name in sorted(old.keys() | new.keys()):
        if name not in new:
            change("MISSING", name, "팩", old[name]["version"], None)
            continue
        if name not in old:
            change("EXTRA", name, "팩", None, new[name]["version"])
            continue
        before, after = old[name], new[name]
        if before["version"] != after["version"]:
            change("VERSION", name, "버전", before["version"], after["version"])
        previous, current = set(before["keys"]), set(after["keys"])
        for key in sorted(previous ^ current):
            change("KEY", name, key, key in previous, key in current)
        # JSON number spelling can differ between Python and the game's parser.
        # A disagreement here alone is inconclusive for a flagged profile.
        for field in ("digest", "manifestDigest"):
            if field in before and field in after and before[field] != after[field]:
                code = "PRECISION" if name in uncertain else "DIGEST"
                change(code, name, field, before[field], after[field])
        if "images" in before and "images" in after:
            left, right = before["images"], after["images"]
            for filename in sorted(left.keys() | right.keys()):
                if left.get(filename) != right.get(filename):
                    change("PNG", name, filename, left.get(filename), right.get(filename))
    certain = any(row["code"] != "PRECISION" for row in changes)
    status = "different" if certain else "uncertain" if uncertain else "same"
    return {"status": status, "against": source, "uncertain": sorted(uncertain), "changes": changes,
            "fileIndexCompared": [name for name in sorted(old.keys() & new.keys())
                                  if "images" in old[name] and "images" in new[name]]}


def inspect(path, against=None):
    result = read_slot(path)
    if against:
        result["comparison"] = compare_to(result, against)
    return result


def summary(result):
    lines = [f"PMGZ {result['container']} / PMSV {result['saveSchema']} / 팩 {len(result['packs'])}개",
             "저장에 기록된 팩 요구 사항만 확인합니다. 월드 복원 여부는 게임에서 확인하세요."]
    if not result["packs"]:
        lines.append("기본 게임 / 별도 팩이 없습니다.")
    for name, pack in result["packs"].items():
        images = f"PNG {len(pack['images'])}개" if "images" in pack else "파일별 지문 없음"
        lines.extend([f"{name} {pack['version']} / 정의 {len(pack['keys'])}개 / {images}", pack["digest"]])
    if "comparison" in result:
        check = result["comparison"]
        state = {"same": "팩 지문과 키 일치", "different": "팩 구성 차이 있음",
                 "uncertain": "실수 정밀도로 판정 보류"}[check["status"]]
        lines.append(f"\n대조 결과 / {state} / 차이 {len(check['changes'])}건")
        if check["uncertain"]:
            lines.append("실수 표기 주의 / " + ", ".join(check["uncertain"]))
        if result["packs"] and not check["fileIndexCompared"]:
            lines.append("공통 팩의 파일별 지문을 대조할 수 없습니다.")
        for row in check["changes"][:60]:
            left, right = (_label(row[tag]) for tag in ("saved", "candidate"))
            lines.append(f"{row['code']} / {row['pack'] or '게임'} / {row['field']} / {left} → {right}")
        if len(check["changes"]) > 60:
            lines.append("처음 60건만 표시합니다. JSON에서 전체를 확인하세요.")
    return "\n".join(lines)


def _label(value):
    if value is True:
        return "있음"
    if value is None or value is False:
        return "없음"
    text = str(value)
    return text if len(text) <= 24 else text[:16] + "…"
