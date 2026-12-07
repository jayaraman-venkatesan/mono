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
