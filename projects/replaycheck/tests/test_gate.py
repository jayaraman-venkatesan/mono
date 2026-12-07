import os
import subprocess
import sys
from pathlib import Path

from replaycheck import (
    Admission,
    Control,
    Event,
    Suite,
    Verdict,
    admit,
    append_only,
    checked_in_suite,
    dedupe,
    load_log,
    render,
)

ROOT = Path(__file__).resolve().parents[1]
LOG = ROOT / "fixtures" / "payments.jsonl"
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


def events():
    return load_log(LOG)


def test_checked_in_suite_is_admitted():
    log = events()
    result = admit(checked_in_suite(log), log, SEED)
    text = render(result)
    assert result.admission is Admission.ADMITTED
    assert text.startswith("admitted\n")
    for schedule in SCHEDULES:
        assert f"gold {schedule} PASS\n" in text
    assert "append-only snapshot PASS\n" in text
    assert "append-only duplicate FAIL\n" in text
    assert "append-only crash-retry FAIL\n" in text
    for schedule in ("in-order", "late", "out-of-order", "crash-retry", "backfill"):
        assert f"negative {schedule} FAIL\n" in text


def test_gold_that_fails_a_declared_schedule_is_rejected():
    log = events()
    suite = Suite(append_only, ("snapshot", "duplicate"), ())
    result = admit(suite, log, SEED)
    text = render(result)
    assert result.admission is Admission.REJECTED
    assert text.splitlines()[0] == "rejected"
    assert ("gold", "snapshot", Verdict.PASS) in result.cases
    assert ("gold", "duplicate", Verdict.FAIL) in result.cases


def test_gold_that_fails_snapshot_is_rejected():
    state = {"n": 0}

    def changing(batch, table):
        state["n"] += 1
        return [Event("tick", (("n", state["n"]),))]

    result = admit(Suite(changing, ("snapshot",), ()), events(), SEED)
    assert result.admission is Admission.REJECTED
    assert result.cases == (("gold", "snapshot", Verdict.FAIL),)
    assert render(result).splitlines()[0] == "rejected"


def test_control_that_passes_a_declared_failure_is_rejected():
    log = events()
    suite = Suite(dedupe, ("duplicate",), (Control("append-only", dedupe, ("duplicate",)),))
    result = admit(suite, log, SEED)
    text = render(result)
    assert result.admission is Admission.REJECTED
    assert text.splitlines()[0] == "rejected"
    assert ("append-only", "snapshot", Verdict.PASS) in result.cases
    assert ("append-only", "duplicate", Verdict.PASS) in result.cases


def test_control_error_is_not_a_declared_failure():
    def boom(batch, table):
        if table:
            raise RuntimeError("retry")
        return list(batch)

    result = admit(
        Suite(dedupe, ("snapshot",), (Control("retry", boom, ("duplicate",)),)),
        events(),
        SEED,
    )
    assert result.admission is Admission.REJECTED
    assert ("retry", "snapshot", Verdict.PASS) in result.cases
    assert ("retry", "duplicate", Verdict.ERROR) in result.cases
    assert render(result).splitlines()[0] == "rejected"


def test_unknown_schedule_is_rejected_at_declaration():
    try:
        Suite(dedupe, ("missing",), ())
    except ValueError:
        return
    raise AssertionError("unknown schedule was declared")


def test_snapshot_cannot_be_declared_as_a_failure():
    try:
        Control("append-only", append_only, ("snapshot",))
    except ValueError:
        return
    raise AssertionError("snapshot was declared as a failure")


def test_duplicate_schedule_is_rejected_at_declaration():
    try:
        Suite(dedupe, ("snapshot", "snapshot"), ())
    except ValueError:
        return
    raise AssertionError("duplicate schedule was declared")


def test_gold_needs_a_declared_schedule():
    try:
        Suite(dedupe, (), ())
    except ValueError:
        return
    raise AssertionError("gold was declared with no schedule")


def test_cli_admits_the_checked_in_suite_and_prints_verdicts():
    env = os.environ.copy()
    env["PYTHONPATH"] = str(ROOT)
    completed = subprocess.run(
        [sys.executable, "-m", "replaycheck", str(SEED)],
        cwd=ROOT,
        env=env,
        check=True,
        capture_output=True,
        text=True,
    )
    text = completed.stdout
    assert text.startswith("admitted\n")
    for schedule in SCHEDULES:
        assert f"gold {schedule} PASS\n" in text
    assert "append-only snapshot PASS\n" in text
    assert "append-only duplicate FAIL\n" in text
    assert "append-only crash-retry FAIL\n" in text
    assert "raising snapshot ERROR\n" in text
    assert "missing-column snapshot ERROR\n" in text
