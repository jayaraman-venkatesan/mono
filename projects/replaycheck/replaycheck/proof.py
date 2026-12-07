import asyncio
import json
import os
import shutil
import subprocess
import time
from collections.abc import Iterator, Sequence
from contextlib import contextmanager
from dataclasses import dataclass
from pathlib import Path
from uuid import uuid4

import nats

ROOT = Path(__file__).resolve().parents[1]
SILO = ROOT / "silo"
POSTGRES = (
    "postgres:17.12-alpine"
    "@sha256:f9cf3e1f0066f0eb0c48707d864f0ac5941e9ff454a072077d97a4d278d07d73"
)
_READY_SECONDS = 30


@dataclass(frozen=True)
class Proof:
    server: str
    unguarded_before: int
    unguarded_captured: int
    unguarded_refunded: int
    unguarded_net: int
    e2_attempts: tuple[int, ...]
    watermark_captured: int
    watermark_refunded: int
    watermark_net: int
    late_ids: tuple[str, ...]
    late_attempts: tuple[int, ...]
    whole_captured: int
    whole_refunded: int
    whole_net: int
    whole_versions: tuple[int, ...]
    guard_captured: int
    guard_refunded: int
    guard_net: int
    guard_version: int
    guard_rebuild_applied: int
    grain_captured: int
    grain_refunded: int
    grain_net: int
    grain_events: int
    grain_nets: tuple[int, ...]
    arrival_captured: int
    arrival_due: int
    arrival_state: str
    merge_captured: int
    merge_due: int
    merge_state: str
    receive_order: tuple[str, ...]
    redelivery_stream: str
    late_stream: str
    rebuild_stream: str
    redelivery_consumer: str


def _docker(args: Sequence[str], *, check: bool = True) -> subprocess.CompletedProcess[str]:
    completed = subprocess.run(["docker", *args], text=True, capture_output=True)
    if check and completed.returncode != 0:
        detail = completed.stderr.strip() or completed.stdout.strip() or f"exit {completed.returncode}"
        raise RuntimeError(detail)
    return completed


def _published(name: str) -> int:
    completed = _docker(["port", name, "5432"])
    for line in completed.stdout.splitlines():
        host, _, host_port = line.rpartition(":")
        if host.endswith("127.0.0.1") and host_port.isdigit():
            return int(host_port)
    raise RuntimeError("docker did not publish 5432")


def _postgres_ready(name: str) -> bool:
    completed = _docker(
        ["exec", name, "pg_isready", "-q", "-h", "127.0.0.1", "-p", "5432", "-U", "postgres", "-d", "marten"],
        check=False,
    )
    return completed.returncode == 0


@contextmanager
def _postgres() -> Iterator[str]:
    name = "replaycheck-pg-" + uuid4().hex[:12]
    _docker(
        [
            "run",
            "-d",
            "--rm",
            "--name",
            name,
            "--label",
            "replaycheck=postgres",
            "-p",
            "127.0.0.1::5432",
            "-e",
            "POSTGRES_HOST_AUTH_METHOD=trust",
            "-e",
            "POSTGRES_DB=marten",
            POSTGRES,
        ]
    )
    try:
        deadline = time.monotonic() + _READY_SECONDS
        while time.monotonic() < deadline:
            if _postgres_ready(name):
                port = _published(name)
                yield (
                    f"Host=127.0.0.1;Port={port};Database=marten;Username=postgres;SSL Mode=Disable"
                )
                return
            time.sleep(0.2)
        logs = _docker(["logs", "--tail", "20", name], check=False)
        detail = (logs.stderr or logs.stdout or "postgres did not become ready").strip()
        raise RuntimeError(detail)
    finally:
        _docker(["rm", "-f", name], check=False)


def _dotnet() -> tuple[str, dict[str, str]]:
    env = os.environ.copy()
    env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    env["DOTNET_NOLOGO"] = "1"
    for root in (ROOT / ".dotnet", Path.home() / ".dotnet"):
        binary = root / "dotnet"
        if binary.is_file():
            env["DOTNET_ROOT"] = str(root)
            env["PATH"] = str(root) + os.pathsep + env.get("PATH", "")
            return str(binary), env
    found = shutil.which("dotnet")
    if found:
        return found, env
    raise RuntimeError("dotnet 10.0.404 is not installed")


def _int(payload: dict[str, object], name: str) -> int:
    value = payload[name]
    if type(value) is not int:
        raise ValueError(f"{name} must be an int")
    return value


def _text(payload: dict[str, object], name: str) -> str:
    value = payload[name]
    if type(value) is not str or not value:
        raise ValueError(f"{name} must be a string")
    return value


def _ints(payload: dict[str, object], name: str) -> tuple[int, ...]:
    value = payload[name]
    if type(value) is not list or any(type(item) is not int for item in value):
        raise ValueError(f"{name} must be a list of ints")
    return tuple(value)


def _texts(payload: dict[str, object], name: str) -> tuple[str, ...]:
    value = payload[name]
    if type(value) is not list or any(type(item) is not str or not item for item in value):
        raise ValueError(f"{name} must be a list of strings")
    return tuple(value)


def _proof(payload: object) -> Proof:
    if type(payload) is not dict:
        raise ValueError("silo proof is not an object")
    return Proof(
        server=_text(payload, "server"),
        unguarded_before=_int(payload, "unguarded_before"),
        unguarded_captured=_int(payload, "unguarded_captured"),
        unguarded_refunded=_int(payload, "unguarded_refunded"),
        unguarded_net=_int(payload, "unguarded_net"),
        e2_attempts=_ints(payload, "e2_attempts"),
        watermark_captured=_int(payload, "watermark_captured"),
        watermark_refunded=_int(payload, "watermark_refunded"),
        watermark_net=_int(payload, "watermark_net"),
        late_ids=_texts(payload, "late_ids"),
        late_attempts=_ints(payload, "late_attempts"),
        whole_captured=_int(payload, "whole_captured"),
        whole_refunded=_int(payload, "whole_refunded"),
        whole_net=_int(payload, "whole_net"),
        whole_versions=_ints(payload, "whole_versions"),
        guard_captured=_int(payload, "guard_captured"),
        guard_refunded=_int(payload, "guard_refunded"),
        guard_net=_int(payload, "guard_net"),
        guard_version=_int(payload, "guard_version"),
        guard_rebuild_applied=_int(payload, "guard_rebuild_applied"),
        grain_captured=_int(payload, "grain_captured"),
        grain_refunded=_int(payload, "grain_refunded"),
        grain_net=_int(payload, "grain_net"),
        grain_events=_int(payload, "grain_events"),
        grain_nets=_ints(payload, "grain_nets"),
        arrival_captured=_int(payload, "arrival_captured"),
        arrival_due=_int(payload, "arrival_due"),
        arrival_state=_text(payload, "arrival_state"),
        merge_captured=_int(payload, "merge_captured"),
        merge_due=_int(payload, "merge_due"),
        merge_state=_text(payload, "merge_state"),
        receive_order=_texts(payload, "receive_order"),
        redelivery_stream=_text(payload, "redelivery_stream"),
        late_stream=_text(payload, "late_stream"),
        rebuild_stream=_text(payload, "rebuild_stream"),
        redelivery_consumer=_text(payload, "redelivery_consumer"),
    )


def run_proof(url: str) -> Proof:
    dotnet, env = _dotnet()
    with _postgres() as connection:
        completed = subprocess.run(
            [dotnet, "run", "--project", str(SILO), "-c", "Release", "--", url, connection],
            text=True,
            capture_output=True,
            env=env,
            timeout=600,
        )
    if completed.returncode != 0:
        detail = (completed.stderr or completed.stdout or f"exit {completed.returncode}").strip()
        raise RuntimeError(detail)
    lines = [line for line in completed.stdout.splitlines() if line.startswith("{") and line.endswith("}")]
    if len(lines) != 1:
        detail = (completed.stdout or completed.stderr or "silo printed no proof").strip()
        raise RuntimeError(detail)
    try:
        payload = json.loads(lines[0])
    except json.JSONDecodeError as error:
        raise ValueError("silo proof is not json") from error
    return _proof(payload)


def stored_ids(url: str, stream: str) -> tuple[str, ...]:
    return asyncio.run(_stored_ids(url, stream))


def delivered(url: str, stream: str, consumer: str) -> int:
    return asyncio.run(_delivered(url, stream, consumer))


async def _stored_ids(url: str, stream: str) -> tuple[str, ...]:
    connection = await nats.connect(url, connect_timeout=5, allow_reconnect=False)
    try:
        manager = connection.jsm()
        info = await manager.stream_info(stream)
        count = info.state.messages
        if type(count) is not int:
            raise RuntimeError(f"stream {stream} did not report a message count")
        ids: list[str] = []
        for seq in range(1, count + 1):
            message = await manager.get_msg(stream, seq=seq)
            if message.data is None:
                raise RuntimeError(f"stream {stream} sequence {seq} is empty")
            try:
                payload = json.loads(message.data)
            except json.JSONDecodeError as error:
                raise ValueError(f"stream {stream} sequence {seq} is not an event") from error
            event_id = payload.get("id") if type(payload) is dict else None
            if type(event_id) is not str:
                raise ValueError(f"stream {stream} sequence {seq} has no id: {payload!r}")
            ids.append(event_id)
        return tuple(ids)
    finally:
        await connection.close()


async def _delivered(url: str, stream: str, consumer: str) -> int:
    connection = await nats.connect(url, connect_timeout=5, allow_reconnect=False)
    try:
        info = await connection.jsm().consumer_info(stream, consumer)
        if info.delivered is None or type(info.delivered.consumer_seq) is not int:
            raise RuntimeError(f"consumer {consumer} did not report a delivery sequence")
        return info.delivered.consumer_seq
    finally:
        await connection.close()
