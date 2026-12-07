# replaycheck

replaycheck checks an incremental pipeline against a keyed event log. A schedule delivers the log once, or delivers it again with one seeded duplicate. The expected table is that same pipeline run on the full log in one batch.

The gold pipeline deduplicates by event key. It returns PASS on the snapshot schedule and on the duplicate schedule. An append-only pipeline returns PASS on the snapshot schedule and FAIL when the duplicate schedule delivers an event twice. A pipeline that raises returns ERROR. A script that reads a column the log does not contain returns ERROR.

The ArrivalBench paper reports silent-failure rates for agent-written pipelines on the authors' tasks (https://arxiv.org/abs/2610.02363). Those rates are not a target for replaycheck.
