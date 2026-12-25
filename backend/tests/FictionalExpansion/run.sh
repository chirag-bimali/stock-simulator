#!/usr/bin/env bash
# Disposable socket-only PostgreSQL rehearsal. Never reads appsettings or connects to a shared DB.
set -euo pipefail
cd "$(dirname "$0")"
pg=$(pg_config --bindir)
"${DOTNET:-dotnet}" build FictionalExpansion.csproj -p:NuGetAudit=false --disable-build-servers -m:1
root=$(mktemp -d "${TMPDIR:?Set TMPDIR to the Hermes profile scratch directory}/fictional-expansion.XXXXXXXX")
cleanup() {
  if [[ -f "$root/data/postmaster.pid" ]]; then "$pg/pg_ctl" -D "$root/data" -m immediate -w stop >/dev/null; fi
  rm -rf -- "$root"
}
trap cleanup EXIT
"$pg/initdb" -D "$root/data" -U expansion_test -A trust --no-locale --no-sync >/dev/null
"$pg/pg_ctl" -D "$root/data" -l "$root/postgres.log" -o "-F -c shared_buffers=8MB -c max_connections=12 -c listen_addresses='' -k '$root'" -w start >/dev/null
"${DOTNET:-dotnet}" bin/Debug/net8.0/FictionalExpansion.dll "$root"
