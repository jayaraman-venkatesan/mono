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


def _event_from_payload(payload: object, where: str) -> Event:
    if type(payload) is not dict or type(payload.get("key")) is not str:
        raise ValueError(f"{where}: each event needs a string key")
    key = payload.pop("key")
    for name, value in payload.items():
        if type(value) not in _SCALARS:
            raise ValueError(f"{where}: column {name} must be a JSON scalar")
    return Event(key, tuple(sorted(payload.items())))


def _encode_event(event: Event) -> bytes:
    body = {name: value for name, value in event.values}
    if "key" in body:
        raise ValueError("event column key collides with the event key")
    for name, value in body.items():
        if type(value) not in _SCALARS:
            raise ValueError(f"column {name} must be a JSON scalar")
    body["key"] = event.key
    return json.dumps(body, separators=(",", ":"), sort_keys=True).encode()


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
        where = f"{path}:{line_number}"
        try:
            payload = json.loads(line)
        except json.JSONDecodeError as error:
            raise ValueError(f"{where}: {error}") from error
        event = _event_from_payload(payload, where)
        if event.key in seen:
            raise ValueError(f"{where}: duplicate key {event.key}")
        seen.add(event.key)
        events.append(event)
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


_FLOAT_NAN = ("nan",)
_DECIMAL_NAN = ("decimal-nan",)


def _canonical(value: object) -> object:
    if type(value) is float and math.isnan(value):
        return _FLOAT_NAN
    if type(value) is Decimal and value.is_nan():
        return _DECIMAL_NAN
    return value


def _rows(table: Sequence[Event]) -> list[tuple[str, tuple[tuple[str, object], ...]]]:
    rows = []
    for event in table:
        values = tuple((name, _canonical(value)) for name, value in event.values)
        rows.append((event.key, values))
    return sorted(rows, key=lambda row: (row[0], repr(row[1])))


def _columns(event: Event) -> tuple[tuple[str, str], ...]:
    return tuple(sorted((name, type(value).__name__) for name, value in event.values))


def _schema_changed(log: Log) -> bool:
    if len(log) < 2:
        return False
    first = _columns(log[0])
    return any(_columns(event) != first for event in log[1:])


def check_batches(pipeline: Pipeline | Path, log: Log, batches: Sequence[Batch]) -> Verdict:
    if _schema_changed(log):
        return Verdict.ERROR
    try:
        fn = _load_script(Path(pipeline)) if isinstance(pipeline, Path) else pipeline
        actual = _fold(fn, batches)
        expected = _fold(fn, (log,))
        return Verdict.PASS if _rows(actual) == _rows(expected) else Verdict.FAIL
    except (Exception, SystemExit):
        return Verdict.ERROR


def check(pipeline: Pipeline | Path, log: Log, schedule: str, seed: int) -> Verdict:
    return check_batches(pipeline, log, deliveries(schedule, log, seed))
