# Memory footprint research

Goal: find where widely used libraries hold or allocate more memory than their work needs, cut it in a fork, and prove each cut with a measurement that anyone can rerun.

Evidence labels match the rest of the repository: **measured** was run, **checked** was read in code or docs, **inferred** is reasoning, **unproven** needs a run.

## Targets

| Order | Library | Why |
|---|---|---|
| 1 | Marten over Npgsql (.NET) | The owner's Orleans event store runs every database call through it. |
| 2 | librdkafka and confluent-kafka-dotnet | The .NET Kafka client wraps librdkafka, so a fix in C reaches the .NET, Python, Go and JS clients too. |
| 3 | Other Kafka clients | Picked from [the Kafka survey](notes/kafka/README.md). |

## What "optimized" can mean here

"Optimized to the core" has no formal specification, so no proof can show it. Two things can be shown instead:

- **Measured.** A library allocates N bytes per operation and holds M bytes at steady state under a fixed workload. A fork allocates or holds less, outside the noise.
- **Checked.** A change keeps behavior. Differential tests compare the SQL text, parameter bytes and results of the upstream pin and the fork on a corpus of inputs. Where a change touches a protocol (Marten's append concurrency, async daemon progress, pooled-buffer lifetime), a model checker such as TLA+ or P checks the protocol's safety properties.

Formal methods guard correctness here. Measurements carry the claims about memory.

## Proof standard

A claim enters `results/` only when all of these hold:

1. **Same harness, two pins.** The harness runs the upstream release and the fork commit, both named by SHA. Nothing else changes between the runs.
2. **Allocation per operation.** BenchmarkDotNet's `MemoryDiagnoser` (or the language's equivalent) reports allocated bytes per operation. This number is close to deterministic on .NET, so a drop is easy to separate from noise.
3. **Retained and peak memory.** A fixed workload runs to steady state. The record keeps the GC heap after a full collection, peak working set, and native memory where the library uses it (librdkafka).
4. **Spread.** At least 5 process launches per side. The record keeps the median, the spread, and the run count. A cut smaller than the spread is not a result.
5. **Limiter.** A profile taken during the run names the allocation site that the fix removes, and shows it gone in the fork.
6. **Behavior unchanged.** The upstream test suite passes on the fork, and an output check compares SQL, wire bytes or serialized payloads between the two pins.
7. **Upstream.** Each result links the upstream issue or PR, or says why it was not sent.

## Layout

```text
notes/      the plan and the surveys: literature, Marten, Kafka
harness/    benchmark and workload code, one folder per target
results/    one file per claim, with the raw output it was read from
```

Forks live outside this repository, because upstream PRs need a GitHub fork. This folder holds the harness, the patch series pinned by SHA, and the evidence.

## Status

See [the research plan](notes/plan.md).
