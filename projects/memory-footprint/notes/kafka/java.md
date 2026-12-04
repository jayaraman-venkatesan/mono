# Apache Kafka Java client (kafka-clients 4.4.0), memory reconnaissance

Goal: rank testable hypotheses for cutting the client's memory footprint, each provable by measurement. Nothing is measured here.

Source: apache/kafka tag 4.4.0, commit 1156b27 (`Bump version to 4.4.0`). Paths below are relative to `clients/src/main/java/org/apache/kafka/`. Labels: [checked] means I read the line or page. [inferred] means I did not.

## Memory model

### Produce path

1. `send()` → `doSend()`. The user serializer returns a fresh `byte[]` for key and value, which is copy 1 (`clients/producer/KafkaProducer.java:1078-1093`) [checked].
2. A size estimate is checked against `max.request.size` and `buffer.memory` (`KafkaProducer.java:1104-1106`, `1243-1253`) [checked].
3. `RecordAccumulator.append` tries the open batch first. If there is none, it calls `free.allocate(max(batch.size, estimate), maxTimeToBlock)` outside the deque lock (`clients/producer/internals/RecordAccumulator.java:331-336`) [checked]. `maxTimeToBlock` is `max.block.ms` minus the time already spent waiting on metadata (`KafkaProducer.java:1076`) [checked].
4. `MemoryRecordsBuilder` wraps the buffer in a `ByteBufferOutputStream` and builds the compression stream once per batch, when the batch is created (`common/record/internal/MemoryRecordsBuilder.java:143`, `201`) [checked]. `DefaultRecord.writeTo` copies key and value into that stream, which is copy 2 (`MemoryRecordsBuilder.java:768`) [checked].
5. When a batch is full, `closeForRecordAppends` releases the compressor (`RecordAccumulator.java:476-479`) [checked]. Drain calls `batch.close()` (`RecordAccumulator.java:977-978`) [checked].
6. The request is built with no copy. `SendBuilder.writeRecords` adds the batch's own `ByteBuffer` to the send (`common/protocol/SendBuilder.java:137-143`) [checked]. The socket write of a heap buffer goes through a JDK temporary direct buffer [inferred, JDK `sun.nio.ch.IOUtil` behaviour].
7. Memory goes back to the pool when the produce response completes the batch (`clients/producer/internals/Sender.java:174` `completeAndDeallocateBatch`), and when a batch expires or fails (`Sender.java:372`) [checked]. `ProducerBatch.deallocateBuffer` hands back `initialCapacity`, not the current capacity (`clients/producer/internals/ProducerBatch.java:147-148`) [checked].

**BufferPool (FULL strategy, the default).**
- The pool is a byte counter plus a free list that caches only buffers of exactly `poolableSize = batch.size` (`BufferPool.java:59-68`, `155-157`) [checked].
- Any other size is reserved from `nonPooledAvailableMemory` and then served by a fresh `ByteBuffer.allocate` on the heap (`BufferPool.java:161-166`, `216-217`, `460-461`) [checked]. When it is freed, only the counter is credited and the buffer becomes garbage (`BufferPool.java:481-488`) [checked].
- `freeUp` shrinks the free list to make room for an odd-sized request, so pooled buffers are dropped for GC (`BufferPool.java:468-471`) [checked].
- **When the pool is exhausted**, a request queues a `Condition`, collects bytes in parts as they free up, and throws `BufferExhaustedException` after `max.block.ms` (`BufferPool.java:166-205`, `232-251`) [checked]. A request larger than `buffer.memory` fails immediately (`BufferPool.java:139-143`) [checked].

**Allocations that bypass the pool or its accounting.**
- A record larger than `batch.size` gets a non-poolable buffer of its exact size. It is counted but never reused (`RecordAccumulator.java:332`, `BufferPool.java:484-488`) [checked].
- Growth of a batch past its initial buffer is not counted. `ByteBufferOutputStream.expandBuffer` allocates a new heap buffer of `max(1.1 * limit, needed)` (`common/utils/internals/ByteBufferOutputStream.java:120-122`) [checked]. This happens when the compression estimate is wrong (`MemoryRecordsBuilder.java:874-879`, `833-838`) or for the first record of a batch (`MemoryRecordsBuilder.java:885-887`) [checked]. The original pooled buffer is then not returned to the free list, because capacity no longer equals `poolableSize` (`BufferPool.java:484`) [checked].
- Split batches (after `MESSAGE_TOO_LARGE`) use `ByteBuffer.allocate` outside the pool (`ProducerBatch.java:425-428`, `RecordAccumulator.java:1089-1090`) [checked].
- A batch that is still in flight when it is deallocated credits the pool with a newly allocated buffer (`ProducerBatch.java:157-158`, KAFKA-19012) [checked].
- Compressed output is written into the same batch buffer (`MemoryRecordsBuilder.java:143`) [checked]. The compressor's own working buffers sit outside the pool (next list).

**Compression stream state per open batch.** Each is built in `wrapForOutput`, called once per batch, and is never pooled except where noted.

| codec | heap per batch | native per batch | source |
|---|---|---|---|
| gzip | `BufferedOutputStream` 16 KB + `GzipOutputStream` 8 KB | zlib `Deflater` state, about 256 KB at the default level [inferred] | `common/compress/GzipCompression.java:54` [checked] |
| snappy | none from Kafka. snappy-java uses its global `CachedBufferAllocator` [inferred, per the PR 19260 review] | none | `SnappyCompression.java:46` [checked] |
| lz4 | `byte[65536]` block plus `byte[maxCompressedLength(65536)]` (about 65.8 KB), about 131 KB in all, **allocated for every batch** | none | `Lz4Compression.java:49`, `Lz4BlockOutputStream.java:44`, `86-87`, `103`, freed at close `255-256` [checked] |
| zstd | `BufferedOutputStream` 16 KB. zstd-jni buffers come from `RecyclingBufferPool.INSTANCE` | `ZSTD_CStream` context, hundreds of KB to MB depending on level [inferred] | `ZstdCompression.java:59` [checked] |

With the default `batch.size` of 16 KB, an lz4 batch allocates about 8x its own size in compressor scratch.

**Defaults** (`clients/producer/ProducerConfig.java`, all [checked]):
- `buffer.memory` = 32 MiB (`:420`)
- `batch.size` = 16384 (`:440`)
- `linger.ms` = 5 in 4.x (`:445`, doc `:162`)
- `max.block.ms` = 60000 (`:482-487`)
- `max.request.size` = 1 MiB (`:451-456`)
- `max.in.flight.requests.per.connection` = 5 (`:520-525`)
- `send.buffer.bytes` = 128 KiB and `receive.buffer.bytes` = 32 KiB (`:449-450`)

The docs themselves say `buffer.memory` "is not a hard bound" because compression and in-flight requests use more (`ProducerConfig.java:226-231`) [checked].

**New in 4.4: an incremental allocation strategy (KIP-1332).**
- It is the internal config `buffer.memory.allocation.strategy` = `full|incremental`, default `full` (`ProducerConfig.java:421-428`, doc `:237-244`) [checked].
- `incremental` uses `ChunkedRecordAccumulator` with 16 KB chunks (`ChunkedRecordAccumulator.java:59`, `KafkaProducer.java:458-508`) [checked].
- It throws `ConfigException` if compression is on (`KafkaProducer.java:474-479`, TODO KAFKA-20579) [checked].
- On send it flattens the chunks into a contiguous copy (`ChunkedByteBufferOutputStream.java:36-38`, `203`, TODO KAFKA-20580) [checked].

**Producer worst case** [inferred from the above]:

`heap ≈ buffer.memory + Σ_open-batches codec scratch + Σ unaccounted expandBuffer growth + transient serializer byte[]`, plus native codec state and temporary direct buffers (one cache per thread).

The number of open batches is up to one per partition that is receiving appends. Keyed traffic over N partitions gives N open batches. The sticky partitioner for keyless records keeps it near one per topic.

### Consume path (Classic and Async share the fetch core)

- **Request shaping.** Both consumers prepare fetches with `AbstractFetch.prepareFetchRequests` (`clients/consumer/internals/AbstractFetch.java:420-498`) [checked]. Classic calls it from the application thread through `Fetcher.sendFetches`, and pipelines the next fetch before it returns records (`ClassicKafkaConsumer.java:662-671`) [checked]. Async calls it from the background thread through `FetchRequestManager.poll` (`FetchRequestManager.java:118-132`) [checked]. Each request carries `fetch.max.bytes` and, per partition, `max.partition.fetch.bytes` (`AbstractFetch.java:316`, `478-483`, `FetchConfig.java:82-87`) [checked].
- **Prefetch rules.** These are the only bound on memory.
  - Only partitions with no buffered data are fetched (`AbstractFetch.java:343-350`, `429-432`) [checked].
  - At most one fetch is in flight per node (`AbstractFetch.java:462-464`, `329`) [checked].
  - No fetch goes to a node that leads any buffered partition that is *fetchable* (`AbstractFetch.java:465-470`, `641-653`) [checked].
  - Paused partitions are skipped when `bufferedNodes` is computed (`AbstractFetch.java:645-646`) [checked]. Their `CompletedFetch` is put back in the buffer (`FetchCollector.java:125-143`) [checked]. So a node whose only buffered partitions are paused gets fetched again while the old data stays.
- **Receive.** The client `Selector` uses `NetworkReceive.UNLIMITED` and `MemoryPool.NONE` (`common/network/Selector.java:228-233`, `213`, `ClientUtils.java:279`) [checked]. `NetworkReceive` reads the 4-byte size and then makes one heap allocation of the whole response with `ByteBuffer.allocate(size)` (`NetworkReceive.java:84-105`, `common/memory/MemoryPool.java:27-30`) [checked]. The client has no MemoryPool. KIP-72's pool is broker-only.
- **Socket read.** Plaintext calls `socketChannel.read(heapBuffer)` on the whole remaining buffer (`PlaintextTransportLayer.java:101-102`, `NetworkReceive.java:108`) [checked]. The JDK copies through a temporary direct buffer of `dst.remaining()` bytes and caches it per thread [inferred]. KAFKA-3552 and KAFKA-12507 show stack traces through exactly `IOUtil.read → Util.getTemporaryDirectBuffer` from `PlaintextTransportLayer.read` [checked, JIRA]. SSL reads into its own heap `netReadBuffer`, `netWriteBuffer` and `appReadBuffer`, about the TLS packet size each per connection (`SslTransportLayer.java:118-120`) [checked], so SSL avoids the large temporary buffer [inferred].
- **Parse without a copy.** `Readable.readRecords` → `ByteBufferAccessor.readByteBuffer` returns `buf.slice()` (`common/protocol/Readable.java:65-72`, `ByteBufferAccessor.java:74-78`) [checked]. Each partition's `MemoryRecords` is a view on the **whole** response `byte[]`.
- **Hold.** `AbstractFetch.handleFetchSuccess` wraps each partition in a `CompletedFetch` that keeps `partitionData` (`AbstractFetch.java:217-225`, `CompletedFetch.java:95-98`) [checked], and puts it in `FetchBuffer` (a `ConcurrentLinkedQueue`, `FetchBuffer.java:53`, `64`) [checked]. The response `byte[]` stays reachable until every `CompletedFetch` from it is drained or dropped [inferred, Java slice semantics].
- **Decompress.** There is one `BufferSupplier.create()` per fetcher (`AbstractFetch.java:100`) [checked]. It caches one buffer per size (`common/utils/internals/BufferSupplier.java:66-90`) [checked]. Each codec's input stream is wrapped in `ChunkedBytesStream`, whose middle buffer comes from the supplier: 16 KB for gzip and zstd, 2 KB for lz4 and snappy (`GzipCompression.java:70-82`, `ZstdCompression.java:68-108`, `Lz4Compression.java:58-71`, `SnappyCompression.java:57-71`) [checked]. The lz4 block buffer also comes from the supplier (`Lz4BlockInputStream.java:97`, `266`) [checked].
- **Records.** Uncompressed key and value are slices of the response (`DefaultRecord.java:347-352`) [checked]. **Compressed** batches allocate a new `ByteBuffer` per record of `sizeOfBodyInBytes` (`DefaultRecord.java:302`, via `DefaultRecordBatch.java:279-293`, `CompletedFetch.java:226`) [checked].
- **Deserialize.** `parseRecord` passes the `ByteBuffer` (`CompletedFetch.java:317-329`) [checked]. The default `Deserializer.deserialize(topic, headers, ByteBuffer)` copies with `Utils.toNullableArray` (`common/serialization/Deserializer.java:115-116`) [checked]. `ByteArrayDeserializer` does not override it, so it always copies (`ByteArrayDeserializer.java:23-29`) [checked]. `StringDeserializer` decodes straight from the backing array (`StringDeserializer.java:64-72`) [checked]. `ByteBufferDeserializer` returns the slice itself (`ByteBufferDeserializer.java:35-37`) [checked].
- **Defaults** (`clients/consumer/ConsumerConfig.java`, all [checked]):
  - `fetch.max.bytes` = 50 MiB (`:225`, `:534-539`)
  - `max.partition.fetch.bytes` = 1 MiB (`:250`, `:510-515`)
  - `fetch.min.bytes` = 1 (`:212`)
  - `fetch.max.wait.ms` = 500 (`:235`)
  - `max.poll.records` = 500 (`:100`, `:652-657`)
  - `receive.buffer.bytes` = 64 KiB (`:522-527`)
  - `check.crcs` = true (`:581-585`)
  - Both byte limits are soft. The first batch is returned even if it is larger (`ConsumerConfig.java:216-222`, `244-249`) [checked].

**Worst-case consumer memory.** It scales with **broker count**, capped by partition count.

`Heap_fetch ≈ Σ_{b ∈ leaders} min(F, P_b · M) + Σ_{paused-pinned responses} R + T · max_b R_b (direct) + records in flight to the app`

- F is `fetch.max.bytes`. M is `max.partition.fetch.bytes`. P_b is the number of assigned partitions led by broker b.
- R_b ≤ max(F, first batch) is the response size.
- T is the number of threads that do socket reads: in Classic, the app thread plus the heartbeat thread; in Async, the background thread [inferred].
- The first term holds because there is one in-flight request or buffered response per node (`AbstractFetch.java:462-470`) [checked], and each response is allocated whole (`NetworkReceive.java:103`) [checked].
- Under defaults, with B brokers each leading at least 50 backlogged partitions, the result is about B × 50 MiB. Six brokers give about 300 MiB, and 30 brokers about 1.5 GiB [inferred arithmetic].
- With fewer partitions per broker, it is about P × 1 MiB in total.
- Paused partitions add up to one full response each (≤ 50 MiB), even though each partition's own slice is at most 1 MiB. This is the pinning effect (`AbstractFetch.java:645-646`, `FetchCollector.java:125-143`, `ByteBufferAccessor.java:75`) [checked chain, inferred effect].

## Bounding configs

| config | client | default | unit | scope | bound |
|---|---|---|---|---|---|
| `buffer.memory` | producer | 33554432 | bytes | per producer | Bounded for pooled batch bytes only. Codec scratch, `expandBuffer` growth and split batches are outside it (`ProducerConfig.java:226-231`, `420`) |
| `batch.size` | producer | 16384 | bytes | per partition batch | In `full` mode each open batch reserves it, so pool demand scales with N active partitions until `buffer.memory` blocks (`:440`, `RecordAccumulator.java:332`) |
| `buffer.memory.allocation.strategy` (internal) | producer | `full` | enum | per producer | `incremental` makes pool use scale with buffered bytes, not with N. Not usable with compression in 4.4 (`:421-428`, `KafkaProducer.java:474-479`) |
| `linger.ms` | producer | 5 | ms | per batch | Time bound. More linger means larger, longer-lived batches (`:445`) |
| `max.block.ms` | producer | 60000 | ms | per send | Bounds the wait for the pool, then `BufferExhaustedException` (`:482-487`, `BufferPool.java:232-251`) |
| `max.request.size` | producer | 1048576 | bytes | per request and per record | Bounded (`:451-456`, `KafkaProducer.java:1244`) |
| `max.in.flight.requests.per.connection` | both | 5 | count | per connection | Producer: in-flight batches stay inside `buffer.memory` (`:520-525`). The consumer ignores it for fetches, which have their own one-per-node rule |
| `compression.type` and `compression.*.level` | producer | none, codec defaults | enum, int | per batch | Codec state scales with N open batches and is unbounded by config (`:436-439`) |
| `send.buffer.bytes` | both | 128 KiB | bytes | per socket (kernel) | Kernel memory, not heap (`ProducerConfig.java:449`, `ConsumerConfig.java:516-521`) |
| `receive.buffer.bytes` | producer / consumer | 32 KiB / 64 KiB | bytes | per socket (kernel) | Kernel memory. Does not cap the heap response buffer (`ProducerConfig.java:450`, `ConsumerConfig.java:522-527`) |
| `fetch.max.bytes` | consumer | 52428800 | bytes | per fetch request (per broker) | Scales with B. Soft limit (`ConsumerConfig.java:225`, `534-539`) |
| `max.partition.fetch.bytes` | consumer | 1048576 | bytes | per partition per request | Scales with P. Soft limit (`:250`, `510-515`) |
| `fetch.min.bytes` | consumer | 1 | bytes | per request | Lower bound only. No memory cap (`:212`, `528-533`) |
| `fetch.max.wait.ms` | consumer | 500 | ms | per request | Time bound (`:235`, `540-545`) |
| `max.poll.records` | consumer | 500 | records | per `poll()` | Bounds the materialized `ConsumerRecord`s and deserialized objects per poll, not buffered bytes (`:100`, `652-657`, `FetchCollector.java:94-97`) |
| `check.crcs` | consumer | true | bool | per batch | CPU only. No allocation (`:581-585`) |
| (none) | consumer | n/a | n/a | total fetch memory | **Unbounded across brokers.** KIP-81 / KAFKA-4133 never shipped |

## Copies

**Producer**, per record, with no compression:
1. User object → `byte[]` from the serializer (`KafkaProducer.java:1080`, `1088`).
2. `byte[]` → batch `ByteBuffer` (`MemoryRecordsBuilder.java:768`).
3. Heap batch → JDK temporary direct buffer on socket write [inferred].

With gzip or zstd, step 2 goes through a 16 KB `BufferedOutputStream`, then the codec, then the batch buffer (`GzipCompression.java:54`, `ZstdCompression.java:59`). With lz4, it goes through the 64 KB block `byte[]`, then the compressed `byte[]`, then the batch buffer (`Lz4BlockOutputStream.java:153-154`). Incremental mode adds a flatten copy (`ChunkedByteBufferOutputStream.java:36-38`).

**Consumer**, uncompressed:
1. Socket → JDK temporary direct buffer → heap response `byte[]` [inferred JDK, `NetworkReceive.java:108`].
2. Record slice → `byte[]` in the `Deserializer` default, avoided by String and ByteBuffer deserializers (`Deserializer.java:115-116`).

**Consumer**, compressed:
1. Socket → response, as above.
2. Codec → `ChunkedBytesStream` middle buffer, pooled.
3. → per-record `ByteBuffer.allocate(sizeOfBody)` (`DefaultRecord.java:302`), allocated once per record.
4. → deserializer `byte[]`.

## Prior art

Ten search calls: five JIRA REST, five `gh`.

| id | title | state | date | gist | fixed in | mark |
|---|---|---|---|---|---|---|
| [KAFKA-20576](https://issues.apache.org/jira/browse/KAFKA-20576) / [KIP-1332](https://cwiki.apache.org/confluence/display/KAFKA/KIP-1332%3A+Dynamic+memory+allocation+for+the+Kafka+producer) | Dynamic memory allocation for the KafkaProducer | Open | 2026-05 | Chunked incremental pool, so memory follows buffered bytes and not active partitions | partly in 4.4 (internal) | open [checked] |
| KAFKA-20577 | Producer configuration to define allocation strategy | Resolved Fixed | 2026-05-13 | Adds `buffer.memory.allocation.strategy` | 4.4.0 | fixed [checked] |
| KAFKA-20579 | Implement dynamic allocation for compressed data | In Progress | 2026-05-13 | Compression is rejected in incremental mode today | target 4.5.0 | open [checked] |
| KAFKA-20580 | Scatter-gather support for producer dynamic allocation | Open | 2026-05-13 | Removes the flatten copy on send | target 4.5.0 | open [checked] |
| KAFKA-20859, KAFKA-21459, KAFKA-21470, KAFKA-20763 | Sizing cost, non-16 KB-multiple `buffer.memory`, spurious timeouts at `max.block.ms=0`, make the config public | Open / Patch Avail / In Progress | 2026-07 to 11 | Follow-ups on KIP-1332 | none | open [checked] |
| [KAFKA-19025](https://issues.apache.org/jira/browse/KAFKA-19025), [PR 19260](https://github.com/apache/kafka/pull/19260) | Reuse buffers for LZ4 compression | Won't Do; PR closed unmerged | 2025-03-21 | Proposed reusing lz4's per-batch block buffers. The review asked why not `BufferSupplier` and noted that snappy and zstd already recycle. No reason given for closing | none | open in effect [checked] |
| [KAFKA-4133](https://issues.apache.org/jira/browse/KAFKA-4133) | Provide a configuration to control consumer max in-flight fetches | Open | 2016-09-06 | Consumer fetches all brokers in parallel, so total memory is hard to bound | none | open [checked] |
| [KIP-81](https://cwiki.apache.org/confluence/display/KAFKA/KIP-81%3A+Bound+Fetch+memory+usage+in+the+consumer) | Bound fetch memory usage in the consumer | Never adopted [inferred status] | 2016 | Client MemoryPool for fetch responses. The client still uses `MemoryPool.NONE` (`Selector.java:213`) | none | open [inferred] |
| [KAFKA-4602](https://issues.apache.org/jira/browse/KAFKA-4602) (KIP-72) | Allow putting a bound on memory consumed by incoming requests | Resolved Fixed | 2017-01-06 | Broker-side `MemoryPool` only | 1.0.0 | fixed, broker only [checked] |
| [KAFKA-3552](https://issues.apache.org/jira/browse/KAFKA-3552) | New Consumer: OutOfMemoryError: Direct buffer memory | Open | 2016-04-12 | Stack through `PlaintextTransportLayer.read → Util.getTemporaryDirectBuffer` | none | known, open [checked] |
| [KAFKA-12507](https://issues.apache.org/jira/browse/KAFKA-12507) | OutOfMemoryError: Direct buffer memory | Open | 2021-03-19 | Same temporary-direct-buffer path (broker side) | none | known, open [checked] |
| [KAFKA-7422](https://issues.apache.org/jira/browse/KAFKA-7422) | Huge memory consumption (leak?) by Kafka Producer | Open | 2018-09-19 | Heap dump shows a 352 MB `byte[]` held by `Selector`/`KafkaChannel` | none | open [checked] |
| [KAFKA-4802](https://issues.apache.org/jira/browse/KAFKA-4802) | Support direct ByteBuffer serializers/deserializers in clients | Open | 2017-02-25 | Serializer `byte[]` is pure garbage on the produce path | none (ByteBuffer deserialize exists now) | open for serializers [checked] |
| [KAFKA-19877](https://issues.apache.org/jira/browse/KAFKA-19877) | Clarify Deserializer contract around ByteBuffer position, limit | Open | 2025-11-11 | Aliasing contract for the ByteBuffer deserializer | none | open [checked] |
| [KAFKA-14633](https://issues.apache.org/jira/browse/KAFKA-14633) | Use BufferSupplier to allocate the intermediate decompressed buffer | Resolved Fixed | 2023-01-18 | Origin of `ChunkedBytesStream` | 3.6.0 | fixed [checked] |
| KAFKA-14634 / KAFKA-14635 | Size the decompression buffer dynamically / direct buffers for zstd | Open | 2023-01-18 | Remaining decompression copies | none | open [checked] |
| [KAFKA-10470](https://issues.apache.org/jira/browse/KAFKA-10470) | zstd decompression with small batches is slow and causes excessive GC | Resolved Fixed | 2020-09-08 | Decompression buffer recycling | 2.8.0 | fixed [checked] |
| KAFKA-12627 | Unify MemoryPool and BufferSupplier | Open | 2021-04-07 | Two buffer abstractions | none | open [checked] |
| KAFKA-3937 | Clients leak native memory for longer than needed with compressed messages | Resolved Fixed | 2016-07-08 | Native codec state held too long | 0.10.1.0 | fixed [checked] |
| KAFKA-19012 | Inflight batch deallocation | n/a | n/a | Source of the `ByteBuffer.allocate` credit in `ProducerBatch.java:157-158` | n/a | known [checked via code comment only] |

## Hypotheses

Ranked by expected bytes saved × reach ÷ fix size.

### K1. Per-batch compressor scratch on the producer, unpooled and outside `buffer.memory`
- **Path.** `MemoryRecordsBuilder.java:143` → `Lz4Compression.java:49` → `Lz4BlockOutputStream.java:86-87`. The same pattern applies to gzip (`GzipCompression.java:54`) and zstd (`ZstdCompression.java:59`).
- **Suspected waste.** lz4 allocates about 131 KB of heap per batch, which is 8x a 16 KB batch. gzip uses 24 KB of heap plus about 256 KB of native deflate state per batch [inferred]. zstd uses a native CStream per batch [inferred]. Live scratch scales with the number of open batches, about N partitions for keyed traffic. Allocation churn scales with the batch rate.
- **Evidence.** All of the above is [checked]. KAFKA-19025 was attempted and closed without a technical rejection [checked]. The `buffer.memory` doc admits the gap (`ProducerConfig.java:229-231`) [checked].
- **How to measure.**
  - JFR `jdk.ObjectAllocationSample` or async-profiler `-e alloc`. Report bytes per record and per batch, grouped by `Lz4BlockOutputStream.<init>`.
  - Peak heap after GC, with N ∈ {1, 100, 1000} keyed partitions, codec ∈ {none, lz4, gzip, zstd}, and `linger.ms` ∈ {5, 100}.
  - NMT (`-XX:NativeMemoryTracking=summary`) for gzip and zstd native state.
- **Likely fix.**
  - lz4: lease the block and compressed arrays from a per-producer `BufferSupplier` or a ThreadLocal, and return them in `close()`.
  - gzip: reuse `Deflater` through `reset()`.
  - Optionally count codec scratch against `buffer.memory`.
- **Reach.** Every compressing Java producer: Streams, Connect, MirrorMaker.

### K2. Plaintext socket reads pin a direct buffer the size of the response, per thread
- **Path.** `NetworkReceive.java:103-108` → `PlaintextTransportLayer.java:102` → JDK `IOUtil.read` → `Util.getTemporaryDirectBuffer(dst.remaining())`.
- **Suspected waste.** Native memory up to the largest response (≤ 50 MiB by default, more with large first batches) per network thread, cached without limit unless `-Djdk.nio.maxCachedBufferSize` is set [inferred]. It is invisible in heap dumps.
- **Evidence.** The code path is [checked]. KAFKA-3552 and KAFKA-12507 stack traces are [checked]. The JDK caching behaviour is [inferred].
- **How to measure.**
  - `BufferPoolMXBean("direct")` `MemoryUsed`, NMT `Other`, and RSS minus heap.
  - Vary `fetch.max.bytes` ∈ {1, 10, 50} MiB and broker count B, on plaintext vs SSL.
  - Repeat with `-Djdk.nio.maxCachedBufferSize=262144` as the control.
- **Likely fix.** Read through a bounded view in `NetworkReceive.readFrom`: a `duplicate()` with `limit = position + 256 KiB`, so the JDK's temporary buffer stays small. It is a few lines in one file.
- **Reach.** Every plaintext consumer, plus producers that receive large responses.

### K3. A small partition slice pins a whole fetch response, and total fetch memory scales with broker count
- **Path.** `ByteBufferAccessor.java:75` slice → `CompletedFetch.java:95-98` → `FetchBuffer`. Pausing re-queues the fetch (`FetchCollector.java:125-143`). The node gating skips paused partitions (`AbstractFetch.java:645-646`).
- **Suspected waste.**
  - A paused or slow partition holding ≤ 1 MiB keeps a 50 MiB `byte[]` alive while new fetches go to the same broker.
  - Peak fetch heap is about Σ_b min(F, P_b · M), so it grows linearly with B, and nothing bounds it overall (KAFKA-4133 is open).
- **Evidence.** The chain is [checked]. The pinning effect is [inferred].
- **How to measure.**
  - Heap after GC and a dominator tree of `byte[]` held by `CompletedFetch`.
  - Peak heap vs B ∈ {1, 3, 6, 12} and P ∈ {12, 120, 1200}.
  - A pause/resume workload (as in Kafka Streams backpressure) where paused share ∈ {0, 10%, 50%}, run on Classic and Async.
- **Likely fix.** When a paused `CompletedFetch` is re-queued, compact (copy) its remaining slice if it is much smaller than the backing array. Or add a client fetch memory budget (revive KIP-81 or `max.in.flight.fetches`).
- **Reach.** Consumers with many brokers, and Kafka Streams, which pauses partitions.

### K4. Per-record heap buffers on the compressed consume path
- **Path.** `DefaultRecordBatch.java:279-293` → `DefaultRecord.java:302`. Then `Deserializer.java:115-116` copies again for `byte[]` deserializers.
- **Suspected waste.** Two short-lived copies per record (body buffer plus `byte[]`) where one batch-level decompression into a pooled buffer, sliced per record, would do. That leaves one copy, and none for String or ByteBuffer deserializers.
- **Evidence.** [checked].
- **How to measure.** async-profiler alloc mode. Report allocated bytes per consumed record and GC count per GB consumed, for each codec × {ByteArray, String} deserializer and record sizes {100 B, 1 KB, 10 KB}.
- **Likely fix.**
  - Decompress the batch into a `BufferSupplier` buffer and slice records out of it. This is safe only when the deserializer copies, so gate it on the deserializer type. KAFKA-19877 covers the aliasing contract.
  - Add a ByteBuffer override to `ByteArrayDeserializer` that uses `array()` when the slice spans the whole array. This is rarely possible.
- **Reach.** All compressed topics. zstd and lz4 dominate in practice [inferred].

### K5. The full-strategy pool reserves `batch.size` per active partition
- **Path.** `RecordAccumulator.java:332-336`, `BufferPool.java:155-217`.
- **Suspected waste.** With N partitions at low rate, each batch holds 16 KB (or a larger `batch.size`) for a few hundred bytes of data. That hits `max.block.ms` stalls early, or tempts users into larger `buffer.memory`. Every `expandBuffer` also discards a pooled buffer to GC.
- **Evidence.** [checked]. KIP-1332 targets this and ships as internal in 4.4 [checked].
- **How to measure.** Bytes in the pool vs bytes appended (`buffer-available-bytes` vs `record-size-avg`), and heap after GC, with N ∈ {10, 1000, 10000}, rate ∈ {low, high}, `batch.size` ∈ {16 KB, 256 KB}, on `full` vs `incremental`.
- **Likely fix.** Already upstream (KIP-1332). The open gaps are compression (KAFKA-20579) and the flatten copy (KAFKA-20580). Measuring it is still valuable as a baseline for K1.
- **Reach.** Many-partition producers. This one is known.

### K6. The serializer's `byte[]` is pure garbage
- **Path.** `KafkaProducer.java:1078-1093`, then `MemoryRecordsBuilder.java:768`.
- **Suspected waste.** One key and one value `byte[]` per record, copied right away.
- **Evidence.** [checked]. KAFKA-4802 is open [checked].
- **How to measure.** Allocated bytes per record grouped by the `serialize` frames.
- **Likely fix.** A new `Serializer` method that writes into a provided `ByteBuffer` or `OutputStream`. That is a public API change and needs a KIP.
- **Reach.** Universal, but the most expensive change to land.
