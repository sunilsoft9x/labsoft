#!/usr/bin/env bash
# Generate the secret files compose.yaml mounts (Guide 6.3 and T-35). Run once on the server from the repo root.
# Never commit the output: ./secrets is git-ignored and excluded from Docker build contexts.
#
#   ./ops/make-secrets.sh                 # create any missing secret; never overwrites existing ones
#   ./ops/make-secrets.sh --dir /path     # write somewhere else (used by the compose smoke test)
#
# The directory is 0700 so other host users cannot read it; files are 0644 so the non-root
# container users (api 10001, nginx 101, cloudflared 65532, backup 10001) can read their mounted copies.
# Changing pg_owner_password after the first start has no effect: PostgreSQL reads it only on initdb.
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DIR="$ROOT_DIR/secrets"
if [[ "${1:-}" == "--dir" ]]; then
  DIR="${2:?--dir needs a path}"
fi

command -v openssl >/dev/null || { echo "openssl is required" >&2; exit 1; }

umask 077
mkdir -p "$DIR"
chmod 700 "$DIR"

created=()
write_if_missing() { # name, generator command...
  local name="$1"; shift
  local path="$DIR/$name"
  if [[ -s "$path" ]]; then return 0; fi
  "$@" > "$path.tmp"
  mv "$path.tmp" "$path"
  chmod 644 "$path"
  created+=("$name")
}

# Hex keeps database passwords safe inside connection strings (no ; = ' characters).
# GSS encryption is disabled: the images have no Kerberos library and the link is the internal network.
write_if_missing pg_owner_password openssl rand -hex 32
write_if_missing pg_app_password   openssl rand -hex 32
write_if_missing jwt_signing_key   openssl rand -base64 48
write_if_missing receipt_hmac_key  openssl rand -base64 48
write_if_missing backup_host_token openssl rand -hex 32
write_if_missing backup_age_recipient printf 'REPLACE_WITH_AGE_PUBLIC_RECIPIENT\n'
write_if_missing backup_age_identity printf '# Copy the offline age identity here only while performing a restore drill.\n'
write_if_missing rclone_config printf '# Configure remotes with rclone config --config secrets/rclone_config.\n'
write_if_missing gdrive_sa_json printf '{}\n'

owner_pw="$(tr -d '\n' < "$DIR/pg_owner_password")"
app_pw="$(tr -d '\n' < "$DIR/pg_app_password")"
write_if_missing db_owner_conn printf 'Host=postgres;Port=5432;Database=labsoft;Username=labsoft_owner;Password=%s;Gss Encryption Mode=Disable\n' "$owner_pw"
write_if_missing db_app_conn   printf 'Host=postgres;Port=5432;Database=labsoft;Username=labsoft_app;Password=%s;Gss Encryption Mode=Disable\n' "$app_pw"

# Cloudflare values cannot be generated. Placeholders let the core stack start; the "edge"
# services (cloudflared, certbot) refuse to run until they are replaced (docs/runbook.md).
write_if_missing cf_tunnel_token printf 'REPLACE_WITH_CLOUDFLARE_TUNNEL_TOKEN\n'
write_if_missing cf_dns_api.ini  printf '# Cloudflare API token with Zone:DNS:Edit on the LabSoft zone only\ndns_cloudflare_api_token = REPLACE_WITH_CLOUDFLARE_DNS_API_TOKEN\n'

# Bootstrap TLS certificate: lets nginx start on 443 before Let's Encrypt has issued the real one.
# Self-signed, per server, 30 days; nginx switches to the Let's Encrypt copy automatically.
HOSTNAME_FOR_TLS="${LABSOFT_HOSTNAME:-}"
if [[ -z "$HOSTNAME_FOR_TLS" && -f "$ROOT_DIR/.env" ]]; then
  HOSTNAME_FOR_TLS="$(sed -n 's/^LABSOFT_HOSTNAME=//p' "$ROOT_DIR/.env" | tail -n1)"
fi
HOSTNAME_FOR_TLS="${HOSTNAME_FOR_TLS:-labsoft.chitkara.edu.in}"
if [[ ! -s "$DIR/tls_bootstrap_crt" || ! -s "$DIR/tls_bootstrap_key" ]]; then
  openssl req -x509 -nodes -newkey rsa:2048 -days 30 -subj "/CN=$HOSTNAME_FOR_TLS" \
    -addext "subjectAltName=DNS:$HOSTNAME_FOR_TLS" \
    -keyout "$DIR/tls_bootstrap_key" -out "$DIR/tls_bootstrap_crt" 2>/dev/null
  chmod 644 "$DIR/tls_bootstrap_key" "$DIR/tls_bootstrap_crt"
  created+=("tls_bootstrap_crt" "tls_bootstrap_key")
fi

if ((${#created[@]})); then
  echo "Created in $DIR: ${created[*]}"
else
  echo "All secrets already exist in $DIR; nothing changed."
fi
if grep -q REPLACE_WITH "$DIR/cf_tunnel_token" "$DIR/cf_dns_api.ini" 2>/dev/null; then
  echo "Reminder: paste the Cloudflare tunnel token and DNS API token before starting the tunnel/certs profiles."
fi
if grep -q REPLACE_WITH "$DIR/backup_age_recipient" 2>/dev/null; then
  echo "Reminder: configure the age public recipient and rclone remotes before running backups."
fi
