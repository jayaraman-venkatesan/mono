# Orleans flow

An SRE builds this project, starts one silo, and starts the board. The silo calls one grain method that sleeps. The silo exports spans with the stock OpenTelemetry OTLP HTTP protobuf exporter. The board accepts those spans at `POST /v1/traces` and keeps them in one bounded list.

`GET /` is the river. The slow-method card names a method when at least three of its spans have a p95 over 400 ms. When another method is present, that p95 also has to be at least three times the next method. One qualifying method still produces the card. `GET /board` returns the same method and the same p95 as JSON.
