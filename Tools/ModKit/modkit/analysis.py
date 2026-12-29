"""Run a read-only check and expose a JSON-friendly report to the CLI and HTML views."""
from __future__ import annotations

import json
import struct
from dataclasses import dataclass
from fractions import Fraction
from pathlib import Path

from . import __version__, identity, progression, rules
from .catalog import Catalog, config_path, read_tables
from .diagnostics import Issues, KINDS
from .sources import GAME_JSON, file_bytes, read_packs


def read_json(path, limit=64 * 1024**2):
    path = Path(path)
    if path.suffix.lower() != ".json" or path.name.casefold() in GAME_JSON:
        raise ValueError("ModKit이 내보낸 프로필 또는 표본 JSON을 지정하세요.")
    def unique(pairs):
        result = dict(pairs)
        if len(result) != len(pairs):
            raise ValueError("중복 속성이 있는 JSON입니다.")
        return result
    return json.loads(file_bytes(path, limit).decode("utf-8-sig"), object_pairs_hook=unique)


def _previous_float(value):
    bits = struct.unpack("<I", struct.pack("<f", value))[0]
    return struct.unpack("<f", struct.pack("<I", bits - 1))[0]


def _round_energy_down(value):
    result = rules.single(float(value))
    return _previous_float(result) if result > value else result


def _start_total(values):
    """정격과 공통 틱 시간의 곱을 합과 잔차로 보존한다. 게임 PowerBudgetAmount는 충전과 연료 잔량까지 별도 항으로 보존한다."""
    total = remainder = 0.0
    for amount in values:
        subtotal = total + amount
        lost = (total - subtotal) + amount if total >= amount else (amount - subtotal) + total
        adjustment = remainder + lost
        total = subtotal + adjustment
        remainder = adjustment - (total - subtotal)
    return total, remainder


def _start_ratio(supply, demand):
    available = Fraction(supply[0]) + Fraction(supply[1])
    requested = Fraction(demand[0]) + Fraction(demand[1])
    if available >= requested:
        return 1.0

    ratio = available / requested
    # 근삿값으로 이웃한 float를 찾고, 정확한 비율로 중점과 짝수 쪽을 판정한다.
    estimate = rules.single(float(ratio))
    estimate_bits = struct.unpack("<I", struct.pack("<f", estimate))[0]
    lower_bits = estimate_bits - 1 if estimate > ratio else estimate_bits
    lower, upper = struct.unpack("<ff", struct.pack("<II", lower_bits, lower_bits + 1))
    midpoint = (lower + upper) * 0.5
    rounds_up = ratio > midpoint or (ratio == midpoint and lower_bits & 1)
    return min(upper if rounds_up else lower, _previous_float(1.0))


def _budget_sum(values):
    # float로 확정된 틱 에너지의 합과 차에는 추가 반올림을 하지 않는다.
    return sum(map(Fraction, values), Fraction())


def power_probe(supply, loads, threshold, intervals=(0.1, 0.0625, 0.05), *, generators=(), fuel_generators=()):
    """무연료 우선 배정 후 남은 요구량을 연료 발전기에 배분한다. 연료 고갈과 충전 수요는 제외한다."""
    passive = [supply, *generators]
    sources = passive + list(fuel_generators)
    if not (0.001 <= threshold <= 1 and loads
            and all(0.001 <= load <= 1_000_000 for load in [*sources, *loads])
            and intervals and all(1e-9 <= t <= 60 for t in intervals)):
        raise ValueError("공급/개별 수요 0.001~1000000, 하한 0.001~1, 틱 간격 1e-9~60초가 필요합니다.")
    rows = []
    for dt in intervals:
        elapsed = rules.single(min(dt, 0.1))
        rates = [rules.single(source) * elapsed for source in sources]
        needs = [rules.single(load) * elapsed for load in loads]
        rated, startup = _start_total(rates), _start_total(needs)
        production = list(map(rules.single, rates))
        demands = list(map(rules.single, needs))
        requested = _budget_sum(demands)
        base, fuel = production[:len(passive)], production[len(passive):]
        base_total, fuel_total = _budget_sum(base), _budget_sum(fuel)
        base_use = min(requested, base_total) / base_total
        generation = [_round_energy_down(Fraction(energy) * base_use) for energy in base]
        if fuel:
            fuel_use = min(max(requested - base_total, 0), fuel_total) / fuel_total
            generation.extend(_round_energy_down(Fraction(energy) * fuel_use) for energy in fuel)
        assigned = _budget_sum(generation)
        share = min(1, assigned / requested)
        allocations = [_round_energy_down(Fraction(energy) * share) for energy in demands]
        # 착수는 정격/가용량, 진행은 확정 예산과 개별 배정 내림을 사용한다.
        start = _start_ratio(rated, startup)
        ratio = rules.single(float(share))
        rows.append(dict(seconds=dt, effectiveSeconds=min(dt, 0.1), requested=float(requested),
                         available=float(base_total + fuel_total), assigned=float(assigned), generation=generation,
                         allocations=allocations, ratio=ratio, startRatio=start, threshold=rules.single(threshold),
                         eligible=ratio > 0 and min(allocations) > 0 and start >= rules.single(threshold)))
    return dict(supply=supply, generators=passive, fuelGenerators=sources[len(passive):], loads=loads,
                nominal=min(1, sum(sources) / sum(loads)), threshold=threshold,
                rows=rows, sensitive=len({row["eligible"] for row in rows}) > 1)


def analyze_survey(sample, current, table_hashes, catalog):
    """Combine sampled resource counts with the same fixed-point analysis, caching equal absence sets."""
    if current["warnings"]:
        raise ValueError("팩 지문에 정밀도 경고가 있어 표본을 연결할 수 없습니다.")
    if not isinstance(sample, dict) or sample.get("format") != "planetminer-survey-v1":
        raise ValueError("지원하는 지형 표본 JSON이 아닙니다.")
    if sample.get("digests") != {k:r["digest"] for k,r in current["packs"].items()}:
        raise ValueError("표본과 현재 팩의 지문이 다릅니다.")
    if sample.get("tables") != table_hashes:
        raise ValueError("표본과 현재 기본 표의 해시가 다릅니다.")
    samples = sample.get("samples")
    if not isinstance(samples, list) or not 1 <= len(samples) <= 256:
        raise ValueError("지형 표본은 1~256개가 필요합니다.")
    scenarios = {}
    seen = set()
    results = []
    for row in samples:
        if not isinstance(row, dict):
            raise ValueError("표본에 seed, radius, counts가 필요합니다.")
        seed, radius, counts = row.get("seed"), row.get("radius"), row.get("counts")
        if not (type(seed) is int and 0 < seed < 2**32 and type(radius) is int and 0 <= radius <= 64
                and isinstance(counts, dict) and counts.keys() == catalog.resources
                and all(type(n) is int and n >= 0 for n in counts.values())
                and sum(counts.values()) <= ((radius * 2 + 1) * 16)**2 and (seed, radius) not in seen):
            raise ValueError("표본의 시드/범위가 중복되거나 자원 키 및 셀 수가 잘못됐습니다.")
        seen.add((seed, radius))
        absent = tuple(sorted(k for k, n in counts.items() if not n))
        if absent not in scenarios:
            flow = progression.analyze(catalog.packs, catalog.tables, lambda *_: None, absent,
                                       excluded_biomes=catalog.excluded_biomes)
            placement = sorted(flow["placementBlocked"])
            limited = sorted((set(flow["blocked"]) | set(flow["starterOnly"])) - set(placement))
            scenarios[absent] = placement, limited
        placement, limited = scenarios[absent]
        results.append(dict(seed=seed, radius=radius, counts=counts, missing=list(absent),
                            placementBlocked=placement, limited=limited))
    return results


@dataclass
class Result:
    issues: Issues
    report: dict
    profile: dict | None = None
    catalog: Catalog | None = None

    def status(self, strict=False):
        if self.issues.has_errors() or strict and self.issues.counts["warning"]:
            return 1
        delta = self.report.get("comparison")
        return 3 if delta and delta["status"] != "same" else 0


def _recipe_summary(catalog, row):
    building = row["building"]
    features = catalog.features(building)
    common = catalog.building(building).get("behavior", {}).get("when", [])
    return dict(row, gate=catalog.unlocks[row["id"]], work=features["workPower"]["maximumConsumption"],
                workSeconds=row["craftTime"] / features["crafting"]["speed"],
                buildingConditions=common, condition=common + row.get("when", []),
                waitForOutputs=row.get("waitForOutputs", bool(row.get("byproducts"))))


def inspect(inputs, collections=(), *, config=None, unavailable=(), baseline=None, survey=None):
    issues = Issues()
    budget = read_packs(inputs, collections, issues)
    data = dict(format="planetminer-check-v1", modkitVersion=__version__, issues=issues.entries, counts=issues.counts,
                images=dict(files=budget.files, bytes=budget.size, pixels=budget.pixels),
                sources={k:p.source for k,p in issues.packs.items()})
    result = Result(issues, data)
    if issues.has_errors():
        return result
    tables, hashes = read_tables(config or config_path())
    data["tables"] = hashes
    c = result.catalog = Catalog(tables, issues)
    rules.validate(c)
    data["definitions"] = {k:sum(1 for _ in c.rows(k)) for k in KINDS}
    if issues.has_errors():
        return result
    unknown = set(unavailable) - c.resources
    if unknown:
        raise ValueError("광맥 또는 유체원 키가 아닙니다. " + ", ".join(sorted(unknown)))
    data["researchSlots"] = c.research_slots
    data["recipes"] = [_recipe_summary(c, d.row) for d in c.rows("recipes")]
    data["goals"] = {d.key:d.row for d in c.rows("goals")}
    data["translations"] = {k:p["translations"] for k,p in c.packs.items() if "translations" in p}
    data["fluidPorts"] = {d.key:dict(footprint=d.row.get("footprint", c.base_buildings[d.row["template"]]["footprint"]),
                                    ports=d.row["fluidPorts"]) for d in c.rows("buildings") if "fluidPorts" in d.row}
    data["progression"] = progression.analyze(c.packs, tables, issues.emit, unavailable, excluded_biomes=c.excluded_biomes)
    data["fluids"] = {d.key:rules.fluid_limits(c, d.row) for d in c.rows("recipes")
                      if d.row.get("fluidIngredients") or d.row.get("fluidOutputs")}
    result.profile = profile = identity.profile(c.packs, {k:p.images for k,p in issues.packs.items()},
                                               raw_manifests={k:p.raw for k,p in issues.packs.items()})
    data["saveSchema"] = profile["saveSchema"]
    data["packs"] = {k:{n:r[n] for n in ("title", "version", "digest")} for k,r in profile["packs"].items()}
    for warning in profile["warnings"]:
        issues.add(None, "warning", "DIGEST_UNCERTAIN", (), warning, "실제 로더가 기록한 지문을 확인하세요.")
    if baseline:
        comparison = data["comparison"] = identity.compare(read_json(baseline), profile)
        if comparison["status"] == "invalid":
            issues.add(None, "error", "PROFILE_INVALID", (), "기준 프로필이 손상됐거나 지원하지 않는 형식입니다.",
                       "같은 도구로 원본 조합에서 프로필을 생성하세요.", source=str(baseline))
    if survey:
        data["survey"] = analyze_survey(read_json(survey, 4 * 1024**2), profile, hashes, c)
    return result
