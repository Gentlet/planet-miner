"""Resolve permanent keys and relations using both the selected packs and base tables."""
from __future__ import annotations

import difflib
import hashlib
import json
from dataclasses import dataclass
from pathlib import Path

from .diagnostics import KINDS
from .sources import file_bytes

TABLES = ("BuildingConstructionMaterials", "BuildingDefinitions", "ContentCatalog", "CrafterRecipeConfig",
          "FluidConfig", "ItemConfig", "ResearchConfig", "StartingItemConfig", "WorldGenerationConfig")


def config_path():
    tool = Path(__file__).resolve().parents[1]
    if (tool / "Config").is_dir():
        return tool / "Config"
    return tool.parent.parent / "Assets/Resources/Config"


def read_tables(folder):
    tables, hashes = {}, {}
    for name in TABLES:
        raw = file_bytes(Path(folder) / (name + ".json"), 4 * 1024**2)
        tables[name] = json.loads(raw.decode("utf-8-sig"))
        hashes[name] = hashlib.sha256(raw).hexdigest()
    return tables, hashes


@dataclass(frozen=True)
class Definition:
    pack: str
    group: str
    index: int
    row: dict

    @property
    def path(self):
        return self.group, self.index

    @property
    def key(self):
        return self.row["id"]


def cycles(graph):
    """Yield a closed path for each back edge without traversing the graph once per node."""
    pending, seen = {}, set()
    stack = []

    def visit(key):
        if key in pending:
            yield stack[pending[key]:] + [key]
        elif key not in seen:
            seen.add(key)
            pending[key] = len(stack)
            stack.append(key)
            for child in graph.get(key, ()):
                yield from visit(child)
            stack.pop()
            del pending[key]

    for start in graph:
        yield from visit(start)


def _references(value, path=()):
    if isinstance(value, dict):
        for name, field in value.items():
            if name in ("template", "item", "fluid", "resource", "building", "requiredResearch"):
                yield path + (name,), field
            elif name in ("items", "unlocks", "prerequisites", "targets"):
                for i, ref in enumerate(field):
                    yield path + (name, i), ref
            elif isinstance(field, (list, dict)):
                yield from _references(field, path + (name,))
    if isinstance(value, list):
        for i, field in enumerate(value):
            yield from _references(field, path + (i,))


class Catalog:
    def __init__(self, tables, issues):
        self.tables = tables
        self.issues = issues
        self.packs = {k:p.data for k, p in issues.packs.items()}
        self.defs = {}
        self.deps = {}
        self.external = set()
        self.unlocks = {}
        self.legacy = {r["legacyId"]: r["key"] for r in tables["ContentCatalog"]["entries"]}
        self.base = set(self.legacy.values())
        self.stack = {self.legacy[r["ItemId"]]:r["MaxStack"] for r in tables["ItemConfig"]["Items"]}
        self.stack.update({self.legacy[r["fluidId"]]:r["maxStack"] for r in tables["FluidConfig"]["fluids"]})
        self.base_buildings = {self.legacy[r["buildingId"]]:r for r in tables["BuildingDefinitions"]["buildingDefinitions"]}
        self.resources = {self.legacy[r.get("itemId", r.get("fluidId"))] for r in tables["WorldGenerationConfig"]["configs"]}
        self.research_slots = {}
        self.excluded_biomes = set()

    def error(self, definition, path, code, message, hint):
        self.issues.emit(definition.pack, "error", code, definition.path + path, message, hint)

    def warn(self, definition, path, code, message, hint):
        self.issues.emit(definition.pack, "warning", code, definition.path + path, message, hint)

    def rows(self, group):
        return (d for d in self.defs.values() if d.group == group)

    def building(self, key):
        if key in self.base_buildings:
            return self.base_buildings[key]
        return self.defs[key].row

    def features(self, key):
        row = self.building(key)
        if "features" in row:
            return row["features"]
        return self.base_buildings.get(row["template"], {}).get("features", {})

    def collect(self):
        for name, pack in self.packs.items():
            self._dependencies(name, pack)
            for table, kind in KINDS.items():
                for index, row in enumerate(pack.get(table, [])):
                    d = Definition(name, table, index, row)
                    if not d.key.startswith(f"{name}:{kind}/"):
                        self.error(d, ("id",), "KEY_OWNER", f"팩 이름 또는 종류가 맞지 않습니다. {d.key}",
                                   f"{name}:{kind}/ 로 시작하는 영구 키를 쓰세요.")
                    elif d.key in self.defs:
                        origin = self.defs[d.key]
                        self.error(d, ("id",), "DUPLICATE_KEY", f"{origin.group}[{origin.index}]와 키가 같습니다.",
                                   "두 행의 키를 구분하고 참조를 함께 갱신하세요.")
                    else:
                        self.defs[d.key] = d
                        if table in ("items", "fluids"):
                            self.stack[d.key] = row["maxStack"]
                            if "deposit" in row or "source" in row:
                                self.resources.add(d.key)
        for chain in cycles(self.deps):
            current, target = chain[-2:]
            index = list(self.deps[current]).index(target)
            self.issues.emit(current, "error", "DEPENDENCY_CYCLE", ("dependencies", index, "id"),
                             "팩 의존 순환 / " + " → ".join(chain), "공통 정의를 분리하거나 순환 연결을 제거하세요.")

    def _dependencies(self, name, pack):
        deps = self.deps[name] = {}
        for i, requirement in enumerate(pack.get("dependencies", [])):
            key, version = requirement["id"], requirement["version"]
            if key == name or key in deps:
                self.issues.emit(name, "error", "DEPENDENCY_DUPLICATE", ("dependencies", i),
                                 f"자기 자신 또는 중복 의존성 {key}", "자기 팩은 빼고 필요한 팩을 한 번만 적으세요.")
            elif self.packs.get(key, {}).get("version") != version:
                actual = self.packs.get(key, {}).get("version", "없음")
                self.issues.emit(name, "error", "DEPENDENCY_VERSION", ("dependencies", i),
                                 f"{key} {version} 필요 / 선택 {actual}", "정확히 일치하는 팩 폴더나 ZIP을 함께 검사하세요.")
            deps[key] = version

    def references(self):
        known = sorted(self.base | self.defs.keys())
        indexed = set(known)
        for d in self.defs.values():
            for path, key in _references(d.row):
                target = key.partition(":")[0]
                if key not in indexed:
                    candidates = difflib.get_close_matches(key, known, n=1, cutoff=0.74)
                    suggestion = "유사 키 / " + candidates[0] if candidates else "기본 키 목록과 필요한 팩을 확인하세요."
                    self.error(d, path, "UNKNOWN_KEY", f"선택한 조합에 {key} 정의가 없습니다.", suggestion)
                elif target not in ("base", d.pack) and target not in self.deps[d.pack]:
                    pair = d.pack, target
                    if pair not in self.external:
                        self.external.add(pair)
                        version = self.packs[target]["version"]
                        self.warn(d, path, "HIDDEN_DEPENDENCY", f"{target} 팩의 키를 선언 없이 참조합니다. {key}",
                                  f'dependencies에 {{"id":"{target}","version":"{version}"}} 추가를 검토하세요.')

    def research(self):
        graph = {d.key: d.row["prerequisites"] for d in self.rows("researches")}
        for chain in cycles(graph):
            owner, last = chain[-2:]
            self.error(self.defs[owner], ("prerequisites", graph[owner].index(last)), "RESEARCH_CYCLE",
                       "선행 연구 순환 / " + " → ".join(chain), "다시 자기 연구로 돌아오는 선행 연결을 해제하세요.")
        for d in self.rows("researches"):
            for i, key in enumerate(d.row["unlocks"]):
                path = ("unlocks", i)
                if key in self.base:
                    self.error(d, path, "BASE_REWARD", "기본 콘텐츠는 해금 대상으로 지정할 수 없습니다.", "팩 건물 또는 레시피를 쓰세요.")
                elif key in self.unlocks:
                    self.error(d, path, "DUPLICATE_REWARD", f"{self.unlocks[key]}에 이미 포함된 보상입니다. {key}",
                               "한 연구에서 한 번만 해금하세요.")
                else:
                    self.unlocks[key] = d.key
                    if ":building/" in key and self.defs[key].row.get("requiredResearch") != d.key:
                        self.error(d, path, "REWARD_OWNER", f"{key} 건물의 requiredResearch와 다릅니다.",
                                   "건물의 requiredResearch와 연구의 unlocks를 서로 일치시키세요.")
        for d in self.defs.values():
            if d.group == "buildings" and d.row.get("requiredResearch") in self.base:
                self.error(d, ("requiredResearch",), "BASE_GATE", "기본 연구로 팩 건물을 직접 해금할 수 없습니다.",
                           "기본 연구를 팩 연구의 선행 조건으로 지정하세요.")
            if (d.group == "recipes" or "requiredResearch" in d.row) and d.key not in self.unlocks:
                self.error(d, ("id",), "NO_REWARD", f"{d.key} 해금 연구가 없습니다.",
                           "해당 팩 연구의 unlocks에 영구 키를 추가하세요.")

    def goals(self):
        graph = {d.key:d.row.get("prerequisites", []) for d in self.rows("goals")}
        if len(graph) > 64:
            extra = list(graph)[64]
            self.error(self.defs[extra], ("id",), "GOAL_COUNT", f"전체 목표 {len(graph)}개",
                       "함께 사용할 팩의 목표 수를 합계 64개 이내로 줄이세요.")
        for chain in cycles(graph):
            owner, last = chain[-2:]
            self.error(self.defs[owner], ("prerequisites", graph[owner].index(last)), "GOAL_CYCLE",
                       "선행 목표 순환 / " + " → ".join(chain), "앞선 목표에서 자신으로 돌아오는 연결을 제거하세요.")
        for d in self.rows("goals"):
            seen = set()
            for i, spec in enumerate(d.row.get("buildings", [])):
                key = spec["building"]
                path = ("buildings", i)
                features = self.features(key)
                if key in seen:
                    self.error(d, path, "GOAL_BUILDING", f"중복 목표 건물 {key}", "건물별로 한 번만 선언하세요.")
                if spec.get("powered") and "workPower" not in features:
                    self.error(d, path + ("powered",), "GOAL_POWER", f"작업 전력 기능이 없는 건물 {key}",
                               "전력 소비 설비를 지정하거나 powered를 생략하세요.")
                if features.get("placement", {}).get("mode") == "BootstrapOnly" and spec["count"] != 1:
                    self.error(d, path + ("count",), "GOAL_BOOTSTRAP", "주 시설은 한 동뿐입니다.", "count를 1로 지정하세요.")
                seen.add(key)
            for i, spec in enumerate(d.row.get("deliveries", [])):
                key = spec["item"]
                if key in seen or key == "base:item/drone":
                    self.error(d, ("deliveries", i, "item"), "GOAL_DELIVERY", f"중복 또는 납품할 수 없는 품목 {key}",
                               "드론을 제외하고 품목별 납품량을 한 행에 적으세요.")
                seen.add(key)

    def translations(self):
        for owner, pack in self.packs.items():
            for language, entries in pack.get("translations", {}).items():
                for key, fields in entries.items():
                    path = ("translations", language, key)
                    if key != "@pack" and (key not in self.defs or self.defs[key].pack != owner):
                        self.issues.emit(owner, "error", "TRANSLATION_TARGET", path, f"팩에 없는 번역 대상 {key}",
                                         "같은 팩의 원문 키 또는 @pack만 사용할 수 있습니다.")
                        continue
                    row = pack if key == "@pack" else self.defs[key].row
                    for field in fields:
                        original = "title" if key == "@pack" and field == "displayName" else field
                        if original not in row:
                            self.issues.emit(owner, "error", "TRANSLATION_SOURCE", path + (field,),
                                             f"원문에 {original} 필드가 없습니다.",
                                             "먼저 원문을 지정하거나 대응하는 번역 필드를 제거하세요.")

    def materials(self):
        maxima = {}
        for row in self.tables["ResearchConfig"]["researches"]:
            for part in row["ingredients"]:
                key = self.legacy[part["itemId"]]
                maxima[key] = max(maxima.get(key, 0), part["amount"])
        for d in self.defs.values():
            for name in ("ingredients", "catalysts", "output", "byproducts", "materials", "fluidIngredients", "fluidOutputs"):
                if name not in d.row:
                    continue
                rows = [d.row[name]] if name == "output" else d.row[name]
                field = "fluid" if name.startswith("fluid") else "item"
                seen = set()
                for i, part in enumerate(rows):
                    key, amount = part[field], part["amount"]
                    path = (name,) if name == "output" else (name, i)
                    if key in seen:
                        self.error(d, path + (field,), "DUPLICATE_AMOUNT", f"같은 방향의 {key} 중복",
                                   "한 행에 합산하고 수량 한도를 확인하세요.")
                    seen.add(key)
                    if name != "fluidIngredients" and amount > self.stack[key]:
                        self.error(d, path + ("amount",), "STACK", f"{key} {amount} > 한 스택 {self.stack[key]}",
                                   "묶음 수량 또는 건설 재료를 한 스택 이내로 줄이세요.")
                    if d.group == "researches":
                        maxima[key] = max(maxima.get(key, 0), amount)
        self.research_slots = {key:(2 * amount + self.stack[key] - 1) // self.stack[key] for key, amount in maxima.items()}
        slots = sum(self.research_slots.values())
        if slots > 120:
            last = list(self.rows("researches"))[-1]
            self.error(last, ("ingredients",), "RESEARCH_SLOTS", f"전체 연구 재료의 2주기 저장에 {slots}/120칸 필요",
                       "연구별 합이 아닌 품목별 최대 주기량을 줄이거나 재료 종류를 통합하세요.")
