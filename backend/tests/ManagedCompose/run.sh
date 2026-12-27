#!/usr/bin/env bash
# Runs only against a disposable private PostgreSQL cluster; no shared DB or app host is used.
set -euo pipefail
ulimit -c 0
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
for invalid_key in '' short; do
  if Jwt__Secret="$invalid_key" "${DOTNET:-dotnet}" "$api_dll" >"$root/jwt-startup.log" 2>&1; then
    echo "API unexpectedly started without a valid signing key" >&2
    exit 1
  fi
  grep -Fq 'Set Jwt__Secret' "$root/jwt-startup.log"
done
echo "PASS: API rejects empty and undersized signing keys before database access"
Jwt__Secret=$(openssl rand -hex 32)
export Jwt__Secret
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
test_admin_password=$(openssl rand -hex 32)
Bootstrap__AdminPassword="$test_admin_password" \
Logging__LogLevel__Default=Warning \
STOCK_EXCHANGE_MANAGED_MODE=initialize-fresh \
STOCK_EXCHANGE_EXPECTED_DATABASE_ID=e51e10f6-e305-4963-87ec-4c44b498a2e3 \
STOCK_EXCHANGE_EXPECTED_DATABASE_NAME=managed_program_fresh \
STOCK_EXCHANGE_DATABASE_CONNECTION_STRING="$fresh_connection" \
  "${DOTNET:-dotnet}" "$api_dll"
echo "PASS: API initialize-fresh mode exits after one-time initialization"

STOCK_EXCHANGE_MANAGED_MODE=serve \
STOCK_EXCHANGE_EXPECTED_DATABASE_ID=e51e10f6-e305-4963-87ec-4c44b498a2e3 \
STOCK_EXCHANGE_EXPECTED_DATABASE_NAME=managed_program_fresh \
STOCK_EXCHANGE_DATABASE_CONNECTION_STRING="$fresh_connection" \
  timeout 10s "${DOTNET:-dotnet}" "$api_dll" --secure-demo-accounts >"$root/secure-demo.log" 2>&1
echo "PASS: demo account maintenance exits without serving or replacing private credentials"

if {
  timeout 10s env \
    STOCK_EXCHANGE_MANAGED_MODE=initialize-fresh \
    STOCK_EXCHANGE_EXPECTED_DATABASE_ID=e51e10f6-e305-4963-87ec-4c44b498a2e3 \
    STOCK_EXCHANGE_EXPECTED_DATABASE_NAME=managed_program_fresh \
    STOCK_EXCHANGE_DATABASE_CONNECTION_STRING="$fresh_connection" \
    FictionalExpansion__Enabled=true \
    Logging__LogLevel__Default=Warning \
    "${DOTNET:-dotnet}" "$api_dll" >"$root/managed-expansion-enabled.log" 2>&1
} 2>/dev/null; then
  echo "Managed mode unexpectedly accepted FictionalExpansion:Enabled=true" >&2
  exit 1
fi
if ! grep -Fq "FictionalExpansion:Enabled must be false in managed database mode." "$root/managed-expansion-enabled.log"; then
  cat "$root/managed-expansion-enabled.log" >&2
  echo "Managed mode did not reject FictionalExpansion:Enabled=true before database initialization" >&2
  exit 1
fi
echo "PASS: managed API rejects FictionalExpansion:Enabled=true before database access"

pick_port() {
  python3 -c "import socket; s=socket.socket(); s.bind(('127.0.0.1', 0)); print(s.getsockname()[1]); s.close()"
}

port=$(pick_port)
base_url="http://127.0.0.1:$port"
ASPNETCORE_URLS="$base_url" \
Logging__LogLevel__Default=Warning \
STOCK_EXCHANGE_MANAGED_MODE=serve \
STOCK_EXCHANGE_EXPECTED_DATABASE_ID=e51e10f6-e305-4963-87ec-4c44b498a2e3 \
STOCK_EXCHANGE_EXPECTED_DATABASE_NAME=managed_program_fresh \
STOCK_EXCHANGE_DATABASE_CONNECTION_STRING="$fresh_connection" \
  "${DOTNET:-dotnet}" "$api_dll" >"$root/api-managed-default.log" 2>&1 &
api_pid=$!
ready=0
for _ in $(seq 1 40); do
  if curl -fsS "$base_url/api/ready" >/dev/null 2>&1; then ready=1; break; fi
  if ! kill -0 "$api_pid" >/dev/null 2>&1; then cat "$root/api-managed-default.log"; exit 1; fi
  sleep 0.25
done
if [[ "$ready" != 1 ]]; then cat "$root/api-managed-default.log"; exit 1; fi
curl -fsS "$base_url/api/health" >/dev/null
TEST_ADMIN_PASSWORD="$test_admin_password" python3 - "$base_url" <<'PY'
import json, os, sys
from urllib.error import HTTPError
from urllib.request import Request, urlopen

def post(path, body, token=None, expected=200):
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = "Bearer " + token
    request = Request(sys.argv[1] + "/api/" + path, data=json.dumps(body).encode(), headers=headers)
    try:
        with urlopen(request) as response:
            assert response.status == expected, path
            return json.load(response)
    except HTTPError as error:
        assert error.code == expected, (path, error.code)

credentials = {"email": "new-officer@example.test", "password": "local-fixture"}
officer = {**credentials, "fullName": "QA Officer"}
public = post("auth/register", {**officer, "email": "public@example.test", "role": "Officer"})
assert public["user"]["role"] == "Investor"
post("admin/officers", officer, expected=401)
post("admin/officers", officer, public["token"], expected=403)
admin = post("auth/login", {"email": "admin@exchange.test", "password": os.environ["TEST_ADMIN_PASSWORD"]})
assert post("admin/officers", officer, admin["token"])["role"] == "Officer"
created = post("auth/login", credentials)
assert created["user"]["role"] == "Officer"
post("admin/officers", officer, created["token"], expected=403)
post("admin/officers", officer, admin["token"], expected=400)
print("PASS: public signup cannot grant Officer; only an admin can create an officer login")

def investor_get(path):
    request = Request(sys.argv[1] + "/api/" + path, headers={"Authorization": "Bearer " + public["token"]})
    with urlopen(request) as response:
        return json.load(response)

balance = investor_get("auth/me")["walletBalance"]
for side, kind in [("Hold", "Limit"), ("Buy", "Foo"), ("0", "Market"), ("Buy", "1"), ("", "Limit"), ("Buy", None)]:
    post("investor/orders", {"stockId": 1, "side": side, "type": kind, "quantity": 1, "limitPrice": 1},
         public["token"], expected=400)
assert investor_get("investor/orders") == []
assert investor_get("auth/me")["walletBalance"] == balance
print("PASS: invalid order sides and types return 400 without placing orders or holding cash")

token = public["token"]
deposit = {"method": "BankTransfer", "amount": 10**14}
wallet = investor_get("investor/wallet")
post("investor/wallet/deposit", deposit, token, expected=400)
for side in ("Buy", "Sell"):
    for quantity, price in [(1, 10**14), (2**63 - 1, 1), (10**12, 100)]:
        post("investor/orders", {"stockId": 1, "side": side, "type": "Limit", "quantity": quantity, "limitPrice": price},
             token, expected=400)
assert investor_get("investor/wallet") == wallet
assert investor_get("investor/orders") == []

# The first credit fits. Replaying its key is still valid at the ceiling;
# a new credit of one more rupee cannot fit in numeric(18,4).
deposit.update(amount=10**14 - 1 - balance, idempotencyKey="near-storage-limit")
def my_leaderboard_row():
    return next(row for row in investor_get("investor/leaderboard") if row["userId"] == public["user"]["id"])

before = my_leaderboard_row()
receipt = post("investor/wallet/deposit", deposit, token)
assert post("investor/wallet/deposit", deposit, token)["id"] == receipt["id"]
assert investor_get("auth/me")["walletBalance"] == 10**14 - 1
after = my_leaderboard_row()
assert after["totalWealth"] == before["totalWealth"] + deposit["amount"]
assert after["score"] == before["score"] == balance
print("PASS: mock deposit increases spendable wealth without changing leaderboard score")
wallet = investor_get("investor/wallet")
post("investor/wallet/deposit", {"method": "BankTransfer", "amount": 1}, token, expected=400)
assert investor_get("investor/wallet") == wallet
print("PASS: oversized amounts, wallet credits and order values return 400 without partial writes")

worker = post("auth/register", {"fullName":"QA worker", "email":"worker@example.test", "role":"Investor",
                                "password":"local-fixture", "isAutomated":True})
assert not worker["user"]["isAutomated"]
worker_id = worker["user"]["id"]
target = f"admin/users/{worker_id}"
grant = {"amount": 10000, "requestId":"b6806739-7bc2-4638-95ab-c57e31473ebc"}
post(target + "/grants", grant, admin["token"], expected=400)
post(target + "/automated", {}, token, expected=403)
marked = post(target + "/automated", {}, admin["token"])
assert marked["isAutomated"] and not marked["isBot"]
post(target + "/grants", grant, worker["token"], expected=403)
post("investor/wallet/deposit", {"method":"BankTransfer", "amount":1}, worker["token"], expected=403)
first = post(target + "/grants", grant, admin["token"])
assert first["method"] == "AdminGrant"
assert post(target + "/grants", grant, admin["token"])["id"] == first["id"]
post(target + "/grants", {**grant, "amount":1}, admin["token"], expected=409)
board = {row["userId"] for row in investor_get("investor/leaderboard")}
assert worker_id not in board and public["user"]["id"] in board
updated = post("auth/login", {"email":"worker@example.test", "password":"local-fixture"})["user"]
assert updated["walletBalance"] == marked["walletBalance"] + 10000 and updated["isAutomated"]
print("PASS: only admins designate and fund automated investors; grants replay once and workers stay off the board")
PY
curl -fsS -H 'Content-Type: application/json' --data '{"fullName":"QA Company","email":"qa-company@example.test","password":"local-fixture","role":"Company"}' \
  "$base_url/api/auth/register" >/dev/null
"$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -v ON_ERROR_STOP=1 \
  -c 'INSERT INTO "Ipos" ("CompanyUserId", "CompanyName", "Symbol", "Sector", "Description", "ContactEmail", "ContactPhone", "TotalShares", "SharesApplied", "PricePerShare", "Status", "ProposedOpenDate", "OpenDate", "RejectionReason", "SubmittedAt") VALUES ((SELECT "Id" FROM "Users" WHERE "Email" = $$qa-company@example.test$$), $$Managed QA IPO$$, $$QAIPO$$, $$Test$$, $$managed readiness test$$, $$qa@example.test$$, $$000$$, 1000, 0, 10, 1, now() - interval $$2 days$$, now() - interval $$1 day$$, $$$$, now())' >/dev/null
sleep 6
order_count=$("$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -At -c 'SELECT count(*) FROM "Orders"')
ipo_status=$("$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -At -c 'SELECT "Status" FROM "Ipos" WHERE "Symbol" = $$QAIPO$$')
if [[ "$order_count" != 0 || "$ipo_status" != 1 ]]; then
  echo "Managed serve unexpectedly enabled background workers (orders=$order_count, IPO status=$ipo_status)" >&2
  exit 1
fi
kill "$api_pid"
wait "$api_pid" >/dev/null 2>&1 || true
api_pid=""
echo "PASS: managed serve leaves legacy bot and IPO workers off by default"

port=$(pick_port)
base_url="http://127.0.0.1:$port"
ASPNETCORE_URLS="$base_url" \
Logging__LogLevel__Default=Warning \
STOCK_EXCHANGE_MANAGED_MODE=serve \
STOCK_EXCHANGE_EXPECTED_DATABASE_ID=e51e10f6-e305-4963-87ec-4c44b498a2e3 \
STOCK_EXCHANGE_EXPECTED_DATABASE_NAME=managed_program_fresh \
STOCK_EXCHANGE_DATABASE_CONNECTION_STRING="$fresh_connection" \
STOCK_EXCHANGE_ENABLE_BOT_TRADER=true \
STOCK_EXCHANGE_ENABLE_IPO_OPENING=true \
  "${DOTNET:-dotnet}" "$api_dll" >"$root/api-managed-enabled.log" 2>&1 &
api_pid=$!
ready=0
for _ in $(seq 1 40); do
  if curl -fsS "$base_url/api/ready" >/dev/null 2>&1; then ready=1; break; fi
  if ! kill -0 "$api_pid" >/dev/null 2>&1; then cat "$root/api-managed-enabled.log"; exit 1; fi
  sleep 0.25
done
if [[ "$ready" != 1 ]]; then cat "$root/api-managed-enabled.log"; exit 1; fi
sleep 6
opt_in_order_count=$("$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -At -c 'SELECT count(*) FROM "Orders"')
opt_in_ipo_status=$("$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -At -c 'SELECT "Status" FROM "Ipos" WHERE "Symbol" = $$QAIPO$$')
if (( opt_in_order_count <= 0 )) || [[ "$opt_in_ipo_status" != 3 ]]; then
  echo "Managed worker opt-in did not activate bot and IPO workers (orders=$opt_in_order_count, IPO status=$opt_in_ipo_status)" >&2
  cat "$root/api-managed-enabled.log" >&2
  exit 1
fi
kill "$api_pid"
wait "$api_pid" >/dev/null 2>&1 || true
api_pid=""
echo "PASS: managed serve starts bot and IPO workers only after explicit opt-in"

"$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -v ON_ERROR_STOP=1 \
  -c 'INSERT INTO "Ipos" ("CompanyUserId", "CompanyName", "Symbol", "Sector", "Description", "ContactEmail", "ContactPhone", "TotalShares", "SharesApplied", "PricePerShare", "Status", "ProposedOpenDate", "OpenDate", "RejectionReason", "SubmittedAt") VALUES ((SELECT "Id" FROM "Users" WHERE "Email" = $$qa-company@example.test$$), $$Legacy QA IPO$$, $$QALEGACY$$, $$Test$$, $$legacy worker test$$, $$qa@example.test$$, $$000$$, 1000, 0, 10, 1, now() - interval $$2 days$$, now() - interval $$1 day$$, $$$$, now())' >/dev/null
legacy_baseline_orders=$("$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -At -c 'SELECT count(*) FROM "Orders"')
port=$(pick_port)
base_url="http://127.0.0.1:$port"
ASPNETCORE_URLS="$base_url" \
ConnectionStrings__Default="$fresh_connection" \
Logging__LogLevel__Default=Warning \
  "${DOTNET:-dotnet}" "$api_dll" >"$root/api-legacy-default.log" 2>&1 &
api_pid=$!
healthy=0
for _ in $(seq 1 40); do
  if curl -fsS "$base_url/api/health" >/dev/null 2>&1; then healthy=1; break; fi
  if ! kill -0 "$api_pid" >/dev/null 2>&1; then cat "$root/api-legacy-default.log"; exit 1; fi
  sleep 0.25
done
if [[ "$healthy" != 1 ]]; then cat "$root/api-legacy-default.log"; exit 1; fi
sleep 6
legacy_orders=$("$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -At -c 'SELECT count(*) FROM "Orders"')
legacy_ipo_status=$("$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -At -c 'SELECT "Status" FROM "Ipos" WHERE "Symbol" = $$QALEGACY$$')
if (( legacy_orders <= legacy_baseline_orders )) || [[ "$legacy_ipo_status" != 3 ]]; then
  echo "Legacy defaults did not run bot and IPO workers (orders=$legacy_orders, before=$legacy_baseline_orders, IPO status=$legacy_ipo_status)" >&2
  cat "$root/api-legacy-default.log" >&2
  exit 1
fi
kill "$api_pid"
wait "$api_pid" >/dev/null 2>&1 || true
api_pid=""
echo "PASS: unmanaged legacy startup keeps bot and IPO workers enabled by default"

"$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -v ON_ERROR_STOP=1 \
  -c 'INSERT INTO "Ipos" ("CompanyUserId", "CompanyName", "Symbol", "Sector", "Description", "ContactEmail", "ContactPhone", "TotalShares", "SharesApplied", "PricePerShare", "Status", "ProposedOpenDate", "OpenDate", "RejectionReason", "SubmittedAt") VALUES ((SELECT "Id" FROM "Users" WHERE "Email" = $$qa-company@example.test$$), $$Legacy Off IPO$$, $$QAOFF$$, $$Test$$, $$legacy disabled worker test$$, $$qa@example.test$$, $$000$$, 1000, 0, 10, 1, now() - interval $$2 days$$, now() - interval $$1 day$$, $$$$, now())' >/dev/null
legacy_disabled_baseline=$("$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -At -c 'SELECT count(*) FROM "Orders"')
port=$(pick_port)
base_url="http://127.0.0.1:$port"
ASPNETCORE_URLS="$base_url" \
ConnectionStrings__Default="$fresh_connection" \
SimulatedMarket__LegacyBotsEnabled=false \
BackgroundWorkers__IpoOpeningEnabled=false \
Logging__LogLevel__Default=Warning \
  "${DOTNET:-dotnet}" "$api_dll" >"$root/api-legacy-disabled.log" 2>&1 &
api_pid=$!
healthy=0
for _ in $(seq 1 40); do
  if curl -fsS "$base_url/api/health" >/dev/null 2>&1; then healthy=1; break; fi
  if ! kill -0 "$api_pid" >/dev/null 2>&1; then cat "$root/api-legacy-disabled.log"; exit 1; fi
  sleep 0.25
done
if [[ "$healthy" != 1 ]]; then cat "$root/api-legacy-disabled.log"; exit 1; fi
sleep 6
legacy_disabled_orders=$("$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -At -c 'SELECT count(*) FROM "Orders"')
legacy_disabled_ipo_status=$("$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -At -c 'SELECT "Status" FROM "Ipos" WHERE "Symbol" = $$QAOFF$$')
if [[ "$legacy_disabled_orders" != "$legacy_disabled_baseline" || "$legacy_disabled_ipo_status" != 1 ]]; then
  echo "Legacy opt-out configuration did not disable background workers (orders=$legacy_disabled_orders, before=$legacy_disabled_baseline, IPO status=$legacy_disabled_ipo_status)" >&2
  cat "$root/api-legacy-disabled.log" >&2
  exit 1
fi
kill "$api_pid"
wait "$api_pid" >/dev/null 2>&1 || true
api_pid=""
echo "PASS: unmanaged worker configuration can explicitly disable both legacy workers"

port=$(pick_port)
base_url="http://127.0.0.1:$port"
ASPNETCORE_URLS="$base_url" \
Logging__LogLevel__Default=Warning \
STOCK_EXCHANGE_MANAGED_MODE=serve \
STOCK_EXCHANGE_EXPECTED_DATABASE_ID=e51e10f6-e305-4963-87ec-4c44b498a2e3 \
STOCK_EXCHANGE_EXPECTED_DATABASE_NAME=managed_program_fresh \
STOCK_EXCHANGE_DATABASE_CONNECTION_STRING="$fresh_connection" \
  "${DOTNET:-dotnet}" "$api_dll" >"$root/api-managed-readiness.log" 2>&1 &
api_pid=$!
ready=0
for _ in $(seq 1 40); do
  if curl -fsS "$base_url/api/ready" >/dev/null 2>&1; then ready=1; break; fi
  if ! kill -0 "$api_pid" >/dev/null 2>&1; then cat "$root/api-managed-readiness.log"; exit 1; fi
  sleep 0.25
done
if [[ "$ready" != 1 ]]; then cat "$root/api-managed-readiness.log"; exit 1; fi
curl -fsS "$base_url/api/health" >/dev/null
"$pg/psql" "host=$root user=managed_test dbname=managed_program_fresh" -v ON_ERROR_STOP=1 -c 'DROP TABLE "Stocks" CASCADE' >/dev/null
ready_status=$(curl -sS -o /dev/null -w '%{http_code}' "$base_url/api/ready")
if [[ "$ready_status" != 503 ]]; then echo "Expected readiness 503 after dropping required schema; got $ready_status" >&2; exit 1; fi
curl -fsS "$base_url/api/health" >/dev/null
kill "$api_pid"
wait "$api_pid" >/dev/null 2>&1 || true
api_pid=""
echo "PASS: API serve mode exposes read-only readiness; incomplete schema fails readiness while liveness stays up"
