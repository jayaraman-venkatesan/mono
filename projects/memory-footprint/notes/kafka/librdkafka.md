# librdkafka memory reconnaissance (v2.16.0, c6c9973)

Goal: rank testable hypotheses for cutting librdkafka's memory footprint, each provable by measurement. librdkafka sits under the .NET, Python, Go, Rust and Confluent JS clients. Nothing here was built, run or measured. All paths are relative to `src/` in the librdkafka checkout at c6c9973 unless they say otherwise. Labels: [checked] means I read the line or page. [inferred] means I reasoned it from code nearby or did arithmetic on struct layouts.

## Memory model

### Produce path

1. **One malloc per message.** `rd_kafka_msg_new00` makes one `rd_malloc(sizeof(rd_kafka_msg_t) + (F_COPY ? len : 0) + keylen)` (rdkafka_msg.c:156-169) [checked]. With `RD_KAFKA_MSG_F_COPY` the payload is memcpy'd right after the struct (rdkafka_msg.c:160-163, 187-191) [checked]. With `F_FREE` or no flag, only the pointer is stored (rdkafka_msg.c:193-196), and `F_FREE` frees it in `rd_kafka_msg_destroy` (rdkafka_msg.c:132-133) [checked]. **The key is always copied inline, whatever the flags** (rdkafka_msg.c:165, 198-202) [checked].
2. **sizeof(rd_kafka_msg_t) is about 176 B on LP64.** It is a 72 B `rd_kafka_message_t` (rdkafka.h:1509-1531), a 16 B TAILQ link, flags, tstype, timestamp, headers pointer, status, broker_id, and a union whose producer arm is 56 B (rdkafka_msg.h:90-173) [checked fields; size inferred]. Add 8-16 B of allocator chunk header [inferred].
3. **Headers.** `producev` with `RD_KAFKA_VTYPE_HEADER` calls `rd_kafka_headers_new(8)` per message (rdkafka_msg.c:618). That is one malloc for the list and one for an 8-slot pointer array (rdkafka_header.c:44-45), plus one malloc per header from `rd_kafka_header_add` (rdkafka_msg.c:624) [checked call sites; per-header malloc inferred]. The msgset writer always **copies** header names and values into the request buffer (rdkafka_msgset_writer.c:583-588) [checked].
4. **The curr_msgs accounting counts payload bytes only.** `rd_kafka_msg_new0` calls `rd_kafka_curr_msgs_add(rk, 1, len, ...)` with `len` = payload only (rdkafka_msg.c:252-258) [checked]. The check is `cnt+1 > max_cnt || size+len > max_size` across the whole client (rdkafka_int.h:978-1012) [checked]. The key, headers, the ~176 B struct, request-buffer copies and compression buffers are **not counted**. The accounting is released only in `rd_kafka_msg_destroy` (rdkafka_msg.c:118-124) [checked].
5. **Partition queues.** Each partition gets one toppar, with `rktp_msgq` and `rktp_xmit_msgq` inline plus two heap queues (`rktp_fetchq`, `rktp_ops`) (rdkafka_partition.c:225-263) [checked]. The producer limit is global, not per partition (CONFIGURATION.md:164-165) [checked].
6. **Batching.** `msetw_msgcntmax = min(queue_len, batch.num.messages)` (rdkafka_msgset_writer.c:512-513) [checked]. While writing, the writer stops at `min(message.max.bytes, batch.size)` (rdkafka_msgset_writer.c:819-821, 864-868) [checked]. The writer builds **one ProduceRequest per partition** (rdkafka_request.c:5078-5097) [checked]. Unsent requests per broker are capped by `queue.buffering.backpressure.threshold` (default 1) (rdkafka_broker.c:4200-4210, 4267-4273) [checked]. In-flight requests are capped by `max.in.flight` (default 1,000,000) (rdkafka_broker.c:2853; rdkafka_conf.c:460-462) [checked].
7. **Request buffer preallocation.** `rd_kafka_msgset_writer_alloc_buf` computes `bufsize = hdr + min(queued_bytes, message.copy.max.bytes * msgcntmax) + 36 B * msgcntmax`, capped at **message.max.bytes, not batch.size** (rdkafka_msgset_writer.c:338-357) [checked]. 36 B is `RD_KAFKAP_MESSAGE_V2_MAX_OVERHEAD` (rdkafka_proto.h:529-537) [checked; sum inferred]. It also preallocates `msgcntmax/2 + 11` segment headers of 72 B each (rdkafka_msgset_writer.c:363-366; rdkafka_buf.c:153-156; rdbuf.c:351-371; rd_segment_t at rdbuf.h:64-79) [checked; 72 B inferred]. The segment array sits outside the message.max.bytes cap. At msgcntmax=10000 it is about 360 KB [inferred].
8. **Copy versus reference.** A payload of at most `message.copy.max.bytes` (default 65535) that still fits in the remaining buffer is **copied** into the request buffer. A larger payload is pushed **by reference** (rdkafka_msgset_writer.c:548-563) [checked].
9. **Compression buffers.** Every codec allocates a fresh output buffer per batch, sized to the codec's worst-case bound:
   - gzip: `deflateBound` (rdkafka_msgset_writer.c:976-977) [checked]
   - snappy: `snappy_max_compressed_length` (rdkafka_msgset_writer.c:1065-1066) [checked]
   - lz4: `LZ4F_compressBound + 1000` (rdkafka_lz4.c:359-368) [checked]
   - zstd: `ZSTD_compressBound`, plus a **new ZSTD_CStream per batch** (rdkafka_zstd.c:134-145) [checked]

   zstd records the pledged content size only when zstd is statically linked (rdkafka_zstd.c:153-161) [checked]. The compressed buffer is pushed onto the request (rdkafka_msgset_writer.c:1221). The writer then rewinds with `rd_buf_write_seek`, which frees only the **trailing** segments and keeps the first (preallocated) segment (rdbuf.c:696-727) [checked]. So the uncompressed copy region of the preallocation **stays allocated** next to the compressed buffer until the request is destroyed [inferred from rd_buf_init carving segments out of one `rbuf_extra` block, rdbuf.c:351-371].
10. **When memory is freed.** When the ProduceResponse is handled, `rd_kafka_dr_msgq0` moves the messages into an `RD_KAFKA_OP_DR` op on `rk_rep` (rdkafka_broker.c:3148-3164) [checked]. They are destroyed only when the application **serves the delivery report** with poll (rdkafka.c:5982-5987). Without a DR callback, or with `delivery.report.only.error` and success, they are purged right away (rdkafka_broker.c:3166-3171) [checked]. The request buffer, which holds the copies and the compressed buffer, is freed after the response [inferred]. Producer memory is therefore held **after the ack and until poll**, and stays counted against the queue limit until then.

### Consume path

1. **Fetch sizing.** The request-level MaxBytes is `fetch.max.bytes` (rdkafka_fetcher.c:3432-3434). The per-partition MaxBytes is `rktp_fetch_msg_max_bytes`, which starts at `fetch.message.max.bytes` (rdkafka_fetcher.c:3533-3534; rdkafka_partition.c:241-242) [checked]. When the user has not set it, `fetch.max.bytes` is auto-clamped to `max(min(fetch.max.bytes, queued.max.messages.kbytes*1024), message.max.bytes)` (rdkafka_conf.c:4547-4557) [checked]. With defaults that gives min(50 MiB, 64 MiB) = 50 MiB [inferred]. `receive.message.max.bytes` is auto-set to fetch.max.bytes + 512 (rdkafka_conf.c:4562-4572; CONFIGURATION.md:12) [checked]. Each broker has at most one fetch outstanding (CONFIGURATION.md:13) [checked].
2. **Response buffer.** `rd_kafka_transport_framed_recv` reads the 4-byte length, rejects anything above receive.message.max.bytes, then `rd_buf_write_ensure_contig(frame_len)`. The **whole response is one contiguous allocation** (rdkafka_transport.c:477-524) [checked].
3. **Zero copy and pinning.** Each record becomes its own op (`rd_kafka_op_new_fetch_msg`, rdkafka_msgset_reader.c:991-996) [checked]. The op takes a ref on the shared rkbuf (`rd_kafka_buf_keep`, rdkafka_op.c:996-997). The payload, key and raw headers **point into the response buffer** (rdkafka_op.c:1005; rdkafka_msgset_reader.c:1004-1005) [checked]. **One retained message pins the whole uncompressed fetch response**, up to fetch.max.bytes+512 [inferred from the refcount]. For a compressed batch, the ops point into a shadow buffer around the decompressed output, so a retained message pins the decompressed batch instead (rdkafka_msgset_reader.c:448-513) [checked].
4. **Per-message op overhead.** Ops are sized per type through `op2size` (rdkafka_op.c:231-232, 328-334) [checked]. A FETCH op is the op header (rdkafka_op.h:316-353) plus `{rkbuf*, rd_kafka_msg_t, evidx}` (rdkafka_op.h:356-360) [checked]. That comes to **about 300 B per queued message** [inferred]. `rko_len` is set to the payload length only (rdkafka_op.c:1007) [checked]. The queue byte limit therefore ignores op structs, keys, headers and record framing.
5. **Decompression output.**
   - gzip runs two passes to get the exact size (rdgz.c:40-98) [checked].
   - snappy allocates the exact uncompressed length (rdkafka_msgset_reader.c:368) [checked].
   - lz4 uses the frame contentSize when present. Otherwise it allocates **4x the input** and grows by 3/4 (rdkafka_lz4.c:224-231, 272-290) [checked].
   - zstd uses the frame content size when present. Otherwise it allocates **2x the input** and grows by `+2x` (x3) per retry, freeing and re-mallocing each time (rdkafka_zstd.c:45-51, 63-95) [checked].
   - **No codec shrinks the buffer to the real size** before wrapping it in the shadow buf [checked: zstd 82-85, lz4 ~307-308].
6. **The prefetch check applies to the queue the partition queue forwards to.** `rd_kafka_toppar_fetch_decide` stops fetching when `q_len(rktp_fetchq) >= queued.min.messages` or `q_size(rktp_fetchq) >= queued.max.messages.kbytes*1000` (rdkafka_fetcher.c:3762-3777; rdkafka.c:2766-2767) [checked]. Note the factor is 1000, not 1024. `rd_kafka_q_len` and `rd_kafka_q_size` follow forwarding (rdkafka_queue.h:638-667) [checked]. In the high-level consumer, assignment forwards every fetchq to `rk->rk_consumer.q` (rdkafka_assignment.c:624-627; rdkafka_partition.c:2383-2386) [checked]. **So the check is per consumer queue for subscribe() and assign(), and per partition for the legacy consume_start API or for partition queues the app forwards itself** (CONFIGURATION.md:142) [checked]. While the queue is over the limit, a partition backs off `fetch.queue.backoff.ms` (default 1000) [checked CONFIGURATION.md:144].

**Worst-case consumer memory** [inferred from the lines above]:

```
High-level consumer (all wrappers' default):
  M ≈ Qb + Σ_b R_b + D + n·O
  Qb  = queued.max.messages.kbytes·1000 payload bytes (64 MB default), plus framing, keys
        and headers inside the pinned buffers
  R_b = min(fetch.max.bytes_eff, N_b · fetch.message.max.bytes) + first-batch overshoot,
        for each broker b that leads assigned partitions. One fetch in flight per broker,
        sent whenever the shared queue is just under the limit.
  D   = decompressed batch buffers, up to 3x (zstd) or 4x (lz4) the real size when the
        frame lacks a content size
  n   ≤ queued.min.messages (100000) + every record in the last B responses
  O   ≈ 300 B per message (op struct)
Legacy or per-partition queues:
  M ≈ N · (Qb + fetch.message.max.bytes) + n·O, which is linear in partitions N
```

**Answer.** In the high-level consumer, worst-case memory does **not** scale linearly with partition count. It grows with partitions per broker until each response hits fetch.max.bytes (about 50 partitions at 1 MiB each with defaults), then scales with the **broker count B**: roughly 64 MB + B·50 MB + op overhead. With per-partition queues it scales linearly with N. CONFIGURATION.md:142 says the limit "may be overshot by fetch.message.max.bytes". The code allows an overshoot of up to B·fetch.max.bytes [inferred].

**Measurement trap.** The `fetchq_size` statistic is reported per partition using `rd_kafka_q_size(rktp_fetchq)` (rdkafka.c:1668-1669, 1728-1729) [checked]. That call follows forwarding, so every partition reports the **shared** queue size. Summing the stat over N partitions overcounts N times [inferred]. This likely explains part or all of issue #5140 (9 partitions showing more than 512 MB is about 57 MB each, which is under 64 MB). Measure RSS and heap, not summed stats.

### Holders that scale with partitions N or brokers B

- **Per broker: one thread** (rdkafka_broker.c:5522), plus the main thread (rdkafka.c:3003) and an optional background thread (rdkafka_background.c:196) [checked]. `pthread_create` gets NULL attrs, so the stack size is the platform default (tinycthread.c:590-610) [checked]. That is virtual memory, and only touched pages count toward RSS [inferred]. Logical and bootstrap brokers also get threads [inferred].
- **Per broker: HDR histograms.** Each broker initialises up to 14 `rd_avg` histograms (rdkafka_broker.c:5385-5440) [checked]. The 6 telemetry ones are enabled by `enable.metrics.push`, which **defaults to true** (CONFIGURATION.md:182) [checked]. The producer's 2 `produce_latency` histograms are **always** enabled (`rd_true`, rdkafka_broker.c:5423-5428) [checked]. Size per histogram is `(buckets+1)*128*8 B` (rdhdrhistogram.c:95-135) [checked]. That gives 11.3 KB (max 100k), 13.3 KB (500k) and 17.4 KB (5M) [inferred]. Default producer or consumer: about **108 KB per broker**. Stats on: +53 KB per broker [inferred].
- **Socket buffers** are kernel memory set only when configured (rdkafka_transport.c:1070-1092) [checked]. The rcvbuf size read back is also used as the recvmsg iov budget (rdkafka_transport.c:558-569, 266-269) [checked].
- **Metadata cache:** one tmpabuf allocation per topic, holding the public and internal partition arrays plus the rack strings, which are **copied per partition** (rdkafka_metadata_cache.c:264-330) [checked]. Replica arrays are not copied [inferred]. Size is O(P), with racks duplicated per partition.
- **Per toppar:** `rd_calloc(sizeof(rd_kafka_toppar_t))`. The struct spans rdkafka_partition.h:138-493, which suggests KB-scale [inferred]. Add two heap `rd_kafka_q_t` (mutex+cond) (rdkafka_partition.c:225, 262-263; rdkafka_queue.h:54-104) [checked]. The producer creates toppars for every partition of every topic it touches [inferred].
- **Statistics JSON:** the buffer starts at 10 KB and doubles with realloc (rdkafka.c:1531-1540, 1880-1886) [checked]. One block per toppar (rdkafka.c:2081-2085) [checked] makes it O(P + B). It is enqueued at high priority on `rk_rep` and held until the app polls (rdkafka.c:2187-2191) [checked]. .NET then converts it to a managed string [inferred].

## Bounding configs

Defaults come from CONFIGURATION.md and rdkafka_conf.c at c6c9973 [checked for every row]. Scope: G = global, P = producer, C = consumer.

| Config | Scope | Default | Unit | rdkafka_conf.c | Bound type |
|---|---|---|---|---|---|
| queue.buffering.max.messages | P | 100000 | messages | 1639-1641 | bounded per client (count) |
| queue.buffering.max.kbytes | P | 1048576 (1 GiB) | KiB of payload only | 1646-1648 | bounded per client, **excludes struct/key/hdr/copies** |
| queue.buffering.max.ms / linger.ms | P | 5 | ms | 1652-1662 | indirect (batch accumulation) |
| batch.num.messages | P | 10000 | messages | 1713-1716 | bounds batch; sizes prealloc (seg array) |
| batch.size | P | 1000000 | bytes | 1719-1722 | bounds batch write, **not** prealloc |
| message.max.bytes | G | 1000000 | bytes | 436-437 | caps request prealloc; floor for fetch.max.bytes |
| message.copy.max.bytes | G | 65535 | bytes | 444-445 | copy-vs-reference threshold (a second copy) |
| queue.buffering.backpressure.threshold | P | 1 | requests | 1687 | bounds unsent requests per broker |
| max.in.flight.requests.per.connection | G | 1000000 (5 max with idempotence) | requests | 460-462, 4600-4615 | effectively unbounded in-flight; scales with partitions per broker |
| compression.codec / compression.type | P | none | - | 1699, 1711 | adds a bound-sized buffer per in-flight batch |
| compression.level | topic | -1 | - | 1868 | zstd/gzip context size [inferred] |
| delivery.report.only.error | P | false | bool | 1729-1731 | true lets acked msgs be freed without waiting for poll |
| sticky.partitioning.linger.ms | P | 10 | ms | 1736 | indirect |
| fetch.max.bytes | C | 52428800 (auto-clamped) | bytes | 1489-1491, 4547-4557 | bounded per broker request; ×B total |
| fetch.message.max.bytes / max.partition.fetch.bytes | C | 1048576 | bytes | 1478-1488 | per partition per request; **scales with partitions per broker** up to fetch.max.bytes |
| receive.message.max.bytes | G | 100000000 (auto fetch.max.bytes+512) | bytes | 450-452, 4562-4572 | bounds one response buffer; zstd decompress cap |
| queued.min.messages | C | 100000 | messages | 1444-1446 | per forwarded queue (HL) / per partition (legacy) |
| queued.max.messages.kbytes | C | 65536 | KiB (×1000 in code) | 1450-1452; rdkafka.c:2766 | per HL queue, **per partition** for legacy; overshoot B·fetch.max.bytes |
| fetch.queue.backoff.ms | C | 1000 | ms | 1467-1469 | indirect |
| fetch.wait.max.ms | C | 500 | ms | 1462-1464 | indirect |
| fetch.min.bytes | C | 1 | bytes | 1504-1506 | indirect |
| socket.send.buffer.bytes / socket.receive.buffer.bytes | G | 0 (OS default) | bytes | 588-593 | kernel, per broker connection |
| statistics.interval.ms | G | 0 (off) | ms | 677-679 | when on: JSON O(P+B), +4 histograms per broker |
| enable.metrics.push | G | true | bool | 1767-1770 | +6 histograms per broker (~80 KB) |
| topic.metadata.refresh.interval.ms | G | 300000 | ms | 502-504 | metadata churn |
| metadata.max.age.ms | G | 900000 | ms | 513-514 | cache lifetime, O(P) |
| topic.metadata.refresh.sparse | G | true | bool | 528 | limits metadata to used topics |
| connections.max.idle.ms | G | 0 | ms | 636 | idle connections/buffers kept |

Unbounded or partition-scaling summary:
- Unbounded by config: producer overhead outside payload (struct, key, headers, request copy, compression buffers), consumer op overhead n·O, decompression over-allocation.
- Scales with partitions: per-toppar structs, metadata cache, stats JSON, legacy-consumer prefetch, and produce in-flight requests (one per partition per broker).

## Copies

| Path | Copy | Where | Lifetime | Accounted? |
|---|---|---|---|---|
| P: app → rkm | payload memcpy (F_COPY); key always | rdkafka_msg.c:160-202 [checked] | until DR served | payload yes, key no |
| P: rkm → request | payload memcpy if ≤ 65535 B and room | rdkafka_msgset_writer.c:555-560 [checked] | until ProduceResponse | no |
| P: headers → request | always copied | rdkafka_msgset_writer.c:583-588 [checked] | until response | no |
| P: request → compressed | new bound-sized buffer; uncompressed prealloc segment kept | msgset_writer.c:1150-1236; rdbuf.c:696-727 [checked] | until response | no |
| C: socket → response buffer | one contiguous frame alloc | rdkafka_transport.c:524 [checked] | until last referencing op destroyed | no |
| C: response → message | **zero copy**, pointers into rkbuf | rdkafka_op.c:996-1007 [checked] | n/a | payload len only |
| C: compressed → decompressed | 1 malloc (gzip exact; zstd/lz4 maybe 2-9× oversize) | msgset_reader.c:269-450; rdkafka_zstd.c:45-95; rdkafka_lz4.c:224-290 [checked] | pinned by any message of that batch | no |
| C: headers parse | shadow rkbuf + rd_buf + headers list + per-header malloc | rdkafka_msg.c:1462-1489 [checked] | until message destroyed | no |
| Wrappers (.NET/Python/Go/JS) | copy C message into managed bytes, then destroy | not in this repo [inferred] | - | - |

The wrapper rows are [inferred] and need a check in each wrapper lane: .NET, Python and Go are expected to produce with `RD_KAFKA_MSG_F_COPY` and to copy consumed payloads out before `rd_kafka_message_destroy`. rust-rdkafka's `BorrowedMessage` holds the C message, so it pins response buffers while the app keeps it [inferred].

So with F_COPY and messages under 64 KB, uncompressed, an in-flight batch holds the payload **twice**. With compression it holds it twice plus the compressed bound.

## Prior art

GitHub searches against confluentinc/librdkafka on 2026-12-01, 9 search API calls. Fixed-in versions come from CHANGELOG.md at c6c9973 [checked] when listed.

| # | Title | State | Date | Gist | Status |
|---|---|---|---|---|---|
| [5140](https://github.com/confluentinc/librdkafka/issues/5140) | High-level consumer fetch queue size grows over configured limit | open | 2025-07-10 | Summed per-partition `fetchq_size` grows with N while paused. Likely the stats artifact above, since each partition reports the shared queue. | open, unexplained [checked] |
| [5141](https://github.com/confluentinc/librdkafka/issues/5141) | Feature request: configure max memory per consumer/producer | open | 2025-07-10 | No single memory cap exists. | open [checked] |
| [5218](https://github.com/confluentinc/librdkafka/issues/5218) | Consumer pause/resume leaks memory | open | 2025-10-15 | Pod memory grows with adaptive pause/resume under a constant backlog. | open [checked] |
| [4358](https://github.com/confluentinc/librdkafka/issues/4358) | Memory leak on rd_gz_decompress | open | 2023-07-18 | Slow steady growth consuming gzip. | open [checked] |
| [5677](https://github.com/confluentinc/librdkafka/pull/5677) | consumer: don't enqueue outdated messages on a stopped partition's fetch queue | open PR | 2026-11-16 | Stale fetch responses after unassign are concatenated onto the fetchq and held. | open (fixes #5676) [checked] |
| [5672](https://github.com/confluentinc/librdkafka/pull/5672) | Bound decompressed MessageSets by receive.message.max.bytes | open PR | 2026-11-13 | Only zstd is capped today; gzip, lz4 and snappy are not. | open [checked] |
| [5697](https://github.com/confluentinc/librdkafka/pull/5697) | msg: skip header parsing for an empty header block | open PR | 2026-11-28 | Avoids a shadow rkbuf and segment alloc per message with zero headers. | open [checked] |
| [5666](https://github.com/confluentinc/librdkafka/pull/5666) / [5584](https://github.com/confluentinc/librdkafka/pull/5584) | gzip one-pass decompress | open / closed unmerged | 2026-11 / 2026-09 | CPU, not memory; a growable one-pass buffer would change the allocation pattern. | open [checked] |
| [3950](https://github.com/confluentinc/librdkafka/pull/3950) | Do not allocate more memory than configured | closed unmerged | 2022-08-23 | The zstd x3 growth can allocate 600 MB for a 200 MB batch. | unfixed: growth formula still present (rdkafka_zstd.c:95) [checked] |
| [3935](https://github.com/confluentinc/librdkafka/pull/3935) | do not cap buffer size on zstd decompress | closed unmerged | 2022-08-02 | Java-produced zstd with no content size broke the cap. | n/a [checked] |
| [3689](https://github.com/confluentinc/librdkafka/issues/3689) | Newer zstd supports setPledgedSrcSize | open | 2022-01-24 | A Go consumer OOMs on frames with no content size. Use the stable API to always pledge. | open; still static-only (rdkafka_zstd.c:153-161) [checked] |
| [2185](https://github.com/confluentinc/librdkafka/pull/2185) | less aggressive lz4 estimated uncompressed size | merged 2019-01-15 | 2019-01-11 | Lowered the lz4 guess to 4x. The Java producer omits contentSize. | fixed, 4x still wasteful [checked] |
| [4137](https://github.com/confluentinc/librdkafka/issues/4137) | Incorrect documentation of queued.max.messages.kbytes | closed | 2023-01-06 | The maintainer confirmed the limit is global for a consumer group and per partition otherwise. | closed 2024-02-07 [checked] |
| [4275](https://github.com/confluentinc/librdkafka/pull/4275) | Add fetch.queue.backoff.ms | closed (landed via another PR) | 2023-05-09 | Backs off early to cut prefetch memory needs. | in v2.2.0 (CHANGELOG.md:1319-1325) [checked] |
| CHANGELOG v1.5.0 | queued.max.messages.kbytes default 1 GB → 64 MB | - | - | Cut default prefetch memory. | v1.5.0 (CHANGELOG.md:2510-2513) [checked] |
| [2990] (CHANGELOG) | Memory for batches with control messages not freed (batch consume) | fixed | - | Leak in the batch consume API. | v1.5.0 (CHANGELOG.md:2568-2569) [checked] |
| [4429] (CHANGELOG) | Partition structure leaked on stale leader epoch | fixed | - | Leak on leader changes. | v2.3.0 (CHANGELOG.md:1199-1200) [checked] |
| [3930](https://github.com/confluentinc/librdkafka/issues/3930) | Memory leak in rd_kafka_cert_new | closed | 2022 | SSL CA load leak. | v2.0.0 (CHANGELOG.md:1590) [checked] |
| CHANGELOG v2.0.0 | OIDC HTTP request leak | fixed | - | Small leak per OIDC token request. | v2.0.0 (CHANGELOG.md:1592-1593) [checked] |
| [4921](https://github.com/confluentinc/librdkafka/issues/4921) | Memory +4-5 GB after offset reset with rd_kafka_commit | closed | 2024-12-03 | Commit-path growth after mass replay. | closed 2025-02-18, resolution not read [checked title] |
| [3343](https://github.com/confluentinc/librdkafka/issues/3343) | Memory usage of librdkafka | closed | 2021-04-11 | High baseline per client with 3 brokers and 4-5 threads. | closed 2022-04-08 [checked] |
| [825](https://github.com/confluentinc/librdkafka/issues/825) | On-demand broker threads | open | 2016-10-07 | Threads per broker cost memory; sparse connections done, on-demand threads not. | open [checked] |
| [2147](https://github.com/confluentinc/librdkafka/issues/2147) | Producer memory allocation | closed | 2018-12-12 | RSS climbs toward the full buffer and is never returned (allocator behaviour). | closed 2019 [checked] |
| [1914](https://github.com/confluentinc/librdkafka/issues/1914) / [1994](https://github.com/confluentinc/librdkafka/issues/1994) / [2076](https://github.com/confluentinc/librdkafka/issues/2076) | Slow consumer memory rising/peaks | closed | 2018 | Prefetch overshoot with slow consumers (pre-64 MB default). | closed [checked titles] |
| [1382](https://github.com/confluentinc/librdkafka/issues/1382) | Memory cost of individual messages | closed | 2017-08-18 | Question about whether a destroyed message frees everything; relates to pinning. | closed [checked] |
| [5602](https://github.com/confluentinc/librdkafka/pull/5602) / [5580](https://github.com/confluentinc/librdkafka/pull/5580) | Bound share-consumer error op fan-out; bound telemetry and Produce response arrays | open / closed | 2026-09 / 2026-08 | Broker-controlled allocation bounds (security). | [checked titles] |

Known and fixed: the leaks in the CHANGELOG rows, and the default prefetch cut. Open: #5140, #5218, #4358, #3689, #825, plus the decompression bounds in #5672. Nobody has filed the producer double copy, the prealloc ignoring batch.size, or the op-overhead accounting (none found in these searches).

## Hypotheses

Ranked by expected bytes saved for a typical .NET/Orleans workload (many small messages, several brokers, often compressed), times reach. Every wrapper inherits each item because all five call this C code. Before trusting any number, compare heap (heaptrack/massif) and RSS separately. glibc serves allocations above about 128 KB from mmap, and untouched mmap pages are not resident, so preallocation waste can show in heap numbers but not in RSS, and the gap changes with allocator (glibc versus jemalloc).

### L1. Producer holds small payloads twice (three times with compression), outside the queue limit

- **Path:** `rd_kafka_msg_new00` F_COPY → `rd_kafka_msgset_writer_write_msg_payload` copy → compress.
- **Suspected waste:** for payloads of 64 KB or less, the payload sits in the rkm (accounted) and again in the ProduceRequest buffer (unaccounted) until the response arrives. With compression, the uncompressed preallocation stays and a bound-sized output buffer is added. The rkm must live until the DR anyway, so the request copy is redundant memory.
- **Evidence:** rdkafka_msg.c:160-191; rdkafka_msgset_writer.c:345-350, 555-560, 1203-1222; rdbuf.c:696-727 [checked].
- **Measure:** produce 1 KB messages at a fixed rate to 3 brokers and N partitions (10, 100, 1000), compression none/lz4/zstd. Run A/B with `message.copy.max.bytes=65535` versus `0` (a config-only probe of the fix). Metrics: heaptrack peak heap and bytes allocated per message, RSS high-water mark, throughput (to price the iovec cost).
- **Likely fix:** reference payloads the rkm already owns (F_COPY or F_FREE) instead of copying them, but coalesce tiny ones to cap the iov count. Size the preallocation for headers only when references are used. With compression, compress from the references into the output buffer and drop the copy region.
- **Reach:** .NET, Python, Go, Rust, JS.

### L2. ProduceRequest preallocation ignores batch.size and over-reserves segments

- **Path:** `rd_kafka_msgset_writer_alloc_buf`.
- **Suspected waste:** bufsize is capped at message.max.bytes (1 MB), not batch.size. It adds 36 B × msgcntmax, and preallocates (msgcntmax/2+11) × 72 B segment headers outside the cap. With a backlog and `batch.size=16384`, each request reserves about 1.36 MB to send 16 KB. That is per in-flight request, so it scales with partitions per broker and `max.in.flight`.
- **Evidence:** rdkafka_msgset_writer.c:338-366 against 819-821; rdbuf.c:351-371 [checked]. Arithmetic [inferred].
- **Measure:** backlog of 10k+ queued messages per partition, batch.size 16 KB versus 1 MB, N = 1/100/1000. Metrics: heaptrack histogram of `rd_buf_init` allocation sizes, bytes allocated versus bytes written per request, peak heap and RSS (glibc and jemalloc).
- **Likely fix:** cap bufsize at `min(message.max.bytes, batch.size)`. Derive msgcntmax for preallocation from the messages that fit in batch.size.
- **Reach:** all five.

### L3. Consumer per-message op overhead and pinning are invisible to queued.max.messages.kbytes

- **Path:** `rd_kafka_op_new_fetch_msg`, `rd_kafka_toppar_fetch_decide`.
- **Suspected waste:** each record costs about 300 B of op that `rko_len` (payload only) ignores. One 50 MB response of 100 B records creates about 500k ops, roughly 150 MB beyond payload, after the decision to fetch was made against a 64 MB payload limit. Partly consumed responses stay pinned in full.
- **Evidence:** rdkafka_op.c:985-1007; rdkafka_op.h:316-360; rdkafka_fetcher.c:3762-3777; rdkafka_transport.c:524 [checked]. Sizes [inferred].
- **Measure:** consume 100 B versus 10 KB records with a stalled poll loop. Compare peak heap against the payload in the queue. Count allocations per message with heaptrack.
- **Likely fix:** account `sizeof(op) + key + headers + framing` in rko_len. Optionally slab-allocate FETCH ops per response.
- **Reach:** all five; every wrapper uses the high-level consumer queue.

### L4. Prefetch overshoot is about B × fetch.max.bytes, not fetch.message.max.bytes

- **Path:** `rd_kafka_toppar_fetch_decide` → fetch request MaxBytes.
- **Suspected waste:** the shared-queue check only gates the next request. Each broker sends a full fetch.max.bytes (50 MB) request once the queue dips under the limit. Peak ≈ 64 MB + B·50 MB.
- **Evidence:** rdkafka_fetcher.c:3432-3434, 3533-3534, 3762-3777; rdkafka_conf.c:4547-4557; CONFIGURATION.md:13, 142 [checked]. Formula [inferred].
- **Measure:** a slow consumer of B = 3/6/12 brokers with ≥50 partitions per broker. Plot peak RSS against B, and confirm it is flat in N at fixed B.
- **Likely fix:** budget-aware fetch sizing, request MaxBytes = max(one batch, (limit − queued) / active brokers). This is a small change in the fetch request builder.
- **Reach:** all five.

### L5. Decompression buffers over-allocated 2-9× for frames with no content size, and pinned

- **Path:** `rd_kafka_zstd_decompress`, `rd_kafka_lz4_decompress`.
- **Suspected waste:** zstd guesses 2× input and grows ×3. lz4 guesses 4× input. Neither shrinks, and the buffer lives until the last message of the batch is destroyed. Java producers (streaming zstd, lz4 without contentSize per #2185) and librdkafka built against dynamic zstd omit the size.
- **Evidence:** rdkafka_zstd.c:45-95, 154-161; rdkafka_lz4.c:224-290; rdkafka_msgset_reader.c:448 [checked]. #3950, #3689 [checked].
- **Measure:** consume Java-produced zstd and lz4 topics (compression ratio 2-10×). Compare heaptrack bytes allocated in the decompressors against decompressed bytes, and count `zbuf_grow` in stats.
- **Likely fix:** realloc-shrink to outlen, or use streaming decompression into a growable buffer. In the producer, always pledge the source size with `ZSTD_CCtx_setPledgedSrcSize`.
- **Reach:** all five.

### L6. Per-broker telemetry histograms are always allocated

- **Path:** `rd_kafka_broker_add` histogram init.
- **Suspected waste:** about 108 KB per broker by default from `enable.metrics.push=true` and the unconditional produce_latency pair, about 160 KB with stats on. It multiplies across every client per silo and every broker, including bootstrap and logical brokers.
- **Evidence:** rdkafka_broker.c:5385-5440; rdhdrhistogram.c:95-135; CONFIGURATION.md:182 [checked]. Sizes [inferred].
- **Measure:** massif of an idle producer and consumer against B, with enable.metrics.push true versus false. Note that calloc'd pages may not be resident until touched, so report heap and RSS separately.
- **Likely fix:** allocate lazily on the first push subscription. Honour the flag for produce_latency.
- **Reach:** all five. Low per instance, but fixed cost times instance count.

### L7. Delivery-report retention pins acked messages until poll (default dr on)

- **Path:** `rd_kafka_dr_msgq0` → `rk_rep` → app poll.
- **Suspected waste:** acked messages (struct + key + copied payload) stay allocated and keep blocking `queue.buffering.max.*` until the wrapper's poll serves them. In Python and Go this depends on how often the app polls. The .NET poll thread usually drains fast [inferred].
- **Evidence:** rdkafka_broker.c:3148-3171; rdkafka_msg.c:118-124 [checked].
- **Measure:** RSS and `msg_cnt` against poll interval (1 ms, 100 ms, 1 s), with and without `delivery.report.only.error=true`.
- **Likely fix:** free the payload on ack and keep only the DR metadata. That is an API-contract question, because `rkmessage->payload` is exposed in the DR.
- **Reach:** all five, with Python the most exposed.

### L8. Consumer header parsing allocates a shadow buffer per message

- **Path:** `rd_kafka_msg_headers_parse`.
- **Suspected waste:** for each message with headers: a calloc of `rd_kafka_buf_t`, an rd_buf extra block, the headers list and one malloc per header. This churn drives fragmentation in the steady state.
- **Evidence:** rdkafka_msg.c:1462-1489; rdkafka_buf.c:199-207 [checked]. PR #5697 covers only the empty-header case.
- **Measure:** allocations per consumed message with 0/1/5 headers (heaptrack). .NET parses headers by default [inferred].
- **Likely fix:** parse headers straight from the slice without a shadow rkbuf, or keep a per-thread scratch reader.
- **Reach:** all five.
