# replaycheck

Run the fixture check from this directory.

```sh
mise run check
```

The command runs pytest on `fixtures/payments.jsonl`. The gold pipeline returns PASS for all seven schedules. The append-only pipeline returns PASS for the snapshot schedule and the in-order schedule, and FAIL for duplicate delivery and crash retry. Each hazard schedule also has its own negative control, which returns FAIL. A pipeline that raises returns ERROR. A script that reads a missing column returns ERROR. A log whose column set changes returns ERROR. A second process with the same seed prints the same verdicts.

The expected table is the pipeline run once on the full log. PASS means the scheduled deliveries produced that table. FAIL means the tables differ. ERROR means the pipeline raised, or the log changed columns.

The ArrivalBench paper reports silent-failure rates for agent-written pipelines on the authors' tasks (https://arxiv.org/abs/2610.02363). Those rates are not a target for replaycheck.
