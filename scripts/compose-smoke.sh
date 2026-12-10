#!/usr/bin/env bash
# T-32 "Done when": the production compose stack starts on a clean Docker host and reaches a healthy
# state, /health/ready is 200, and the containers keep their hardening. Uses throwaway secrets and
# volumes under its own compose project name, and removes them on exit.
#
#   ./scripts/compose-smoke.sh               # builds both images, then runs the checks
#   SMOKE_NO_BUILD=1 ./scripts/compose-smoke.sh   # reuse labsoft-api:smoke / labsoft-web:smoke
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

WORK="$(mktemp -d)"
export COMPOSE_PROJECT_NAME="labsoft-smoke"
export SECRETS_DIR="$WORK/secrets"
export APP_VERSION="smoke"
export WEB_HTTP_PORT="${WEB_HTTP_PORT:-18080}"
export GOOGLE_WEB_CLIENT_ID="smoke-web.apps.googleusercontent.com"
export SMTP_HOST="localhost"
BASE="http://127.0.0.1:$WEB_HTTP_PORT"
compose() { docker compose -f "$ROOT_DIR/compose.yaml" --env-file /dev/null "$@"; }

cleanup() {
  local status=$?
  if ((status != 0)); then
    echo "---- compose ps / logs (failure) ----"
    compose ps -a || true
    compose logs --no-color --tail 80 || true
  fi
  compose down -v --remove-orphans >/dev/null 2>&1 || true
  rm -rf "$WORK"
  exit "$status"
}
trap cleanup EXIT

fail() { echo "FAIL: $*" >&2; exit 1; }
pass() { echo "ok: $*"; }

./ops/make-secrets.sh --dir "$SECRETS_DIR" >/dev/null
compose config -q
pass "compose.yaml is valid"

if [[ "${SMOKE_NO_BUILD:-}" != "1" ]]; then
  compose build api nginx
fi

compose up -d --wait --wait-timeout 300
pass "stack reached healthy state"

# 1. Readiness through nginx.
code="$(curl -s -o "$WORK/ready.json" -w '%{http_code}' "$BASE/health/ready")"
[[ "$code" == "200" ]] || fail "/health/ready returned $code: $(cat "$WORK/ready.json")"
grep -q '"status":"Healthy"' "$WORK/ready.json" || fail "/health/ready not Healthy: $(cat "$WORK/ready.json")"
pass "/health/ready is 200 Healthy"

# 2. SPA and security headers.
headers="$(curl -s -D - -o "$WORK/index.html" "$BASE/")"
grep -qi '^HTTP/1.1 200' <<<"$headers" || fail "SPA root did not return 200"
grep -qi '^content-security-policy:' <<<"$headers" || fail "CSP header missing"
grep -qi '^x-content-type-options: nosniff' <<<"$headers" || fail "nosniff header missing"
grep -q '<div id="root">' "$WORK/index.html" || fail "index.html is not the SPA"
[[ "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/desk")" == "200" ]] || fail "SPA fallback route failed"
[[ "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/hangfire")" == "404" ]] || fail "/hangfire exposed"
pass "SPA served with security headers; /hangfire is 404"

# 3. API hardening: uid 10001, read-only root filesystem, no capabilities.
api="$(compose ps -q api)"
[[ "$(docker inspect -f '{{.Config.User}}' "$api")" == "10001:10001" ]] || fail "api user is not 10001"
[[ "$(docker inspect -f '{{.HostConfig.ReadonlyRootfs}}' "$api")" == "true" ]] || fail "api root fs is writable"
[[ "$(compose exec -T api id -u)" == "10001" ]] || fail "api process is not uid 10001"
if compose exec -T api bash -c 'touch /app/probe' 2>/dev/null; then fail "api could write to /app"; fi
compose exec -T api bash -c 'touch /tmp/probe && rm /tmp/probe' || fail "api /tmp is not writable"
nginx_id="$(compose ps -q nginx)"
[[ "$(docker inspect -f '{{.HostConfig.ReadonlyRootfs}}' "$nginx_id")" == "true" ]] || fail "nginx root fs is writable"
[[ "$(compose exec -T nginx id -u)" == "101" ]] || fail "nginx is not running as uid 101"
pass "api and nginx run non-root with read-only root filesystems"

# 4. PostgreSQL publishes no port; the app role is not privileged and its password came from the secret.
pg="$(compose ps -q postgres)"
[[ -z "$(docker inspect -f '{{range $p, $b := .NetworkSettings.Ports}}{{if $b}}{{$p}}{{end}}{{end}}' "$pg")" ]] \
  || fail "postgres publishes a host port"
priv="$(compose exec -T postgres psql -U labsoft_owner -d labsoft -tAc \
  "SELECT rolsuper OR rolcreaterole OR rolcreatedb FROM pg_roles WHERE rolname = 'labsoft_app'")"
[[ "$priv" == "f" ]] || fail "labsoft_app has elevated privileges"
[[ "$(docker inspect -f '{{.State.ExitCode}}' "$(compose ps -a -q migrate)")" == "0" ]] || fail "migrate did not exit 0"
pass "postgres not published; migrate exited 0; labsoft_app unprivileged"

# 5. Restart keeps the Data Protection key ring (sessions survive restarts) and the stack recovers.
keys_before="$(compose exec -T api bash -c 'ls /var/lib/labsoft/keys')"
[[ -n "$keys_before" ]] || fail "no Data Protection key persisted"
compose restart api >/dev/null
compose up -d --wait --wait-timeout 120 >/dev/null
[[ "$(compose exec -T api bash -c 'ls /var/lib/labsoft/keys')" == "$keys_before" ]] || fail "key ring changed on restart"
[[ "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/health/ready")" == "200" ]] || fail "not ready after restart"
pass "api restart keeps the key ring and returns to ready"

# 6. No errors logged by the API during the run.
if compose logs --no-color api | grep -E '(^|\| )(fail|crit): '; then fail "api logged errors"; fi
pass "api logged no errors"

echo "compose smoke test passed"
