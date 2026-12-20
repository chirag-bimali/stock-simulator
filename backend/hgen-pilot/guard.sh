#!/usr/bin/env bash
# Guard and external monitor for the HGEN pilot workload.
# Fail-closed preflight, hardened transient user unit, short persistent HGEN_ROOT.
set -Eeuo pipefail

SCRIPT_DIR=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
SCRIPT_PATH="$SCRIPT_DIR/$(basename -- "${BASH_SOURCE[0]}")"
REPO_ROOT=$(cd -- "$SCRIPT_DIR/../.." && pwd -P)

# Preflight thresholds
MIN_MEM_AVAILABLE_KB=3670016          # 3.5 GiB
PREFLIGHT_CPU_PSI_MAX_CENTI=7000      # some avg10 <= 70.00
PREFLIGHT_LOAD_MAX_CENTI=300          # load1 <= 3.00
MIN_DISK_KB=5242880                   # 5 GiB

# Runtime monitor thresholds
LOW_MEM_STOP_KB=1572864               # stop below 1.5 GiB MemAvailable
FREEZE_CPU_PSI_CENTI=7000             # freeze above some avg10 70.00
FREEZE_LOAD_CENTI=350                 # freeze above load1 3.50
FREEZE_IO_PSI_CENTI=2000              # freeze above io some avg10 20.00
MAX_RUNTIME_SEC=1800                  # 30 min, matching RuntimeMaxSec

# Exact cgroup v2 caps required inside the transient unit
CAP_CPU_MAX="50000 100000"
CAP_CPU_WEIGHT="50"
CAP_MEMORY_HIGH="1073741824"
CAP_MEMORY_MAX="1610612736"
CAP_MEMORY_SWAP_MAX="0"
CAP_PIDS_MAX="64"

DEFAULT_MONITOR_INTERVAL=10
MONITOR_INTERVAL="$DEFAULT_MONITOR_INTERVAL"
PROC_ROOT="/proc"
CGROUP_ROOT="/sys/fs/cgroup"

HGEN_ROOT="${HGEN_ROOT:-}"
LOG_FILE=""
LOG_FD=""
LOG_FD_OPEN=0
MONITOR_TSV=""
MONITOR_TSV_FD=""
MONITOR_TSV_FD_OPEN=0
OPEN_FD=""
ROOT_EXISTED=0
TMPDIR="${TMPDIR:-/tmp}"
unit=""
runner_pid=""
SLEEP_PID=""
unit_started=0
unit_finished=0
unit_stop_requested=0
frozen=0
stop_reason=""
start_ms=0
start_utc=""
runner_exit_code=0
sample_count=0
peak_mem_bytes=0
peak_cpu_usec=0
cgroup_rel=""
service_log=""
systemd_run_log=""
report_written=0
systemd_result=""
systemd_term=""
systemd_runtime=""
systemd_cpu=""
systemd_mem=""

usage() {
  cat <<'USAGE'
Usage: bash backend/hgen-pilot/guard.sh [--help]

Run the HGEN pilot from the repository root under a hardened transient
systemd --user service, with fail-closed preflight and an external monitor.

Environment:
  TMPDIR                  Base directory for HGEN_ROOT (default: /tmp).
  HGEN_ROOT               Private persistent root under TMPDIR. Default:
                          $TMPDIR/hgen. Reusing the same path resumes it.
                          Must be mode 0700, owned by the current user, not a
                          symlink, and short enough for a PostgreSQL Unix socket.
  HGEN_MONITOR_INTERVAL   Seconds between monitor samples (default: 10).

Layout under HGEN_ROOT:
  logs/guard.log                  Guard/preflight/monitor events.
  logs/service-<unit>.log         run.sh stdout/stderr from the unit.
  logs/systemd-run-<unit>.log     systemd-run --wait summary.
  logs/cgroup-verify.txt          In-cgroup cap verification evidence.
  metrics/monitor.tsv             Appended monitor samples.
  metrics/evidence.txt            Latest run evidence report.
  metrics/evidence-<unit>.txt     Per-unit evidence report.
  metrics/evidence.tsv            Appended run summaries.
  pg/                             Private short path for PostgreSQL sockets.

Preflight (fail closed, no unit launched):
  MemAvailable >= 3.5 GiB, no memory PSI (some/full avg10 == 0.00),
  CPU PSI some avg10 <= 70.00, load1 <= 3.00, free disk >= 5 GiB,
  hermes-gateway.service active (systemctl --user), passive ports
  5080 and 5173 listening, backend/hgen-pilot/run.sh present.

Unit hardening via systemd-run --user:
  WorkingDirectory=repo root, DOTNET_PROCESSOR_COUNT=1,
  CPUQuota=50%, CPUWeight=50, MemoryHigh=1G, MemoryMax=1536M,
  MemorySwapMax=0, TasksMax=64, OOMPolicy=kill, KillMode=control-group,
  RuntimeMaxSec=30min. The worker and any disposable PostgreSQL children
  inherit the same transient service cgroup. Before run.sh is invoked, the
  wrapper reads /proc/self/cgroup and verifies the exact cgroup v2 caps.

Monitor (default every 10s, passive /proc, sysfs, ports, systemctl only):
  Freezes/thaws only this unit on high CPU PSI (>70), load1 (>3.5), or
  IO PSI some avg10 (>20).
  Stops only this unit on MemAvailable < 1.5 GiB, any memory pressure/OOM,
  disk free < 5 GiB, Hermes or exchange ports down, freeze/thaw failure,
  or the 30 minute timeout. Signals and EXIT cleanup only the unit created
  by this invocation.

Exit codes:
  0 success, 1 preflight/setup/unit failure, 2 usage, 3 monitor stop,
  124 timeout, 130/143/129 signal exit.
USAGE
}

log() {
  local ts line
  ts=$(date -u +%Y-%m-%dT%H:%M:%SZ)
  line="$ts $*"
  if [[ ${LOG_FD_OPEN:-0} == 1 ]]; then
    printf '%s\n' "$line" >&$LOG_FD || true
  fi
  printf '%s\n' "$line" >&2
}

die() {
  log "ERROR: $*"
  exit 1
}

validate_output_leaf() {
  local path=$1 label=${2:-output}
  if [[ -L $path ]]; then
    printf 'ERROR: %s leaf must not be a symlink: %s\n' "$label" "$path" >&2
    return 1
  fi
  if [[ -e $path ]]; then
    if [[ ! -f $path ]]; then
      printf 'ERROR: %s leaf is not a regular file: %s\n' "$label" "$path" >&2
      return 1
    fi
    local uid
    uid=$(stat -c '%u' -- "$path" 2>/dev/null) || {
      printf 'ERROR: cannot stat %s leaf: %s\n' "$label" "$path" >&2
      return 1
    }
    if [[ $uid != "$UID" ]]; then
      printf 'ERROR: %s leaf is not owned by current user (uid %s): %s\n' "$label" "$uid" "$path" >&2
      return 1
    fi
  fi
  return 0
}

verify_open_fd_target() {
  local fd=$1 path=$2 target
  target=$(readlink "/proc/self/fd/$fd" 2>/dev/null) || return 1
  [[ $target == "$path" ]]
}

open_append_leaf() {
  local path=$1 label=${2:-output}
  validate_output_leaf "$path" "$label" || return 1
  unset OPEN_FD
  if [[ -e $path ]]; then
    exec {OPEN_FD}>>"$path" || return 1
  else
    set -C
    if ! exec {OPEN_FD}>"$path"; then
      set +C
      return 1
    fi
    set +C
  fi
  if ! verify_open_fd_target "$OPEN_FD" "$path"; then
    exec {OPEN_FD}>&-
    OPEN_FD=""
    printf 'ERROR: %s leaf changed while opening: %s\n' "$label" "$path" >&2
    return 1
  fi
  return 0
}

open_truncate_leaf() {
  local path=$1 label=${2:-output}
  validate_output_leaf "$path" "$label" || return 1
  unset OPEN_FD
  if [[ -e $path ]]; then
    exec {OPEN_FD}>"$path" || return 1
  else
    set -C
    if ! exec {OPEN_FD}>"$path"; then
      set +C
      return 1
    fi
    set +C
  fi
  if ! verify_open_fd_target "$OPEN_FD" "$path"; then
    exec {OPEN_FD}>&-
    OPEN_FD=""
    printf 'ERROR: %s leaf changed while opening: %s\n' "$label" "$path" >&2
    return 1
  fi
  return 0
}

close_open_fd() {
  if [[ -n ${OPEN_FD:-} ]]; then
    exec {OPEN_FD}>&-
    OPEN_FD=""
  fi
}

validate_guard_leaves() {
  local path label
  local fixed=(
    "$HGEN_ROOT/guard.lock"
    "$HGEN_ROOT/logs/guard.log"
    "$HGEN_ROOT/logs/cgroup-verify.txt"
    "$HGEN_ROOT/metrics/monitor.tsv"
    "$HGEN_ROOT/metrics/evidence.txt"
    "$HGEN_ROOT/metrics/evidence.tsv"
  )
  for path in "${fixed[@]}"; do
    label=${path#"$HGEN_ROOT/"}
    validate_output_leaf "$path" "$label" || return 1
  done
  for path in \
    "$HGEN_ROOT"/logs/service-*.log \
    "$HGEN_ROOT"/logs/systemd-run-*.log \
    "$HGEN_ROOT"/metrics/evidence-*.txt; do
    [[ -e $path || -L $path ]] || continue
    label=${path#"$HGEN_ROOT/"}
    validate_output_leaf "$path" "$label" || return 1
  done
  return 0
}

decimal_to_centi() {
  local value=$1 int frac
  [[ $value =~ ^([0-9]+)(\.([0-9]+))?$ ]] || return 1
  int=${BASH_REMATCH[1]}
  frac=${BASH_REMATCH[3]:-}
  frac="${frac}00"
  frac=${frac:0:2}
  printf '%d\n' "$((10#$int * 100 + 10#$frac))"
}

read_psi_avg10() {
  local file=$1 kind=$2 line
  [[ -r $file ]] || return 1
  while IFS= read -r line; do
    if [[ $line == "$kind "* ]]; then
      if [[ $line =~ avg10=([0-9]+(\.[0-9]+)?) ]]; then
        printf '%s\n' "${BASH_REMATCH[1]}"
        return 0
      fi
    fi
  done < "$file"
  return 1
}

read_mem_available_kb() {
  local file=$1 key val unit
  [[ -r $file ]] || return 1
  while read -r key val unit; do
    if [[ $key == "MemAvailable:" ]]; then
      [[ $val =~ ^[0-9]+$ ]] || return 1
      printf '%s\n' "$val"
      return 0
    fi
  done < "$file"
  return 1
}

read_load1() {
  local file=$1 load _
  [[ -r $file ]] || return 1
  read -r load _ < "$file" || return 1
  [[ $load =~ ^[0-9]+(\.[0-9]+)?$ ]] || return 1
  printf '%s\n' "$load"
}

read_disk_avail_kb() {
  local path=$1 output line last="" fs blocks used avail cap mount
  output=$(df -Pk "$path" 2>/dev/null) || return 1
  while IFS= read -r line; do
    [[ -n $line ]] && last=$line
  done <<< "$output"
  [[ -n $last ]] || return 1
  read -r fs blocks used avail cap mount <<< "$last"
  [[ $avail =~ ^[0-9]+$ ]] || return 1
  printf '%s\n' "$avail"
}

port_listening() {
  local port=$1 output state recv send local_addr peer rest
  output=$(ss -ltn 2>/dev/null) || return 2
  while read -r state recv send local_addr peer rest; do
    if [[ $local_addr == *":$port" ]]; then
      return 0
    fi
  done <<< "$output"
  return 1
}

gateway_active() {
  systemctl --user is-active --quiet hermes-gateway.service >/dev/null 2>&1
}

read_first_int_file() {
  local file=$1 value
  [[ -r $file ]] || return 1
  read -r value < "$file" || return 1
  [[ $value =~ ^[0-9]+$ ]] || return 1
  printf '%s\n' "$value"
}

read_cpu_usage_usec() {
  local file=$1 key value
  [[ -r $file ]] || return 1
  while read -r key value; do
    if [[ $key == "usage_usec" ]]; then
      [[ $value =~ ^[0-9]+$ ]] || return 1
      printf '%s\n' "$value"
      return 0
    fi
  done < "$file"
  return 1
}

cgroup_oom_detected() {
  local file=$1 key value oom=0 oom_kill=0 oom_group_kill=0
  [[ -r $file ]] || return 2
  while read -r key value; do
    case "$key" in
      oom) oom=$value ;;
      oom_kill) oom_kill=$value ;;
      oom_group_kill) oom_group_kill=$value ;;
    esac
  done < "$file"
  [[ $oom =~ ^[0-9]+$ ]] || oom=0
  [[ $oom_kill =~ ^[0-9]+$ ]] || oom_kill=0
  [[ $oom_group_kill =~ ^[0-9]+$ ]] || oom_group_kill=0
  if (( oom + oom_kill + oom_group_kill > 0 )); then
    return 0
  fi
  return 1
}

freeze_reason() {
  local cpu_psi=$1 load1=$2 io_psi=$3 c
  if [[ -n $cpu_psi ]]; then
    if c=$(decimal_to_centi "$cpu_psi"); then
      if (( c > FREEZE_CPU_PSI_CENTI )); then
        printf 'cpu-psi\n'
        return 0
      fi
    fi
  fi
  if [[ -n $load1 ]]; then
    if c=$(decimal_to_centi "$load1"); then
      if (( c > FREEZE_LOAD_CENTI )); then
        printf 'load\n'
        return 0
      fi
    fi
  fi
  if [[ -n $io_psi ]]; then
    if c=$(decimal_to_centi "$io_psi"); then
      if (( c > FREEZE_IO_PSI_CENTI )); then
        printf 'io-psi\n'
        return 0
      fi
    fi
  fi
  return 1
}

host_stop_reason() {
  local mem_kb=$1 mem_psi_some=$2 mem_psi_full=$3 disk_kb=$4 c
  if [[ -n $mem_kb && $mem_kb =~ ^[0-9]+$ ]]; then
    if (( mem_kb < LOW_MEM_STOP_KB )); then
      printf 'low-memory\n'
      return 0
    fi
  fi
  if [[ -n $mem_psi_some ]]; then
    if ! c=$(decimal_to_centi "$mem_psi_some"); then
      printf 'memory-pressure\n'
      return 0
    fi
    if (( c > 0 )); then
      printf 'memory-pressure\n'
      return 0
    fi
  fi
  if [[ -n $mem_psi_full ]]; then
    if ! c=$(decimal_to_centi "$mem_psi_full"); then
      printf 'memory-pressure\n'
      return 0
    fi
    if (( c > 0 )); then
      printf 'memory-pressure\n'
      return 0
    fi
  fi
  if [[ -n $disk_kb && $disk_kb =~ ^[0-9]+$ ]]; then
    if (( disk_kb < MIN_DISK_KB )); then
      printf 'low-disk\n'
      return 0
    fi
  fi
  return 1
}

health_stop_reason() {
  if ! gateway_active; then
    printf 'hermes-down\n'
    return 0
  fi
  if ! port_listening 5080; then
    printf 'exchange-down-5080\n'
    return 0
  fi
  if ! port_listening 5173; then
    printf 'exchange-down-5173\n'
    return 0
  fi
  return 1
}

timeout_reached() {
  local elapsed_ms=$1
  (( elapsed_ms >= MAX_RUNTIME_SEC * 1000 ))
}

verify_cgroup_caps() {
  local cgdir=$1 unit_name=$2 root=$3
  local names=(cpu.max cpu.weight memory.high memory.max memory.swap.max pids.max)
  local expected=("$CAP_CPU_MAX" "$CAP_CPU_WEIGHT" "$CAP_MEMORY_HIGH" "$CAP_MEMORY_MAX" "$CAP_MEMORY_SWAP_MAX" "$CAP_PIDS_MAX")
  local output_lines=()
  local i name exp actual q p line
  for i in "${!names[@]}"; do
    name=${names[$i]}
    exp=${expected[$i]}
    if [[ ! -r "$cgdir/$name" ]]; then
      printf 'cgroup cap missing/unreadable: %s\n' "$cgdir/$name" >&2
      return 1
    fi
    if [[ $name == "cpu.max" ]]; then
      if ! read -r q p < "$cgdir/$name"; then
        printf 'cgroup cap unreadable: %s\n' "$cgdir/$name" >&2
        return 1
      fi
      actual="$q $p"
    else
      if ! read -r actual < "$cgdir/$name"; then
        printf 'cgroup cap unreadable: %s\n' "$cgdir/$name" >&2
        return 1
      fi
    fi
    if [[ $actual != "$exp" ]]; then
      printf 'cgroup cap mismatch %s: expected [%s], got [%s]\n' "$name" "$exp" "$actual" >&2
      return 1
    fi
    printf -v line '%s=%s' "$name" "$actual"
    output_lines+=("$line")
  done

  local verify_file="$root/logs/cgroup-verify.txt"
  open_truncate_leaf "$verify_file" "logs/cgroup-verify.txt" || return 1
  if ! {
    printf 'verified_utc: %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
    printf 'unit: %s.service\n' "$unit_name"
    printf 'cgroup_dir: %s\n' "$cgdir"
    printf 'dotnet_processor_count: %s\n' "${DOTNET_PROCESSOR_COUNT:-}"
    printf 'hgen_root: %s\n' "${HGEN_ROOT:-}"
    printf 'tmpdir: %s\n' "${TMPDIR:-}"
    printf 'working_directory: %s\n' "$(pwd -P)"
    printf '%s\n' "${output_lines[@]}"
  } >&$OPEN_FD; then
    close_open_fd
    printf 'cannot write cgroup verification evidence: %s\n' "$verify_file" >&2
    return 1
  fi
  close_open_fd
  printf 'cgroup verification passed for %s.service at %s\n' "$unit_name" "$cgdir" >&2
  return 0
}

in_cgroup_main() {
  local expected_unit=${1:-} expected_root=${2:-}
  if [[ $# -ne 2 || -z $expected_unit || -z $expected_root ]]; then
    printf 'in-cgroup bootstrap: expected unit and HGEN_ROOT arguments\n' >&2
    return 2
  fi
  if [[ ! $expected_unit =~ ^[A-Za-z0-9_.-]+$ ]]; then
    printf 'in-cgroup bootstrap: invalid unit name: %s\n' "$expected_unit" >&2
    return 1
  fi
  if [[ ${DOTNET_PROCESSOR_COUNT:-} != "1" ]]; then
    printf 'in-cgroup bootstrap: DOTNET_PROCESSOR_COUNT must be 1\n' >&2
    return 1
  fi
  if [[ -z ${HGEN_ROOT:-} || $HGEN_ROOT != "$expected_root" ]]; then
    printf 'in-cgroup bootstrap: HGEN_ROOT mismatch\n' >&2
    return 1
  fi
  if [[ -z ${TMPDIR:-} || $TMPDIR != /* ]]; then
    printf 'in-cgroup bootstrap: TMPDIR must be an absolute path\n' >&2
    return 1
  fi

  local cwd repo_root
  cwd=$(pwd -P) || return 1
  repo_root=$(cd -- "$SCRIPT_DIR/../.." && pwd -P) || return 1
  if [[ $cwd != "$repo_root" ]]; then
    printf 'in-cgroup bootstrap: working directory %s is not repo root %s\n' "$cwd" "$repo_root" >&2
    return 1
  fi

  local cgline="" line
  if [[ ! -r "$PROC_ROOT/self/cgroup" ]]; then
    printf 'in-cgroup bootstrap: cannot read %s/self/cgroup\n' "$PROC_ROOT" >&2
    return 1
  fi
  while IFS= read -r line; do
    if [[ $line == 0::* ]]; then
      cgline=$line
    fi
  done < "$PROC_ROOT/self/cgroup"
  if [[ $cgline != 0::/* ]]; then
    printf 'in-cgroup bootstrap: not in a unified cgroup v2 hierarchy\n' >&2
    return 1
  fi
  local cgpath=${cgline#0::}
  if [[ ${cgpath##*/} != "$expected_unit.service" ]]; then
    printf 'in-cgroup bootstrap: not inside own transient unit %s.service (cgroup %s)\n' "$expected_unit" "$cgpath" >&2
    return 1
  fi
  local cgdir="${CGROUP_ROOT%/}$cgpath"
  if [[ ! -d $cgdir ]]; then
    printf 'in-cgroup bootstrap: cgroup directory missing: %s\n' "$cgdir" >&2
    return 1
  fi
  if ! verify_cgroup_caps "$cgdir" "$expected_unit" "$expected_root"; then
    return 1
  fi
  if [[ ! -f "$repo_root/backend/hgen-pilot/run.sh" ]]; then
    printf 'in-cgroup bootstrap: missing %s/backend/hgen-pilot/run.sh\n' "$repo_root" >&2
    return 1
  fi
  exec /bin/bash backend/hgen-pilot/run.sh
}

prepare_root() {
  if [[ -z ${TMPDIR:-} || $TMPDIR != /* ]]; then
    die "TMPDIR must be an absolute path: ${TMPDIR:-<empty>}"
  fi
  if [[ ! -d $TMPDIR || ! -w $TMPDIR || ! -x $TMPDIR ]]; then
    die "TMPDIR is not a writable directory: $TMPDIR"
  fi
  local tmp_real
  tmp_real=$(cd -- "$TMPDIR" && pwd -P) || die "cannot resolve TMPDIR: $TMPDIR"
  TMPDIR="$tmp_real"

  local requested_root="${HGEN_ROOT:-$TMPDIR/hgen}"
  if [[ $requested_root != /* ]]; then
    die "HGEN_ROOT must be an absolute path: $requested_root"
  fi
  if [[ $requested_root != "$TMPDIR"/* ]]; then
    die "HGEN_ROOT must be under TMPDIR ($TMPDIR): $requested_root"
  fi
  if [[ $requested_root == *"/../"* || $requested_root == *"/.." || $requested_root == *"/./"* || $requested_root == *"/." ]]; then
    die "HGEN_ROOT must not contain . or .. path segments: $requested_root"
  fi
  local root_parent root_base
  root_parent=$(dirname -- "$requested_root")
  root_base=$(basename -- "$requested_root")
  if [[ -z $root_base || $root_base == "/" || $root_base == "." || $root_base == ".." ]]; then
    die "invalid HGEN_ROOT basename: $requested_root"
  fi
  if [[ ! -d $root_parent || ! -w $root_parent || ! -x $root_parent ]]; then
    die "HGEN_ROOT parent must be a writable directory under TMPDIR: $root_parent"
  fi
  local parent_real
  parent_real=$(cd -- "$root_parent" && pwd -P) || die "cannot resolve HGEN_ROOT parent: $root_parent"
  if [[ $parent_real != "$TMPDIR" && $parent_real != "$TMPDIR"/* ]]; then
    die "HGEN_ROOT parent resolves outside TMPDIR: $parent_real"
  fi
  requested_root="$parent_real/$root_base"
  HGEN_ROOT="$requested_root"

  local sock_path="$HGEN_ROOT/pg/.s.PGSQL.5432.lock"
  if (( ${#sock_path} >= 107 )); then
    die "HGEN_ROOT too long for short PostgreSQL socket path (${#sock_path} bytes >= 107): $HGEN_ROOT"
  fi

  local root_existed=0
  if [[ -L $HGEN_ROOT ]]; then
    die "HGEN_ROOT must not be a symlink: $HGEN_ROOT"
  fi
  if [[ -e $HGEN_ROOT ]]; then
    if [[ ! -d $HGEN_ROOT ]]; then
      die "HGEN_ROOT exists but is not a directory: $HGEN_ROOT"
    fi
    local uid mode
    uid=$(stat -c '%u' -- "$HGEN_ROOT") || die "cannot stat HGEN_ROOT: $HGEN_ROOT"
    mode=$(stat -c '%a' -- "$HGEN_ROOT") || die "cannot stat HGEN_ROOT mode: $HGEN_ROOT"
    if [[ $uid != "$UID" ]]; then
      die "HGEN_ROOT is not owned by current user (uid $uid): $HGEN_ROOT"
    fi
    if [[ $mode != "700" ]]; then
      die "HGEN_ROOT mode is $mode; require private mode 700: $HGEN_ROOT"
    fi
    root_existed=1
  else
    mkdir -m 0700 -- "$HGEN_ROOT" || die "cannot create private HGEN_ROOT: $HGEN_ROOT"
    chmod 700 "$HGEN_ROOT" || die "cannot chmod private HGEN_ROOT: $HGEN_ROOT"
  fi

  local sub dir
  for sub in logs metrics pg; do
    dir="$HGEN_ROOT/$sub"
    if [[ -L $dir ]]; then
      die "HGEN_ROOT subdirectory must not be a symlink: $dir"
    fi
    if [[ -e $dir && ! -d $dir ]]; then
      die "HGEN_ROOT subdirectory is not a directory: $dir"
    fi
    if [[ ! -d $dir ]]; then
      mkdir -m 0700 -- "$dir" || die "cannot create private directory: $dir"
    fi
    chmod 700 "$dir" || die "cannot chmod private directory: $dir"
  done

  ROOT_EXISTED=$root_existed
}

init_measurements() {
  MONITOR_TSV="$HGEN_ROOT/metrics/monitor.tsv"
  open_append_leaf "$MONITOR_TSV" "metrics/monitor.tsv" || die "cannot safely open measurements: $MONITOR_TSV"
  MONITOR_TSV_FD=$OPEN_FD
  OPEN_FD=""
  exec 7>&$MONITOR_TSV_FD || die "cannot pin measurements fd: $MONITOR_TSV"
  exec {MONITOR_TSV_FD}>&-
  MONITOR_TSV_FD=7
  MONITOR_TSV_FD_OPEN=1
  if [[ ! -s $MONITOR_TSV ]]; then
    if ! printf 'utc\tunit\telapsed_ms\tcpu_psi_some10\tload1\tio_psi_some10\tmem_psi_some10\tmem_psi_full10\tmem_available_kb\tdisk_avail_kb\tunit_state\tcgroup_cpu_usage_usec\tcgroup_mem_current\tcgroup_mem_peak\tcgroup_pids_current\tcgroup_oom_detected\tfrozen\n' >&$MONITOR_TSV_FD; then
      die "cannot initialize measurements: $MONITOR_TSV"
    fi
  fi
}

preflight() {
  log "preflight start repo=$REPO_ROOT root=$HGEN_ROOT tmpdir=$TMPDIR"
  local mem_kb mem_psi mem_psi_full cpu_psi load1 disk_kb c

  if ! mem_kb=$(read_mem_available_kb "$PROC_ROOT/meminfo"); then
    die "preflight failed: cannot read MemAvailable from $PROC_ROOT/meminfo"
  fi
  if (( mem_kb < MIN_MEM_AVAILABLE_KB )); then
    die "preflight failed: MemAvailable=${mem_kb} kB < ${MIN_MEM_AVAILABLE_KB} kB (3.5 GiB)"
  fi

  if ! mem_psi=$(read_psi_avg10 "$PROC_ROOT/pressure/memory" some); then
    die "preflight failed: cannot read memory PSI some avg10"
  fi
  if ! c=$(decimal_to_centi "$mem_psi"); then
    die "preflight failed: invalid memory PSI some avg10=$mem_psi"
  fi
  if (( c != 0 )); then
    die "preflight failed: memory pressure some avg10=$mem_psi (require 0.00)"
  fi
  if ! mem_psi_full=$(read_psi_avg10 "$PROC_ROOT/pressure/memory" full); then
    die "preflight failed: cannot read memory PSI full avg10"
  fi
  if ! c=$(decimal_to_centi "$mem_psi_full"); then
    die "preflight failed: invalid memory PSI full avg10=$mem_psi_full"
  fi
  if (( c != 0 )); then
    die "preflight failed: memory pressure full avg10=$mem_psi_full (require 0.00)"
  fi

  if ! cpu_psi=$(read_psi_avg10 "$PROC_ROOT/pressure/cpu" some); then
    die "preflight failed: cannot read CPU PSI some avg10"
  fi
  if ! c=$(decimal_to_centi "$cpu_psi"); then
    die "preflight failed: invalid CPU PSI some avg10=$cpu_psi"
  fi
  if (( c > PREFLIGHT_CPU_PSI_MAX_CENTI )); then
    die "preflight failed: CPU PSI some avg10=$cpu_psi > 70.00"
  fi

  if ! load1=$(read_load1 "$PROC_ROOT/loadavg"); then
    die "preflight failed: cannot read load1"
  fi
  if ! c=$(decimal_to_centi "$load1"); then
    die "preflight failed: invalid load1=$load1"
  fi
  if (( c > PREFLIGHT_LOAD_MAX_CENTI )); then
    die "preflight failed: load1=$load1 > 3.0"
  fi

  if ! disk_kb=$(read_disk_avail_kb "$HGEN_ROOT"); then
    die "preflight failed: cannot read free disk space for $HGEN_ROOT"
  fi
  if (( disk_kb < MIN_DISK_KB )); then
    die "preflight failed: disk free ${disk_kb} kB < ${MIN_DISK_KB} kB (5 GiB) at $HGEN_ROOT"
  fi

  if ! gateway_active; then
    die "preflight failed: hermes-gateway.service is not active"
  fi
  if ! port_listening 5080; then
    die "preflight failed: port 5080 is not listening"
  fi
  if ! port_listening 5173; then
    die "preflight failed: port 5173 is not listening"
  fi
  if [[ ! -f "$REPO_ROOT/backend/hgen-pilot/run.sh" ]]; then
    die "preflight failed: missing $REPO_ROOT/backend/hgen-pilot/run.sh"
  fi
  log "preflight ok: MemAvailable=${mem_kb}kB memory_psi=0.00 cpu_psi_some10=$cpu_psi load1=$load1 disk_avail=${disk_kb}kB gateway=active ports=5080,5173"
}

lock_root() {
  local lock_path="$HGEN_ROOT/guard.lock"
  validate_output_leaf "$lock_path" "guard.lock" || die "unsafe guard lock leaf: $lock_path"
  open_append_leaf "$lock_path" "guard.lock" || die "cannot safely open guard lock file: $lock_path"
  LOCK_FD=$OPEN_FD
  OPEN_FD=""
  exec 9>&$LOCK_FD || die "cannot pin guard lock fd: $lock_path"
  exec {LOCK_FD}>&-
  LOCK_FD=9
  if ! flock -n 9; then
    die "another guard invocation is already using HGEN_ROOT=$HGEN_ROOT"
  fi
}

make_unit_name() {
  local stamp
  stamp=$(date -u +%Y%m%d%H%M%S)
  printf 'hgen-pilot-%s-%s-%04x\n' "$stamp" "$$" "$RANDOM"
}

validate_monitor_interval() {
  local value=$1
  if [[ ! $value =~ ^[0-9]+(\.[0-9]+)?$ ]]; then
    die "invalid HGEN_MONITOR_INTERVAL: $value"
  fi
  local int=${value%%.*}
  if (( 10#$int == 0 )) && [[ $value != *[1-9]* ]]; then
    die "HGEN_MONITOR_INTERVAL must be greater than zero"
  fi
}

resolve_unit_cgroup() {
  local cg
  cg=$(systemctl --user show "$unit" --property=ControlGroup --value 2>/dev/null) || return 1
  [[ $cg == /* ]] || return 1
  printf '%s\n' "$cg"
}

stop_own_unit() {
  local reason=$1
  if [[ -z ${unit:-} || ${unit_started:-0} != 1 ]]; then
    return 0
  fi
  if [[ ${unit_stop_requested:-0} == 1 ]]; then
    return 0
  fi
  unit_stop_requested=1
  log "stopping own unit $unit: $reason"
  if [[ ${frozen:-0} == 1 ]]; then
    if systemctl --user thaw "$unit" >/dev/null 2>&1; then
      frozen=0
      log "thawed own unit $unit before stop"
    else
      log "WARN: thaw before stop failed for $unit"
    fi
  fi
  if systemctl --user stop "$unit" >/dev/null 2>&1; then
    log "stop requested for own unit $unit"
  else
    log "WARN: systemctl stop $unit returned nonzero; will retry cleanup"
    unit_stop_requested=0
  fi
  return 0
}

launch_unit() {
  unit=$(make_unit_name)
  service_log="$HGEN_ROOT/logs/service-$unit.log"
  systemd_run_log="$HGEN_ROOT/logs/systemd-run-$unit.log"
  open_truncate_leaf "$service_log" "logs/service-$unit.log" || die "cannot safely create service log: $service_log"
  close_open_fd
  chmod 600 "$service_log" || die "cannot chmod service log: $service_log"
  open_truncate_leaf "$systemd_run_log" "logs/systemd-run-$unit.log" || die "cannot safely create systemd-run log: $systemd_run_log"
  log "launching own transient unit $unit via systemd-run --user"
  systemd-run --user \
    --unit="$unit" \
    --description="HGEN pilot guard" \
    --collect \
    --wait \
    --working-directory="$REPO_ROOT" \
    --property=CPUQuota=50% \
    --property=CPUWeight=50 \
    --property=MemoryHigh=1G \
    --property=MemoryMax=1536M \
    --property=MemorySwapMax=0 \
    --property=TasksMax=64 \
    --property=OOMPolicy=kill \
    --property=KillMode=control-group \
    --property=RuntimeMaxSec=30min \
    --setenv="DOTNET_PROCESSOR_COUNT=1" \
    --setenv="HGEN_ROOT=$HGEN_ROOT" \
    --setenv="TMPDIR=$TMPDIR" \
    --property="StandardOutput=append:$service_log" \
    --property="StandardError=append:$service_log" \
    /bin/bash "$SCRIPT_PATH" __in_cgroup "$unit" "$HGEN_ROOT" \
    >&$OPEN_FD 2>&$OPEN_FD 9>&- 8>&- 7>&- &
  runner_pid=$!
  close_open_fd
  unit_started=1
}

wait_unit_started() {
  local i state
  for ((i = 0; i < 100; i++)); do
    if ! kill -0 "$runner_pid" 2>/dev/null; then
      return 0
    fi
    state=""
    if ! state=$(systemctl --user is-active "$unit" 2>/dev/null); then
      [[ -n $state ]] || state="inactive"
    fi
    if [[ $state == "active" ]]; then
      return 0
    fi
    sleep 0.05
  done
  return 0
}

wait_interval() {
  local interval=$1
  sleep "$interval" &
  SLEEP_PID=$!
  while kill -0 "$SLEEP_PID" 2>/dev/null; do
    if ! kill -0 "$runner_pid" 2>/dev/null; then
      break
    fi
    sleep 0.1
  done
  if kill -0 "$SLEEP_PID" 2>/dev/null; then
    kill "$SLEEP_PID" 2>/dev/null || true
  fi
  wait "$SLEEP_PID" 2>/dev/null || true
  SLEEP_PID=""
}

run_monitor_loop() {
  local now_ms elapsed_ms utc cpu_psi load1 io_psi mem_psi_some mem_psi_full mem_kb disk_kb
  local unit_state cgdir cg_cpu cg_mem_cur cg_mem_peak cg_pids cg_oom_rc oom_detected
  local missing_reason stop_now fz

  while kill -0 "$runner_pid" 2>/dev/null; do
    now_ms=$(date +%s%3N) || now_ms=$(( start_ms + sample_count * 1000 ))
    elapsed_ms=$(( now_ms - start_ms ))
    if (( elapsed_ms < 0 )); then
      elapsed_ms=0
    fi
    utc=$(date -u +%Y-%m-%dT%H:%M:%SZ) || utc="unknown"
    missing_reason=""

    if [[ -z $cgroup_rel ]]; then
      if cgroup_rel=$(resolve_unit_cgroup); then
        :
      else
        cgroup_rel=""
      fi
    fi

    unit_state=""
    if ! unit_state=$(systemctl --user is-active "$unit" 2>/dev/null); then
      [[ -n $unit_state ]] || unit_state="inactive"
    fi

    cpu_psi=""
    if ! cpu_psi=$(read_psi_avg10 "$PROC_ROOT/pressure/cpu" some); then
      missing_reason="cpu-psi"
    fi
    load1=""
    if ! load1=$(read_load1 "$PROC_ROOT/loadavg"); then
      missing_reason="${missing_reason:-load1}"
    fi
    io_psi=""
    if ! io_psi=$(read_psi_avg10 "$PROC_ROOT/pressure/io" some); then
      missing_reason="${missing_reason:-io-psi}"
    fi
    mem_psi_some=""
    if ! mem_psi_some=$(read_psi_avg10 "$PROC_ROOT/pressure/memory" some); then
      missing_reason="${missing_reason:-memory-psi-some}"
    fi
    mem_psi_full=""
    if ! mem_psi_full=$(read_psi_avg10 "$PROC_ROOT/pressure/memory" full); then
      missing_reason="${missing_reason:-memory-psi-full}"
    fi
    mem_kb=""
    if ! mem_kb=$(read_mem_available_kb "$PROC_ROOT/meminfo"); then
      missing_reason="${missing_reason:-meminfo}"
    fi
    disk_kb=""
    if ! disk_kb=$(read_disk_avail_kb "$HGEN_ROOT"); then
      missing_reason="${missing_reason:-disk}"
    fi

    cg_cpu=""
    cg_mem_cur=""
    cg_mem_peak=""
    cg_pids=""
    cg_oom_rc=1
    oom_detected=0
    if [[ -n $cgroup_rel ]]; then
      cgdir="${CGROUP_ROOT%/}$cgroup_rel"
      if [[ -d $cgdir ]]; then
        if ! cg_cpu=$(read_cpu_usage_usec "$cgdir/cpu.stat"); then cg_cpu=""; fi
        if ! cg_mem_cur=$(read_first_int_file "$cgdir/memory.current"); then cg_mem_cur=""; fi
        if ! cg_mem_peak=$(read_first_int_file "$cgdir/memory.peak"); then cg_mem_peak=""; fi
        if ! cg_pids=$(read_first_int_file "$cgdir/pids.current"); then cg_pids=""; fi
        cg_oom_rc=0
        cgroup_oom_detected "$cgdir/memory.events" || cg_oom_rc=$?
        if [[ $cg_oom_rc -eq 0 ]]; then
          oom_detected=1
        elif [[ $cg_oom_rc -eq 2 ]]; then
          missing_reason="${missing_reason:-cgroup-memory-events}"
        fi
      fi
    fi

    if [[ $cg_mem_peak =~ ^[0-9]+$ ]]; then
      if (( 10#$cg_mem_peak > peak_mem_bytes )); then
        peak_mem_bytes=$((10#$cg_mem_peak))
      fi
    fi
    if [[ $cg_mem_cur =~ ^[0-9]+$ ]]; then
      if (( 10#$cg_mem_cur > peak_mem_bytes )); then
        peak_mem_bytes=$((10#$cg_mem_cur))
      fi
    fi
    if [[ $cg_cpu =~ ^[0-9]+$ ]]; then
      if (( 10#$cg_cpu > peak_cpu_usec )); then
        peak_cpu_usec=$((10#$cg_cpu))
      fi
    fi

    if ! printf '%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\n' \
      "$utc" "$unit" "$elapsed_ms" "$cpu_psi" "$load1" "$io_psi" "$mem_psi_some" "$mem_psi_full" \
      "$mem_kb" "$disk_kb" "$unit_state" "$cg_cpu" "$cg_mem_cur" "$cg_mem_peak" "$cg_pids" \
      "$oom_detected" "$frozen" >&$MONITOR_TSV_FD; then
      stop_reason="monitor-metrics-write-failed"
      log "monitor failed to append measurements; stopping own unit"
      stop_own_unit "$stop_reason"
      break
    fi
    sample_count=$((sample_count + 1))

    stop_now=""
    if [[ -n $missing_reason ]]; then
      stop_now="monitor-metrics-unavailable"
    elif (( oom_detected == 1 )); then
      stop_now="oom"
    else
      if stop_now=$(host_stop_reason "$mem_kb" "$mem_psi_some" "$mem_psi_full" "$disk_kb"); then
        :
      else
        stop_now=""
      fi
      if [[ -z $stop_now ]]; then
        if stop_now=$(health_stop_reason); then
          :
        else
          stop_now=""
        fi
      fi
      if [[ -z $stop_now ]] && timeout_reached "$elapsed_ms"; then
        stop_now="timeout"
      fi
    fi

    if [[ -n $stop_now ]]; then
      stop_reason="$stop_now"
      log "monitor stop condition: $stop_reason (elapsed_ms=$elapsed_ms cpu_psi_some10=${cpu_psi:-?} load1=${load1:-?} io_psi_some10=${io_psi:-?} mem_psi_some10=${mem_psi_some:-?} mem_available_kb=${mem_kb:-?} disk_avail_kb=${disk_kb:-?})"
      stop_own_unit "$stop_reason"
      break
    fi

    fz=""
    if fz=$(freeze_reason "$cpu_psi" "$load1" "$io_psi"); then
      :
    else
      fz=""
    fi
    if [[ -n $fz ]]; then
      if [[ ${frozen:-0} != 1 && $unit_state == "active" ]]; then
        if systemctl --user freeze "$unit" >/dev/null 2>&1; then
          frozen=1
          log "froze own unit $unit: $fz (cpu_psi_some10=$cpu_psi load1=$load1 io_psi_some10=$io_psi)"
        else
          stop_reason="freeze-failed"
          log "freeze failed for own unit $unit"
          stop_own_unit "$stop_reason"
          break
        fi
      fi
    elif [[ ${frozen:-0} == 1 ]]; then
      if systemctl --user thaw "$unit" >/dev/null 2>&1; then
        frozen=0
        log "thawed own unit $unit (cpu_psi_some10=$cpu_psi load1=$load1 io_psi_some10=$io_psi)"
      else
        stop_reason="thaw-failed"
        log "thaw failed for own unit $unit"
        stop_own_unit "$stop_reason"
        break
      fi
    fi

    if ! kill -0 "$runner_pid" 2>/dev/null; then
      break
    fi
    wait_interval "$MONITOR_INTERVAL"
  done
}

wait_runner() {
  if [[ -n ${runner_pid:-} ]]; then
    local rc=0
    if wait "$runner_pid"; then
      rc=0
    else
      rc=$?
    fi
    runner_pid=""
    runner_exit_code=$rc
  fi
}

parse_summary() {
  local file=$1 line
  systemd_result=""
  systemd_term=""
  systemd_runtime=""
  systemd_cpu=""
  systemd_mem=""
  [[ -r $file ]] || return 0
  while IFS= read -r line; do
    line=${line#"${line%%[![:space:]]*}"}
    line=${line%$'\r'}
    case "$line" in
      "Finished with result:"*) systemd_result=${line#*: } ;;
      "Main processes terminated"*) systemd_term=${line#*: } ;;
      "Service runtime:"*) systemd_runtime=${line#*: } ;;
      "CPU time consumed:"*) systemd_cpu=${line#*: } ;;
      "Memory peak:"*) systemd_mem=${line#*: } ;;
    esac
  done < "$file"
}

determine_outcome() {
  if [[ -z $systemd_result ]]; then
    if [[ $runner_exit_code -ne 0 ]]; then
      stop_reason="${stop_reason:-launch-failed}"
    fi
  else
    case "$systemd_result" in
      success)
        if [[ -z $stop_reason && $runner_exit_code -ne 0 ]]; then
          stop_reason="runner-failed"
        fi
        ;;
      timeout)
        if [[ -z $stop_reason ]]; then
          stop_reason="timeout"
        fi
        ;;
      oom-kill)
        if [[ -z $stop_reason ]]; then
          stop_reason="oom"
        fi
        ;;
      *)
        if [[ -z $stop_reason ]]; then
          stop_reason="unit-$systemd_result"
        fi
        ;;
    esac
  fi
  if [[ -z $stop_reason && $runner_exit_code -ne 0 ]]; then
    stop_reason="runner-failed"
  fi
}

outcome_exit_code() {
  case "${stop_reason:-}" in
    "") printf '0\n' ;;
    timeout) printf '124\n' ;;
    launch-failed|runner-failed|unit-*) printf '1\n' ;;
    *) printf '3\n' ;;
  esac
}

write_report() {
  local end_ms now_utc elapsed_ms elapsed_s evidence_file history_file
  end_ms=$(date +%s%3N) || end_ms=$start_ms
  now_utc=$(date -u +%Y-%m-%dT%H:%M:%SZ) || now_utc="unknown"
  elapsed_ms=$(( end_ms - start_ms ))
  if (( elapsed_ms < 0 )); then
    elapsed_ms=0
  fi
  elapsed_s=$(printf '%d.%03d' "$((elapsed_ms / 1000))" "$((elapsed_ms % 1000))")
  parse_summary "${systemd_run_log:-}"

  evidence_file="$HGEN_ROOT/metrics/evidence-${unit:-unknown}.txt"
  open_truncate_leaf "$evidence_file" "metrics/evidence-${unit:-unknown}.txt" || {
    log "failed to safely open evidence file: $evidence_file"
    return 1
  }
  if ! {
    printf 'HGEN pilot guard evidence\n'
    printf 'unit: %s\n' "${unit:-unknown}"
    printf 'root: %s\n' "${HGEN_ROOT:-}"
    printf 'tmpdir: %s\n' "${TMPDIR:-}"
    printf 'started_utc: %s\n' "${start_utc:-unknown}"
    printf 'finished_utc: %s\n' "$now_utc"
    printf 'elapsed_ms: %s\n' "$elapsed_ms"
    printf 'elapsed_seconds: %s\n' "$elapsed_s"
    printf 'stop_reason: %s\n' "${stop_reason:-completed}"
    printf 'runner_exit_code: %s\n' "${runner_exit_code:-unavailable}"
    printf 'cgroup: %s\n' "${cgroup_rel:-unknown}"
    printf 'peak_memory_bytes_cgroup: %s\n' "${peak_mem_bytes:-0}"
    printf 'peak_cpu_usage_usec_cgroup: %s\n' "${peak_cpu_usec:-0}"
    printf 'monitor_samples: %s\n' "${sample_count:-0}"
    printf 'systemd_result: %s\n' "${systemd_result:-}"
    printf 'systemd_main_process: %s\n' "${systemd_term:-}"
    printf 'systemd_runtime: %s\n' "${systemd_runtime:-}"
    printf 'systemd_cpu_time: %s\n' "${systemd_cpu:-}"
    printf 'systemd_memory_peak: %s\n' "${systemd_mem:-}"
    printf 'logs_guard: %s\n' "$LOG_FILE"
    printf 'logs_service: %s\n' "${service_log:-}"
    printf 'logs_systemd_run: %s\n' "${systemd_run_log:-}"
    printf 'logs_cgroup_verify: %s\n' "$HGEN_ROOT/logs/cgroup-verify.txt"
    printf 'measurements: %s\n' "$MONITOR_TSV"
  } >&$OPEN_FD; then
    close_open_fd
    log "failed to write evidence file: $evidence_file"
    return 1
  fi
  close_open_fd

  open_truncate_leaf "$HGEN_ROOT/metrics/evidence.txt" "metrics/evidence.txt" || {
    log "failed to safely open latest evidence file"
    return 1
  }
  if ! cat -- "$evidence_file" >&$OPEN_FD; then
    close_open_fd
    log "failed to update latest evidence file"
    return 1
  fi
  close_open_fd

  history_file="$HGEN_ROOT/metrics/evidence.tsv"
  open_append_leaf "$history_file" "metrics/evidence.tsv" || {
    log "failed to safely open evidence history: $history_file"
    return 1
  }
  if [[ ! -s $history_file ]]; then
    if ! printf 'utc\tunit\telapsed_ms\tstop_reason\tpeak_memory_bytes\tpeak_cpu_usec\tsystemd_memory_peak\tsystemd_cpu\n' >&$OPEN_FD; then
      close_open_fd
      log "failed to initialize evidence history: $history_file"
      return 1
    fi
  fi
  if ! printf '%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\n' \
    "$now_utc" "${unit:-unknown}" "$elapsed_ms" "${stop_reason:-completed}" \
    "${peak_mem_bytes:-0}" "${peak_cpu_usec:-0}" "${systemd_mem:-}" "${systemd_cpu:-}" >&$OPEN_FD; then
    close_open_fd
    log "failed to append evidence history: $history_file"
    return 1
  fi
  close_open_fd

  printf 'HGEN guard report: unit=%s reason=%s elapsed=%ss elapsed_ms=%s\n' \
    "${unit:-unknown}" "${stop_reason:-completed}" "$elapsed_s" "$elapsed_ms"
  printf 'Peak memory evidence: %s ; cgroup peak memory=%s bytes\n' \
    "${systemd_mem:-unavailable}" "${peak_mem_bytes:-0}"
  printf 'CPU evidence: %s ; cgroup CPU usage=%s usec\n' \
    "${systemd_cpu:-unavailable}" "${peak_cpu_usec:-0}"
  printf 'Evidence: %s (latest %s)\n' "$evidence_file" "$HGEN_ROOT/metrics/evidence.txt"
  printf 'Logs: guard=%s service=%s systemd_run=%s measurements=%s\n' \
    "$LOG_FILE" "${service_log:-}" "${systemd_run_log:-}" "$MONITOR_TSV"
  log "report: unit=${unit:-unknown} reason=${stop_reason:-completed} elapsed_ms=$elapsed_ms peak_memory=${systemd_mem:-unknown}/${peak_mem_bytes:-0} peak_cpu=${systemd_cpu:-unknown}/${peak_cpu_usec:-0}"
  report_written=1
  return 0
}

on_signal() {
  local sig=$1 code=$2
  stop_reason="signal:$sig"
  log "received SIG$sig; stopping only own unit ${unit:-<none>}"
  exit "$code"
}

on_exit() {
  local rc=$?
  trap - EXIT INT TERM HUP
  if [[ -n ${SLEEP_PID:-} ]]; then
    kill "$SLEEP_PID" 2>/dev/null || true
    wait "$SLEEP_PID" 2>/dev/null || true
    SLEEP_PID=""
  fi
  if [[ ${unit_started:-0} == 1 && ${unit_finished:-0} != 1 ]]; then
    stop_own_unit "${stop_reason:-cleanup}" || true
  fi
  if [[ -n ${runner_pid:-} ]] && kill -0 "$runner_pid" 2>/dev/null; then
    local i
    for ((i = 0; i < 20; i++)); do
      kill -0 "$runner_pid" 2>/dev/null || break
      sleep 0.1
    done
    if kill -0 "$runner_pid" 2>/dev/null; then
      kill "$runner_pid" 2>/dev/null || true
    fi
    wait "$runner_pid" 2>/dev/null || true
    runner_pid=""
  fi
  if [[ ${unit_started:-0} == 1 && -n ${unit:-} ]]; then
    if systemctl --user is-active --quiet "$unit" >/dev/null 2>&1; then
      systemctl --user stop "$unit" >/dev/null 2>&1 || true
    fi
  fi
  if [[ ${report_written:-0} != 1 && -n ${LOG_FILE:-} && -n ${HGEN_ROOT:-} ]]; then
    if [[ -z ${stop_reason:-} && $rc -ne 0 ]]; then
      stop_reason="interrupted"
    fi
    determine_outcome || true
    write_report || true
  fi
  exit "$rc"
}

main() {
  umask 077
  if [[ $# -gt 0 ]]; then
    usage >&2
    exit 2
  fi

  local cmd
  for cmd in systemd-run systemctl ss df stat mkdir chmod flock date sleep cat readlink; do
    if ! command -v "$cmd" >/dev/null 2>&1; then
      die "required command not found: $cmd"
    fi
  done

  PROC_ROOT="${HGEN_PROC_ROOT:-/proc}"
  CGROUP_ROOT="${HGEN_CGROUP_ROOT:-/sys/fs/cgroup}"
  MONITOR_INTERVAL="${HGEN_MONITOR_INTERVAL:-$DEFAULT_MONITOR_INTERVAL}"
  validate_monitor_interval "$MONITOR_INTERVAL"

  prepare_root
  validate_guard_leaves || die "unsafe guard output/lock leaf under HGEN_ROOT=$HGEN_ROOT"
  lock_root
  LOG_FILE="$HGEN_ROOT/logs/guard.log"
  open_append_leaf "$LOG_FILE" "logs/guard.log" || die "cannot safely open guard log: $LOG_FILE"
  LOG_FD=$OPEN_FD
  OPEN_FD=""
  exec 8>&$LOG_FD || die "cannot pin guard log fd: $LOG_FILE"
  exec {LOG_FD}>&-
  LOG_FD=8
  LOG_FD_OPEN=1
  if [[ $ROOT_EXISTED == 1 ]]; then
    log "resuming existing private HGEN_ROOT=$HGEN_ROOT"
  else
    log "created private HGEN_ROOT=$HGEN_ROOT"
  fi
  log "guard start repo=$REPO_ROOT root=$HGEN_ROOT tmpdir=$TMPDIR interval=$MONITOR_INTERVAL"
  init_measurements
  preflight

  start_ms=$(date +%s%3N) || die "cannot read start time"
  start_utc=$(date -u +%Y-%m-%dT%H:%M:%SZ) || start_utc="unknown"

  trap 'on_exit' EXIT
  trap 'on_signal INT 130' INT
  trap 'on_signal TERM 143' TERM
  trap 'on_signal HUP 129' HUP

  launch_unit
  wait_unit_started
  run_monitor_loop

  wait_runner
  unit_finished=1
  if [[ -n ${unit:-} ]] && systemctl --user is-active --quiet "$unit" >/dev/null 2>&1; then
    stop_reason="${stop_reason:-unit-still-active-after-runner-exit}"
    stop_own_unit "$stop_reason"
    unit_finished=0
    wait_runner
    unit_finished=1
  fi
  if [[ ${frozen:-0} == 1 ]]; then
    systemctl --user thaw "$unit" >/dev/null 2>&1 || true
    frozen=0
  fi
  parse_summary "$systemd_run_log"
  determine_outcome
  local rc
  rc=$(outcome_exit_code)
  if ! write_report; then
    log "ERROR: failed to write evidence report"
    if [[ $rc -eq 0 ]]; then
      rc=1
    fi
  fi
  exit "$rc"
}

if [[ ${BASH_SOURCE[0]} == "$0" ]]; then
  case "${1:-}" in
    --help|-h)
      usage
      exit 0
      ;;
    __in_cgroup)
      shift
      in_cgroup_main "$@"
      exit $?
      ;;
    "")
      main
      ;;
    *)
      printf 'guard: unknown argument: %s\n' "$1" >&2
      usage >&2
      exit 2
      ;;
  esac
fi
