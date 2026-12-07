import sys

from replaycheck import append_only, check, dedupe, deliveries, load_log, raising
from replaycheck.check import FIXTURE_LOG, MISSING_COLUMN
from replaycheck.pipelines import drop_late, last_batch, reject_early_batch

SCHEDULES = (
    "snapshot",
    "in-order",
    "late",
    "out-of-order",
    "duplicate",
    "crash-retry",
    "backfill",
)


def report(seed: int) -> str:
    log = load_log(FIXTURE_LOG)
    keys = [event.key for batch in deliveries("duplicate", log, seed) for event in batch]
    duplicate_key = next(key for key in keys if keys.count(key) == 2)
    lines = [f"seed={seed}", f"duplicate-key={duplicate_key}"]
    cases = [("gold", schedule, dedupe) for schedule in SCHEDULES]
    cases.extend(
        (
            ("append-only", "snapshot", append_only),
            ("append-only", "in-order", append_only),
            ("append-only", "duplicate", append_only),
            ("append-only", "crash-retry", append_only),
            ("negative", "in-order", last_batch),
            ("negative", "late", drop_late(log)),
            ("negative", "out-of-order", reject_early_batch(log)),
            ("negative", "crash-retry", append_only),
            ("negative", "backfill", append_only),
            ("raising", "snapshot", raising),
            ("missing-column", "snapshot", MISSING_COLUMN),
        )
    )
    for name, schedule, pipeline in cases:
        lines.append(f"{name} {schedule} {check(pipeline, log, schedule, seed).value}")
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
    print(report(seed), end="")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
