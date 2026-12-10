# Orleans flow

An SRE starts the board and ten silos. Each silo hosts the same five domains: catalog, inventory, messaging, checkout, and orders. One gateway process joins them and serves cluster status at `GET /status`.

The cluster reads an injection file. The catalog projection sleeps 1200 ms on every key. One inventory key is called more than the others. JetStream keeps one consumer pending above an idle consumer. Checkout traces skip one step. An order grain keeps a journal version the later lag card can read. The board never reads the injection file.

The board accepts stock OTLP HTTP protobuf at `POST /v1/traces`. A trace that includes an HTTP server span is stored in a second list. Every other span stays in the first list. Each list holds 4096 spans and drops the oldest.

`GET /` and `GET /board` show the same river. Stages are the `rpc.method` values, ordered by the median start offset inside the trace. The bar length is that method's p95. The slow method has at least three spans, a p95 over 400 ms, and a p95 at least three times the next method. The shown p95 is one decimal. A chip names the method present in 15 to 85 percent of traces whose HTTP span ended more than 3 seconds ago, when at least four of those traces exist.

The saturation card names the hot key from client spans. Its count is at least max(10, five times the median key count), and its client p95 is at least twice the median p95 of the other keys. The same card names the consumer whose `num_pending` on the NATS monitor URL is at least 30 and at least three times the next consumer. The service map draws service names and the edges between them. It does not name the hot key, the missing saga method, or the backed-up consumer.
