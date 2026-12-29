"""Print a pack inventory from a copy. The only writable target is a new JSON report."""
import sys

if __name__ == "__main__":
    sys.dont_write_bytecode = True

import argparse
from pathlib import Path
from modkit.cli import save_new
from modkit.exports import encode
from modkit.slot_report import inspect, summary


def main(argv=None):
    parser = argparse.ArgumentParser(description="지정한 .sav 복사본의 팩 목록을 읽습니다.")
    parser.add_argument("slot", type=Path, help="검사용 .sav 복사본")
    parser.add_argument("--against", type=Path, help="ModKit 프로필 JSON 또는 두 번째 .sav 복사본")
    parser.add_argument("--json", type=Path, help="새 목록 JSON 경로")
    args = parser.parse_args(argv)
    try:
        result = inspect(args.slot, args.against)
        print(summary(result))
        if args.json:
            save_new(args.json, encode(result))
        status = result.get("comparison", {}).get("status")
        return {"different": 3, "uncertain": 4}.get(status, 0)
    except (ValueError, OSError, OverflowError) as error:
        print(f"확인 중단 / {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
