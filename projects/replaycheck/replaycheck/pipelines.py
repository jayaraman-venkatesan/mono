from collections.abc import Sequence

from replaycheck.check import Event


def dedupe(batch: Sequence[Event], table: Sequence[Event]) -> list[Event]:
    seen = {event.key for event in table}
    out = list(table)
    for event in batch:
        if event.key not in seen:
            out.append(event)
            seen.add(event.key)
    return out


def append_only(batch: Sequence[Event], table: Sequence[Event]) -> list[Event]:
    return [*table, *batch]


def raising(batch: Sequence[Event], table: Sequence[Event]) -> list[Event]:
    raise RuntimeError("pipeline failed")
