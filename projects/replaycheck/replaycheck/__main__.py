import sys

from replaycheck import append_only, check, deliveries, load_log, raising
from replaycheck.check import FIXTURE_LOG, MISSING_COLUMN
from replaycheck.gate import Admission, admit, checked_in_suite
from replaycheck.sql import checked_in_sql


def report(seed: int) -> tuple[str, Admission]:
    log = load_log(FIXTURE_LOG)
    result = admit(checked_in_suite(log), log, seed)
    sql_result = checked_in_sql(log, seed)
    keys = [event.key for batch in deliveries("duplicate", log, seed) for event in batch]
    duplicate_key = next(key for key in keys if keys.count(key) == 2)
    admitted = result.admission is Admission.ADMITTED and sql_result.admission is Admission.ADMITTED
    lines = [
        "admitted" if admitted else "rejected",
        f"seed={seed}",
        f"duplicate-key={duplicate_key}",
    ]
    lines.extend(
        f"{name} {schedule} {verdict.value}" for name, schedule, verdict in result.cases
    )
    lines.append(f"append-only in-order {check(append_only, log, 'in-order', seed).value}")
    lines.append(f"raising snapshot {check(raising, log, 'snapshot', seed).value}")
    lines.append(f"missing-column snapshot {check(MISSING_COLUMN, log, 'snapshot', seed).value}")
    lines.extend(
        f"{name} {schedule} {verdict.value}" for name, schedule, verdict in sql_result.cases
    )
    return "\n".join(lines) + "\n", Admission.ADMITTED if admitted else Admission.REJECTED


def main(argv: list[str]) -> int:
    if len(argv) != 2:
        print("usage: python -m replaycheck SEED", file=sys.stderr)
        return 2
    try:
        seed = int(argv[1])
    except ValueError:
        print("usage: python -m replaycheck SEED", file=sys.stderr)
        return 2
    text, admission = report(seed)
    print(text, end="")
    return 0 if admission is Admission.ADMITTED else 1


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
