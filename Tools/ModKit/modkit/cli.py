"""Command-line entry points. Checks never write into the game or the input folder on their own."""
from __future__ import annotations

import argparse
import sys
from pathlib import Path

from . import __version__
from .analysis import inspect, power_probe, read_json
from .diagnostics import clipped
from .exports import check_destination, encode, runtime_zip, snapshot, validate_snapshot
from .identity import compare

STATUS = {"same":"팩 조합 일치 추정", "different":"팩 조합 변경", "uncertain":"판정 보류", "invalid":"프로필 오류"}


def check_output(path, extension, sources=()):
    path = Path(path)
    check_destination(path, sources)
    if path.suffix.lower() != extension:
        raise ValueError(f"새 {extension} 파일 이름을 지정하세요. 게임 파일은 출력으로 사용할 수 없습니다.")
    if path.exists() or path.is_symlink():
        raise ValueError(f"기존 파일을 보호합니다. 다른 출력 이름을 지정하세요. {path}")


def save_new(path, content, extension=".json"):
    path = Path(path)
    check_output(path, extension)
    try:
        with path.open("xb") as f:
            f.write(content)
    except FileExistsError as exc:
        raise ValueError(f"기존 파일을 보호합니다. 다른 출력 이름을 지정하세요. {path}") from exc
    print(f"작성  {clipped(str(path))}")


def _print_diff(delta):
    print(f"\n{STATUS[delta['status']]} / 실제 저장 슬롯은 읽지 않습니다.")
    for change in delta["changes"]:
        print(clipped("  ".join(str(change.get(k, "")) for k in ("code", "pack", "path", "message"))))
    for message in delta["warnings"]:
        print(clipped(message))


def _summary(result):
    data = result.report
    counts = data["counts"]
    print(f"판독한 팩 {len(data['sources'])}  정의 {sum(data.get('definitions', {}).values())}  "
          f"PNG {data['images']['files']}  |  오류 {counts['error']}  경고 {counts['warning']}  정보 {counts['info']}")
    for issue in data["issues"]:
        loc = issue["file"]
        if issue["line"]:
            loc += f"({issue['line']},{issue['column']})"
        print(f"\n[{issue['severity']}/{issue['code']}] {loc}  {issue['path']}  {issue['key']}")
        print(f"  {issue['message']}\n  {issue['hint']}")
    if sum(counts.values()) > len(data["issues"]):
        print("진단 일부만 표시했습니다. 먼저 앞쪽 문제를 고치세요.")
    if "progression" in data:
        flow = data["progression"]
        print(f"\n기본 포함 연구 경로 {len(flow['researchOrder'])}  연구 슬롯 {sum(data['researchSlots'].values())}/120"
              f"  미도달 {len(flow['blocked'])}  초기 지급 의존 {len(flow['starterOnly'])}  예상 저장 형식 {data['saveSchema']}")
        if flow["unavailable"]:
            print("채취 제외  " + ", ".join(flow["unavailable"]))
        if "survey" in data:
            print(f"지형 표본 {len(data['survey'])}  자원 누락 {sum(bool(x['missing']) for x in data['survey'])}"
                  f"  배치 제약 {sum(bool(x['placementBlocked']) for x in data['survey'])}"
                  f"  진행 제약 {sum(bool(x['limited']) for x in data['survey'])}")
    if "comparison" in data:
        _print_diff(data["comparison"])


def _check(args):
    sources = bool(args.inputs or args.mods)
    if args.base_only == sources:
        raise ValueError("검사할 팩을 지정하세요. 기본 조합은 --base-only 단독으로 선택합니다.")
    if args.survey and args.without:
        raise ValueError("수동 자원 제외와 실제 표본 대조는 나누어 실행하세요.")
    if args.pack_id and not args.zip:
        raise ValueError("--pack-id는 --zip과 함께 사용하세요.")
    paths = [*args.inputs, *args.mods]
    outputs = set()
    if args.snapshot:
        if args.base_only:
            raise ValueError("보관할 외부 팩을 선택하세요.")
        validate_snapshot(args.snapshot, paths)
        outputs.add(str(args.snapshot.resolve()).casefold())
    for path, extension in [(args.html,".html"),(args.json,".json"),(args.profile,".json"),(args.zip,".zip")]:
        if path:
            check_output(path, extension, paths)
            key = str(path.resolve()).casefold()
            if key in outputs:
                raise ValueError("출력 파일마다 다른 이름을 지정하세요.")
            outputs.add(key)
    result = inspect(args.inputs, args.mods, config=args.config, unavailable=args.without,
                     baseline=args.against, survey=args.survey)
    _summary(result)
    status = result.status(args.strict)
    if status != 1 and args.zip:
        packs = result.issues.packs
        chosen = args.pack_id or (next(iter(packs)) if len(packs) == 1 else None)
        if chosen not in packs:
            raise ValueError("ZIP을 만들 활성 팩을 --pack-id로 한 개 지정하세요.")
        archive = runtime_zip(packs[chosen])
    if args.json:
        save_new(args.json, encode(result.report))
    if args.html:
        from .report import render
        save_new(args.html, render(result).encode("utf-8"), ".html")
    if status != 1 and args.profile:
        save_new(args.profile, encode(result.profile))
    if status != 1 and args.zip:
        save_new(args.zip, archive, ".zip")
        print("ZIP에는 선택한 팩의 manifest.json과 참조 PNG만 들어갑니다. 의존 팩과 설명서는 별도입니다.")
    if status != 1 and args.snapshot:
        count = snapshot(args.snapshot, result, sources=paths, config=args.config)
        print(f"조합 보관 후 재검사 완료 / 실행 파일 {count}개 / {clipped(str(args.snapshot))}")
    if status == 1:
        print("진단 결과를 확인하세요. 프로필, ZIP과 조합 보관본 생성을 생략했습니다.")
    return status


def main(argv=None):
    for stream in (sys.stdout, sys.stderr):
        if hasattr(stream, "reconfigure"):
            stream.reconfigure(errors="backslashreplace")
    cli = argparse.ArgumentParser(prog="ModKit", description="Planet Miner 형식 1 / 오프라인 팩 검사")
    cli.add_argument("--version",action="version",version=f"Planet Miner ModKit {__version__}")
    commands = cli.add_subparsers(dest="command", required=True)
    check = commands.add_parser("check", help="선택한 폴더와 ZIP을 하나의 조합으로 검사")
    check.add_argument("inputs", type=Path, nargs="*", metavar="PACK", help="팩 폴더, manifest.json 또는 배포 ZIP")
    check.add_argument("--mods", type=Path, action="append", default=[], help="각 하위 폴더를 모두 활성화할 부모 폴더")
    check.add_argument("--base-only", action="store_true", help="외부 팩이 없는 조합")
    check.add_argument("--config", type=Path, help="기본 Config JSON 폴더")
    check.add_argument("--without", action="append", default=[], metavar="KEY", help="직접 채취할 수 없는 광맥 또는 샘 키. 반복 가능")
    check.add_argument("--survey", type=Path, help="동일한 팩 조합의 실제 생성 표본 JSON")
    check.add_argument("--strict", action="store_true", help="경고가 있으면 검사 실패")
    check.add_argument("--html", type=Path, help="독립형 브라우저 보고서")
    check.add_argument("--json", type=Path, help="검사 결과 JSON")
    check.add_argument("--profile", type=Path, help="조합의 지문과 필드 정보 JSON")
    check.add_argument("--against", type=Path, help="기준 프로필 JSON과 비교")
    check.add_argument("--zip", type=Path, help="검증한 단일 팩의 실행 데이터 ZIP 작성")
    check.add_argument("--snapshot", type=Path, help="조합 전체의 실행 데이터와 프로필을 보관할 새 폴더")
    check.add_argument("--pack-id", help="여러 팩을 검사할 때 ZIP에 넣을 한 팩의 ID")
    diff = commands.add_parser("diff", help="이전 조합 프로필과 새 프로필 비교")
    diff.add_argument("before", type=Path)
    diff.add_argument("after", type=Path)
    diff.add_argument("--json", type=Path, help="차이 JSON")
    power = commands.add_parser("power", help="발전 조합의 전력 하한을 틱 간격별로 비교")
    power.add_argument("supply", type=float, help="첫 무연료 발전기의 정격")
    power.add_argument("loads", type=float, nargs="+")
    power.add_argument("--generator", type=float, action="append", default=[], help="추가 무연료 발전기의 정격. 반복 가능")
    power.add_argument("--fuel-generator", type=float, action="append", default=[], help="충분한 연료가 있는 발전기의 정격. 반복 가능")
    power.add_argument("--ratio", type=float, required=True, help="powerAtLeast 비율")
    power.add_argument("--tick", type=float, action="append", help="초 단위 틱 간격. 반복 가능")
    power.add_argument("--json", type=Path, help="계산 결과 JSON")
    args = cli.parse_args(argv)
    try:
        if args.command == "check":
            return _check(args)
        if args.command == "diff":
            result = compare(read_json(args.before), read_json(args.after))
            _print_diff(result)
            code = {"same":0, "invalid":2}.get(result["status"], 3)
        else:
            result = power_probe(args.supply, args.loads, args.ratio, args.tick or (0.1, 0.0625, 0.05),
                                 generators=args.generator, fuel_generators=args.fuel_generator)
            print(f"명목 공급률 {result['nominal']:.8%} / 무연료 {len(result['generators'])}대 / "
                  f"연료 발전기 {len(result['fuelGenerators'])}대 / 충전과 연료 부족 제외")
            for r in result["rows"]:
                print(f"{r['seconds']:g}초 (적용 {r['effectiveSeconds']:g}초)   공급 {r['ratio']:.10f} / "
                      f"착수 {r['startRatio']:.10f} / 하한 {r['threshold']:.10f}   "
                      + ("하한 충족" if r["eligible"] else "대기"))
            if result["sensitive"]:
                print("틱 간격에 따라 판정이 달라집니다. 동시 수요를 줄이거나 전력 공급 여유를 두세요.")
            code = 0
        if args.json:
            save_new(args.json, encode(result))
        return code
    except (OSError, ValueError, RecursionError, KeyError, TypeError, OverflowError) as exc:
        print("입출력 또는 설정 오류 / " + clipped(str(exc)), file=sys.stderr)
        return 2
