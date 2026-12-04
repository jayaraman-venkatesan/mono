#!/usr/bin/env bash
# Usage: publish-site.sh <dist> <pages repository URL> <source commit>
#
# Replaces everything in the Pages repository with the built site, so nothing from an older site survives.
set -euo pipefail

[ $# -eq 3 ] || { echo "usage: publish-site.sh <dist> <pages repository URL> <source commit>" >&2; exit 1; }
dist=$1
url=$2
sha=$3
[[ $sha =~ ^[0-9a-f]{40}$ ]] || { echo "publish: '$sha' is not a commit id" >&2; exit 1; }
[ -f "$dist/index.html" ] || { echo "publish: $dist has no index.html" >&2; exit 1; }
dist=$(cd "$dist" && pwd)

work=$(mktemp -d "${TMPDIR:-/tmp}/publish.XXXXXX")
trap 'rm -rf -- "${work:?}"' EXIT

git clone -q --depth 1 -- "$url" "$work/pages"
cd "$work/pages"
git rm -q -r --ignore-unmatch -- .
cp -R "$dist/." .
# Pages would otherwise run Jekyll, which drops folders that start with an underscore, such as _astro.
touch .nojekyll
printf '{"sha": "%s"}\n' "$sha" >build.json
git add -A

if git diff --cached --quiet; then
  echo "publish: the site is unchanged"
  exit 0
fi
git -c user.name="mono publisher" -c user.email="mono-publisher@users.noreply.github.com" \
  commit -q -m "publish mono@$sha"
git push -q origin HEAD
echo "publish: published mono@$sha"
