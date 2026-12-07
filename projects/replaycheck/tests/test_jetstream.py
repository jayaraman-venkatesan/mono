from pathlib import Path

from replaycheck import Event, Verdict, check_batches, load_log
from replaycheck.jetstream import observe, server

ROOT = Path(__file__).resolve().parents[1]
LOG = ROOT / "fixtures" / "payments.jsonl"
MISSED = "ch_2"


def unguarded_add(batch, table):
    total = 0 if not table else table[0]["amount"]
    for event in batch:
        total += event["amount"]
    return [Event("total", (("amount", total),))]


def id_guarded_add(batch, table):
    raw = "" if not table else table[0]["seen"]
    applied = set(filter(None, raw.split(",")))
    total = 0 if not table else table[0]["amount"]
    for event in batch:
        if event.key in applied:
            continue
        applied.add(event.key)
        total += event["amount"]
    return [Event("total", (("amount", total), ("seen", ",".join(sorted(applied)))))]


def test_observe_rejects_a_key_that_is_not_in_the_log():
    log = load_log(LOG)
    try:
        observe(log, "nats://127.0.0.1:1", "missing")
    except ValueError:
        return
    raise AssertionError("missing key was accepted")


def test_missed_ack_redelivery_fails_an_unguarded_add_and_passes_an_id_guard():
    log = load_log(LOG)
    amounts = sum(event["amount"] for event in log)
    assert unguarded_add(log, ())[0]["amount"] == amounts
    assert id_guarded_add(log, ())[0]["amount"] == amounts
    with server() as running:
        assert running.version == "2.15.3"
        first = observe(log, running.url, MISSED)
        second = observe(log, running.url, MISSED)
    assert first == second
    assert [item.attempt for item in first if item.event.key == MISSED] == [1, 2]
    for event in log:
        if event.key == MISSED:
            continue
        assert [item.attempt for item in first if item.event.key == event.key] == [1]
    assert len(first) == len(log) + 1
    batches = tuple((item.event,) for item in first)
    unguarded = check_batches(unguarded_add, log, batches)
    guarded = check_batches(id_guarded_add, log, batches)
    shown = " ".join(f"{item.event.key}:{item.attempt}" for item in first)
    print(f"jetstream server {running.version}")
    print(f"jetstream deliveries {shown}")
    print(f"jetstream unguarded-add {unguarded.value}")
    print(f"jetstream id-guarded {guarded.value}")
    assert unguarded is Verdict.FAIL
    assert guarded is Verdict.PASS
