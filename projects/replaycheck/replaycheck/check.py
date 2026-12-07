import json
import math
from collections.abc import Callable, Sequence
from dataclasses import dataclass
from decimal import Decimal
from enum import Enum
from importlib.util import module_from_spec, spec_from_file_location
from pathlib import Path
from random import Random

_SCALARS = (str, int, float, bool, type(None))
FIXTURE_LOG = Path(__file__).resolve().parents[1] / "fixtures" / "payments.jsonl"
MISSING_COLUMN = Path(__file__).resolve().parents[1] / "fixtures" / "missing_column.py"


class Verdict(Enum):
    PASS = "PASS"
    FAIL = "FAIL"
    ERROR = "ERROR"


@dataclass(frozen=True)
class Event:
    key: str
    values: tuple[tuple[str, object], ...]

    def __getitem__(self, column: str) -> object:
        for name, value in self.values:
            if name == column:
                return value
        raise KeyError(column)


Log = tuple[Event, ...]
Batch = tuple[Event, ...]
Pipeline = Callable[[Batch, Batch], Sequence[Event]]


def load_log(path: Path) -> Log:
    events: list[Event] = []
    seen: set[str] = set()
    text = Path(path).read_text(encoding="utf-8")
    if text.endswith("\n"):
        text = text[:-1]
    for line_number, line in enumerate(text.split("\n"), start=1):
        if line.endswith("\r"):
            line = line[:-1]
        if not line.strip():
            continue
        try:
            payload = json.loads(line)
        except json.JSONDecodeError as error:
            raise ValueError(f"{path}:{line_number}: {error}") from error
        if type(payload) is not dict or type(payload.get("key")) is not str:
            raise ValueError(f"{path}:{line_number}: each event needs a string key")
        key = payload.pop("key")
        if key in seen:
            raise ValueError(f"{path}:{line_number}: duplicate key {key}")
        seen.add(key)
        for name, value in payload.items():
            if type(value) not in _SCALARS:
                raise ValueError(f"{path}:{line_number}: column {name} must be a JSON scalar")
        events.append(Event(key, tuple(sorted(payload.items()))))
    return tuple(events)


def _snapshot(log: Log, _seed: int) -> tuple[Batch, ...]:
    return (log,)


def _duplicate(log: Log, seed: int) -> tuple[Batch, ...]:
    if not log:
        return ((),)
    index = Random(seed).randrange(len(log))
    return (log, (log[index],))


def _in_order(log: Log, seed: int) -> tuple[Batch, ...]:
    if len(log) < 2:
        return (log,)
    cut = Random(seed).randrange(1, len(log))
    return (log[:cut], log[cut:])


def _late(log: Log, seed: int) -> tuple[Batch, ...]:
    if len(log) < 2:
        return (log,)
    index = Random(seed).randrange(len(log) - 1)
    held = log[index]
    rest = log[:index] + log[index + 1 :]
    return (rest, (held,))


def _out_of_order(log: Log, seed: int) -> tuple[Batch, ...]:
    if len(log) < 2:
        return (log,)
    cut = Random(seed).randrange(1, len(log))
    return (log[cut:], log[:cut])


def _crash_retry(log: Log, seed: int) -> tuple[Batch, ...]:
    if not log:
        return ((),)
    if len(log) == 1:
        return (log, log)
    rng = Random(seed)
    cut = rng.randrange(1, len(log))
    batches = (log[:cut], log[cut:])
    return batches + (batches[rng.randrange(2)],)


def _backfill(log: Log, seed: int) -> tuple[Batch, ...]:
    if not log:
        return ((),)
    if len(log) == 1:
        return (log, log)
    prefix = Random(seed).randrange(1, len(log))
    return (log, log[:prefix])


SCHEDULES: dict[str, Callable[[Log, int], tuple[Batch, ...]]] = {
    "snapshot": _snapshot,
    "in-order": _in_order,
    "late": _late,
    "out-of-order": _out_of_order,
    "duplicate": _duplicate,
    "crash-retry": _crash_retry,
    "backfill": _backfill,
}


def deliveries(schedule: str, log: Log, seed: int) -> tuple[Batch, ...]:
    try:
        build = SCHEDULES[schedule]
    except KeyError:
        raise ValueError(f"unknown schedule {schedule}") from None
    return build(log, seed)


def _load_script(path: Path) -> Pipeline:
    location = path.resolve()
    module_name = "replaycheck_script_" + "".join(ch if ch.isalnum() else "_" for ch in str(location))
    spec = spec_from_file_location(module_name, location)
    if spec is None or spec.loader is None:
        raise ImportError(f"cannot load pipeline script {location}")
    module = module_from_spec(spec)
    spec.loader.exec_module(module)
    pipeline = getattr(module, "pipeline", None)
    if not callable(pipeline):
        raise TypeError(f"{location} must define pipeline(batch, table)")
    return pipeline


def _fold(pipeline: Pipeline, batches: Sequence[Batch]) -> Batch:
    table: Batch = ()
    for batch in batches:
        table = tuple(pipeline(batch, table))
    return table


def _rows(table: Sequence[Event]) -> list[tuple[str, tuple[tuple[str, object], ...]]]:
    rows = [(event.key, event.values) for event in table]
    return sorted(rows, key=lambda row: (row[0], repr(row[1])))


def _same_value(left: object, right: object) -> bool:
    if type(left) is float and type(right) is float and math.isnan(left) and math.isnan(right):
        return True
    if type(left) is Decimal and type(right) is Decimal and left.is_nan() and right.is_nan():
        return True
    return left == right


def _same_rows(actual: Sequence[Event], expected: Sequence[Event]) -> bool:
    left = _rows(actual)
    right = _rows(expected)
    if len(left) != len(right):
        return False
    for (left_key, left_values), (right_key, right_values) in zip(left, right):
        if left_key != right_key or len(left_values) != len(right_values):
            return False
        for (left_name, left_value), (right_name, right_value) in zip(left_values, right_values):
            if left_name != right_name or not _same_value(left_value, right_value):
                return False
    return True


def _columns(event: Event) -> tuple[tuple[str, str], ...]:
    return tuple(sorted((name, type(value).__name__) for name, value in event.values))


def _schema_changed(log: Log) -> bool:
    if len(log) < 2:
        return False
    first = _columns(log[0])
    return any(_columns(event) != first for event in log[1:])


def check(pipeline: Pipeline | Path, log: Log, schedule: str, seed: int) -> Verdict:
    batches = deliveries(schedule, log, seed)
    if _schema_changed(log):
        return Verdict.ERROR
    try:
        fn = _load_script(Path(pipeline)) if isinstance(pipeline, Path) else pipeline
        actual = _fold(fn, batches)
        expected = _fold(fn, (log,))
        return Verdict.PASS if _same_rows(actual, expected) else Verdict.FAIL
    except (Exception, SystemExit):
        return Verdict.ERROR
