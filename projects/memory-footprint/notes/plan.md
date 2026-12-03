# Research plan

Goal: show, with measurements, how much memory Marten 9.51.0 and the main Kafka clients spend beyond what their work needs, cut it in forks, and prove each cut to the standard in [the project README](../README.md).

Done means: each hypothesis below has a verdict of VERIFIED, NOT VERIFIED or INCONCLUSIVE, backed by a file in `results/`, and every VERIFIED cut has an upstream issue or PR.

## What is known now

All three surveys were read-only. Nothing has been measured yet.

| Survey | Finding | Label |
|---|---|---|
| [Literature](literature/README.md) | 45 papers, 24 from 2018 to 2026, each confirmed against Crossref, DataCite or the publisher. Six were rechecked by hand. | checked |
| [Marten](marten.md) | Marten 9.51.0 is tag v9.51.0, commit 7045d09, published 2026-10-19. It reaches Npgsql 9.0.4 through Weasel.Postgresql 9.46.0. | checked |
| [Marten](marten.md) | Every jsonb value (event bodies, headers, documents) is bound as an exact-size `byte[]` copy, and each event body gets a new `Utf8JsonWriter`. Upstream pooled this for binary data only, in 10.0. | checked in code, savings inferred |
| [Marten](marten.md) | The repository's `MartenBenchmarks` project calls `SaveChanges()`, which 9.x removed, so the fork needs a new harness. | checked |
| [Kafka](kafka/README.md) | librdkafka 2.16.0 sits under the .NET, Python, Go, Rust and Confluent JS clients, so one C fix reaches five languages. | checked |
| [Kafka](kafka/README.md) | The KafkaJS-compatible API of the Confluent JS client sets `fetch.message.max.bytes` to 10 MiB, ten times librdkafka's default. | checked |

## Phases

Each phase ends in a check. The next phase starts only after it passes.

| Phase | Work | Check |
|---|---|---|
| 0 | Replace the assumed workload in [marten.md](marten.md) with numbers from the Orleans platform: events per command, event size, stream length at load, projection count, whether commands call `FetchForWriting`, whether the app uses Marten.Newtonsoft. | The hypothesis ranking is recomputed from real numbers. |
| 1 | Marten harness in `harness/marten/`: BenchmarkDotNet with `MemoryDiagnoser` against PostgreSQL in Docker, plus a soak workload that records GC heap, working set and LOH allocations. It runs against a package version or a fork commit, chosen by a parameter. | Two runs of upstream 9.51.0 agree within the stated noise floor. The SQL and parameter-byte recorder shows identical output for 9.51.0 against itself. |
| 2 | Baseline: record allocated bytes per operation for append, fetch-for-writing, document upsert and projection rebuild at 9.51.0. | Each number has its run count, spread and the top allocation sites from a trace. |
| 3 | Fork Marten. One branch per hypothesis, starting with H1 (pooled jsonb buffers) and H2 (sync row reads). | Upstream tests pass, the output recorder shows identical SQL and bytes, and the harness shows a cut larger than the spread. |
| 4 | Formal check for H1. A small TLA+ or P model of the pooled-buffer lifetime (rent, bind, execute, retry, dispose, return) checks that no buffer returns to the pool while a batch can still use it. Upstream hit this bug twice. | The model checker finds no violation, and finds the known bug when the guard is removed. |
| 5 | librdkafka harness in `harness/kafka/`: a producer and consumer against a local broker, recording RSS, heaptrack native heap and .NET GC heap separately, at 1, 10 and 100 partitions. | Two baseline runs agree within the noise floor. |
| 6 | Test the Kafka hypotheses in the order [the Kafka survey](kafka/README.md) gives, starting with the config-only ones, which need no fork. | Same proof standard as phase 3. |

## Status

| Phase | State |
|---|---|
| 0 | Open. Waiting on the platform's workload numbers. |
| 1 | Done. The harness is in [harness/marten](../harness/marten/). A source build of unmodified v9.51.0 matches the package on all 17 benchmarks and records identical wire traffic ([results](../results/marten-9.51.0-baseline.md)). |
| 2 | Allocations recorded. Allocation traces that name the allocating code are still to do. |
| 3 to 6 | Not started. |

## Where formal methods fit

"Optimized to the core" has no specification, so it cannot be proved. Formal methods check that a memory cut keeps behavior: append concurrency, async daemon progress, and buffer lifetime. [Section (e) of the Marten survey](marten.md#e-where-formal-methods-fit-and-where-they-do-not) lists each property and tool. Memory claims stay measured claims, with a run count, a spread and a named allocation site.

## Open decisions for the owner

- The workload numbers in phase 0. Only the platform's owner has them.
- Whether forks are public GitHub forks from the start, or private until a result is ready to send upstream.
