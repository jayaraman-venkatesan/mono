# Wrapper-layer memory recon: confluent-kafka-go, rust-rdkafka, confluent-kafka-javascript

Goal: rank testable hypotheses for memory waste that each wrapper adds on top of librdkafka v2.16.0. Read-only. Nothing measured.

Sources (paths relative to each repository root at the commit named):
- Go: `confluent-kafka-go` v2.16.1 @ ab81f8c. Paths below are under `kafka/` unless noted.
- Rust: `rust-rdkafka` v0.40.0 @ 0dda397. Paths under `src/`.
- JS: `confluent-kafka-javascript` v1.11.0 @ c38afb3. Paths from repo root.
- librdkafka docs: `librdkafka/CONFIGURATION.md` @ c6c9973c (v2.16.0).

Labels: [checked] means I read the line or page. [inferred] means reasoning from code or runtime knowledge, not read or measured.

---

## 1. confluent-kafka-go

### Memory model

Produce. `Producer.produce` passes the Go slice pointers for key and value straight into `do_produce` with `RD_KAFKA_MSG_F_COPY` OR'd into the flags, so librdkafka makes the only payload copy (producer.go:216-251, 299-306) [checked]. Headers are copied twice. Go copies each key with `C.CString` and each value with `C.CBytes` (producer.go:280-288), then `rd_kafka_header_add` copies them into librdkafka and the temporaries are freed (producer.go:40-56) [checked]. Per-message state (deliveryChan, Opaque) goes into a per-handle `map[int]cgoif` via `cgoPut` when either is set (producer.go:258-260, handle.go:112-116, 266-293) [checked]. The batch producer (`go.batch.producer`, experimental) mallocs one C buffer per message, copies key+value into it and hands it over with `RD_KAFKA_MSG_F_FREE` (message.go:183-224, producer.go:340-355) [checked].

Delivery report. The poller pulls a DR event, allocates a `[]*C.rd_kafka_message_t` per event, and builds a new `*Message` per delivered message with `newMessageFromC` (event.go:229-275) [checked]. `setupMessageFromC` copies value and key with `C.GoBytes` when `msgFields` allow it (message.go:145-150) [checked]. The producer default is `go.delivery.report.fields="key,value"` (producer.go:546-551) [checked], so every delivered message is copied back into the Go heap in full. Per message it also allocates a `*string` for the topic (message.go:141-142) and an `*int32` for the leader epoch (message.go:164-168) [checked].

Consume. `Poll`/`ReadMessage` call `eventPoll(nil, ...)` (consumer.go:451-454) [checked]. The FETCH branch converts through `newMessageFromGlueMsg` (event.go:185-188) [checked], which copies headers with `C.GoString`/`C.GoBytes` (message.go:106-118, 129-131) and then calls `setupMessageFromC` (message.go:133). The consumer's `msgFields` are all-true by default (handle.go:152-153, 453-459) [checked], so `setupMessageFromC` extracts and copies the headers a second time and overwrites the first copy (message.go:151-159) [checked]. Value and key are copied once with `C.GoBytes` (message.go:145-150) [checked]. The librdkafka event is destroyed on the next poll, so the C message does not outlive the copy (event.go:60-62, 323-325) [checked].

Wrapper buffering.
- Producer `events` chan: `make(chan Event, go.events.channel.size)`, default 1,000,000 (producer.go:556, 602) [checked]. Created unconditionally, even with `go.delivery.reports=false`.
- Producer `produceChannel`: `make(chan *Message, go.produce.channel.size)`, default 1,000,000 (producer.go:562, 603) [checked]. Created even if `ProduceChannel()` is never used.
- Go allocates the whole ring buffer at `make` time: 1e6 x 16 B (interface) = 16 MB plus 1e6 x 8 B (pointer) = 8 MB of heap per producer [inferred from Go's chan layout]. RSS is lazy until `sendx` wraps over the slots, but the heap accounting and the GC pacer see 24 MB at once [inferred].
- The events chan is also a second message queue. The poller moves DRs out of librdkafka (which frees librdkafka's `queue.buffering.max.messages` slots) into a chan that holds up to 1M `*Message`, each with its key+value copy [inferred from event.go:256-266 + the 1M default].
- Consumer events chan only with deprecated `go.events.channel.enable`, default size 1000 (consumer.go:636-647, 682-689) [checked].
- Logs chan 10000 when `go.logs.channel.enable` and no user chan (handle.go:174-177) [checked].
- `rktCache` map of topic handles grows without bound with topic churn (handle.go:104-106, 196-218) [checked]. Open issue #715.
- Scales with partition count: no. All of these scale with message count or topic count [inferred].

### Wrapper configs (defaults)

| Key | Default | Where | Memory effect |
|---|---|---|---|
| go.events.channel.size (producer) | 1000000 | producer.go:509, 556 [checked] | 16 MB chan buffer per producer, up to 1M parked DR messages |
| go.produce.channel.size | 1000000 | producer.go:510, 562 [checked] | 8 MB chan buffer per producer, always allocated |
| go.delivery.reports | true | producer.go:504, 540-544 [checked] | DR forwarded to Events() |
| go.delivery.report.fields | "key,value" | producer.go:506, 546-551 [checked] | full key+value GoBytes copy per DR |
| go.batch.producer | false | producer.go:501, 534-538 [checked] | per-message C malloc copy, map of slices up to 1M msgs (producer.go:647-692) |
| go.events.channel.enable / size (consumer) | false / 1000 | consumer.go:597-598, 636-647 [checked] | deprecated chan consumer |
| go.logs.channel.enable | false | config.go:261, handle.go:176 [checked] | 10000-slot LogEvent chan |
| go.application.rebalance.enable | false | consumer.go:630 [checked] | none |
| SerializingProducer (experimental, new in 2.16.0) | n/a | serializing_producer.go:208-276, serializable_message.go:27-37, 51-61 [checked] | serialized keyBytes/valueBytes pinned on the SerializableMessage (held as Opaque in cgomap) until DR. DR key+value GoBytes copies are built and then dropped by `sendToChannel` (serializing_producer.go:179-196) |

No consumer-side `go.consumer.message.fields` exists at this commit. Open PR #1589 adds one [checked].

### Copies (per message)

| Path | Copies the wrapper adds | Evidence |
|---|---|---|
| Produce key/value | 0 Go-side. librdkafka copies (F_COPY) | producer.go:299-306 [checked] |
| Produce headers | 2 transient C copies (CString/CBytes, then header_add) | producer.go:280-288, 40-56 [checked] |
| Produce opaque/deliveryChan | 1 map entry + interface box (cgoDr) | producer.go:258-260, handle.go:266-277 [checked] |
| DR (default) | key + value GoBytes, *string topic, *int32 epoch, Message struct, rkmessages slice per event | event.go:235-240, message.go:139-171 [checked] |
| Consume | value + key GoBytes, headers copied twice, *string, *int32 | message.go:120-171 [checked] |

### Prior art (confluentinc/confluent-kafka-go)

Search note: 2 gh search calls worked (by API). 3 earlier `gh search` calls returned nothing because the CLI quoted the OR terms, and 4 more were malformed or rejected (more than 5 OR operators). That is over the 8-call budget. CHANGELOG has no memory/leak entries at all. Only v1.6.1 (CHANGELOG.md:703-705) and v1.7.0 (CHANGELOG.md:668-670) touch DR copy cost [checked].

| # | Title | State | Date | Gist | Status |
|---|---|---|---|---|---|
| 1540 | Fix header check condition in message.go (PR) | open | 2026-04-26 | Double header extraction on consume. `_Cfunc_GoBytes` top growing alloc. Adds a `msg.Headers == nil` guard | known, open (matches G3) [checked] |
| 1589 | Ability to disable cgo copying of message fields in consumer (PR) | open | 2026-07-31 | Adds `go.consumer.message.fields`. Headers copy = 6% CPU | open [checked] |
| 597 | Producer.Close() does not free underlying memory | open | 2021-02-24 | create+produce+close shows 24,087,376 B/op, "22MB per producer" | open, matches G1 (16 MB + 8 MB chans) [checked numbers, attribution inferred] |
| 524 | Option to reduce allocations for producer DR events | closed | 2020-09-04 → 2021-06-26 | DR re-allocates message body | fixed in v1.6.1 via `go.delivery.report.fields`, but default still `key,value` [checked] |
| 578 | High memory usage when producing messages | open | 2020-12-25 | `_Cfunc_GoBytes` dominates heap | open (G2) [checked] |
| 1060 | High memory usage when producing messages | open | 2023-09-18 | GoBytes high under slow broker. Reads Events() | open (G1/G2) [checked] |
| 1171 | High memory usage with kafka.consumer | open | 2024-04-10 | 402 MB in `_Cfunc_GoBytes` on consumer | open (G3 partly) [checked] |
| 513 | Why _Cfunc_GoBytes takes such high memory | closed | 2020-08-25 → 2020-08-26 | same symptom | closed, no fix [checked] |
| 758 | Producer memory leak | open | 2022-04-08 | leak with custom deliveryChan. Workaround: singleton producer | open [checked] |
| 1326 | my producer use too many memory | open | 2024-10-31 | RSS grows to OOM, pprof small, `go.delivery.reports=false` | open (G4 candidate) [checked] |
| 1056 | Memory leak while producing message? | open | 2023-08-31 | `_Cfunc_GoString` retained, OOMKilled | open [checked] |
| 715 | Flush stale topics in the Handler cache | open | 2021-11-23 | `rktCache` grows unbounded with topic churn | open [checked] |
| 1332 | memory leaked with go.batch.producer + big messages | open | 2024-11-07 | batch producer path | open [checked title] |
| 762 | memory leak when creating many AdminClients | open | 2022-04-13 | — | open [checked title] |
| 967 | AdminClient memory leak in long-lived AdminClient | closed | 2023-03-27 → 2023-05-15 | — | fixed (version not read) [checked title] |
| 833 | Linear memory increase with idle consumer | closed | 2022-08-01 → 2023-05-15 | — | fixed (version not read) [checked title] |
| 183 | Memory leak when the producer uses Headers | closed | 2018-05-10 → 2018-05-14 | — | fixed [checked title] |

### Hypotheses (ranked)

**G1. Producer channels default to 1M slots: 24 MB fixed per producer, and up to 1M parked DR copies.**
- Path: `NewProducer` → `make(chan Event, 1e6)` + `make(chan *Message, 1e6)` (producer.go:556-603) [checked]. The poller parks DRs in `p.events` (event.go:256-266) [checked].
- Waste: 24 MB of heap per producer at construction, and 16 MB is touched as the ring wraps [inferred]. A slow or absent Events() reader holds up to 1M `*Message` objects, each with a key+value copy, after librdkafka has already freed its slot [inferred]. GC scans the 16 MB pointer buffer every cycle, and the pacer's heap goal counts it [inferred].
- Evidence: defaults [checked]. #597 reports 24,087,376 B/op for create+produce+close, which is 16e6 + 8e6 + 87 KB [checked numbers]. #1060 [checked].
- Measure: `pprof -inuse_space` and `runtime.MemStats.HeapAlloc` right after `NewProducer`. RSS of N producers. Second test: produce M messages of size S without draining Events(), then plot heap vs M up to 1.1M.
- Fix: size `events` from `queue.buffering.max.messages` (100000 default, CONFIGURATION.md:164 [checked]) or a small constant. Create `produceChannel` lazily in `ProduceChannel()`. Both are internal.
- Reach: every Go producer. Fixed 24 MB per instance, plus up to 1M x S when the reader lags.

**G2. The DR copies key and value by default.**
- Path: `eventPoll` DR branch → `newMessageFromC` → `C.GoBytes` (event.go:240, message.go:145-150) [checked]. Default `"key,value"` (producer.go:546) [checked].
- Waste: one full payload allocation per produced message that most callers never read. With SerializingProducer the copy is built and then dropped (serializing_producer.go:179-196) [checked].
- Evidence: #578, #1060, #513, #524 [checked].
- Measure: `pprof -alloc_space` and allocs/op in a produce benchmark at S = 100 B, 1 KB and 64 KB, comparing fields `key,value` vs `none`. Also RSS and GC count over 10M messages.
- Fix: default `none`, which is breaking. Or skip the copy when `sendMessageToChannel` is set and for messages whose DR has no reader.
- Reach: every Go producer on default config. Halves Go-heap allocation bytes per produced byte [inferred].

**G3. The consumer copies headers twice per message.**
- Path: `newMessageFromGlueMsg` copies headers (message.go:129-131), then `setupMessageFromC` copies them again because consumer `msgFields.Headers` is true by default (message.go:151-159, handle.go:152-153) [checked].
- Waste: 2x GoString/GoBytes per header per message, plus 2 C mallocs of the tmphdr array (event.go:45, message.go:117) [checked]. The first copy is garbage at once.
- Evidence: open PR #1540 describes the same thing [checked]. #1171 [checked].
- Measure: `pprof -alloc_space` and allocs per message consuming messages with 0, 4 and 16 headers. Compare against a patched build.
- Fix: guard the second extraction (PR #1540) or drop the first one. Zero behavior change.
- Reach: every Go consumer reading messages with headers.

**G4. With go.delivery.reports=false, a DR batch stops at the first message that has no channel and leaks the rest.**
- Path: in the DR loop, a message with `ch == nil` and `!h.fwdDr` sets `retval = msg; break out`. The `out:` label exits the whole event loop, so later messages in the same DR event never reach `cgoGet` (event.go:233-275) [checked].
- Waste: `cgomap` entries (cgoDr with Opaque and deliveryChan) leak for every later message that had an Opaque or deliveryChan. Those deliveryChans also never fire [inferred from control flow]. Go maps never shrink, so `cgomap` keeps its peak in-flight bucket array anyway [inferred].
- Evidence: control flow [checked]. #1326 (OOM with `go.delivery.reports=false`, pprof small) and #758 (deliveryChan leak) may be related [checked bodies, link inferred].
- Measure: `go.delivery.reports=false`. Interleave `Produce(m, nil)` with `Produce(m, ch)` or `m.Opaque=x`. Count `len(h.cgomap)` through a test hook or pprof inuse after Flush.
- Fix: `continue` instead of `break out` when the poller has a channel.
- Reach: narrow (mixed sync/async or Opaque without DRs). It is a true leak.

---

## 2. rust-rdkafka

### Memory model

Produce. `BaseProducer::send` borrows the payload and key through `ToBytes` (no copy) and calls `rd_kafka_producev` with `RD_KAFKA_MSG_F_COPY` (base_producer.rs:449-505) [checked]. It allocates a `CString` of the topic on every send (base_producer.rs:464-467) [checked]. Headers are an `OwnedHeaders` (a librdkafka `rd_kafka_headers_t`) handed over by pointer and `mem::forget` (base_producer.rs:486-503) [checked]. The opaque is `C::DeliveryOpaque::into_ptr()`. For `Box<T>` that is `Box::into_raw` (util.rs:237-241) [checked].

FutureProducer. Per send: `oneshot::channel()` (an `Arc<Inner<OwnedDeliveryResult>>` allocation) plus `Box::new(tx)` (a second allocation) as the DeliveryOpaque (future_producer.rs:187, 324-325, 371-372) [checked]. On success the DR sends only `Delivery {partition, offset, timestamp}`. On error it `detach()`es, which copies payload, key, topic and headers (future_producer.rs:189-203) [checked]. `OwnedDeliveryResult = Result<Delivery, (KafkaError, OwnedMessage)>` (future_producer.rs:151) [checked], so each in-flight oneshot slot is sized for the error variant [inferred].

DR dispatch: one `Vec` of message pointers per DR event and one `Arc<NativeEvent>` per event (base_producer.rs:401-421) [checked].

Consume. `poll_queue` → `handle_fetch_event` → `BorrowedMessage::from_client(ptr, Arc::new(event), ...)`, one `Arc` allocation per message (base_consumer.rs:201-208) [checked]. `BorrowedMessage` borrows key/payload in place (message.rs:309-313, 427-433) [checked]. Zero copy. The librdkafka event (and the fetch buffer behind it) lives as long as the `BorrowedMessage` [inferred; librdkafka internals are the other lane]. `detach()` copies key, payload, topic and headers into an `OwnedMessage` (message.rs:411-421) [checked]. The docs warn that holding many `BorrowedMessage`s fills consumer memory (message.rs:300-303) [checked].

Wrapper buffering. None beyond librdkafka queues. StreamConsumer has no channel. It keeps a `WakerSlab` (`Mutex<Slab<Option<Waker>>>`) per queue, one slot per live `MessageStream` (stream_consumer.rs:52-85, 112-120, 177) [checked], and a wake task every `max.poll.interval.ms/2` (stream_consumer.rs:240-262) [checked]. `split_partition_queue` creates one `NativeQueue` + `WakerSlab` per partition and forwards it away from the consumer queue (stream_consumer.rs:355-368, base_consumer.rs:344-363) [checked]. librdkafka then applies `queued.max.messages.kbytes` per partition when separate partition queues are used (CONFIGURATION.md:142) [checked], so prefetch capacity scales with the number of split partitions [inferred].

Stats. If `statistics.interval.ms` is set, the default `stats_raw` deserializes the whole JSON into `Statistics`, a tree of `HashMap`s per broker, topic and partition (client.rs:105-110, statistics.rs:66-68, 164, 225) [checked]. It is transient and scales with partition count [inferred].

### Wrapper configs (defaults)

There are no wrapper-only config keys. Every string key goes to librdkafka. The wrapper-level knobs are API:
- `ConsumerContext::main_queue_min_poll_interval` = 1 s (consumer/mod.rs:130-132) [checked].
- StreamConsumer wake interval = `max.poll.interval.ms / 2` (stream_consumer.rs:223-229, 254) [checked].
- `FutureProducer::send(record, queue_timeout)` retries `QueueFull` every 100 ms (future_producer.rs:327-336) [checked].
- ThreadedProducer/FutureProducer poll thread at 100 ms (base_producer.rs:691-696) [checked].
- `split_partition_queue` (per-partition prefetch, above).
- `ClientContext::stats` / `stats_raw` (default decode + `info!` Debug print, client.rs:95-110) [checked].

### Copies (per message)

| Path | Copies the wrapper adds | Evidence |
|---|---|---|
| send key/payload | 0. librdkafka copies (F_COPY) | base_producer.rs:478 [checked] |
| send topic | 1 CString alloc+free | base_producer.rs:464 [checked] |
| FutureProducer opaque | oneshot Arc + Box (2 allocs) held until DR | future_producer.rs:324-325 [checked] |
| DR success (Future) | none (Delivery is POD) | future_producer.rs:194-199 [checked] |
| DR error (Future) / send error | detach: payload+key+topic+headers | future_producer.rs:200, 342-352 [checked] |
| consume | 0 bytes. 1 Arc alloc per message | base_consumer.rs:207 [checked] |
| detach | payload+key+topic+headers | message.rs:411-421 [checked] |

### Prior art (fede1024/rust-rdkafka)

2 search calls returned results. 1 more hit the rate limit and was retried. changelog.md memory entries: 0.30.0 purge-on-drop "fixes leaking associated data (futures...)" (changelog.md:135-137) and 0.14.0 "Fix memory leak during consumer/producer error reporting" (changelog.md:758-759) [checked].

| # | Title | State | Date | Gist | Status |
|---|---|---|---|---|---|
| 855 | wrap return of rd_kafka_queue_get_main so it is released (PR) | merged 2026-11-29 | 2026-09-07 | queue handle from `rd_kafka_queue_get_main` leaked at client.rs:275 | fixed after 0.40.0, so still present at 0dda397 [checked] |
| 834 | Fix memory leak in client initialization (PR) | open | 2026-05-18 | `ManuallyDrop` config leaks when `rd_kafka_new` fails | open [checked] |
| 746 | FutureProducer's send observed to cause memory leak | open | 2024-11-20 | memory grows under MSK IAM. Maintainer points at tokio task memory and the poll thread busy loop | open, likely not a wrapper leak. Poll busy loop fixed in 0.40.0 #867 [checked] |
| 650 | memory appears to leak on consumer | closed | 2024-01-23 → 2024-02-01 | caused by `queued.max.messages.kbytes` 64 MB prefetch | not a bug [checked] |
| 220 | Memory keeps growing | closed | 2020-02-23 → 2021-11-26 | FutureProducer. The cause was an app vector of DeliveryFutures | not a bug [checked] |
| 634 | slight memory leak during usage | open | 2023-11-27 | points to librdkafka #4486 | open [checked] |
| 518 / 520 | Purge API / don't leak on dropping producer | closed | 2022-11/12 → 2023-04-17 | in-flight opaques leaked on drop | fixed in 0.30.0 [checked changelog] |
| 54 | Create non-copy producer | open | 2017-06-29 | asks for non-F_COPY send to save one alloc/free | open [checked] |
| 830 | Extending the lifetime of a BorrowedMessage | open | 2026-03-05 | users want to keep BorrowedMessage. That would pin native memory | open [checked] |
| 535 | Dropping PartitionQueue makes partition unavailable | open | 2023-01-12 | split-queue lifecycle | open [checked title] |
| 826 / 836 | TopicPartitionList::with_capacity OOM / guard (PR) | open | 2026-01-30 / 2026-05-22 | fuzzer huge capacity | open, not a footprint issue [checked] |

### Hypotheses (ranked)

**R1. Each split partition queue gets its own prefetch budget.**
- Path: `StreamConsumer::split_partition_queue` → `rd_kafka_queue_get_partition` + `rd_kafka_queue_forward(q, NULL)` (base_consumer.rs:344-363) [checked]. librdkafka: "when separate partition queues are used this setting applies per partition" (CONFIGURATION.md:142) [checked].
- Waste: prefetch bound becomes P x 64 MB (and P x `queued.min.messages`=100000) instead of 64 MB per consumer [inferred]. The docs push users to split for parallelism (stream_consumer.rs:322-333) [checked].
- Evidence: docs [checked]. #650 shows the 64 MB default already surprises users [checked].
- Measure: heaptrack or RSS on a consumer with backlog on P = 1, 8, 32, 128 partitions, split vs unsplit, consumer stalled for 10 s.
- Fix: the wrapper divides `queued.max.messages.kbytes` by the split count or documents it. Cross-check with the librdkafka lane.
- Reach: users of split partition queues (common for per-partition tokio tasks). Scales with partition count.

**R2. FutureProducer holds about 2 heap objects per in-flight message, sized for the error variant.**
- Path: `oneshot::channel()` + `Box::new(tx)` per send (future_producer.rs:324-325, 371-372) [checked]. Slot type `OwnedDeliveryResult` (future_producer.rs:151) [checked].
- Waste: the Box around a pointer-sized `Sender` is an extra allocation. Each oneshot `Inner` reserves space for `(KafkaError, OwnedMessage)` (payload Vec, key Vec, topic String, headers, timestamp) on every message, though the success variant is ~24 B [inferred, about 150-250 B per message]. At 100k in flight (librdkafka default `queue.buffering.max.messages`, CONFIGURATION.md:164 [checked]) that is about 15-25 MB [inferred].
- Evidence: code [checked]. Sizes [inferred].
- Measure: dhat `max bytes live` and allocs per send with N = 10k/100k in flight against a slow broker. `std::mem::size_of::<oneshot::Inner<OwnedDeliveryResult>>` through a probe binary.
- Fix: box the error variant (`Err(Box<(KafkaError, OwnedMessage)>)`, which changes the API) or implement `IntoOpaque` for `oneshot::Sender` with `Arc::into_raw` to drop the Box.
- Reach: every FutureProducer user. Linear in in-flight count.

**R3. A held BorrowedMessage pins native fetch memory.**
- Path: `BorrowedMessage { _event: Arc<NativeEvent> }` (message.rs:309-313) [checked]. The event and its message are destroyed only on drop [checked: no_op message drop, message.rs:315-321].
- Waste: holding a small message (for example across an `.await` in a spawned task) keeps the librdkafka op/event alive, and with it the fetch response buffer the payload points into [inferred; buffer sharing is librdkafka internals]. Go and JS copy and free at once, so they do not have this.
- Evidence: message.rs:300-303 doc warning [checked]. #830 users want longer-lived BorrowedMessage [checked].
- Measure: heaptrack. Consume 10k messages of 100 B, keep 1 of every N alive for 30 s, and compare RSS against `detach()` of the same messages.
- Fix: docs, or an opt-in `detach` policy. Measure-first: this could be a non-issue if librdkafka copies small payloads.
- Reach: async consumers that hold messages. Size depends on `fetch.max.bytes`.

**R4. Per-message allocator churn: topic CString on send, Arc per consumed message.**
- Path: base_producer.rs:464 and base_consumer.rs:207 [checked].
- Waste: 2 small malloc/free pairs per message. The bytes are tiny, but the churn feeds glibc fragmentation in long-running processes [inferred].
- Measure: dhat total allocs/msg. RSS over 1 h with glibc vs jemalloc.
- Fix: cache topic CStrings or use `rd_kafka_topic_t` handles. Reuse an event Arc for single-message fetch events.
- Reach: all users. Low expected win. Include only if the cheap measurement shows fragmentation.

---

## 3. confluent-kafka-javascript

### Memory model

Two APIs share one NAN native binding: the node-rdkafka-style API (`lib/producer.js`, `lib/kafka-consumer.js`) and the KafkaJS-compatible promisified API (`lib/kafkajs/`).

Produce (native). `Producer::NodeProduce` takes `node::Buffer::Data` of the value and key Buffers without copying (src/producer.cc:497-498, 529-530) [checked] and calls librdkafka with `RK_MSG_COPY` (src/producer.cc:241, 311) [checked]. A string key is copied to `Nan::Utf8String` and then to `new std::string` (src/producer.cc:542-547) [checked]. Each header is copied into a `std::vector<Header>` and again by `RdKafka::Headers::create` (src/producer.cc:594-626, 628) [checked]. An opaque becomes `new Nan::Persistent<v8::Value>` per message, held until the DR (src/producer.cc:561-566) [checked].

Delivery report (native). `Delivery::dr_cb` returns early when no JS callback is registered, without freeing the opaque Persistent (src/callbacks.cc:445-454) [checked]. Otherwise it builds a `DeliveryReport` that always `malloc`+`memcpy`s the key and copies `topic_name` and `error_string` into `std::string` (src/callbacks.cc:379-428) [checked]. It copies the payload only with `dr_msg_cb` (src/callbacks.cc:420-426) [checked]. DRs are queued in an unbounded `std::deque` (src/callbacks.h:136, src/callbacks.cc:275-279) [checked] and flushed at most 100 per uv async callback (src/callbacks.cc:287-298, 368-371) [checked]. Flush wraps key and payload as `Nan::NewBuffer` (takes ownership, no extra copy) and builds a JS object per DR (src/callbacks.cc:309-365) [checked].

KafkaJS producer. Sets `dr_cb = true` (not `dr_msg_cb`) (lib/kafkajs/_producer.js:309) [checked] and polls in background (lib/kafkajs/_producer.js:433) [checked]. Per message: `new Promise`, the `{resolve, reject}` opaque and its Persistent, all held until DR (lib/kafkajs/_producer.js:979-991) [checked]. The DR callback reads only topic, partition and offset (lib/kafkajs/_producer.js:388-411) [checked], so the native key copy and the key Buffer are pure waste on this path.

Consume (native). `KafkaConsumerConsumeNum::Execute` pulls up to `num` `RdKafka::Message*` on a worker thread into `m_messages` (src/workers.cc:857-915) [checked]. `HandleOKCallback` converts each one on the JS thread with `Conversion::Message::ToV8Object` and then deletes the native message (src/workers.cc:917-960) [checked]. `ToV8Object` copies the value, key and each header value into new Buffers through `Nan::Encode(..., BUFFER)` (src/common.cc:757-759, 769-775, 790-792) [checked; `Nan::Encode` BUFFER uses `node::Buffer::Copy`, inferred from Node source]. Headers are copied first by `get_all()` into `std::vector<Header>` (src/common.cc:769) [checked]. It also creates a new V8 string for the topic per message (src/common.cc:798-799) [checked]. Each message therefore costs its own ArrayBuffer backing store, counted in `process.memoryUsage().arrayBuffers` [inferred].

KafkaJS consumer cache.
- `MessageCache` holds a `Map` key→`PerPartitionMessageCache`, each a `LinkedList` with one node object per message (lib/kafkajs/_consumer_cache.js:11-60, 136-152) [checked]. Per-partition objects exist only for partitions with cached messages, so the cache does not scale with assigned partition count [checked: created in `#add`, deleted in `#removeEmptyPartition`].
- Fetch size `#messageCacheMaxSize` starts at 1 (lib/kafkajs/_consumer.js:187) [checked]. It is recomputed each fetch as `ceil(1500 ms x per-worker rate) x concurrency`, rounded up to a multiple of `maxBatchSize x concurrency` (lib/kafkajs/_consumer.js:1096-1120, 232) [checked]. The bound is a message count that follows throughput, not bytes.
- `js.consumer.max.batch.size = -1` → `#messageCacheMaxSize = Number.MAX_SAFE_INTEGER` (lib/kafkajs/_consumer.js:758-760) [checked], so `consume(size)` drains everything librdkafka has prefetched into JS in one call (src/workers.cc:863) [checked].
- Default `#maxBatchSize = 32` (lib/kafkajs/_consumer.js:208) [checked].
- A fetch happens only when no cached partition is available (lib/kafkajs/_consumer.js:1228-1248, 1137-1190) [checked].
- Per delivered message, `#createPayload` allocates the payload object, 3 nested objects, offset/timestamp strings, a header object, a `pause.bind(...)` and a `heartbeat` closure (lib/kafkajs/_consumer.js:902-929) [checked]. That is short-lived garbage, not footprint.

### Wrapper configs (defaults)

| Key | Default | Where | Memory effect |
|---|---|---|---|
| js.consumer.max.batch.size | 32 (-1 = unbounded) | lib/kafkajs/_consumer.js:208, 749-761 [checked] | -1 makes the cache size MAX_SAFE_INTEGER |
| js.consumer.max.cache.size.per.worker.ms | 1500 | lib/kafkajs/_consumer.js:232, 763-771 [checked] | cache holds 1.5 s of traffic x concurrency |
| kafkaJS.maxBytesPerPartition → max.partition.fetch.bytes | 1048576 | lib/kafkajs/_consumer.js:613-617 [checked] | overwritten by the next row |
| kafkaJS.maxBytes → fetch.message.max.bytes | 10485760 | lib/kafkajs/_consumer.js:627-631 [checked] | alias of max.partition.fetch.bytes (CONFIGURATION.md:145-146 [checked]), so 10 MiB per partition |
| dr_cb / dr_msg_cb (node-rdkafka API) | off / off | lib/producer.js:69-104 [checked] | dr_msg_cb adds a payload copy per DR |
| KafkaJS producer dr_cb | true | lib/kafkajs/_producer.js:309 [checked] | key copy per DR |
| setPollInBackground (KafkaJS producer) | true | lib/kafkajs/_producer.js:433 [checked] | DRs pushed to an unbounded native deque |
| ConsumerStream fetchSize / highWaterMark | 1 / fetchSize+2 | lib/kafka-consumer-stream.js:87-97 [checked] | small |
| js.key/value.(de)serializer.builder | none | CHANGELOG.md:11 [checked] | serdes, out of scope |

### Copies (per message)

| Path | Copies the wrapper adds | Evidence |
|---|---|---|
| produce Buffer value/key | 0. librdkafka copies | src/producer.cc:497-498, 241/311 [checked] |
| produce string key | Utf8String + std::string (2) | src/producer.cc:542-547 [checked] |
| produce string value (KafkaJS) | `Buffer.from(value)` | lib/kafkajs/_producer.js:950-951 [checked] |
| produce headers | vector<Header> + Headers::create (2) | src/producer.cc:594-628 [checked] |
| produce opaque | 1 Persistent (+ Promise and opaque object in KafkaJS) | src/producer.cc:565, lib/kafkajs/_producer.js:979-983 [checked] |
| DR | key malloc+copy, topic std::string, JS object, topic V8 string. Payload only with dr_msg_cb | src/callbacks.cc:379-428, 309-365 [checked] |
| consume | value, key and each header copied into new Buffers. Headers also via get_all vector. Topic V8 string | src/common.cc:741-800 [checked] |

### Prior art (confluentinc/confluent-kafka-javascript)

2 search calls. The CHANGELOG has 1 leak entry: v0.5.0 "unresolved raced Promises leaking in the consumer (#151)" (CHANGELOG.md:335) [checked]. Cache sizing items are v1.7.0 #393 (CHANGELOG.md:132-134) and v1.8.0 #418/#424 (CHANGELOG.md:117-123) [checked].

| # | Title | State | Date | Gist | Status |
|---|---|---|---|---|---|
| 272 | Memory Leak When Using opaque Parameter in produce | open | 2025-03-09 | any opaque with no dr_cb leaks | open (J4) [checked] |
| 549 | fix: skip opaque Persistent when no delivery callback (PR) | open | 2026-10-02 | fixes #272 by not creating the Persistent | open, not in 1.11.0 [checked] |
| 263 | Memory leak in consumer with consume(count, cb) | closed | 2025-02-24 → 2025-03-09 | reporter: the actual cause was #272 | dup of #272 [checked] |
| 284 | Consumer config recommendations for 1000+ consumers | open | 2025-04-08 | OOM on startup after KafkaJS migration. Maintainer suggests jemalloc / `MALLOC_TRIM_THRESHOLD_` | open, possibly J1 [checked; link inferred] |
| 369 | Disconnected consumers still take heap space | open | 2025-09-22 | per-consumer overhead even without assignment | open [checked] |
| 150 / 151 | Consumers leak memory / resolve raced promises (PR) | closed | 2024-11-07 → 2024-11-26 | idle consumers leaked unfulfilled promises | fixed in v0.5.0 [checked] |
| 35 | fix: memory leak in incremental assign (PR) | closed | 2024-04-11 → 2024-04-22 | wrong pointers destroyed on unassign | fixed (pre-1.0) [checked] |
| 273 | RangeError: Too many elements passed to Promise.all | open | 2025-03-13 | huge send arrays → per-message promises | open (J3) [checked] |
| 579 | Schema Registry package too big, startup memory | open | 2026-11-28 | serdes package size | out of scope [checked title] |

### Hypotheses (ranked)

**J1. The KafkaJS-compatible consumer's default maxBytes sets the per-partition fetch size to 10 MiB.**
- Path: `#kafkaJSToConsumerConfig` sets `max.partition.fetch.bytes = maxBytesPerPartition ?? 1048576`, then `fetch.message.max.bytes = maxBytes ?? 10485760` (lib/kafkajs/_consumer.js:613-631) [checked]. In librdkafka these two names are aliases (CONFIGURATION.md:145-146) [checked], so the later assignment wins [inferred from insertion order].
- Waste: per-partition fetch size is 10x librdkafka's default (1 MiB), and a user's explicit `maxBytesPerPartition` is silently ignored. MIGRATION.md says maxBytes means "Maximum number of bytes the broker responds with" (MIGRATION.md:226) [checked], which is `fetch.max.bytes`.
- Evidence: code + docs [checked]. #284 OOM after migration [checked; link inferred].
- Measure: consumer catching up a backlog on P = 1, 4, 16 partitions per broker with 1 KB messages. Compare RSS and `fetch.message.max.bytes` from `getConfig`/stats between defaults, `maxBytesPerPartition: 1048576`, and a patched mapping `maxBytes → fetch.max.bytes`. Check the stats JSON per-partition `fetchq_size` and `fetchq_cnt`.
- Fix: map `maxBytes` to `fetch.max.bytes`. One line.
- Reach: every KafkaJS-compat consumer on defaults. Scales with partitions per broker until `fetch.max.bytes` (50 MiB) or `queued.max.messages.kbytes` (64 MiB) caps it [inferred].

**J2. The KafkaJS consumer cache is sized by rate, not bytes, and every message is copied into its own Buffer.**
- Path: `#updateMaxMessageCacheSize` (lib/kafkajs/_consumer.js:1096-1120) → `consume(size)` → `ConsumeNum` holds all native messages, then `ToV8Object` copies each value, key and header with `Nan::Encode` (src/workers.cc:857-960, src/common.cc:741-800) [checked].
- Waste: the JS side holds up to 1.5 s x rate x concurrency messages as full JS copies while librdkafka keeps prefetching up to 64 MB. With `js.consumer.max.batch.size=-1` the JS copy of the whole prefetch queue arrives in one burst. During conversion the native and JS copies coexist for the batch [inferred]. Each message pays separate backing-store overhead [inferred].
- Evidence: code [checked]. #284 and #369 [checked].
- Measure: `process.memoryUsage()` (`arrayBuffers`, `external`, `heapUsed`) and `--heap-prof` while consuming at 10k/100k msg/s with 100 B and 10 KB payloads. Sweep `js.consumer.max.cache.size.per.worker.ms` (1500 → 200) and `js.consumer.max.batch.size` (32, 1024, -1).
- Fix: byte-bounded cache (sum of `message.size` capped, for example at `queued.max.messages.kbytes`/N). Lower default ms. Longer term, one shared backing store per ConsumeNum batch, with Buffers as slices, which cuts per-message ArrayBuffer overhead.
- Reach: every KafkaJS-compat consumer. Dominant for high-throughput consumers.

**J3. Every produced message pays for a promise, a Persistent and a key copy, and DRs queue without bound in native memory.**
- Path: `send()` per message creates a Promise, `{resolve, reject}` and a Persistent (lib/kafkajs/_producer.js:979-991, src/producer.cc:565) [checked]. The DR always copies the key (src/callbacks.cc:404-409) and allocates a topic `std::string` (src/callbacks.cc:389) [checked]. The DR deque flushes 100 per async tick (src/callbacks.cc:287-298) [checked]. Background polling pushes DRs from the librdkafka thread (lib/kafkajs/_producer.js:433) [checked].
- Waste: about 3-5 JS objects, 1 global handle and 1 key malloc per in-flight message. The key copy and key Buffer are never read by the KafkaJS DR handler (lib/kafkajs/_producer.js:388-411) [checked]. If the event loop is slow, the native deque grows without backpressure because librdkafka has already freed the message [inferred].
- Evidence: code [checked]. #273 (Promise.all limits with huge sends) [checked].
- Measure: `--heap-prof` plus `arrayBuffers` and `external` with 100k in-flight messages. RSS while the event loop is blocked 500 ms periodically under constant produce load. Count deque length with a debug build.
- Fix: copy the key only when the JS side wants it (a `dr_msg_cb`-like flag). Use a numeric opaque id and a JS-side `Map` (or per-`send` counter) instead of a Persistent per message. Bound the deque or flush all entries per tick.
- Reach: every KafkaJS-compat producer, and node-rdkafka producers with dr_cb.

**J4. Opaque without a delivery callback leaks a Persistent (known, open).**
- Path: src/producer.cc:561-566 creates the Persistent. src/callbacks.cc:445-449 returns before freeing it [checked].
- Waste: one global handle plus the referenced JS object per message, forever.
- Evidence: #272 open, PR #549 open [checked].
- Measure: produce 1M messages with an opaque object and no dr_cb, then check `heapUsed` after GC (`--expose-gc`).
- Fix: PR #549.
- Reach: node-rdkafka-API users who pass an opaque without dr_cb. Already reported, so it is useful as a positive control for the measurement harness.

---

## Cross-client notes

- All three keep librdkafka's `F_COPY` on produce. None uses zero-copy produce (rust #54 open since 2017 [checked]). This is the common floor and is not ranked, since the user buffer's lifetime is otherwise unbounded.
- Go and JS copy every consumed payload into the managed heap. Rust does not, but it pins native memory instead (R3).
- Partition-count scaling at the wrapper layer: only Rust's split queues (R1) and the JS fetch alias (J1, per partition up to the fetch caps). The Go wrapper and the JS cache scale with messages, not partitions.
