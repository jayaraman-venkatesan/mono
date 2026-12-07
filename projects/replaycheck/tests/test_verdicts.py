import os
import subprocess
import sys
from decimal import Decimal
from pathlib import Path

from replaycheck import Event, Verdict, append_only, check, dedupe, deliveries, load_log, raising

ROOT = Path(__file__).resolve().parents[1]
LOG = ROOT / "fixtures" / "payments.jsonl"
MISSING_COLUMN = ROOT / "fixtures" / "missing_column.py"
SEED = 1


def events():
    return load_log(LOG)


def test_gold_passes_snapshot_and_duplicate():
    log = events()
    assert check(dedupe, log, "snapshot", SEED) is Verdict.PASS
    assert check(dedupe, log, "duplicate", SEED) is Verdict.PASS


def test_append_only_passes_snapshot_and_fails_on_duplicate():
    log = events()
    assert check(append_only, log, "snapshot", SEED) is Verdict.PASS
    assert check(append_only, log, "duplicate", SEED) is Verdict.FAIL


def test_raising_pipeline_returns_error():
    assert check(raising, events(), "snapshot", SEED) is Verdict.ERROR


def test_missing_column_script_returns_error():
    assert check(MISSING_COLUMN, events(), "snapshot", SEED) is Verdict.ERROR


def test_snapshot_delivers_the_log_once_for_any_seed():
    log = events()
    assert deliveries("snapshot", log, SEED) == (log,)
    assert deliveries("snapshot", log, SEED + 1) == (log,)


def test_duplicate_schedule_is_stable_and_delivers_one_extra_event():
    log = events()
    first = deliveries("duplicate", log, SEED)
    second = deliveries("duplicate", log, SEED)
    assert first == second
    keys = [event.key for batch in first for event in batch]
    assert len(keys) == len(log) + 1
    assert set(keys) == {event.key for event in log}
    assert sum(1 for key in set(keys) if keys.count(key) == 2) == 1


def launch(seed):
    env = os.environ.copy()
    env["PYTHONPATH"] = str(ROOT)
    completed = subprocess.run(
        [sys.executable, "-m", "replaycheck", str(seed)],
        cwd=ROOT,
        env=env,
        check=True,
        capture_output=True,
        text=True,
    )
    return completed.stdout


def test_returned_decimal_columns_pass_or_fail():
    log = events()

    def same_total(batch, table):
        return [Event("total", (("amount", Decimal("10.00")),))]

    def count_batches(batch, table):
        current = Decimal(0) if not table else table[0]["n"]
        return [Event("count", (("n", current + len(batch)),))]

    assert check(same_total, log, "snapshot", SEED) is Verdict.PASS
    assert check(count_batches, log, "duplicate", SEED) is Verdict.FAIL


def test_load_log_keeps_unicode_line_separators_inside_strings(tmp_path):
    path = tmp_path / "events.jsonl"
    path.write_text('{"key": "a", "note": "hello\u2028world\u2029next"}\n', encoding="utf-8")
    loaded = load_log(path)
    assert len(loaded) == 1
    assert loaded[0].key == "a"
    assert loaded[0]["note"] == "hello\u2028world\u2029next"


def test_system_exit_returns_error(tmp_path):
    def stop(batch, table):
        raise SystemExit(1)

    script = tmp_path / "exit_pipeline.py"
    script.write_text(
        "import sys\n\ndef pipeline(batch, table):\n    sys.exit(1)\n",
        encoding="utf-8",
    )
    assert check(stop, events(), "snapshot", SEED) is Verdict.ERROR
    assert check(script, events(), "snapshot", SEED) is Verdict.ERROR


def test_keyboard_interrupt_propagates():
    def stop(batch, table):
        raise KeyboardInterrupt

    try:
        check(stop, events(), "snapshot", SEED)
    except KeyboardInterrupt:
        return
    raise AssertionError("KeyboardInterrupt was swallowed")


def test_same_seed_prints_the_same_verdicts_across_process_launches():
    first = launch(SEED)
    second = launch(SEED)
    print(first, end="")
    print(second, end="")
    assert first == second
    assert "gold snapshot PASS" in first
    assert "gold duplicate PASS" in first
    assert "append-only snapshot PASS" in first
    assert "append-only duplicate FAIL" in first
    assert "raising snapshot ERROR" in first
    assert "missing-column snapshot ERROR" in first
