#!/usr/bin/env bash
# Builds and runs the HGEN pilot tests inside the same capped systemd user unit
# required by the pilot. Refuses to bypass when systemd-run is unavailable.
set -euo pipefail
repo=$(cd "$(dirname "$0")/../.." && pwd)
if ! command -v systemd-run >/dev/null 2>&1 || ! systemd-run --user --wait --pipe --collect /bin/true >/dev/null 2>&1; then
  echo "FAIL: systemd-run --user is unavailable; refusing to bypass resource limits." >&2
  exit 1
fi

# run.sh must never start a workload outside a compliant service cgroup, even
# if a caller fakes all guard environment variables.
outside=$(mktemp -d "${TMPDIR:-/tmp}/hgen-outside.XXXXXX")
trap 'rm -rf -- "$outside"' EXIT
chmod 700 "$outside"
mkdir -p "$outside/hgen"
chmod 700 "$outside/hgen"
if HGEN_ROOT="$outside/hgen" TMPDIR="$outside" DOTNET_PROCESSOR_COUNT=1 \
    bash "$repo/backend/hgen-pilot/run.sh" >"$outside/out" 2>&1; then
  echo "FAIL: run.sh launched outside the guarded service cgroup" >&2
  exit 1
fi
if [[ -e "$outside/hgen/pgdata" || -e "$outside/hgen/s" ]]; then
  echo "FAIL: run.sh created workload state before cgroup verification" >&2
  exit 1
fi
rm -rf -- "$outside"
trap - EXIT

exec systemd-run --user --wait --pipe --collect \
  -p CPUQuota=50% -p MemoryMax=1536M -p TasksMax=64 \
  --property=Environment=DOTNET_PROCESSOR_COUNT=1 \
  --property=Environment=DOTNET_CLI_TELEMETRY_OPTOUT=1 \
  --property=Environment=DOTNET_NOLOGO=1 \
  --property=Environment=TMPDIR="${TMPDIR:-/tmp}" \
  /bin/bash "$repo/backend/tests/HgenPilot/run.sh"
