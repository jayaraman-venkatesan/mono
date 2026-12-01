#!/usr/bin/env bash
# Usage: import.sh <owner/repo | URL | absolute path> <prefix> <default-branch>
#
# Rewrites the source history into <prefix> and merges it into the current branch.
# A URL or path source needs REPO=owner/repo, which qualifies bare #N in its messages.
# Accepted scan findings go into .gitleaksignore, by fingerprint.
set -euo pipefail
export LC_ALL=C

die() {
  echo "import: $*" >&2
  exit 1
}

[ $# -eq 3 ] || die "usage: import.sh <owner/repo | URL | absolute path> <prefix> <default-branch>"
source=$1
prefix=$2
branch=$3
tools=$(cd "$(dirname "$0")" && pwd)

prefix_re='^(site|projects/[a-z0-9][a-z0-9-]*)$'
if ! [[ $prefix =~ $prefix_re ]] || [ "$prefix" = projects/site ]; then
  die "prefix must be site or projects/<id>, got '$prefix'"
fi
id=${prefix#projects/}

repo_re='^[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9._-]+$'
url=$source
if [[ $source =~ $repo_re ]]; then
  REPO=$source
  url=https://github.com/$source.git
fi
[[ ${REPO:-} =~ $repo_re ]] || die "a URL or path source needs REPO=owner/repo"

cd "$(git rev-parse --show-toplevel)"
[ -z "$(git status --porcelain --untracked-files=normal)" ] || die "the worktree is dirty"

work=$(mktemp -d "${TMPDIR:-/tmp}/import.XXXXXX")
trap 'rm -rf -- "${work:?}"' EXIT
original=$work/original.git
rewritten=$work/rewritten.git

git clone -q --mirror -- "$url" "$original"
source_sha=$(git -C "$original" rev-parse -q --verify "refs/heads/$branch^{commit}") ||
  die "$source has no branch $branch"
"$tools/scan.sh" "$original" || die "the secret scan did not pass, so nothing was imported"

git clone -q --bare "$original" "$rewritten"
export REPO PREFIX=$prefix MSG_FILTER=$tools/msg_filter.pl FILTER_BRANCH_SQUELCH_WARNING=1
(
  cd "$rewritten"
  git filter-branch \
    --index-filter 'git read-tree --empty && git read-tree --prefix="$PREFIX/" "$GIT_COMMIT"' \
    --msg-filter 'perl "$MSG_FILTER"' \
    -- --branches
) >"$work/filter.log" 2>&1 || {
  cat "$work/filter.log" >&2
  die "git filter-branch failed"
}

people() {
  git -C "$1" log --branches --date=raw --format='%an|%ae|%ad|%cn|%ce|%cd' | sort
}
tip=$(git -C "$rewritten" rev-parse "refs/heads/$branch")
commits=$(git -C "$original" rev-list --count "refs/heads/$branch")
branch_commits=$(git -C "$original" rev-list --count --branches)
[ "$(git -C "$rewritten" rev-parse "$tip:$prefix")" = "$(git -C "$original" rev-parse "$source_sha^{tree}")" ] ||
  die "the rewritten tree differs from the source"
[ "$(git -C "$rewritten" rev-list --count "$tip")" = "$commits" ] ||
  die "the rewritten $branch has a different commit count"
[ "$(git -C "$rewritten" rev-list --count --branches)" = "$branch_commits" ] ||
  die "the rewritten branches have a different commit count"
[ "$(people "$rewritten")" = "$(people "$original")" ] ||
  die "an author, committer or date changed"

git fetch -q --no-tags --no-write-fetch-head "$rewritten" "refs/heads/$branch"
if [ -e "$prefix" ] || git cat-file -e "HEAD:$prefix" 2>/dev/null; then
  # An empty first commit has the same SHA under every prefix, so a shared commit alone proves nothing.
  shared=$(git merge-base HEAD "$tip") && git cat-file -e "$shared:$prefix" 2>/dev/null ||
    die "$prefix exists and was not imported from $source"
fi
git fetch -q --no-tags --no-write-fetch-head --prune "$rewritten" "+refs/heads/*:refs/import/$id/*"

echo "$REPO@$source_sha: $commits commits on $branch, $branch_commits across branches, rewritten as $tip"
if git merge-base --is-ancestor "$tip" HEAD; then
  echo "no-op: $prefix already has this history"
  exit 0
fi
git merge -q --no-ff --allow-unrelated-histories "$tip" \
  -m "chore($(git rev-parse --abbrev-ref HEAD)): import $REPO@$source_sha into $prefix"
