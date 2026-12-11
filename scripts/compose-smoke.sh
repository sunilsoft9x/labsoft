#!/usr/bin/env bash
# Production compose smoke test (T-32, T-33). Starts the stack on a clean Docker host with throwaway
# secrets and volumes under its own compose project name, and removes everything on exit.
#   Phase A, default stack: tunnel-only (no host port published), health, hardening, tunnel listener.
#   Phase B, with the optional compose.lan.yaml add-on: LAN TLS listener, forged headers, certificates.
#
#   ./scripts/compose-smoke.sh                    # builds both images, then runs the checks
#   SMOKE_NO_BUILD=1 ./scripts/compose-smoke.sh   # reuse labsoft-api:smoke / labsoft-web:smoke
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

# The stack uses the fixed internal subnet 172.30.0.0/24, which the nginx
# tunnel allowlist and Proxy__NginxIp depend on. Fail early and clearly if
# another Docker network on this host already overlaps it.
overlap="$(docker network inspect $(docker network ls -q) \
  --format '{{.Name}} {{range .IPAM.Config}}{{.Subnet}} {{end}}' 2>/dev/null | python3 -c '
import ipaddress, sys
want = ipaddress.ip_network("172.30.0.0/24")
for line in sys.stdin:
    name, *subnets = line.split()
    for subnet in subnets:
        try:
            if ipaddress.ip_network(subnet, strict=False).overlaps(want) and name != "labsoft-smoke_internal":
                print(f"{name} ({subnet})")
        except ValueError:
            pass
' || true)"
if [[ -n "$overlap" ]]; then
  echo "FAIL: Docker network(s) overlapping 172.30.0.0/24: $overlap" >&2
  echo "Stop that stack or run: docker network rm <name>, then re-run this script." >&2
  exit 1
fi

WORK="$(mktemp -d "$HOME/labsoft-smoke.XXXXXX")"
export COMPOSE_PROJECT_NAME="labsoft-smoke"
export SECRETS_DIR="$WORK/secrets"
export APP_VERSION="smoke"
export BACKUP_CONFIG_HOST_PATH="$WORK/backup.conf"
export COMPOSE_ENV_FILE=/dev/null
export LABSOFT_HOSTNAME="labsoft.smoke.test"
export LAN_BIND_IP="127.0.0.1"
export LAN_HTTPS_PORT="${LAN_HTTPS_PORT:-18443}"
export LAN_HTTP_PORT="${LAN_HTTP_PORT:-18080}"
export CERT_CHECK_SECONDS=3
export GOOGLE_WEB_CLIENT_ID="smoke-web.apps.googleusercontent.com"
export SMTP_HOST="localhost"
export CF_ACCESS_TEAM_DOMAIN="https://labsoft-smoke-test.cloudflareaccess.com"
export CF_ACCESS_AUD="smoke-test-audience"
HOST="$LABSOFT_HOSTNAME"
BASE="https://$HOST:$LAN_HTTPS_PORT"
RESOLVE=(--resolve "$HOST:$LAN_HTTPS_PORT:127.0.0.1")
FILES=(-f "$ROOT_DIR/compose.yaml")
compose() { docker compose "${FILES[@]}" --env-file /dev/null "$@"; }
lan() { curl --noproxy '*' -sS -k "${RESOLVE[@]}" "$@"; }   # -k only while the bootstrap certificate is in use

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

# Raw HTTP from inside the compose network (the api container has bash), as cloudflared would send it.
# Usage: from_network <host> <port> <request-line-and-headers...>; prints the response.
from_network() {
  local host="$1" port="$2"; shift 2
  local request="" line
  for line in "$@"; do request+="$line"$'\r\n'; done
  request+=$'Connection: close\r\n\r\n'
  compose exec -T api bash -c 'exec 3<>/dev/tcp/'"$host"'/'"$port"' && printf "%s" "$0" >&3 && cat <&3' "$request"
}
status_of() { head -n1 | awk '{print $2}'; }

./ops/make-secrets.sh --dir "$SECRETS_DIR" >/dev/null
cat > "$BACKUP_CONFIG_HOST_PATH" <<'EOF'
BACKUP_REMOTES=(
  "gdrive:LabSoft-Backups"
  "onedrive:LabSoft-Backups"
  "nas:LabSoft-Backups"
)
LOCAL_DIR=/var/lib/labsoft/backups
LOCAL_KEEP=3
RETENTION_DAILY=14
RETENTION_WEEKLY=8
RETENTION_MONTHLY=12
STATUS_URL=http://api:8080/api/admin/backup-status
EOF
cat > "$SECRETS_DIR/rclone_config" <<'EOF'
[gdrive]
type = alias
remote = /var/lib/labsoft/backups/test-remotes/gdrive

[onedrive]
type = alias
remote = /var/lib/labsoft/backups/test-remotes/onedrive

[nas]
type = alias
remote = /var/lib/labsoft/backups/test-remotes/nas
EOF
chmod 644 "$SECRETS_DIR/rclone_config"
compose config -q
pass "compose.yaml is valid"

if [[ "${SMOKE_NO_BUILD:-}" != "1" ]]; then
  compose build api nginx backup
fi

compose up -d --wait --wait-timeout 300
pass "default stack reached healthy state"

backup_ports="$(
  compose --profile backup config --format json |
    python3 -c 'import json, sys; service=json.load(sys.stdin)["services"]["backup"]; print(service.get("ports", []))'
)"
[[ "$backup_ports" == "[]" ]] || fail "backup service publishes a host port: $backup_ports"
key_output="$(compose --profile backup run --rm --entrypoint age-keygen backup)"
recipient="$(sed -n 's/^# public key: //p' <<<"$key_output" | head -n1)"
identity="$(sed -n '/^AGE-SECRET-KEY-/p' <<<"$key_output" | head -n1)"
[[ -n "$recipient" && -n "$identity" ]] || fail "could not generate a temporary age key for backup smoke test"
printf '%s\n' "$recipient" > "$SECRETS_DIR/backup_age_recipient"
printf '%s\n' "$identity" > "$SECRETS_DIR/backup_age_identity"
chmod 644 "$SECRETS_DIR/backup_age_recipient" "$SECRETS_DIR/backup_age_identity"

compose --profile backup run --rm backup run
successful_destinations="$(compose exec -T postgres psql -U labsoft_owner -d labsoft -tAc \
  "SELECT count(*) FROM backup_destination_status WHERE last_attempt_ok")"
[[ "$successful_destinations" == "3" ]] || fail "expected three successful backup destination reports, got $successful_destinations"
pass "encrypted backup uploaded and verified to each configured remote; status reported"

./ops/restore-drill.sh gdrive:LabSoft-Backups
pass "restore drill recovered the latest backup and passed the database integrity check"

# ---------------- Phase A: default, internet-only through the tunnel listener ----------------
for svc in postgres api nginx; do
  id="$(compose ps -q "$svc")"
  published="$(docker inspect -f '{{range $p, $b := .NetworkSettings.Ports}}{{if $b}}{{$p}} {{end}}{{end}}' "$id")"
  [[ -z "$published" ]] || fail "$svc publishes host ports by default: $published"
done
nginx_id="$(compose ps -q nginx)"
if from_network nginx 8443 "GET / HTTP/1.1" "Host: $HOST" >/dev/null 2>&1; then fail "LAN listener is on by default"; fi
code="$(from_network nginx 8080 "GET /desk HTTP/1.1" "Host: $HOST" | status_of)"
[[ "$code" == "404" ]] || fail "port 8080 should only serve the health probe by default, got $code"
pass "default stack publishes no host port; LAN listener off"

ready="$(from_network localhost 8080 "GET /health/ready HTTP/1.1" "Host: localhost")"
[[ "$(status_of <<<"$ready")" == "200" ]] || fail "/health/ready on the api: $ready"
grep -q '"status":"Healthy"' <<<"$ready" || fail "/health/ready not Healthy: $ready"
live="$(from_network nginx 8081 "GET /health/live HTTP/1.1" "Host: $HOST")"
[[ "$(status_of <<<"$live")" == "200" ]] || fail "/health/live (Access bypass) via tunnel listener: $live"
spa="$(from_network nginx 8081 "GET /desk HTTP/1.1" "Host: $HOST")"
[[ "$(status_of <<<"$spa")" == "200" ]] || fail "SPA via tunnel listener failed"
for h in content-security-policy strict-transport-security 'x-content-type-options: nosniff' 'x-frame-options: deny'; do
  grep -qi "^$h" <<<"$spa" || fail "tunnel listener header missing: $h"
done
grep -q '<div id="root">' <<<"$spa" || fail "tunnel listener did not serve the SPA"
pass "/health/ready 200 Healthy; /health/live and SPA with security headers through the tunnel listener"

# Cloudflare Access origin check (T-34): through the tunnel, staff APIs need a valid Access token.
# (CF_ACCESS_* points at a team that does not exist, so no token can validate.)
denied() { local r; r="$(from_network nginx 8081 "$@")"; [[ "$(status_of <<<"$r")" == "403" ]] && grep -q 'Cloudflare\|Tunnel\|mobile' <<<"$r"; }
denied "GET /api/staff HTTP/1.1" "Host: $HOST" || fail "tunnel request without an Access token was not refused"
denied "GET /api/staff HTTP/1.1" "Host: $HOST" "Cf-Access-Jwt-Assertion: eyJhbGciOiJSUzI1NiJ9.e30.forged" \
  || fail "tunnel request with a forged Access token was not refused"
denied "GET /api/labs/00000000-0000-0000-0000-000000000000/items HTTP/1.1" "Host: $HOST" || fail "lab API reachable without Access"
code="$(from_network nginx 8081 "GET /api/me HTTP/1.1" "Host: $HOST" | status_of)"
[[ "$code" == "401" ]] || fail "bypassed /api/me should reach the app (401 without a session), got $code"
# Android path: bypasses Access, but only with a LabSoft mobile token.
denied "GET /m/api/staff HTTP/1.1" "Host: $HOST" || fail "mobile path without a Bearer token was not refused"
# A forged or expired token answers 401 (the app then refreshes once), never access.
code="$(from_network nginx 8081 "GET /m/api/staff HTTP/1.1" "Host: $HOST" "Authorization: Bearer forged" | status_of)"
[[ "$code" == "401" ]] || fail "mobile path with a forged token should answer 401, got $code"
code="$(from_network nginx 8081 "POST /m/api/auth/mobile/refresh HTTP/1.1" "Host: $HOST" "Content-Type: application/json" "Content-Length: 0" | status_of)"
[[ "$code" != "403" && "$code" != "404" ]] || fail "mobile refresh endpoint not reachable through /m/api/ ($code)"
# Nothing reaches the API around nginx: a direct request from another container is refused.
code="$({ compose exec -T nginx wget -S -q -O /dev/null http://api:8080/api/me 2>&1 || true; } | grep -o 'HTTP/1.1 [0-9]*' | head -n1 | awk '{print $2}')"
[[ "$code" == "403" ]] || fail "direct request to the api was not refused (got $code)"
pass "Access origin check: staff APIs 403 without/forged token; bypass paths reach the app; mobile path needs a mobile token; direct api access refused"

# Tunnel listener: reachable only on the compose network; /hangfire is 404; CF-Connecting-IP is the
#    client IP there (each distinct value gets its own bucket).
if curl --noproxy '*' -s -o /dev/null --max-time 3 "http://127.0.0.1:8081/" 2>/dev/null; then fail "tunnel port 8081 reachable from the host"; fi
nginx_id="$(compose ps -q nginx)"
if docker port "$nginx_id" 8081 >/dev/null 2>&1; then fail "8081 is published"; fi
code="$(from_network nginx 8081 "GET /hangfire HTTP/1.1" "Host: $HOST" | status_of)"
[[ "$code" == "404" ]] || fail "/hangfire via tunnel returned $code"
code="$(from_network nginx 8081 "GET /hangfire/jobs HTTP/1.1" "Host: $HOST" | status_of)"
[[ "$code" == "404" ]] || fail "/hangfire/jobs via tunnel returned $code"
code="$(from_network nginx 8081 "GET /health/live HTTP/1.1" "Host: $HOST" "CF-Connecting-IP: 198.51.100.200" | status_of)"
[[ "$code" == "200" ]] || fail "tunnel listener /health/live returned $code"
for i in $(seq 1 11); do
  from_network nginx 8081 "POST /api/auth/google HTTP/1.1" "Host: $HOST" "CF-Connecting-IP: 192.0.2.$i" \
    "Content-Type: application/json" "Content-Length: 0" | status_of
done > "$WORK/tunnel-codes"
# The empty POST is answered 400; what matters is that none of the 11 is rate limited.
[[ "$(wc -l < "$WORK/tunnel-codes")" == "11" ]] || fail "tunnel sign-in requests got no answer"
! grep -q 429 "$WORK/tunnel-codes" || fail "tunnel requests did not get per-client IPs: $(tr '\n' ' ' < "$WORK/tunnel-codes")"
pass "tunnel listener: internal only, /hangfire 404, client IP from CF-Connecting-IP"

# Hardening: non-root, read-only root filesystems, PostgreSQL unpublished, app role unprivileged.
api="$(compose ps -q api)"
[[ "$(docker inspect -f '{{.Config.User}}' "$api")" == "10001:10001" ]] || fail "api user is not 10001"
[[ "$(docker inspect -f '{{.HostConfig.ReadonlyRootfs}}' "$api")" == "true" ]] || fail "api root fs is writable"
[[ "$(compose exec -T api id -u)" == "10001" ]] || fail "api process is not uid 10001"
if compose exec -T api bash -c 'touch /app/probe' 2>/dev/null; then fail "api could write to /app"; fi
compose exec -T api bash -c 'touch /tmp/probe && rm /tmp/probe' || fail "api /tmp is not writable"
[[ "$(docker inspect -f '{{.HostConfig.ReadonlyRootfs}}' "$nginx_id")" == "true" ]] || fail "nginx root fs is writable"
[[ "$(compose exec -T nginx id -u)" == "101" ]] || fail "nginx is not running as uid 101"
pg="$(compose ps -q postgres)"
[[ -z "$(docker inspect -f '{{range $p, $b := .NetworkSettings.Ports}}{{if $b}}{{$p}}{{end}}{{end}}' "$pg")" ]] \
  || fail "postgres publishes a host port"
priv="$(compose exec -T postgres psql -U labsoft_owner -d labsoft -tAc \
  "SELECT rolsuper OR rolcreaterole OR rolcreatedb FROM pg_roles WHERE rolname = 'labsoft_app'")"
[[ "$priv" == "f" ]] || fail "labsoft_app has elevated privileges"
[[ "$(docker inspect -f '{{.State.ExitCode}}' "$(compose ps -a -q migrate)")" == "0" ]] || fail "migrate did not exit 0"
pass "non-root read-only api and nginx; postgres unpublished; migrate exited 0; labsoft_app unprivileged"

# Restart keeps the Data Protection key ring (sessions survive restarts) and the stack recovers.
keys_before="$(compose exec -T api bash -c 'ls /var/lib/labsoft/keys')"
[[ -n "$keys_before" ]] || fail "no Data Protection key persisted"
compose restart api nginx >/dev/null
compose up -d --wait --wait-timeout 120 >/dev/null
[[ "$(compose exec -T api bash -c 'ls /var/lib/labsoft/keys')" == "$keys_before" ]] || fail "key ring changed on restart"
[[ "$(from_network localhost 8080 "GET /health/ready HTTP/1.1" "Host: localhost" | status_of)" == "200" ]] \
  || fail "not ready after restart"
pass "restart keeps the key ring and the stack returns to ready"

# ---------------- Phase B: optional campus LAN listener (compose.lan.yaml) ----------------
FILES+=(-f "$ROOT_DIR/compose.lan.yaml")
compose config -q
compose up -d --wait --wait-timeout 180
pass "stack with the LAN add-on reached healthy state"

# LAN: readiness through the TLS listener.
code="$(lan -o "$WORK/ready.json" -w '%{http_code}' "$BASE/health/ready")"
[[ "$code" == "200" ]] || fail "/health/ready returned $code: $(cat "$WORK/ready.json")"
grep -q '"status":"Healthy"' "$WORK/ready.json" || fail "/health/ready not Healthy: $(cat "$WORK/ready.json")"
pass "/health/ready is 200 Healthy over LAN TLS"

# LAN: SPA, security headers, TLS policy, HTTP redirect.
headers="$(lan -D - -o "$WORK/index.html" "$BASE/")"
grep -qi '^HTTP/2 200' <<<"$headers" || fail "SPA root did not return 200 over HTTP/2"
for h in content-security-policy strict-transport-security 'x-content-type-options: nosniff' 'x-frame-options: deny'; do
  grep -qi "^$h" <<<"$headers" || fail "header missing: $h"
done
grep -q '<div id="root">' "$WORK/index.html" || fail "index.html is not the SPA"
asset="$(grep -o '/assets/[^"]*\.js' "$WORK/index.html" | head -n1)"
asset_headers="$(lan -D - -o /dev/null "$BASE$asset")"
grep -qi '^cache-control: public, immutable' <<<"$asset_headers" || fail "assets not cached immutable"
grep -qi '^content-security-policy' <<<"$asset_headers" || fail "assets lost the security headers"
[[ "$(lan -o /dev/null -w '%{http_code}' "$BASE/desk")" == "200" ]] || fail "SPA fallback route failed"
if lan --tls-max 1.1 -o /dev/null "$BASE/" 2>/dev/null; then fail "TLS 1.1 accepted"; fi
redirect="$(curl --noproxy '*' -s -o /dev/null -w '%{http_code} %{redirect_url}' -H "Host: $HOST" "http://127.0.0.1:$LAN_HTTP_PORT/desk?x=1")"
[[ "$redirect" == "301 https://$HOST/desk?x=1" ]] || fail "HTTP did not redirect to HTTPS: $redirect"
pass "SPA over TLS 1.2+ with security headers; HTTP redirects to HTTPS"

# LAN: forged client identity on the LAN is ignored. Audit rows and the auth rate limiter both use the
#    client IP the API derives from nginx's X-Forwarded-For, so 11 sign-in attempts that each forge a
#    different CF-Connecting-IP / X-Forwarded-For must share one 10-per-minute bucket.
for i in $(seq 1 11); do
  lan -o /dev/null -w '%{http_code}\n' -X POST -H 'Content-Type: application/json' \
    -H "CF-Connecting-IP: 203.0.113.$i" -H "X-Forwarded-For: 198.51.100.$i" -H 'X-LabSoft-Via: tunnel' \
    --data '{}' "$BASE/api/auth/google"
done > "$WORK/lan-codes"
[[ "$(tail -n1 "$WORK/lan-codes")" == "429" ]] || fail "forged LAN headers changed the client IP: $(tr '\n' ' ' < "$WORK/lan-codes")"
! head -n10 "$WORK/lan-codes" | grep -q 429 || fail "rate limit hit too early"
pass "forged CF-Connecting-IP / X-Forwarded-For on the LAN are ignored"

# LAN: certificates: a certificate deployed by certbot's hook replaces the bootstrap one without a
#    restart, and a client that trusts the issuing CA validates the chain for the hostname.
#    (A local CA stands in for Let's Encrypt; the real issuance is a manual check in docs/runbook.md.)
openssl req -x509 -nodes -newkey rsa:2048 -days 2 -subj "/CN=LabSoft smoke CA" \
  -keyout "$WORK/ca.key" -out "$WORK/ca.crt" 2>/dev/null
openssl req -nodes -newkey rsa:2048 -subj "/CN=$HOST" -keyout "$WORK/privkey.pem" -out "$WORK/leaf.csr" 2>/dev/null
printf 'subjectAltName=DNS:%s\nextendedKeyUsage=serverAuth\n' "$HOST" > "$WORK/leaf.ext"
openssl x509 -req -in "$WORK/leaf.csr" -CA "$WORK/ca.crt" -CAkey "$WORK/ca.key" -CAcreateserial -days 2 \
  -extfile "$WORK/leaf.ext" -out "$WORK/leaf.crt" 2>/dev/null
cat "$WORK/leaf.crt" "$WORK/ca.crt" > "$WORK/fullchain.pem"
docker run --rm --user 0 --entrypoint sh \
  -v "${COMPOSE_PROJECT_NAME}_certs:/etc/letsencrypt" -v "$ROOT_DIR/ops/certbot:/opt/labsoft:ro" \
  -v "$WORK:/in:ro" -e RENEWED_LINEAGE="/etc/letsencrypt/live/$HOST" labsoft-web:smoke -c '
    mkdir -p "$RENEWED_LINEAGE" && cp /in/fullchain.pem /in/privkey.pem "$RENEWED_LINEAGE/" && /opt/labsoft/deploy-hook.sh' \
  || fail "deploy hook failed"
ok=""
for _ in $(seq 1 20); do
  if curl --noproxy '*' -sS --cacert "$WORK/ca.crt" "${RESOLVE[@]}" -o /dev/null "$BASE/health/live" 2>/dev/null; then ok=1; break; fi
  sleep 1
done
[[ -n "$ok" ]] || fail "nginx did not pick up the deployed certificate"
if curl --noproxy '*' -sS --cacert "$WORK/ca.crt" --resolve "other.smoke.test:$LAN_HTTPS_PORT:127.0.0.1" -o /dev/null \
  "https://other.smoke.test:$LAN_HTTPS_PORT/" 2>/dev/null; then fail "certificate accepted for the wrong hostname"; fi
[[ "$(compose exec -T nginx stat -c '%a %u:%g' /etc/letsencrypt/labsoft-nginx/privkey.pem)" == "640 0:101" ]] \
  || fail "nginx copy of the private key has the wrong owner or mode"
pass "deployed certificate served after hot reload and validates for $HOST only"

compose restart nginx >/dev/null
compose up -d --wait --wait-timeout 120 >/dev/null
[[ "$(curl --noproxy '*' -sS --cacert "$WORK/ca.crt" "${RESOLVE[@]}" -o /dev/null -w '%{http_code}' "$BASE/health/ready")" == "200" ]] \
  || fail "LAN listener lost the deployed certificate after a restart"
pass "LAN listener keeps the deployed certificate across a restart"

# No errors logged by the API during the run.
if compose logs --no-color api | grep -E '(^|\| )(fail|crit): |Cannot load library|Background job server is disabled'; then
  fail "api logged errors or started without its background job server"
fi
pass "api logged no errors"

echo "compose smoke test passed"
