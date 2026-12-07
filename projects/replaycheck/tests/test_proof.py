from replaycheck import Verdict
from replaycheck.jetstream import server
from replaycheck.proof import delivered, run_proof, stored_ids

FOLD = 60


def judge(actual: int, expected: int) -> Verdict:
    return Verdict.PASS if actual == expected else Verdict.FAIL


def test_orleans_silo_matches_the_jetstream_baseline():
    with server() as running:
        assert running.version == "2.15.3"
        report = run_proof(running.url)
        redelivery_ids = stored_ids(running.url, report.redelivery_stream)
        late_ids = stored_ids(running.url, report.late_stream)
        rebuild_ids = stored_ids(running.url, report.rebuild_stream)
        deliveries = delivered(running.url, report.redelivery_stream, report.redelivery_consumer)

    assert report.server == "2.15.3"
    assert redelivery_ids == ("e1", "e2", "e3")
    assert rebuild_ids == ("e1", "e2", "e3")
    assert late_ids == ("e3", "e1", "e2")
    assert deliveries == 4
    assert report.e2_attempts == (1, 2)
    assert report.unguarded_before == FOLD
    assert report.unguarded_captured == 200
    assert report.unguarded_refunded == 40
    assert report.late_ids == ("e3", "e1", "e2")
    assert report.late_attempts == (1, 1, 1)
    assert report.watermark_captured == 0
    assert report.watermark_refunded == 40
    assert report.whole_versions == (1, 2, 3, 1, 2, 3)
    assert report.whole_versions[2] > report.whole_versions[3]
    assert report.whole_captured == 0
    assert report.whole_refunded == 40
    assert report.guard_captured == 100
    assert report.guard_refunded == 40
    assert report.guard_version == 3
    assert report.guard_rebuild_applied == 0
    assert report.grain_events == 3
    assert report.grain_nets == (FOLD, FOLD, FOLD, FOLD)
    assert report.grain_captured == 100
    assert report.grain_refunded == 40
    assert report.receive_order == ("p1", "o1", "o2")
    assert report.arrival_captured == 0
    assert report.arrival_due == 100
    assert report.arrival_state == "accepted"
    assert report.merge_captured == 100
    assert report.merge_due == 0
    assert report.merge_state == "accepted"

    unguarded = judge(report.unguarded_net, FOLD)
    watermark = judge(report.watermark_net, FOLD)
    whole = judge(report.whole_net, FOLD)
    guard = judge(report.guard_net, FOLD)
    grain = judge(report.grain_net, FOLD)
    arrival = judge(report.arrival_captured, report.merge_captured)
    ordered = judge(report.merge_captured, 100)
    print(f"silo server {report.server}")
    print(f"silo unguarded-add {report.unguarded_before} to {report.unguarded_net} {unguarded.value}")
    print(f"silo watermark {report.watermark_net} {watermark.value}")
    print(f"silo whole-document {report.whole_versions} {report.whole_net} {whole.value}")
    print(f"silo version-guard {report.guard_net} {guard.value}")
    print(f"silo refolding-grain {report.grain_net} events {report.grain_events} {grain.value}")
    print(f"silo arrival captured {report.arrival_captured} due {report.arrival_due} {arrival.value}")
    print(f"silo version-merge captured {report.merge_captured} due {report.merge_due} {ordered.value}")
    assert unguarded is Verdict.FAIL
    assert watermark is Verdict.FAIL
    assert whole is Verdict.FAIL
    assert guard is Verdict.PASS
    assert grain is Verdict.PASS
    assert arrival is Verdict.FAIL
    assert ordered is Verdict.PASS
