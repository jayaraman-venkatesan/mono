# Marten 9.51.0 baseline and harness null check

Goal: a baseline of what Marten 9.51.0 over Npgsql 9.0.4 allocates per operation, and proof that the harness measures a fork build the same way it measures the package.

Raw data: [baseline-9.51.0](raw/baseline-9.51.0/) and [null-source-9.51.0](raw/null-source-9.51.0/). Machine, OS, runtime and database settings are in each folder's `environment.txt`. Rerun with `harness/marten/run.sh` (see [its README](../harness/marten/README.md)).

## Null check: VERIFIED

The null run builds Marten from tag v9.51.0 (commit 7045d09) through the fork path and compares it with the NuGet package.

| Check | Result (measured) |
|---|---|
| Wire recording, 2,922 lines | byte-identical |
| Benchmarks, 17 of 17 | "not a result": every delta is inside the launch spread |
| Largest delta | 173 B/op, on a 112.8 KB/op upsert (0.15%) |
| Soak, bytes per command | 18,473 to 18,486 for the source build, 18,479 to 18,502 for the package |

So a fork commit that changes nothing measures as nothing. The first attempt failed: the fork build did not run the JasperFx.Events source generator, which the package bundles, and crashed on the first aggregation. Commit a5bac32 fixes it.

## Baseline

5 launches per benchmark. "Spread" is max minus min across launches. Event bodies in the Aggregate and FetchForWriting benchmarks are about 500 B.

| Benchmark | Median allocated per op | Spread | Per unit |
|---|---|---|---|
| Append, 1 event of 256 B | 14,176 B | 200 B | |
| Append, 10 events of 256 B | 19,924 B | 169 B | |
| Append, 10 events of 4 KB | 58,384 B | 251 B | |
| Append, 10 events of 100 KB | 1,040,094 B | 555 B | about 104 KB per event |
| FetchForWriting and append, N = 100 | 265,902 B | 1,013 B | |
| FetchForWriting and append, N = 1,000 | 2,376,377 B | 156 B | about 2.4 KB per folded event |
| AggregateStream, N = 1,000 | 2,362,516 B | 479 B | about 2.4 KB per folded event |
| Upsert, 2 KB document | 12,398 B | 228 B | |
| Upsert, 100 KB document | 112,795 B | 681 B | |

Soak under workload W (2 events of 500 B per command, 8 concurrent writers, 60 s, 5 launches): 18,479 to 18,502 B per command, GC heap after a full collection 1.9 to 2.1 MB, peak working set 169 to 181 MB, no Gen2 collections.

## What the numbers suggest (inferred, not yet profiled)

- Append allocates about one extra copy of every event body: 10 bodies of 100 KB cost 1.04 MB. That fits H1 in [the Marten survey](../notes/marten.md), the exact-size `byte[]` copy of each jsonb value. Bodies of 85,000 B or more land on the large object heap, and the 10-event case triggers one Gen2 collection per launch.
- Folding costs about 2.4 KB per event for 500 B events, nearly five times the payload. That is where H2 (async reads per row), H3 (string decoding per row) and H6 (loading the stream before folding) point.

Neither claim counts until an allocation trace names the allocating code, which is the open part of phase 2.

## Caveats

- The baseline took 2 hours of wall time for about 10 minutes of measured work, likely because the machine slept. Allocated bytes per operation count work, not time, and the null run, which ran awake in 40 minutes, matched it. Soak commands per minute are not comparable across these two runs.
- The baseline's `environment.txt` reports uncommitted harness changes. The harness was committed unchanged right after, as e27ccde.
- Workload W is an assumption. The platform's real numbers replace it in phase 0.
