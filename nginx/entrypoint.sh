#!/bin/sh
# LabSoft nginx entrypoint. Writes the runtime includes into /tmp (the root fs is read-only), then runs
# nginx in the foreground.
#   LAN_LISTENER=off (default)  tunnel listener only (8081, reached by cloudflared); no TLS here,
#                               Cloudflare terminates TLS.
#   LAN_LISTENER=on             also the campus TLS listener on 8443 (compose.lan.yaml); reloads nginx
#                               when certbot renews the certificate.
#   entrypoint.sh test          write the includes with the LAN listener on and run `nginx -t` (build check)
set -eu

HOST="${LABSOFT_HOSTNAME:-labsoft.chitkara.edu.in}"
case "$HOST" in
  ""|*[!A-Za-z0-9.-]*) echo "LABSOFT_HOSTNAME must be a plain DNS name" >&2; exit 1 ;;
esac
LAN="${LAN_LISTENER:-off}"
case "$LAN" in on|off) ;; *) echo "LAN_LISTENER must be on or off" >&2; exit 1 ;; esac

# certbot's deploy hook (ops/certbot/deploy-hook.sh) copies the live certificate here, readable by nginx.
LE_DIR=/etc/letsencrypt/labsoft-nginx
BOOT_CERT=/run/secrets/tls_bootstrap_crt
BOOT_KEY=/run/secrets/tls_bootstrap_key

write_common() {
  printf 'server_name %s;\n' "$HOST" > /tmp/nginx_server_name.conf
  if [ "$1" = on ]; then
    printf 'include /etc/nginx/optional/lan.conf;\n' > /tmp/nginx_optional.conf
    printf 'location / { return 301 https://$host$request_uri; }\n' > /tmp/nginx_http_default.conf
  else
    : > /tmp/nginx_optional.conf
    printf 'location / { return 404; }\n' > /tmp/nginx_http_default.conf
  fi
}

write_tls() {
  if [ -s "$LE_DIR/fullchain.pem" ] && [ -s "$LE_DIR/privkey.pem" ]; then
    cert="$LE_DIR/fullchain.pem"; key="$LE_DIR/privkey.pem"; source="Let's Encrypt"
  elif [ -s "$BOOT_CERT" ] && [ -s "$BOOT_KEY" ]; then
    cert="$BOOT_CERT"; key="$BOOT_KEY"; source="bootstrap self-signed (browsers will warn)"
  else
    echo "LAN listener: no TLS certificate. Run ./ops/make-secrets.sh, then issue one with certbot" >&2
    return 1
  fi
  printf 'ssl_certificate %s;\nssl_certificate_key %s;\n' "$cert" "$key" > /tmp/nginx_tls.conf
  echo "LAN listener TLS certificate for $HOST: $source" >&2
}

fingerprint() { stat -L -c '%Y %s' "$LE_DIR/fullchain.pem" 2>/dev/null || echo none; }

if [ "${1:-}" = "test" ]; then
  write_common on
  printf 'ssl_certificate /etc/nginx/test.crt;\nssl_certificate_key /etc/nginx/test.key;\n' > /tmp/nginx_tls.conf
  exec nginx -t
fi

write_common "$LAN"
echo "LabSoft nginx for $HOST: tunnel listener on 8081; LAN listener $LAN" >&2

if [ "$LAN" = on ]; then
  write_tls
  # Renewal watcher: certbot renews about 30 days before expiry; pick the new files up within the hour.
  (
    last="$(fingerprint)"
    while sleep "${CERT_CHECK_SECONDS:-3600}"; do
      now="$(fingerprint)"
      if [ "$now" != "$last" ] && write_tls && nginx -t -q; then
        nginx -s reload && echo "Reloaded nginx for a new certificate" >&2
        last="$now"
      fi
    done
  ) &
fi

exec nginx -g 'daemon off;'
