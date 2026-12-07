# replaycheck

replaycheck checks an incremental pipeline against a keyed event log. Seven schedules deliver that log. They are snapshot, multi-batch in order, late arrival, out-of-order batches, duplicate delivery, crash and retry, and backfill. The expected table is that same pipeline run on the full log in one batch.

The gold pipeline deduplicates by event key. It returns PASS on all seven schedules. An append-only pipeline returns PASS on the snapshot schedule and on the in-order schedule. It returns FAIL when a duplicate delivery or a crash retry sends an event again. A pipeline that raises returns ERROR. A script that reads a missing column returns ERROR. A log whose events do not share one set of columns returns ERROR. NaN matches NaN in the same column.

A declared suite is admitted when gold passes every schedule it declares and each negative control passes snapshot and fails the schedules it declares. The checked-in suite declares all seven schedules for gold. Its append-only control passes snapshot and fails duplicate delivery and crash retry. The other negative controls fail in-order, late, out-of-order, crash retry, and backfill. The check prints rejected when gold fails a declared schedule, or when a negative control passes a schedule it declares it should fail.

A SQL script runs once per batch against one DuckDB file. replaycheck replaces `main.batch` with the current batch before each run. The script reads that table and does not receive a later batch or the whole log. Every table the script stores is part of the result. The gold SQL script keeps one row per event key and returns PASS on all seven schedules. The append-only SQL script returns PASS on snapshot and FAIL on duplicate delivery. The expected tables are that same script run once on the full log. A SQL script that reads a missing column returns ERROR. The same seed repeats the SQL verdicts.

The JetStream adapter publishes the same log to NATS JetStream 2.15.3 and treats the deliveries a durable consumer sees as the schedule. The server runs in a container. One event is left unacknowledged. The server redelivers that event. An unguarded add of the amount returns FAIL on that redelivery. An add that applies each event key once returns PASS. The expected table is still that handler run once on the full log.

The ArrivalBench paper reports silent-failure rates for agent-written pipelines on the authors' tasks (https://arxiv.org/abs/2610.02363). Those rates are not a target for replaycheck.
