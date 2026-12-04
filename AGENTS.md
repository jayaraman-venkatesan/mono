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

Run the tool tests from the repository root. They need Python 3.11 or later, Git 2.39 or later, Perl and gitleaks 8.30.1.

```sh
python3 -m unittest discover -s tools -v
```

Claude Code installs the pstack plugin from `cursor/plugins` for this repository, through `.claude/settings.json`. Trust the folder when Claude Code asks.

`docs/architecture.md` holds the design.
