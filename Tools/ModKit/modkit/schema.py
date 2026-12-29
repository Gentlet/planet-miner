"""Validate the structural rules in the bundled Planet Miner manifest schema.

Only the constructs used in manifest.schema.json are supported. Never load a
schema or reference supplied by a mod. PackFields also checks the original
JSON integer token and UTF-8 byte count, which editor validation can miss.
"""
from __future__ import annotations

from difflib import get_close_matches
import json
from pathlib import Path
import re
from typing import Callable

_SCHEMA = json.loads((Path(__file__).resolve().parents[1] / "manifest.schema.json").read_bytes())
_TYPES = {
    "object": ((dict,), "객체"), "array": ((list,), "배열"), "string": ((str,), "문자열"),
    "boolean": ((bool,), "true 또는 false"), "integer": ((int,), "정수"), "number": ((int, float), "숫자"),
}
Emit = Callable[[str, str, tuple[str | int, ...], str, str], None]


def _resolve(rule):
    if "$ref" in rule:
        return _SCHEMA["definitions"][rule["$ref"].removeprefix("#/definitions/")]
    return rule


def _satisfies(row, alternative):
    """Manifest and recipe alternatives require fields, sometimes nonempty arrays."""
    if any(name not in row for name in alternative["required"]):
        return False
    for name, check in alternative.get("properties", {}).items():
        # An explicit null or wrong type already has its own precise diagnostic.
        if isinstance(row[name], list) and len(row[name]) < check["minItems"]:
            return False
    return True


def _unknown_hint(name, properties, path):
    if name == "$schema":
        return "편집기 설정에서 manifest.schema.json을 연결하고 팩 안의 $schema 속성은 삭제하세요."
    if path[:1] == ("recipes",) and name in ("conditions", "condition", "behavior"):
        return "공정별 조건은 레시피의 when에 지정하세요. 건물 공통 조건은 behavior.when에 지정합니다."
    close = get_close_matches(name, properties, n=1, cutoff=0.68) if isinstance(name, str) and len(name) <= 64 else []
    if close:
        return f"필드 이름의 철자와 대소문자를 확인하세요. 가까운 이름은 {close[0]}입니다."
    if not properties:
        return "빈 객체 {}를 사용하세요."
    return "허용하는 필드는 " + ", ".join(properties) + "입니다."


class _Validator:
    def __init__(self, emit: Emit):
        self.emit = emit

    def error(self, code, path, message, hint):
        self.emit("error", "SCHEMA_" + code, path, message, hint)

    def check(self, value, schema, path):
        rule = _resolve(schema)
        types, label = _TYPES[rule["type"]]
        # A boolean is a Python int subclass. A JSON float such as 1.0 is not an integer token.
        if type(value) not in types:
            hint = rule["description"]
            if value is None:
                hint = "null은 사용할 수 없습니다. 선택 필드라면 생략하세요. " + hint
            elif rule["type"] == "integer":
                hint = "소수점, 지수, 큰따옴표 없이 정수로 쓰세요. " + hint
            self.error("TYPE", path, f"{label} 형식이 필요합니다.", hint)
            return
        if isinstance(value, dict):
            self.check_object(value, rule, path)
        elif isinstance(value, list):
            self.check_array(value, rule, path)
        elif isinstance(value, str):
            self.check_string(value, rule, path)
        elif "const" in rule and value != rule["const"]:
            self.error("ENUM", path, f"허용하는 값은 {rule['const']}입니다.", rule["description"])
        elif "minimum" in rule and not rule["minimum"] <= value <= rule["maximum"]:
            limits = f"{rule['minimum']}~{rule['maximum']}"
            self.error("RANGE", path, f"{limits} 범위를 벗어났습니다.", rule["description"])

    def check_object(self, row, rule, path):
        # The only object alternatives are condition types, each with its own allowed fields.
        if "oneOf" in rule:
            branches = [_resolve(candidate) for candidate in rule["oneOf"]]
            types = {}
            for branch in branches:
                for name in branch["properties"]["type"]["enum"]:
                    if name not in types or "fluid" in row and "fluid" in branch["properties"]:
                        types[name] = branch
            kind = row.get("type")
            if not isinstance(kind, str) or kind not in types:
                code = "ENUM" if isinstance(kind, str) else "TYPE"
                if "type" not in row:
                    code = "REQUIRED"
                self.error(code, path + ("type",), "조건 종류를 확인하세요.",
                           "사용 가능한 조건은 " + ", ".join(types) + "입니다.")
                return
            rule = types[kind]

        fields = rule["properties"]
        required = list(rule.get("required", []))
        for field, dependencies in rule.get("dependencies", {}).items():
            if field in row:
                required.extend(dependencies)
        for name in required:
            if name not in row:
                self.error("REQUIRED", path + (name,), f"필수 필드 누락 / {name}", _resolve(fields[name])["description"])
        if len(row) < rule.get("minProperties", 0):
            self.error("EMPTY", path, "빈 객체를 사용할 수 없습니다.", rule["description"])
        for name, value in row.items():
            field = fields.get(name)
            if field is None:
                field = next((child for pattern, child in rule.get("patternProperties", {}).items()
                              if re.fullmatch(pattern, name)), None)
            if field is None:
                self.error("UNKNOWN", path + (name,), "지원하지 않는 필드입니다.", _unknown_hint(name, fields, path))
                continue
            self.check(value, field, path + (name,))

        for clause in rule.get("allOf", []):
            if not any(_satisfies(row, option) for option in clause["anyOf"]):
                self.error("CHOICE", path, "필요한 정의나 입출력이 비어 있습니다.", clause["description"])

    def check_array(self, values, rule, path):
        size = len(values)
        low, high = rule.get("minItems", 0), rule.get("maxItems")
        if size < low or high is not None and size > high:
            if high is None:
                expected = f"{low}개 이상을"
            elif low == high:
                expected = f"{low}개를"
            else:
                expected = f"{low}~{high}개를"
            self.error("SIZE", path, f"현재 {size}개입니다. {expected} 지정하세요.", rule["description"])
            return
        # Each legal action sequence has a unique length and an exact positional schema.
        if "oneOf" in rule:
            sequence = next(option for option in rule["oneOf"] if option["minItems"] == size)
            for index, child in enumerate(sequence["items"]):
                self.check(values[index], child, path + (index,))
            return
        seen = {}
        for index, value in enumerate(values):
            self.check(value, rule["items"], path + (index,))
            if rule.get("uniqueItems") and isinstance(value, str):
                if value in seen:
                    self.error("DUPLICATE", path + (index,), f"같은 배열의 [{seen[value]}] 항목과 중복됩니다.", "해당 키는 한 번만 지정하세요.")
                else:
                    seen[value] = index

    def check_string(self, value, rule, path):
        if "enum" in rule:
            if value not in rule["enum"]:
                self.error("ENUM", path, "허용하는 값은 " + ", ".join(rule["enum"]) + "입니다.", rule["description"])
            return
        if "x-utf8MaxBytes" in rule:
            try:
                size = len(value.encode("utf-8"))
            except UnicodeEncodeError:
                self.error("UTF8", path, "UTF-8로 인코딩할 수 없는 문자열입니다.", rule["description"])
                return
            limit = rule["x-utf8MaxBytes"]
            if size > limit:
                self.error("UTF8", path, f"UTF-8 기준 {size}바이트로 한도 {limit}바이트를 넘습니다.", rule["description"])
            elif not re.fullmatch(rule["pattern"], value):
                self.error("TEXT", path, "빈칸만 있는 문구, 제어 문자, < 기호는 사용할 수 없습니다.", rule["description"])
        elif len(value) > rule["maxLength"]:
            self.error("SIZE", path, f"최대 {rule['maxLength']}자까지 허용됩니다.", rule["description"])
        elif not re.fullmatch(rule["pattern"], value):
            self.error("PATTERN", path, "문자열 형식이 맞지 않습니다.", rule["description"])


def validate(data: object, emit: Emit) -> None:
    """Report manifest structure errors with zero-based field paths. Never edit input."""
    _Validator(emit).check(data, _SCHEMA, ())
