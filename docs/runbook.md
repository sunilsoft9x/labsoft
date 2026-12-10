# LabSoft operations runbook

Server-side steps that cannot live in code. Run every command from the repository root on the server.
Times are IST unless stated. Each section names the task that introduced it.

**Access model (decided 2026-12-10):** LabSoft is reached only through the internet, via the Cloudflare
Tunnel, from campus and from outside alike. The default stack publishes no host port. The campus LAN
listener (`compose.lan.yaml`) still exists as an option but is off by default; the sections marked
"optional LAN listener" apply only if it is ever enabled.

## First start (T-32)

1. Install Docker Engine with the Compose plugin.
2. `cp .env.example .env` and fill in the Google client ids and `LABSOFT_HOSTNAME` (the Cloudflare
   values come in the next two sections).
3. `./ops/make-secrets.sh`. This creates `./secrets` (mode 0700): database passwords and keys (plus a
   self-signed certificate used only by the optional LAN listener). It never overwrites an existing
   file. Never commit `./secrets`.
4. `docker compose up -d --build --wait`. The stack is up when every service shows `healthy`.
5. Check from the server: `docker compose exec api bash -c 'exec 3<>/dev/tcp/127.0.0.1/8080; printf "GET /health/ready HTTP/1.1\r\nHost: x\r\nConnection: close\r\n\r\n" >&3; cat <&3'`
   shows `200` and `"status":"Healthy"`. Public access comes with the tunnel (next section).

## Cloudflare Tunnel (T-34)

The tunnel is the only way in. Free plan; nothing here needs a paid feature.

1. Cloudflare dashboard → Zero Trust → Networks → Tunnels → Create a tunnel → Cloudflared. Name it
   `labsoft`. On the "Install connector" page copy the token (the long string after `--token`).
2. Paste it into `secrets/cf_tunnel_token` (one line, replacing the placeholder).
3. In the tunnel → Public hostname → Add: subdomain `labsoft`, domain `chitkara.edu.in`, path empty,
   service **HTTP** `nginx:8081`. Never point it at the API (`api:8080`).
4. Make sure `.env` has `COMPOSE_PROFILES=tunnel`, then `docker compose up -d --wait`. The tunnel page
   shows the connector as Healthy.

## Cloudflare Access (T-34)

Every path is behind Access except the student and sign-in paths and the mobile-app path, which bypass
it. The list lives in `ops/cloudflare/access-bypass.json`; the API is built from the same file and
refuses tunnel requests on any other path without a valid Access token (403).

1. Zero Trust → Settings → Authentication → Login methods → Add → **Google Workspace** (or Google),
   restricted to `chitkara.edu.in`.
2. Zero Trust → Access → Access groups → Add: `LabSoft staff`, Include → Emails → the staff who use the
   web app. Keep it in step with active staff in LabSoft. The free plan covers 50 users; only people who
   actually sign in through Access use a seat.
3. Print the applications to create: `./ops/cloudflare/print-access-setup.sh` and create them exactly
   as printed (Access → Applications → Add → Self-hosted). The staff application covers the whole
   hostname with an **Allow** policy for the group; the public-paths and mobile applications use a
   **Bypass** policy for Everyone. More specific paths win, so the bypass applications override the
   staff one on their paths.
4. Open the staff application → Overview: copy the **Application Audience (AUD) Tag**. Your team domain
   is under Zero Trust → Settings → Custom pages (`https://<team>.cloudflareaccess.com`). Put both in
   `.env` as `CF_ACCESS_AUD` and `CF_ACCESS_TEAM_DOMAIN`, then `docker compose up -d --wait`.
   Until both are set the API refuses every non-bypassed tunnel request (fails closed).
5. Security settings for the zone (free plan): SSL/TLS → Edge Certificates → Always Use HTTPS on,
   Minimum TLS 1.2; Security → WAF → Managed rules → Cloudflare Free Managed Ruleset on;
   Security → Bots → Bot Fight Mode on; Security → WAF → Rate limiting rules → one rule:
   URI path starts with `/api/auth/` → 20 requests per 10 seconds per IP → Block.
6. Tell students to use **https://labsoft.chitkara.edu.in/student** (or `/login`). The bare address `/`
   is a staff page and shows the Cloudflare login.

Checks after setup (from a phone on mobile data, not campus Wi-Fi):
- `https://labsoft.chitkara.edu.in/desk` → Cloudflare Access login page.
- `https://labsoft.chitkara.edu.in/student` → the LabSoft student login, no Cloudflare page.
- `curl -s -o /dev/null -w '%{http_code}\n' https://labsoft.chitkara.edu.in/api/staff` → `302` or `403`
  (Access), and the API itself also answers 403 to a tunnel request without a valid token, which
  `scripts/compose-smoke.sh` checks on every CI run.
- `curl -s https://labsoft.chitkara.edu.in/health/live` → `{"status":"ok"}`.

The Android app uses `https://labsoft.chitkara.edu.in/m` as its base address; nginx maps `/m/api/...` to
the API and the API accepts only LabSoft mobile tokens there.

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

## Android staff app (T-37)

- Build and install steps: `mobile/README.md` (local Gradle build, no EAS). Phone test walkthrough: `mobile/TESTING.md`.
- Server side: set `GOOGLE_ANDROID_CLIENT_ID` in `.env` to the Android OAuth client and restart `api`.
- The app uses `https://<host>/m`; Cloudflare Access must keep `/m/api/*` as a Bypass (already in `ops/cloudflare/access-bypass.json`).
- To cut off a lost phone, disable the staff user: the API checks the user is active on every mobile request, so the phone is refused at once.

