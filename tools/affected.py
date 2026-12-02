"""Print the projects a change can affect, as GitHub Actions step outputs.

Usage: affected.py [base]
"""

import json
import os
import re
import subprocess
import sys
import tomllib
from collections import defaultdict
from collections.abc import Iterable
from dataclasses import dataclass
from graphlib import CycleError, TopologicalSorter
from pathlib import Path

CODE_KINDS = ("native", "imported", "snapshot")
CI_VALUES = ("mise", "workflow", "none")
# Ids become GitHub job names and workflow file names.
ID = re.compile(r"[a-z0-9][a-z0-9-]*")


class ManifestError(ValueError):
    pass


@dataclass(frozen=True)
class Project:
    id: str
    ci: str
    depends_on: tuple[str, ...]


@dataclass(frozen=True)
class Selection:
    all: list[str]
    mise: list[str]


def parse(manifest: Path) -> Project:
    project_id = manifest.parent.name
    where = f"projects/{project_id}/project.toml"
    if not ID.fullmatch(project_id):
        raise ManifestError(f"{where}: id must match {ID.pattern}")
    try:
        data = tomllib.loads(manifest.read_text(encoding="utf-8"))
    except ValueError as error:
        raise ManifestError(f"{where}: {error}") from error

    if data.get("kind") == "writeup":
        for field in ("ci", "depends_on"):
            if field in data:
                raise ManifestError(f"{where}: a writeup cannot have {field}")
        return Project(project_id, "none", ())

    for field, allowed in (("kind", CODE_KINDS), ("ci", CI_VALUES)):
        if field not in data:
            raise ManifestError(f"{where}: {field} is missing")
        if data[field] not in allowed:
            raise ManifestError(f"{where}: {field} is {data[field]!r}, expected one of {', '.join(allowed)}")
    depends_on = data.get("depends_on", [])
    if not isinstance(depends_on, list) or not all(isinstance(d, str) for d in depends_on):
        raise ManifestError(f"{where}: depends_on must be a list of project ids")
    return Project(project_id, data["ci"], tuple(depends_on))


def load(projects_dir: Path) -> dict[str, Project]:
    projects = {p.id: p for p in map(parse, sorted(projects_dir.glob("*/project.toml")))}
    for project in projects.values():
        for dependency in project.depends_on:
            if dependency not in projects:
                raise ManifestError(
                    f"projects/{project.id}/project.toml: depends_on names unknown project {dependency!r}")
    try:
        TopologicalSorter({p.id: p.depends_on for p in projects.values()}).prepare()
    except CycleError as error:
        raise ManifestError(f"depends_on has a cycle: {' -> '.join(error.args[1])}") from error
    return projects


def workflow_projects(name: str) -> Iterable[str]:
    stem = name.removesuffix(".yml")
    if stem.startswith("project-"):
        yield stem.removeprefix("project-")
    words = stem.split("-")
    for end in range(1, len(words)):
        yield "-".join(words[:end])


def select(projects: dict[str, Project], changed: Iterable[str] | None) -> Selection:
    """Select from changed paths. None means the change is unknown and selects everything."""
    touched: set[str] = set()
    named: set[str] = set()
    everything = changed is None
    for path in changed or ():
        match path.split("/"):
            case ["projects", _, "page.md"] | ["projects", _, "media", _, *_]:
                pass
            case ["projects", project, _, *_]:
                touched.add(project)
            case [".github", "workflows", "ci.yml"] | ["tools", _, *_]:
                everything = True
            case [".github", "workflows", name] if name.endswith(".yml"):
                named.update(workflow_projects(name))

    dependents = defaultdict(list)
    for project in projects.values():
        for dependency in project.depends_on:
            dependents[dependency].append(project.id)
    queue = list(touched)
    while queue:
        for dependent in dependents[queue.pop()]:
            if dependent not in touched:
                touched.add(dependent)
                queue.append(dependent)

    picked = projects.keys() if everything else projects.keys() & (touched | named)
    selected = sorted(p for p in picked if projects[p].ci != "none")
    return Selection(selected, [p for p in selected if projects[p].ci == "mise"])


def git(*args: str) -> subprocess.CompletedProcess:
    return subprocess.run(["git", *args], capture_output=True)


def changed_files(base: str) -> list[str] | None:
    """Paths changed since the merge base with HEAD, or None when there is no usable base."""
    merge_base = git("merge-base", "--", base, "HEAD")
    if merge_base.returncode != 0:
        return None
    diff = git("diff", "--name-only", "-z", "--no-renames", "--ignore-submodules=none",
               merge_base.stdout.decode().strip(), "HEAD")
    diff.check_returncode()
    return [os.fsdecode(path) for path in diff.stdout.split(b"\0") if path]


def main() -> None:
    os.chdir(os.fsdecode(git("rev-parse", "--show-toplevel").stdout).rstrip("\n"))
    try:
        projects = load(Path("projects"))
    except ManifestError as error:
        sys.exit(f"affected: {error}")
    selection = select(projects, changed_files(sys.argv[1] if len(sys.argv) > 1 else ""))
    print(f"all={json.dumps(selection.all)}")
    print(f"mise={json.dumps(selection.mise)}")


if __name__ == "__main__":
    main()
