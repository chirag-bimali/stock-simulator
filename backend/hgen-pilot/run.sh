#!/usr/bin/env bash
# HGEN one-month pilot entrypoint. Must run inside the guarded transient systemd
# user unit (backend/hgen-pilot/guard.sh); re-verifies cgroup caps and a private
# persistent HGEN_ROOT before creating or touching any workload state.
set -Eeuo pipefail
umask 077

fail() { printf 'run.sh: %s\n' "$*" >&2; exit 1; }

[[ ${EUID:-$(id -u)} -ne 0 ]] || fail "must run as a non-root user"
SCRIPT_DIR=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
REPO_ROOT=$(cd -- "$SCRIPT_DIR/../.." && pwd -P)
cd "$REPO_ROOT"

# ---------- Guard contract: private root, TMPDIR, verified cgroup caps ----------
[[ -n ${HGEN_ROOT:-} ]] || fail "HGEN_ROOT must be set by guard.sh"
[[ -n ${TMPDIR:-} ]] || fail "TMPDIR must be set by guard.sh"
[[ $HGEN_ROOT == /* ]] || fail "HGEN_ROOT must be absolute: $HGEN_ROOT"
[[ $TMPDIR == /* ]] || fail "TMPDIR must be absolute: $TMPDIR"
[[ -d $TMPDIR && -w $TMPDIR && -x $TMPDIR ]] || fail "TMPDIR is not a writable directory: $TMPDIR"
[[ -d $HGEN_ROOT && ! -L $HGEN_ROOT ]] || fail "HGEN_ROOT must be a real directory: $HGEN_ROOT"
[[ $(stat -c '%u' "$HGEN_ROOT") == "$(id -u)" ]] || fail "HGEN_ROOT must be owned by the current user"
root_mode=$(stat -c '%a' "$HGEN_ROOT")
(( (8#$root_mode & 8#077) == 0 )) || fail "HGEN_ROOT must be private (mode 0700), got $root_mode"
root_real=$(realpath -e -- "$HGEN_ROOT") || fail "cannot resolve HGEN_ROOT"
tmp_real=$(realpath -e -- "$TMPDIR") || fail "cannot resolve TMPDIR"
[[ $root_real == "$tmp_real"/* ]] || fail "HGEN_ROOT must be under TMPDIR"

cg_rel=$(sed -n 's/^0:://p' /proc/self/cgroup | head -n 1)
[[ -n $cg_rel && $cg_rel != "/" ]] || fail "not inside a cgroup v2 systemd unit"
[[ ${cg_rel##*/} == *.service ]] || fail "must run inside the guarded transient systemd service unit"
cg_dir="/sys/fs/cgroup${cg_rel}"
[[ -d $cg_dir ]] || fail "cgroup directory not accessible: $cg_dir"

read -r cpu_quota cpu_period < "$cg_dir/cpu.max" || fail "cannot read cpu.max"
[[ $cpu_quota =~ ^[0-9]+$ && $cpu_period =~ ^[0-9]+$ && $cpu_period -gt 0 ]] ||
  fail "cpu.max is not limited: ${cpu_quota:-?} ${cpu_period:-?}"
(( cpu_quota * 2 <= cpu_period )) || fail "cpu.max exceeds 0.5 core: $cpu_quota/$cpu_period"

read -r memory_max < "$cg_dir/memory.max" || fail "cannot read memory.max"
[[ $memory_max =~ ^[0-9]+$ ]] || fail "memory.max is not limited"
(( memory_max <= 1610612736 )) || fail "memory.max exceeds 1536 MiB: $memory_max"

read -r pids_max < "$cg_dir/pids.max" || fail "cannot read pids.max"
[[ $pids_max =~ ^[0-9]+$ && $pids_max -le 64 ]] || fail "pids.max exceeds 64: $pids_max"

if [[ -n ${DOTNET_PROCESSOR_COUNT:-} && ${DOTNET_PROCESSOR_COUNT} != "1" ]]; then
  fail "DOTNET_PROCESSOR_COUNT must be 1"
fi
export DOTNET_PROCESSOR_COUNT=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

# ---------- Workload paths: reject symlinks/escapes before any write/chmod/start ----------
pgdata="$root_real/pgdata"
pgsock="$root_real/s"
pglog="$root_real/postgres.log"
export DOTNET_CLI_HOME="$root_real/dotnet-home"
lock_file="$root_real/run.lock"
exports_dir="$root_real/exports"
pgport=55432
(( ${#pgsock} < 90 )) || fail "HGEN_ROOT is too long for a PostgreSQL Unix socket path under it"

workload_dirs=("$pgdata" "$pgsock" "$exports_dir" "$DOTNET_CLI_HOME")
workload_files=("$pglog" "$lock_file")
for path in "${workload_dirs[@]}" "${workload_files[@]}"; do
  [[ $path == "$root_real/"* ]] || fail "workload path escapes HGEN_ROOT: $path"
  [[ ! -L $path ]] || fail "workload path must not be a symlink: $path"
  if [[ -e $path ]]; then
    [[ $(stat -c '%u' "$path") == "$(id -u)" ]] || fail "workload path not owned by current user: $path"
    resolved=$(realpath -e -- "$path") || fail "cannot resolve workload path: $path"
    [[ $resolved == "$path" ]] || fail "workload path escapes private root: $path"
  fi
done
for dir in "${workload_dirs[@]}"; do
  if [[ -e $dir ]]; then
    [[ -d $dir ]] || fail "workload path must be a directory: $dir"
  fi
done
for file in "${workload_files[@]}"; do
  if [[ -e $file ]]; then
    [[ -f $file ]] || fail "workload path must be a regular file: $file"
  fi
done

# ---------- Single writer ----------
exec 9>"$lock_file"
flock -n 9 || fail "another HGEN pilot writer is already running for $HGEN_ROOT"
mkdir -p "$pgdata" "$pgsock" "$exports_dir" "$DOTNET_CLI_HOME"
chmod 700 "$pgdata" "$pgsock" "$exports_dir" "$DOTNET_CLI_HOME"

# ---------- Exclusive durable private PostgreSQL (Unix socket only) ----------
pg_bin=$(pg_config --bindir) || fail "pg_config not found"
for tool in initdb pg_ctl psql createdb; do
  [[ -x "$pg_bin/$tool" ]] || fail "missing PostgreSQL tool: $pg_bin/$tool"
done

started_pg=0
started_pg_pid=""
cleanup() {
  local rc=$?
  if (( started_pg == 1 )) && [[ -n $started_pg_pid && -f "$pgdata/postmaster.pid" ]]; then
    local current_pid
    current_pid=$(head -n 1 "$pgdata/postmaster.pid" 2>/dev/null || true)
    if [[ $current_pid == "$started_pg_pid" ]] && kill -0 "$started_pg_pid" 2>/dev/null; then
      if [[ -r "/proc/$started_pg_pid/cmdline" ]] &&
         tr '\0' ' ' < "/proc/$started_pg_pid/cmdline" | grep -q -- "$pgdata"; then
        "$pg_bin/pg_ctl" -D "$pgdata" -m fast -w stop >/dev/null 2>&1 ||
          "$pg_bin/pg_ctl" -D "$pgdata" -m immediate -w stop >/dev/null 2>&1 || true
      fi
    fi
  fi
  exit "$rc"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM HUP

if "$pg_bin/pg_ctl" -D "$pgdata" status >/dev/null 2>&1; then
  fail "a PostgreSQL server is already running from $pgdata; refusing concurrent writer"
fi
if [[ -f "$pgdata/postmaster.pid" ]]; then
  old_pid=$(head -n 1 "$pgdata/postmaster.pid" 2>/dev/null || true)
  if [[ $old_pid =~ ^[0-9]+$ ]] && kill -0 "$old_pid" 2>/dev/null; then
    fail "a PostgreSQL process ($old_pid) still owns $pgdata; refusing concurrent writer"
  fi
  rm -f "$pgdata/postmaster.pid"
fi
if [[ ! -f "$pgdata/PG_VERSION" ]]; then
  "$pg_bin/initdb" -D "$pgdata" -U hgen -A trust --no-locale --encoding=UTF8 >/dev/null
fi
"$pg_bin/pg_ctl" -D "$pgdata" -l "$pglog" -w \
  -o "-c listen_addresses='' -c unix_socket_directories='$pgsock' -c unix_socket_permissions=0700 -c port=$pgport -c shared_buffers=32MB -c max_connections=8 -c fsync=on -c synchronous_commit=on -c full_page_writes=on" \
  start >/dev/null
started_pid=$(head -n 1 "$pgdata/postmaster.pid" 2>/dev/null || true)
[[ $started_pid =~ ^[0-9]+$ ]] || fail "started PostgreSQL did not publish a PID"
started_pg=1
started_pg_pid="$started_pid"
[[ -r "/proc/$started_pid/cmdline" ]] || fail "cannot verify started PostgreSQL PID $started_pid"
tr '\0' ' ' < "/proc/$started_pid/cmdline" | grep -q -- "$pgdata" ||
  fail "started PostgreSQL PID $started_pid does not belong to $pgdata"

listen_addresses=$("$pg_bin/psql" -X -h "$pgsock" -p "$pgport" -U hgen -d postgres -Atc "SHOW listen_addresses")
[[ -z $listen_addresses ]] || fail "PostgreSQL TCP listening is enabled: '$listen_addresses'"
is_unix=$("$pg_bin/psql" -X -h "$pgsock" -p "$pgport" -U hgen -d postgres -Atc "SELECT inet_server_addr() IS NULL")
[[ $is_unix == "t" ]] || fail "PostgreSQL connection is not over the private Unix socket"

db_exists=$("$pg_bin/psql" -X -h "$pgsock" -p "$pgport" -U hgen -d postgres -Atc \
  "SELECT 1 FROM pg_database WHERE datname = 'hgen_pilot'")
if [[ -z $db_exists ]]; then
  "$pg_bin/createdb" -h "$pgsock" -p "$pgport" -U hgen hgen_pilot
fi

# ---------- Build and run (capped, no build servers, sequential) ----------
dotnet=${DOTNET:-}
if [[ -z $dotnet ]]; then
  if command -v dotnet >/dev/null 2>&1; then dotnet=dotnet
  elif [[ -x /home/ubuntu/.dotnet/dotnet ]]; then dotnet=/home/ubuntu/.dotnet/dotnet
  else fail "dotnet not found"; fi
fi
"$dotnet" build "$REPO_ROOT/backend/src/StockExchange.HgenPilot/StockExchange.HgenPilot.csproj" \
  -c Release -p:NuGetAudit=false --disable-build-servers -m:1 --nologo -v:minimal

# Fixed pilot plan defaults independent of forwarded env; no plan overrides needed.
base_date=2023-12-19
seed=20240101
dll="$REPO_ROOT/backend/src/StockExchange.HgenPilot/bin/Release/net8.0/StockExchange.HgenPilot.dll"
[[ -f $dll ]] || fail "pilot binary missing: $dll"
# The CLI also refuses to run outside run.sh; set the marker only after all checks.
export HGEN_GUARDED=1
"$dotnet" "$dll" \
  --root "$root_real" \
  --socket "$pgsock" \
  --port "$pgport" \
  --database hgen_pilot \
  --user hgen \
  --base-date "$base_date" \
  --seed "$seed"
