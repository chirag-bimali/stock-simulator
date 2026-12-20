#!/usr/bin/env bash
# Lightweight tests for backend/hgen-pilot/guard.sh.
# No builds, databases, live exchange calls, or real transient units are used.
set -uo pipefail

SCRIPT_DIR=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
GUARD_SRC="$SCRIPT_DIR/guard.sh"
TEST_TMP=$(mktemp -d /tmp/hgen-guard-test.XXXXXX)

cleanup_tests() {
  rm -rf -- "$TEST_TMP"
}
trap cleanup_tests EXIT

TESTS=0
PASS=0
FAIL=0

assert_eq() {
  local got=$1 expected=$2 note=${3:-}
  if [[ $got != "$expected" ]]; then
    printf '    expected: [%s]\n    actual:   [%s] %s\n' "$expected" "$got" "$note" >&2
    exit 1
  fi
}

assert_contains() {
  local haystack=$1 needle=$2
  if [[ $haystack != *"$needle"* ]]; then
    printf '    missing text: [%s]\n' "$needle" >&2
    exit 1
  fi
}

assert_file_contains() {
  local file=$1 needle=$2
  if [[ ! -f $file ]]; then
    printf '    missing file: [%s]\n' "$file" >&2
    exit 1
  fi
  local content
  content=$(<"$file")
  assert_contains "$content" "$needle"
}

assert_not_exists() {
  local path=$1
  if [[ -e $path || -L $path ]]; then
    printf '    unexpected path: [%s]\n' "$path" >&2
    exit 1
  fi
}

run_case() {
  local name=$1
  shift
  TESTS=$((TESTS + 1))
  if ( set -euo pipefail; "$@" ); then
    PASS=$((PASS + 1))
    printf 'ok %d - %s\n' "$TESTS" "$name"
  else
    FAIL=$((FAIL + 1))
    printf 'not ok %d - %s\n' "$TESTS" "$name"
  fi
}

write_proc_fixture() {
  local proc=$1
  local mem_kb=${2:-6291456}
  local mem_psi=${3:-0.00}
  local cpu_psi=${4:-0.00}
  local load1=${5:-0.10}
  mkdir -p "$proc/pressure"
  printf 'MemTotal:       12210756 kB\nMemAvailable:   %s kB\nSwapTotal: 0 kB\nSwapFree: 0 kB\n' "$mem_kb" > "$proc/meminfo"
  printf 'some avg10=%s avg60=0.00 avg300=0.00 total=0\nfull avg10=%s avg60=0.00 avg300=0.00 total=0\n' "$mem_psi" "$mem_psi" > "$proc/pressure/memory"
  printf 'some avg10=%s avg60=0.00 avg300=0.00 total=0\nfull avg10=0.00 avg60=0.00 avg300=0.00 total=0\n' "$cpu_psi" > "$proc/pressure/cpu"
  printf 'some avg10=0.00 avg60=0.00 avg300=0.00 total=0\nfull avg10=0.00 avg60=0.00 avg300=0.00 total=0\n' > "$proc/pressure/io"
  printf '%s 0.10 0.10 1/10 123\n' "$load1" > "$proc/loadavg"
}

create_stubs() {
  local stubs=$1
  mkdir -p "$stubs"
  cat > "$stubs/systemd-run" <<'STUB'
#!/usr/bin/env bash
state="${STUB_STATE:?}"
printf '%s\n' "$@" >> "$state/systemd_run_args"
unit=""
for arg in "$@"; do
  case "$arg" in
    --unit=*) unit=${arg#--unit=} ;;
  esac
done
[[ -n $unit ]] || { echo "stub systemd-run: missing --unit" >&2; exit 2; }
touch "$state/systemd_run_started"
if [[ -n ${HGEN_CGROUP_ROOT:-} ]]; then
  cgdir="$HGEN_CGROUP_ROOT/test/$unit.service"
  mkdir -p "$cgdir"
  printf '123456789\n' > "$cgdir/memory.peak"
  printf '1000000\n' > "$cgdir/memory.current"
  printf 'usage_usec 123456\n' > "$cgdir/cpu.stat"
  printf 'oom 0\noom_kill 0\noom_group_kill 0\n' > "$cgdir/memory.events"
  printf '2\n' > "$cgdir/pids.current"
fi
touch "$state/runner_ready-$unit"
mode=$(cat "$state/systemd_run_mode" 2>/dev/null || printf 'success')
case "$mode" in
  delay)
    sleep 0.30
    ;;
  sleep)
    for ((i=0; i<200; i++)); do
      [[ -e "$state/stopped-$unit" ]] && break
      sleep 0.05
    done
    ;;
  success) ;;
  *) echo "stub systemd-run: unknown mode $mode" >&2; exit 2 ;;
esac
printf 'Running as unit: %s.service; invocation ID: stub\n' "$unit"
printf '          Finished with result: success\n'
printf 'Main processes terminated with: code=exited, status=0/SUCCESS\n'
printf '               Service runtime: 12ms\n'
printf '             CPU time consumed: 34ms\n'
printf '                   Memory peak: 5.2M (swap: 0B)\n'
touch "$state/finished-$unit"
exit 0
STUB
  chmod 700 "$stubs/systemd-run"

  cat > "$stubs/systemctl" <<'STUB'
#!/usr/bin/env bash
state="${STUB_STATE:?}"
cmd=""
unit=""
quiet=0
value=0
property=""
for arg in "$@"; do
  case "$arg" in
    --user) ;;
    --quiet|-q) quiet=1 ;;
    --value) value=1 ;;
    --property=*) property=${arg#--property=} ;;
    is-active|show|freeze|thaw|stop|start) cmd=$arg ;;
    -*) ;;
    *) unit=$arg ;;
  esac
done
if [[ -n $cmd ]]; then
  printf '%s %s\n' "$cmd" "${unit:-}" >> "$state/systemctl_calls"
fi
case "$cmd" in
  is-active)
    if [[ $unit == "hermes-gateway.service" ]]; then
      val=$(cat "$state/gateway_active" 2>/dev/null || printf 'active')
    else
      if [[ -e "$state/stopped-$unit" || -e "$state/finished-$unit" ]]; then
        val=inactive
      elif [[ -e "$state/runner_ready-$unit" ]]; then
        val=active
      else
        val=inactive
      fi
    fi
    if [[ $quiet == 1 ]]; then
      [[ $val == active ]] && exit 0 || exit 3
    fi
    printf '%s\n' "$val"
    [[ $val == active ]] && exit 0 || exit 3
    ;;
  show)
    if [[ $property == ControlGroup || -z $property ]]; then
      if [[ $value == 1 ]]; then
        printf '/test/%s.service\n' "$unit"
      else
        printf 'ControlGroup=/test/%s.service\n' "$unit"
      fi
    fi
    exit 0
    ;;
  freeze)
    touch "$state/frozen-$unit"
    exit 0
    ;;
  thaw)
    rm -f "$state/frozen-$unit"
    exit 0
    ;;
  stop)
    touch "$state/stopped-$unit"
    exit 0
    ;;
  *)
    echo "stub systemctl: unsupported $*" >&2
    exit 1
    ;;
esac
STUB
  chmod 700 "$stubs/systemctl"

  cat > "$stubs/ss" <<'STUB'
#!/usr/bin/env bash
cat "${STUB_STATE:?}/ss_output"
STUB
  chmod 700 "$stubs/ss"

  cat > "$stubs/df" <<'STUB'
#!/usr/bin/env bash
avail=$(cat "${STUB_STATE:?}/df_available")
printf 'Filesystem 1024-blocks Used Available Capacity Mounted on\n'
printf 'fakefs 20000000 1000000 %s 10%% /\n' "$avail"
STUB
  chmod 700 "$stubs/df"
}

make_case_env() {
  local name=$1
  CASE_DIR="$TEST_TMP/$name"
  REPO="$CASE_DIR/repo"
  STUBS="$CASE_DIR/stubs"
  STATE="$CASE_DIR/state"
  PROC="$CASE_DIR/proc"
  CG="$CASE_DIR/cg"
  TMPROOT="$CASE_DIR/tmp"
  mkdir -p "$REPO/backend/hgen-pilot" "$STATE" "$TMPROOT" "$CG/test" "$PROC/pressure"
  chmod 700 "$TMPROOT" "$CG"
  cp "$GUARD_SRC" "$REPO/backend/hgen-pilot/guard.sh"
  printf '#!/usr/bin/env bash\necho "fake run.sh HGEN_ROOT=${HGEN_ROOT:-} TMPDIR=${TMPDIR:-} cwd=$(pwd -P)"\n' > "$REPO/backend/hgen-pilot/run.sh"
  chmod 700 "$REPO/backend/hgen-pilot/run.sh"
  write_proc_fixture "$PROC"
  create_stubs "$STUBS"
  printf 'active\n' > "$STATE/gateway_active"
  printf 'success\n' > "$STATE/systemd_run_mode"
  printf '10000000\n' > "$STATE/df_available"
  printf 'State Recv-Q Send-Q Local Address:Port Peer Address:Port Process\nLISTEN 0 512 127.0.0.1:5080 0.0.0.0:*\nLISTEN 0 511 127.0.0.1:5173 0.0.0.0:*\n' > "$STATE/ss_output"
  HGEN_MONITOR_INTERVAL=0.1
}

run_guard_env() {
  if [[ ${USE_DEFAULT_ROOT:-0} == 1 ]]; then
    (
      cd "$REPO"
      env -u HGEN_ROOT \
        PATH="$STUBS:/usr/bin:/bin" \
        TMPDIR="$TMPROOT" \
        HGEN_PROC_ROOT="$PROC" \
        HGEN_CGROUP_ROOT="$CG" \
        STUB_STATE="$STATE" \
        HGEN_MONITOR_INTERVAL="${HGEN_MONITOR_INTERVAL:-0.1}" \
        bash backend/hgen-pilot/guard.sh "$@"
    )
  else
    (
      cd "$REPO"
      env \
        PATH="$STUBS:/usr/bin:/bin" \
        TMPDIR="$TMPROOT" \
        HGEN_ROOT="${HGEN_ROOT_OVERRIDE:-$TMPROOT/hgen}" \
        HGEN_PROC_ROOT="$PROC" \
        HGEN_CGROUP_ROOT="$CG" \
        STUB_STATE="$STATE" \
        HGEN_MONITOR_INTERVAL="${HGEN_MONITOR_INTERVAL:-0.1}" \
        bash backend/hgen-pilot/guard.sh "$@"
    )
  fi
}

start_guard_bg() {
  (
    cd "$REPO"
    exec env \
      PATH="$STUBS:/usr/bin:/bin" \
      TMPDIR="$TMPROOT" \
      HGEN_ROOT="${HGEN_ROOT_OVERRIDE:-$TMPROOT/hgen}" \
      HGEN_PROC_ROOT="$PROC" \
      HGEN_CGROUP_ROOT="$CG" \
      STUB_STATE="$STATE" \
      HGEN_MONITOR_INTERVAL="${HGEN_MONITOR_INTERVAL:-0.1}" \
      bash backend/hgen-pilot/guard.sh "$@"
  ) >"$CASE_DIR/bg.out" 2>"$CASE_DIR/bg.err" &
  LAST_BG_PID=$!
}

assert_guard_preflight_fails() {
  local needle=$1
  local rc=0
  run_guard_env >"$CASE_DIR/out" 2>"$CASE_DIR/err" || rc=$?
  if [[ $rc -eq 0 ]]; then
    printf '    guard unexpectedly succeeded\n' >&2
    return 1
  fi
  assert_contains "$(<"$CASE_DIR/err")" "$needle"
  assert_not_exists "$STATE/systemd_run_started"
}

get_logged_unit() {
  local file=$1 line
  [[ -f $file ]] || return 1
  while IFS= read -r line; do
    if [[ $line == --unit=* ]]; then
      printf '%s\n' "${line#--unit=}"
      return 0
    fi
  done < "$file"
  return 1
}

wait_for_file() {
  local path=$1 max=${2:-100}
  local i
  for ((i = 0; i < max; i++)); do
    [[ -e $path ]] && return 0
    sleep 0.05
  done
  return 1
}

wait_for_pattern() {
  local file=$1 pattern=$2 max=${3:-100}
  local i
  for ((i = 0; i < max; i++)); do
    if [[ -f $file ]] && grep -q -- "$pattern" "$file" 2>/dev/null; then
      return 0
    fi
    sleep 0.05
  done
  return 1
}

assert_all_unit_actions_only_target() {
  local calls=$1 unit=$2
  local action target
  while read -r action target _; do
    case "$action" in
      freeze|thaw|stop)
        if [[ $target != "$unit" ]]; then
          printf '    action %s targeted unexpected unit %s\n' "$action" "$target" >&2
          return 1
        fi
        ;;
    esac
  done < "$calls"
}

test_help_and_usage() {
  local out rc
  rc=0
  out=$(bash "$GUARD_SRC" --help 2>&1) || rc=$?
  assert_eq "$rc" 0
  assert_contains "$out" "Usage:"
  assert_contains "$out" "HGEN_ROOT"
  assert_contains "$out" "metrics"
  assert_contains "$out" "systemd-run"
  rc=0
  out=$(bash "$GUARD_SRC" --not-an-option 2>&1) || rc=$?
  assert_eq "$rc" 2
}

test_preflight_low_memory() {
  make_case_env preflight-low-memory
  write_proc_fixture "$PROC" 3670015 0.00 0.00 0.10
  assert_guard_preflight_fails "MemAvailable"
}

test_preflight_memory_pressure() {
  make_case_env preflight-memory-pressure
  write_proc_fixture "$PROC" 6291456 0.01 0.00 0.10
  assert_guard_preflight_fails "memory pressure"
}

test_preflight_cpu_psi_high() {
  make_case_env preflight-cpu-psi
  write_proc_fixture "$PROC" 6291456 0.00 70.01 0.10
  assert_guard_preflight_fails "CPU PSI"
}

test_preflight_load_high() {
  make_case_env preflight-load
  write_proc_fixture "$PROC" 6291456 0.00 0.00 3.01
  assert_guard_preflight_fails "load1"
}

test_preflight_disk_low() {
  make_case_env preflight-disk
  printf '5242879\n' > "$STATE/df_available"
  assert_guard_preflight_fails "disk"
}

test_preflight_gateway_inactive() {
  make_case_env preflight-gateway
  printf 'inactive\n' > "$STATE/gateway_active"
  assert_guard_preflight_fails "hermes-gateway"
}

test_preflight_port_5080_missing() {
  make_case_env preflight-port-5080
  printf 'State Recv-Q Send-Q Local Address:Port Peer Address:Port Process\nLISTEN 0 511 127.0.0.1:5173 0.0.0.0:*\n' > "$STATE/ss_output"
  assert_guard_preflight_fails "5080"
}

test_preflight_port_5173_missing() {
  make_case_env preflight-port-5173
  printf 'State Recv-Q Send-Q Local Address:Port Peer Address:Port Process\nLISTEN 0 512 127.0.0.1:5080 0.0.0.0:*\n' > "$STATE/ss_output"
  assert_guard_preflight_fails "5173"
}

test_preflight_missing_run_sh() {
  make_case_env preflight-run-sh
  mv "$REPO/backend/hgen-pilot/run.sh" "$CASE_DIR/run.sh.saved"
  assert_guard_preflight_fails "run.sh"
}

test_preflight_boundaries_pass() {
  make_case_env preflight-boundaries
  write_proc_fixture "$PROC" 3670016 0.00 70.00 3.00
  printf '5242880\n' > "$STATE/df_available"
  printf 'delay\n' > "$STATE/systemd_run_mode"
  local rc=0
  run_guard_env >"$CASE_DIR/out" 2>"$CASE_DIR/err" || rc=$?
  assert_eq "$rc" 0
  assert_file_contains "$STATE/systemd_run_args" "--property=CPUQuota=50%"
}

test_success_launch_args_and_evidence() {
  make_case_env success
  printf 'delay\n' > "$STATE/systemd_run_mode"
  local rc=0
  run_guard_env >"$CASE_DIR/out" 2>"$CASE_DIR/err" || rc=$?
  if [[ $rc -ne 0 ]]; then
    printf '%s\n' "$(<"$CASE_DIR/err")" >&2
  fi
  assert_eq "$rc" 0

  local root="$TMPROOT/hgen"
  assert_eq "$(stat -c '%a' "$root")" "700"
  assert_eq "$(stat -c '%a' "$root/logs")" "700"
  assert_eq "$(stat -c '%a' "$root/metrics")" "700"
  assert_eq "$(stat -c '%a' "$root/pg")" "700"

  local args="$STATE/systemd_run_args"
  assert_file_contains "$args" "--user"
  assert_file_contains "$args" "--unit=hgen-pilot-"
  assert_file_contains "$args" "--collect"
  assert_file_contains "$args" "--wait"
  assert_file_contains "$args" "--working-directory=$REPO"
  assert_file_contains "$args" "--property=CPUQuota=50%"
  assert_file_contains "$args" "--property=CPUWeight=50"
  assert_file_contains "$args" "--property=MemoryHigh=1G"
  assert_file_contains "$args" "--property=MemoryMax=1536M"
  assert_file_contains "$args" "--property=MemorySwapMax=0"
  assert_file_contains "$args" "--property=TasksMax=64"
  assert_file_contains "$args" "--property=OOMPolicy=kill"
  assert_file_contains "$args" "--property=KillMode=control-group"
  assert_file_contains "$args" "--property=RuntimeMaxSec=30min"
  assert_file_contains "$args" "--setenv=DOTNET_PROCESSOR_COUNT=1"
  assert_file_contains "$args" "--setenv=HGEN_ROOT=$root"
  assert_file_contains "$args" "--setenv=TMPDIR=$TMPROOT"
  assert_file_contains "$args" "StandardOutput=append:$root/logs/service-hgen-pilot-"
  assert_file_contains "$args" "StandardError=append:$root/logs/service-hgen-pilot-"
  assert_file_contains "$args" "__in_cgroup"

  local out
  out=$(<"$CASE_DIR/out")
  assert_contains "$out" "HGEN guard report:"
  assert_contains "$out" "Peak memory evidence:"
  assert_contains "$out" "CPU evidence:"
  assert_contains "$out" "elapsed="

  local latest="$root/metrics/evidence.txt"
  assert_file_contains "$latest" "stop_reason: completed"
  assert_file_contains "$latest" "peak_memory_bytes_cgroup: 123456789"
  assert_file_contains "$latest" "peak_cpu_usage_usec_cgroup: 123456"
  assert_file_contains "$latest" "systemd_memory_peak: 5.2M (swap: 0B)"
  assert_file_contains "$latest" "systemd_cpu_time: 34ms"
  assert_file_contains "$latest" "elapsed_ms:"
  assert_file_contains "$root/metrics/monitor.tsv" "cpu_psi_some10"
  assert_file_contains "$root/metrics/monitor.tsv" "123456"
  assert_file_contains "$root/metrics/evidence.tsv" "completed"
  assert_file_contains "$root/logs/guard.log" "preflight ok"

  local srlog
  srlog=$(printf '%s\n' "$root"/logs/systemd-run-*.log)
  [[ -f $srlog ]] || return 1
  assert_file_contains "$srlog" "Finished with result: success"
}

test_resume_default_root_preserved() {
  make_case_env resume
  USE_DEFAULT_ROOT=1
  local rc=0
  run_guard_env >"$CASE_DIR/out1" 2>"$CASE_DIR/err1" || rc=$?
  assert_eq "$rc" 0
  local root="$TMPROOT/hgen"
  assert_eq "$(stat -c '%a' "$root")" "700"
  printf 'keep-me\n' > "$root/keep.txt"
  local before
  before=$(wc -l < "$root/logs/guard.log")

  rc=0
  run_guard_env >"$CASE_DIR/out2" 2>"$CASE_DIR/err2" || rc=$?
  assert_eq "$rc" 0
  assert_file_contains "$root/keep.txt" "keep-me"
  local after
  after=$(wc -l < "$root/logs/guard.log")
  [[ $after -gt $before ]] || return 1
  assert_contains "$(<"$CASE_DIR/err2")" "resuming existing private HGEN_ROOT"
}

test_insecure_root_mode_fails() {
  make_case_env root-mode
  mkdir -m 755 "$TMPROOT/hgen"
  chmod 755 "$TMPROOT/hgen"
  local rc=0
  run_guard_env >"$CASE_DIR/out" 2>"$CASE_DIR/err" || rc=$?
  [[ $rc -ne 0 ]] || return 1
  assert_contains "$(<"$CASE_DIR/err")" "mode is 755"
  assert_not_exists "$STATE/systemd_run_started"
}

test_symlink_root_fails() {
  make_case_env root-symlink
  mkdir -m 700 "$CASE_DIR/real-root"
  ln -s "$CASE_DIR/real-root" "$TMPROOT/hgen"
  local rc=0
  run_guard_env >"$CASE_DIR/out" 2>"$CASE_DIR/err" || rc=$?
  [[ $rc -ne 0 ]] || return 1
  assert_contains "$(<"$CASE_DIR/err")" "symlink"
  assert_not_exists "$STATE/systemd_run_started"
}

test_root_outside_tmpdir_fails() {
  make_case_env root-outside
  HGEN_ROOT_OVERRIDE="$CASE_DIR/outside/hgen"
  local rc=0
  run_guard_env >"$CASE_DIR/out" 2>"$CASE_DIR/err" || rc=$?
  [[ $rc -ne 0 ]] || return 1
  assert_contains "$(<"$CASE_DIR/err")" "under TMPDIR"
  assert_not_exists "$STATE/systemd_run_started"
}

test_root_too_long_fails() {
  make_case_env root-long
  local long_path="$TMPROOT/$(printf 'x%.0s' {1..100})"
  HGEN_ROOT_OVERRIDE="$long_path"
  local rc=0
  run_guard_env >"$CASE_DIR/out" 2>"$CASE_DIR/err" || rc=$?
  [[ $rc -ne 0 ]] || return 1
  assert_contains "$(<"$CASE_DIR/err")" "too long"
  assert_not_exists "$STATE/systemd_run_started"
  assert_not_exists "$long_path"
}

test_verify_cgroup_caps() {
  local dir="$TEST_TMP/inner-caps"
  local cg="$dir/cg"
  local root="$dir/root"
  mkdir -p "$cg" "$root/logs"
  printf '50000 100000\n' > "$cg/cpu.max"
  printf '50\n' > "$cg/cpu.weight"
  printf '1073741824\n' > "$cg/memory.high"
  printf '1610612736\n' > "$cg/memory.max"
  printf '0\n' > "$cg/memory.swap.max"
  printf '64\n' > "$cg/pids.max"
  source "$GUARD_SRC"
  verify_cgroup_caps "$cg" "unit-ok" "$root"
  assert_file_contains "$root/logs/cgroup-verify.txt" "cpu.max=50000 100000"
  assert_file_contains "$root/logs/cgroup-verify.txt" "memory.max=1610612736"
  assert_file_contains "$root/logs/cgroup-verify.txt" "pids.max=64"

  printf '100000 100000\n' > "$cg/cpu.max"
  local rc=0
  verify_cgroup_caps "$cg" "unit-bad" "$root" >"$dir/out" 2>"$dir/err" || rc=$?
  [[ $rc -ne 0 ]] || return 1
  assert_contains "$(<"$dir/err")" "mismatch cpu.max"

  printf '50000 100000\n' > "$cg/cpu.max"
  mv "$cg/memory.high" "$cg/memory.high.saved"
  rc=0
  verify_cgroup_caps "$cg" "unit-missing" "$root" >"$dir/out" 2>"$dir/err" || rc=$?
  [[ $rc -ne 0 ]] || return 1
  assert_contains "$(<"$dir/err")" "missing/unreadable"
}

test_in_cgroup_fails_closed_outside_unit() {
  make_case_env inner-outside
  printf '#!/usr/bin/env bash\ntouch "%s/run-called"\n' "$CASE_DIR" > "$REPO/backend/hgen-pilot/run.sh"
  chmod 700 "$REPO/backend/hgen-pilot/run.sh"
  local rc=0
  (
    cd "$REPO"
    env PATH="$STUBS:/usr/bin:/bin" \
      DOTNET_PROCESSOR_COUNT=1 \
      HGEN_ROOT="$TMPROOT/hgen" \
      TMPDIR="$TMPROOT" \
      bash backend/hgen-pilot/guard.sh __in_cgroup fakeunit "$TMPROOT/hgen"
  ) >"$CASE_DIR/out" 2>"$CASE_DIR/err" || rc=$?
  [[ $rc -ne 0 ]] || return 1
  assert_not_exists "$CASE_DIR/run-called"
  assert_contains "$(<"$CASE_DIR/err")" "own transient unit"
}

test_monitor_helper_decisions() {
  source "$GUARD_SRC"
  local r
  r=$(freeze_reason 70.01 0.10 0.00)
  assert_eq "$r" "cpu-psi"
  r=$(freeze_reason 0.00 3.51 0.00)
  assert_eq "$r" "load"
  r=$(freeze_reason 0.00 0.10 20.01)
  assert_eq "$r" "io-psi"
  r=""
  r=$(freeze_reason 70.00 3.50 20.00) || r=""
  assert_eq "$r" ""

  r=$(host_stop_reason 1572863 0.00 0.00 5000000)
  assert_eq "$r" "low-memory"
  r=""
  r=$(host_stop_reason 1572864 0.00 0.00 5242880) || r=""
  assert_eq "$r" ""
  r=$(host_stop_reason 5000000 0.01 0.00 5000000)
  assert_eq "$r" "memory-pressure"
  r=$(host_stop_reason 5000000 0.00 0.01 5000000)
  assert_eq "$r" "memory-pressure"
  r=$(host_stop_reason 5000000 0.00 0.00 5242879)
  assert_eq "$r" "low-disk"

  local dir="$TEST_TMP/helper-events"
  mkdir -p "$dir"
  printf 'oom 0\noom_kill 0\noom_group_kill 0\n' > "$dir/no-oom"
  printf 'oom 0\noom_kill 1\noom_group_kill 0\n' > "$dir/oom"
  if cgroup_oom_detected "$dir/no-oom"; then
    return 1
  fi
  cgroup_oom_detected "$dir/oom"

  MAX_RUNTIME_SEC=1
  if timeout_reached 999; then
    return 1
  fi
  timeout_reached 1000
}

test_monitor_health_helpers() {
  make_case_env monitor-health
  export PATH="$STUBS:/usr/bin:/bin"
  export STUB_STATE="$STATE"
  source "$GUARD_SRC"
  local r
  r=""
  r=$(health_stop_reason) || r=""
  assert_eq "$r" ""
  printf 'inactive\n' > "$STATE/gateway_active"
  r=$(health_stop_reason)
  assert_eq "$r" "hermes-down"
  printf 'active\n' > "$STATE/gateway_active"
  printf 'State Recv-Q Send-Q Local Address:Port Peer Address:Port Process\nLISTEN 0 512 127.0.0.1:5080 0.0.0.0:*\n' > "$STATE/ss_output"
  r=$(health_stop_reason)
  assert_eq "$r" "exchange-down-5173"
  printf 'State Recv-Q Send-Q Local Address:Port Peer Address:Port Process\nLISTEN 0 511 127.0.0.1:5173 0.0.0.0:*\n' > "$STATE/ss_output"
  r=$(health_stop_reason)
  assert_eq "$r" "exchange-down-5080"
}

test_monitor_freeze_thaw_and_stop() {
  make_case_env monitor-freeze
  printf 'sleep\n' > "$STATE/systemd_run_mode"
  HGEN_MONITOR_INTERVAL=0.1
  start_guard_bg
  local gpid=$LAST_BG_PID
  wait_for_file "$STATE/systemd_run_started" 100
  local unit
  unit=$(get_logged_unit "$STATE/systemd_run_args")
  [[ -n $unit ]] || return 1
  wait_for_file "$STATE/runner_ready-$unit" 100

  printf 'some avg10=85.00 avg60=0.00 avg300=0.00 total=0\nfull avg10=0.00 avg60=0.00 avg300=0.00 total=0\n' > "$PROC/pressure/cpu"
  wait_for_pattern "$STATE/systemctl_calls" "^freeze $unit$" 120
  wait_for_pattern "$TMPROOT/hgen/logs/guard.log" "froze own unit $unit" 120
  assert_file_contains "$TMPROOT/hgen/logs/guard.log" "froze own unit $unit"

  printf 'some avg10=0.00 avg60=0.00 avg300=0.00 total=0\nfull avg10=0.00 avg60=0.00 avg300=0.00 total=0\n' > "$PROC/pressure/cpu"
  wait_for_pattern "$STATE/systemctl_calls" "^thaw $unit$" 120

  printf 'MemTotal:       12210756 kB\nMemAvailable:   1048576 kB\nSwapTotal: 0 kB\nSwapFree: 0 kB\n' > "$PROC/meminfo"
  local i
  for ((i = 0; i < 120; i++)); do
    kill -0 "$gpid" 2>/dev/null || break
    sleep 0.05
  done
  if kill -0 "$gpid" 2>/dev/null; then
    kill -KILL "$gpid" 2>/dev/null || true
    wait "$gpid" 2>/dev/null || true
    printf '    guard did not stop after low memory\n' >&2
    return 1
  fi
  local rc=0
  wait "$gpid" || rc=$?
  assert_eq "$rc" "3"
  assert_file_contains "$STATE/systemctl_calls" "stop $unit"
  assert_file_contains "$TMPROOT/hgen/logs/guard.log" "stopping own unit $unit: low-memory"
  assert_file_contains "$TMPROOT/hgen/metrics/evidence.txt" "stop_reason: low-memory"
  assert_all_unit_actions_only_target "$STATE/systemctl_calls" "$unit"
}

test_signal_trap_stops_only_own_unit() {
  make_case_env signal-cleanup
  printf 'sleep\n' > "$STATE/systemd_run_mode"
  HGEN_MONITOR_INTERVAL=0.1
  start_guard_bg
  local gpid=$LAST_BG_PID
  wait_for_file "$STATE/systemd_run_started" 100
  local unit
  unit=$(get_logged_unit "$STATE/systemd_run_args")
  [[ -n $unit ]] || return 1
  wait_for_file "$STATE/runner_ready-$unit" 100

  kill -TERM "$gpid"
  local i
  for ((i = 0; i < 120; i++)); do
    kill -0 "$gpid" 2>/dev/null || break
    sleep 0.05
  done
  if kill -0 "$gpid" 2>/dev/null; then
    kill -KILL "$gpid" 2>/dev/null || true
    wait "$gpid" 2>/dev/null || true
    printf '    guard did not exit after TERM\n' >&2
    return 1
  fi
  local rc=0
  wait "$gpid" || rc=$?
  assert_eq "$rc" "143"
  assert_file_contains "$STATE/systemctl_calls" "stop $unit"
  assert_file_contains "$TMPROOT/hgen/logs/guard.log" "received SIGTERM"
  assert_file_contains "$TMPROOT/hgen/metrics/evidence.txt" "stop_reason: signal:TERM"
  assert_all_unit_actions_only_target "$STATE/systemctl_calls" "$unit"
}

test_resumed_leaf_symlink_rejected() {
  local leaf=$1
  local case_name="leaf-${leaf//\//-}"
  make_case_env "$case_name"
  local root="$TMPROOT/hgen"
  mkdir -p "$root/logs" "$root/metrics" "$root/pg"
  chmod 700 "$root" "$root/logs" "$root/metrics" "$root/pg"
  local sentinel="$CASE_DIR/sentinel-target"
  printf 'SENTINEL-%s\n' "$leaf" > "$sentinel"
  chmod 600 "$sentinel"
  local before
  before=$(<"$sentinel")
  ln -s "$sentinel" "$root/$leaf"
  local rc=0
  run_guard_env >"$CASE_DIR/out" 2>"$CASE_DIR/err" || rc=$?
  if [[ $rc -eq 0 ]]; then
    printf '    guard unexpectedly accepted symlink leaf %s\n' "$leaf" >&2
    return 1
  fi
  local after
  after=$(<"$sentinel")
  if [[ $after != "$before" ]]; then
    printf '    sentinel target modified for leaf %s\n' "$leaf" >&2
    return 1
  fi
  assert_not_exists "$STATE/systemd_run_started"
  assert_contains "$(<"$CASE_DIR/err")" "symlink"
}

test_symlink_guard_lock() {
  test_resumed_leaf_symlink_rejected "guard.lock"
}

test_symlink_guard_log() {
  test_resumed_leaf_symlink_rejected "logs/guard.log"
}

test_symlink_evidence_latest() {
  test_resumed_leaf_symlink_rejected "metrics/evidence.txt"
}

test_symlink_monitor_tsv() {
  test_resumed_leaf_symlink_rejected "metrics/monitor.tsv"
}

test_symlink_evidence_tsv() {
  test_resumed_leaf_symlink_rejected "metrics/evidence.tsv"
}

test_symlink_cgroup_verify() {
  test_resumed_leaf_symlink_rejected "logs/cgroup-verify.txt"
}

test_lock_not_truncated_and_no_log_before_lock() {
  make_case_env lock-sentinel
  local root="$TMPROOT/hgen"
  mkdir -p "$root/logs" "$root/metrics" "$root/pg"
  chmod 700 "$root" "$root/logs" "$root/metrics" "$root/pg"
  printf 'LOCK-KEEP\n' > "$root/guard.lock"
  chmod 600 "$root/guard.lock"
  printf 'LOG-KEEP\n' > "$root/logs/guard.log"
  chmod 600 "$root/logs/guard.log"
  local held="$CASE_DIR/lock-held"
  (
    flock 9
    touch "$held"
    sleep 5
  ) 9>>"$root/guard.lock" &
  local holder=$!
  wait_for_file "$held" 100
  local rc=0
  run_guard_env >"$CASE_DIR/out" 2>"$CASE_DIR/err" || rc=$?
  kill "$holder" 2>/dev/null || true
  wait "$holder" 2>/dev/null || true
  if [[ $rc -eq 0 ]]; then
    printf '    guard unexpectedly ignored held lock\n' >&2
    return 1
  fi
  assert_contains "$(<"$root/guard.lock")" "LOCK-KEEP"
  assert_contains "$(<"$root/logs/guard.log")" "LOG-KEEP"
  assert_eq "$(wc -l < "$root/logs/guard.log")" "1"
  assert_not_exists "$STATE/systemd_run_started"
}

run_case "help and usage" test_help_and_usage
run_case "preflight fails on MemAvailable below 3.5 GiB" test_preflight_low_memory
run_case "preflight fails on memory pressure" test_preflight_memory_pressure
run_case "preflight fails on CPU PSI above 70" test_preflight_cpu_psi_high
run_case "preflight fails on load1 above 3" test_preflight_load_high
run_case "preflight fails on disk below 5 GiB" test_preflight_disk_low
run_case "preflight fails when hermes-gateway is inactive" test_preflight_gateway_inactive
run_case "preflight fails when port 5080 is not listening" test_preflight_port_5080_missing
run_case "preflight fails when port 5173 is not listening" test_preflight_port_5173_missing
run_case "preflight fails when run.sh is missing" test_preflight_missing_run_sh
run_case "preflight accepts exact thresholds" test_preflight_boundaries_pass
run_case "success launches hardened unit and retains evidence" test_success_launch_args_and_evidence
run_case "default HGEN_ROOT resumes by path and stays private" test_resume_default_root_preserved
run_case "existing insecure HGEN_ROOT mode fails closed" test_insecure_root_mode_fails
run_case "symlink HGEN_ROOT fails closed" test_symlink_root_fails
run_case "HGEN_ROOT outside TMPDIR fails closed" test_root_outside_tmpdir_fails
run_case "too-long HGEN_ROOT fails closed" test_root_too_long_fails
run_case "in-cgroup cap verification enforces exact values" test_verify_cgroup_caps
run_case "in-cgroup bootstrap fails closed outside own unit" test_in_cgroup_fails_closed_outside_unit
run_case "monitor helper thresholds and stop decisions" test_monitor_helper_decisions
run_case "monitor health checks gateway and passive ports" test_monitor_health_helpers
run_case "monitor freezes, thaws, and stops on low memory" test_monitor_freeze_thaw_and_stop
run_case "signal trap stops only its own unit" test_signal_trap_stops_only_own_unit
run_case "resumed root rejects symlinked guard.lock" test_symlink_guard_lock
run_case "resumed root rejects symlinked logs/guard.log" test_symlink_guard_log
run_case "resumed root rejects symlinked metrics/evidence.txt" test_symlink_evidence_latest
run_case "resumed root rejects symlinked metrics/monitor.tsv" test_symlink_monitor_tsv
run_case "resumed root rejects symlinked metrics/evidence.tsv" test_symlink_evidence_tsv
run_case "resumed root rejects symlinked logs/cgroup-verify.txt" test_symlink_cgroup_verify
run_case "lock is not truncated and no log written before lock" test_lock_not_truncated_and_no_log_before_lock

printf '1..%d\n' "$TESTS"
printf '# tests: %d, passed: %d, failed: %d\n' "$TESTS" "$PASS" "$FAIL"
[[ $FAIL -eq 0 ]]
