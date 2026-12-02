# Marten 9.51.0 memory reconnaissance

Goal: find, with evidence, where Marten 9.51.0 and the Npgsql paths it drives allocate more than they need to on an Orleans event-sourced workload, and turn that into ranked hypotheses a fork can test. Nothing here was built, run or measured.

## How to read this

- [C] means checked: I read it in code at the pinned commit, in a nuspec, or in a GitHub issue or PR.
- [I] means inferred: object-layout arithmetic, runtime knowledge, or reasoning from code I read. Every byte estimate below is [I] until a benchmark replaces it.
- `repo:path:line` points into each repository at the commit below. Permalink form: `https://github.com/<org>/<repo>/blob/<sha>/<path>#L<line>` with these shas:
  - `marten` JasperFx/marten `7045d09bb0afef1b4f34c4124e3c0852e8e7e03d` (tag v9.51.0)
  - `weasel` JasperFx/weasel `28774d232fc74060ada088d4c031c98bb399989c` (tag 9.46.0)
  - `jasperfx` JasperFx/jasperfx `82960041680f0dfd50e8add4ccf904bf7cc1e1ac` (tag v2.91.0)
  - `npgsql` npgsql/npgsql `3b6c74c505c4dbc68a39b05e7440153b3bf511f4` (tag v9.0.4)
- I cloned Weasel and JasperFx as well as the two requested repos, because Marten 9 builds every Npgsql command through Weasel and runs aggregation through JasperFx.Events.

## (a) Version facts

| Fact | Value | Evidence |
|---|---|---|
| Marten 9.51.0 exists | yes, listed | [C] https://api.nuget.org/v3/registration5-gz-semver2/marten/9.51.0.json |
| Published | 2026-10-19T21:31:04Z | [C] same registration leaf |
| Target frameworks | net9.0, net10.0 | [C] https://api.nuget.org/v3-flatcontainer/marten/9.51.0/marten.nuspec |
| Source commit | 7045d09bb0afef1b4f34c4124e3c0852e8e7e03d, equal to tag v9.51.0 | [C] nuspec `repository` element; `git rev-list -n1 v9.51.0` |
| Direct dependencies | JasperFx 2.91.0, JasperFx.Events 2.91.0, Weasel.Postgresql 9.46.0, Weasel.Storage 9.46.0, Microsoft.IO.RecyclableMemoryStream 3.0.1, Microsoft.Extensions.Hosting.Abstractions 9.0.0 or 10.0.0 | [C] nuspec |
| Npgsql | 9.0.4, not a direct dependency. It arrives through Weasel.Postgresql 9.46.0, which also pulls Npgsql.NetTopologySuite 9.0.4 and Patched.DistributedLock.Postgres 1.3.3 | [C] https://api.nuget.org/v3-flatcontainer/weasel.postgresql/9.46.0/weasel.postgresql.nuspec; [C] marten:Directory.Packages.props pins `Npgsql` 9.0.4 |
| Npgsql 9.0.4 | published 2025-10-05, commit 3b6c74c (tag v9.0.4), TFM groups net6.0 and net8.0, so .NET 9 and 10 apps load the net8.0 build | [C] npgsql 9.0.4 nuspec and registration leaf |
| Weasel 9.46.0 and JasperFx 2.91.0 | Weasel commit 28774d2 (published 2026-10-19T18:36Z); JasperFx commit 8296004 (published 2026-10-19T17:10Z). Weasel declares JasperFx.Events >= 2.90.2, so Marten's direct 2.91.0 wins | [C] nuspecs; resolution [I] |
| Polly | Polly.Core 8.6.5 via JasperFx 2.91.0 | [C] jasperfx 2.91.0 nuspec |
| Newer releases | Marten 9.52.0 to 9.64.0, 10.0.0-rc.1 to rc.4. Marten 9.64.0 still pins Npgsql 9.0.4 and Weasel 9.51.0; 10.0.0-rc.4 pins Npgsql 11.0.0 (published 2026-11-20) | [C] NuGet version index; [C] `git show V9.64.0:Directory.Packages.props`, `git show V10.0.0-rc.4:Directory.Packages.props` |
| V9 defaults that shape the hot path | AppendMode `QuickWithServerTimestamps`, `UseIdentityMapForAggregates = true`, `EnableBigIntEvents = true`, System.Text.Json serializer, lightweight sessions from `AddMarten()`, `AutoCreateSchemaObjects = CreateOrUpdate` | [C] marten:src/Marten/Events/EventGraph.cs:130-137; marten:src/Marten/StoreOptions.cs:1086-1122 (RestoreV8Defaults doc); marten:src/Marten/StoreOptions.cs:251-260 |

Check in the owner's app: the resolved Npgsql version can be higher than 9.0.4 if another package, such as an Orleans ADO.NET or Npgsql provider, lifts it. `dotnet list package --include-transitive` settles it [I].

## (b) Hot path map

Session open and dispose
- `LightweightSession(...)` sets `Tracking = None` and calls `openSession` [C] marten:src/Marten/DocumentStore.cs:515-534, 796-812.
- `SessionOptions.Initialize` resolves the tenant and builds an `AutoClosingLifetime` by default [C] marten:src/Marten/Services/SessionOptions.cs:113-168.
- The session constructor allocates the listener list, event store facade, and copies store listeners [C] marten:src/Marten/Internal/Sessions/QuerySession.cs:89, 108-143. Every session also gets `ItemMap` and `ChangeTrackers` [C] QuerySession.ChangeTracking.cs:10, 29, a participant list and a `UnitOfWork` with two lists [C] DocumentSessionBase.cs:28, 40; UnitOfWork.cs:18-19.
- Dispose releases participants and the lifetime only [C] QuerySession.Disposal.cs:24-39.

Appending events
- `Append(stream, expectedVersion, events)` wraps each event via `BuildEvent` into an `Event<T>` and adds a `StreamAction` [C] marten:src/Marten/Events/EventStore.Append.cs:37-47; EventGraph.Actions.cs:9-41; EventGraph.cs:267-288; jasperfx:src/JasperFx.Events/Event.cs:14-144.
- `SaveChangesAsync` runs `ProcessEventsAsync`, sorts, builds `UpdateBatch`, executes through the write Polly pipeline, then disposes `IDisposable` operations [C] marten:src/Marten/Internal/Sessions/DocumentSessionBase.SaveChanges.cs:21-97, 196-309.
- Quick append routes every non-Start append, including expected-version appends, to one `mt_quick_append_events` call [C] marten:src/Marten/Events/QuickEventAppender.cs:104-146.
- Parameter building: two scalars plus rented column arrays for ids, type names, .NET type names, JSON bodies, bdata, timestamps, optional metadata, tags, expected version [C] marten:src/Marten/Events/Operations/QuickAppendEventsOperationBase.cs:148-217, 231-312; marten:src/Marten/EventStorage/QuickWithServerTimestamps/QuickAppendEventsWithServerTimestampsOperation.cs:36-72.
- Each JSON body is serialized into a pooled writer, then copied to an exact-size `byte[]` [C] QuickAppendEventsOperationBase.cs:224-229; marten:src/Marten/Services/PooledByteBufferWriter.cs:70.
- Result read-back allocates a `long[]` [C] QuickAppendEventsOperationBase.cs:369.

Command building and execution
- Writes: one `OperationPage` with one `BatchBuilder` per page [C] marten:src/Marten/Internal/UpdateBatch.cs:39-54; Sessions/OperationPage.cs:27-43.
- Reads: `BuildCommand(handler)` makes a fresh `BatchBuilder` per query [C] marten:src/Marten/Util/CommandExtensions.cs:23-30.
- `BatchBuilder` creates an `NpgsqlParameter<T>` per value, positional `$n` placeholders, one `StringBuilder` with default capacity, and `ToString()` per command [C] weasel:src/Weasel.Postgresql/BatchBuilder.cs:13, 61-74, 219-228, 291-304.
- Positional parameters skip Npgsql's SQL parser; named or zero-parameter commands are parsed on every execution [C] npgsql:src/Npgsql/NpgsqlCommand.cs:887-940.
- Every round trip goes through a Polly pipeline [C] marten:src/Marten/Internal/Sessions/QuerySession.Execution.cs:33-67; marten:src/Marten/StoreOptions.cs:293-294.

Reading events (FetchStreamAsync, AggregateStreamAsync, FetchForWriting, async daemon)
- `FetchStreamAsync` builds an `EventStatement` whose filters are an iterator of fresh `WhereFragment`s with boxed values [C] marten:src/Marten/Events/QueryEventStore.cs:34-53; marten:src/Marten/Events/EventStatement.cs:58-135; weasel:src/Weasel.Postgresql/SqlGeneration/CustomizableWhereFragment.cs:13-64.
- Rows are read into an unsized `List<IEvent>` with `await ResolveAsync` per row [C] marten:src/Marten/Linq/QueryHandlers/ListQueryHandler.cs:64-76.
- `ResolveAsync` reads type, .NET type, bdata null check, then JSON, then the metadata columns, all through async APIs [C] marten:src/Marten/Events/EventDocumentStorage.cs:400-461; marten:src/Marten/EventStorage/ClosedShapeEventDocumentStorage.cs:194-202; marten:src/Marten/Events/Schema/EventColumnReaders.cs:110-126.
- JSON read: `GetFieldValueAsync<Stream>`, an `SOHSkippingStream` wrapper, then `JsonSerializer.DeserializeAsync` [C] marten:src/Marten/Services/SystemTextJsonSerializer.cs:144-177.
- A sync twin exists and is complete [C] EventDocumentStorage.cs:341-398; SystemTextJsonSerializer.cs:152-161 (rent, copy, sync deserialize).
- AggregateStream and live FetchForWriting materialize the whole stream, then fold [C] QueryEventStore.cs:76-101; marten:src/Marten/Events/Fetching/FetchLivePlan.ForUpdate.cs:20-91; jasperfx:src/JasperFx.Events/Aggregation/JasperFxSingleStreamProjectionBase.cs:174-199.
- Async daemon: one cached named-parameter command, a new `QuerySession` per page, the same `ResolveAsync` per row, plus one more async string read for `stream_type` [C] marten:src/Marten/Events/Daemon/Internals/EventLoader.cs:119-171, 244-277.

Projections
- Inline projections run inside every `SaveChangesAsync` and filter streams with LINQ per call [C] marten:src/Marten/Events/QuickEventAppender.cs:171-184; jasperfx:src/JasperFx.Events/Aggregation/JasperFxSingleStreamProjectionBase.cs:205-213 (filter at :213).
- Document upserts serialize with `SerializeToUtf8Bytes`, one exact-size `byte[]` per document [C] weasel:src/Weasel.Storage/ClosedShapeUpsertOperation.cs:72-98; marten:src/Marten/Services/SystemTextJsonSerializer.cs:95-110.

Npgsql facts the hypotheses rest on
- In non-sequential mode the whole row is buffered, and `GetFieldValueAsync<T>` on a buffered row returns `Task.FromResult(...)` [C] npgsql:src/Npgsql/NpgsqlDataReader.cs:812-813, 1561-1565. `IsDBNullAsync` returns cached tasks [C] NpgsqlDataReader.cs:33-34, 1707-1710.
- Marten never asks for `CommandBehavior.SequentialAccess`. The only hit is a comment [C] `rg SequentialAccess` over marten:src/Marten finds only Services/JsonStreamingExtensions.cs:59.
- Npgsql reuses its `ColumnStream` once the previous one is disposed [C] npgsql:src/Npgsql/Internal/NpgsqlReadBuffer.cs:679-686.
- Npgsql 9.0.4 accepts `ReadOnlyMemory<byte>` for jsonb, both scalar and array element, and adds the jsonb version byte itself [C] npgsql:src/Npgsql/Internal/ResolverFactories/AdoTypeInfoResolverFactory.cs:128-139, 389-393.

## (c) Hypotheses, ranked

Workload model W, my assumption, to be replaced by the owner's numbers. One grain command is one lightweight session, one `SaveChangesAsync` that appends k = 2 JSON events of about 500 B to an existing stream with an expected version, and S = 3 async projection shards. Each shard reads every event once through the daemon and upserts one aggregate document of about 2 KB per touched stream per batch. The grain keeps its state in memory, so replay happens only on activation.

Variant W-live: each command also calls `FetchForWriting` on a live aggregate with N = 100 events. W-live moves H2, H3 and H6 to the top.

Ranking arithmetic, all [I]:

| id | est. bytes saved per op | ops per command under W | product under W | under W-live |
|---|---|---|---|---|
| H1 | event: JSON size + about 0.2 KB; document: JSON size | 2 events + up to 3 documents | up to 7.4 KB | same |
| H2 | about 0.75 KB per row | k x S = 6 rows | about 4.5 KB | about 80 KB |
| H3 | about 0.25 KB per row | 6 rows | about 1.5 KB | about 26 KB |
| H4 | about 0.4 to 0.6 KB per command, excluding Npgsql parameter objects | about 4 commands | about 1.5 to 2.5 KB | plus 0.5 KB |
| H5 | about 0.3 to 0.6 KB per round trip | 1 to 2 | about 0.3 to 1.2 KB | plus 1 |
| H6 | list growth about 2 KB at N = 100; the main effect is peak live memory and Gen1 promotion | activation only | about 0 | peak scales with N |
| H7 | about 0.3 to 0.5 KB per session | 1 | about 0.4 KB | same |
| H8 | about 0.3 to 0.8 KB per SaveChanges | 1 | about 0.5 KB | same |

Conditional items H0, H9 and H10 dominate when their condition holds and are zero otherwise.

| id | path | suspected waste | evidence (file:line) | how to measure (benchmark, metric) | likely fix | upstream status |
|---|---|---|---|---|---|---|
| H0 (check first) | serializer choice | If the app uses Marten.Newtonsoft, the V8 restore recipe, each serialized value allocates a `BufferWriterStream`, a `StreamWriter` with its own char and byte buffers [I: about 5 KB], and a `JsonTextWriter`. Each row read goes through `GetTextReader`, which decodes the whole JSON into a UTF-16 string. | [C] marten:src/Marten.Newtonsoft/Services/JsonNetSerializer.cs:133-153, 211-229; npgsql:src/Npgsql/Internal/PgReader.cs:233-239 (`encoding.GetString`), :19 (64 KB cap) | Config check in the app. Then B2 and B1 with each serializer, Allocated B/op | Stay on System.Text.Json; V9 default [C] StoreOptions.cs:1106 | No issue found [I] |
| H1 | append and document writes | Every jsonb value is bound as an exact-size `byte[]` copy: event bodies, headers, and upserted documents. Each event body also allocates a fresh `Utf8JsonWriter` and a `PooledByteBufferWriter` object. Values of 85,000 B or more land on the LOH on every write. | [C] marten:src/Marten/Events/Operations/QuickAppendEventsOperationBase.cs:175-196, 224-229, 253-262; marten:src/Marten/Services/SystemTextJsonSerializer.cs:80-93 (`new Utf8JsonWriter` at :84), 95-110; marten:src/Marten/Services/PooledByteBufferWriter.cs:20-24, 70; weasel:src/Weasel.Storage/ClosedShapeUpsertOperation.cs:91 | B2 `AppendBench` (k in 1, 3, 10; body 256 B, 4 KB, 100 KB) and B4 `UpsertBench` (document 2 KB, 100 KB): Allocated B/op; LOH allocations from EventPipe `GCAllocationTick` with kind Large; Gen2 count per 10k ops | Serialize all bodies of one operation into one pooled buffer and bind `IList<ReadOnlyMemory<byte>>` slices taken after the last write. Return the buffer in `Dispose`, which already runs after the unit of work, retries included [C] DocumentSessionBase.SaveChanges.cs:296-308. Reuse a thread-static `Utf8JsonWriter` via `Reset(IBufferWriter<byte>)` [I]. Npgsql 9.0.4 supports the binding [C] AdoTypeInfoResolverFactory.cs:137, 392; `IList` of it is unprobed [I]. | Not done for jsonb even on master 28beedd: `ToSizedArray` at QuickAppendEventsOperationBase.cs:385, `new Utf8JsonWriter` at SystemTextJsonSerializer.cs:102 [C]. The same pattern shipped for binary `bdata` in 10.0 only: d95c9f4e5, PR https://github.com/JasperFx/marten/pull/5919 [C]. Its doc comment records the slice-after-growth pitfall. Related m#4386 and m#4395 are in the pin [C]. |
| H2 | every event row read: replay, FetchForWriting, daemon | Async column reads on a row that is already buffered. Each `GetFieldValueAsync<T>` allocates a `Task<T>`, and each async `ResolveAsync` or `ReadEventDataAsync` that completes synchronously allocates a `Task<IEvent>`. That is at least 11 tasks per row, about 64 to 72 B each [I], plus an `SOHSkippingStream` and the async STJ path per row. | [C] npgsql:src/Npgsql/NpgsqlDataReader.cs:1561-1565, 812-813; marten:src/Marten/Events/EventDocumentStorage.cs:400-461; marten:src/Marten/EventStorage/ClosedShapeEventDocumentStorage.cs:194-202; marten:src/Marten/Events/Schema/EventColumnReaders.cs:122-126; marten:src/Marten/Events/EventMapping.cs:237-251; marten:src/Marten/Services/SystemTextJsonSerializer.cs:171-177; marten:src/Marten/Linq/QueryHandlers/ListQueryHandler.cs:64-76; marten:src/Marten/Events/Daemon/Internals/EventLoader.cs:265-275 | B1 `ReadStreamBench`: `FetchStreamAsync` with N in 10, 100, 1000 and payload 256 B or 4 KB. Metric: Allocated B/op divided by N. Plot bytes per row against N and take the slope, so per-query cost is separated out. B3 daemon catch-up of 100k events: `dotnet-counters` alloc-rate divided by events per second. | After `await ReadAsync`, call the existing sync `Resolve(reader)` [C] EventDocumentStorage.cs:341-398. Assert the reader is not sequential. | Still async on master 28beedd [C] EventDocumentStorage.cs:404-418 at master. No issue found for "GetFieldValueAsync", "SequentialAccess" or "ResolveAsync allocation" [C] gh search, JasperFx/marten |
| H3 | every event row read | Small-vocabulary strings decoded per row. `mt_dotnet_type` is read only to compare it with the mapping's own name, which is waste whenever no alias maps to two CLR types. `type`, `tenant_id` and the daemon's `stream_type` repeat a handful of values. | [C] marten:src/Marten/Events/EventDocumentStorage.cs:402-425; marten:src/Marten/Events/Schema/EventsTable.cs:21-54; marten:src/Marten/Events/Daemon/Internals/EventLoader.cs:271-275 | B1: Allocated B/op slope, and EventPipe allocation by type to count `System.String` per row | Precompute a "some alias has two CLR types" flag and skip column 2 otherwise. Intern the other columns by reading chars into a rented buffer and looking them up with `Dictionary<string,...>.GetAlternateLookup<ReadOnlySpan<char>>()` [I]; net9.0 and net10.0 targets allow it [C] nuspec. | No issue found [I] |
| H4 | every command | SQL text rebuilt for fixed-shape statements: `StringBuilder` starts at default capacity and grows, then `ToString` per command. FetchStream builds an iterator, boxed `Guid`s, `object[]`s, a `char[]` per fragment from `ToCharArray`, and a `CommandParameter` per value. Parameter objects cost about 210 B each in Weasel's own measurement. | [C] weasel:src/Weasel.Postgresql/BatchBuilder.cs:13, 61-74, 219-228, 291-304; weasel:src/Weasel.Postgresql/SqlGeneration/CustomizableWhereFragment.cs:17, 53-63; marten:src/Marten/Events/EventStatement.cs:58-135; [C] weasel:src/Weasel.Benchmarks/Results.md:107-112 (105.30 KB per 500 PG parameters) | B1 and B2 Allocated B/op before and after; Weasel `BatchBuilderBenchmarks` for the builder in isolation | Cache command text per operation shape (descriptor plus enabled metadata) and append it once. Presize the builder. Give FetchStream a precomputed SQL string with typed `NpgsqlParameter<Guid>` and `NpgsqlParameter<long>`. Leave `NpgsqlParameter` reuse alone: open Npgsql bug https://github.com/npgsql/npgsql/issues/6780 on reused batch commands [C subagent]. | Pooling the LINQ CommandBuilder was closed as not fixable Marten-side alone: https://github.com/JasperFx/marten/issues/4389 [C]. TryFormat work closed: https://github.com/JasperFx/weasel/issues/805 [C]. Precomputed names merged as w#558 [C subagent]. |
| H5 | every round trip | The Polly pipeline wraps every read and write. Async callbacks box retry-strategy state machines, plus a state record per call. | [C] marten:src/Marten/Internal/Sessions/QuerySession.Execution.cs:36, 42, 64-66; marten:src/Marten/Internal/Sessions/DocumentSessionBase.SaveChanges.cs:269-270; marten:src/Marten/StoreOptions.cs:293-294, 326-347 | Config-only A/B with no fork: B1 and B2 with `ConfigurePolly(b => { })` and `ConfigureWritePolly(b => { })` against the defaults. Metric: delta Allocated B/op. | If the delta is material, add a fast path for the first attempt that bypasses the pipeline and only enters Polly on a transient failure [I] | Retry semantics were reworked for correctness (#5262, #5528, #5585) [C code comments]. No allocation issue found [I]. |
| H6 | AggregateStream, live FetchForWriting, activation replay | The whole stream is materialized as `List<IEvent>` with payloads before folding. Peak live memory scales with N, and the objects survive awaits, so long streams promote to Gen1 [I]. The list is unsized, though FetchForWriting reads the version first. | [C] marten:src/Marten/Events/Fetching/FetchLivePlan.ForUpdate.cs:66-77; marten:src/Marten/Events/QueryEventStore.cs:76-89; marten:src/Marten/Linq/QueryHandlers/ListQueryHandler.cs:67; jasperfx:src/JasperFx.Events/Aggregation/JasperFxSingleStreamProjectionBase.cs:174-199 | B7 `FetchForWritingBench` with N in 10, 100, 1000, 10000: Allocated B/op, `GC.GetGCMemoryInfo().PromotedBytes`, Gen1 count per 1k ops, peak heap from EventPipe `GCHeapStats` | Quick win: presize the list from the version row. Larger fix: fold per row, which needs an `IAggregator` overload that takes rows instead of `IReadOnlyList<IEvent>` in JasperFx. The `Compacted` fast-forward also needs the list. | An aggregate write cache landed in 10.0 only (m#6089, m#6079) [C subagent]; it avoids replays and does not stream |
| H7 | session open | Eager per-session objects that a lightweight, events-only session never uses: `ItemMap`, `ChangeTrackers`, listener list and copy, participant list. `foreach` over the `IList` typed `Listeners` boxes an enumerator. | [C] marten:src/Marten/Internal/Sessions/QuerySession.cs:89, 122, 130; QuerySession.ChangeTracking.cs:10, 15, 25, 29; DocumentSessionBase.cs:28; DocumentSessionBase.SaveChanges.cs:56, 87 | B5 `SessionOpenBench`: open and dispose with no I/O, Allocated B/op | Lazy-initialize these; type `Listeners` as `List<T>` internally | No issue found [I] |
| H8 | per SaveChanges long tail | Inline projection `AppliesTo` builds a `Type[]` per stream per projection. With the default `AutoCreate.CreateOrUpdate`, two type sets are built per save. `PagesExecution` allocates its exception list twice. `UnitOfWork.Add` scans `RemoveAll` with a closure, O(n²) across a session. Expected version is boxed. The result read-back allocates `long[]` plus a `Task<long[]>`. | [C] jasperfx:src/JasperFx.Events/Aggregation/JasperFxSingleStreamProjectionBase.cs:213; marten:src/Marten/Internal/Sessions/DocumentSessionBase.SaveChanges.cs:48-54, 133-149, 158, 175, 199-205; marten:src/Marten/Internal/UpdateBatch.cs:22-25; marten:src/Marten/Internal/UnitOfWork.cs:41-45; QuickAppendEventsOperationBase.cs:292, 369 | B2 Allocated B/op with AutoCreate.None against the default (config-only), then with the code fixes | Set `AutoCreateSchemaObjects = None` in production (config). Cache per-projection event-type sets. Make the small code fixes. | The O(n²) Store walk is fixed in 10.0 only: https://github.com/JasperFx/marten/pull/5912 [C] |
| H9 (conditional) | dirty-tracked sessions | `ChangeTracker` keeps a UTF-16 JSON string per loaded document and re-serializes to a string on save, about 4 x JSON bytes per tracked document | [C] weasel:src/Weasel.Storage/ChangeTracker.cs:18-37; [C] weasel Results.md:61-65 (8.42 KB for an unchanged 5 KB document) | Weasel `ChangeTrackerBenchmarks` | Snapshot a UTF-8 hash, or pooled UTF-8 bytes, and compare spans | DeepEquals fallback already made opt-in (Results.md:87-90) [C] |
| H10 (conditional, retained) | JSON streaming APIs | `RecyclableMemoryStreamManager` is created with default options; in RMS 3.x that means unbounded free pools, so retained memory stays at the high-water mark [I] | [C] marten:src/Marten/Internal/SharedMemoryStreamManager.cs:8; users at FetchAsyncPlan.ForReading.cs:127, QuerySession.Json.cs:35, 49 | Working set and `gc-heap-size` after a burst of `StreamJson` calls, then idle | Set `MaximumSmallPoolFreeBytes` and `MaximumLargePoolFreeBytes` | No issue found [I] |
| H11 | driver version | Npgsql 9.0.4 lacks later driver cuts: stopwatch allocations and no parse for zero-parameter batch commands in 10.0; AddRange capacity and `NextResult` state machine in 11.0 | [C subagent] https://github.com/npgsql/npgsql/pull/6298 (merged 2025-11-09) [C], n#5977, n#6628, n#6638; Npgsql 9.0.5 has no allocation work [C subagent] | A/B the app with an explicit Npgsql 10.0.x reference; run Marten's test suite first | Upgrade, if Marten 9 is compatible with Npgsql 10. That is unverified [I] | Marten 9.64.0 still pins 9.0.4 [C] |
| H12 | daemon page load | Named-parameter command is parsed and rewritten by Npgsql per page; floor and ceiling are boxed; a new `QuerySession` per page. About 1 to 2 KB per 500-event page [I], so negligible per event | [C] marten:src/Marten/Events/Daemon/Internals/EventLoader.cs:119-171, 255-257; npgsql:src/Npgsql/NpgsqlCommand.cs:921-940 | B3 alloc-rate per event | Positional parameters and `NpgsqlParameter<long>` | None found [I] |

Out of scope here: `Event<T>` and payload objects. They are the domain data the caller asked for [C] jasperfx:src/JasperFx.Events/Event.cs:14-144. Session-level fixes do not touch them.

### Measurement notes

- The existing `MartenBenchmarks` project cannot be the harness as-is. `EventActions.cs:45` calls `session.SaveChanges()`, which no longer exists, since `IDocumentSession` exposes only `SaveChangesAsync` [C] marten:src/Marten/IDocumentSession.cs:68. The project is also missing from `Marten.slnx` [C]. I infer it does not compile at the pin.
- Build B1 to B7 as a new BenchmarkDotNet project in the fork with `[MemoryDiagnoser]`. Run against a real PostgreSQL of the production version, with Server GC on as Orleans hosts run it, in Release, on the production TFM.
- Allocated B/op from BenchmarkDotNet is deterministic for a single-threaded body. Wall-clock is not; Weasel's Results.md:32-34 saw 2x timing swings on the same machine [C].
- Prove each cut as a before and after on the same machine: upstream 9.51.0 against the fork, alternating runs.
- Before reporting any number, confirm the work happened: rows read equal N, events persisted equal k, the daemon's progression advanced. An exception path or an empty result set allocates less and would fake a win.
- Use EventPipe `GCAllocationTick` (`dotnet-trace --profile gc-verbose`) in a run you do not report, to attribute bytes to types and call sites before choosing a fix.
- For H6 and H10 the metric is peak and retained memory, not allocated bytes. Use `GC.GetGCMemoryInfo()`, `dotnet-counters` `gc-heap-size`, and a `dotnet-gcdump` after idle.
- Weasel's `JsonReadBenchmarks` run on SQLite [C] Results.md:27-28. Do not reuse their numbers for the Npgsql read path.

## (d) Prior art from issues and PRs

Collected by a delegate with the `gh` CLI. I re-checked six items myself: m#4389 closed, m#5912 merged 2026-11-15, w#805 closed, m#4395 merged 2026-05-13, n#6298 merged 2025-11-09, n#5426 open [C]. I also checked master `28beedd` (2026-11-30) for H1 and H2 myself [C].

Already in the 9.51.0 pin, do not redo
- `ISerializer.WriteTo(IBufferWriter<byte>)` removed the UTF-16 string on writes: https://github.com/JasperFx/marten/pull/4386 for issue https://github.com/JasperFx/marten/issues/4372 [C].
- QuickAppend column arrays from `ArrayPool`: https://github.com/JasperFx/marten/pull/4395 [C], visible at QuickAppendEventsOperationBase.cs:81-128.
- Reflection, lookup and `MemberFinder` cleanups (m#4387, m#4388, m#4393, m#4394, m#4396); `RecyclableMemoryStream` (m#4122) [C subagent].
- Weasel precomputed parameter names (w#558) and streamed JSON reads (w#576) [C subagent].
- Two pooling bugs that already shipped and were fixed: buffers released before a retry (m#5262), and stale `ArrayPool` tag slots (m#5570) [C subagent; C code comments at QuickAppendEventsOperationBase.cs:81-89, 325-333]. Any new pooling in H1 needs retry tests and slot-clearing tests.

Measured and rejected, avoid without new profile data
- Pool the LINQ CommandBuilder, closed: https://github.com/JasperFx/marten/issues/4389 [C].
- Pool UnitOfWork buffers (m#4391, closed, no profile data); Guid boxing in IdentityFor (m#4392, closed, append path already generic); LINQ plan cache (m#5018, rejected: parse 1.19 µs against a 430 µs query, +4.5% allocation on a hit) [C subagent].
- TryFormat hot paths, closed: https://github.com/JasperFx/weasel/issues/805 [C].
- Npgsql jsonb `GetStream` keeps the version byte, won't fix as a breaking change (n#6044) [C subagent]. That is why Marten wraps it in `SOHSkippingStream`.

Fixed upstream after 9.51.0, available by upgrade
- Marten 9.55.0: runtime-codegen Roslyn native memory (j#1089), which matters only if runtime codegen runs; paged JSON streaming copies (m#5776).
- Marten 9.59.0: reference caching (j#1126); opt-in `TenantLoadBudget` for the daemon (j#1130).
- Marten 10.0, a major release on net10 and net11: UnitOfWork O(n²) walk (m#5912), pooled `bdata` (m#5919, d95c9f4e5), aggregate write cache (m#6089), allocation-free Weasel parameter-type hits (w#824), Npgsql 11 [C subagent; d95c9f4e5 and m#5912 checked by me].

Open upstream
- Single-pass parameter writing; JSON is measured twice (n#1727, n#6580).
- `ReadOnlyMemory` in all array mappings: https://github.com/npgsql/npgsql/issues/5426 [C]. H1 depends on the jsonb subset, which 9.0.4 already maps [C].
- Zero-copy `JsonDocument` and `ReadOnlySequence` reads (n#2818, n#2910).
- Reused `NpgsqlBatchCommand` accumulates bindings (n#6780). This argues against pooling batches in H4.

Not found
- No Marten issue covers H2 (async reads on buffered rows), H3 (`mt_dotnet_type` per row), or jsonb body pooling. I searched JasperFx/marten for "GetFieldValueAsync", "ResolveAsync allocation", "mt_dotnet_type read", "Utf8JsonWriter", "ReadOnlyMemory jsonb" and "SequentialAccess" [C]. Absence in search is not proof of absence [I].

Benchmarks already in the repos
- marten:src/MartenBenchmarks: BenchmarkDotNet with `[MemoryDiagnoser]`; covers EventActions, DocumentActions, LinqActions, BulkLoading. Stale at the pin, see Measurement notes [C].
- marten:src/MemoryUsageChecker: a process-memory loop, in the solution [C] Marten.slnx:84.
- marten:src/EventAppenderPerfTester: wall-clock only, with Results.md [C].
- marten:src/Marten.ScaleTesting: daemon rebuild load harness with an `NpgsqlCommandCounter` [C] README.md:1-40.
- weasel:src/Weasel.Benchmarks: BatchBuilder, ChangeTracker, JsonRead on SQLite, SchemaMigration, with baselines in Results.md [C].
- npgsql:test/Npgsql.Benchmarks: ReadRows, ReadColumns, GetFieldValue, WriteVaryingNumberOfParameters, CommandExecuteBenchmarks, Prepare, ConnectionOpenClose [C].

## (e) Where formal methods fit, and where they do not

"As memory-efficient as it could be" has no formal specification. The minimum allocation of a .NET program depends on the JIT, the runtime version, escape analysis and the GC configuration. None of those has a formal semantics you can prove against. Allocation counts, peak heap, LOH traffic, GC pauses and throughput can only be measured. The plan above measures them.

Formal methods do earn a place where a memory change could break correctness. Each item below is a property, a tool, and the reason a cut puts it at risk.

1. Optimistic concurrency on append, in TLA+ or P.
   - Model concurrent appenders calling `mt_quick_append_events`, with a non-transactional `nextval`, the MT003 version check, and the 23505 lost-Start race.
   - Invariants: committed versions per stream are contiguous; an OCC loser advances no sequence. Upstream states the second one and fixed violations twice [C] QuickEventAppender.cs:61-64, 106-124 (#4749, #5454).
   - A fork that changes how appends are batched or bound must keep both.
2. Async daemon progression, in TLA+.
   - Model shards, the high-water detector with gaps, and the optimistic progression update ("set last_seq_id = ceiling where last_seq_id = floor") [C] EventLoader.cs:247-252 (#5501).
   - Safety: no event skipped or applied twice per shard. Liveness: progress resumes after a gap closes.
   - H2, H3, H6 and H12 change the daemon's read loop; the model fixes what they must preserve.
3. Pooled-buffer lifetime, in P or TLA+ as a small state machine: rent, bind, execute, retry, dispose, return.
   - Invariant: no buffer returns to the pool while a batch that references it can still execute.
   - H1 adds exactly this risk, and m#5262 and m#5570 show it already failed twice.
   - Systematic concurrency testing of the real code, such as Coyote-style schedule exploration, is the cheaper check of the implementation [I].
4. Output equivalence of each fork change. This is checking, not proof.
   - A proof that a C# change preserves byte-identical SQL needs formal semantics for C#, STJ and Npgsql, which do not exist in usable form.
   - The practical substitute is differential testing. For a corpus of sessions, record each command's text, parameter types and serialized parameter bytes, ideally the PostgreSQL `Bind` messages captured by a proxy, and assert equality between upstream 9.51.0 and the fork.
   - Add property-based generators (CsCheck or FsCheck) for event shapes, metadata flags, tenancy and append modes.
   - This proves equality on the tested inputs only.

What stays empirical: bytes per operation, peak and retained heap, Gen0/1/2 rates, LOH allocations, latency and throughput. The claim "the fork cuts memory" is a measured claim with a run count, a spread and a named limiter, never a theorem.
