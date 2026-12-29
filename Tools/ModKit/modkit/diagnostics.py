"""File positions and diagnostics for a group of external packs."""
from __future__ import annotations

import bisect
import json
import math
import re
from dataclasses import dataclass, field

KINDS = {"items": "item", "fluids": "fluid", "biomes": "biome",
         "buildings": "building", "recipes": "recipe", "researches": "research", "goals": "goal"}
MAX_MANIFEST = 256 * 1024
MAX_ISSUES = 300
PathParts = tuple[str | int, ...]


def field_path(path: PathParts) -> str:
    return "$" + "".join(f"[{k}]" if isinstance(k, int) else "." + k for k in path)


def clipped(text: str, limit: int = 480) -> str:
    """Keep control characters and very large keys out of terminals and reports."""
    text = re.sub(r"[\x00-\x1f\x7f-\x9f\u202a-\u202e\u2066-\u2069\ud800-\udfff]", "�", text[:limit+1])
    return text if len(text) <= limit else text[:limit] + "…"


class SyntaxProblem(ValueError):
    def __init__(self, message, path=(), offset=0):
        super().__init__(message)
        self.path = path
        self.offset = offset


class ManifestReader:
    """Track token positions without reserializing JSON. Missing fields point at their containing object."""
    def __init__(self, text: str):
        self.text = text
        self.decoder = json.JSONDecoder()
        self.positions = {}
        self.lines = [0] + [m.end() for m in re.finditer(r"\r\n|\n|\r", text)]

    def _space(self, pos):
        return json.decoder.WHITESPACE.match(self.text, pos).end()

    def position(self, path, offset=None):
        if offset is None:
            while path and path not in self.positions:
                path = path[:-1]
            offset = self.positions.get(path, 0)
        line = bisect.bisect_right(self.lines, offset)
        return line, offset - self.lines[line - 1] + 1

    def read(self):
        value, pos = self._value((), self._space(0))
        if self._space(pos) != len(self.text):
            raise SyntaxProblem("최상위 객체 뒤에 데이터가 남습니다.", (), self._space(pos))
        return value

    def _scalar(self, path, pos):
        try:
            value, end = self.decoder.raw_decode(self.text, pos)
        except json.JSONDecodeError as exc:
            raise SyntaxProblem(f"잘못된 JSON ({exc.msg})", path, exc.pos) from exc
        except ValueError as exc:
            raise SyntaxProblem("표현할 수 없는 숫자입니다.", path, pos) from exc
        if isinstance(value, float) and not math.isfinite(value):
            raise SyntaxProblem("유한한 숫자가 필요합니다.", path, pos)
        if isinstance(value, str) and re.search(r"[\ud800-\udfff]", value):
            raise SyntaxProblem("유효한 유니코드 문자열이 필요합니다.", path, pos)
        return value, end

    def _value(self, path, pos):
        self.positions.setdefault(path, pos)
        symbol = self.text[pos:pos+1]
        if symbol not in ("[", "{"):
            return self._scalar(path, pos)
        if len(path) >= 12:
            raise SyntaxProblem("중첩 깊이가 12단계를 넘습니다.", path, pos)
        is_object = symbol == "{"
        closing = "}" if is_object else "]"
        result = {} if is_object else []
        pos = self._space(pos + 1)
        if self.text.startswith(closing, pos):
            return result, pos + 1
        while True:
            if is_object:
                if not self.text.startswith('"', pos):
                    raise SyntaxProblem("큰따옴표로 감싼 속성 이름이 필요합니다.", path, pos)
                key, end = self._scalar(path, pos)
                if key in result:
                    raise SyntaxProblem(f"중복 속성 {clipped(key)}", path + (key,), pos)
                self.positions[path + (key,)] = pos
                pos = self._space(end)
                if not self.text.startswith(":", pos):
                    raise SyntaxProblem("속성 이름 뒤에 ':' 기호가 필요합니다.", path + (key,), pos)
                value, pos = self._value(path + (key,), self._space(pos + 1))
                result[key] = value
            else:
                value, pos = self._value(path + (len(result),), pos)
                result.append(value)
            pos = self._space(pos)
            if self.text.startswith(closing, pos):
                return result, pos + 1
            if not self.text.startswith(",", pos):
                raise SyntaxProblem(f"쉼표 또는 '{closing}' 기호가 필요합니다.", path, pos)
            pos = self._space(pos + 1)


@dataclass
class Pack:
    source: str
    folder: str
    raw: bytes = b""
    data: dict = field(default_factory=dict)
    reader: ManifestReader | None = None
    images: dict[str, bytes] = field(default_factory=dict)
    dimensions: dict[str, tuple[int, int]] = field(default_factory=dict)

    @property
    def id(self):
        value = self.data.get("id") if isinstance(self.data, dict) else None
        return value if isinstance(value, str) else ""


class Issues:
    def __init__(self):
        self.packs: dict[str, Pack] = {}
        self.entries = []
        self.counts = dict(error=0, warning=0, info=0)

    def emit(self, pack_id, *args):
        self.add(self.packs.get(pack_id), *args)

    def add(self, pack: Pack | None, severity, code, path, message, hint, *, offset=None, source=""):
        self.counts[severity] += 1
        if len(self.entries) >= MAX_ISSUES:
            # A burst of advisory messages must never hide the first blocking error.
            if severity != "error" or any(e["severity"] == "error" for e in self.entries):
                return
            self.entries.pop()
        path = tuple(path)
        line, col = pack.reader.position(path, offset) if pack and pack.reader else (None, None)
        key = ""
        if pack and isinstance(pack.data, dict) and len(path) >= 2 and path[0] in KINDS:
            rows = pack.data.get(path[0])
            if isinstance(rows, list) and isinstance(path[1], int) and 0 <= path[1] < len(rows):
                row = rows[path[1]]
                if isinstance(row, dict) and isinstance(row.get("id"), str):
                    key = row["id"]
        self.entries.append(dict(severity=severity, code=code, file=clipped(source or (pack.source if pack else "")),
                                 pack=clipped(pack.id if pack else ""), key=clipped(key), line=line, column=col,
                                 path=clipped(field_path(path)), message=clipped(message), hint=clipped(hint)))

    def has_errors(self):
        return self.counts["error"] > 0
