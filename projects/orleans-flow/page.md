# Orleans flow

An SRE starts the board and ten silos. Each silo hosts the same five domains: catalog, inventory, messaging, checkout, and orders. One gateway process joins them and serves cluster status at `GET /status`.

The cluster reads an injection file. The catalog projection sleeps 1200 ms on every key. One inventory key is called more than the others. JetStream keeps one consumer pending above an idle consumer. Checkout traces skip one step. An order grain keeps a journal version the later lag card can read. The board never reads the injection file.

The board accepts stock OTLP HTTP protobuf at `POST /v1/traces` and keeps one bounded span list. `GET /` and `GET /board` show the same river. Stages are the `rpc.method` values, ordered by the median start offset inside the trace. The bar length is that method's p95. The slow method has at least three spans, a p95 over 400 ms, and a p95 at least three times the next method. The shown p95 is one decimal. A chip names the method present in 15 to 85 percent of traces whose HTTP span ended more than 3 seconds ago, when at least four of those traces exist. The page has no card yet for the hot key or the backlog.
