from decimal import Decimal
from pathlib import Path

from replaycheck import Event, Verdict, check, load_log

LOG = Path(__file__).resolve().parents[1] / "fixtures" / "payments.jsonl"
SEED = 1


def log():
    return load_log(LOG)


def test_fresh_nan_snapshot_passes():
    events = log()

    def fresh_float(batch, table):
        return [Event("total", (("amount", float("nan")),))]

    def fresh_decimal(batch, table):
        return [Event("total", (("amount", Decimal("NaN")),))]

    def signed_float(batch, table):
        return [Event("total", (("amount", float("-nan")),))]

    assert check(fresh_float, events, "snapshot", SEED) is Verdict.PASS
    assert check(fresh_decimal, events, "snapshot", SEED) is Verdict.PASS
    assert check(signed_float, events, "snapshot", SEED) is Verdict.PASS


def test_nan_does_not_match_a_number():
    state = {"n": 0}

    def flip(batch, table):
        state["n"] += 1
        amount = float("nan") if state["n"] == 1 else 1.0
        return [Event("total", (("amount", amount),))]

    assert check(flip, log(), "snapshot", SEED) is Verdict.FAIL


def test_decimal_nan_sign_does_not_reorder_equal_rows():
    state = {"n": 0}

    def pipeline(batch, table):
        state["n"] += 1
        nan = Decimal("NaN") if state["n"] == 1 else Decimal("-NaN")
        return [
            Event("k", (("amount", nan),)),
            Event("k", (("amount", Decimal("1")),)),
        ]

    assert check(pipeline, log(), "snapshot", SEED) is Verdict.PASS
