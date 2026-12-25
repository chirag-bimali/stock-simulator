#!/usr/bin/env bash
set -Eeuo pipefail
root=$(cd "$(dirname "$0")/../.." && pwd)
run_id="${GITHUB_RUN_ID:-local}-$$-$RANDOM"
project="sp-smoke-${run_id,,}"
volume="${project}-db"
work="${RUNNER_TEMP:-${TMPDIR:-/tmp}}/$project"
envfile="$work/.env"
mkdir -m 700 "$work"
chmod 700 "$work"
port=$(python3 - <<'PY'
import socket
with socket.socket() as s:
    s.bind(('127.0.0.1', 0))
    print(s.getsockname()[1])
PY
)
password=$(python3 - <<'PY'
import secrets
print(secrets.token_urlsafe(32))
PY
)
dbname="smoke_${run_id//[^a-zA-Z0-9]/}"
dbuser="smoke_user"
dbid=$(python3 - <<'PY'
import uuid
print(uuid.uuid4())
PY
)
api_image="stock-playground-api:$project"
web_image="stock-playground-web:$project"
export COMPOSE_PROJECT_NAME="$project" DB_VOLUME_NAME="$volume" DB_NAME="$dbname" DB_USER="$dbuser" DB_PASSWORD="$password" WEB_PORT="$port" EXPECTED_DATABASE_ID="$dbid" API_IMAGE="$api_image" WEB_IMAGE="$web_image"
export DATABASE_CONNECTION_STRING="Host=db;Port=5432;Database=$dbname;Username=$dbuser;Password=$password"
owned=0
cleanup() {
  rc=$?
  trap - EXIT
  if [[ "$owned" == 1 ]]; then
    docker compose --env-file "$envfile" -f "$root/compose.yaml" down --remove-orphans >/dev/null 2>&1 || true
    if [[ "$(docker volume inspect -f '{{index .Labels "stock-playground.provisioning"}}' "$volume" 2>/dev/null || true)" == initialize-fresh ]]; then docker volume rm "$volume" >/dev/null 2>&1 || true; fi
    docker image rm "$api_image" "$web_image" >/dev/null 2>&1 || true
  fi
  rm -rf "$work"
  exit "$rc"
}
trap cleanup EXIT
cat > "$envfile" <<EOF
COMPOSE_PROJECT_NAME=$COMPOSE_PROJECT_NAME
DB_VOLUME_NAME=$DB_VOLUME_NAME
DB_NAME=$DB_NAME
DB_USER=$DB_USER
DB_PASSWORD=$DB_PASSWORD
WEB_PORT=$WEB_PORT
DATABASE_CONNECTION_STRING=$DATABASE_CONNECTION_STRING
EXPECTED_DATABASE_ID=$EXPECTED_DATABASE_ID
API_IMAGE=$API_IMAGE
WEB_IMAGE=$WEB_IMAGE
PROVISION_MODE=initialize-fresh
EOF
chmod 600 "$envfile"
export COMPOSE_PROJECT_NAME DB_VOLUME_NAME DB_NAME DB_USER DB_PASSWORD WEB_PORT DATABASE_CONNECTION_STRING EXPECTED_DATABASE_ID API_IMAGE WEB_IMAGE
# Fail closed if our supposedly unique resource names already exist.
if docker volume inspect "$volume" >/dev/null 2>&1; then echo 'Unique smoke volume unexpectedly exists' >&2; exit 1; fi
if docker image inspect "$api_image" >/dev/null 2>&1 || docker image inspect "$web_image" >/dev/null 2>&1; then echo 'Unique smoke image tag unexpectedly exists' >&2; exit 1; fi
owned=1
docker compose --env-file "$envfile" -f "$root/compose.yaml" build api web
"$root/ops/compose/provision-db.sh" initialize-fresh
docker compose --env-file "$envfile" -f "$root/compose.yaml" up -d db api web
base="http://127.0.0.1:$port"
for i in {1..60}; do if curl --fail --silent "$base/api/ready" >/dev/null; then break; fi; sleep 2; done
curl --fail --silent "$base/api/health" | python3 -c 'import json,sys; assert json.load(sys.stdin)["status"] == "ok"'
curl --fail --silent "$base/api/ready" | python3 -c 'import json,sys; assert json.load(sys.stdin)["status"] == "ready"'
curl --fail --silent "$base/investor/portfolio" | grep -qi '<!doctype html'
cid=$(docker compose --env-file "$envfile" -f "$root/compose.yaml" ps -q db)
[[ -n "$cid" ]]
[[ "$(docker inspect -f '{{range .Mounts}}{{if eq .Destination "/var/lib/postgresql"}}{{.Name}}{{end}}{{end}}' "$cid")" == "$volume" ]]
identity=$(docker exec -e PGPASSWORD="$password" "$cid" psql -U "$dbuser" -d "$dbname" -v ON_ERROR_STOP=1 -Atc 'SELECT "DatabaseId"::text || chr(58) || "DatabaseName" FROM public."ManagedDatabaseIdentity" WHERE "SingletonId" = 1')
[[ "$identity" == "$dbid:$dbname" ]]
docker compose --env-file "$envfile" -f "$root/compose.yaml" restart api web
ready=0
for i in {1..60}; do if curl --fail --silent "$base/api/ready" | python3 -c 'import json,sys; assert json.load(sys.stdin)["status"] == "ready"' >/dev/null 2>&1; then ready=1; break; fi; sleep 2; done
[[ "$ready" == 1 ]] || { docker compose --env-file "$envfile" -f "$root/compose.yaml" logs --no-color api >&2; echo 'API did not become ready after app-only restart' >&2; exit 1; }
new_cid=$(docker compose --env-file "$envfile" -f "$root/compose.yaml" ps -q db)
[[ "$new_cid" == "$cid" ]]
[[ "$(docker inspect -f '{{range .Mounts}}{{if eq .Destination "/var/lib/postgresql"}}{{.Name}}{{end}}{{end}}' "$new_cid")" == "$volume" ]]
[[ "$(docker exec -e PGPASSWORD="$password" "$new_cid" psql -U "$dbuser" -d "$dbname" -Atc 'SELECT "DatabaseId"::text || chr(58) || "DatabaseName" FROM public."ManagedDatabaseIdentity" WHERE "SingletonId" = 1')" == "$dbid:$dbname" ]]
printf 'Compose smoke passed: health, readiness, SPA deep link, managed DB identity and persistent container/volume across app restart.\n'
