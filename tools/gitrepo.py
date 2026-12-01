"""Real git repositories for the tools' tests."""

import os
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

TOOLS = Path(__file__).resolve().parent

ENV = {k: v for k, v in os.environ.items() if not k.startswith(("GIT_", "GITLEAKS_")) and k != "REPO"}
ENV |= {"GIT_CONFIG_GLOBAL": os.devnull, "GIT_CONFIG_NOSYSTEM": "1"}


class Repo:
    def __init__(self, path: Path):
        self.path = path
        if not path.exists():
            subprocess.run(["git", "init", "-q", "-b", "main", path], env=ENV, check=True)
        self.git("config", "user.name", "Mono Tester")
        self.git("config", "user.email", "mono@example.invalid")

    def git(self, *args, env=None, stdin=None) -> str:
        done = subprocess.run(
            ["git", *args], cwd=self.path, env=ENV | (env or {}), input=stdin,
            check=True, capture_output=True, text=True, errors="surrogateescape",
        )
        return done.stdout.strip()

    def write(self, name: str, content="content\n") -> None:
        path = self.path / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(content)

    def commit(self, message: str, files=None, env=None) -> str:
        for name, content in (files or {}).items():
            self.write(name, content)
            self.git("add", "--", name)
        self.git("commit", "-q", "--allow-empty", "-m", message, env=env)
        return self.git("rev-parse", "HEAD")

    def lines(self, *args) -> list[str]:
        return self.git(*args).splitlines()

    def clone(self, path: Path) -> "Repo":
        subprocess.run(["git", "clone", "-q", self.path, path], env=ENV, check=True)
        return Repo(path)


class RepoTest(unittest.TestCase):
    def setUp(self):
        # The space catches unquoted paths in the shell scripts.
        self.tmp = Path(tempfile.mkdtemp(prefix="mono tools ")).resolve()
        self.addCleanup(shutil.rmtree, self.tmp)

    def run_tool(self, command: list, cwd: Path, env=None) -> subprocess.CompletedProcess:
        return subprocess.run(
            command, cwd=cwd, env=ENV | (env or {}),
            capture_output=True, text=True, errors="surrogateescape",
        )
