# Pure-language Kafka clients: memory reconnaissance

Goal: rank testable hypotheses for reducing the memory footprint of widely used Kafka clients, each provable with a measurement. Nothing here was built, run or measured. This lane covers franz-go, segmentio/kafka-go and KafkaJS.

Sources (blobless clones of each project at the commit named):

- franz-go v1.22.3, commit 78bf4a9 (2026-11-08). Paths are relative to `pkg/kgo/` unless noted.
- kafka-go v0.4.51, commit 2e0b396 (2026-04-23). Paths are relative to the repo root.
- KafkaJS v2.2.4, commit c084728 (2023-02-27). Paths are relative to `src/`.

Labels: [checked] means I read that line or page. [inferred] means I derived it from code I read, from arithmetic, or from general Go or Node behavior. The struct sizes below are 64-bit layout arithmetic and count as [inferred].

Reach signals, all [checked] on 2026-12-01 through the gh API and the npm API: franz-go has 3,169 stars, kafka-go 8,644 stars and KafkaJS 3,994 stars. KafkaJS had 5,033,160 npm downloads in the week of 2026-11-24 to 2026-11-30.

---

## 1. franz-go (pkg/kgo)

### Memory model

**Produce path**

- Buffering. Records are counted against `MaxBufferedRecords` (default 50,000) and `MaxBufferedBytes` (default unlimited) before they enter a per-partition `recBuf`. Defaults are at config.go:687 and config.go:1347-1366. The blocking check is at producer.go:640-743, and the counters drop at producer.go:899-900. [checked]
- The 50K default was raised from 10K in v1.22.1 (CHANGELOG.md:149-152). [checked]
- Bytes counted. `userSize` counts only key, value and header bytes (record_and_fetch.go:200-206). It leaves out the ~160 B `Record`, the 32 B `promisedRec` (ctx interface, promise func and `*Record`, sink.go:1974-1978) and the batch's slice growth. [checked; sizes inferred]
- Per-partition buffers. A `recBuf` holds `batches []*recBatch` (sink.go:1644). Each `recBatch` holds `records []promisedRec` (sink.go:2034-2035). The user's `Record` and its Key/Value slices are kept by reference until the batch is acknowledged. [checked]
- Batch limits. A batch is capped by `ProducerBatchMaxBytes` (default 1,000,012, config.go:686), with 10 ms linger (config.go:691). The `batchPromises` ring is capped at max(maxBufferedRecords, 8192) (producer.go:223). That cap was added in v1.21.0 by #1228 (CHANGELOG.md:980-983). [checked]
- Batch encoding. Each request is appended into a buffer from `bufPool`, a `sync.Pool` of `[]byte` that starts at 1 KiB (broker.go:765-775). The append is `AppendRequest(cxn.cl.bufPool.get()[:0], ...)` (broker.go:1553), and the buffer goes back to the pool after the write (broker.go:1565). [checked]
- Nothing presizes that buffer, so a pool miss regrows it by doubling up to the request size. The maintainer confirmed this in #1590 (link in Prior art). [checked]
- Compression. Records are first appended uncompressed into the request buffer (sink.go:3116-3118). They are then compressed into a second pooled `bytes.Buffer` from `byteBuffers` (compression.go:20, sink.go:3124-3129), and the compressed bytes are copied back over the uncompressed ones (sink.go:3130-3135). [checked]
- So the request buffer must grow to the uncompressed batch size even though only compressed bytes reach the wire. [inferred from those lines]
- Codec pooling. gzip, lz4 and zstd writers are in per-compressor `sync.Pool`s (compression.go:143-145 and 193-225). Snappy uses s2 into the presized dst (compression.go:289-292). [checked]
- `StreamingCompression` (opt-in, v1.22.0) keeps compressed blobs per merged batch in `byteBuffers` buffers (sink.go:2044-2061 and 2768-2770). [checked]
- Copies from the user's []byte to the wire. Uncompressed takes 1 copy: the value into the request buffer, plus up to log2(size/1 KiB) regrowth copies on a pool miss. Compressed takes 3: the value into the request buffer, through the codec into `byteBuffers`, then a copy back into the request buffer. The request buffer goes to the socket directly (broker.go:1563). [inferred from the lines above]

**Consume path**

- Fetch sizing. `FetchMaxBytes` defaults to 50 MiB and `FetchMaxPartitionBytes` to 1 MiB (config.go:701-702). `MaxConcurrentFetches` is -1, meaning one per broker (config.go:707). `BrokerMaxReadBytes` is 100 MiB (config.go:670) and `MaxDecompressBatchBytes` is 1 GiB (config.go:672). [checked]
- The docs say the client "will buffer up to <brokers * max bytes>" (config.go:1603-1604). They also say consuming cannot be bounded in bytes "because of decompression" (config.go:1355-1358). [checked]
- Buffered responses. Each broker `source` "aims to have *one* buffered fetch at all times. As soon as the fetch is taken, a source issues another fetch" (source.go:26-30). The fetch is stored in `s.buffered` and the semaphore is reset (source.go:1205-1213). [checked]
- While the user still holds the records it just polled, the next response for that broker can arrive. So up to 2 responses' worth per broker can be live. [inferred]
- Response buffer. Each response body is `buf := make([]byte, size)` (broker.go:1700), a fresh allocation per response with no pool. [checked]
- `FetchResponse.RecordBatches` is `b.Span(l)`, a sub-slice of that buffer (kmsg/codec.go:131-148, kbin/primitives.go:657-666). [checked]
- Record Value. `readRawRecordsDirect` sets `r.Key`/`r.Value` from `b.VarintBytes()`, which is a `Span` sub-slice of the batch bytes (source.go:2117-2133, kbin/primitives.go:832-838). [checked]
- For an uncompressed batch, Key and Value point into the whole fetch response buffer. For a compressed batch, they point into that batch's decompressed buffer (source.go:1929-1933). [checked]
- Records live in a per-batch slab `rrecords []Record` (source.go:2016-2025), and `fp.Records` holds pointers into it. So one retained `*Record` keeps the slab, numRecords x ~160 B, plus the backing buffer (up to the whole response). [checked code; size inferred]
- The maintainer confirms in #1237 that keeping even one record keeps the shared slice. [checked]
- Header keys are copied as strings, and each header slice is allocated per record (source.go:2120-2125). [checked]
- Decompression. gzip and lz4 stream into a pooled `bytes.Buffer` and then `slices.Clone` the result (compression.go:580-587). That is one exact allocation plus a memcpy, and the pooled buffer keeps the largest size it has seen. [checked]
- Snappy allocates exactly `DecodedLen` (compression.go:602-614). [checked]
- zstd calls `DecodeAll(src, dst)` with `dst == nil` unless the user set a pool (compression.go:541-546 and 620-628). Decoders are pooled with `WithDecoderLowmem(true)`, concurrency 1 and a max-memory bound (compression.go:461-473). [checked]
- For frames without a content-size header, `DecodeAll` grows its output by ~1.25x steps, about 3.4-4.0 MiB allocated per 1 MiB batch (#1561). [checked on the issue page; not measured here]
- Opt-in pools. `PoolDecompressBytes` and `PoolRecords` with `Record.Recycle` exist (pools.go:42-92 and 130-190), but the default is no pool. [checked]

**Worst-case consumer memory** [inferred from source.go:26-30, broker.go:1700, config.go:701-707 and 1603-1604; KIP-74 lets a broker exceed max bytes for the first batch]

Let A = min(B, MCF) be the number of brokers allowed to fetch at once. Let P_b be the partitions led by broker b. Let x_b be the decompression expansion: 0 for uncompressed data, since values alias the response, and (ratio - 1) for compressed data.

    R_b  = max( min(FetchMaxBytes, P_b * FetchMaxPartitionBytes), largest_batch_b )
    M_c ~= sum over A brokers of  k * R_b * (1 + x_b)  +  N_records * (160 + 8) B
    k = 1 if the app drops polled records before the next poll, up to 2 if it holds them while the next fetch lands

- With defaults, memory grows linearly with partitions per broker until P_b >= 50 (50 x 1 MiB = 50 MiB). After that each broker is capped at 50 MiB on the wire, and memory grows with broker count.
- With compression the bound is not in bytes at all, since x_b is data-dependent and each batch may grow to 1 GiB.
- Pinning makes the retained footprint R_b per retained record, not the record's own size.

### Bounding configs

| Config | Default | Unit | Scope | Bound |
|---|---|---|---|---|
| MaxBufferedRecords | 50,000 (config.go:687) | records | client, all partitions | bounded in count, unbounded in bytes [checked] |
| MaxBufferedBytes | unlimited (config.go:1364-1366) | key+value+header bytes | client | unbounded by default [checked] |
| ProducerBatchMaxBytes | 1,000,012 (config.go:686) | bytes per batch | per topic, cached per partition | bounded per batch; total = MaxBufferedRecords x size [checked] |
| ProducerLinger | 10 ms (config.go:691) | time | per partition | n/a |
| MaxProduceRequestsInflightPerBroker | 1 (config.go:684) | requests | per broker | scales with brokers [checked] |
| BrokerMaxWriteBytes / BrokerMaxReadBytes | 100 MiB each (config.go:668-670) | bytes per request or response | per connection | bounded per request [checked] |
| FetchMaxBytes | 50 MiB (config.go:701) | wire bytes per fetch | per broker request | scales with brokers [checked] |
| FetchMaxPartitionBytes | 1 MiB (config.go:702) | wire bytes | per partition in a fetch | scales with partitions up to FetchMaxBytes [checked] |
| MaxConcurrentFetches | -1, one per broker (config.go:707, 1640-1666) | fetches in flight or buffered | client | unbounded by default, so scales with brokers [checked] |
| MaxDecompressBatchBytes | 1 GiB (config.go:672, 1005) | decompressed bytes | per batch | bounded per batch only [checked] |
| WithPools | none (config.go:1058) | n/a | client | opt-in reuse [checked] |

### Copies

- Produce, uncompressed: user value to request buffer (1 copy), then socket. Produce, compressed: user value to request buffer, to codec output, back to request buffer (3 copies). Plus regrowth copies on a pool miss. [inferred from sink.go:3116-3135 and broker.go:1553]
- Consume, uncompressed: socket to `bufio` (at most 4 KiB double-copied, broker.go:1701-1703) to response buffer. The Value is a zero-copy sub-slice. [checked]
- Consume, compressed: socket to response buffer to codec output. Snappy and zstd write the output directly. gzip and lz4 write into a pooled buffer and then clone. The Value is a sub-slice of that output. [checked]

### Prior art

Searched with 2 gh searches using OR terms, plus a CHANGELOG grep. Status: K = known, F = fixed, O = open.

| # | Title | State | Date | Gist | Fixed in | Status |
|---|---|---|---|---|---|---|
| [1590](https://github.com/twmb/franz-go/pull/1590) | keep each broker's request buffer instead of regrowing it from the pool | open PR | 2026-11-23 | A sync.Pool miss regrows the produce buffer by doubling. Maintainer agrees the miss is real and proposes growing once to the request size. | n/a | O [checked] |
| [1561](https://github.com/twmb/franz-go/issues/1561) | zstd batches without a frame content size still allocate 3-4x their decoded size | closed | 2026-11-17 | `DecodeAll` with nil dst regrows. Maintainer prefers a fix in klauspost/compress or user pools. | not fixed in kgo at v1.22.3 | K, O in effect [checked] |
| [1601](https://github.com/twmb/franz-go/issues/1601) | Make bounded batch decompression usable within kfake | open | 2026-11-26 | kfake decompresses through the unbounded `DefaultDecompressor` | n/a | O [checked] |
| [1418](https://github.com/twmb/franz-go/pull/1418) | eliminate per-call closure and heap allocation in Decompress | merged | 2026-09-10 | Single allocation for zstd frames that have a content size | v1.21.7 per #1561 and CHANGELOG.md:443 | F [checked] |
| [1461](https://github.com/twmb/franz-go/pull/1461) | add MaxDecompressedBatchBytes | merged | 2026-09-17 | Bounds each batch's decompression | v1.22.0 (CHANGELOG.md:234) | F [checked] |
| [1376](https://github.com/twmb/franz-go/pull/1376) | reduce allocations in the fetch-decode and produce-encode paths | merged | 2026-07-27 | Allocation trims | about v1.22.0 | F [inferred version] |
| [1366](https://github.com/twmb/franz-go/pull/1366) | add StreamingCompression | merged | 2026-07-07 | Batches bounded by compressed bytes; docs warn consumers inflate more | v1.22.0 (CHANGELOG.md:167) | F (feature) [checked] |
| [1237](https://github.com/twmb/franz-go/issues/1237) | High consumer memory usage on backpressure | closed | 2026-01 | 150 KB records; 87% of heap in `readConn` buffers. Maintainer says max bytes is wire-only and one kept record pins the slice. | by design | K [checked] |
| [1228](https://github.com/twmb/franz-go/pull/1228) / [1194](https://github.com/twmb/franz-go/issues/1194) | add backpressure to batchPromises ring | merged | 2026-02-02 | Ring could grow without bound and OOM | v1.21.0 (CHANGELOG.md:980-983) | F [checked] |
| [904](https://github.com/twmb/franz-go/pull/904) | user-driven compressor and decompressor; inject memory pools | merged | 2025-02-07 | Adds the Pool* interfaces | v1.19.0 (CHANGELOG.md:1487-1493) | F [checked] |
| [858](https://github.com/twmb/franz-go/issues/858) | Memory usage pattern and potential leak | closed | 2024-11-13 | Heap in decompress; the cause was the app retaining records | n/a | K [checked] |
| [813](https://github.com/twmb/franz-go/issues/813) | Potential memory leak in kgo/broker.go | closed | 2024-08-27 | `readConn` buffers kept alive by the app's own references | n/a | K [checked] |
| [701](https://github.com/twmb/franz-go/issues/701) | FetchMaxPartitionBytes increase causes high memory | closed | 2024-03-29 | 231 MB to 1.91 GB at 10 MB per partition. Maintainer: tune the knobs. | won't fix | K [checked] |
| [757](https://github.com/twmb/franz-go/issues/757) | limit PollRecords buffered fetches by size | closed | 2024-06-06 | Resolved with MaxConcurrentFetches + FetchMaxBytes | n/a | K [checked] |
| [823](https://github.com/twmb/franz-go/issues/823) (+PRs 824, 825, 827) | high allocations in recordToRecord | closed | 2024-09-19 | Led to the Record slab and opt-in pooling | v1.19.0 (CHANGELOG.md:1644-1646) | F [checked] |
| [623](https://github.com/twmb/franz-go/issues/623) | lz4 decompression allocations via ReadAll | closed | 2023-11-23 | Buffer reuse for gzip and lz4 | v1.15.3 (CHANGELOG.md:2018) | F [checked] |
| [860](https://github.com/twmb/franz-go/pull/860) | Add bucketed pool for decompression | closed PR | 2024-11-15 | Not merged | n/a | K [checked] |
| [70](https://github.com/twmb/franz-go/issues/70) | options to limit max memory usage | closed | 2021-08-25 | Led to AllowedConcurrentFetches, now MaxConcurrentFetches | v0.6.4 (CHANGELOG.md:4660) | F [checked] |

The CHANGELOG also records that MaxBufferedRecords went from unlimited to 10K in v1.2.0 (CHANGELOG.md:3691) and from 10K to 50K in v1.22.1 (CHANGELOG.md:149-152). [checked]

### Hypotheses (ranked)

**F1. Produce request buffer regrows from 1 KiB on a pool miss, and sized for uncompressed bytes**

- Path: broker.go:1553 (`AppendRequest` into `bufPool.get()`), broker.go:765-775, sink.go:3116-3135.
- Suspected waste. A sync.Pool miss is per-P and the pool is cleared by GC, so each large produce request regrows by doubling. That allocates about 2x the request bytes and copies about 1x. With compression on, the buffer must also hold the uncompressed records before they are compressed, so a 1 MiB batch that compresses to 100 KiB still grows the buffer to ~1 MiB+.
- Evidence: the code [checked] and the maintainer's comment in #1590 [checked].
- How to measure. pprof `alloc_space` per produced MiB, filtered to `AppendRequest` and `appendTo`, at 1, 4 and 16 MiB request sizes with forced GCs. Compare RSS and inuse at steady state. Run snappy and zstd against none.
- Likely fix. Presize to the known `wireLength` (sink.go:2240), as the maintainer proposed. Better still, compress each batch into its own pooled buffer before appending, so the request buffer only ever holds compressed bytes.
- Reach: every franz-go producer. The maintainer is engaged, but PR #1590 is in flight, so coordinate rather than duplicate.

**F2. zstd frames without a content size allocate 3-4x the decoded size**

- Path: compression.go:620-628 (`DecodeAll(src, nil)`).
- Suspected waste. kafka-go's codec, Java's streaming writer and Go encoders that write more than one block all emit frames without a content size (#1561). The output grows in ~1.25x steps.
- Evidence: the #1561 reproducer reports 3.4-4.0 MiB allocated per 1 MiB batch [checked page; not measured here].
- How to measure. A benchmark that decompresses through `DefaultDecompressor` with `testing.AllocsPerRun`. Record `alloc_space` per decoded byte, with and without a content-size header, across compression ratios.
- Likely fix. Upstream in klauspost/compress, grow `DecodeAll` geometrically from the block headers (benefits every Go zstd user). In kgo, pass a dst sized from compressed length x a per-partition EWMA ratio, and clone only when it overshoots.
- Reach: every Go zstd consumer. The maintainer prefers the upstream fix.

**F3. Default producer buffer is bounded in records, not bytes**

- Path: config.go:687 and config.go:1364-1366.
- Suspected waste. 50,000 x record size is the only default bound. At 100 KiB records that is about 4.8 GiB before any backpressure, plus ~200 B of per-record overhead that `userSize` does not count (record_and_fetch.go:200-206). The 5x raise in v1.22.1 makes this bigger.
- Evidence: config and CHANGELOG [checked].
- How to measure. Produce to a stalled or throttled broker (toxiproxy). Record peak heap `inuse_space` and RSS against record size (1 KiB, 10 KiB, 100 KiB) and partition count N.
- Likely fix. Default `MaxBufferedBytes` to something like 64-256 MiB, which Java's `buffer.memory` is 32 MiB for comparison. Also count the struct overhead in `userSize`.
- Reach: every producer. This is a behavior change, so expect pushback, since the maintainer just raised the record default on purpose.

**F4. One retained record pins a whole fetch response**

- Path: broker.go:1700, source.go:2117-2133, source.go:2016-2025.
- Suspected waste. Retained bytes per kept record equal R_b (up to 50 MiB uncompressed) plus the batch's Record slab. Apps that keep a few records (dedupe caches, async handoff) hold whole responses. #1237, #858 and #813 all trace to this.
- How to measure. Consume N records, keep 1 per fetch, and track `inuse_space` and RSS over time against the bytes actually retained. Run uncompressed and compressed.
- Likely fix. An opt-in `Record.Detach()` or a copy-below-threshold option. Or decode uncompressed batches into a per-batch copy when only a few records survive (read_committed aborts).
- Reach: high, but the maintainer considers it by design, so this is a docs or helper change.

**F5. gzip and lz4 decompression double-copies and pins the pool's largest buffer**

- Path: compression.go:580-587.
- Suspected waste. A memcpy of every decompressed byte. The pooled buffer keeps the largest batch seen, up to 1 GiB, per P until two GCs pass.
- How to measure: `alloc_space` is unchanged (1x clone), so compare CPU and inuse after a burst of large batches.
- Likely fix: presize from the gzip ISIZE trailer and decode straight into an exact buffer.
- Reach: gzip and lz4 consumers only. Lower priority.

---

## 2. segmentio/kafka-go

### Memory model

**Produce path (Writer)**

- Buffering. Each topic-partition gets a `partitionWriter` with its own goroutine and a `batchQueue` (writer.go:1001-1009). The queue is a slice with `append` and no cap (writer.go:924-945). [checked]
- A new `writeBatch` spawns a goroutine and a `time.NewTimer` (writer.go:1066-1070 and 1212-1219). [checked]
- `BatchSize` defaults to 100 messages, `BatchBytes` to 1,048,576 and `BatchTimeout` to 1 s (writer.go:811-830). [checked]
- Async. With `Async=true`, `WriteMessages` returns as soon as messages are batched (writer.go:666-669). Nothing bounds queued batches, so memory grows without limit when the producer outruns the broker (#819, #980). [checked]
- Sync mode waits on each batch's `done` (writer.go:671-683), so it is bounded only by caller concurrency. [checked]
- Batch slice. `writeBatch.add` does `b.msgs = make([]Message, 0, maxSize)` on the first add (writer.go:1221-1236). Every batch preallocates `BatchSize` `Message` structs, ~152 B each, whatever the eventual fill. [checked code; size inferred from message.go:8-31]
- Batch encoding. `Writer.produce` hands `batch.msgs` to `Client.Produce` (writer.go:727-742). The protocol layer encodes into a `pageBuffer` of 64 KiB pages from `sync.Pool` (protocol/buffer.go:79-107 and 404). [checked]
- Compression. The codec writer wraps that page buffer, so compressed bytes go straight into pooled pages (protocol/record_v2.go:210-214 and 278-280). [checked]
- Codec pooling. gzip, snappy and lz4 readers and writers are in `sync.Pool` (compress/gzip/gzip.go:11-23, compress/snappy/snappy.go:31-32, compress/lz4/lz4.go:11-12). [checked]
- zstd encoders live in a per-codec `sync.Pool` with the default window, concurrency 1 and `WithZeroFrames` (compress/zstd/zstd.go:19 and 98-117). Decoders live in a package `sync.Pool` with `WithDecoderConcurrency(1)` only, with no lowmem and no max memory (compress/zstd/zstd.go:29-41 and 57). [checked]
- klauspost/compress is pinned at v1.15.9 (go.mod:6). [checked]
- Copies from the user's []byte to the wire: 1. The `Message` struct is copied by value, but Key and Value alias the user's memory. The value is encoded, through the compressor if one is set, into pooled pages, then written to the conn. [inferred from record_v2.go:223-270 and buffer.go]

**Consume path (Reader)**

- Fetch sizing. `MaxBytes` is 1e6, `MinBytes` 1, `MaxWait` 10 s and `QueueCapacity` 100 (reader.go:647-681). [checked]
- Goroutines and connections. `Reader.start` launches one goroutine per assigned partition (reader.go:1181-1222). Each dials its own leader connection (reader.go:1442-1448) with default 4 KiB `bufio` reader and writer (conn.go:175-176). [checked]
- All partitions feed one `msgs` channel of capacity `QueueCapacity` (reader.go:703). [checked]
- Streaming. `reader.read` streams one fetch per partition through `batch.ReadMessage` (reader.go:1490-1544). The response is not buffered whole. Uncompressed messages are read from the `bufio` stream. [checked]
- Record Value. A fresh copy: `readNewBytes` does `make([]byte, n)` plus `io.ReadFull` per key and value (read.go:144-166). No pinning. [checked]
- Decompression. A compressed v2 batch is fully decompressed into a pooled `bytes.Buffer` (`acquireBuffer`, message_reader.go:90) after `Grow(4 * batchRemain)`, a "x4 as a guess" (message_reader.go:271-282). The buffer goes back to the pool at `batch.Close` (batch.go:88). The pool starts at 64 KiB (buffer.go:8-27). [checked]
- That means two copies per compressed value (codec into the buffer, then `readNewBytes`). The pool keeps the largest grown buffer. [inferred]
- Buffered fetches: one in-progress fetch per partition goroutine, plus one message blocked in `sendMessage` per goroutine (reader.go:1551-1556), plus QueueCapacity messages. [checked]

**Worst-case consumer memory** [inferred from reader.go:1181-1222, 1442-1448, conn.go:175-176, message_reader.go:271-282 and reader.go:703]

    M_c ~= P * ( 8 KiB bufio + conn/goroutine overhead + D_p + S_msg )  +  QueueCapacity * S_msg
    D_p  = 0 if uncompressed, else max(4 * compressed_batch_p, decompressed_batch_p), with compressed_batch_p up to MaxBytes (1e6)

- Memory scales with partition count P, not broker count, because each partition is its own connection and fetch.
- With defaults and compression, D_p can reach about 4 MB per partition, so 1,000 partitions is about 4 GB worst case.

### Bounding configs

| Config | Default | Unit | Scope | Bound |
|---|---|---|---|---|
| Writer.BatchSize | 100 (writer.go:811-816) | messages | per partition batch | bounded per batch; also preallocated capacity [checked] |
| Writer.BatchBytes | 1,048,576 (writer.go:818-823) | bytes (msg.totalSize) | per partition batch | bounded per batch [checked] |
| Writer.BatchTimeout | 1 s (writer.go:825-830) | time | per batch | n/a |
| Writer.Async | false (writer.go:153-159) | bool | writer | when true, the queue is unbounded and scales with partitions times backlog [checked] |
| batchQueue length | none (writer.go:924-945) | batches | per partition | unbounded [checked] |
| Reader.MaxBytes | 1e6 (reader.go:647-649) | bytes | per partition fetch | scales with partitions [checked] |
| Reader.MinBytes | 1 (reader.go:651-653) | bytes | per fetch | n/a |
| Reader.QueueCapacity | 100 (reader.go:679-681) | messages | reader, shared | bounded in count, not bytes [checked] |
| Reader goroutines and conns | 1 per partition (reader.go:1195, 1448) | goroutine + TCP conn | per partition | scales with partitions [checked] |
| zstd encoder window | klauspost default 8 MiB (#1463) | bytes | per pooled encoder | grows with GC-driven rebuilds [checked page] |

### Copies

- Produce: user value to compressor or page buffer (1 copy) to socket. Efficient. [inferred]
- Consume uncompressed: socket to bufio to fresh `make([]byte)` (1 alloc + copy per value). [checked read.go:144-166]
- Consume compressed: socket to codec to pooled decompressed buffer to fresh `make([]byte)` (2 copies, 1 alloc per value). [checked message_reader.go:271-282 and read.go:155]

### Prior art

Searched with 2 gh searches using OR terms.

| # | Title | State | Date | Gist | Fixed in | Status |
|---|---|---|---|---|---|---|
| [1463](https://github.com/segmentio/kafka-go/issues/1463) | compress/zstd: pooled encoders lost to GC; each rebuilt encoder allocates a 16 MiB history buffer | open | 2026-11-17 | About 19.5 MB per rebuild; 3.6% of all bytes allocated in one service. A comment shows decoders do the same (~6.5-8.9 MB per batch after GC). | n/a | O [checked] |
| [1193](https://github.com/segmentio/kafka-go/pull/1193) | do not initialize message slice in writer with max capacity | open PR | 2023-09-08 | Claims 30 GiB/min down to 100 MB/min allocation | n/a | O [checked] |
| [1117](https://github.com/segmentio/kafka-go/pull/1117) | Remove the BatchQueue type (adds MaxBufferedBatches) | open PR | 2023-04-17 | Backpressure for producers to stop unbounded growth | n/a | O [checked] |
| [819](https://github.com/segmentio/kafka-go/issues/819) / [827](https://github.com/segmentio/kafka-go/pull/827) | partitionWriter has unlimited batch queue size / limit batch queue | closed; PR closed unmerged | 2022-01 to 2022-02 | Maintainer: use Async=false for guarantees | not fixed | K [checked] |
| [980](https://github.com/segmentio/kafka-go/issues/980) | memory leak while using async writer | closed | 2022-09 | Same unbounded queue | not fixed | K [checked] |
| [1250](https://github.com/segmentio/kafka-go/pull/1250) / [1249](https://github.com/segmentio/kafka-go/pull/1249) | zstd windowsize | open / closed PR | 2023-12-12 | Configurable zstd window for memory | n/a | O [checked titles] |
| [922](https://github.com/segmentio/kafka-go/issues/922) | Writer with zstd, probably memory leak | closed | 2022-05-27 | 990 MB in `zstd.encoderOptions.encoder` | n/a | K [checked] |
| [909](https://github.com/segmentio/kafka-go/issues/909) / [920](https://github.com/segmentio/kafka-go/pull/920) / [1063](https://github.com/segmentio/kafka-go/pull/1063) | batch.Read allocates / reuse decompressed buffer / buffer pool | merged | 2022-05, 2023-02 | Decompressed buffer pooled per batch | v0.4.32-era (#920), 2023 (#1063) [inferred version] | F [checked] |
| [924](https://github.com/segmentio/kafka-go/issues/924) | batch.Read memory leaks due to zstd decompression | closed | 2022-06 | OOM at 150 MB even after #920 | n/a | K [checked] |
| [1029](https://github.com/segmentio/kafka-go/issues/1029) | readNewBytes consumes a lot of memory | closed | 2022-11 | 1.6 of 1.91 GB in `readNewBytes` | n/a | K [checked] |
| [1104](https://github.com/segmentio/kafka-go/pull/1104) / [1235](https://github.com/segmentio/kafka-go/pull/1235) | configurable Key/Value allocation functions | closed unmerged | 2023-03, 2023-11 | User allocators for `readNewBytes` | not merged | K [checked] |
| [841](https://github.com/segmentio/kafka-go/issues/841) | reuse buffer in Reader.ReadMessage | closed | 2022-02 | Maintainer points to Client.Fetch | n/a | K [checked] |
| [635](https://github.com/segmentio/kafka-go/issues/635) | memory increase v0.3.5 to v0.4.12 | open | 2021-04-15 | Writer per probe; unresolved | n/a | O [checked] |
| [1038](https://github.com/segmentio/kafka-go/issues/1038) | WriteMessages memory leak | open | 2022-11-21 | Goroutines left after Close, tied to the transport | n/a | O [checked] |
| [1439](https://github.com/segmentio/kafka-go/issues/1439) / [1441](https://github.com/segmentio/kafka-go/pull/1441) / [1449](https://github.com/segmentio/kafka-go/pull/1449) | Malformed response can OOM in decodeArray | open; PRs closed or open | 2026-07 | Allocation from an untrusted length | n/a | O [checked titles] |
| [547](https://github.com/segmentio/kafka-go/pull/547) | 0.4: reduce memory footprint | merged | 2020-10-25 | Historical | 0.4.x | F [checked title] |

### Hypotheses (ranked)

**S1. writeBatch preallocates BatchSize Message structs per batch**

- Path: writer.go:1221-1236.
- Suspected waste. `make([]Message, 0, maxSize)` on every new batch. With a large BatchSize (users raise it for throughput), BatchBytes or BatchTimeout close most batches early. Each batch then allocates BatchSize x ~152 B. At BatchSize 10,000 that is about 1.5 MB per batch per partition per flush.
- Evidence: the code [checked] and PR #1193's report of 30 GiB/min down to 100 MB/min [checked; not reproduced].
- How to measure. A benchmark of Writer against a local broker or kfake-style fake transport with P = 1, 100, 1000 partitions and BatchSize = 100 or 10,000. Record pprof `alloc_space` and `inuse_space` per message, GC count, and RSS.
- Likely fix. Start with a small capacity, such as min(maxSize, 16), and let append grow it, or size from BatchBytes / avg message size. A one-line change.
- Reach: high (8.6K stars). An open PR exists but has stalled since 2023, so measurements could unblock it.

**S2. zstd encoders and decoders are rebuilt after every GC**

- Path: compress/zstd/zstd.go:19, 29-41, 57 and 98-141; protocol/record_v2.go:213 and 279.
- Suspected waste. sync.Pool drops idle encoders across two GCs. Each rebuild allocates a 16 MiB history (8 MiB window x 2) plus ~1.25 MiB of tables. Decoders have no lowmem and no window cap.
- Evidence: #1463 [checked page], #922 [checked].
- How to measure: `alloc_space` per zstd batch at GOGC 100 and 50, with 0, 1 and 2 `runtime.GC()` calls between batches, plus RSS of a producer at a steady rate.
- Likely fix. A bounded free list (buffered channel) instead of sync.Pool. Use `WithWindowSize` sized to BatchBytes, since a batch never needs an 8 MiB window at 1 MiB batches, and `WithLowerEncoderMem`. For decoders, use `WithDecoderLowmem` and `WithDecoderMaxWindow`.
- Reach: zstd users. The issue is open and recent.

**S3. Async Writer has no byte or batch bound**

- Path: writer.go:666-669 and 924-945.
- Suspected waste. The batch queue grows without limit when production outpaces the broker.
- How to measure. Async writer to a throttled broker (toxiproxy bandwidth cap). Record `inuse_space` of `writeBatch`/`Message` and RSS over time, plus the time to OOM under a fixed cgroup limit.
- Likely fix. `MaxBufferedBatches` or bytes with blocking or a returned error. PR #1117 implements this.
- Reach: high. Maintainers previously declined (#827), so expect resistance, but measurements strengthen #1117.

**S4. Reader cost is linear in partitions**

- Path: reader.go:1181-1222 and 1442-1448, message_reader.go:271-282, read.go:144-166.
- Suspected waste. One goroutine, one TCP connection, 8 KiB of bufio and a pooled decompressed buffer grown to 4x the compressed batch, per partition. Plus a fresh allocation per Key and Value, and a double copy for compressed data.
- How to measure. A GroupID Reader over P = 10, 100, 1000 partitions. Record RSS, `inuse_space`, goroutine count and `alloc_space` per message, compressed against uncompressed.
- Likely fix. Size the decompressed buffer from the real output instead of 4x. Offer an opt-in Key/Value allocator (the closed #1104). Longer term, broker-multiplexed fetching like the existing `Client.Fetch`.
- Reach: high. Structural, so a larger change and harder to merge.

---

## 3. KafkaJS

Short paths in this section expand under `src/` as follows. `encoder.js` and `decoder.js` live under `protocol/`. `record/v0/*` lives under `protocol/recordBatch/record/v0/`. `recordBatch/v0/*` lives under `protocol/recordBatch/v0/`. `produce/v3/*` and `fetch/v4/*` live under `protocol/requests/`. `gzip.js` lives under `protocol/message/compression/`. `connection.js` lives under `network/`, and `sendMessages.js` under `producer/`.

Maintenance status: unmaintained. The last release was v2.2.4 on 2023-02-27, the last master commit was 2024-05-16 (55b0b41) and the last push was 2024-08-02. The "Looking for maintainers" call (#1603, open since 2023-08-08) is still answered only by volunteers as of 2026-11-14, and #1753 "KafkaJS status" (2025-05-21) has 23 comments and no maintainer reply. [checked: https://github.com/tulios/kafkajs/issues/1603, https://github.com/tulios/kafkajs/issues/1753, gh api]

### Memory model

**Produce path**

- No accumulator. Each `send()` encodes and writes its own request. `sendMessages` groups the caller's messages per partition and broker and issues one Produce per broker (producer/sendMessages.js:18-134). [checked]
- A `send()` holds the caller's messages array for the whole call, including retries, since the retrier re-runs `createProducerRequests`, which re-encodes (sendMessages.js:127-134). [checked]
- Batch encoding. Every record gets its own `Encoder` (record/v0/index.js:40-47). Each `Encoder` starts as `Buffer.alloc(nextPowerOfTwo(511))`, which is 512 B and zero-filled (encoder.js:67-70). [checked]
- `Encoder` grows by allocating a new power-of-two buffer and copying (encoder.js:82-89). `.buffer` returns a `slice` view over the power-of-two backing store (encoder.js:91-93). [checked]
- The encode then copies the payload through the nested encoders: the per-record encoder, `batchBody` `writeArray` (recordBatch/v0/index.js:58-63), the `batch` `writeEncoder` (index.js:72-76), and `writeBytes(batch.buffer)` (index.js:78). [checked]
- Then the partition, topic and request encoders (produce/v3/request.js:50, 74, 115-118). Then the request header and size frame (protocol/request.js:4-12). [checked]
- Compression. Only gzip is built in. It uses `zlib.gzip`/`zlib.unzip` promisified, with no options (protocol/message/compression/gzip.js:4-22). [checked]
- Snappy, LZ4 and ZSTD throw unless the user plugs in a codec (protocol/message/compression/index.js:13-24). Compression runs on a separate `recordsEncoder` whose buffer is passed whole (recordBatch/v0/index.js:81-88). No codec pooling; zlib allocates per call. [checked]
- Copies from the user's Buffer to the wire: about 9 full-payload copies without compression (record encoder, batchBody, batch, outer batch, partition, topic, request body, header payload, size frame). Each copy may also pay power-of-two regrowth copies. [inferred from the lines above]
- The final socket buffer is a view over a power-of-two allocation, up to 2x the request. [inferred from encoder.js:82-93 and request.js:12]
- Write path. `socket.write` ignores its return value, so there is no `drain` backpressure (network/connection.js:405-410). `maxInFlightRequests` defaults to `null`, unlimited (connection.js:69; requestQueue/index.js:267-271). [checked]
- With acks=0, `send()` resolves without a response (connection.js:420-422, sendMessages.js:114), so pending writes pile up in Node's socket buffer (#1278). [checked]

**Consume path**

- Fetch sizing. `maxBytesPerPartition` is 1 MiB, `minBytes` 1, `maxBytes` 10 MiB and `maxWaitTimeInMs` 5000 (consumer/index.js:57-60). `partitionsConsumedConcurrently` is 1 (consumer/index.js:194). [checked]
- The fetch request carries `maxBytes` per request and `maxBytesPerPartition` per partition (consumer/consumerGroup.js:483-500). [checked]
- How many responses buffer. One fetcher per broker node, all running concurrently (consumer/fetchManager.js:50-61 and 74). Each fetcher awaits `fetch(nodeId)`, then `workerQueue.push(...)`, which resolves only when every batch has been processed (consumer/fetcher.js:53-66, consumer/workerQueue.js:22-35). [checked]
- So at most one decoded fetch response per broker is live, plus whatever the app keeps. `partitionsConsumedConcurrently` only adds workers over the same batches (fetchManager.js:26-27). [checked]
- Response buffer. Socket chunks are kept until a full response is present, then `Buffer.concat` (one full copy, network/connection.js:494-522). [checked]
- The remainder chunk is a `slice` of that concat and is kept as `this.chunks = [remainderBuffer]` (connection.js:514-516). [checked]
- Record Value. A sub-slice. `Decoder.readBytes`, `readVarIntBytes` and `readAll` all return `this.buffer.slice(...)` views (protocol/decoder.js:130-170). Record key and value come from `readVarIntBytes` (recordBatch/record/v0/decoder.js:43-44). [checked]
- Uncompressed values therefore point into the per-broker concat buffer, up to ~10 MiB. Gzip values point into the `unzip` output for the batch (recordBatch/v0/decoder.js:92-112). One retained message keeps the whole buffer. [checked]
- Decode cost per record. A new `Decoder` per record (recordBatch/v0/decoder.js:115-118). `Long` arithmetic to string for both timestamp and offset (record/v0/decoder.js:31-41). [checked]
- Headers are built with `reduce` and object spread, which is O(h^2) in header count per record (record/v0/decoder.js:45-56). [checked]
- `records.push(...recordBatch.records)` (fetch/v4/decodeMessages.js:28). `Batch` keeps three arrays (`rawMessages`, `messagesWithinOffset`, `messages`; consumer/batch.js:19-33). [checked]
- Decompression is unbounded: `zlib.unzip` with no `maxOutputLength` (#1795). [checked]

**Worst-case consumer memory** [inferred from fetchManager.js:50-74, fetcher.js:53-66, connection.js:494-522, consumer/index.js:57-60; KIP-74 lets a response exceed maxBytes for the first batch]

    R_b  = max( min(maxBytes, P_b * maxBytesPerPartition), largest_batch_b )
    M_c ~= sum over all B brokers of [ 2 * R_b (chunks + concat, transient) + G_b (gunzip output) + N_b * c_obj ]

Here c_obj is the per-message JS object cost: the object, two strings, a headers object and 3 array slots. It is likely ~0.3-0.5 KB of V8 heap and should be measured.

- Memory scales with brokers, with no concurrency cap, since there is one fetcher per broker.
- It also scales with partitions per broker until P_b >= 10 (10 x 1 MiB = 10 MiB).
- Gzip expansion G_b is unbounded.

### Bounding configs

| Config | Default | Unit | Scope | Bound |
|---|---|---|---|---|
| maxBytes | 10 MiB (consumer/index.js:59) | wire bytes | per broker fetch | scales with brokers [checked] |
| maxBytesPerPartition | 1 MiB (consumer/index.js:57) | wire bytes | per partition | scales with partitions up to maxBytes [checked] |
| minBytes / maxWaitTimeInMs | 1 / 5000 ms (consumer/index.js:58-60) | bytes / time | per fetch | n/a |
| partitionsConsumedConcurrently | 1 (consumer/index.js:194) | workers | consumer | no extra buffering [checked] |
| fetchers | 1 per broker (fetchManager.js:50) | concurrent fetches | consumer | scales with brokers; no knob [checked] |
| maxInFlightRequests | null, unlimited (connection.js:69) | requests | per connection | unbounded [checked] |
| producer buffer | none: no batch.size or buffer.memory (#970) | n/a | n/a | bounded only by caller concurrency [checked] |
| gzip output | none (gzip.js:20-22, #1795) | bytes | per batch | unbounded [checked] |

### Copies

- Produce: about 9 full copies of the payload plus power-of-two regrowth, all zero-filled with `Buffer.alloc`. [inferred from encoder.js and the encode chain above]
- Consume uncompressed: socket chunks to `Buffer.concat` (1 copy). Values are zero-copy views. [checked]
- Consume gzip: concat to `unzip` output (1 allocation). Values are views. [checked]

### Prior art

Searched with 2 gh searches using OR terms.

| # | Title | State | Date | Gist | Fixed in | Status |
|---|---|---|---|---|---|---|
| [1795](https://github.com/tulios/kafkajs/issues/1795) | GZIP decompression is unbounded | open | 2026-06-17 | `zlib.unzip` with no `maxOutputLength` | n/a | O [checked] |
| [1278](https://github.com/tulios/kafkajs/issues/1278) | Possible Memory Issue with ACKS=0 | open, reopened | 2022-01-30 | send resolves at once; data piles up in the socket queue | n/a | O [checked] |
| [970](https://github.com/tulios/kafkajs/issues/970) | Support buffer.memory and batch.size | open | 2020-11-24 | No producer queue or bound; third-party kafkajs-buffer exists | n/a | O [checked] |
| [1764](https://github.com/tulios/kafkajs/issues/1764) | safe parallel eachBatch (... memory leak) | open | 2025-12-06 | RAM growth with parallel eachBatch; unanswered | n/a | O [checked] |
| [1694](https://github.com/tulios/kafkajs/issues/1694) | Consumer receives eachBatch over the maxBytes | open | 2024-06-07 | maxBytes appears ignored (KIP-74 first-batch rule) | n/a | O [checked] |
| [1074](https://github.com/tulios/kafkajs/issues/1074) | Consumer disconnect race and potential memory leak | open | 2021-04-13 | Listener and leak during parallel disconnect | n/a | O [checked] |
| [1528](https://github.com/tulios/kafkajs/issues/1528) | Consumer taking too much memory and CPU | closed | 2023-02-27 | User did not await, so no backpressure | n/a | K [checked] |
| [1085](https://github.com/tulios/kafkajs/issues/1085) | JavaScript heap out of memory | closed | 2022-03-09 | Diagnosis advice only | n/a | K [checked] |
| [526](https://github.com/tulios/kafkajs/issues/526) | Out of memory issue | closed | 2019-10-22 | Empty consumer OOM; suspected native lz4 codec | n/a | K [checked] |
| [383](https://github.com/tulios/kafkajs/issues/383) | Large batches take exponentially longer to encode | closed | 2019-08-06 | Encoder array writes; improved in #394 | 1.x | F [checked] |
| [471](https://github.com/tulios/kafkajs/pull/471) | Avoid copying the rest of the decoder buffer | merged | 2019-08 | Switched to slices (source of the pinning) | 1.x | F [checked title] |
| [475](https://github.com/tulios/kafkajs/pull/475) | Benchmark encoding with expandable buffer | closed PR | 2019-08-18 | Encoder-growth work, not merged | n/a | K [checked title] |

### Hypotheses (ranked)

Unmaintained-project discount: no maintainer has merged anything since 2024-05. A fix would ship only in a fork or in a successor client, such as confluent-kafka-javascript's KafkaJS-compatible API or @platformatic/kafka, both suggested in #1753 [checked]. The work is still worth measuring, because 5.0M weekly downloads [checked] means the measured cost is real, but the payoff is a published finding or a fork, not an upstream merge.

**JS1. Encode chain makes about 9 copies with zero-filled power-of-two buffers**

- Path: encoder.js:67-93, record/v0/index.js:40-47, recordBatch/v0/index.js:49-78, produce/v3/request.js:50-118, request.js:4-12.
- Suspected waste. Allocated bytes per produced byte are roughly 9-18x. Peak transient during `send()` is several times the request. Every record also pays at least a 512 B zero-filled `ArrayBuffer`, even for 50 B messages.
- How to measure. `node --heap-prof` and `--trace-gc`. Sample `process.memoryUsage().arrayBuffers` and `external` around `send()` of N messages at sizes 100 B, 10 KiB and 1 MiB. Count allocated bytes per message.
- Likely fix. Two-pass encode: compute sizes, then write once into a single `Buffer.allocUnsafe` exact-size buffer. Or `socket.cork()` with a list of buffers.
- Reach: very high usage. Merge odds near zero upstream.

**JS2. Retaining one message pins a whole fetch response**

- Path: decoder.js:130-170, connection.js:494-522, recordBatch/v0/decoder.js:92-118.
- Suspected waste. Retained bytes per kept message equal the broker response (up to ~10 MiB) or the gunzip output.
- How to measure. Keep 1 message per batch in an array. Track `arrayBuffers` against `sum(value.length)` over time and inspect heap snapshot retainers.
- Likely fix. A copy-on-retain helper, or `Buffer.from(slice)` for values under a threshold.
- Reach: high. Merge odds low.

**JS3. Per-record decode overhead**

- Path: record/v0/decoder.js:31-56, recordBatch/v0/decoder.js:115-118, consumer/batch.js:19-33.
- Suspected waste. A `Decoder` plus `Long` objects plus strings per record. The O(h^2) headers spread. Three arrays per batch.
- How to measure. `--heap-prof` while consuming many small messages (100 B, 0/5/20 headers). Record heap bytes and GC time per message.
- Likely fix. Reuse one decoder per batch. Use BigInt or numeric offsets. Build headers in a loop.
- Reach: high. Merge odds low.

**JS4. Producer has no backpressure**

- Path: connection.js:405-410 and 69; sendMessages.js:114.
- Suspected waste. Unbounded `socket.writableLength` and pending queue when acks=0 or callers do not await.
- How to measure. acks=0 at a rate above the link (toxiproxy). Track RSS, `external` and `socket.writableLength` over time.
- Likely fix. Await `drain` when `write` returns false, and give `maxInFlightRequests` a default.
- Reach: medium (acks=0 and fire-and-forget users).

**JS5. Unbounded gzip inflate (#1795)**

- A robustness and DoS issue more than footprint. Measurable with a crafted batch.
- Fix: `zlib.unzip(buf, { maxOutputLength })`. Low priority for footprint.
