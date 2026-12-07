import os
import subprocess
import sys
from pathlib import Path

import duckdb

from replaycheck import Event, Verdict, check_sql, deliveries, load_log
from replaycheck.sql import APPEND_SQL, GOLD_SQL, PROBE_SQL, run_sql

ROOT = Path(__file__).resolve().parents[1]
LOG = ROOT / "fixtures" / "payments.jsonl"
SEED = 1
SCHEDULES = (
    "snapshot",
    "in-order",
    "late",
    "out-of-order",
    "duplicate",
    "crash-retry",
    "backfill",
)


def events():
    return load_log(LOG)


def test_gold_sql_passes_declared_schedules():
    log = events()
    for schedule in SCHEDULES:
        assert check_sql(GOLD_SQL, log, schedule, SEED) is Verdict.PASS


def test_append_only_sql_passes_snapshot_and_fails_on_duplicate():
    log = events()
    assert check_sql(APPEND_SQL, log, "snapshot", SEED) is Verdict.PASS
    assert check_sql(APPEND_SQL, log, "duplicate", SEED) is Verdict.FAIL


def test_stored_tables_outside_main_count_toward_the_verdict(tmp_path):
    script = tmp_path / "staging.sql"
    script.write_text(
        "CREATE SCHEMA IF NOT EXISTS staging;\n"
        "CREATE TABLE IF NOT EXISTS staging.ledger (\n"
        '    "key" VARCHAR, "amount" BIGINT, "type" VARCHAR\n'
        ");\n"
        'INSERT INTO staging.ledger SELECT "key", "amount", "type" FROM batch;\n',
        encoding="utf-8",
    )
    log = events()
    assert check_sql(script, log, "snapshot", SEED) is Verdict.PASS
    assert check_sql(script, log, "duplicate", SEED) is Verdict.FAIL


def test_main_batch_is_replaced_after_the_script_changes_schema(tmp_path):
    script = tmp_path / "use.sql"
    script.write_text(
        "CREATE SCHEMA IF NOT EXISTS staging;\n"
        "USE staging;\n"
        "CREATE TABLE IF NOT EXISTS main.ledger (\n"
        '    "key" VARCHAR, "amount" BIGINT, "type" VARCHAR\n'
        ");\n"
        'INSERT INTO main.ledger SELECT "key", "amount", "type" FROM main.batch;\n',
        encoding="utf-8",
    )
    log = events()
    assert check_sql(script, log, "in-order", SEED) is Verdict.PASS
    database = tmp_path / "use.duckdb"
    batches = deliveries("duplicate", log, SEED)
    run_sql(script, log, batches, database)
    connection = duckdb.connect(str(database), read_only=True)
    try:
        seen = connection.execute('SELECT "key" FROM main.batch').fetchall()
    finally:
        connection.close()
    assert [key for (key,) in seen] == [event.key for event in batches[-1]]


def test_temporary_table_append_fails_on_duplicate(tmp_path):
    script = tmp_path / "temp.sql"
    script.write_text(
        "CREATE TEMP TABLE IF NOT EXISTS stash (\n"
        '    "key" VARCHAR, "amount" BIGINT, "type" VARCHAR\n'
        ");\n"
        'INSERT INTO stash SELECT "key", "amount", "type" FROM batch;\n',
        encoding="utf-8",
    )
    log = events()
    assert check_sql(script, log, "snapshot", SEED) is Verdict.PASS
    assert check_sql(script, log, "duplicate", SEED) is Verdict.FAIL


def test_nested_nan_snapshot_passes(tmp_path):
    path = tmp_path / "nan.jsonl"
    path.write_text(
        '{"key": "a", "amount": NaN}\n{"key": "b", "amount": 1.0}\n',
        encoding="utf-8",
    )
    script = tmp_path / "nested.sql"
    script.write_text(
        "CREATE TABLE IF NOT EXISTS payload (\n"
        "    key VARCHAR,\n"
        "    wrapped STRUCT(amount DOUBLE)\n"
        ");\n"
        "INSERT INTO payload SELECT key, {amount: amount} FROM batch;\n",
        encoding="utf-8",
    )
    assert check_sql(script, load_log(path), "snapshot", SEED) is Verdict.PASS


def test_sql_script_sees_only_the_current_batch(tmp_path):
    log = events()
    batches = deliveries("in-order", log, SEED)
    assert len(batches) >= 2
    database = tmp_path / "probe.duckdb"
    run_sql(PROBE_SQL, log, batches, database)
    assert database.is_file()
    connection = duckdb.connect(str(database), read_only=True)
    try:
        runs = connection.execute("SELECT count(*) FROM runs").fetchone()[0]
        saw = connection.execute("SELECT step, key FROM saw").fetchall()
        catalog = connection.execute(
            "SELECT step, schema_name, table_name FROM catalog"
        ).fetchall()
    finally:
        connection.close()
    assert runs == len(batches)
    steps: dict[int, list[str]] = {}
    for step, key in saw:
        steps.setdefault(step, []).append(key)
    names: dict[int, set[str]] = {}
    schemas: set[str] = set()
    for step, schema, table in catalog:
        schemas.add(schema)
        names.setdefault(step, set()).add(table)
    assert sorted(steps) == list(range(1, len(batches) + 1))
    assert schemas == {"main"}
    for index, batch in enumerate(batches):
        step = index + 1
        assert sorted(steps[step]) == sorted(event.key for event in batch)
        assert names[step] == {"batch", "runs", "saw", "catalog"}
    first = set(steps[1])
    later = {event.key for batch in batches[1:] for event in batch}
    assert first.isdisjoint(later)
    assert first != {event.key for event in log}
    shown = " ".join(
        f"{step}={','.join(sorted(keys))}" for step, keys in sorted(steps.items())
    )
    print(f"sql-isolation {shown}")


def test_missing_sql_column_returns_error(tmp_path):
    script = tmp_path / "missing.sql"
    script.write_text('SELECT "currency" FROM batch;\n', encoding="utf-8")
    verdict = check_sql(script, events(), "snapshot", SEED)
    assert verdict is Verdict.ERROR


def test_sql_schema_change_returns_error():
    log = events()
    changed = Event("ch_new", log[0].values + (("currency", "usd"),))
    verdict = check_sql(GOLD_SQL, log + (changed,), "snapshot", SEED)
    assert verdict is Verdict.ERROR


def test_existing_database_is_refused(tmp_path):
    database = tmp_path / "existing.duckdb"
    database.write_bytes(b"")
    log = events()
    try:
        run_sql(GOLD_SQL, log, deliveries("snapshot", log, SEED), database)
    except ValueError:
        return
    raise AssertionError("existing database was reused")


def launch(seed):
    env = os.environ.copy()
    env["PYTHONPATH"] = str(ROOT)
    completed = subprocess.run(
        [sys.executable, "-m", "replaycheck", str(seed)],
        cwd=ROOT,
        env=env,
        check=True,
        capture_output=True,
        text=True,
    )
    return completed.stdout


def test_same_seed_repeats_sql_verdicts():
    log = events()
    first = check_sql(GOLD_SQL, log, "duplicate", SEED)
    second = check_sql(GOLD_SQL, log, "duplicate", SEED)
    assert first is second is Verdict.PASS
    failed = check_sql(APPEND_SQL, log, "duplicate", SEED)
    repeated = check_sql(APPEND_SQL, log, "duplicate", SEED)
    assert failed is repeated is Verdict.FAIL
    text = launch(SEED)
    again = launch(SEED)
    print(text, end="")
    assert text == again
    for schedule in SCHEDULES:
        assert f"sql-gold {schedule} PASS\n" in text
    assert "sql-append-only snapshot PASS\n" in text
    assert "sql-append-only duplicate FAIL\n" in text
