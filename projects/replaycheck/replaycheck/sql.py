import tempfile
from pathlib import Path

import duckdb

from replaycheck.check import (
    SCHEDULES,
    Batch,
    Log,
    Verdict,
    _canonical,
    _schema_changed,
    deliveries,
)
from replaycheck.gate import Control, GateResult, judge

_DUCKDB_TYPES = {
    str: "VARCHAR",
    int: "BIGINT",
    float: "DOUBLE",
    bool: "BOOLEAN",
    type(None): "VARCHAR",
}
_SQL_FIXTURES = Path(__file__).resolve().parents[1] / "fixtures" / "sql"
GOLD_SQL = _SQL_FIXTURES / "incremental.sql"
APPEND_SQL = _SQL_FIXTURES / "append_only.sql"
PROBE_SQL = _SQL_FIXTURES / "probe.sql"


def _quote(identifier: str) -> str:
    return '"' + identifier.replace('"', '""') + '"'


def _batch_columns(log: Log) -> tuple[tuple[str, str], ...]:
    if not log:
        return (("key", "VARCHAR"),)
    columns = [("key", "VARCHAR")]
    for name, value in log[0].values:
        columns.append((name, _DUCKDB_TYPES[type(value)]))
    return tuple(columns)


def _load_batch(connection: duckdb.DuckDBPyConnection, columns: tuple[tuple[str, str], ...], batch: Batch) -> None:
    defined = ", ".join(f"{_quote(name)} {kind}" for name, kind in columns)
    connection.execute(f"CREATE OR REPLACE TABLE batch ({defined})")
    if not batch:
        return
    placeholders = ", ".join("?" for _ in columns)
    statement = f"INSERT INTO batch VALUES ({placeholders})"
    names = [name for name, _ in columns]
    for event in batch:
        values = dict(event.values)
        values["key"] = event.key
        connection.execute(statement, [values[name] for name in names])


def _run(database: Path, script: str, batches: tuple[Batch, ...], columns: tuple[tuple[str, str], ...]) -> None:
    connection = duckdb.connect(str(database))
    try:
        for batch in batches:
            _load_batch(connection, columns, batch)
            connection.execute(script)
    finally:
        connection.close()


def run_sql(script: Path, log: Log, batches: tuple[Batch, ...], database: Path) -> None:
    destination = Path(database)
    if destination.exists():
        raise ValueError(f"{destination} already exists")
    _run(destination, Path(script).read_text(encoding="utf-8"), batches, _batch_columns(log))


def _read_tables(database: Path) -> tuple[tuple[str, tuple[tuple[str, str], ...], tuple[tuple[object, ...], ...]], ...]:
    connection = duckdb.connect(str(database), read_only=True)
    try:
        found = connection.execute(
            """
            SELECT table_name
            FROM information_schema.tables
            WHERE table_schema = 'main'
              AND table_type = 'BASE TABLE'
              AND table_name <> 'batch'
            ORDER BY table_name
            """
        ).fetchall()
        tables = []
        for (name,) in found:
            described = connection.execute(
                """
                SELECT column_name, data_type
                FROM information_schema.columns
                WHERE table_schema = 'main' AND table_name = ?
                ORDER BY ordinal_position
                """,
                [name],
            ).fetchall()
            columns = tuple((column, kind) for column, kind in described)
            selected = ", ".join(_quote(column) for column, _ in columns)
            rows = connection.execute(f"SELECT {selected} FROM {_quote(name)}").fetchall()
            canonical = [tuple(_canonical(value) for value in row) for row in rows]
            tables.append((name, columns, tuple(sorted(canonical, key=repr))))
        return tuple(tables)
    finally:
        connection.close()


def check_sql(script: Path, log: Log, schedule: str, seed: int) -> Verdict:
    batches = deliveries(schedule, log, seed)
    if _schema_changed(log):
        return Verdict.ERROR
    try:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            run_sql(script, log, batches, root / "actual.duckdb")
            actual = _read_tables(root / "actual.duckdb")
            run_sql(script, log, (log,), root / "expected.duckdb")
            expected = _read_tables(root / "expected.duckdb")
        return Verdict.PASS if actual == expected else Verdict.FAIL
    except (Exception, SystemExit):
        return Verdict.ERROR


def checked_in_sql(log: Log, seed: int) -> GateResult:
    return judge(
        GOLD_SQL,
        tuple(SCHEDULES),
        (Control("sql-append-only", APPEND_SQL, ("duplicate",)),),
        log,
        seed,
        check_sql,
        "sql-gold",
    )
