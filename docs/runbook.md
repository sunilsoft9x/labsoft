# LabSoft operations runbook

Server-side steps that cannot live in code. Run every command from the repository root on the server.
Times are IST unless stated. Each section names the task that introduced it.

**Access model (decided 2026-12-10):** LabSoft is reached only through the internet, via the Cloudflare
Tunnel, from campus and from outside alike. The default stack publishes no host port. The campus LAN
listener (`compose.lan.yaml`) still exists as an option but is off by default; the sections marked
"optional LAN listener" apply only if it is ever enabled.

## First start (T-32)

1. Install Docker Engine with the Compose plugin.
2. `cp .env.example .env` and fill in the Google client ids and `LABSOFT_HOSTNAME`.
3. `./ops/make-secrets.sh`. This creates `./secrets` (mode 0700): database passwords and keys (plus a
   self-signed certificate used only by the optional LAN listener). It never overwrites an existing
   file. Never commit `./secrets`.
4. `docker compose up -d --build --wait`. The stack is up when every service shows `healthy`.
5. Check from the server: `docker compose exec api bash -c 'exec 3<>/dev/tcp/nginx/8081; printf "GET /health/ready HTTP/1.1\r\nHost: x\r\nConnection: close\r\n\r\n" >&3; cat <&3'`
   shows `200` and `"status":"Healthy"`. Public access comes with the tunnel (T-34).

## Optional LAN listener: enabling it (T-33)

Off by default. To enable: set `LAN_BIND_IP` (and `LETSENCRYPT_EMAIL`) in `.env`, then always pass both
files: `docker compose -f compose.yaml -f compose.lan.yaml up -d --wait`. To disable again, run
`docker compose up -d` with `compose.yaml` alone.

## Optional LAN listener: campus DNS (T-33)

Ask campus IT for an internal DNS A record: `labsoft.chitkara.edu.in -> <LAN_BIND_IP>`. Outside campus the
same name resolves through Cloudflare to the tunnel (T-34). The same URL, cookies and Google sign-in origin
then work on both paths (Spec 7.1).

## Optional LAN listener: Let's Encrypt certificate, DNS-01 through Cloudflare (T-33)

Not needed for tunnel-only use: Cloudflare serves the public certificate. In the commands below,
`docker compose` means `docker compose -f compose.yaml -f compose.lan.yaml`.

Needs the `chitkara.edu.in` zone (or a delegated subzone) on Cloudflare, free plan. No inbound port 80.

1. Cloudflare dashboard → My Profile → API Tokens → Create Token → template "Edit zone DNS".
   Permissions: Zone / DNS / Edit. Zone resources: Include / Specific zone / the LabSoft zone only.
   No IP filtering is needed. Copy the token.
2. Put it in `secrets/cf_dns_api.ini`, replacing the placeholder:
   `dns_cloudflare_api_token = <token>`
3. First run against the staging CA, so mistakes do not hit Let's Encrypt rate limits:
   `LETSENCRYPT_STAGING=1 docker compose --profile certs run --rm certbot`
   Stop it with Ctrl+C once it logs "Deployed certificate", then delete the staging certificate so the
   real one is requested next:
   `docker compose --profile certs run --rm --entrypoint certbot certbot delete --cert-name "$LABSOFT_HOSTNAME"`
   (nginx keeps serving the staging copy, which browsers distrust, until step 4 replaces it.)
4. Real certificate: `docker compose --profile certs up -d certbot`. It issues the certificate, then renews
   every 12 hours (certbot renews when fewer than 30 days remain).
5. nginx picks the new certificate up within an hour with no restart. To switch at once:
   `docker compose restart nginx`.
6. Check from a campus PC browser: `https://labsoft.chitkara.edu.in` opens with no certificate warning and
   the certificate is issued by Let's Encrypt. From the server:
   `openssl s_client -connect "$LAN_BIND_IP:443" -servername "$LABSOFT_HOSTNAME" </dev/null 2>/dev/null | openssl x509 -noout -issuer -enddate`

How it fits together: certbot keeps its own files root-only in the `certs` volume. Its deploy hook
(`ops/certbot/deploy-hook.sh`) copies the live certificate to `/etc/letsencrypt/labsoft-nginx/`, readable
by the nginx group only. nginx (non-root, read-only) uses that copy when it exists, otherwise the bootstrap
certificate from `./secrets`, and reloads itself when the copy changes.

## Listener checks (T-33)

`scripts/compose-smoke.sh` checks these on every CI run:
- Default stack: no host port is published; the tunnel listener (8081) is reachable only on the compose
  network, returns 404 for `/hangfire`, and the API's client IP is Cloudflare's `CF-Connecting-IP`.
- With the LAN add-on: a forged `CF-Connecting-IP` from a campus machine is ignored (the client IP used
  for audit rows and rate limits is the TCP peer), TLS 1.1 is refused, HTTP redirects to HTTPS, and a
  deployed certificate is picked up without a restart.
