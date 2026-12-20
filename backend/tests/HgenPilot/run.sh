#!/usr/bin/env bash
# Private-socket test harness. Run via backend/hgen-pilot/test.sh inside the capped unit.
set -euo pipefail
cd "$(dirname "$0")"
dotnet=${DOTNET:-}
if [[ -z "$dotnet" ]]; then
  if command -v dotnet >/dev/null 2>&1; then dotnet=dotnet
  elif [[ -x /home/ubuntu/.dotnet/dotnet ]]; then dotnet=/home/ubuntu/.dotnet/dotnet
  else echo "dotnet not found" >&2; exit 1; fi
fi
pg=$(pg_config --bindir)
root=$(mktemp -d "${TMPDIR:?}/hgen-tests.XXXXXX")
existing_pgdata=""
cleanup() {
  if [[ -n $existing_pgdata && -f "$existing_pgdata/postmaster.pid" ]]; then
    "$pg/pg_ctl" -D "$existing_pgdata" -m immediate -w stop >/dev/null 2>&1 || true
  fi
  if [[ -f "$root/data/postmaster.pid" ]]; then "$pg/pg_ctl" -D "$root/data" -m immediate -w stop >/dev/null 2>&1 || true; fi
  rm -rf -- "$root"
}
trap cleanup EXIT
"$pg/initdb" -D "$root/data" -U hgen_test -A trust --no-locale --no-sync >/dev/null
"$pg/pg_ctl" -D "$root/data" -l "$root/postgres.log" -o "-F -c shared_buffers=8MB -c max_connections=12 -c listen_addresses='' -c unix_socket_directories='$root' -c port=5432" -w start >/dev/null
"$dotnet" build HgenPilotTests.csproj -p:NuGetAudit=false --disable-build-servers -m:1 --nologo -v:q
"$dotnet" bin/Debug/net8.0/HgenPilotTests.dll "$root"

# run.sh fail-closed checks inside the compliant unit (no workload launched).
[[ -x ../../hgen-pilot/run.sh ]] || { echo "FAIL: run.sh not executable" >&2; exit 1; }
grep -q 'base_date=2023-12-19' ../../hgen-pilot/run.sh || { echo "FAIL: fixed pilot date default missing" >&2; exit 1; }
grep -q 'seed=20240101' ../../hgen-pilot/run.sh || { echo "FAIL: fixed pilot seed default missing" >&2; exit 1; }
if env -u HGEN_ROOT -u TMPDIR -u HGEN_GUARDED bash ../../hgen-pilot/run.sh >"$root/run-noroot.log" 2>&1; then
  echo "FAIL: run.sh accepted missing HGEN_ROOT" >&2; exit 1
fi
insecure="$root/hgen-insecure"; mkdir -p "$insecure"; chmod 755 "$insecure"
if HGEN_ROOT="$insecure" TMPDIR="$root" bash ../../hgen-pilot/run.sh >"$root/run-insecure.log" 2>&1; then
  echo "FAIL: run.sh accepted insecure HGEN_ROOT mode" >&2; exit 1
fi
if [[ -e "$insecure/pgdata" ]]; then echo "FAIL: run.sh created workload state on insecure root" >&2; exit 1; fi
outside_tmp="$root/other"; mkdir -p "$outside_tmp" "$root/hgen-outside"; chmod 700 "$root/hgen-outside"
if HGEN_ROOT="$root/hgen-outside" TMPDIR="$outside_tmp" bash ../../hgen-pilot/run.sh >"$root/run-outside.log" 2>&1; then
  echo "FAIL: run.sh accepted HGEN_ROOT outside TMPDIR" >&2; exit 1
fi
echo "PASS: run.sh refuses execution outside guard/cgroup and insecure roots"

# Existing PostgreSQL server refusal must not stop or replace the existing cluster.
existing_root="$root/hgen-existing"
mkdir -m 700 "$existing_root" "$existing_root/pgdata" "$existing_root/s"
"$pg/initdb" -D "$existing_root/pgdata" -U hgen -A trust --no-locale --no-sync >/dev/null
existing_pgdata="$existing_root/pgdata"
"$pg/pg_ctl" -D "$existing_pgdata" -l "$existing_root/dummy.log" \
  -o "-F -c listen_addresses='' -c unix_socket_directories='$existing_root/s' -c port=55432" -w start >/dev/null
existing_pid=$(head -n 1 "$existing_pgdata/postmaster.pid")
if HGEN_ROOT="$existing_root" TMPDIR="$root" DOTNET_PROCESSOR_COUNT=1 \
    bash ../../hgen-pilot/run.sh >"$root/run-existing.log" 2>&1; then
  echo "FAIL: run.sh accepted an existing PostgreSQL server" >&2; exit 1
fi
kill -0 "$existing_pid" 2>/dev/null || { echo "FAIL: run.sh stopped existing PostgreSQL PID $existing_pid" >&2; exit 1; }
[[ $(head -n 1 "$existing_pgdata/postmaster.pid" 2>/dev/null || true) == "$existing_pid" ]] ||
  { echo "FAIL: run.sh replaced existing PostgreSQL PID" >&2; exit 1; }
"$pg/pg_ctl" -D "$existing_pgdata" -m fast -w stop >/dev/null
existing_pgdata=""
echo "PASS: existing PostgreSQL refusal leaves server running untouched"

# Symlinked workload paths are rejected before any write/chmod/start, and external targets stay untouched.
for component in pgdata s exports dotnet-home postgres.log run.lock; do
  link_root="$root/hgen-link-$component"
  mkdir -m 700 "$link_root"
  target="$root/link-target-$component"
  if [[ $component == postgres.log || $component == run.lock ]]; then
    printf 'external-marker\n' > "$target"
    chmod 640 "$target"
    before_hash=$(sha256sum "$target")
    before_mode=$(stat -c '%a' "$target")
  else
    mkdir -m 750 "$target"
    printf 'external-marker\n' > "$target/keep"
    chmod 640 "$target/keep"
    before_hash=$(sha256sum "$target/keep")
    before_mode=$(stat -c '%a' "$target")
  fi
  ln -s "$target" "$link_root/$component"
  if HGEN_ROOT="$link_root" TMPDIR="$root" DOTNET_PROCESSOR_COUNT=1 \
      bash ../../hgen-pilot/run.sh >"$root/run-link-$component.log" 2>&1; then
    echo "FAIL: run.sh accepted symlinked workload path $component" >&2; exit 1
  fi
  [[ -L "$link_root/$component" ]] || { echo "FAIL: symlink $component was replaced" >&2; exit 1; }
  for other in pgdata s exports dotnet-home postgres.log run.lock; do
    [[ $other == "$component" ]] && continue
    if [[ -e "$link_root/$other" || -L "$link_root/$other" ]]; then
      echo "FAIL: run.sh created workload path $other before rejecting symlink $component" >&2; exit 1
    fi
  done
  if [[ $component == postgres.log || $component == run.lock ]]; then
    [[ $(sha256sum "$target") == "$before_hash" && $(stat -c '%a' "$target") == "$before_mode" ]] ||
      { echo "FAIL: external target $component was touched" >&2; exit 1; }
  else
    [[ $(find "$target" -mindepth 1 -maxdepth 1 | wc -l) -eq 1 &&
       $(sha256sum "$target/keep") == "$before_hash" && $(stat -c '%a' "$target") == "$before_mode" ]] ||
      { echo "FAIL: external symlink target $component was touched" >&2; exit 1; }
  fi
done
echo "PASS: symlinked workload paths rejected before writes; external targets untouched"
