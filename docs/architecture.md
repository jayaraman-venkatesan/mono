# Architecture and delivery plan

Goal: one repository for portfolio projects in any language, with a site in the same repository that explains them. Existing repositories are ported first.

Evidence labels: **measured** means it was run, **checked** means it was read from the API or the code, **unproven** means a PR below must prove it.

## Layout

```text
.github/workflows/   ci.yml, site-deploy.yml, project-<id>.yml, natsdeck-{desktop,release}.yml
projects/<id>/       project.toml, page.md, media/, and the project's own code, lockfiles and LICENSE
site/                the Astro portfolio
tools/               affected.py, gate.py, scan.sh, import.sh, and their tests
```

The root has no lockfile, workspace, `global.json` or `Directory.Build.props`. Every project keeps its own build. NatsDeck keeps pnpm and Turborepo, the C# projects keep `dotnet`, and the Python projects keep theirs.

## Tools

| Need | Choice | Reason |
|---|---|---|
| Language versions, simple tasks | mise, per project | One small `mise.toml` covers any language. It also replaces the broken local Node. |
| Finding changed projects | `tools/affected.py`, Python standard library | Prefix lookup plus reverse dependencies, O(files + projects + edges). |
| Complex builds | The project's existing GitHub workflow | These already pass. Rewriting them adds risk for no gain. |

Rejected:

- `mise --affected`: mise treats NatsDeck's inner packages as separate projects and its docs list no .NET provider (checked by one design run).
- moon: .NET support is unverified, and it adds a second task graph over Turborepo.
- Nx, Bazel and Pants: each build would need rewriting for a graph that has one edge.
- A root pnpm workspace: it ties unrelated lockfiles together.

## Project manifest

`project.toml` holds data and `page.md` holds prose. The project id is the directory name. The Zod schema in `site/src/content.config.ts` is the only schema. It is a union on `kind`, so a write-up cannot carry code fields.

| Field | native | imported | snapshot | writeup |
|---|---|---|---|---|
| `title`, `summary`, `status`, `publishedAt`, `technologies` | yes | yes | yes | yes |
| `draft` (default true), `featuredOrder`, `media`, `links` | yes | yes | yes | yes |
| `license`, `ci` (`mise`, `workflow`, `none`), `depends_on`, `demo` | yes | yes | yes | no |
| `repo`, `commit` (source) | no | yes | yes | no |
| `excluded` (scrubbed paths) | no | no | yes | no |
| `reason` (`team`, `coursework`, `private`), `teamSize` | no | no | no | yes |

```toml
# projects/natsdeck/project.toml
kind = "imported"
repo = "jayaraman-venkatesan/nats-ui"
commit = "<main SHA, printed by import.sh>"
title = "NatsDeck"
summary = "An unofficial desktop and web GUI for NATS and JetStream."
status = "active"
publishedAt = 2026-11-16
technologies = ["TypeScript", "Electron", "NATS"]
license = "MIT"
ci = "workflow"
```

A new write-up costs two files. A new simple project costs those two files, a `mise.toml` and its code. Neither edits a shared file. A project with a complex build also adds one workflow and one job in `ci.yml`.

## Site

Astro loads `../projects/*/project.toml` and `page.md` and renders them beside the existing case studies. Existing URLs stay. "View source" links appear only after the repository is public. No full-history project has a browser-only demo today (checked), so the demo frame is built with the first project that qualifies. Until then pages use screenshots and recordings.

## CI

`ci.yml` runs on every pull request and every push to `main`, with no path filter. `select` picks projects, their jobs run, and one `gate` job reports. The gate fails when a job fails or is cancelled, when selection fails, or when a selected project's job was skipped. Projects that were not selected never leave a check pending. Secret scanning and the site tests always run.

GitHub's free plan does not offer rulesets on private repositories (measured, HTTP 403). Until the flip the gate is advisory, and it depends on merging only green PRs.

NatsDeck's macOS and Windows jobs use the private Actions allowance at a higher rate. Desktop end-to-end runs stay manual until the flip.

## Imports

### Full history

`tools/import.sh` rewrites each commit into its folder with `git filter-branch`, which ships with Git. It also rewrites bare `#12` to `owner/repo#12`, so old messages never link to the wrong issue here.

Two methods were run on NatsDeck (measured):

| Check | Keep SHAs | Rewrite into folder |
|---|---|---|
| Final files identical to source | yes | yes |
| Commits shown by `git log -- projects/natsdeck` | 1 | 144 |
| Commits on main | not counted | 148 of 148 |
| Commits across branches | not run | 207 of 207 |
| Same SHAs on a second run | not applicable | yes |
| Authors and dates unchanged | not counted | yes |
| Bare `#N` lines left | not run | 0 of 52 |

Rewriting wins because visitors browse history by folder. Its cost is new commit SHAs, and `project.toml` records the source commit. Rewritten commits also lose their signatures, because a signature covers the original SHA. The originals keep theirs.

Tags stay in the source repository. Two projects can both have `v1.0.0`.

- A secret scan passes on the full source history before any push, because GitHub keeps `refs/pull/*` after a branch is deleted. `tools/scan.sh` adds two checks that gitleaks 8.30.1 lacks (measured). It scans what a merge commit itself changed, and it fails when Git cannot read the history. Commit messages are not scanned.
- `.gitleaksignore` accepts a false positive by fingerprint. A fingerprint names the commit, so a finding in a source needs two entries, one for the source commit and one for the rewritten commit that CI scans.
- `import.sh` merges only into a folder that does not exist or that came from the same source. A source with a rewritten history needs a decision by hand.
- Import PRs use **Create a merge commit**. A squash would destroy the history.
- payment-witness-lab imports `main` first. Its PR 20 branch then becomes a new PR with the same 7 commits.

### Snapshot

A `git archive` of one commit, minus listed exclusions, allowed only for sole authorship or a permitting license. Course starter code without a license becomes a write-up.

### Write-up

`project.toml`, `page.md` and media only. Used for team and private coursework.

## Sinkhorn

The submodule pin is the current head of sinkhorn-dotnet (measured), so removing the submodule causes no version change. The two projects become siblings. The lab's project references, solution file, content check and Docker build context change to the sibling path, and `depends_on` makes a library change run the lab's checks.

## Site deployment

The live site comes from `pages.yml` in the old repository, while that repository's legacy Pages build fails on the same push (checked). `site-deploy.yml` builds here, replaces the whole published tree, and adds `.nojekyll` and a `build.json` with the source SHA. That removes `pages.yml`, so one path remains. It then polls the live `build.json`. Rollback is a revert in the published repository, which is tagged `pre-mono` first. That repository stays active because archived repositories reject pushes.

## Gates before public

1. Secret scans pass over all refs, including `refs/pull/*`, issues, PR text and Actions logs.
2. Every project with code has a license, and third-party notices are kept.
3. Open issues are transferred first. GitHub blocks private-to-public transfers (reported by all three designs, not tested here).
4. The owner flips visibility. In the same hour a ruleset requires `gate` and the deploy key moves to an environment limited to `main`.

## Delivery sequence

Each PR starts with failing tests and merges only when its check holds.

| PR | Change | Depends on | Check |
|---|---|---|---|
| 1 | `affected.py`, `import.sh`, `ci.yml`, gate | none | Throwaway branches: failed or wrongly skipped is red, unselected is green. Import rerun is a no-op. |
| 2 | Import sinkhorn-dotnet, smallest history | 1 | Tree equal, path history visible on GitHub, local `dotnet test` passes |
| 3 | Import the site | 1 | 41 commits, tests pass, output matches the old build |
| 4 | Manifests, project pages, first write-up | 2, 3 | Invalid manifests fail, all old URLs work |
| 5 | Site deployment | 4 | Live `build.json` equals the SHA, old URLs return 200, rollback rehearsed |
| 6 | Import NatsDeck and its checks | 1 | 207 commits, job and test counts match the original |
| 7 | NatsDeck release and desktop workflows | 6 | Dry run passes and publishes nothing |
| 8 | Import sinkhorn-lab, drop the submodule | 2 | Compose end-to-end passes, a library edit selects the lab |
| 9 | Import payment-witness-lab main | 1 | Tree equal |
| 10 | Recreate PR 20 | 9 | 7 commits, smoke test passes |
| 11 | HybridRAG and agentic-blog-doc-generator | 4 | Trees equal, tests pass or the baseline is recorded |
| 12 | autoresearch-engine and pr-review-agent, as planned | 4 | Trees equal, pages render |
| 13 | Snapshots | 4 | File lists match, scan clean |
| 14 | Write-ups | 4 | No code present, no broken links |
| 15 | Public gates | all | Every gate above has evidence |

Each private original is archived after its import is verified. Public originals wait for the flip, so their pointers never lead to a private repository.

## Open risks

- mise on Windows, and Astro loading files from outside its root, are unproven until PRs 6 and 4.
- Whether a deploy-key push triggers Pages is unproven until PR 5. The fallback is a fine-grained token.
- Until the flip, any workflow on a pushed branch can read the deploy key.
- research-to-repo creates one repository per project and keeps its own registry. It will keep producing projects outside this repository until it is retargeted.

## How this plan was chosen

Three designs were written independently. All three chose one `ci.yml` without path filters with a single gate, native builds, a manifest per project, and sibling folders for Sinkhorn. Design 3 is the base because its selector needs no Node install, its gate catches skipped jobs, and its manifest union forbids invalid combinations. From design 2 it takes draft by default, the 7-commit PR 20 recreation and the `pre-mono` tag. From design 1 it takes the smallest real import first. Design 1's SHA-preserving import was rejected by the measurement above, and design 2's port of NatsDeck's CI to mise tasks was rejected because the existing workflows pass. No cross-vendor judge ran, because only Claude models were available.
