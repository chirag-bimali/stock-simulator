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
# Generate temporary credentials for this test run.
Jwt__Secret=$(openssl rand -hex 32)
Bootstrap__AdminPassword=$(openssl rand -hex 24)
export Jwt__Secret Bootstrap__AdminPassword
owned=0
cleanup() {
  rc=$?
  trap - EXIT
  if [[ "$owned" == 1 ]]; then
    if [[ -n "${import_project:-}" ]]; then
      COMPOSE_PROJECT_NAME="$import_project" docker compose --env-file "$import_envfile" -f "$root/compose.yaml" down --remove-orphans >/dev/null 2>&1 || true
      if [[ "$(docker volume inspect -f '{{index .Labels "stock-playground.provisioning"}}' "$import_volume" 2>/dev/null || true)" == verify-import ]]; then docker volume rm "$import_volume" >/dev/null 2>&1 || true; fi
    fi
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

# Exercise importing synthetic data from A into a separate, empty B volume.
import_project="${project}-import"
import_volume="${import_project}-db"
import_work="$work/import"
import_envfile="$import_work/.env"
mkdir -m 700 "$import_work"
import_password=$(python3 - <<'PY'
import secrets
print(secrets.token_urlsafe(32))
PY
)
import_dbname="${dbname}_import"
import_dbid=$(python3 - <<'PY'
import uuid
print(uuid.uuid4())
PY
)
import_port=$(python3 - <<'PY'
import socket
with socket.socket() as s:
    s.bind(('127.0.0.1', 0))
    print(s.getsockname()[1])
PY
)
archive="$work/synthetic.dump"
source_rows=$(docker exec -e PGPASSWORD="$password" "$cid" psql -U "$dbuser" -d "$dbname" -Atc "SELECT string_agg(format('SELECT %L || chr(61) || count(*)::text FROM %I.%I', table_schema || '.' || table_name, table_schema, table_name), ' UNION ALL ' ORDER BY table_schema, table_name) FROM information_schema.tables WHERE table_schema='public' AND table_name <> 'ManagedDatabaseIdentity' AND table_type='BASE TABLE'")
source_counts=$(docker exec -e PGPASSWORD="$password" "$cid" psql -U "$dbuser" -d "$dbname" -Atc "$source_rows" | sort)
docker exec -e PGPASSWORD="$password" "$cid" pg_dump -U "$dbuser" -d "$dbname" --format=custom --no-owner --no-acl --exclude-table=public.\"ManagedDatabaseIdentity\" > "$archive"
[[ -s "$archive" ]]
cat > "$import_envfile" <<EOF
COMPOSE_PROJECT_NAME=$import_project
DB_VOLUME_NAME=$import_volume
DB_NAME=$import_dbname
DB_USER=$dbuser
DB_PASSWORD=$import_password
WEB_PORT=$import_port
DATABASE_CONNECTION_STRING=Host=db;Port=5432;Database=$import_dbname;Username=$dbuser;Password=$import_password
EXPECTED_DATABASE_ID=$import_dbid
API_IMAGE=$api_image
WEB_IMAGE=$web_image
PROVISION_MODE=verify-import
EOF
chmod 600 "$import_envfile"
if docker volume inspect "$import_volume" >/dev/null 2>&1 || [[ -n "$(COMPOSE_PROJECT_NAME="$import_project" docker compose --env-file "$import_envfile" -f "$root/compose.yaml" ps -q 2>/dev/null || true)" ]]; then echo 'Import target resources unexpectedly exist' >&2; exit 1; fi
COMPOSE_PROJECT_NAME="$import_project" DB_VOLUME_NAME="$import_volume" DB_NAME="$import_dbname" DB_USER="$dbuser" DB_PASSWORD="$import_password" WEB_PORT="$import_port" DATABASE_CONNECTION_STRING="Host=db;Port=5432;Database=$import_dbname;Username=$dbuser;Password=$import_password" EXPECTED_DATABASE_ID="$import_dbid" API_IMAGE="$api_image" WEB_IMAGE="$web_image" "$root/ops/compose/provision-db.sh" verify-import "$archive"
COMPOSE_PROJECT_NAME="$import_project" DB_VOLUME_NAME="$import_volume" DB_NAME="$import_dbname" DB_USER="$dbuser" DB_PASSWORD="$import_password" WEB_PORT="$import_port" DATABASE_CONNECTION_STRING="Host=db;Port=5432;Database=$import_dbname;Username=$dbuser;Password=$import_password" EXPECTED_DATABASE_ID="$import_dbid" API_IMAGE="$api_image" WEB_IMAGE="$web_image" docker compose --env-file "$import_envfile" -f "$root/compose.yaml" up -d api web
import_base="http://127.0.0.1:$import_port"
import_ready=0
for i in {1..60}; do if curl --fail --silent "$import_base/api/ready" | python3 -c 'import json,sys; assert json.load(sys.stdin)["status"] == "ready"' >/dev/null 2>&1; then import_ready=1; break; fi; sleep 2; done
[[ "$import_ready" == 1 ]] || { COMPOSE_PROJECT_NAME="$import_project" docker compose --env-file "$import_envfile" -f "$root/compose.yaml" logs --no-color api >&2; echo 'Imported target API did not become ready' >&2; exit 1; }
import_cid=$(COMPOSE_PROJECT_NAME="$import_project" docker compose --env-file "$import_envfile" -f "$root/compose.yaml" ps -q db)
[[ -n "$import_cid" ]]
[[ "$(docker inspect -f '{{range .Mounts}}{{if eq .Destination "/var/lib/postgresql"}}{{.Name}}{{end}}{{end}}' "$import_cid")" == "$import_volume" ]]
[[ "$(docker exec -e PGPASSWORD="$import_password" "$import_cid" psql -U "$dbuser" -d "$import_dbname" -Atc 'SELECT "DatabaseId"::text || chr(58) || "DatabaseName" FROM public."ManagedDatabaseIdentity" WHERE "SingletonId" = 1')" == "$import_dbid:$import_dbname" ]]
import_rows=$(docker exec -e PGPASSWORD="$import_password" "$import_cid" psql -U "$dbuser" -d "$import_dbname" -Atc "$source_rows" | sort)
[[ "$import_rows" == "$source_counts" ]] || { echo 'Imported public table row counts differ from source' >&2; exit 1; }
[[ "$(docker exec -e PGPASSWORD="$password" "$cid" psql -U "$dbuser" -d "$dbname" -Atc 'SELECT "DatabaseId"::text || chr(58) || "DatabaseName" FROM public."ManagedDatabaseIdentity" WHERE "SingletonId" = 1')" == "$dbid:$dbname" ]]
source_after=$(docker exec -e PGPASSWORD="$password" "$cid" psql -U "$dbuser" -d "$dbname" -Atc "$source_rows" | sort)
[[ "$source_after" == "$source_counts" ]]
[[ "$(docker inspect -f '{{range .Mounts}}{{if eq .Destination "/var/lib/postgresql"}}{{.Name}}{{end}}{{end}}' "$cid")" == "$volume" ]]
printf 'Compose import smoke passed: synthetic archive imported to isolated B, readiness and row counts verified; source A identity, counts and volume unchanged.\\n'
