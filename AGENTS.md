# Rules for agents

- Write the failing test first, watch it fail, then implement.
- Name branches `feature/<short-description>`, `bug/<short-description>` or `refactor/<short-description>`.
- Write commit messages as `type(branch): what happened`, for example `feat(feature/add-auth): add JWT validation`. The types are `feat`, `fix`, `refactor`, `test`, `docs` and `chore`.
- Do not commit or push unless the owner asks for it.
- Merge an import pull request with a merge commit. A squash or a rebase destroys the imported history.
- Never commit a secret, and never name one in a message or a document.
- Review a finding before you add it to `tools/accepted-findings.txt`, and say in a comment why it is not a secret.
- Keep builds inside `projects/<id>/`. Do not add a workspace, lockfile or SDK pin at the root.
- A project with `ci = "workflow"` has a job named `project-<id>` in `ci.yml`. Every job in `ci.yml` is listed under the gate's `needs`.

## Who merges

An AI agent is a cloud coding agent or a bot that launches one. The repo owner is Jayaraman Venkatesan, `@jayaraman-venkatesan`.

- An AI agent may create a branch, push to a branch it created, and open a pull request. The earlier rule against committing or pushing unless the owner asks still applies.
- Do not do these:
  - Merge a pull request.
  - Push to `main`.
  - Force-push a shared branch. A shared branch is `main`, a branch the agent did not create, or a branch someone else has committed to.
  - Change branch protection.
  - Edit the CI gate so a review is skipped or a failing check passes.
- Jayaraman Venkatesan merges.
- Lab Eng Lead is the lab engineering-lead bot and the only AI agent that may merge. Lab Eng Lead may merge only when every condition in this list holds.
  - Lab Eng Lead opened that pull request.
  - The diff qualifies, by the last paragraph of Not in scope.
  - The `gate` job is green on the pull request head.
  - Lab Eng Lead verified the change against the real artifact. The check used the pull request head commit. The artifact is a changed file in the pull request, or the CI output built from that file. A summary of the change is not the artifact.
- This exception does not allow a push to `main`, a force-push, or a change to branch protection or the CI gate.
- State in the pull request body that an AI agent generated the change. When a tracking item exists, link it in the body.

Apply Not in scope before the docs-only and gardening-only tests.

### Docs-only

A changed line is docs-only when one of these tests passes.

- Both are true. The file name is not `AGENTS.md`. The file name is `README`, or the file name ends with `.md` or `.mdx`.
- The line is a comment or a docstring, and every executable line in the hunk stays as it was. A docstring is not an executable line. A line that was executable and is now a comment fails this test. A blank line added or removed next to that comment or docstring passes this test.

### Gardening-only

A changed line is gardening-only when one of these tests passes.

- The line is a semver-compatible dependency bump, and all of these are true:
  - The file name is `package.json`, `package-lock.json`, `pnpm-lock.yaml`, `yarn.lock`, `requirements.txt`, `pyproject.toml`, `poetry.lock`, `Pipfile`, `Pipfile.lock`, `Cargo.toml`, `Cargo.lock`, `go.mod`, `go.sum`, `packages.lock.json`, `Directory.Packages.props`, or `mise.toml`. A file whose name starts with `requirements-` and ends with `.txt` is also a dependency file. A file whose name ends with `.csproj` is also a dependency file.
  - The line changes a version, an integrity hash, or a resolved URL for the same package. The package name and the URL host stay the same. No script changes, and no field other than the version, the integrity hash, or the resolved URL changes.
  - Strip at most one leading marker from the old version and from the new version. The marker is the longest of `>=`, `<=`, `^`, `~`, `>`, `<`, `=`, and `v`.
  - The rest of each version is `MAJOR.MINOR.PATCH`. A leftover marker, hyphen, or plus sign means the line is not gardening.
  - `MAJOR` is an integer greater than 0, and both versions have that same `MAJOR`.
- The line is a lint or format fix. The edit is whitespace, a line break, a change of quote style, a trailing comma, or a change of import order. Program behavior stays the same. A format fix in `.github/workflows/ci.yml` is not gardening.
- The line deletes code, and no remaining file refers to the deleted symbol. Deleting an exported name, a command, a route, or a public file format is not gardening.
- The line is a typo fix in a comment, a docstring, or a markdown file whose name is not `AGENTS.md`. A typo fix in a string, a name, a URL, or an executable line is not gardening.
- The line is a CI cleanup. The path is a workflow file other than `.github/workflows/ci.yml`, and the line is a comment or a display `name` value. The diff does not change a job id, a step id, a `needs` list, a job or step `if`, a `run` command, `continue-on-error`, permissions, or branch protection.

### Not in scope

A diff that matches this list does not qualify. Check the list before the tests above.

- The diff changes library behavior or application behavior.
- The diff changes a public API. A public API is a name, a signature, a command, an HTTP route, or a file format that code outside the changed project can call or read.
- The diff changes which checks run, or whether a failure blocks the gate.
- The diff changes branch protection or `.github/workflows/ci.yml`.
- The diff changes a file named `AGENTS.md`.

A diff qualifies only when both are true. The diff does not match the list above. Every changed line is docs-only, or every changed line is gardening-only. A mix of the two tests does not qualify. When a test needs a guess, the line fails that test. When the diff does not qualify, or any merge condition above is false, Lab Eng Lead does not merge.

Run the tool tests from the repository root. They need Python 3.11 or later, Git 2.39 or later, Perl and gitleaks 8.30.1.

```sh
python3 -m unittest discover -s tools -v
```

Claude Code installs the pstack plugin from `cursor/plugins` for this repository, through `.claude/settings.json`. Trust the folder when Claude Code asks.

`docs/architecture.md` holds the design.
