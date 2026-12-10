#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

# shellcheck source=backup.conf
source "$ROOT_DIR/ops/backup.conf"
remote="${1:-${BACKUP_REMOTES[0]:-}}"
if [[ -z "$remote" ]]; then
  echo "No backup remote configured in ops/backup.conf." >&2
  exit 1
fi

compose=(docker compose --env-file "${COMPOSE_ENV_FILE:-.env}" --profile backup)
cleanup() {
  local status=$?
  if docker container inspect "$scratch" >/dev/null 2>&1; then
    docker rm -f "$scratch" >/dev/null
  fi
  if ! "${compose[@]}" run --rm --no-deps backup cleanup-restore; then
    echo "Could not remove the temporary decrypted restore dump." >&2
    status=1
  fi
  exit "$status"
}

scratch="labsoft-restore-$$"
trap cleanup EXIT
"${compose[@]}" run --rm backup restore-download "$remote"

postgres_id="$("${compose[@]}" ps -q postgres)"
if [[ -z "$postgres_id" ]]; then
  echo "The compose PostgreSQL service is not running after restore download." >&2
  exit 1
fi
network="$(docker inspect -f '{{range $name, $value := .NetworkSettings.Networks}}{{$name}}{{end}}' "$postgres_id")"
project="${COMPOSE_PROJECT_NAME:-labsoft}"
volume="$(docker volume ls -q \
  --filter "label=com.docker.compose.project=$project" \
  --filter "label=com.docker.compose.volume=backupdata" | head -n1)"
if [[ -z "$network" || -z "$volume" ]]; then
  echo "Could not resolve the compose network or backup volume for the restore drill." >&2
  exit 1
fi

docker run --detach --rm --name "$scratch" --network "$network" \
  --network-alias "$scratch" \
  --env POSTGRES_HOST_AUTH_METHOD=trust \
  --tmpfs /var/lib/postgresql:rw,noexec,nosuid,size=1g \
  --volume "$volume:/restore:ro" \
  postgres:18.7-bookworm >/dev/null

ready=false
for _ in $(seq 1 60); do
  if docker exec "$scratch" pg_isready -U postgres -d postgres >/dev/null 2>&1; then
    ready=true
    break
  fi
  sleep 1
done
if [[ "$ready" != true ]]; then
  echo "Scratch PostgreSQL did not become ready." >&2
  exit 1
fi

docker exec "$scratch" createdb -U postgres labsoft
docker exec "$scratch" pg_restore --exit-on-error --no-owner --no-acl \
  --username=postgres --dbname=labsoft /restore/restore.dump
connection="Host=$scratch;Port=5432;Database=labsoft;Username=postgres;Timeout=10"
"${compose[@]}" exec -T --env "ConnectionStrings__Db=$connection" \
  api dotnet LabSoft.WebApi.dll integrity-check
printf 'Restore drill passed for %s at %s UTC.\n' "$remote" "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
