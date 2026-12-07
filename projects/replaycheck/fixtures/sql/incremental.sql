CREATE TABLE IF NOT EXISTS ledger (
    "key" VARCHAR PRIMARY KEY,
    "amount" BIGINT,
    "type" VARCHAR
);
INSERT INTO ledger
SELECT "key", "amount", "type"
FROM batch
WHERE "key" NOT IN (SELECT "key" FROM ledger);
