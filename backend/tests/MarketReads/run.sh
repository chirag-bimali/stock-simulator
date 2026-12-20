#!/usr/bin/env bash
# Run as a non-root user; requires .NET 8 and PostgreSQL 14+ server tools.
set -euo pipefail
cd "$(dirname "$0")"
pg=$(pg_config --bindir)
"${DOTNET:-dotnet}" build MarketReads.csproj -p:NuGetAudit=false --disable-build-servers -m:1
root=$(mktemp -d "${TMPDIR:-/tmp}/market-reads.XXXXXXXX")
cleanup() {
  if [[ -f "$root/data/postmaster.pid" ]]; then "$pg/pg_ctl" -D "$root/data" -m immediate -w stop >/dev/null; fi
  rm -rf -- "$root"
}
trap cleanup EXIT
"$pg/initdb" -D "$root/data" -U market_test -A trust --no-locale --no-sync >/dev/null
"$pg/pg_ctl" -D "$root/data" -l "$root/postgres.log" -o "-F -c shared_buffers=8MB -c max_connections=12 -c listen_addresses='' -k '$root'" -w start >/dev/null
# A private Unix socket only; never use application settings or a shared database.
"${DOTNET:-dotnet}" bin/Debug/net8.0/MarketReads.dll "$root"
