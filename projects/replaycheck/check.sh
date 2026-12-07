#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
python -m venv .venv
.venv/bin/pip install --disable-pip-version-check pytest==8.3.5 duckdb==2.0.1 nats-py==2.12.0
root="$PWD/.dotnet"
if ! { "$root/dotnet" --list-sdks || dotnet --list-sdks; } 2>/dev/null | grep -q '^10\.0\.404'; then
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o .dotnet-install.sh
  bash .dotnet-install.sh --version 10.0.404 --install-dir "$root"
fi
if [ -x "$root/dotnet" ]; then
  export DOTNET_ROOT="$root"
  export PATH="$DOTNET_ROOT:$PATH"
fi
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
exec .venv/bin/python -m pytest -s tests
