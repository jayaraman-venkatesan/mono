# Wrapper-layer memory recon: confluent-kafka-dotnet and confluent-kafka-python

Goal: rank testable hypotheses for reducing the memory footprint that the wrapper layer adds on top of librdkafka v2.16.0. Nothing here is measured yet.

Sources (read-only):
- `dotnet:` = confluent-kafka-dotnet at v2.16.0, commit 56ef87d. Paths are relative to the repo root.
- `py:` = confluent-kafka-python at v2.16.2, commit 47911aa.
- Labels: [checked] = I read the line or page. [inferred] = reasoning, not read.
- librdkafka internals are another lane. Where a claim rests on librdkafka behaviour it is marked [inferred].

---

# Part 1. confluent-kafka-dotnet (Confluent.Kafka 2.16.0)

## 1.1 Memory model

Produce, `ProduceAsync(TopicPartition, Message<TKey,TValue>, CancellationToken)`:
1. `Headers headers = message.Headers ?? new Headers();` allocates a `Headers` plus its `List<IHeader>` on every call that has no headers. dotnet:src/Confluent.Kafka/Producer.cs:910, dotnet:src/Confluent.Kafka/Headers.cs:32 [checked]
2. The serializer returns a fresh exact-length `byte[]` for key and for value. The contract is `byte[] Serialize(T, SerializationContext)` (dotnet:src/Confluent.Kafka/ISerializer.cs:38) and `Task<byte[]> SerializeAsync` (dotnet:src/Confluent.Kafka/IAsyncSerializer.cs:42) [checked]. Built-ins: UTF8 `GetBytes` (dotnet:src/Confluent.Kafka/Serializers.cs:42), int/long `new byte[4|8]` (Serializers.cs:68, :91), `byte[]` pass-through (Serializers.cs:177-181) [checked]. Payloads of 85,000 bytes or more land on the LOH [inferred, .NET LOH rule].
3. One `TypedTaskDeliveryHandlerShim` per message. It is a `TaskCompletionSource<DeliveryResult>` subclass with `RunContinuationsAsynchronously`, and it holds `Topic`, `Key`, `Value` (Producer.cs:954-957, :1101-1121) [checked]. With `CancellationToken.CanBeCanceled` there is also a `CancellationTokenRegistration` (Producer.cs:958-962) [checked].
4. `GCHandle.Alloc(deliveryHandler)` (a normal strong handle, not pinned) carries the shim through librdkafka as `msg_opaque`. It is freed in the delivery callback (Producer.cs:323-324, :235-237) or on a synchronous produce error (Producer.cs:335-339) [checked].
5. `SafeKafkaHandle.Produce` pins key and value with `GCHandle.Alloc(..., Pinned)` only for the duration of the native call (dotnet:src/Confluent.Kafka/Impl/SafeKafkaHandle.cs:386, :399, :436-445) [checked]. It passes `MSG_F_COPY` (SafeKafkaHandle.cs:411) [checked], so librdkafka makes its own copy and the managed `byte[]` is garbage as soon as `produceva` returns. Because the copy is unconditional, a pooled managed buffer could be returned to the pool right after this call [inferred].
6. Headers are marshalled per header with `UTF8.GetBytes(header.Key)` plus two pinned GCHandles (SafeKafkaHandle.cs:334-347) [checked].
7. The topic is marshalled per message with `Marshal.StringToHGlobalAnsi(topic)` and `FreeHGlobal` around `rd_kafka_produceva` (dotnet:src/Confluent.Kafka/Impl/LibRdKafka.cs:1217, :1237) [checked]. That is one native malloc/free per message. It is also ANSI, not UTF-8, which is a correctness aside for non-ASCII topic names. The cached `topicHandles` dictionary (SafeKafkaHandle.cs:98-114) is not used on this path [checked].
8. The `async` method's state-machine box stays alive until delivery, because it is the continuation of `handler.Task` (Producer.cs:972) [checked line; retention inferred]. `message` is read in the `catch (KafkaException)` after the await (Producer.cs:992-1000) [checked], so Roslyn hoists it into the box [inferred]. `keyBytes` is assigned before the value-serializer `await` (Producer.cs:915-917, :934-936) and read after it at ProduceImpl, so it is likely hoisted too [inferred]. Result: the user's `Message` object graph (Key, Value, Headers) and probably the serialized key `byte[]` stay reachable until the delivery report, whatever `dotnet.producer.delivery.report.fields` says.

Delivery report, on the poll thread (Producer.cs:216-297) [checked]:
- `PtrToStructure<rd_kafka_message>` (Producer.cs:223) boxes a struct per report. Generic `PtrToStructure<T>` goes through the non-generic object-returning overload [inferred, BCL source].
- If `headers` is enabled (the default), it allocates `new Headers()` and copies every header back from native: a `string` name plus a `new byte[]` + `Marshal.Copy` value (Producer.cs:239-262) [checked]. That duplicates headers the caller already holds.
- Allocates `DeliveryReport<Null,Null>` + `Message<Null,Null>` + `Error` (Producer.cs:279-289), then in the shim a `DeliveryResult<TKey,TValue>` + `Message<TKey,TValue>` + `TopicPartitionOffset` (Producer.cs:1129-1142) [checked].
- Key and value are not marshalled back from native. The shim hands back the caller's original `TKey`/`TValue` objects (Producer.cs:1137-1138) [checked]. `delivery.report.fields` without key/value only nulls the shim fields (Producer.cs:955-956) [checked].

Consume, `Consume(int)` (dotnet:src/Confluent.Kafka/Consumer.cs:909-1103) [checked]:
- `rd_kafka_consumer_poll` → `PtrToStructure<rd_kafka_message>` box (Consumer.cs:931).
- Topic: a new `string` per message via `PtrToStringUTF8(topic_name(rkt))` when `topic` is enabled, the default (Consumer.cs:941-947). It is not cached per `rkt`.
- Headers: `new Headers()` per message even with zero headers, then a `string` + `new byte[]` + `Marshal.Copy` per header (Consumer.cs:969-993).
- Key and value: the deserializer receives a `ReadOnlySpan<byte>` straight over librdkafka memory (Consumer.cs:1020-1024, :1054-1058), so the wrapper adds no copy. The deserializer decides: `ByteArray` does `data.ToArray()` (dotnet:src/Confluent.Kafka/Deserializers.cs:244), `Utf8` does `GetString(span)` (Deserializers.cs:43) [checked]. `SyncOverAsyncDeserializer` rents from `ArrayPool` and copies (dotnet:src/Confluent.Kafka/SyncOverAsyncDeserializer.cs:85-97) [checked].
- Per message it allocates `TopicPartitionOffset` + `ConsumeResult` + `Message` (Consumer.cs:1083-1096). `rd_kafka_message_destroy` runs in `finally` (Consumer.cs:1100).
- There is no batch consume and no pooled `ConsumeResult` API in `IConsumer` (dotnet:src/Confluent.Kafka/IConsumer.cs:54 is the int overload) [checked]. The proposals are open (see Prior art).

Pooled or span paths that exist: `ArrayPool` appears in core only in `SyncOverAsyncDeserializer` [checked, grep of src/Confluent.Kafka]. The custom partitioner callback builds a `ReadOnlySpan<byte>` over the key but allocates a topic `string` per call (Producer.cs:826-838) [checked]. The internal `ProduceImpl(byte[] val, int valOffset, int valLength, ...)` already carries offset and length (Producer.cs:299-303), but no public API exposes them [checked].

Copy count, produce (user object → librdkafka):
| Step | Copy | Where |
|---|---|---|
| Serializer | 1 managed `byte[]` (more for SR serdes, see N5) | Serializers.cs:42 |
| Pin | none (pinned in place) | SafeKafkaHandle.cs:386 |
| `MSG_F_COPY` | 1 native copy | SafeKafkaHandle.cs:411 |
| Headers | key `GetBytes` + native copy | SafeKafkaHandle.cs:335, :347 |
| DR | header values copied back into managed memory | Producer.cs:255-258 |

Copy count, consume (librdkafka → user): 0 wrapper copies for key/value (span), 1 per deserializer (`ToArray`/`GetString`), 1 managed copy per header value, 1 string per message for the topic.

Per in-flight `ProduceAsync` message, retained until the delivery report [inferred aggregate of the lines above]: shim/TCS + its Task + state-machine box + strong GCHandle + optional CTR + the caller's `Message` graph + likely `keyBytes`. librdkafka bounds in-flight count by `queue.buffering.max.messages` / `.kbytes` (librdkafka lane).

## 1.2 Wrapper configs (dotnet.*) and threads

| Key | Default | Effect | Cite |
|---|---|---|---|
| `dotnet.producer.enable.background.poll` | true | starts one `LongRunning` task (a dedicated thread) per producer that loops `rd_kafka_poll(cancellationDelayMaxMs)` | ConfigPropertyNames.cs:31-39; Producer.cs:106-133, :879-883 [checked] |
| `dotnet.producer.enable.delivery.reports` | true | false skips the shim, the GCHandle and `conf_set_dr_msg_cb` | ConfigPropertyNames.cs:41-48; Producer.cs:741-745, :798-801, :315 [checked] |
| `dotnet.producer.delivery.report.fields` | all | key, value, timestamp, headers, status. Gates header copy-back and shim key/value refs | ConfigPropertyNames.cs:50-58; Producer.cs:747-775 [checked] |
| `dotnet.consumer.consume.result.fields` | all | headers, timestamp, topic. Gates topic string and header copies | ConfigPropertyNames.cs:67-78; Consumer.cs:699-723 [checked] |
| `dotnet.cancellation.delay.max.ms` | 100 | poll slice for the producer poll thread and `Consume(CancellationToken)` | ConfigPropertyNames.cs:81-88; Producer.cs:114; Consumer.cs:1113 [checked] |

- `delivery.report.only.error` is rejected outright because the per-message shim would leak (Producer.cs:726-733) [checked].
- No consumer poll thread exists. The caller's thread calls `Consume` [checked, Consumer.cs:909].
- `DependentProducerBuilder` lets several typed producers share one librdkafka handle and poll thread (dotnet:src/Confluent.Kafka/DependentProducerBuilder.cs:30; Producer.cs:86-96) [checked].
- There is no wrapper-level message queue. Buffering is librdkafka's.

## 1.3 Copies: see 1.1 tables.

Schema Registry serdes (wrapper-adjacent, `Confluent.SchemaRegistry.Serdes.*`):
- Avro specific: `MemoryStream(initialBufferSize=1024)` → `stream.ToArray()` → `new byte[schemaIdSize + len]` + copy, plus a `ContinueWith` task. That is 3 managed buffers per message before the `MSG_F_COPY` (dotnet:src/Confluent.SchemaRegistry.Serdes.Avro/SpecificSerializerImpl.cs:240-262; AvroSerializer.cs:56) [checked].
- JSON: a serialized `string` (UTF-16, about 2x the bytes for ASCII) → `UTF8.GetBytes` → `new byte[]` concat (dotnet:src/Confluent.SchemaRegistry.Serdes.Json/JsonSerializer.cs:318-331) [checked].

## 1.4 Prior art (.NET)

Searches: `gh search issues "memory leak"` plus `gh api search/issues` with OR groups for OOM/high memory, alloc/GC/LOH, and RSS/growth. CHANGELOG grep for memory|leak|alloc.

| # | Title | State | Date | Gist | Status |
|---|---|---|---|---|---|
| 2268 | Memory leak with CancellationToken when error occurs | open | 2024-07-24 | sync `ProduceAsync` failure leaves the CTR on a long-lived CTS, rooting the shim + key/value | **open, still in 2.16.0**: catch at Producer.cs:992 does not dispose `handler.CancellationTokenRegistration` [checked] |
| 1748 | Possible memory issue with the producer when a message is large | open | 2022-01-17 | same root cause via MsgSizeTooLarge | open |
| 2562 (PR) | fix: Cancellation registration leak on synchronous ProduceAsync failure | open | 2026-01-23 | guarded finally disposes the CTR | unmerged |
| 2157 | Proposal for new low-alloc consume and produce paths | open | 2023-12-14 | Saxo: raw produce/consume without `Message`/`DeliveryResult` objects. +1 from the Azure Functions Kafka extension | open |
| 2543 | Proposal: allocation-free alternative API | open | 2025-11-14 | callbacks + `ReadOnlySpan<byte>` key/value for producer and consumer | open |
| 2599 (PR) | Zero-allocation ReadOnlySpan<byte> Produce via extension methods | open | 2026-03-27 | says per-message `byte[]` drives "millions of GC0/min" | open |
| 2496 | Expose a producer method that accepts ReadOnlySpan<byte> | open | 2025-07-10 | pooled buffers force a copy into a new array | open |
| 2367 (PR) | IProducer.ProduceAsync overload with minimal allocations | open | 2024-11-26 | pre-serialized bytes, no `Message`/result objects | open |
| 2369 (PR) | IConsumer.Consume overload taking a reusable ConsumeResult/Message | open | 2024-11-27 | profiler: per message 2 `byte[]` + TPO + `rd_kafka_message` box + ConsumeResult + Message. Claims 50% fewer allocations. Also lazily allocates the `Headers` list | open |
| 1782 (PR) | Support ArraySegment for serializers | open | 2022-03-23 | pooled/recycled buffers; motivates LOH for >85K | open |
| 1725 (PR) | Improve serialization memory management | open | 2021-11-22 | same theme | open |
| 2311 (PR) | Natively support Memory<byte> | open | 2024-09-13 | same theme | open |
| 1603 (PR) | Binary Producer with Span<T> | open | 2021-05-03 | same theme | open |
| 2177 (PR) | New serializer type for zero-allocation scenarios | closed (not merged) | 2024-01-22 | `ArraySegment` serializer. Author closed it in favour of newer PRs | known, unfixed |
| 1039 | ISerializer interface is not GC friendly | open | 2019-08-27 | asks for `ArraySegment`/`Span` | open |
| 2208 (PR) | Pool or remove buffers in StringAsPinnedUTF8 on NET6+ | open | 2024-04-11 | double buffer per string marshal | open |
| 2412 / 2225 | Span/UTF-8 statistics handler | open | 2025 / 2024 | stats JSON string per interval | open |
| 2063 | Memory leak | open | 2023-06-08 | vague repro, screenshot only | open, unclear |
| 1740 | Memory leak when reconnecting to a broker | open | 2021-12-16 | unmanaged growth (librdkafka lane) | open |
| 1650 | High memory consumption of the unmanaged memory of librdkafka | closed | 2021-07-08 | 12 consumers. Advice was fewer consumers | known (librdkafka lane) |
| 2020 (PR) | Shave bytes | merged 2023-04-11 | | 64 B less per produce | fixed in 2.1.1 (CHANGELOG.md:397 [checked]) |
| 2497 (PR) | Array pooling in the (SR) deserialization hot path | merged 2025-07-25 | | | fixed |
| 2531 (PR) | Remove unnecessary array allocation in deserialization | merged 2025-10-15 | | removes dead NETCOREAPP2_1 path that forced `ToArray` | fixed |
| 2480 | Rework SchemaId encoding to minimise allocations | merged | 2025-05-29 | | fixed in 2.10.1 (CHANGELOG.md:207 [checked]) |
| 2673 | Cache subject name tasks to reduce per-message allocations | closed | 2026-10-19 | SR serdes | likely 2.16.0 |
| 1289 | Dispose ProduceAsync's CancellationTokenRegistration | merged 2020-05-18 | | success-path CTR leak | fixed in 1.4.3 (CHANGELOG.md:642 [checked]) |
| 640 | Memory leak in ProduceAsync | | | regression | fixed in 1.0.0-beta2 (CHANGELOG.md:934 [checked]) |
| 201 / 583 | TaskDeliveryHandlers leak with delivery.report.only.error | closed | 2017 / 2018 | the reason that config is now rejected | fixed (Producer.cs:726-733) |
| 1022 | Memory leak in Produce, but not in ProduceAsync | closed | 2019-08-02 | | closed |
| CHANGELOG | "Reduced memory use when producing with delivery reports disabled" | | | | 1.9.0 (CHANGELOG.md:494 [checked]) |
| CHANGELOG | "IDeserializer now exposes ReadOnlySpan<byte> ... directly referencing librdkafka memory" | | | the consume-side zero-copy contract | 1.0.0-beta (CHANGELOG.md:947 [checked]) |

Orleans: `jonathansant/Orleans.Streams.Kafka` (87 stars, last commit d9d3f34, 2024-02-29) [checked via gh api]. `OrleansContrib/Orleans.Streams.Kafka` (13 stars) also exists [checked listing only].
- Produce: `Task.Run(() => producer.ProduceAsync(ns, new Message<byte[], KafkaBatchContainer>{ Key = UTF8.GetBytes(streamKey), Value = batch, Timestamp = UtcNow }))` (Producer/ProducerExtensions.cs:11-19) [checked].
- Value serializer: `OrleansJsonSerializer.Serialize` → `string` → `UTF8.GetBytes` (Serialization/KafkaBatchContainerSerializer.cs:17-20) [checked].
- Consume: `IConsumer<byte[], byte[]>` with a `Consume(PollTimeout)` loop (Core/KafkaAdapterReceiver.cs:28, :54, :157) [checked]. Each value is `ToArray`'d, then JSON-deserialized.
- No `dotnet.*` keys are set, so all defaults apply (Config/KafkaStreamOptionsExtensions.cs:7-40) [checked].
- So every in-flight event keeps its whole `KafkaBatchContainer` reachable until the broker acks (via N1), and every message makes 3 payload-sized managed allocations on produce (string, bytes, native copy) and 2 on consume [inferred].

## 1.5 Hypotheses (.NET), ranked

Ranking: reach × expected bytes × ease of proof. The kill criterion says which result drops the hypothesis.

**N1. `ProduceAsync` keeps the caller's whole `Message` (and likely the serialized key) alive until the delivery report, and `delivery.report.fields` cannot release it.**
- Path: Producer.cs:905-1000 async state machine + shim (Producer.cs:954-957) + GCHandle (Producer.cs:323).
- Suspected waste: under broker latency or backpressure, in-flight count × (Message graph + shim + Task + box + GCHandle) is held, gets promoted to gen1/gen2, and inflates gen2/LOH until a full GC. `Value` in the Orleans provider is a full `KafkaBatchContainer` [inferred].
- Evidence: `message` is read after the await (Producer.cs:992-1000) [checked]. Roslyn hoisting [inferred]. Shim holds Key/Value under default fields (Producer.cs:955-956) [checked].
- Measure: harness producing N msgs/s with value size S against a broker with injected ack latency (for example `tc netem` or throttled quota). Take `dotnet-gcdump` at steady state: count `Message<,>`, `TypedTaskDeliveryHandlerShim`, `AsyncStateMachineBox` instances, and retained bytes. `dotnet-counters` System.Runtime: `gc-heap-size`, `gen-1-gc-count`, `gen-2-gc-count`, `gen-2-size`, `loh-size`, `time-in-gc`. Compare 4 variants: ProduceAsync default; ProduceAsync with fields=status; `Produce(Action)` with fields=status; and a prototype that drops `message` from the catch path and nulls hoisted locals.
- Decision: keep if retained bytes per in-flight message scale with S under ProduceAsync and do not under the prototype. Kill if `gcdump` shows no `Message<,>` retention at in-flight > 10k.
- Likely fix: build the `ProduceException` from `topicPartition` alone, or move the post-await code into a non-async continuation that captures only what it needs. Document that fields=status releases Key/Value only on the `Produce` path today.
- Reach: every `ProduceAsync` user, including the Orleans provider. High.

**N2. Mandatory exact-length `byte[]` per serialized key/value. The librdkafka copy makes pooling safe but no public API allows it.**
- Path: ISerializer.cs:38 → Producer.cs:934 → SafeKafkaHandle.cs:386-411 (`MSG_F_COPY`).
- Suspected waste: 1 payload-sized managed allocation per message, on the LOH when ≥85 KB. Allocation rate drives gen0 count. LOH churn fragments.
- Evidence: contract [checked]. `ProduceImpl` already takes offset/length (Producer.cs:299-303) [checked]. Copy happens inside `produceva` [checked]. Prior art #1782, #2599, #2496, #2543, #2177, #1039.
- Measure: BenchmarkDotNet `[MemoryDiagnoser]` allocated bytes/op for 1 KB, 64 KB, 128 KB values. In a soak, `dotnet-counters` `alloc-rate`, `gen-0-gc-count`, `loh-size`, plus RSS. Prototype: an internal `Produce(topic, ArraySegment<byte>/ReadOnlySpan<byte>)` fed from `ArrayPool.Shared`, returned right after `produceva`.
- Decision: keep if allocated bytes/op drops by ≈ payload size and LOH churn goes away for 128 KB. Kill if the delta stays under 5% of process RSS at Orleans-like sizes.
- Likely fix: a span/segment produce overload or an `IBufferWriter` serializer interface.
- Reach: every producer. Highest bytes for large payloads.

**N3. Fixed per-message produce overhead independent of payload: header copy-back in the DR, empty `Headers`, topic `StringToHGlobalAnsi`, result objects.**
- Path: Producer.cs:910 (empty Headers), LibRdKafka.cs:1217 (native topic malloc/free), Producer.cs:239-262 (DR header copy-back, default on), Producer.cs:223 (box), :279-289, :1131-1142 (4-6 result objects).
- Suspected waste: about 10-15 small objects per message plus duplicated header bytes. Mostly gen0 churn, plus 2 native mallocs per message (topic + headers list).
- Evidence: [checked] lines above. The object count is [inferred].
- Measure: BenchmarkDotNet allocated bytes/op and `dotnet-trace --profile gc-verbose` AllocationTick by type, at defaults vs `dotnet.producer.delivery.report.fields=status` vs `none`. For native, `DOTNET_` + `heaptrack`/`malloc` counts on Linux.
- Decision: config alone is a zero-code win if fields=status cuts bytes/op ≥30% with headers present.
- Likely fix: document fields=status as a recommendation. Lazily create `Headers`. Reuse a cached UTF-8 topic buffer (the per-handle `topicHandles` map already exists). Skip DR header copy-back unless asked.
- Reach: every producer. Small per message, large at high msg/s.

**N4. Consume allocates a topic string, an empty Headers and 3-4 wrapper objects per message, and deserializers copy again.**
- Path: Consumer.cs:931, :945, :972, :1083-1096. Deserializers.cs:244 (`ToArray`).
- Suspected waste: identical topic strings per message (not cached per `rkt`), `Headers` allocated even with zero headers, `TopicPartitionOffset` + `ConsumeResult` + `Message` per message. The `byte[]` value copy is the user's choice but is the default for `IConsumer<byte[],byte[]>` (the Orleans provider).
- Evidence: [checked] lines. #2369 profiler table gives 5 objects/message with fields off.
- Measure: BenchmarkDotNet or `dotnet-trace` allocation per consumed message at defaults vs `dotnet.consumer.consume.result.fields=none`. Prototype a per-`rkt` topic string cache and lazy Headers. Report gen0/sec at a fixed msg/s.
- Decision: keep if the topic cache + lazy headers cut allocated bytes/msg by ≥25% for small messages. Otherwise only the config recommendation survives.
- Likely fix: an `IntPtr → string` topic cache, lazy `Headers`, a reusable `ConsumeResult` API (#2369).
- Reach: every consumer.

**N5. Schema Registry serializers create 3 payload-sized buffers per message (Avro) or a UTF-16 string + 2 buffers (JSON).**
- Path: SpecificSerializerImpl.cs:240-262. JsonSerializer.cs:318-331.
- Suspected waste: 2-3x payload in managed garbage per message before the native copy. LOH at smaller logical sizes, because the JSON string is about 2x the bytes.
- Evidence: [checked].
- Measure: BenchmarkDotNet allocated bytes/op versus payload size. Prototype a pooled `ArrayBufferWriter`/`RecyclableMemoryStream` that writes the schema-id prefix first. This depends on N2 to avoid the final `byte[]`.
- Decision: keep if bytes/op drops from about 3x to about 1x payload.
- Reach: SR users only. The Orleans provider uses its own JSON serializer with the same string → bytes shape.

**N6. CTR leak on synchronous `ProduceAsync` failure (#2268, PR #2562 unmerged).**
- Path: Producer.cs:958-962 registers. The catch at :992 never disposes.
- Suspected waste: an unbounded leak of the shim + Key + Value per synchronous failure while the CTS lives. `Local_QueueFull` under backpressure is a common synchronous failure, and a host `stoppingToken` is a common long-lived CTS [inferred].
- Evidence: [checked] code. Issues #2268 and #1748.
- Measure: loop `ProduceAsync(..., stoppingToken)` against a full local queue (`queue.buffering.max.messages=1`, broker down). `dotnet-gcdump` count of `TypedTaskDeliveryHandlerShim` over time. Expect linear growth before the fix and flat after.
- Likely fix: PR #2562's guarded dispose.
- Reach: callers that pass long-lived tokens. A correctness leak, cheap to prove.

Side note, not memory: `catch (KafkaException)` at Producer.cs:992 also catches the awaited `ProduceException` (it derives from `KafkaException`, ProduceException.cs:25) and rethrows a new one with `Offset.Unset` and no inner exception. That loses the real delivery result [checked lines; behaviour inferred].

---

# Part 2. confluent-kafka-python (2.16.2)

## 2.1 Memory model

Produce, `Producer.produce(topic, value, key, ...)` (py:src/confluent_kafka/src/Producer.c:252-347) [checked]:
- Key and value are parsed with `"s|z#z#iOOLO"` (Producer.c:268). `z#` borrows the internal buffer of `bytes`, so there is no copy. For `str` it uses the cached UTF-8 representation of the str [inferred, CPython `z#` semantics]. That representation is created and kept on the str object for non-ASCII strings.
- `rd_kafka_producev(... RD_KAFKA_MSG_F_COPY ...)` (Producer.c:213-222) [checked] makes 1 native copy.
- `Producer_msgstate_new` `calloc`s a 16-byte `{Handle*, PyObject* dr_cb}` for every message and `Py_INCREF`s the callback (Producer.c:81-92, :320) [checked]. The comment says it "may return NULL", but the code always allocates [checked]. The msgstate holds only the callback, not the key/value objects.
- Headers: `py_headers_to_c` copies into `rd_kafka_headers_t` (py:src/confluent_kafka/src/confluent_kafka.c:2196-2210) [checked].
- `dr_msg_cb` is registered unconditionally (Producer.c:1619) [checked].

Delivery report, `dr_msg_cb` (Producer.c:145-193) [checked]:
- If a callback is set, `Message_new0` builds a full `Message` and copies the value and key back into new `bytes` with `PyBytes_FromStringAndSize`, plus a new topic `str` (Producer.c:167; confluent_kafka.c:1249-1290, specifically :1264-1272) [checked]. This happens for every successful delivery, and no option skips the payload.
- `delivery.report.only.error` is intercepted by the wrapper and never passed to librdkafka (confluent_kafka.c:2876-2889) [checked]. librdkafka therefore still emits a DR event for every message, and the wrapper filters successes in `dr_msg_cb` (Producer.c:164-165) [checked].
- No background poll thread exists in the sync Producer [checked: no Thread usage outside the aio/kafkatest/SR code]. DR events, and the librdkafka messages with their copied payloads that they reference, wait until the application calls `poll()`/`flush()` [inferred, librdkafka lane: messages are destroyed after DR serving and count against `queue.buffering.max.*` until then].

Consume:
- `poll()` → `rd_kafka_consumer_poll` → `Message_new0` (value + key `PyBytes` copies + topic `str`), then `rd_kafka_message_detach_headers` into `c_headers` for lazy decoding, then `rd_kafka_message_destroy` (py:src/confluent_kafka/src/Consumer.c:1173-1222) [checked].
- `consume(num_messages, timeout)`: `malloc(num_messages * sizeof(ptr))` per call, sized to the request not the result (Consumer.c:1320) [checked]. One `rd_kafka_consume_batch_queue` (Consumer.c:1329) then materialises all n `Message` objects with full payload copies before returning (Consumer.c:1349-1361) [checked]. The cap is 1,000,000 (Consumer.c:1312) [checked].
- `Message` is GC-tracked (`Py_TPFLAGS_HAVE_GC`, confluent_kafka.c:1186) [checked], so each instance carries the GC header and counts toward gen0 thresholds [inferred].
- Headers are lazy: `c_headers` is decoded to a list of tuples only on `msg.headers()` (confluent_kafka.c:605-615) [checked]. `DeserializingConsumer` calls `msg.headers()` for every message to build `SerializationContext` (py:src/confluent_kafka/deserializing_consumer.py:233) [checked], which defeats the laziness. `DeserializingConsumer.consume` raises `NotImplementedError` (deserializing_consumer.py:254-260) [checked].
- No zero-copy (buffer protocol / memoryview) consume API exists [checked: values are always `PyBytes_FromStringAndSize`].

asyncio producer `confluent_kafka.aio.AIOProducer` (py:src/confluent_kafka/aio/producer/) [checked]:
- Defaults: `max_workers=4` `ThreadPoolExecutor`, `batch_size=1000`, `buffer_timeout=1.0` s (_AIOProducer.py:42-77).
- Per message: an `asyncio.Future` + a `msg_data` dict (_AIOProducer.py:196-198), kept in `_message_buffer` / `_buffer_futures` (_producer_batch_processor.py:48-59). At flush: a `copy.copy` of each dict (_producer_batch_processor.py:281) and a closure per message (_producer_batch_processor.py:299-315). Then `produce_batch` + `poll(0)` in the executor (_kafka_batch_executor.py:84, :93). On delivery the future's result is a `Message` holding copies of key and value (_producer_batch_processor.py:310).
- A wrapper-level queue: up to `batch_size` user values held in Python before librdkafka sees them, then the librdkafka copy, then a DR copy referenced by the future.
- Headers are rejected (_AIOProducer.py:207-213). C `produce_batch` parses headers, then destroys them (Producer.c:797, :818-822) [checked]. PR #2408 is open to make that raise.

SerializingProducer (py:src/confluent_kafka/serializing_producer.py:258-279) [checked]: serializer returns `bytes` → `produce` borrows them, no extra wrapper copy. The SR Avro serializer writes into a `BytesIO`, then `getvalue()` copies (py:src/confluent_kafka/schema_registry/_sync/avro.py:511-530) [checked], then the schema-id framing [inferred: one more concat].

## 2.2 Wrapper-only configs and threads

| Key | Effect | Cite |
|---|---|---|
| `on_delivery` (and per-call `callback`/`on_delivery`) | default DR callable, INCREF'd per message into msgstate | confluent_kafka.c:2862-2874; Producer.c:265, :304-308 [checked] |
| `delivery.report.only.error` | handled in the wrapper, not librdkafka. Every DR is still produced and served | confluent_kafka.c:2876-2889 [checked] |
| `on_commit` | consumer offset-commit callback | confluent_kafka.c:2905 [checked] |
| `error_cb`, `throttle_cb`, `stats_cb`, `logger`, `oauth_cb` | Python callbacks. `stats_cb` builds a JSON str per interval | confluent_kafka.c:3321-3389, :3051 [checked lines exist] |
| `default.topic.config` | merged into the top-level config | confluent_kafka.c:3272-3282 [checked] |
| `plugin.library.paths` | path resolution | confluent_kafka.c:3256-3265 [checked] |
| AIOProducer ctor `batch_size`=1000, `buffer_timeout`=1.0, `max_workers`=4 | Python-side buffer + thread pool | _AIOProducer.py:42-77 [checked] |

Threads: none in the sync client beyond librdkafka's. AIOProducer adds a `ThreadPoolExecutor(4)` and an asyncio timeout-monitor task (_buffer_timeout_manager.py:91-126) [checked]. There is no consume-side Python queue.

## 2.3 Copies

Produce: `bytes` value → 0 wrapper copies → 1 native (`MSG_F_COPY`). A `str` value adds 1 cached UTF-8 copy for non-ASCII [inferred]. DR with a callback → 1 more `bytes` copy of key and of value (confluent_kafka.c:1267-1272).
Consume: 1 `bytes` copy each for key and value, 1 topic `str` per message. Header values are copied only when `headers()` is called.

## 2.4 Prior art (Python)

Searches: `gh api search/issues` with OR groups for leak, OOM/MemoryError/high memory, and RSS/growth/alloc/tracemalloc/memray (a 5-OR cap per query). CHANGELOG grep.

| # | Title | State | Date | Gist | Status |
|---|---|---|---|---|---|
| 2167 / PR 2170 | Memory leak when `produce` is called with headers and raises | closed | 2026-01 | `rd_headers` not freed on BufferError/RuntimeError | fixed in v2.13.2 (CHANGELOG.md:229 [checked]) |
| 1710 (PR) | PyDict_SetItem leaks | merged | 2024-02 | | fixed in v2.5.0 (CHANGELOG.md:558 [checked]) |
| 1901 | Multiple calls to list_offsets() may leak | closed | 2025-01-09 | admin | fixed |
| 1820 | Memory leak because of stats collection | closed | 2024-09-24 | stats_cb path | closed |
| 2223 | Potential memory leak on producer | closed | 2026-03-25 | large messages. The reporter's own variables held the payloads | not a bug |
| 1361 | Suspicious memory leak in producer (rdkafka) | closed | 2022-06-03 → 2025-12-08 | OOMKilled 384 MiB pod. RCA with memray `--native`: stable, librdkafka buffers | known (librdkafka lane) |
| 759 | Memory issue when consumer backlog is high | closed | 2020-01-07 | 20K × 175 KB backlog. Fix: `queued.max.messages.kbytes` | known (librdkafka config) |
| 1266 | Potential memory leaks? | closed | 2022-01-15 | split-and-retry on too-large messages. Closed as GC/librdkafka buffering | known |
| 84 | Producer memory leak with delivery.report.only.error | closed | 2016 | the reason for today's wrapper interception | fixed (confluent_kafka.c:2877-2882 comment) |
| 2192 / 2132 (PR) | Ducktape memory-growth bound 1000 → 1200 MB for test_produce_with_compression | merged | 2026-02 / 2025-11 | CI perf harness tracks `max_memory_growth_mb` | existing lever: py:tests/ducktape/producer_benchmark_bounds.json, README.md:54 [checked] |
| 2044 (PR) | Update AsyncIO producer architecture | merged | 2025-09-09 | introduced the batch buffer design | n/a |
| 2408 (PR) | Raise NotImplementedError on headers in produce_batch | open | 2026-10-30 | a reviewer reports the PR segfaults DRs | open |
| 2440 (PR) | Use Py_TYPE() instead of leaking PyObject_Type() refs | open | 2026-11-14 | small refcount leak in error paths (`py_headers_to_c` TypeError message, confluent_kafka.c:2206 [checked]) | open |
| 1761 | Segfault on GC runs in multithreaded context | open | 2024-06-04 | | open |

## 2.5 Hypotheses (Python), ranked

**P1. Delivery reports copy key and value back into new `bytes` for every message, with no field selection.**
- Path: Producer.c:167 → confluent_kafka.c:1264-1272.
- Suspected waste: one full key+value Python allocation per delivered message whenever any `on_delivery` is set. AIOProducer keeps it alive as the future's result (_producer_batch_processor.py:310). Most callbacks only read `err`, topic, partition and offset [inferred].
- Evidence: [checked].
- Measure: `memray run --native` and `tracemalloc` (snapshot diff, grouped by `lineno`) around `poll()` while producing 1M × {1 KB, 100 KB} with a no-op callback. Metric: bytes allocated in `poll` per DR, and peak heap. Then RSS (`psutil`) with AIOProducer awaiting futures.
- Decision: keep if DR allocation ≈ key+value size per message and a prototype flag that skips the payload removes it.
- Likely fix: a `delivery.report.fields`-style option, mirroring .NET, or a lazy payload copy only on `msg.value()` inside the callback (rkm is valid only during the callback).
- Reach: every Python producer with a callback, and all AIOProducer users.

**P2. Without a background poll, delivered messages (with their payload copies) sit in librdkafka until the app calls `poll()`, and `delivery.report.only.error` does not help because the wrapper intercepts it.**
- Path: no poll thread. `dr_msg_cb` always registered (Producer.c:1619). Wrapper-level `dr_only_error` (confluent_kafka.c:2876-2889).
- Suspected waste: native RSS of up to `queue.buffering.max.kbytes` (librdkafka default, about 1 GiB) held by acked-but-unserved messages in apps that poll rarely [inferred; confirm with the librdkafka lane].
- Evidence: [checked] wrapper lines. The librdkafka retention semantics are [inferred].
- Measure: produce at a fixed rate with `poll()` every {1 ms, 100 ms, 10 s, never}. Record RSS over time and `stats_cb` `msg_cnt`/`msg_size`. Compare `delivery.report.only.error=true` against a patched build that forwards it to librdkafka when no per-message callbacks exist.
- Decision: keep if RSS grows with poll interval while `msg_cnt` includes already-acked messages.
- Likely fix: forward `delivery.report.only.error` natively when safe. Skip `dr_msg_cb` when there is neither a default nor a per-call callback. Document `poll(0)` cadence. Consider an opt-in background poll.
- Reach: sync producers that call `produce()` in bursts. Common in scripts and web handlers.

**P3. `consume(num_messages)` materialises n full copies at once, plus a topic `str` per message.**
- Path: Consumer.c:1320-1361. confluent_kafka.c:1264-1272.
- Suspected waste: peak Python heap ≈ n × (payload + about 200 B of object overhead), for example 10k × 100 KB ≈ 1 GB per call, overlapping librdkafka's fetch buffers until `message_destroy`. Identical topic strings per message [inferred sizes].
- Evidence: [checked] lines. Issue #759.
- Measure: `memray` peak memory and `tracemalloc` peak for `consume(10_000)` vs a `poll()` loop at equal throughput. Then RSS. Prototype: a per-`rkt` cached topic str and a zero-copy `Message` exposing `memoryview` over a retained `rd_kafka_message_t`.
- Decision: keep the topic cache if bytes/msg drop measurably for small messages. Keep zero-copy only if peak RSS drops more than the fetch-buffer pinning it adds; zero-copy keeps whole fetch buffers alive per retained message (librdkafka lane).
- Likely fix: intern/cached topic, documented batch sizing, an optional buffer-protocol value.
- Reach: all consumers. Batch users most.

**P4. AIOProducer adds a Python-side queue and about 6 Python objects per message.**
- Path: _AIOProducer.py:196-219; _producer_batch_processor.py:48-59, :281, :299-315.
- Suspected waste: future + dict + dict copy + closure/cell + function, plus the value retained until flush (≤1000 msgs or 1 s) and then until DR.
- Evidence: [checked].
- Measure: `tracemalloc` allocated bytes/msg and peak, AIOProducer vs sync Producer + `poll(0)`, same payloads. `memray` flamegraph to attribute.
- Decision: keep if wrapper overhead is more than 300 B/msg or peak is more than 2x the sync Producer.
- Likely fix: one tuple per message instead of dict + copy, a callback bound via `functools.partial` or the future's `set_result` directly, and no shallow copy.
- Reach: asyncio users (newer API).

**P5. `DeserializingConsumer` forces header decoding for every message.**
- Path: deserializing_consumer.py:233 → confluent_kafka.c:605-615 → c_headers_to_py (confluent_kafka.c:2218-2245).
- Suspected waste: list + tuple + str + bytes per header per message even when the deserializer ignores headers.
- Evidence: [checked].
- Measure: `tracemalloc` bytes/msg with 5 headers × 50 B, before and after passing headers lazily.
- Likely fix: a lazy ctx headers property.
- Reach: DeserializingConsumer users. Smaller bytes.

**P6. Always-allocated msgstate (calloc per message even without a callback) and unconditional DR events.**
- Path: Producer.c:81-92, :320, :1619.
- Suspected waste: 16 B native + malloc overhead per in-flight message. The DR event per message also costs librdkafka op allocations.
- Measure: `heaptrack`/`memray --native` malloc count per produced message, no-callback case.
- Likely fix: return NULL when `dr_cb == NULL`, which the comment already promises.
- Reach: callback-less producers. Low bytes. Folds into P2.

---

## Measurement notes (both clients)
- Separate managed and native first. In .NET use `dotnet-counters` `gc-heap-size` vs process working set. In Python use `tracemalloc` (Python allocators only) vs `memray --native` and RSS. Wrapper savings can be masked by librdkafka queue sizing, which is the other lane. Pin `queue.buffering.max.*`, `linger.ms`, `queued.max.messages.kbytes` and `fetch.max.bytes` identically across variants.
- Report per-message allocated bytes (deterministic, low noise) and steady-state retained bytes (`dotnet-gcdump`, memray peak) separately. Allocation rate is not footprint. Only N1, N6, P2 and P3 claim retained footprint. N2-N5 claim allocation rate and LOH churn, which shows up as footprint through GC heap growth and fragmentation.
- Python has an in-repo harness to extend: py:tests/ducktape/ (producer_benchmark_metrics.py, consumer_benchmark_metrics.py, `max_memory_growth_mb`) [checked].
