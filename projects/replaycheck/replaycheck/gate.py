from collections.abc import Callable, Sequence
from dataclasses import dataclass
from enum import Enum
from pathlib import Path

from replaycheck.check import SCHEDULES, Log, Pipeline, Verdict, check
from replaycheck.pipelines import append_only, dedupe, drop_late, last_batch, reject_early_batch


class Admission(Enum):
    ADMITTED = "ADMITTED"
    REJECTED = "REJECTED"


@dataclass(frozen=True)
class Control:
    name: str
    pipeline: Pipeline | Path
    fails: tuple[str, ...]

    def __post_init__(self) -> None:
        fails = _schedules(self.fails)
        if "snapshot" in fails:
            raise ValueError("snapshot cannot be a failing schedule")
        object.__setattr__(self, "fails", fails)


@dataclass(frozen=True)
class Suite:
    gold: Pipeline
    schedules: tuple[str, ...]
    controls: tuple[Control, ...]

    def __post_init__(self) -> None:
        schedules = _schedules(self.schedules)
        if not schedules:
            raise ValueError("gold needs a schedule")
        object.__setattr__(self, "schedules", schedules)
        object.__setattr__(self, "controls", tuple(self.controls))


@dataclass(frozen=True)
class GateResult:
    admission: Admission
    cases: tuple[tuple[str, str, Verdict], ...]


def _schedules(names: Sequence[str]) -> tuple[str, ...]:
    chosen = tuple(names)
    for name in chosen:
        if name not in SCHEDULES:
            raise ValueError(f"unknown schedule {name}")
    if len(chosen) != len(set(chosen)):
        raise ValueError("duplicate schedule")
    rank = {name: index for index, name in enumerate(SCHEDULES)}
    return tuple(sorted(chosen, key=rank.__getitem__))


def _status(admission: Admission) -> str:
    if admission is Admission.ADMITTED:
        return "admitted"
    if admission is Admission.REJECTED:
        return "rejected"
    raise AssertionError(admission)


def judge(
    gold: Pipeline | Path,
    schedules: Sequence[str],
    controls: Sequence[Control],
    log: Log,
    seed: int,
    run: Callable[[Pipeline | Path, Log, str, int], Verdict],
    gold_name: str = "gold",
) -> GateResult:
    chosen = _schedules(schedules)
    if not chosen:
        raise ValueError("gold needs a schedule")
    cases: list[tuple[str, str, Verdict]] = []
    admitted = True
    for schedule in chosen:
        verdict = run(gold, log, schedule, seed)
        cases.append((gold_name, schedule, verdict))
        if verdict is not Verdict.PASS:
            admitted = False
    for control in controls:
        snapshot = run(control.pipeline, log, "snapshot", seed)
        cases.append((control.name, "snapshot", snapshot))
        if snapshot is not Verdict.PASS:
            admitted = False
        for schedule in control.fails:
            verdict = run(control.pipeline, log, schedule, seed)
            cases.append((control.name, schedule, verdict))
            if verdict is not Verdict.FAIL:
                admitted = False
    admission = Admission.ADMITTED if admitted else Admission.REJECTED
    return GateResult(admission, tuple(cases))


def admit(suite: Suite, log: Log, seed: int) -> GateResult:
    return judge(suite.gold, suite.schedules, suite.controls, log, seed, check)


def render(result: GateResult) -> str:
    lines = [_status(result.admission)]
    lines.extend(
        f"{name} {schedule} {verdict.value}" for name, schedule, verdict in result.cases
    )
    return "\n".join(lines) + "\n"


def checked_in_suite(log: Log) -> Suite:
    return Suite(
        dedupe,
        tuple(SCHEDULES),
        (
            Control("append-only", append_only, ("duplicate", "crash-retry")),
            Control("negative", last_batch, ("in-order",)),
            Control("negative", drop_late(log), ("late",)),
            Control("negative", reject_early_batch(log), ("out-of-order",)),
            Control("negative", append_only, ("crash-retry",)),
            Control("negative", append_only, ("backfill",)),
        ),
    )
