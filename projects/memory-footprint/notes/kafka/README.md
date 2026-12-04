# Kafka client memory footprint: reconnaissance

Date: 2026-12-01. Read-only. Nothing was built, run or measured.

Goal: pick which Kafka clients to study first for memory-footprint reductions, and rank testable hypotheses that a later measurement can confirm or kill. The owner runs .NET on Orleans, so librdkafka and confluent-kafka-dotnet carry the most weight.

Labels. [checked] means the line or page was read. [inferred] means it was reasoned from code nearby, from runtime knowledge, or from arithmetic. Every file:line cites the commit named in the Sources table. Paths for librdkafka are under `src/` unless they name `CONFIGURATION.md` or `CHANGELOG.md`. Java paths are under `clients/src/main/java/org/apache/kafka/`.

Detailed notes, with the full citation set for each lane, are next to this file:

- [librdkafka.md](librdkafka.md)
- [dotnet-python.md](dotnet-python.md)
- [go-rust-js.md](go-rust-js.md)
- [java.md](java.md)
- [pure.md](pure.md) (franz-go, kafka-go, KafkaJS)

Clones are in `src/`, made with `--filter=blob:none` at the release tag.

## Sources

| Client | Repo | Tag | Commit |
|---|---|---|---|
| librdkafka | confluentinc/librdkafka | v2.16.0 | c6c9973 |
| confluent-kafka-dotnet | confluentinc/confluent-kafka-dotnet | v2.16.0 | 56ef87d |
| confluent-kafka-python | confluentinc/confluent-kafka-python | v2.16.2 | 47911aa |
| confluent-kafka-go | confluentinc/confluent-kafka-go | v2.16.1 | ab81f8c |
| Apache Kafka Java client | apache/kafka (sparse, depth 1) | 4.4.0 | 1156b27 |
| franz-go | twmb/franz-go | v1.22.3 | 78bf4a9 |
| segmentio/kafka-go | segmentio/kafka-go | v0.4.51 | 2e0b396 |
| rust-rdkafka | fede1024/rust-rdkafka | v0.40.0 | 0dda397 |
| KafkaJS | tulios/kafkajs | v2.2.4 | c084728 |
| Confluent JS | confluentinc/confluent-kafka-javascript | v1.11.0 | c38afb3 |
| Orleans Kafka stream provider (not cloned, read with `gh api`) | jonathansant/Orleans.Streams.Kafka | master | d9d3f34 (2024-02-29) |

## (a) Versions and architecture

Versions and dates come from each package registry on 2026-12-01 [checked]. Popularity comes from registry download APIs where they exist and from the GitHub API otherwise [checked]. The Go module proxy and Maven Central publish no download counts, so those rows use stars.

| Client | Language | Version | Registry date | Wraps | Maintenance | Popularity |
|---|---|---|---|---|---|---|
| librdkafka | C | 2.16.0 | 2026-10-06 (GitHub release; NuGet `librdkafka.redist` same day) | none, it is the core | active, last push 2026-12-02 | 1,090 stars; `librdkafka.redist` 290.0M NuGet downloads |
| confluent-kafka-dotnet | C# | Confluent.Kafka 2.16.0 | 2026-10-07 (NuGet) | librdkafka 2.16.0 (`src/Confluent.Kafka/Confluent.Kafka.csproj:27`) [checked] | active | 300.2M NuGet downloads; 280 stars |
| confluent-kafka-python | Python + C extension | 2.16.2 | 2026-11-18 (PyPI) | librdkafka v2.16.0 (`.semaphore/semaphore.yml:10-11`) [checked] | active | 47.2M PyPI downloads last month; 528 stars |
| confluent-kafka-go | Go + cgo | v2.16.1 | 2026-10-27 (Go proxy) | librdkafka 2.16.0, vendored (`kafka/librdkafka_vendor/rdkafka.h:170` is `0x021000ff`) [checked] | active | 5,175 stars |
| Apache Kafka Java client | Java | kafka-clients 4.4.0 | 2026-10-06 (Maven Central pom Last-Modified) | none | active (ASF) | 34,400 stars on apache/kafka |
| franz-go | Go | v1.22.3 | 2026-11-09 (Go proxy) | none | active, 11 open issues | 3,169 stars |
| segmentio/kafka-go | Go | v0.4.51 | 2026-04-23 (Go proxy) | none | slow: memory PRs open since 2023 (#1193, #1117) | 8,644 stars |
| rust-rdkafka | Rust | rdkafka 0.40.0 | 2026-11-21 (crates.io) | librdkafka 2.16.0 (`rdkafka-sys/Cargo.toml:3` is `4.11.0+2.16.0`; submodule at c6c9973) [checked] | active | 46.3M crates.io downloads, 10.8M recent; 2,021 stars |
| KafkaJS | JavaScript | 2.2.4 | 2023-02-27 (npm) | none | **unmaintained**: last commit 2024-05-16, #1603 "Looking for maintainers" open since 2023-08-08, #1753 "KafkaJS status" has no maintainer reply [checked] | 5.03M npm downloads per week; 3,994 stars |
| Confluent JS | JavaScript + C++ (NAN) | @confluentinc/kafka-javascript 1.11.0 | 2026-10-07 (npm) | librdkafka 2.16.0 (`package.json:5`; submodule `deps/librdkafka` at c6c9973) [checked] | active | 1.30M npm downloads per week; 313 stars |

Five of the ten clients wrap the same librdkafka commit, c6c9973 [checked]. A fix in librdkafka reaches C, C#, Python, Go and Rust, plus JavaScript through the Confluent client. The four pure clients (Java, franz-go, kafka-go, KafkaJS) each need their own fix.

## (b) Per-client memory model

### librdkafka 2.16.0 (C)

Produce path:

- **One malloc per message.** It holds a ~176 B `rd_kafka_msg_t`, the key (always copied) and, under `RD_KAFKA_MSG_F_COPY`, the payload (`rdkafka_msg.c:156-202`) [checked; struct size inferred]. All five wrappers produce with `F_COPY`: .NET `Impl/SafeKafkaHandle.cs:411`, Python `src/confluent_kafka/src/Producer.c:213-222`, Go `kafka/producer.go:299-306`, Rust `src/producer/base_producer.rs:478`, JS `src/producer.cc:241` [checked].
- **The queue limit counts payload bytes only.** `rd_kafka_curr_msgs_add` gets the payload length (`rdkafka_msg.c:252-258`) [checked]. The struct, key, headers, request-buffer copy and compression buffers are not counted.
- **Request building.** One ProduceRequest per partition per broker (`rdkafka_request.c:5078-5097`) [checked]. The writer copies a payload of at most `message.copy.max.bytes` (65535) into the request buffer, and references larger ones (`rdkafka_msgset_writer.c:555-562`) [checked]. The main write loop passes `free_cb = NULL` (`rdkafka_msgset_writer.c:899-900`) [checked], so the message keeps its own copy. A payload of 64 KB or less is held twice until the response arrives.
- **Preallocation.** The request buffer is sized from queued bytes plus 36 B per message, capped at `message.max.bytes`, not at `batch.size` (`rdkafka_msgset_writer.c:338-357`) [checked]. The write loop stops at `min(message.max.bytes, batch.size)` (`rdkafka_msgset_writer.c:819-821`) [checked]. It also preallocates `msgcntmax/2 + 10` segment headers of about 72 B each, outside the cap (`rdkafka_msgset_writer.c:363-366`) [checked; 72 B inferred].
- **Compression.** Each codec allocates a worst-case-bound output buffer per batch: gzip `deflateBound`, snappy `snappy_max_compressed_length`, lz4 `LZ4F_compressBound + 1000`, zstd `ZSTD_compressBound` plus a new `ZSTD_CStream` per batch (`rdkafka_msgset_writer.c:976-977, 1065-1066`; `rdkafka_lz4.c:359-368`; `rdkafka_zstd.c:134-145`) [checked].
- **Free time.** Acked messages become a delivery-report op on the reply queue and are freed only when the application polls (`rdkafka_broker.c:3148-3171`) [checked]. They stay counted against `queue.buffering.max.*` until then.

Consume path:

- **Response buffer.** Each fetch response is one contiguous allocation of up to `receive.message.max.bytes` (`rdkafka_transport.c:477-524`) [checked]. At most one fetch is outstanding per broker (`CONFIGURATION.md:13`) [checked].
- **Zero copy, with pinning.** Each record becomes a FETCH op that takes a ref on the response buffer. Key and payload point into it (`rdkafka_op.c:985-1007`) [checked]. One retained message keeps the whole response, or the whole decompressed batch, alive [inferred from the refcount].
- **Per-message overhead.** About 300 B per queued message for the op [inferred from `rdkafka_op.h:316-360`]. `rko_len` is the payload length only (`rdkafka_op.c:1007`) [checked].
- **Prefetch limit.** Fetching stops when the fetch queue holds `queued.min.messages` (100000) messages or `queued.max.messages.kbytes × 1000` bytes (`rdkafka_fetcher.c:3764-3778`; `rdkafka.c:2766-2767`) [checked]. The queue size follows forwarding (`rdkafka_queue.h:638-667`) [checked]. For `subscribe()` and `assign()`, every partition queue forwards to the one consumer queue (`rdkafka_assignment.c:624-627`) [checked], so the limit is per consumer. For the legacy API and for separate partition queues it is per partition (`CONFIGURATION.md:142`) [checked].
- **Decompression.** zstd without a content size starts at 2× the input and grows to 3× the previous size on each retry. lz4 without a content size starts at `min(4 × input, message.max.bytes)` and grows by 3/4. No codec shrinks the buffer to the real size (`rdkafka_zstd.c:45-95`; `rdkafka_lz4.c:222-231, 272-290`) [checked].

Worst-case consumer memory [inferred from the lines above]:

```
High-level consumer:  M ≈ 64 MB payload + Σ_b min(fetch.max.bytes, P_b × 1 MiB) + D + n × 300 B
Separate partition queues or legacy API:  M ≈ N × (64 MB + 1 MiB) + n × 300 B
```

Here P_b is the number of assigned partitions led by broker b, D is decompression slack, and n is the number of queued messages. The first form grows with partitions per broker up to 50, then with broker count B (about 64 MB + B × 50 MB). The second form grows linearly with partition count N.

Measurement trap: the `fetchq_size` statistic reads the forwarded queue for every partition (`rdkafka.c:1668-1669`) [checked]. Summing it over N partitions counts the shared queue N times. That likely explains part of issue #5140 [inferred]. Measure heap and RSS, never summed stats.

Fixed per-instance costs: one thread per broker (`rdkafka_broker.c:5522`) [checked], and about 108 KB of HDR histograms per broker because `enable.metrics.push` defaults to true and the producer's `produce_latency` pair is always on (`rdkafka_broker.c:5385-5440`, `5423-5428`; `CONFIGURATION.md:182`) [checked; size inferred].

Bounding configs and defaults (`CONFIGURATION.md` and `rdkafka_conf.c` at c6c9973) [checked]:

| Config | Default | Scope | Bound |
|---|---|---|---|
| `queue.buffering.max.messages` | 100000 | producer, whole client | bounded in count |
| `queue.buffering.max.kbytes` | 1048576 KiB (1 GiB) | producer, whole client | payload bytes only |
| `linger.ms` | 5 ms | producer | time only |
| `batch.num.messages` | 10000 | producer, per batch | also sizes the segment preallocation |
| `batch.size` | 1000000 B | producer, per batch | bounds writing, not preallocation |
| `message.max.bytes` | 1000000 B | both | caps request preallocation |
| `message.copy.max.bytes` | 65535 B | producer | copy-vs-reference threshold |
| `max.in.flight.requests.per.connection` | 1000000 (5 with idempotence) | per connection | effectively unbounded |
| `fetch.max.bytes` | 52428800 B, auto-clamped to `min(·, queued.max.messages.kbytes × 1024)` | per broker request | × B in total |
| `fetch.message.max.bytes` (alias `max.partition.fetch.bytes`) | 1048576 B | per partition per request | scales with partitions per broker |
| `receive.message.max.bytes` | 100000000 B, auto-raised to `fetch.max.bytes + 512` | per response | bounds one buffer |
| `queued.min.messages` | 100000 | per consumer queue (high-level) or per partition (legacy) | count |
| `queued.max.messages.kbytes` | 65536 (× 1000 in code) | per consumer queue or per partition | payload bytes only |
| `fetch.queue.backoff.ms` | 1000 ms | per partition | time only |
| `enable.metrics.push` | true | per broker | about 80 KB of histograms per broker |
| `statistics.interval.ms` | 0 (off) | client | when on, JSON of size O(P + B) per interval |

### confluent-kafka-dotnet 2.16.0 (C#)

- **Produce copies.** The serializer must return a fresh exact-length `byte[]` (`src/Confluent.Kafka/ISerializer.cs:38`) [checked]. `SafeKafkaHandle.Produce` pins it only for the native call and passes `MSG_F_COPY` (`Impl/SafeKafkaHandle.cs:386, 411`) [checked]. The `byte[]` is garbage as soon as `produceva` returns. Payloads of 85,000 B or more land on the LOH [inferred, .NET rule]. The internal `ProduceImpl` already takes offset and length (`Producer.cs:299-303`), but no public API exposes it [checked].
- **Per message.** A `TypedTaskDeliveryHandlerShim` (a `TaskCompletionSource`) holding topic, key and value (`Producer.cs:954-957`), a strong `GCHandle` as the librdkafka opaque (`Producer.cs:323`), an optional `CancellationTokenRegistration` (`Producer.cs:958-962`), a native malloc and free of the topic string with `StringToHGlobalAnsi` (`Impl/LibRdKafka.cs:1217, 1237`), and a new `Headers` when the caller passes none (`Producer.cs:910`) [all checked].
- **Retention.** `ProduceAsync` reads `message` in its `catch` after `await handler.Task` (`Producer.cs:972, 992-1000`) [checked]. Parameters of an async method live in the state-machine box, and the box lives until the delivery report [inferred]. So the caller's whole `Message` graph stays reachable until the broker acks, even with `dotnet.producer.delivery.report.fields=status`.
- **Delivery report.** It boxes an `rd_kafka_message` struct (`Producer.cs:223`), copies every header back into managed memory by default (`Producer.cs:239-262`), and allocates 4 to 6 result objects (`Producer.cs:279-289, 1129-1142`) [checked]. Key and value are not copied back. The shim returns the caller's own objects (`Producer.cs:1137-1138`) [checked].
- **Consume copies.** The deserializer gets a `ReadOnlySpan<byte>` over librdkafka memory, so the wrapper adds no payload copy (`Consumer.cs:1020-1024, 1054-1058`) [checked]. `Deserializers.ByteArray` then copies with `ToArray` (`Deserializers.cs:244`) [checked]. Per message the wrapper also allocates a topic `string` (`Consumer.cs:941-947`), a `Headers` even with zero headers (`Consumer.cs:969-993`), and `TopicPartitionOffset`, `ConsumeResult` and `Message` (`Consumer.cs:1083-1096`) [checked].
- **Wrapper configs.** `dotnet.producer.enable.background.poll=true` (one dedicated poll thread per producer), `dotnet.producer.enable.delivery.reports=true`, `dotnet.producer.delivery.report.fields=all`, `dotnet.consumer.consume.result.fields=all`, `dotnet.cancellation.delay.max.ms=100` (`ConfigPropertyNames.cs:31-88`) [checked]. `delivery.report.only.error` is rejected (`Producer.cs:726-733`) [checked]. No wrapper-level queue exists.
- **Bounds.** The managed in-flight state is bounded only by librdkafka's `queue.buffering.max.messages` (100000) [inferred].

Orleans note. The community provider `jonathansant/Orleans.Streams.Kafka` builds one `IConsumer<byte[], byte[]>` per queue (`Orleans.Streams.Kafka/Core/KafkaAdapterReceiver.cs:54-62`) and assigns it exactly one partition (`KafkaAdapterReceiver.cs:78`) [checked at d9d3f34 via `gh api`]. Each receiver is a full librdkafka instance, so every per-instance cost above (broker threads, histograms, metadata cache, a 64 MB prefetch cap) is multiplied by the number of queues on a silo [inferred]. It sets no `dotnet.*` keys (`Config/KafkaStreamOptionsExtensions.cs:7-40`) [checked by the .NET lane]. Its value serializer goes JSON `string` → `UTF8.GetBytes` (`Serialization/KafkaBatchContainerSerializer.cs:17-20`) [checked by the .NET lane]. Whether the owner uses this provider or their own is not known.

### confluent-kafka-python 2.16.2

- **Produce.** `produce()` borrows `bytes` with `z#` and passes `RD_KAFKA_MSG_F_COPY` (`src/confluent_kafka/src/Producer.c:213-222, 268`) [checked]. It callocs a 16 B msgstate for every message (`Producer.c:81-92, 320`) [checked].
- **Delivery report.** When any callback is set, `Message_new0` copies key and value back into new `bytes` (`src/confluent_kafka/src/confluent_kafka.c:1264-1272`) [checked]. No option skips it.
- **`delivery.report.only.error`** is intercepted by the wrapper and never reaches librdkafka (`confluent_kafka.c:2876-2889`) [checked]. librdkafka still keeps every acked message until a DR is served.
- **No background poll** in the sync producer [checked by grep]. Acked messages wait in librdkafka until the app calls `poll()` or `flush()` [inferred, from the librdkafka free-time rule above].
- **Consume.** `poll()` copies key and value into `bytes` and makes a topic `str` per message (`src/confluent_kafka/src/Consumer.c:1173-1222`) [checked]. `consume(n)` materializes all n messages with full copies before it returns (`Consumer.c:1320-1361`) [checked].
- **asyncio producer.** `AIOProducer` adds a Python-side buffer (`batch_size=1000`, `buffer_timeout=1.0` s, `max_workers=4`) and about 6 Python objects per message (`src/confluent_kafka/aio/producer/_AIOProducer.py:42-77, 196-219`) [checked].

### confluent-kafka-go v2.16.1

- **Produce.** Go slice pointers go straight to `do_produce` with `F_COPY`, so librdkafka makes the only payload copy (`kafka/producer.go:216-251, 299-306`) [checked]. Headers are copied twice, through `C.CString`/`C.CBytes` and then `rd_kafka_header_add` (`producer.go:280-288, 40-56`) [checked].
- **Channels.** `NewProducer` always makes `events` with `go.events.channel.size` (default 1000000) and `produceChannel` with `go.produce.channel.size` (default 1000000) (`producer.go:509-510, 556-563, 602-603`) [checked]. A buffered channel allocates its whole ring at `make` time, so that is about 16 MB + 8 MB of heap per producer [inferred from Go's channel layout].
- **Delivery report.** The default `go.delivery.report.fields` is `"key,value"` (`producer.go:506, 546`) [checked], so every DR copies key and value into the Go heap with `C.GoBytes` (`kafka/message.go:145-150`) [checked]. Undrained DRs sit in the 1M-slot `events` channel after librdkafka has freed its slot [inferred].
- **Consume.** Value and key are copied once with `C.GoBytes` (`message.go:145-150`) [checked]. Headers are copied twice: once in `newMessageFromGlueMsg` and again in `setupMessageFromC` because the consumer's `msgFields.Headers` is true (`message.go:129-133, 151-159`) [checked].
- **Other.** The `rktCache` topic-handle map grows without bound under topic churn (`kafka/handle.go:196-218`, issue #715) [checked by the Go lane].

### rust-rdkafka 0.40.0

- **Produce.** `BaseProducer::send` borrows key and payload and calls `rd_kafka_producev` with `F_COPY` (`src/producer/base_producer.rs:449-505`) [checked by the Rust lane]. It allocates a topic `CString` per send (`base_producer.rs:464-467`) [checked by the Rust lane]. `FutureProducer` allocates a oneshot channel and a `Box` per message, held until the DR (`src/producer/future_producer.rs:324-325`) [checked by the Rust lane].
- **Consume.** `BorrowedMessage` is zero copy and holds an `Arc` to the librdkafka event (`src/message.rs:309-313`; `src/consumer/base_consumer.rs:201-208`) [checked by the Rust lane]. Holding one pins the fetch buffer behind it [inferred]. `detach()` copies everything into an `OwnedMessage` (`message.rs:411-421`) [checked by the Rust lane].
- **Split partition queues.** `split_partition_queue` gives each partition its own queue (`base_consumer.rs:344-363`) [checked by the Rust lane]. librdkafka then applies `queued.max.messages.kbytes` per partition (`CONFIGURATION.md:142`) [checked], so prefetch grows to P × 64 MB [inferred].
- No wrapper-only config keys exist.

### Confluent JS 1.11.0 (@confluentinc/kafka-javascript)

- **Produce.** The binding reads `node::Buffer::Data` without copying and passes `RK_MSG_COPY` (`src/producer.cc:241, 497-498`) [checked by the JS lane]. An opaque becomes a `Nan::Persistent` per message (`src/producer.cc:561-566`) [checked by the JS lane]. Delivery reports always copy the key and queue in an unbounded `std::deque`, flushed 100 per uv tick (`src/callbacks.cc:275-298, 379-428`) [checked by the JS lane].
- **Consume.** Each value, key and header value is copied into its own new Buffer, and the topic becomes a new V8 string per message (`src/common.cc:741-800`) [checked by the JS lane].
- **KafkaJS-compatible layer, fetch sizing.** It sets `max.partition.fetch.bytes` to `maxBytesPerPartition ?? 1048576` and then `fetch.message.max.bytes` to `maxBytes ?? 10485760` (`lib/kafkajs/_consumer.js:613-631`) [checked]. librdkafka treats these two names as aliases (`CONFIGURATION.md:145-146`) [checked]. The binding sets keys in insertion order through `GetOwnPropertyNames` (`src/config.cc:41-49`) [checked], so the later 10 MiB value wins [inferred]. The migration guide says `maxBytes` is the "maximum number of bytes the broker responds with" (`MIGRATION.md:226`) [checked], which is `fetch.max.bytes`.
- **KafkaJS-compatible layer, cache.** The message cache is sized by message rate (1500 ms of traffic × concurrency), not by bytes (`lib/kafkajs/_consumer.js:1096-1120`) [checked by the JS lane]. `js.consumer.max.batch.size=-1` makes it unbounded (`_consumer.js:758-760`) [checked by the JS lane].

### Apache Kafka Java client 4.4.0

- **Produce.** The serializer's `byte[]` is copy 1 (`clients/producer/KafkaProducer.java:1078-1093`). The append into the batch buffer is copy 2 (`common/record/internal/MemoryRecordsBuilder.java:768`) [checked by the Java lane].
- **BufferPool.** It caches only buffers of exactly `batch.size` (`clients/producer/internals/BufferPool.java:59-68, 155-166`). Any other size is a fresh heap allocation that is only counted (`BufferPool.java:216-217, 481-488`). When the pool is exhausted, `send()` blocks up to `max.block.ms`, then throws `BufferExhaustedException` (`BufferPool.java:166-205, 232-251`) [checked by the Java lane].
- **Compression scratch.** Each new batch builds its own compressor. lz4 allocates a 64 KiB block plus a ~65.8 KiB compressed array, about 131 KB per batch (`common/compress/Lz4BlockOutputStream.java:86-87`) [checked]. That is 8× a default 16 KiB batch. It is never pooled, and `buffer.memory` does not count it. The config docs admit `buffer.memory` "is not a hard bound" (`clients/producer/ProducerConfig.java:226-231`) [checked by the Java lane].
- **KIP-1332.** 4.4 ships an internal `buffer.memory.allocation.strategy=incremental` that rejects compression for now (`ProducerConfig.java:421-428`; `KafkaProducer.java:474-479`, KAFKA-20579) [checked by the Java lane].
- **Consume receive.** The client uses `MemoryPool.NONE` and allocates each whole response with `ByteBuffer.allocate(size)` on the heap (`common/network/Selector.java:213`; `common/network/NetworkReceive.java:84-105`) [checked by the Java lane]. On plaintext the JDK reads through a temporary direct buffer of `dst.remaining()` bytes and caches it per thread [inferred, JDK behaviour; KAFKA-3552 shows the stack].
- **Pinning.** Each partition's records are a `slice()` of the whole response (`common/protocol/ByteBufferAccessor.java:74-78`) [checked by the Java lane]. A paused partition's `CompletedFetch` is re-queued while new fetches go to the same broker (`clients/consumer/internals/AbstractFetch.java:645-646`; `FetchCollector.java:125-143`) [checked by the Java lane].
- **Compressed records.** Each record gets its own `ByteBuffer.allocate` (`common/record/internal/DefaultRecord.java:302`). The default `byte[]` deserializer then copies again (`common/serialization/Deserializer.java:115-116`) [checked by the Java lane].
- **Defaults** (`ProducerConfig.java`, `ConsumerConfig.java`) [checked by the Java lane]:
  - producer: `buffer.memory` 32 MiB, `batch.size` 16384, `linger.ms` 5, `max.block.ms` 60000, `max.request.size` 1 MiB
  - consumer: `fetch.max.bytes` 50 MiB, `max.partition.fetch.bytes` 1 MiB, `fetch.min.bytes` 1, `max.poll.records` 500
- **Worst case.** About Σ_b min(50 MiB, P_b × 1 MiB) of fetch heap. Nothing bounds total fetch memory: KAFKA-4133 is open and KIP-81 never shipped [inferred status].

### franz-go v1.22.3

Paths are under `pkg/kgo/`.

- **Produce buffering.** `MaxBufferedRecords` defaults to 50000 and `MaxBufferedBytes` to unlimited (`config.go:687, 1347-1366`) [checked by the pure lane]. The default was raised from 10K in v1.22.1 (`CHANGELOG.md:149-152`) [checked by the pure lane].
- **Request buffer.** It comes from a `sync.Pool` that starts at 1 KiB and regrows by doubling on a miss (`broker.go:765-775, 1553`) [checked by the pure lane]. With compression it grows to the uncompressed size first, then the compressed bytes are copied back over it (`sink.go:3116-3135`) [checked by the pure lane].
- **Consume.** One buffered fetch per broker (`source.go:26-30`), each a fresh `make([]byte, size)` (`broker.go:1700`) [checked by the pure lane]. `Record.Value` is a sub-slice of the response or of the decompressed batch (`source.go:2117-2133`) [checked by the pure lane]. `FetchMaxBytes` 50 MiB, `FetchMaxPartitionBytes` 1 MiB, `MaxConcurrentFetches` -1 (one per broker) (`config.go:701-707`) [checked by the pure lane].
- **zstd.** `DecodeAll(src, nil)` regrows for frames without a content size, 3.4 to 4.0 MiB per 1 MiB batch per #1561 (`compression.go:620-628`) [checked by the pure lane on the issue].

### segmentio/kafka-go v0.4.51

- **Writer.** One goroutine and an unbounded `batchQueue` per partition (`writer.go:924-945, 1001-1009`) [checked by the pure lane]. Each new batch preallocates `BatchSize` `Message` structs (`writer.go:1221-1236`) [checked]. `BatchSize` 100, `BatchBytes` 1048576, `BatchTimeout` 1 s (`writer.go:811-830`) [checked by the pure lane]. `Async=true` has no bound.
- **zstd.** Encoders and decoders live in `sync.Pool` and are rebuilt after GC, with a 16 MiB encoder history each time (`compress/zstd/zstd.go:19, 29-41`; #1463) [checked by the pure lane].
- **Reader.** One goroutine and one TCP connection per partition (`reader.go:1181-1222, 1442-1448`) [checked by the pure lane]. A fresh `make([]byte)` per key and value (`read.go:144-166`) [checked by the pure lane]. The decompression buffer is grown to 4× the compressed batch as a guess (`message_reader.go:271-282`) [checked by the pure lane]. Memory scales with partition count.

### KafkaJS 2.2.4

- **Produce.** No accumulator. Each record gets its own zero-filled power-of-two `Encoder` (`src/protocol/encoder.js:67-93`). Payloads pass through about 9 nested encoders [inferred count from `src/protocol/recordBatch/v0/index.js:49-78` and `src/protocol/requests/produce/v3/request.js:50-118`]. `socket.write` ignores backpressure (`src/network/connection.js:405-410`) [checked by the pure lane].
- **Consume.** One fetcher per broker (`src/consumer/fetchManager.js:50-61`). Responses are `Buffer.concat`'d, and values are `slice` views, so one retained message pins the response (`src/network/connection.js:494-522`; `src/protocol/decoder.js:130-170`). `maxBytes` 10 MiB, `maxBytesPerPartition` 1 MiB (`src/consumer/index.js:57-60`) [checked by the pure lane].

## (c) Prior art

The full tables, with dates and fixed-in versions, are in the notes files. The items below are the ones that bear on the hypotheses. All are [checked] on GitHub or JIRA on 2026-12-01.

librdkafka:

| Item | State | Gist |
|---|---|---|
| [#5140](https://github.com/confluentinc/librdkafka/issues/5140) | open | Consumer fetch queue "grows over limit" with partitions. Likely the summed-stats artifact. |
| [#5141](https://github.com/confluentinc/librdkafka/issues/5141) | open | Request for one memory cap per client. |
| [#5218](https://github.com/confluentinc/librdkafka/issues/5218) | open | Pause/resume memory growth under backlog. |
| [#4358](https://github.com/confluentinc/librdkafka/issues/4358) | open | Slow growth consuming gzip. |
| [#3689](https://github.com/confluentinc/librdkafka/issues/3689) | open | zstd frames without a content size cause OOM. The producer pledges size only when zstd is statically linked (`rdkafka_zstd.c:153-161`). |
| [#3950](https://github.com/confluentinc/librdkafka/pull/3950) | closed, unmerged | The zstd ×3 growth can allocate 600 MB for a 200 MB batch. The growth formula is still present. |
| [#5672](https://github.com/confluentinc/librdkafka/pull/5672) | open PR | Bound gzip, lz4 and snappy decompression by `receive.message.max.bytes`. It does not shrink buffers. |
| [#5677](https://github.com/confluentinc/librdkafka/pull/5677) | open PR | Stale fetch responses on a stopped partition are held. |
| [#5697](https://github.com/confluentinc/librdkafka/pull/5697) | open PR | Skip header parsing for empty header blocks. |
| [#825](https://github.com/confluentinc/librdkafka/issues/825) | open since 2016 | On-demand broker threads. |
| CHANGELOG v1.5.0 | fixed | `queued.max.messages.kbytes` default cut from 1 GB to 64 MB (`CHANGELOG.md:2510-2513`). |

Nobody has filed the producer double copy, preallocation ignoring `batch.size`, or op overhead missing from the consumer limit. None of these came up in 9 searches.

confluent-kafka-dotnet:

| Item | State | Gist |
|---|---|---|
| [#2268](https://github.com/confluentinc/confluent-kafka-dotnet/issues/2268) / [PR #2562](https://github.com/confluentinc/confluent-kafka-dotnet/pull/2562) | open / open | CancellationTokenRegistration leak on synchronous `ProduceAsync` failure. Still present at 56ef87d: the catch at `Producer.cs:992` does not dispose it [checked]. |
| [#2157](https://github.com/confluentinc/confluent-kafka-dotnet/issues/2157), [#2543](https://github.com/confluentinc/confluent-kafka-dotnet/issues/2543), [#2496](https://github.com/confluentinc/confluent-kafka-dotnet/issues/2496) | open | Low-allocation and span-based produce and consume APIs requested. |
| [PR #2599](https://github.com/confluentinc/confluent-kafka-dotnet/pull/2599), [#2367](https://github.com/confluentinc/confluent-kafka-dotnet/pull/2367), [#2369](https://github.com/confluentinc/confluent-kafka-dotnet/pull/2369), [#1782](https://github.com/confluentinc/confluent-kafka-dotnet/pull/1782), [#2311](https://github.com/confluentinc/confluent-kafka-dotnet/pull/2311) | open, unmerged | Span, `ArraySegment`, `Memory<byte>` and reusable-`ConsumeResult` attempts. #2369 claims 50% fewer consume allocations. |
| [#1650](https://github.com/confluentinc/confluent-kafka-dotnet/issues/1650) | closed | High unmanaged memory with 12 consumers. The advice was fewer consumers, which matches the Orleans multiplier. |
| PR #2020, #2497, #2531, #2480 | merged | Small allocation trims, mostly in Schema Registry serdes. |

confluent-kafka-python: #1361 (OOMKilled, RCA was librdkafka buffers, closed), #759 (consumer backlog memory, fixed by tuning `queued.max.messages.kbytes`), #2167 (header leak, fixed in v2.13.2), PR #2440 (refcount leak, open).

confluent-kafka-go: #597 (open) reports 24,087,376 B/op for create, produce and close, which matches the two 1M-slot channels. #578, #1060 and #1171 (open) show `_Cfunc_GoBytes` dominating heap. PR #1540 (open) fixes the double header copy. PR #1589 (open) adds a consumer field selector. #524 added `go.delivery.report.fields` in v1.6.1, but the default still copies.

rust-rdkafka: PR #855 (merged 2026-11-29, after 0.40.0) fixes a leaked main-queue handle. #54 (open since 2017) asks for a non-copy producer. #650 (closed) was the 64 MB prefetch default surprising a user. #746 (open) is FutureProducer growth, likely not a wrapper leak.

Confluent JS: #272 and PR #549 (both open) are an opaque Persistent leak without a DR callback. #284 (open) is an OOM after KafkaJS migration with 1000+ consumers. #369 (open) is heap use by disconnected consumers.

Java: KAFKA-19025 and PR 19260 (lz4 buffer reuse, closed unmerged with no technical reason given). KAFKA-4133 (consumer max in-flight fetches, open since 2016). KAFKA-3552 and KAFKA-12507 (direct buffer OOM through `PlaintextTransportLayer.read`, open). KAFKA-7422 (352 MB `byte[]` held by `Selector`, open). KAFKA-4802 (ByteBuffer serializers, open). KIP-1332 / KAFKA-20576 (incremental producer allocation, partly shipped in 4.4).

franz-go: PR #1590 (open, maintainer agrees on the request-buffer regrowth). #1561 (zstd 3-4× allocation, closed with the fix pushed upstream). #1237, #858 and #813 (closed, a retained record pins the response, by design). PR #1461 added `MaxDecompressedBatchBytes` in v1.22.0.

kafka-go: #1463 (open, zstd pooled encoders lost to GC). PR #1193 (open since 2023, `BatchSize` preallocation, claims 30 GiB/min down to 100 MB/min). PR #1117 (open, bounded batch queue). #819 and #980 (closed, unbounded async queue, not fixed).

KafkaJS: #1795 (unbounded gzip inflate), #1278 (acks=0 memory), #970 (no `buffer.memory`). All open, with no maintainer.

## (d) Ranked hypotheses

Ranking weighs reach (languages affected), relevance to a .NET/Orleans stack, expected bytes, how cheaply a measurement can decide it, and fix size. Lane ids (L, N, P, G, R, J, K, F, S, JS) point to the detailed entry in the notes files.

| Rank | Id | Client | Path | Suspected waste | Evidence | How to measure | Likely fix | Reach |
|---|---|---|---|---|---|---|---|---|
| 1 | H1 (L4+L3) | librdkafka | consumer: `rd_kafka_toppar_fetch_decide` → fetch MaxBytes; FETCH op accounting | Prefetch has no per-process byte budget. The 64 MB cap counts payload only, each broker can land one more `fetch.max.bytes` response on top, and ~300 B per queued message is uncounted. Worst case ≈ 64 MB + B × 50 MB per consumer instance. | `rdkafka_fetcher.c:3764-3778, 3432-3434`; `rdkafka_conf.c:4547-4557`; `rdkafka_op.c:985-1007` [checked]; formula [inferred] | Stalled poll loop. Peak RSS and heaptrack peak heap against B ∈ {3, 6, 12} brokers, with ≥ 50 partitions per broker, and against record size {100 B, 10 KB}. Confirm it is flat in N at fixed B. Add an instance-count axis {1, 8, 32} for the Orleans pattern. | Size each fetch to the remaining budget: `MaxBytes = max(one batch, (limit − queued) / active brokers)`. Count op struct, key and headers in `rko_len`. | 5 languages |
| 2 | H2 (L1) | librdkafka | producer: `rd_kafka_msg_new00` (F_COPY) → `write_msg_payload` copy → compress | A payload of 64 KB or less is held twice from batch build until the ProduceResponse, plus a bound-sized compression buffer. None of it counts against `queue.buffering.max.kbytes`. | `rdkafka_msg.c:156-191`; `rdkafka_msgset_writer.c:555-562, 899-900`; `rdkafka_lz4.c:359-368` [checked] | Config-only A/B: `message.copy.max.bytes=65535` vs `0`. 1 KB messages, 3 brokers, N ∈ {10, 100, 1000}, codec ∈ {none, lz4, zstd}, with injected ack latency. Metrics: heaptrack peak heap, bytes allocated per message, RSS high-water mark, and throughput to price the extra iovecs. | Reference payloads the message already owns. Coalesce tiny ones to cap the iovec count. Compress from the references. | 5 languages |
| 3 | H3 (L5) | librdkafka | consumer: `rd_kafka_zstd_decompress`, `rd_kafka_lz4_decompress` | Frames without a content size get 2× (zstd, ×3 per retry) or 4× (lz4) the input. The buffer is never shrunk and stays pinned until the batch's last message is destroyed. Java's lz4 producer omits the content size (per #2185). | `rdkafka_zstd.c:45-95`; `rdkafka_lz4.c:222-231, 272-290` [checked]; #3950, #3689 [checked] | Consume Java-produced lz4 and zstd topics with ratio 2-10×. heaptrack bytes allocated in the decompressors against decompressed bytes, and peak heap with a full prefetch queue. | `realloc` to the real length, or stream into a growable buffer. Always pledge the size on produce. | 5 languages |
| 4 | H4 (N1) | confluent-kafka-dotnet | `ProduceAsync` state machine + shim + GCHandle | The caller's whole `Message` graph, and probably the serialized key, stays reachable until the delivery report, even with `dotnet.producer.delivery.report.fields=status`. In the Orleans provider that is a whole `KafkaBatchContainer` per in-flight event. | `Producer.cs:954-957, 972, 992-1000` [checked]; state-machine hoisting [inferred] | Injected ack latency, ≥ 10k messages in flight. `dotnet-gcdump` instance counts and retained bytes for `Message<,>`, the shim and `AsyncStateMachineBox`. `dotnet-counters` `gen-2-size`, `loh-size`, `gc-heap-size`. Compare default, fields=status, and a patched build. Kill it if no `Message<,>` is retained. | Build the exception without `message`, or move post-await work into a continuation that captures only the topic and partition. | .NET |
| 5 | H5 (J1) | Confluent JS | `lib/kafkajs/_consumer.js:613-631` | The KafkaJS-compatible consumer sets the per-partition fetch size to 10 MiB, 10× librdkafka's default, and silently overrides the user's `maxBytesPerPartition`. | `_consumer.js:613-631`; `CONFIGURATION.md:145-146`; `MIGRATION.md:226`; `src/config.cc:41-49` [checked]; precedence [inferred] | Catch up a backlog with P ∈ {1, 4, 16} partitions per broker and 1 KB records. Compare RSS and `process.memoryUsage().external` at defaults, with `maxBytesPerPartition: 1048576`, and with `maxBytes` mapped to `fetch.max.bytes`. | Map `maxBytes` to `fetch.max.bytes`. One line. | JS |
| 6 | H6 (G1) | confluent-kafka-go | `NewProducer`: `make(chan Event, 1e6)`, `make(chan *Message, 1e6)` | About 24 MB of heap per producer at construction, and up to 1M parked DR messages, each with a key and value copy, when `Events()` lags. | `producer.go:556-563, 602-603` [checked]; #597 reports 24,087,376 B/op [checked] | `pprof -inuse_space` and `MemStats.HeapAlloc` right after `NewProducer`. Then produce M messages without draining `Events()` and plot heap against M. | Size `events` from `queue.buffering.max.messages` or a small constant. Create `produceChannel` lazily. | Go |
| 7 | H7 (O1) | Orleans.Streams.Kafka on confluent-kafka-dotnet | one `IConsumer` per queue (`KafkaAdapterReceiver.cs:54-62, 78`) | Every librdkafka per-instance cost (broker threads, ~108 KB of histograms per broker, metadata cache, a 64 MB prefetch cap) is paid once per queue. Prefetch grows as Q × 64 MB. | `KafkaAdapterReceiver.cs:54-62, 78` at d9d3f34 [checked]; multiplier [inferred] | RSS, thread count and native heap per silo against queue count Q ∈ {1, 8, 32} with a backlog. Then repeat with `queued.max.messages.kbytes` = 65536 / Q. | One consumer per silo with per-partition dispatch, or size `queued.max.messages.kbytes` and `enable.metrics.push` per receiver. | .NET on Orleans |
| 8 | H8 (N2) | confluent-kafka-dotnet | `ISerializer.Serialize` → `byte[]` → `MSG_F_COPY` | One payload-sized managed allocation per message, on the LOH at 85,000 B or more. librdkafka copies during the call, so a pooled buffer could be returned at once. The Orleans path adds a JSON `string` first. | `ISerializer.cs:38`; `SafeKafkaHandle.cs:386, 411`; `Producer.cs:299-303` [checked] | BenchmarkDotNet `[MemoryDiagnoser]` allocated bytes per op at 1 KB, 64 KB and 128 KB. Soak with `dotnet-counters` `alloc-rate`, `gen-0-gc-count`, `loh-size`. | A span or `ArraySegment` produce overload fed from `ArrayPool`. Five unmerged PRs exist, so lead with numbers. | .NET |
| 9 | H9 (K1) | Java | `MemoryRecordsBuilder.java:143` → `Lz4BlockOutputStream.java:86-87` (also gzip, zstd) | Unpooled compressor scratch per batch: about 131 KB of heap for lz4 per 16 KiB batch, and native deflate or zstd state for gzip and zstd. It is outside `buffer.memory` and scales with open batches. | `Lz4BlockOutputStream.java:86-87` [checked]; KAFKA-19025 [checked] | JFR `jdk.ObjectAllocationSample` or async-profiler `-e alloc` bytes per batch, grouped by `Lz4BlockOutputStream.<init>`. Heap after GC with N ∈ {1, 100, 1000} keyed partitions. NMT for gzip and zstd. | Lease lz4 arrays from a per-producer `BufferSupplier`. Reuse `Deflater` with `reset()`. | Java |
| 10 | H10 (L2) | librdkafka | `rd_kafka_msgset_writer_alloc_buf` | The request buffer is capped at `message.max.bytes`, not `batch.size`, so a user who sets `batch.size=16384` still reserves up to ~1 MB per request. It also reserves `msgcntmax/2 + 10` segment headers (~360 KB at 10000 messages) that small payloads never use. | `rdkafka_msgset_writer.c:338-366` vs `819-821` [checked]; sizes [inferred] | Backlog of ≥ 10k messages per partition, `batch.size` 16 KB vs 1 MB, N ∈ {1, 100, 1000}. heaptrack histogram of `rd_buf_init` sizes, bytes allocated against bytes written per request. Report heap and RSS separately, because untouched mmap pages are not resident. | Cap at `min(message.max.bytes, batch.size)`. Size the segment array from the messages that fit. | 5 languages |
| 11 | H11 (N6) | confluent-kafka-dotnet | `Producer.cs:958-962` registers; the catch at `:992` never disposes | A shim plus key and value leak per synchronous `ProduceAsync` failure while a long-lived token lives. `Local_QueueFull` under backpressure is the common trigger. | #2268 open, PR #2562 open; code [checked] | Loop `ProduceAsync(..., stoppingToken)` against a full local queue (`queue.buffering.max.messages=1`, broker down). `dotnet-gcdump` shim count over time. Linear growth confirms it. | PR #2562's guarded dispose. This is also a positive control for the .NET harness. | .NET |
| 12 | H12 (P1+P2) | confluent-kafka-python | `confluent_kafka.c:1264-1272`; `confluent_kafka.c:2876-2889`; no poll thread | Every DR with a callback copies key and value into new `bytes`. `delivery.report.only.error` never reaches librdkafka, so acked messages wait natively until `poll()`. | [checked]; retention [inferred from librdkafka `rdkafka_broker.c:3148-3171`] | `memray run --native` and `tracemalloc` bytes allocated in `poll` per DR. RSS against poll interval {1 ms, 100 ms, 10 s}. | A DR field selector like .NET's. Forward `delivery.report.only.error` when no per-message callbacks exist. | Python |
| 13 | H13 (K2) | Java | `NetworkReceive.java:103-108` → `PlaintextTransportLayer` read | On plaintext the JDK copies each read through a temporary direct buffer as large as the remaining response (≤ 50 MiB) and caches it per thread. It does not show in heap dumps. | code [checked by the Java lane]; KAFKA-3552 [checked]; JDK caching [inferred] | `BufferPoolMXBean("direct")` `MemoryUsed`, NMT, RSS minus heap, against `fetch.max.bytes` ∈ {1, 10, 50} MiB, plaintext vs SSL. Control: `-Djdk.nio.maxCachedBufferSize=262144`. | Read through a bounded `duplicate()` view (≤ 256 KiB per read). A few lines in one file. | Java |
| 14 | H14 (K3) | Java | `ByteBufferAccessor.java:75` slice → `CompletedFetch` → `FetchBuffer` | A paused partition's ≤ 1 MiB slice pins a whole ≤ 50 MiB response while new fetches go to the same broker. No global fetch budget exists. | chain [checked by the Java lane]; effect [inferred] | Heap after GC and a dominator tree of `byte[]` held by `CompletedFetch`, with paused share ∈ {0, 10%, 50%}, on Classic and Async consumers. | Compact a re-queued paused slice when it is much smaller than its backing array. | Java (and Kafka Streams) |
| 15 | H15 (S1) | segmentio/kafka-go | `writer.go:1221-1236` | Each new batch preallocates `BatchSize` × ~152 B, about 1.5 MB per batch at `BatchSize=10000`, however few messages it holds. | code [checked]; PR #1193 claim [checked, not reproduced] | `alloc_space` per message at `BatchSize` 100 vs 10000, P ∈ {1, 100, 1000}. | Start small and let `append` grow it. One line; PR #1193 needs numbers. | Go |
| 16 | H16 (S2) | segmentio/kafka-go | `compress/zstd/zstd.go:19, 29-41` | Pooled zstd encoders and decoders are dropped at GC and rebuilt with a 16 MiB history each time. | #1463 [checked] | `alloc_space` per zstd batch at GOGC 100 and 50, with forced GCs between batches. | A bounded free list. Window sized to `BatchBytes`. `WithDecoderLowmem`. | Go |
| 17 | H17 (G2+G3) | confluent-kafka-go | `message.go:129-133, 145-159`; `producer.go:546` | Consumer headers are copied twice per message. By default every DR copies key and value back. | [checked]; PR #1540, #578, #1060 [checked] | `pprof -alloc_space` per message with 0, 4 and 16 headers. Produce benchmark with fields `key,value` vs `none`. | Guard the second header copy. Skip DR copies when nothing reads them. | Go |
| 18 | H18 (L6) | librdkafka | `rd_kafka_broker_add` histogram init | About 108 KB per broker per client by default, from `enable.metrics.push=true` and the always-on `produce_latency` pair. Multiplied by instance count (see H7). | `rdkafka_broker.c:5385-5440, 5423-5428`; `CONFIGURATION.md:182` [checked]; size [inferred] | massif of an idle producer and consumer against B, `enable.metrics.push` true vs false. Calloc'd pages may not be resident, so report heap and RSS separately. | Allocate lazily on the first push subscription. | 5 languages |
| 19 | H19 (R1) | rust-rdkafka | `split_partition_queue` (`base_consumer.rs:344-363`) | Each split partition gets its own 64 MB prefetch cap, so P × 64 MB. | `CONFIGURATION.md:142` [checked]; wrapper code [checked by the Rust lane] | RSS with P ∈ {1, 8, 32, 128}, split vs unsplit, consumer stalled for 10 s. | Divide `queued.max.messages.kbytes` by the split count, or document it. | Rust |
| 20 | H20 (F1+F2) | franz-go | `broker.go:1553`, `sink.go:3116-3135`; `compression.go:620-628` | The produce buffer regrows from 1 KiB on a pool miss and must hold uncompressed bytes. zstd frames without a content size allocate 3-4× their decoded size. | PR #1590, #1561 [checked by the pure lane] | `alloc_space` per produced MiB with forced GCs. `testing.AllocsPerRun` on `DefaultDecompressor` with and without a content-size header. | Presize to the wire length (maintainer's proposal). Fix zstd upstream in klauspost/compress. | Go |
| 21 | H21 (JS1+JS2) | KafkaJS | `src/protocol/encoder.js:67-93`; `src/protocol/decoder.js:130-170` | About 9 payload copies per produce into zero-filled power-of-two buffers. One retained message pins a ≤ 10 MiB response. | [checked by the pure lane]; copy count [inferred] | `--heap-prof` and `process.memoryUsage().arrayBuffers` per message at 100 B, 10 KiB and 1 MiB. | Two-pass exact-size encode. Copy on retain. Ships only in a fork, because the project is unmaintained. | JS (KafkaJS) |

Measurement rules that apply to every row:

- **Write the decision first.** Each row has a result that keeps it and one that kills it. Run 5 or more repetitions and report the spread. Drop the effect if it is smaller than the run-to-run spread.
- **Separate heap from RSS.** glibc serves allocations above about 128 KB with mmap, and untouched pages are not resident. Preallocation waste can show in heaptrack or massif but not in RSS, and the gap changes between glibc and jemalloc. Run each native hypothesis under both allocators.
- **Separate allocation rate from retained footprint.** H8, H9, H15, H16 and H17 claim allocation rate. They reach footprint only through GC heap growth and fragmentation, so report both.
- **Pin every bounding config** across variants: `queue.buffering.max.*`, `linger.ms`, `batch.size`, `queued.max.messages.kbytes`, `fetch.max.bytes`, `fetch.message.max.bytes` and compression.
- **Never sum librdkafka's per-partition `fetchq_size`** (see the measurement trap in the librdkafka section).
- **Reuse existing harnesses.** confluent-kafka-python already has a ducktape harness that tracks `max_memory_growth_mb` (`tests/ducktape/producer_benchmark_bounds.json`) [checked by the .NET/Python lane].

## (e) Recommended order of study

1. **librdkafka.** H1, H2, H3 and H10 each reach five languages at once, including the owner's .NET stack, and H2 and H10 can be probed with config alone before any code changes.
2. **confluent-kafka-dotnet, with the Orleans provider.** This is the owner's own path. H4, H7 and H11 are footprint claims that `dotnet-gcdump` can settle quickly, and H11 doubles as a known-leak control for the harness.
3. **Confluent JS.** H5 is a checked one-line config mapping with a large expected effect, which makes it the cheapest end-to-end proof of the measure-then-fix method.
4. **confluent-kafka-go.** H6's 24 MB per producer already matches a reported number exactly (#597), so it is a fast, low-risk win with an open issue to attach to.
5. **Apache Kafka Java client.** The largest user base, with H9 and H13 as small, single-file fixes, though the lz4 reuse PR was closed once and needs strong numbers.
6. **confluent-kafka-python.** H12 inherits most of its footprint from librdkafka, so study it after step 1 and reuse its existing ducktape memory harness.
7. **franz-go.** An engaged maintainer, but the main produce fix (PR #1590) is already in flight and the zstd fix belongs upstream, so coordinate rather than duplicate.
8. **segmentio/kafka-go.** H15 and H16 are cheap to measure, but memory PRs have stalled since 2023, so the payoff is numbers that unblock them.
9. **rust-rdkafka.** It is already zero-copy on consume, and H19 is mostly a documentation fix on top of librdkafka behavior.
10. **KafkaJS.** It has the highest weekly downloads of the pure clients but no maintainer, so any result ships as a published finding or a fork, not an upstream merge.
