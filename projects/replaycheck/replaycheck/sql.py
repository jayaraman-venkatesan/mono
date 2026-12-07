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


def _stable(value: object) -> object:
    if type(value) is dict:
        return tuple(sorted((key, _stable(item)) for key, item in value.items()))
    if type(value) is list or type(value) is tuple:
        return tuple(_stable(item) for item in value)
    return _canonical(value)


def _load_batch(connection: duckdb.DuckDBPyConnection, columns: tuple[tuple[str, str], ...], batch: Batch) -> None:
    defined = ", ".join(f"{_quote(name)} {kind}" for name, kind in columns)
    connection.execute(f"CREATE OR REPLACE TABLE main.batch ({defined})")
    if not batch:
        return
    placeholders = ", ".join("?" for _ in columns)
    statement = f"INSERT INTO main.batch VALUES ({placeholders})"
    names = [name for name, _ in columns]
    for event in batch:
        values = dict(event.values)
        values["key"] = event.key
        connection.execute(statement, [values[name] for name in names])


def _read_tables(connection: duckdb.DuckDBPyConnection) -> tuple:
    found = connection.execute(
        """
        SELECT table_schema, table_name
        FROM information_schema.tables
        WHERE table_schema NOT IN ('information_schema', 'pg_catalog')
          AND table_type IN ('BASE TABLE', 'LOCAL TEMPORARY')
          AND NOT (
              table_schema = 'main'
              AND table_name = 'batch'
              AND table_type = 'BASE TABLE'
          )
        ORDER BY table_schema, table_name
        """
    ).fetchall()
    tables = []
    for schema, name in found:
        described = connection.execute(
            """
            SELECT column_name, data_type
            FROM information_schema.columns
            WHERE table_schema = ? AND table_name = ?
            ORDER BY ordinal_position
            """,
            [schema, name],
        ).fetchall()
        columns = tuple((column, kind) for column, kind in described)
        if columns:
            selected = ", ".join(_quote(column) for column, _ in columns)
            rows = connection.execute(
                f"SELECT {selected} FROM {_quote(schema)}.{_quote(name)}"
            ).fetchall()
        else:
            rows = []
        canonical = [tuple(_stable(value) for value in row) for row in rows]
        tables.append((schema, name, columns, tuple(sorted(canonical, key=repr))))
    return tuple(tables)


def _session(
    database: Path,
    script: str,
    batches: tuple[Batch, ...],
    columns: tuple[tuple[str, str], ...],
    capture: bool,
) -> tuple | None:
    connection = duckdb.connect(str(database))
    try:
        for batch in batches:
            connection.execute("USE main")
            _load_batch(connection, columns, batch)
            connection.execute(script)
        if capture:
            return _read_tables(connection)
        return None
    finally:
        connection.close()


def run_sql(script: Path, log: Log, batches: tuple[Batch, ...], database: Path) -> None:
    destination = Path(database)
    if destination.exists():
        raise ValueError(f"{destination} already exists")
    _session(
        destination,
        Path(script).read_text(encoding="utf-8"),
        batches,
        _batch_columns(log),
        False,
    )


def check_sql(script: Path, log: Log, schedule: str, seed: int) -> Verdict:
    batches = deliveries(schedule, log, seed)
    if _schema_changed(log):
        return Verdict.ERROR
    try:
        sql = Path(script).read_text(encoding="utf-8")
        columns = _batch_columns(log)
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            actual = _session(root / "actual.duckdb", sql, batches, columns, True)
            expected = _session(root / "expected.duckdb", sql, (log,), columns, True)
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
