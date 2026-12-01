"""Scan everything that a range of history adds for secrets.

Usage: scan.py <repo> [base]

Reads each blob, commit message and tag message that base..HEAD adds, or that any ref reaches when base is
missing or unknown. Prints every finding as object:rule:line and a path, never the secret. The same
object:rule:line in accepted-findings.txt accepts a reviewed false positive.
"""

import codecs
import hashlib
import json
import os
import re
import subprocess
import sys
import tempfile
from collections.abc import Iterator
from pathlib import Path

CONFIG = Path(__file__).resolve().parent / "gitleaks.toml"
ACCEPTED = Path(__file__).resolve().parent / "accepted-findings.txt"
ENTRY = re.compile(r"(?:[0-9a-f]{40}|[0-9a-f]{64}):[a-z0-9-]+:[0-9]+")

ENV = {k: v for k, v in os.environ.items() if not k.startswith(("GIT_", "GITLEAKS_"))} | {
    "GIT_CONFIG_GLOBAL": os.devnull, "GIT_CONFIG_NOSYSTEM": "1", "GIT_NO_REPLACE_OBJECTS": "1",
    "GIT_GRAFT_FILE": os.devnull + "/none", "LC_ALL": "C",
}

# gitleaks skips a file that starts like a document, an archive or a program, but it reads images.
PREFIX = b"GIF\n"
# gitleaks cuts a longer file every 100,000 bytes or more, through any secret that lies there.
PIECE = 100_000 - len(PREFIX)
OVERLAP = 16_384

# The UTF-32 little-endian mark starts with the UTF-16 one.
ENCODINGS = ((codecs.BOM_UTF32_LE, "utf-32-le"), (codecs.BOM_UTF32_BE, "utf-32-be"),
             (codecs.BOM_UTF16_LE, "utf-16-le"), (codecs.BOM_UTF16_BE, "utf-16-be"))
# The gitleaks rule for key stores knows them by file name only.
PKCS12 = re.compile(rb"\x30(?:\x80|\x81.|\x82..|\x83...|\x84....)\x02\x01\x03\x30", re.DOTALL)
# gitleaks reports every short quoted password in these files, which is too much for any other file.
TERRAFORM = re.compile(r"\.(?:tf|hcl)$", re.IGNORECASE)
# import.sh qualifies issue numbers in messages, which must not change what a message is accepted as.
ISSUE_REPO = re.compile(rb"[A-Za-z0-9-]+/[\w.-]+(?=#\d)")


def git(repo: str, *args: str) -> bytes:
    return subprocess.run(["git", "-C", repo, *args], env=ENV, stdout=subprocess.PIPE, check=True).stdout


def revisions(repo: str, base: str) -> str:
    try:
        return git(repo, "rev-parse", "-q", "--verify", f"{base}^{{commit}}").decode().strip() + "..HEAD"
    except subprocess.CalledProcessError:
        return "--all"


def read_objects(repo: str, ids: list[str]) -> Iterator[tuple[str, str, bytes]]:
    with tempfile.TemporaryFile() as requests:
        requests.write("".join(f"{object_id}\n" for object_id in ids).encode())
        requests.seek(0)
        command = ["git", "-C", repo, "cat-file", "--batch"]
        with subprocess.Popen(command, env=ENV, stdin=requests, stdout=subprocess.PIPE) as reader:
            for object_id in ids:
                header = reader.stdout.readline().decode().split()
                if len(header) != 3 or header[0] != object_id:
                    sys.exit(f"scan: git could not read {object_id}")
                yield object_id, header[1], reader.stdout.read(int(header[2]))
                reader.stdout.read(1)
    if reader.returncode:
        raise subprocess.CalledProcessError(reader.returncode, command)


def readings(data: bytes) -> Iterator[bytes]:
    """The bytes as they are, then as UTF-8 when they can be UTF-16 or UTF-32."""
    yield data
    for mark, codec in ENCODINGS:
        if data.startswith(mark):
            # A stray byte misaligns the rest of a file, which another alignment then reads.
            for shift in range(len(mark)):
                yield data[len(mark) + shift:].decode(codec, "replace").encode()
            return
    if b"\0" in data:
        yield data.replace(b"\0", b"")


def pieces(text: bytes) -> Iterator[tuple[int, bytes]]:
    """Overlapping parts that gitleaks reads whole, each with the number of its first line."""
    start, line = 0, 1
    while True:
        end = start + PIECE
        yield line, text[start:end]
        if end >= len(text):
            return
        overlap = end - OVERLAP
        following = text.rfind(b"\n", overlap - OVERLAP, overlap) + 1 or overlap
        line += text.count(b"\n", start, following)
        start = following


def gitleaks(files: Path, size: int) -> list[dict]:
    report = files.parent / "report.json"
    command = ["gitleaks", "dir", "--config", CONFIG, "--ignore-gitleaks-allow", "--redact", "--exit-code", "0",
               "--no-banner", "--no-color", "--log-level", "info",
               "--report-format", "json", "--report-path", report, "."]
    done = subprocess.run(command, cwd=files, env=ENV, capture_output=True, text=True)
    scanned = re.search(r"scanned ~(\d+) bytes", done.stderr)
    if done.returncode or not scanned or int(scanned[1]) != size:
        sys.exit(f"{done.stderr}scan: gitleaks did not scan all {size} bytes")
    return json.loads(report.read_bytes())


def accepted() -> set[tuple[str, str, int]]:
    entries = set()
    for line in ACCEPTED.read_text().splitlines():
        entry = line.partition("#")[0].strip()
        if not entry:
            continue
        if not ENTRY.fullmatch(entry):
            sys.exit(f"scan: {ACCEPTED.name}: {entry!r} is not object:rule:line")
        object_id, rule, number = entry.split(":")
        entries.add((object_id, rule, int(number)))
    return entries


def main(repo: str, base: str = "") -> int:
    reviewed = accepted()
    if git(repo, "rev-parse", "--is-shallow-repository") != b"false\n":
        sys.exit("scan: a shallow repository does not hold the history to scan")
    listing = git(repo, "rev-list", "--objects", revisions(repo, base)).split(b"\n")[:-1]
    paths = dict(os.fsdecode(line).partition(" ")[::2] for line in listing)

    findings = set()
    messages = set()
    count = size = 0
    with tempfile.TemporaryDirectory(prefix="scan-") as tmp:
        files = Path(tmp) / "objects"
        files.mkdir()
        for object_id, kind, data in read_objects(repo, list(paths)):
            if kind == "tree":
                continue
            if kind != "blob":
                paths[object_id] = f"message of {kind} {object_id}"
                data = data.partition(b"\n\n")[2]
                digest = hashlib.sha1(data).digest()
                if digest in messages:
                    continue
                messages.add(digest)
                message_id = hashlib.sha1(ISSUE_REPO.sub(b"", data).strip()).hexdigest()
                paths[message_id] = paths[object_id]
                object_id = message_id
            elif PKCS12.match(data):
                findings.add((object_id, "pkcs12-file", 1))
            # Apart from the Terraform rule, no rule or allowlist of gitleaks may go by the real name.
            suffix = ".tf" if TERRAFORM.search(paths[object_id]) else ""
            for reading in readings(data):
                for line, piece in pieces(reading):
                    count += 1
                    size += (files / f"{object_id}-{line}-{count}{suffix}").write_bytes(PREFIX + piece)
        for finding in gitleaks(files, size) if size else []:
            object_id, line, _ = finding["File"].split("-")
            findings.add((object_id, finding["RuleID"], int(line) + finding["StartLine"] - 2))

    new = sorted(findings - reviewed)
    for object_id, rule, line in new:
        print(f"{object_id}:{rule}:{line}  {paths[object_id]}")
    print(f"scan: {len(new)} new findings, {len(findings) - len(new)} accepted")
    return bool(new)


if __name__ == "__main__":
    sys.stdout.reconfigure(errors="backslashreplace")
    try:
        sys.exit(main(*sys.argv[1:]))
    except (OSError, subprocess.CalledProcessError) as error:
        sys.exit(f"scan: {error}")
