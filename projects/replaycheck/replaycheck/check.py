import json
from collections.abc import Callable, Sequence
from dataclasses import dataclass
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


SCHEDULES: dict[str, Callable[[Log, int], tuple[Batch, ...]]] = {
    "snapshot": _snapshot,
    "duplicate": _duplicate,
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


def check(pipeline: Pipeline | Path, log: Log, schedule: str, seed: int) -> Verdict:
    batches = deliveries(schedule, log, seed)
    try:
        fn = _load_script(Path(pipeline)) if isinstance(pipeline, Path) else pipeline
        actual = _fold(fn, batches)
        expected = _fold(fn, (log,))
        return Verdict.PASS if _rows(actual) == _rows(expected) else Verdict.FAIL
    except (Exception, SystemExit):
        return Verdict.ERROR
