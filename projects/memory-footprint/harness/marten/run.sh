#!/usr/bin/env bash
# One harness run: recorder, soak and benchmarks for one Marten, written to
# projects/memory-footprint/results/raw/<label>/ with the machine, OS, .NET and database it ran on.
#
# Usage: run.sh <label> [--quick] [--marten-source DIR]
#   --quick           smoke settings: fewer launches, iterations and soak seconds
#   --marten-source   a local Marten checkout (a fork); without it, the NuGet package 9.51.0
# Environment: SOAK_LAUNCHES and SOAK_SECONDS override the soak's defaults.
set -euo pipefail

usage() { echo "usage: $0 <label> [--quick] [--marten-source DIR]" >&2; exit 2; }

here="$(cd "$(dirname "$0")" && pwd)"
label="${1:-}"
[[ "$label" =~ ^[A-Za-z0-9][A-Za-z0-9._-]*$ ]] || usage
shift
quick=""
source_dir=""
while [ $# -gt 0 ]; do
  case "$1" in
    --quick) quick="--quick" ;;
    --marten-source) [ $# -ge 2 ] || usage; source_dir="$(cd "$2" && pwd)"; shift ;;
    *) usage ;;
  esac
  shift
done
if [ -n "$source_dir" ] && [ ! -f "$source_dir/src/Marten/Marten.csproj" ]; then
  echo "$source_dir/src/Marten/Marten.csproj not found" >&2
  exit 2
fi

if [ -n "$quick" ]; then
  mode=quick
  soak_launches="${SOAK_LAUNCHES:-2}"
  soak_seconds="${SOAK_SECONDS:-10}"
else
  mode=full
  soak_launches="${SOAK_LAUNCHES:-5}"
  soak_seconds="${SOAK_SECONDS:-60}"
fi

# Results are evidence: never overwrite a run.
out="$(cd "$here/../.." && pwd)/results/raw/$label"
if [ -e "$out" ]; then
  echo "$out exists; choose another label" >&2
  exit 1
fi

"$here/db.sh" start

# A clean build, so nothing from a run against another Marten selection survives in bin or obj.
rm -rf "$here/MartenHarness/bin" "$here/MartenHarness/obj"
dotnet build "$here/MartenHarness/MartenHarness.csproj" -c Release -p:MartenSource="$source_dir" -nologo -v quiet
harness=(dotnet "$here/MartenHarness/bin/Release/net10.0/MartenHarness.dll")

mkdir -p "$out"
started="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
"${harness[@]}" versions > "$out/versions.json"

dirty() { [ -n "$(git -C "$1" status --porcelain -- "${2:-.}")" ] && echo " (uncommitted changes)" || true; }
{
  echo "label: $label"
  echo "started: $started"
  echo "mode: $mode"
  echo "soak: $soak_launches launches of $soak_seconds s"
  echo "harness commit: $(git -C "$here" rev-parse HEAD)$(dirty "$here")"
  if [ -n "$source_dir" ]; then
    echo "marten: source $source_dir at $(git -C "$source_dir" rev-parse HEAD)$(dirty "$source_dir")"
  else
    echo "marten: NuGet package (see versions.json)"
  fi
  if [ "$(uname -s)" = Darwin ]; then
    echo "machine: $(sysctl -n hw.model), $(sysctl -n machdep.cpu.brand_string), $(sysctl -n hw.ncpu) cores, $(( $(sysctl -n hw.memsize) / 1073741824 )) GiB"
    echo "os: macOS $(sw_vers -productVersion) ($(sw_vers -buildVersion)), $(uname -srm)"
  else
    echo "machine: $(grep -m1 'model name' /proc/cpuinfo | cut -d: -f2- | xargs), $(nproc) cores, $(awk '/MemTotal/ {printf "%d GiB", $2 / 1048576}' /proc/meminfo)"
    echo "os: $(. /etc/os-release && echo "$PRETTY_NAME"), $(uname -srm)"
  fi
  echo "load average: $(uptime | sed 's/.*load averages*: //')"
  echo "dotnet sdk: $(dotnet --version)"
  echo "dotnet runtime: $(sed -n 's/.*"runtime": "\(.*\)".*/\1/p' "$out/versions.json")"
  echo "docker: $(docker version -f '{{.Server.Version}}')"
  "$here/db.sh" info
} > "$out/environment.txt"
cat "$out/environment.txt"

"${harness[@]}" record --out "$out/recorder.txt"
for i in $(seq 1 "$soak_launches"); do
  "${harness[@]}" soak --duration "$soak_seconds" --out "$out/soak-$i.json"
done
# BenchmarkDotNet finds the project to rebuild from the working directory.
(cd "$here" && "${harness[@]}" bench --out "$out" $quick)

echo "finished: $(date -u +%Y-%m-%dT%H:%M:%SZ)" >> "$out/environment.txt"
echo "wrote $out"
