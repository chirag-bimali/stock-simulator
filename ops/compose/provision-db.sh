#!/usr/bin/env bash
set -euo pipefail
mode=${1:?usage: provision-db.sh initialize-fresh|verify-import [archive.dump]}
case "$mode" in initialize-fresh|verify-import) ;; *) echo 'invalid mode' >&2; exit 2;; esac
root=$(cd "$(dirname "$0")/../.." && pwd)
: "${DB_VOLUME_NAME:?Use a brand-new unique external volume name}" "${COMPOSE_PROJECT_NAME:?Use unique one-off project name}"
: "${DB_NAME:?}" "${DB_USER:?}" "${DB_PASSWORD:?}" "${WEB_PORT:?}" "${DATABASE_CONNECTION_STRING:?}" "${EXPECTED_DATABASE_ID:?}"
if [[ "$mode" == initialize-fresh ]]; then
  # Validate before creating a volume that the fresh-only workflow cannot reuse.
  export Bootstrap__AdminPassword="${Bootstrap__AdminPassword:?Set a private bootstrap administrator password}"
  python3 - <<'PY'
import os
password = os.environ["Bootstrap__AdminPassword"]
if not password.strip() or len(password) < 16 or len(password.encode()) > 72:
    raise SystemExit("Bootstrap__AdminPassword must be at least 16 characters and at most 72 UTF-8 bytes")
PY
fi
python3 - <<'PY'
import os
parts = {}
for item in os.environ['DATABASE_CONNECTION_STRING'].split(';'):
    if '=' in item:
        key, value = item.split('=', 1)
        parts[key.strip().lower()] = value.strip()
checks = {'database': 'DB_NAME', 'username': 'DB_USER', 'password': 'DB_PASSWORD'}
for key, env_name in checks.items():
    if parts.get(key) != os.environ[env_name]:
        raise SystemExit(f'DATABASE_CONNECTION_STRING {key} does not match {env_name}; refusing')
if parts.get('host', '').lower() != 'db' or parts.get('port', '5432') != '5432':
    raise SystemExit('DATABASE_CONNECTION_STRING must target compose service db:5432; refusing')
PY
if docker volume inspect "$DB_VOLUME_NAME" >/dev/null 2>&1; then echo "Refusing existing volume: $DB_VOLUME_NAME" >&2; exit 1; fi
if [[ -n "$(docker compose -f "$root/compose.yaml" ps -q 2>/dev/null || true)" ]]; then echo 'Compose project already has containers; refusing to touch them' >&2; exit 1; fi
archive=${2:-}
if [[ "$mode" == verify-import ]]; then
  [[ -n "$archive" && -r "$archive" ]] || { echo 'Readable operator-supplied dump archive required' >&2; exit 2; }
  docker run --rm -v "$archive:/input/archive:ro" postgres:18 pg_restore --list /input/archive >/dev/null
fi
docker volume create --label stock-playground.provisioning="$mode" "$DB_VOLUME_NAME" >/dev/null
export DB_VOLUME_NAME COMPOSE_PROJECT_NAME DB_NAME DB_USER DB_PASSWORD WEB_PORT DATABASE_CONNECTION_STRING EXPECTED_DATABASE_ID
export PROVISION_MODE="$mode"
cleanup() { docker compose -f "$root/compose.yaml" --profile database --profile provisioning rm -sf provisioner db >/dev/null 2>&1 || true; }
trap cleanup EXIT
# Database is the only persistent service started; never web or serving API.
docker compose -f "$root/compose.yaml" --profile database up -d db
cid=$(docker compose -f "$root/compose.yaml" ps -q db)
[[ -n "$cid" ]] || { echo 'Compose did not return a database container; refusing provisioning' >&2; exit 1; }
actual_volume=$(docker inspect -f '{{range .Mounts}}{{if eq .Destination "/var/lib/postgresql"}}{{.Name}}{{end}}{{end}}' "$cid")
[[ "$actual_volume" == "$DB_VOLUME_NAME" ]] || { echo 'Database container mount does not match requested external volume; refusing provisioning' >&2; exit 1; }
for i in {1..60}; do [[ "$(docker inspect -f '{{.State.Health.Status}}' "$cid")" == healthy ]] && break; sleep 2; done
[[ "$(docker inspect -f '{{.State.Health.Status}}' "$cid")" == healthy ]] || { echo 'PostgreSQL did not become healthy' >&2; exit 1; }
if [[ "$mode" == verify-import ]]; then
  [[ "$(docker exec -e PGPASSWORD="$DB_PASSWORD" "$cid" psql -U "$DB_USER" -d "$DB_NAME" -Atc "select count(*) from pg_class c join pg_namespace n on n.oid=c.relnamespace where n.nspname not in ('pg_catalog','information_schema') and c.relkind in ('r','p','v','m','S')")" == 0 ]] || { echo 'Target is not empty; refusing restore' >&2; exit 1; }
  docker run --rm --network "container:$cid" -e PGPASSWORD="$DB_PASSWORD" -v "$archive:/input/archive:ro" postgres:18 pg_restore --exit-on-error --no-owner --username "$DB_USER" --host 127.0.0.1 --dbname "$DB_NAME" /input/archive
  tables=$(docker exec -e PGPASSWORD="$DB_PASSWORD" "$cid" psql -U "$DB_USER" -d "$DB_NAME" -Atc "select count(*) from information_schema.tables where table_schema='public'")
  [[ "$tables" -gt 0 ]] || { echo 'Restore produced no public tables' >&2; exit 1; }
fi
# Run the app's explicit non-serving mode; must be a successful one-shot exit.
docker compose -f "$root/compose.yaml" --profile database --profile provisioning run --rm --no-deps provisioner
printf 'Provisioning completed (%s). No serving API/web started. New volume: %s\n' "$mode" "$DB_VOLUME_NAME"
printf 'This does not select or activate the volume.\n'
