import sys

from replaycheck import append_only, check, deliveries, load_log, raising
from replaycheck.check import FIXTURE_LOG, MISSING_COLUMN
from replaycheck.gate import admit, checked_in_suite, render


def report(seed: int) -> str:
    log = load_log(FIXTURE_LOG)
    result = admit(checked_in_suite(log), log, seed)
    keys = [event.key for batch in deliveries("duplicate", log, seed) for event in batch]
    duplicate_key = next(key for key in keys if keys.count(key) == 2)
    rendered = render(result).splitlines()
    lines = [
        rendered[0],
        f"seed={seed}",
        f"duplicate-key={duplicate_key}",
        *rendered[1:],
        f"append-only in-order {check(append_only, log, 'in-order', seed).value}",
        f"raising snapshot {check(raising, log, 'snapshot', seed).value}",
        f"missing-column snapshot {check(MISSING_COLUMN, log, 'snapshot', seed).value}",
    ]
    return "\n".join(lines) + "\n"


def main(argv: list[str]) -> int:
    if len(argv) != 2:
        print("usage: python -m replaycheck SEED", file=sys.stderr)
        return 2
    try:
        seed = int(argv[1])
    except ValueError:
        print("usage: python -m replaycheck SEED", file=sys.stderr)
        return 2
    text = report(seed)
    print(text, end="")
    return 0 if text.startswith("admitted\n") else 1


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
