# LabSoft operations runbook

Server-side steps that cannot live in code. Run every command from the repository root on the server.
Times are IST unless stated. Each section names the task that introduced it.

## First start (T-32)

1. Install Docker Engine with the Compose plugin.
2. `cp .env.example .env` and fill in the Google client ids, `LABSOFT_HOSTNAME`, `LAN_BIND_IP`
   (the server's campus address) and `LETSENCRYPT_EMAIL`.
3. `./ops/make-secrets.sh`. This creates `./secrets` (mode 0700): database passwords, keys, and a 30-day
   self-signed bootstrap certificate. It never overwrites an existing file. Never commit `./secrets`.
4. `docker compose up -d --build --wait`. The stack is up when every service shows `healthy`.
5. Check: `curl -k --resolve "$LABSOFT_HOSTNAME:443:$LAN_BIND_IP" "https://$LABSOFT_HOSTNAME/health/ready"`
   returns 200 and `"status":"Healthy"`.

## Campus DNS (T-33)

Ask campus IT for an internal DNS A record: `labsoft.chitkara.edu.in -> <LAN_BIND_IP>`. Outside campus the
same name resolves through Cloudflare to the tunnel (T-34). The same URL, cookies and Google sign-in origin
then work on both paths (Spec 7.1).

## Let's Encrypt certificate, DNS-01 through Cloudflare (T-33)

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

- A forged `CF-Connecting-IP` from a campus machine is ignored: the API's client IP (audit rows, rate
  limits) is the TCP peer that nginx sees. `scripts/compose-smoke.sh` checks this, and the tunnel listener's
  `/hangfire` 404, on every CI run.
- Port 8081 (tunnel listener) is never published on the host; only `cloudflared` on the compose network
  reaches it.
