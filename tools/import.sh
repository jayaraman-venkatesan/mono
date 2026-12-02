#!/usr/bin/env bash
# Usage: import.sh <owner/repo | URL | absolute path> <prefix> <default-branch>
#
# Rewrites the source history into <prefix> and merges it into the current branch.
# A URL or path source needs REPO=owner/repo, which qualifies bare #N in its messages.
# Accepted scan findings go into accepted-findings.txt.
set -euo pipefail
export LC_ALL=C GIT_NO_REPLACE_OBJECTS=1

die() {
  echo "import: $*" >&2
  exit 1
}

without_user_config() {
  unset GIT_CONFIG_COUNT GIT_CONFIG_PARAMETERS
  export GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1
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

top=$(git rev-parse --show-toplevel)
cd "$top"
committer=$(git var GIT_COMMITTER_IDENT) || die "git has no committer identity"
changes=$(without_user_config && git status --porcelain --untracked-files=normal) || die "git status failed"
[ -z "$changes" ] || die "the worktree is dirty"

if [ "$prefix" != site ] && [ "$(git cat-file -t HEAD:projects 2>/dev/null || echo tree)" != tree ]; then
  die "projects is not a folder"
fi

# An imported message can hold the same trailers, but a record also has its tip as the second parent.
trailer() {
  echo "%(trailers:key=$1,valueonly,separator=%x2C)"
}
imports=$(without_user_config && git log --topo-order --min-parents=2 --max-parents=2 \
  --format="%P $(trailer Import-Prefix) $(trailer Import-Tip) $(trailer Import-Repo)")
last=$(awk -v prefix="$prefix" '$3 == prefix && $4 == $2 && !n++ {print $4, $5}' <<<"$imports")
read -r last_tip last_repo <<<"$last"
if [ -n "$last_tip" ]; then
  [ "$last_repo" = "$REPO" ] || die "$prefix was imported from $last_repo, not from $REPO"
  git cat-file -e "HEAD:$prefix" 2>/dev/null ||
    die "$prefix was imported and then removed, so importing it again needs a decision by hand"
elif [ -e "$prefix" ] || git cat-file -e "HEAD:$prefix" 2>/dev/null; then
  die "$prefix exists and no import of it is recorded"
fi

work=$(mktemp -d "${TMPDIR:-/tmp}/import.XXXXXX")
trap 'rm -rf -- "${work:?}"' EXIT
original=$work/original.git
rewritten=$work/rewritten.git

git clone -q --mirror --reject-shallow -- "$url" "$original"
without_user_config
source_sha=$(git -C "$original" rev-parse -q --verify "refs/heads/$branch^{commit}") ||
  die "$source has no branch $branch"
encodings=$(git -C "$original" log --branches --format=%e)
[ -z "$encodings" ] || die "a source commit has an encoding header, which rewriting would drop"
python3 "$tools/scan.py" "$original" || die "the secret scan did not pass, so nothing was imported"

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
people_before=$(people "$original")
people_after=$(people "$rewritten")
[ "$(git -C "$rewritten" rev-parse "$tip:$prefix")" = "$(git -C "$original" rev-parse "$source_sha^{tree}")" ] ||
  die "the rewritten tree differs from the source"
[ "$(git -C "$rewritten" rev-list --count "$tip")" = "$commits" ] ||
  die "the rewritten $branch has a different commit count"
[ "$(git -C "$rewritten" rev-list --count --branches)" = "$branch_commits" ] ||
  die "the rewritten branches have a different commit count"
[ "$people_after" = "$people_before" ] ||
  die "an author, committer or date changed"
[ -z "$last_tip" ] || git -C "$rewritten" merge-base --is-ancestor "$last_tip" "$tip" 2>/dev/null ||
  die "$REPO was rewritten since its last import into $prefix"

fetch_branches() {
  git fetch -q --no-tags --no-write-fetch-head --prune "$rewritten" "+refs/heads/*:refs/import/$id/*"
}
echo "$REPO@$source_sha: $commits commits on $branch, $branch_commits across branches, rewritten as $tip"
git fetch -q --no-tags --no-write-fetch-head "$rewritten" "refs/heads/$branch"
if [ -n "$last_tip" ] && git merge-base --is-ancestor "$tip" HEAD; then
  fetch_branches
  echo "no-op: $prefix already has this history"
  exit 0
fi

name=${committer%% <*}
email=${committer#*<}
email=${email%%>*}
export GIT_AUTHOR_NAME=$name GIT_AUTHOR_EMAIL=$email GIT_COMMITTER_NAME=$name GIT_COMMITTER_EMAIL=$email
undo() {
  git merge --abort
  die "$1, so nothing was imported"
}
# A hook could change the imported files. Rename detection would apply this project's changes to a similar file in another project. Git 2.39 turns it off
# for the recursive strategy only.
conflict=
git -c core.hooksPath=/dev/null merge -q --no-commit --no-ff --no-log -s recursive -X no-renames --allow-unrelated-histories "$tip" \
  -m "chore($(git rev-parse --abbrev-ref HEAD)): import $REPO@$source_sha into $prefix" \
  -m "Import-Repo: $REPO
Import-Prefix: $prefix
Import-Source: $source_sha
Import-Tip: $tip" >"$work/merge.log" 2>&1 || conflict=1
git rev-parse -q --verify MERGE_HEAD >/dev/null || {
  cat "$work/merge.log" >&2
  die "git merge could not start, so nothing was imported"
}
outside=$(git diff --cached --name-only --no-renames --ignore-submodules=none HEAD -- ":(top,exclude)$prefix") ||
  undo "git diff failed"
[ -z "$outside" ] || undo "the merge would change files outside $prefix"
if [ -n "$conflict" ]; then
  cat "$work/merge.log" >&2
  die "the update of $prefix conflicts with local changes to
$(git diff --name-only --diff-filter=U)
Resolve them, git add them and run git commit --no-edit, or run git merge --abort. Then run import.sh again."
fi
git -c core.hooksPath=/dev/null commit -q --no-edit || undo "git commit failed"
fetch_branches
