#!/usr/bin/env bash
# Runs only against a disposable private PostgreSQL cluster; no shared DB or app host is used.
set -euo pipefail
cd "$(dirname "$0")"
pg=$(pg_config --bindir)
"${DOTNET:-dotnet}" build ManagedCompose.csproj -p:NuGetAudit=false --disable-build-servers -m:1
root=$(mktemp -d "${TMPDIR:?Set TMPDIR to an isolated scratch directory}/managed-compose.XXXXXXXX")
api_pid=""
cleanup() {
  if [[ -n "$api_pid" ]]; then kill "$api_pid" >/dev/null 2>&1 || true; wait "$api_pid" >/dev/null 2>&1 || true; fi
  if [[ -f "$root/data/postmaster.pid" ]]; then "$pg/pg_ctl" -D "$root/data" -m immediate -w stop >/dev/null; fi
  rm -rf -- "$root"
}
trap cleanup EXIT
"$pg/initdb" -D "$root/data" -U managed_test -A trust --no-locale --no-sync >/dev/null
"$pg/pg_ctl" -D "$root/data" -l "$root/postgres.log" -o "-F -c shared_buffers=8MB -c max_connections=12 -c listen_addresses='' -k '$root'" -w start >/dev/null
"${DOTNET:-dotnet}" bin/Debug/net8.0/ManagedCompose.dll "$root"

api_dll="$PWD/bin/Debug/net8.0/StockExchange.Api.dll"
import_connection="Host=$root;Username=managed_test;Database=managed_import;Pooling=false;Timeout=3;Command Timeout=5"
Logging__LogLevel__Default=Warning \
STOCK_EXCHANGE_MANAGED_MODE=verify-import \
STOCK_EXCHANGE_EXPECTED_DATABASE_ID=d8bc211e-e4b1-42b0-9621-1596aac18ab7 \
STOCK_EXCHANGE_EXPECTED_DATABASE_NAME=managed_import \
STOCK_EXCHANGE_DATABASE_CONNECTION_STRING="$import_connection" \
  "${DOTNET:-dotnet}" "$api_dll"
echo "PASS: API verify-import mode exits after validation"

"$pg/createdb" -h "$root" -U managed_test managed_program_fresh
fresh_connection="Host=$root;Username=managed_test;Database=managed_program_fresh;Pooling=false;Timeout=3;Command Timeout=5"
Logging__LogLevel__Default=Warning \
STOCK_EXCHANGE_MANAGED_MODE=initialize-fresh \
STOCK_EXCHANGE_EXPECTED_DATABASE_ID=e51e10f6-e305-4963-87ec-4c44b498a2e3 \
STOCK_EXCHANGE_EXPECTED_DATABASE_NAME=managed_program_fresh \
STOCK_EXCHANGE_DATABASE_CONNECTION_STRING="$fresh_connection" \
  "${DOTNET:-dotnet}" "$api_dll"
echo "PASS: API initialize-fresh mode exits after one-time initialization"

port=$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1", 0)); print(s.getsockname()[1]); s.close()')
base_url="http://127.0.0.1:$port"
ASPNETCORE_URLS="$base_url" \
Logging__LogLevel__Default=Warning \
STOCK_EXCHANGE_MANAGED_MODE=serve \
STOCK_EXCHANGE_EXPECTED_DATABASE_ID=e51e10f6-e305-4963-87ec-4c44b498a2e3 \
STOCK_EXCHANGE_EXPECTED_DATABASE_NAME=managed_program_fresh \
STOCK_EXCHANGE_DATABASE_CONNECTION_STRING="$fresh_connection" \
  "${DOTNET:-dotnet}" "$api_dll" >"$root/api.log" 2>&1 &
api_pid=$!
ready=0
for _ in $(seq 1 40); do
  if curl -fsS "$base_url/api/ready" >/dev/null 2>&1; then ready=1; break; fi
  if ! kill -0 "$api_pid" >/dev/null 2>&1; then cat "$root/api.log"; exit 1; fi
  sleep 0.25
done
if [[ "$ready" != 1 ]]; then cat "$root/api.log"; exit 1; fi
curl -fsS "$base_url/api/health" >/dev/null
"$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -v ON_ERROR_STOP=1 \
  -c 'INSERT INTO "Ipos" ("CompanyUserId", "CompanyName", "Symbol", "Sector", "Description", "ContactEmail", "ContactPhone", "TotalShares", "SharesApplied", "PricePerShare", "Status", "ProposedOpenDate", "OpenDate", "RejectionReason", "SubmittedAt") VALUES (3, $$Managed QA IPO$$, $$QAIPO$$, $$Test$$, $$managed readiness test$$, $$qa@example.test$$, $$000$$, 1000, 0, 10, 1, now() - interval $$2 days$$, now() - interval $$1 day$$, $$$$, now())' >/dev/null
sleep 6
order_count=$("$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -At -c 'SELECT count(*) FROM "Orders"')
ipo_status=$("$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -At -c "SELECT \"Status\" FROM \"Ipos\" WHERE \"Symbol\" = 'QAIPO'")
if [[ "$order_count" != 0 || "$ipo_status" != 1 ]]; then
  echo "Managed serve unexpectedly enabled background workers (orders=$order_count, IPO status=$ipo_status)" >&2
  exit 1
fi
"$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -v ON_ERROR_STOP=1 -c 'DROP TABLE "Stocks" CASCADE' >/dev/null
ready_status=$(curl -sS -o /dev/null -w '%{http_code}' "$base_url/api/ready")
if [[ "$ready_status" != 503 ]]; then echo "Expected readiness 503 after dropping required schema; got $ready_status" >&2; exit 1; fi
curl -fsS "$base_url/api/health" >/dev/null
kill "$api_pid"
wait "$api_pid" >/dev/null 2>&1 || true
api_pid=""
echo "PASS: API serve mode exposes read-only readiness; incomplete schema fails readiness while liveness stays up"
