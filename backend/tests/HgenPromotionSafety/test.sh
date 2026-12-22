#!/usr/bin/env bash
# Focused HGEN promotion safety tests inside the strict capped systemd user unit.
set -euo pipefail
cd "$(dirname "$0")"
if ! command -v systemd-run >/dev/null 2>&1 || ! systemd-run --user --wait --pipe --collect /bin/true >/dev/null 2>&1; then
  echo "FAIL: systemd-run --user is unavailable; refusing to bypass resource limits." >&2
  exit 1
fi

read -r load1 _ < /proc/loadavg
if ! awk -v l="$load1" 'BEGIN { exit !(l <= 3) }'; then
  echo "FAIL: load1 $load1 exceeds 3; defer heavy checks." >&2
  exit 1
fi
mem_kb=$(awk '/^MemAvailable:/ { print $2 }' /proc/meminfo)
if (( mem_kb < 3670016 )); then
  echo "FAIL: available RAM $((mem_kb / 1024)) MiB is below 3.5 GiB; defer heavy checks." >&2
  exit 1
fi

tmp=${TMPDIR:-/tmp}
exec systemd-run --user --wait --pipe --collect \
  -p CPUQuota=25% -p MemoryMax=768M -p TasksMax=64 \
  --property=Environment=DOTNET_PROCESSOR_COUNT=1 \
  --property=Environment=DOTNET_CLI_TELEMETRY_OPTOUT=1 \
  --property=Environment=DOTNET_NOLOGO=1 \
  --property=Environment=TMPDIR="$tmp" \
  /bin/bash "$PWD/run.sh"
