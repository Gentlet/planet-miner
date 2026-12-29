"""팩 조합의 읽기 전용 기록과 비교. 게임 슬롯/선택 설정에는 접근하지 않는다."""

from collections import Counter
from fractions import Fraction
from hashlib import sha256
import json
import math
import re

from .diagnostics import KINDS, MAX_MANIFEST, ManifestReader, clipped
from .textures import textures


_FORMAT = "planetminer-mod-profile-v2"
_MAX_CHANGES = 256
_MAX_STORED_CHARS = 4 * MAX_MANIFEST  # 길어진 숫자 표기를 포함한 프로필 내부 JSON 상한


def _json(value):
    return json.dumps(value, ensure_ascii=False, allow_nan=False, separators=(",", ":"))


class _Literal(float):
    """Python의 기본 실수 표기로 되돌리면 사라지는 원문 숫자를 비교용으로 유지한다."""

    def __new__(cls, token):
        value = float(token)
        if not math.isfinite(value):
            raise ValueError("유한한 실수가 필요합니다.")
        digits = token.lower().partition("e")[0].lstrip("-").replace(".", "").strip("0")
        # 긴 표기, 유효 숫자 15자리 초과, 0으로 줄어든 양은 원문 없이 파서 차이를 판정할 수 없다.
        underflow = value == 0 and bool(digits)
        if token == repr(value) or (len(token) <= 256 and len(digits) <= 15 and not underflow):
            return value
        instance = super().__new__(cls, value)
        instance.token = token
        return instance


def _original(raw, data):
    if not isinstance(raw, bytes) or len(raw) > MAX_MANIFEST:
        raise ValueError("검사한 manifest.json 원본 바이트가 필요합니다.")
    reader = ManifestReader(raw.decode("utf-8-sig"))
    reader.decoder = json.JSONDecoder(parse_float=_Literal)
    parsed = reader.read()
    if _json(parsed) != _json(data):
        raise ValueError("검사한 팩과 manifest.json 원문의 내용이나 순서가 다릅니다.")
    return parsed


def _near_midpoint(value, text):
    # 같은 10진 표기도 .NET과 Python의 배정밀도 파서가 반대 방향으로 반올림할 수 있다.
    # 가까운 두 표현의 중간점에서 간격의 1% 이내면 게임의 판정에 맡긴다.
    represented = Fraction(value)
    offset = Fraction(text) - represented
    if not offset:
        return False
    neighbor = math.nextafter(value, math.inf if offset > 0 else -math.inf)
    return 100 * abs(offset) >= 49 * abs(Fraction(neighbor) - represented)


def _number(value, uncertain):
    # Newtonsoft.Json의 Double.ToString("R")은 런타임에 따라 마지막 자리와 -0이 다를 수 있다.
    if isinstance(value, _Literal):
        uncertain.add("원문 실수 정밀도")
    if value == 0:
        if math.copysign(1, value) < 0:
            uncertain.add("음수 0")
        return "0.0"
    text = format(value, ".15G")
    if float(text) != value:
        uncertain.add("15자리 초과 실수")
        text = format(value, ".17G")
    elif _near_midpoint(value, text):
        uncertain.add("실수 반올림 경계")
    if abs(value) < 1e-300:
        uncertain.add("극소 실수")
    if "." not in text and "E" not in text:
        text += ".0"
    return text


def _compact(value, uncertain=None, depth=0):
    """기본은 비교용 표기다. 경고 집합을 넘기면 게임의 Formatting.None 표기를 추정한다."""
    if isinstance(value, (dict, list)) and depth >= 12:
        raise ValueError("manifest.json의 중첩 한도 12를 초과했습니다.")
    if isinstance(value, dict):
        parts = (_compact(k, uncertain) + ":" + _compact(v, uncertain, depth + 1)
                 for k, v in value.items())
        return "{" + ",".join(parts) + "}"
    if isinstance(value, list):
        return "[" + ",".join(_compact(v, uncertain, depth + 1) for v in value) + "]"
    if isinstance(value, float):
        if uncertain is None:
            return value.token if isinstance(value, _Literal) else _json(value)
        return _number(value, uncertain)
    if isinstance(value, str) and uncertain is not None:
        return (_json(value).replace("\u0085", "\\u0085").replace("\u2028", "\\u2028")
                .replace("\u2029", "\\u2029"))
    return _json(value)


def _references(data):
    # PackImageReader.Fingerprint는 같은 PNG도 참조 위치마다 다시 붙인다.
    for _, name in textures(data):
        yield name


def _keys(pack, data):
    keys = []
    for table, kind in KINDS.items():
        rows = data.get(table, [])
        if not isinstance(rows, list):
            raise ValueError(f"{pack} / {table} 정의 배열이 필요합니다.")
        if len(rows) + len(keys) > 512:
            raise ValueError(f"{pack} / 외부 정의가 512개를 초과했습니다.")
        for row in rows:
            key = row["id"]
            if len(key) > 160 or not re.fullmatch(rf"{pack}:{kind}/[a-z][a-z0-9_]*", key):
                raise ValueError(f"{pack} / {table}의 영구 키를 확인하세요.")
            keys.append(key)
    if not keys or len(keys) != len(set(keys)):
        raise ValueError(f"{pack} / 빈 팩 또는 중복 영구 키입니다.")
    return sorted(keys)


def _record(pack, data, files, warnings):
    if not re.fullmatch(r"[a-z][a-z0-9_]{0,47}", pack) or pack == "base" or data["id"] != pack:
        raise ValueError("프로필의 팩 ID가 잘못되었습니다.")
    if not re.fullmatch(r"[0-9]{1,6}\.[0-9]{1,6}\.[0-9]{1,6}", data["version"]):
        raise ValueError(f"{pack} / 버전 표기가 잘못되었습니다.")
    if type(data["format"]) is not int or data["format"] != 1 or not isinstance(data.get("title", pack), str):
        raise ValueError(f"{pack} / 형식이나 제목을 확인하세요.")
    # 바깥쪽 JSON을 편집기가 키 순으로 정렬해도 안쪽 속성 순서는 보존한다.
    source = _compact(data)
    if len(source) > _MAX_STORED_CHARS:
        raise ValueError(f"{pack} / 프로필 내부 manifest.json이 너무 큽니다.")
    keys = _keys(pack, data)
    uncertain = set()
    fingerprint = sha256(_compact(data, uncertain).encode("utf-8"))
    manifest_digest = fingerprint.hexdigest()
    used = {}
    for name in _references(data):
        if not re.fullmatch(r"[a-zA-Z0-9_-]{1,96}\.png", name) or not re.fullmatch(r"[0-9a-f]{64}", files[name]):
            raise ValueError(f"{pack} / PNG 이름이나 지문이 잘못되었습니다.")
        used[name] = files[name]
        fingerprint.update(("\n" + files[name]).encode("ascii"))
    if uncertain:
        reason = ", ".join(sorted(uncertain))
        warnings.append(f"{pack} / {reason} 표기가 실행 환경에서 달라질 수 있습니다. 게임에서 지문을 확인하세요.")
    record = {
        "title": data.get("title", pack), "version": data["version"],
        "digest": fingerprint.hexdigest(), "manifestDigest": manifest_digest,
        "keys": keys, "images": used, "manifest": source,
    }
    if source != _json(data):
        record["literalDigest"] = sha256(source.encode("utf-8")).hexdigest()
    return record


def _pack_ids(packs):
    if not isinstance(packs, dict) or len(packs) > 64:
        raise ValueError("프로필은 팩 64개까지 기록할 수 있습니다.")
    return sorted(packs)


def _assemble(records, warnings):
    keys = [key for row in records.values() for key in row["keys"]]
    if len(keys) > 512:
        raise ValueError("외부 정의 합계가 512개를 초과했습니다.")
    schema = 15 if not records else 16
    if any(":fluid/" in key or ":biome/" in key for key in keys):
        schema = 17
    if any(":goal/" in key for key in keys):
        schema = 18
    # 도구 자체의 목록 누락 검사용이다. 게임은 각 팩의 지문과 전체 키를 따로 비교한다.
    members = []
    for pack, row in records.items():
        member = [pack, row["version"], row["digest"], row["keys"]]
        if "literalDigest" in row:
            member.append(row["literalDigest"])
        members.append(member)
    return {
        "format": _FORMAT, "saveSchema": schema, "packs": records, "warnings": warnings,
        "combinationDigest": sha256(_json(members).encode("utf-8")).hexdigest(),
    }


def profile(packs, images, *, raw_manifests=None):
    """검사한 팩과 이미지로 조합을 기록한다. 원본 바이트를 주면 실수의 표기 손실도 확인한다."""
    records = {}
    warnings = []
    try:
        if raw_manifests is not None and (not isinstance(raw_manifests, dict) or raw_manifests.keys() != packs.keys()):
            raise ValueError("프로필의 팩 ID와 원본 매니페스트의 팩 ID가 다릅니다.")
        for pack in _pack_ids(packs):
            data = packs[pack]
            if raw_manifests is not None:
                data = _original(raw_manifests[pack], data)
            hashes = {}
            for name in sorted(set(_references(data))):
                if name not in images.get(pack, {}):
                    raise ValueError(f"{pack} / 참조한 이미지 {name}을 찾을 수 없습니다.")
                hashes[name] = sha256(images[pack][name]).hexdigest()
            records[pack] = _record(pack, data, hashes, warnings)
        return _assemble(records, warnings)
    except (KeyError, AttributeError, TypeError, RecursionError) as error:
        raise ValueError("팩과 참조된 이미지를 검사한 뒤 프로필을 만드세요.") from error


def _read(value):
    """외부에서 받은 기록은 저장한 지문과 복원한 필드 인덱스의 일관성부터 검사한다."""
    if value["format"] != _FORMAT or type(value["saveSchema"]) is not int:
        raise ValueError("알 수 없는 프로필 형식입니다.")
    records = {}
    warnings = []
    manifests = {}
    uncertain = set()
    for pack in _pack_ids(value["packs"]):
        entry = value["packs"][pack]
        text = entry["manifest"]
        if not isinstance(text, str) or len(text) > _MAX_STORED_CHARS or not isinstance(entry["images"], dict):
            raise ValueError("팩 원문 또는 이미지 목록이 잘못되었습니다.")
        manifests[pack] = json.loads(text, parse_float=_Literal)
        count = len(warnings)
        records[pack] = _record(pack, manifests[pack], entry["images"], warnings)
        if len(warnings) != count:
            uncertain.add(pack)
        if records[pack] != entry:
            raise ValueError("팩 내용과 지문이 일치하지 않습니다.")
    if _assemble(records, warnings) != value:
        raise ValueError("프로필의 인덱스와 기록이 일치하지 않습니다.")
    return manifests, uncertain


def _preview(value):
    text = _compact(value)
    return text if len(text) <= 84 else text[:81] + "..."


def _path(parent, segment):
    return parent + "/" + str(segment).replace("~", "~0").replace("/", "~1")


def _field_changes(before, after, path="manifest.json"):
    if isinstance(before, dict) and isinstance(after, dict):
        common = before.keys() & after.keys()
        left = [k for k in before if k in common]
        right = [k for k in after if k in common]
        if left != right:
            yield "ORDER", path, f"속성 순서 변경 / {_preview(left)} → {_preview(right)}"
        for key in sorted(before.keys() | after.keys()):
            child = _path(path, key)
            if key not in before:
                yield "FIELD", child, f"필드 추가 / {_preview(after[key])}"
            elif key not in after:
                yield "FIELD", child, f"필드 삭제 / {_preview(before[key])}"
            else:
                yield from _field_changes(before[key], after[key], child)
    elif isinstance(before, list) and isinstance(after, list):
        yield from _array_changes(before, after, path)
    elif _json(before) != _json(after):
        yield "FIELD", path, f"{_preview(before)} → {_preview(after)}"
    elif _compact(before) != _compact(after):
        yield "NUMERIC_LITERAL", path, f"원문 실수 표기 변경 / {_compact(before)[:64]} → {_compact(after)[:64]}"


def _array_changes(before, after, path):
    left, right = list(map(_compact, before)), list(map(_compact, after))
    if left == right:
        return
    if Counter(left) == Counter(right):
        yield "ORDER", path, "배열 항목 순서 변경"
        return
    if path.removeprefix("manifest.json/") in KINDS:
        yield from _definition_changes(before, after, path)
        return
    for index in range(max(len(before), len(after))):
        child = _path(path, index)
        if index >= len(before):
            yield "FIELD", child, f"항목 추가 / {_preview(after[index])}"
        elif index >= len(after):
            yield "FIELD", child, f"항목 삭제 / {_preview(before[index])}"
        else:
            yield from _field_changes(before[index], after[index], child)


def _definition_changes(before, after, path):
    # 한 행이 추가되어도 뒤의 모든 정의가 바뀐 것처럼 표시하지 않는다.
    first = {row["id"]: row for row in before}
    last = {row["id"]: row for row in after}
    if [k for k in first if k in last] != [k for k in last if k in first]:
        yield "ORDER", path, "정의 순서 변경"
    for index, row in enumerate(before):
        if row["id"] not in last:
            yield "FIELD", _path(path, index), f"행 삭제 / {row['id']}"
    for index, row in enumerate(after):
        if row["id"] in first:
            for code, child, message in _field_changes(first[row["id"]], row, _path(path, index)):
                yield code, child, f"{row['id']} / {message}"
        else:
            yield "FIELD", _path(path, index), f"행 추가 / {row['id']}"


def _changes(before, after, old_data, new_data):
    # 팩 수와 버전 차이가 긴 필드 목록에 가려지지 않도록 조합부터 설명한다.
    for pack in sorted(before.keys() | after.keys()):
        if pack not in after:
            yield "PACK_MISSING", pack, "manifest.json", f"기준 팩 누락 / {before[pack]['version']}"
            continue
        if pack not in before:
            yield "PACK_ADDED", pack, "manifest.json", f"기준에 없던 팩 추가 / {after[pack]['version']}"
            continue
        old, new = before[pack], after[pack]
        if old["version"] != new["version"]:
            yield "VERSION", pack, "manifest.json/version", f"버전 변경 / {old['version']} → {new['version']}"
        if old["keys"] != new["keys"]:
            lost = sorted(set(old["keys"]) - set(new["keys"]))
            added = sorted(set(new["keys"]) - set(old["keys"]))
            yield "KEYS", pack, "manifest.json", f"영구 키 삭제 {_preview(lost)} / 추가 {_preview(added)}"
    shared = sorted(before.keys() & after.keys())
    for pack in shared:
        old, new = before[pack], after[pack]
        for name in sorted(old["images"].keys() | new["images"].keys()):
            left = old["images"].get(name, "참조 없음")
            right = new["images"].get(name, "참조 없음")
            if left != right:
                yield "PNG", pack, name, f"참조 PNG 변경 / {left[:12]} → {right[:12]}"
    for pack in shared:
        old, new = before[pack], after[pack]
        if old["manifest"] != new["manifest"]:
            for code, path, message in _field_changes(old_data[pack], new_data[pack]):
                if path == "manifest.json/version":
                    continue
                if code == "FIELD" and path.split("/")[1] in ("title", "description", "dependencies"):
                    code = "METADATA"
                yield code, pack, path, message


def _certain_difference(left, right):
    """같은 팩의 불확실한 실수와 독립적으로 확정할 수 있는 차이를 찾는다."""
    if isinstance(left, float) and isinstance(right, float):
        if left == right:
            return False
        reasons = set()
        _number(left, reasons)
        _number(right, reasons)
        return not reasons
    if type(left) is not type(right):
        return True
    if isinstance(left, dict):
        return list(left) != list(right) or any(_certain_difference(left[k], right[k]) for k in left)
    if isinstance(left, list):
        return len(left) != len(right) or any(_certain_difference(a, b) for a, b in zip(left, right))
    return left != right


def _status(before, after, old_data, new_data, uncertain):
    # 출력이 상한에서 잘려도 뒤쪽 팩의 확정 차이가 전체 판정에 반영되어야 한다.
    if before.keys() != after.keys():
        return "different"
    for pack, previous in before.items():
        current = after[pack]
        if any(previous[key] != current[key] for key in ("version", "keys", "images")):
            return "different"
        if pack not in uncertain:
            if previous["digest"] != current["digest"]:
                return "different"
        elif _certain_difference(old_data[pack], new_data[pack]):
            return "different"
    return "uncertain" if uncertain else "same"


def compare(before, after):
    """두 프로필을 대조한다. 결과는 팩 조합에 한정하며 실제 슬롯의 유효성은 판단하지 않는다."""
    parsed = []
    for label, value in (("기준", before), ("비교", after)):
        try:
            parsed.append(_read(value))
        except (ValueError, KeyError, TypeError, AttributeError, OverflowError, RecursionError):
            change = {"code": "PROFILE_INVALID", "pack": "", "path": "",
                      "message": f"{label} 프로필의 형식 또는 지문이 잘못되었습니다. 원본 팩에서 다시 생성하세요."}
            return {"status": "invalid", "changes": [change], "warnings": []}
    warnings = sorted(set(before["warnings"] + after["warnings"]))
    changes = []
    (old_data, old_uncertain), (new_data, new_uncertain) = parsed
    old, new = before["packs"], after["packs"]
    status = _status(old, new, old_data, new_data, old_uncertain | new_uncertain)
    for code, pack, path, message in _changes(old, new, old_data, new_data):
        if len(changes) == _MAX_CHANGES:
            warnings.append(f"차이가 많아 {_MAX_CHANGES}건까지만 표시합니다.")
            break
        changes.append({"code": code, "pack": pack, "path": clipped(path), "message": clipped(message)})
    return {"status": status, "changes": changes, "warnings": warnings}
