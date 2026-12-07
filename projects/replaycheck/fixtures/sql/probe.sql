CREATE TABLE IF NOT EXISTS runs (n INTEGER);
INSERT INTO runs VALUES (1);
CREATE TABLE IF NOT EXISTS saw (step INTEGER, key VARCHAR);
INSERT INTO saw
SELECT (SELECT count(*) FROM runs), "key"
FROM batch;
CREATE TABLE IF NOT EXISTS catalog (step INTEGER, schema_name VARCHAR, table_name VARCHAR);
INSERT INTO catalog
SELECT (SELECT count(*) FROM runs), table_schema, table_name
FROM information_schema.tables;
