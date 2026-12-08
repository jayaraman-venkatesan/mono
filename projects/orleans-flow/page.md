# Orleans flow

An SRE starts the board and ten silos. Each silo hosts the same five domains: catalog, inventory, messaging, checkout, and orders. One gateway process joins them and serves cluster status at `GET /status`.

The cluster reads an injection file. The catalog projection sleeps 1200 ms on every key. One inventory key is called more than the others. JetStream keeps one consumer pending above an idle consumer. Checkout traces skip one step. An order grain keeps a journal version the later lag card can read. The board never reads the injection file.

The board accepts stock OTLP HTTP protobuf at `POST /v1/traces` and keeps one bounded span list. `GET /` and `GET /board` name the slow method when at least three of its spans have a p95 over 400 ms. When another method is present, that p95 also has to be at least three times the next method. The page has no card yet for the hot key, the backlog, or the missing checkout step.
