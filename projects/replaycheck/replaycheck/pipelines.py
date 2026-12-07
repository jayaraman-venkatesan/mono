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


def last_batch(batch: Sequence[Event], table: Sequence[Event]) -> list[Event]:
    return list(batch)


def drop_late(events: Sequence[Event]):
    order = {event.key: index for index, event in enumerate(events)}

    def pipeline(batch: Sequence[Event], table: Sequence[Event]) -> list[Event]:
        high = max((order[event.key] for event in table), default=-1)
        out = list(table)
        for event in batch:
            rank = order[event.key]
            if rank >= high:
                out.append(event)
                high = rank
        return out

    return pipeline


def reject_early_batch(events: Sequence[Event]):
    order = {event.key: index for index, event in enumerate(events)}

    def pipeline(batch: Sequence[Event], table: Sequence[Event]) -> list[Event]:
        high = max((order[event.key] for event in table), default=-1)
        if batch and order[batch[0].key] < high:
            return list(table)
        return [*table, *batch]

    return pipeline
