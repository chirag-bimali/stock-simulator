#!/usr/bin/env bash
# Private-socket disposable PostgreSQL test harness for the offline HGEN promotion importer.
# Run via backend/hgen-promotion/test.sh inside the capped systemd user unit.
set -euo pipefail
cd "$(dirname "$0")"
dotnet=${DOTNET:-}
if [[ -z "$dotnet" ]]; then
  if command -v dotnet >/dev/null 2>&1; then dotnet=dotnet
  elif [[ -x /home/ubuntu/.dotnet/dotnet ]]; then dotnet=/home/ubuntu/.dotnet/dotnet
  else echo "dotnet not found" >&2; exit 1; fi
fi
pg=$(pg_config --bindir)
root=$(mktemp -d "${TMPDIR:?}/hgen-promotion-tests.XXXXXX")
cleanup() {
  if [[ -f "$root/data/postmaster.pid" ]]; then
    "$pg/pg_ctl" -D "$root/data" -m immediate -w stop >/dev/null 2>&1 || true
  fi
  rm -rf -- "$root"
}
trap cleanup EXIT
"$pg/initdb" -D "$root/data" -U hgen_test -A trust --no-locale --no-sync >/dev/null
"$pg/pg_ctl" -D "$root/data" -l "$root/postgres.log" \
  -o "-F -c shared_buffers=16MB -c max_connections=12 -c listen_addresses='' -c unix_socket_directories='$root' -c port=5432" \
  -w start >/dev/null
"$dotnet" build HgenPromotionTests.csproj -p:NuGetAudit=false --disable-build-servers -m:1 --nologo -v:q
"$dotnet" bin/Debug/net8.0/HgenPromotionTests.dll "$root"
