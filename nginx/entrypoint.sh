#!/bin/sh
# LabSoft nginx entrypoint (T-33). Writes the two runtime includes into /tmp (the root fs is
# read-only), then runs nginx in the foreground and reloads it when certbot renews the certificate.
#   entrypoint.sh          run nginx
#   entrypoint.sh test     write the includes and run `nginx -t` (image build check)
set -eu

HOST="${LABSOFT_HOSTNAME:-labsoft.chitkara.edu.in}"
case "$HOST" in
  ""|*[!A-Za-z0-9.-]*) echo "LABSOFT_HOSTNAME must be a plain DNS name" >&2; exit 1 ;;
esac

# certbot's deploy hook (ops/certbot/deploy-hook.sh) copies the live certificate here, readable by nginx.
LE_DIR=/etc/letsencrypt/labsoft-nginx
BOOT_CERT=/run/secrets/tls_bootstrap_crt
BOOT_KEY=/run/secrets/tls_bootstrap_key

write_includes() {
  if [ -s "$LE_DIR/fullchain.pem" ] && [ -s "$LE_DIR/privkey.pem" ]; then
    cert="$LE_DIR/fullchain.pem"; key="$LE_DIR/privkey.pem"; source="Let's Encrypt"
  elif [ -s "$BOOT_CERT" ] && [ -s "$BOOT_KEY" ]; then
    cert="$BOOT_CERT"; key="$BOOT_KEY"; source="bootstrap self-signed (browsers will warn)"
  else
    echo "No TLS certificate: run ./ops/make-secrets.sh, then issue one with the certbot service" >&2
    return 1
  fi
  printf 'ssl_certificate %s;\nssl_certificate_key %s;\n' "$cert" "$key" > /tmp/nginx_tls.conf
  printf 'server_name %s;\n' "$HOST" > /tmp/nginx_server_name.conf
  echo "TLS certificate for $HOST: $source" >&2
}

fingerprint() { stat -L -c '%Y %s' "$LE_DIR/fullchain.pem" 2>/dev/null || echo none; }

if [ "${1:-}" = "test" ]; then
  printf 'ssl_certificate /etc/nginx/test.crt;\nssl_certificate_key /etc/nginx/test.key;\n' > /tmp/nginx_tls.conf
  printf 'server_name %s;\n' "$HOST" > /tmp/nginx_server_name.conf
  exec nginx -t
fi

write_includes

# Renewal watcher: certbot renews about 30 days before expiry; pick the new files up within the hour.
(
  last="$(fingerprint)"
  while sleep "${CERT_CHECK_SECONDS:-3600}"; do
    now="$(fingerprint)"
    if [ "$now" != "$last" ] && write_includes && nginx -t -q; then
      nginx -s reload && echo "Reloaded nginx for a new certificate" >&2
      last="$now"
    fi
  done
) &

exec nginx -g 'daemon off;'
