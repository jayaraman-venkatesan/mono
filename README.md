# mono

One repository for my portfolio projects, in any language, and the site that explains them.

## Layout

```text
projects/<id>/   one project: project.toml, page.md, media/, and its own code and lockfiles
site/            the portfolio site
tools/           affected-project selection, the CI gate, and the history importer
docs/            design
```

Each project keeps its own build. The root has no workspace or lockfile. [The architecture document](docs/architecture.md) describes the design and the delivery plan.

## Add a project

1. Choose an id from lowercase letters, digits, and hyphens.
2. Create `projects/<id>/project.toml`. The manifest table in the architecture document lists the fields.
3. Create `projects/<id>/page.md`.
4. For a project with code, set `ci`:
   - For `ci = "mise"`, add a `mise.toml` with a `check` task.
   - For `ci = "workflow"`, add `.github/workflows/project-<id>.yml` and the job below to `ci.yml`. List the job under the gate's `needs`.
   - For `ci = "none"`, add nothing.

```yaml
  project-<id>:
    needs: select
    if: contains(fromJSON(needs.select.outputs.all), '<id>')
    uses: ./.github/workflows/project-<id>.yml
```

## Import an existing repository

```sh
tools/import.sh <owner>/<repo> projects/<id> <default-branch>
```

The script rewrites the full history into the folder and merges it into the current branch. It stops when the secret scan finds anything in the source history. To accept a reviewed false positive, commit the `object:rule:line` that the scan prints to `tools/accepted-findings.txt`.

A second run changes nothing. When the source has new commits, a run merges them. When they conflict with local changes, resolve the conflict and commit, and then run the script again.

Merge the import pull request with **Create a merge commit**.
