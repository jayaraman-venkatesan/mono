import os
import subprocess
import sys
from pathlib import Path

from replaycheck import Event, Verdict, append_only, check, dedupe, deliveries, load_log
from replaycheck.pipelines import drop_late, last_batch, reject_early_batch

ROOT = Path(__file__).resolve().parents[1]
LOG_PATH = ROOT / "fixtures" / "payments.jsonl"
SEED = 1
SCHEDULES = (
    "snapshot",
    "in-order",
    "late",
    "out-of-order",
    "duplicate",
    "crash-retry",
    "backfill",
)


def log():
    return load_log(LOG_PATH)


def keys(batches):
    return [event.key for batch in batches for event in batch]


def order_of(events):
    return {event.key: index for index, event in enumerate(events)}


def test_gold_passes_all_seven_schedules():
    events = log()
    for schedule in SCHEDULES:
        assert check(dedupe, events, schedule, SEED) is Verdict.PASS


def test_append_only_passes_controls_and_fails_redelivery():
    events = log()
    assert check(append_only, events, "snapshot", SEED) is Verdict.PASS
    assert check(append_only, events, "in-order", SEED) is Verdict.PASS
    assert check(append_only, events, "duplicate", SEED) is Verdict.FAIL
    assert check(append_only, events, "crash-retry", SEED) is Verdict.FAIL


def test_each_new_schedule_has_a_negative_control():
    events = log()
    assert check(last_batch, events, "in-order", SEED) is Verdict.FAIL
    assert check(drop_late(events), events, "late", SEED) is Verdict.FAIL
    assert check(reject_early_batch(events), events, "out-of-order", SEED) is Verdict.FAIL
    assert check(append_only, events, "crash-retry", SEED) is Verdict.FAIL
    assert check(append_only, events, "backfill", SEED) is Verdict.FAIL


def test_in_order_splits_the_log_without_repeating():
    events = log()
    batches = deliveries("in-order", events, SEED)
    assert batches == deliveries("in-order", events, SEED)
    assert len(batches) >= 2
    assert keys(batches) == [event.key for event in events]


def test_late_delivers_each_event_once_after_a_later_event():
    events = log()
    batches = deliveries("late", events, SEED)
    assert batches == deliveries("late", events, SEED)
    delivered = keys(batches)
    order = order_of(events)
    assert sorted(delivered) == sorted(order)
    ranks = [order[key] for key in delivered]
    assert any(ranks[index] < ranks[index - 1] for index in range(1, len(ranks)))


def test_out_of_order_delivers_a_later_batch_first():
    events = log()
    batches = deliveries("out-of-order", events, SEED)
    assert batches == deliveries("out-of-order", events, SEED)
    assert len(batches) >= 2
    delivered = keys(batches)
    order = order_of(events)
    assert sorted(delivered) == sorted(order)
    assert order[batches[0][0].key] > order[batches[1][0].key]


def test_crash_retry_replays_one_earlier_batch():
    events = log()
    batches = deliveries("crash-retry", events, SEED)
    assert batches == deliveries("crash-retry", events, SEED)
    earlier = [event.key for batch in batches[:-1] for event in batch]
    assert earlier == [event.key for event in events]
    replay = [event.key for event in batches[-1]]
    assert replay in [[event.key for event in batch] for batch in batches[:-1]]


def test_backfill_replays_a_shorter_prefix():
    events = log()
    batches = deliveries("backfill", events, SEED)
    assert batches == deliveries("backfill", events, SEED)
    assert [event.key for event in batches[0]] == [event.key for event in events]
    prefix = [event.key for event in batches[-1]]
    assert prefix == [event.key for event in events[: len(prefix)]]
    assert 0 < len(prefix) < len(events)


def test_schema_evolution_is_error_not_fail():
    events = log()
    changed = Event("ch_new", events[0].values + (("currency", "usd"),))
    added = check(dedupe, events + (changed,), "snapshot", SEED)
    assert added is Verdict.ERROR
    typed_values = tuple(
        (name, "50") if name == "amount" else (name, value) for name, value in events[0].values
    )
    typed = check(dedupe, events + (Event("ch_typed", typed_values),), "snapshot", SEED)
    assert typed is Verdict.ERROR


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


def test_same_seed_prints_the_same_hazard_verdicts_across_processes():
    first = launch(SEED)
    second = launch(SEED)
    print(first, end="")
    print(second, end="")
    assert first == second
    for schedule in SCHEDULES:
        assert f"gold {schedule} PASS" in first
    assert "append-only snapshot PASS" in first
    assert "append-only in-order PASS" in first
    assert "append-only duplicate FAIL" in first
    assert "append-only crash-retry FAIL" in first
    for schedule in ("in-order", "late", "out-of-order", "crash-retry", "backfill"):
        assert f"negative {schedule} FAIL" in first
