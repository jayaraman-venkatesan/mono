# replaycheck

Run the fixture check from this directory.

```sh
mise run check
```

The command runs pytest on `fixtures/payments.jsonl` and admits the checked-in suite. The gold pipeline returns PASS for all seven schedules. The append-only pipeline returns PASS for the snapshot schedule and the in-order schedule, and FAIL for duplicate delivery and crash retry. Each hazard schedule also has its own negative control, which passes snapshot and returns FAIL on the schedule it declares. A pipeline that raises returns ERROR. A script that reads a missing column returns ERROR. A log whose column set changes returns ERROR. A second process with the same seed prints the same verdicts. A suite whose gold fails a declared schedule, or whose negative control passes a schedule it declares it should fail, prints rejected.

The check also runs `fixtures/sql/incremental.sql` and `fixtures/sql/append_only.sql` on a DuckDB file. Each script runs once per batch. `main.batch` holds only the current batch. Every table the script stores is part of the result. The gold SQL script returns PASS for all seven schedules. The append-only SQL script returns PASS for snapshot and FAIL for duplicate delivery. A SQL script that reads a missing column returns ERROR. A second process with the same seed prints the same SQL verdicts.

The check also publishes `fixtures/payments.jsonl` to NATS JetStream 2.15.3. It starts that server in a container. A durable consumer's deliveries are the schedule. One event is left unacknowledged, and the server redelivers it. An unguarded add of the amount returns FAIL. An add that applies each event key once returns PASS.

The expected table is the pipeline run once on the full log. PASS means the scheduled deliveries produced that table. FAIL means the tables differ. ERROR means the pipeline raised, or the log changed columns. NaN matches NaN in the same column.

The check also starts NATS JetStream 2.15.3 and PostgreSQL, then runs an Orleans silo. The silo hosts a projection that consumes JetStream and a grain that refolds its Marten stream when a delivery wakes it. An unguarded add goes from 60 to 160 and returns FAIL. A high-water-mark handler drops a late event and ends at -40, and returns FAIL. A whole-document row moves from version 3 back to version 1 during an overlapping rebuild and ends at -40, and returns FAIL. A version guard holds 60 through that rebuild and returns PASS. The refolding grain stays at 60 and returns PASS. A payment that arrives before its order ends at captured 0 and due 100. The same subjects applied in version order end at captured 100 and due 0.

The ArrivalBench paper reports silent-failure rates for agent-written pipelines on the authors' tasks (https://arxiv.org/abs/2610.02363). Those rates are not a target for replaycheck.
