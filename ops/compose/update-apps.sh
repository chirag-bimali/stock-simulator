#!/usr/bin/env bash
set -euo pipefail
: "${COMPOSE_ENV_FILE:?Set COMPOSE_ENV_FILE to the operator-managed env file}"
: "${GH_TOKEN:?Set GH_TOKEN for read-only GitHub ref checks}"
: "${REPOSITORY:?Set REPOSITORY as owner/name}"
: "${EXPECTED_SHA:?Set EXPECTED_SHA to the selected validated main SHA}"
[[ "$EXPECTED_SHA" =~ ^[0-9a-f]{40}$ ]] || { echo 'EXPECTED_SHA must be a full lowercase commit SHA' >&2; exit 2; }
[[ -f "$COMPOSE_ENV_FILE" && -r "$COMPOSE_ENV_FILE" ]] || { echo 'Compose env file is missing or unreadable' >&2; exit 2; }
assert_current_main() {
  local current_main
  current_main=$(gh api "repos/${REPOSITORY}/commits/main" --jq .sha)
  if [[ "$current_main" != "$EXPECTED_SHA" ]]; then
    echo "Deployment superseded: expected main $EXPECTED_SHA; current main is $current_main" >&2
    exit 1
  fi
}
read_env_value() {
  local key=$1 value
  value=$(awk -v key="$key" 'index($0, key "=") == 1 { count++; value=substr($0, length(key)+2) } END { if (count != 1) exit 1; print value }' "$COMPOSE_ENV_FILE") || {
    echo "env file must define $key exactly once" >&2
    exit 2
  }
  printf -v "$key" '%s' "$value"
}
for key in COMPOSE_PROJECT_NAME DB_VOLUME_NAME EXPECTED_DATABASE_ID DB_NAME WEB_PORT; do read_env_value "$key"; done
[[ "$COMPOSE_PROJECT_NAME" =~ ^[a-zA-Z0-9][a-zA-Z0-9_-]*$ ]] || { echo 'invalid project name' >&2; exit 2; }
[[ "$DB_VOLUME_NAME" =~ ^[a-zA-Z0-9][a-zA-Z0-9_.-]*$ ]] || { echo 'invalid volume name' >&2; exit 2; }
[[ "$EXPECTED_DATABASE_ID" =~ ^[0-9a-fA-F-]{36}$ ]] || { echo 'expected database ID must be UUID' >&2; exit 2; }
[[ "$WEB_PORT" =~ ^[0-9]+$ ]] && (( WEB_PORT >= 1024 && WEB_PORT <= 65535 )) || { echo 'invalid WEB_PORT' >&2; exit 2; }
: "${API_IMAGE:?Set API_IMAGE to the exact SHA-tagged image}"
: "${WEB_IMAGE:?Set WEB_IMAGE to the exact SHA-tagged image}"
[[ "$API_IMAGE" == *":sha-${EXPECTED_SHA}" && "$WEB_IMAGE" == *":sha-${EXPECTED_SHA}" ]] || { echo 'app image tags must match EXPECTED_SHA' >&2; exit 2; }
compose() { docker compose --env-file "$COMPOSE_ENV_FILE" -f compose.yaml "$@"; }
# Never imply these are rollback or backup procedures.
compose pull api web
db_before=$(compose ps -q db)
[[ -n "$db_before" ]] || { echo 'selected database container is not running; refusing app update' >&2; exit 1; }
db_state=$(docker inspect -f '{{.State.Running}} {{.State.Status}}' "$db_before")
[[ "$db_state" == 'true running' ]] || { echo 'selected database is not healthy/running; refusing' >&2; exit 1; }
# Narrow the check-to-ref race; GitHub does not provide an atomic ref lock.
assert_current_main
compose up -d --no-deps --force-recreate api web
db_after=$(compose ps -q db)
[[ "$db_after" == "$db_before" ]] || { echo 'database container identity changed; STOP and investigate' >&2; exit 1; }
[[ "$(docker inspect -f '{{.State.Running}} {{.State.Status}}' "$db_after")" == "$db_state" ]] || { echo 'database state changed; STOP and investigate' >&2; exit 1; }
for path in /api/ready /api/health; do
  for attempt in {1..30}; do
    if curl --fail --silent --show-error "http://127.0.0.1:$WEB_PORT$path" >/dev/null; then break; fi
    sleep 2
  done
  curl --fail --silent "http://127.0.0.1:$WEB_PORT$path" >/dev/null || { echo "smoke check failed: $path" >&2; exit 1; }
done
for service in api web; do
  container=$(compose ps -q "$service")
  [[ -n "$container" ]] || { echo "$service container is missing after deployment" >&2; exit 1; }
  running_image=$(docker inspect -f '{{.Image}}' "$container")
  if [[ "$service" == api ]]; then image_ref=$API_IMAGE; else image_ref=$WEB_IMAGE; fi
  expected_image=$(docker image inspect -f '{{.Id}}' "$image_ref")
  [[ "$running_image" == "$expected_image" ]] || { echo "$service is not running the pulled image for SHA $EXPECTED_SHA" >&2; exit 1; }
done
assert_current_main
compose ps api web
