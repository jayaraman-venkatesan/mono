# Marten memory harness

This harness measures how much memory Marten allocates and holds for an event-sourced Orleans workload. It runs the NuGet package Marten 9.51.0 (over Npgsql 9.0.4) or a local Marten checkout, so a fork can be measured against the same code. It is phase 1 of [the research plan](../../notes/plan.md).

You need the .NET 10 SDK, Docker and Python 3.11 or later. Run every command from this folder.

## Run the harness

Start PostgreSQL. The script is idempotent and leaves the container running.

```sh
./db.sh start
```

Run the tests. The xUnit tests use the real database.

```sh
dotnet test MartenHarness.Tests -c Release
python3 -I -m unittest discover -s . -v
```

Run a smoke run of the NuGet package:

```sh
./run.sh smoke-9.51.0 --quick
```

Run the full baseline:

```sh
./run.sh baseline-9.51.0
```

Run a fork. Pass the root of a Marten checkout, the folder that holds `src/Marten/Marten.csproj`:

```sh
./run.sh fork-h1-abc1234 --marten-source ~/src/marten
```

Compare two runs:

```sh
python3 -I compare.py ../../results/raw/baseline-9.51.0 ../../results/raw/fork-h1-abc1234
```

Stop PostgreSQL:

```sh
./db.sh stop
```

## What a run writes

`run.sh <label>` writes `../../results/raw/<label>/`. It refuses a label that already exists.

| File | Content |
|---|---|
| `environment.txt` | Machine, OS, load average, .NET SDK and runtime, the harness and fork commits, the image digest, the PostgreSQL version and settings |
| `versions.json` | The informational versions of the Marten and Npgsql assemblies the process loaded |
| `recorder.txt`, `recorder.json` | Every frontend message the corpus sent, and its line count, SHA-256 and versions |
| `soak-<n>.json` | One soak launch |
| `bench-launches.json` | Allocated bytes per operation for each benchmark and each launch, which `compare.py` reads |
| `bench/` | BenchmarkDotNet's own output: the full JSON report and the log. Git ignores it. |

| Mode | Benchmark launches | Warmup, measured iterations | Operations per iteration | Soak | Time on the M3 |
|---|---|---|---|---|---|
| `--quick` | 2 | 1, 3 | 8 | 2 launches of 10 s | 1 minute, measured |
| full | 5 | 3, 8 | 32 | 5 launches of 60 s | about 13 minutes, estimated from the quick run's operation times |

`SOAK_LAUNCHES` and `SOAK_SECONDS` override the soak settings.

## Workload

`Workload.W` holds model W from [the Marten survey](../../notes/marten.md#c-hypotheses-ranked): 2 events of 500 bytes per command, a 2 KB document, and a stream of 100 events. W names no concurrency, so the harness uses 8, one worker per core of the M3. Ids and payloads come from fixed seeds and fixed stream ids, so every run writes the same bytes.

Each benchmark times one whole grain operation. The operation opens a lightweight session, acts, saves and disposes the session.

| Benchmark | Parameters |
|---|---|
| `AppendBench.Append` | `K` events of `BodyBytes` to an existing stream at an expected version. K is 1, 3 or 10. BodyBytes is 256, 4096 or 102400. |
| `FetchForWritingBench.FetchForWritingAndAppend` | `FetchForWriting` on a live aggregate of `N` events, then W's 2 events. N is 10, 100 or 1000. |
| `AggregateBench.Aggregate` | `AggregateStreamAsync` over `N` events. N is 10, 100 or 1000. |
| `UpsertBench.Upsert` | An update of one document of `DocumentBytes`. DocumentBytes is 2048 or 102400. |

Each benchmark gets a fresh schema. The two benchmarks that append reset their streams in an iteration setup, outside the measured region, so every iteration and every launch sees the same database. Each benchmark checks that its work happened: the events folded, the stream versions and the document count.

The soak runs W's command (append 2 events and upsert the stream's document in one save) with 8 workers for a fixed time, after 50 warm-up commands per worker. The document write stands in for W's async projection writes, which the harness does not run.

## How the numbers are taken

- BenchmarkDotNet takes allocated bytes per operation from one extra iteration per launch, after the measured iterations. The spread across launches is the noise floor that `compare.py` uses.
- `compare.py` prints the median, the spread (maximum minus minimum), and the launch count for each side. It calls a delta "not a result" when the delta is no larger than the larger of the two spreads. It also calls a delta "not a result" when a side has fewer than 5 launches, so a quick run never proves a cut.
- Some benchmarks are bimodal across launches. `AppendBench.Append(K=1,BodyBytes=4096)` measured near 16.7 KB or near 18.0 KB per operation in two full-setting runs. The cause is not profiled yet. Launches can differ in which thread a continuation resumes on, and so in whether an `ArrayPool` rent finds a returned array. The median of 5 launches and the reported spread absorb the difference.
- The soak reads `GC.GetTotalAllocatedBytes(precise: true)` and the collection counts over the measured window only. It reads the heap size and the LOH size from `GC.GetGCMemoryInfo` after two forced compacting collections. `peakWorkingSetBytes` is sampled every 50 ms in the window. `processPeakWorkingSetBytes` is the OS peak for the whole process.
- Benchmark processes and the soak run Server GC, as Orleans hosts do.
- The child processes that BenchmarkDotNet starts check that they loaded the same Marten and Npgsql as the parent. They fail if not.

## Version selection

The `MartenSource` MSBuild property picks Marten. Left empty, the harness uses the NuGet package `Marten` 9.51.0. Set to a checkout, it uses a `ProjectReference` to that checkout's `src/Marten/Marten.csproj`. `run.sh` cleans `bin` and `obj` before each build, so nothing from the other selection survives. Every output records the versions read at run time.

## Recorder

The recorder runs a fixed corpus through a TCP proxy that decodes the PostgreSQL frontend protocol, and writes one stable text file. The corpus covers every benchmarked path and the soak command. Equal files mean equal behavior on that corpus.

The proxy reads the wire instead of Marten's session logger or an Npgsql hook for two reasons:

- It sees the bytes the server receives, whatever .NET type Marten bound a value as. A fork that binds a `ReadOnlyMemory<byte>` instead of a `byte[]` must send the same bytes.
- It does not depend on Marten's logging API, which a fork may change.

Each line is a message or a parameter:

- `P (types)` and its SQL is a Parse.
- `B n params` and one line per parameter is a Bind. Each parameter line holds the type and the value.
- `Q` and its SQL is a simple query. `S` is a Sync.
- `STARTUP` is the connection startup.

A value longer than 128 bytes of text or 64 bytes of binary is written as its length and SHA-256. Uuids that the corpus did not choose become `g1`, `g2` and so on, in order of first appearance. Timestamps become `t1`, `t2` and so on. Describe, Execute, Flush, Close and Terminate messages carry no command and are left out.
