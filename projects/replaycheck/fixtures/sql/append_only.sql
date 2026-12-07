CREATE TABLE IF NOT EXISTS ledger (
    "key" VARCHAR,
    "amount" BIGINT,
    "type" VARCHAR
);
INSERT INTO ledger
SELECT "key", "amount", "type"
FROM batch;
