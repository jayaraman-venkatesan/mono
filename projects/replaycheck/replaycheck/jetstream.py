import asyncio
import json
import subprocess
import time
from collections.abc import Iterator, Sequence
from contextlib import contextmanager
from dataclasses import dataclass
from urllib.error import URLError
from urllib.request import urlopen
from uuid import uuid4

import nats
from nats.aio.msg import Msg
from nats.errors import MsgAlreadyAckdError, TimeoutError as NatsTimeout
from nats.js.api import AckPolicy, ConsumerConfig, StorageType

from replaycheck.check import Event, Log, _encode_event, _event_from_payload

IMAGE = (
    "nats:2.15.3"
    "@sha256:4b83414183aa5fb87cd164962c47eaffd214e84668dc4fa4f1d4c44a3e765ee8"
)
VERSION = "2.15.3"
ACK_WAIT = 1.0
_READY_SECONDS = 30
_DELIVERY_SECONDS = 10


@dataclass(frozen=True)
class Delivery:
    event: Event
    attempt: int


@dataclass(frozen=True)
class Running:
    url: str
    version: str


def _require_version(found: object) -> str:
    if found != VERSION:
        raise RuntimeError(f"JetStream server {found} is not {VERSION}")
    return VERSION


def _require_key(log: Log, missed_key: str) -> None:
    keys = [event.key for event in log]
    if keys.count(missed_key) != 1:
        raise ValueError(f"missed key {missed_key} must identify one event")


def _event(raw: bytes) -> Event:
    try:
        payload = json.loads(raw)
    except json.JSONDecodeError as error:
        raise ValueError("jetstream delivery is not an event") from error
    return _event_from_payload(payload, "jetstream delivery")


def _docker(args: Sequence[str], *, check: bool = True) -> subprocess.CompletedProcess[str]:
    completed = subprocess.run(["docker", *args], text=True, capture_output=True)
    if check and completed.returncode != 0:
        detail = completed.stderr.strip() or completed.stdout.strip() or f"exit {completed.returncode}"
        raise RuntimeError(detail)
    return completed


def _published(name: str, port: str) -> int:
    completed = _docker(["port", name, port])
    for line in completed.stdout.splitlines():
        host, _, host_port = line.rpartition(":")
        if host.endswith("127.0.0.1") and host_port.isdigit():
            return int(host_port)
    raise RuntimeError(f"docker did not publish {port}")


def _wait_version(port: int, name: str) -> str:
    deadline = time.monotonic() + _READY_SECONDS
    last = "monitor did not answer"
    url = f"http://127.0.0.1:{port}/varz"
    while time.monotonic() < deadline:
        try:
            with urlopen(url, timeout=0.5) as response:
                info = json.load(response)
            return _require_version(info.get("version"))
        except (URLError, TimeoutError, json.JSONDecodeError, OSError) as error:
            last = str(error)
            time.sleep(0.05)
    logs = _docker(["logs", "--tail", "20", name], check=False)
    detail = (logs.stderr or logs.stdout or last).strip()
    raise RuntimeError(f"JetStream {VERSION} did not answer: {detail}")


def _client_version(connection: nats.NATS) -> str:
    parsed = connection.connected_server_version
    if parsed.prerelease or parsed.build:
        raise RuntimeError(f"JetStream server is not {VERSION}")
    return f"{parsed.major}.{parsed.minor}.{parsed.patch}"


async def _ack(message: Msg) -> None:
    try:
        await message.ack_sync()
    except MsgAlreadyAckdError:
        return


async def _observe(url: str, log: Log, missed_key: str) -> tuple[Delivery, ...]:
    connection = await nats.connect(url, connect_timeout=5, allow_reconnect=False)
    try:
        _require_version(_client_version(connection))
        jetstream = connection.jetstream()
        token = uuid4().hex
        stream = "replay" + token
        subject = f"replay.{token}"
        await jetstream.add_stream(name=stream, subjects=[subject], storage=StorageType.MEMORY)
        for event in log:
            await jetstream.publish(subject, _encode_event(event))
        subscription = await jetstream.pull_subscribe(
            subject,
            durable="ledger",
            stream=stream,
            config=ConsumerConfig(
                durable_name="ledger",
                ack_policy=AckPolicy.EXPLICIT,
                ack_wait=ACK_WAIT,
                max_deliver=2,
                filter_subject=subject,
            ),
        )
        seen: list[Delivery] = []
        skipped = False
        deadline = time.monotonic() + _DELIVERY_SECONDS
        while len(seen) < len(log) + 1:
            if time.monotonic() > deadline:
                raise TimeoutError("durable consumer did not redeliver the unacked event")
            try:
                messages = await subscription.fetch(1, timeout=0.5)
            except NatsTimeout:
                continue
            message = messages[0]
            event = _event(message.data)
            attempt = message.metadata.num_delivered
            seen.append(Delivery(event, attempt))
            if event.key == missed_key and attempt == 1 and not skipped:
                skipped = True
                continue
            await _ack(message)
        redelivered = [item for item in seen if item.event.key == missed_key and item.attempt >= 2]
        if len(redelivered) != 1:
            raise TimeoutError("durable consumer did not redeliver the unacked event")
        return tuple(seen)
    finally:
        await connection.close()


def observe(log: Log, url: str, missed_key: str) -> tuple[Delivery, ...]:
    _require_key(log, missed_key)
    return asyncio.run(_observe(url, log, missed_key))


@contextmanager
def server() -> Iterator[Running]:
    name = "replaycheck-nats-" + uuid4().hex[:12]
    _docker(
        [
            "run",
            "-d",
            "--rm",
            "--name",
            name,
            "--label",
            "replaycheck=jetstream",
            "-p",
            "127.0.0.1::4222",
            "-p",
            "127.0.0.1::8222",
            IMAGE,
            "-js",
            "-m",
            "8222",
        ]
    )
    try:
        client = _published(name, "4222")
        monitor = _published(name, "8222")
        version = _wait_version(monitor, name)
        yield Running(f"nats://127.0.0.1:{client}", version)
    finally:
        _docker(["rm", "-f", name], check=False)
