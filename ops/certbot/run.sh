#!/bin/sh
# certbot service (Spec 7.3, Guide 6.1): issue the Let's Encrypt certificate for LABSOFT_HOSTNAME with
# the DNS-01 challenge through Cloudflare (works without inbound port 80), then renew every 12 hours.
# The deploy hook copies the certificate where the non-root nginx can read it; nginx reloads itself.
set -eu

HOST="${LABSOFT_HOSTNAME:-labsoft.chitkara.edu.in}"
EMAIL="${LETSENCRYPT_EMAIL:?set LETSENCRYPT_EMAIL in .env (expiry notices from Let's Encrypt)}"
HOOK=/opt/labsoft/deploy-hook.sh
SRC=/run/secrets/cf_dns_api
CRED=/tmp/cloudflare.ini

if grep -q REPLACE_WITH "$SRC"; then
  echo "secrets/cf_dns_api.ini still has the placeholder: paste a Cloudflare API token (Zone:DNS:Edit, this zone only)" >&2
  exit 1
fi
# certbot refuses credentials readable by others; keep a private copy inside the container.
umask 077
cp "$SRC" "$CRED"

STAGING=""
if [ "${LETSENCRYPT_STAGING:-0}" = "1" ]; then STAGING="--staging"; fi

if [ ! -s "/etc/letsencrypt/live/$HOST/fullchain.pem" ]; then
  echo "Requesting a certificate for $HOST" >&2
  # shellcheck disable=SC2086
  certbot certonly --non-interactive --agree-tos --email "$EMAIL" --no-eff-email $STAGING \
    --dns-cloudflare --dns-cloudflare-credentials "$CRED" --dns-cloudflare-propagation-seconds 30 \
    --cert-name "$HOST" -d "$HOST" --deploy-hook "$HOOK"
fi
RENEWED_LINEAGE="/etc/letsencrypt/live/$HOST" "$HOOK"   # make sure nginx's copy exists

trap 'exit 0' TERM INT
while :; do
  certbot renew --quiet --deploy-hook "$HOOK" || echo "certbot renew failed; will retry" >&2
  sleep 12h &
  wait $!
done
