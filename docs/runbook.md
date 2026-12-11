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

## Before Cloudflare Access is set up (interim switch)

If the tunnel is live but the Access application (steps above) is not set up yet, for example while the
IT department arranges it, the API would refuse every staff page through the tunnel. To run in the
meantime with LabSoft's own security only:

1. In `.env` set `CF_ACCESS_ENFORCE=false` (leave `CF_ACCESS_TEAM_DOMAIN` and `CF_ACCESS_AUD` as they are),
   then `docker compose up -d --wait`.
2. Check it: `curl -sI https://<host>/api/staff | grep -i '^HTTP\|x-labsoft-access-check'` shows
   `401` (LabSoft asks for a sign-in) and `x-labsoft-access-check: off`. The API log has a warning at
   every start while the switch is off.

What still applies while it is off: requests must come through the tunnel (anything else is refused),
the `/m/api/` path accepts only LabSoft mobile tokens, and every staff page and API needs LabSoft's
Google sign-in (`chitkara.edu.in` accounts that are active LabSoft staff) and LabSoft's own role
checks. What is lost: Cloudflare's extra login in front of staff pages, so anyone on the internet can
reach the LabSoft sign-in page and the staff API (which answers 401 without a session).

The web sign-in needs a real Google **Web application** OAuth client whose authorised JavaScript
origins include `https://<host>` (no redirect URI needed), in `.env` as `GOOGLE_WEB_CLIENT_ID`.
The ID is built into the login page, so rebuild after changing it: `docker compose up -d --build --wait`.

When the Access application is ready: finish steps 1 to 4 of "Cloudflare Access", set
`CF_ACCESS_ENFORCE=true` (or delete the line), `docker compose up -d --wait`, and run the checks above.
The `x-labsoft-access-check` header must be gone and a tunnel request without an Access token gets 403.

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

## Backups (T-35)

The `backup` Compose service is an on-demand worker in the `backup` profile. It publishes no host port.
The host scheduler starts it nightly at 01:00 IST; Compose brings up PostgreSQL and the API dependencies
if needed. Dumps are created with PostgreSQL 18 `pg_dump -Fc`, encrypted with `age` before any upload,
verified with rclone, and reported to the SuperAdmin backup-status page. The default destinations are
the university Google Shared Drive and campus NAS. OneDrive is opt-in; add its remote to
`ops/backup.conf`. Retention keeps 14 daily, 8 weekly, and 12 monthly backups per remote, plus 3 local
copies in the `backupdata` volume.

### Configure destinations and encryption

1. Run `./ops/make-secrets.sh` on the server if it has not already been run. It creates the rclone
   configuration, Drive service-account file, backup status token, age-recipient placeholder, and an
   empty-for-practical-purposes identity placeholder under `secrets/`. The directory is mode 0700 and
   is never committed.
2. On an offline IT workstation with age installed, create the recovery key:
   `age-keygen -o labsoft-backup-identity.txt`. Keep that identity offline (sealed media or printed
   recovery copy). Copy only its `# public key: age1...` recipient into `secrets/backup_age_recipient`.
   The online backup worker receives the recipient only; it does not hold the private key.
3. Configure Google Drive on a trusted workstation. Use a university-owned Google Workspace service
   account, grant it Content Manager on the Shared Drive, and place its JSON key in the protected
   `secrets/gdrive_sa_json` file. Create a `gdrive` remote using
   `rclone config --config secrets/rclone_config`, choose the Drive backend and `drive` scope, set the
   Shared Drive ID, and set its `service_account_file` to `/run/secrets/gdrive_sa_json`. Securely
   transfer the completed config and service-account file to the server's `secrets/` directory.
4. To enable OneDrive, create an `onedrive` remote with
   `rclone config --config secrets/rclone_config`; select OneDrive for Business or the approved
   SharePoint document library and complete OAuth from the trusted workstation. Securely transfer the
   updated config to the server. The resulting token is stored in the rclone config secret, not an
   environment variable. Add
   `"onedrive:LabSoft-Backups"` to `BACKUP_REMOTES` in `ops/backup.conf`.
5. Configure the `nas` remote using the SFTP or SMB backend in
   `rclone config --config secrets/rclone_config`. Put the NAS hostname, account and credential in this
   protected config. Do not put credentials in `ops/backup.conf`.
6. Replace each configured remote path in `ops/backup.conf` with the actual destination folder. At least
   one remote must be configured. Check connectivity from the backup image:

   ```sh
   docker compose --profile backup run --rm --entrypoint rclone backup \
     --config /run/secrets/rclone_config lsd gdrive:
   docker compose --profile backup run --rm --entrypoint rclone backup \
     --config /run/secrets/rclone_config lsd nas:
   ```

### Nightly schedule and status

Add a root-owned host cron entry. Host scheduling keeps the job independent of the app process, while
the one-shot Compose worker supplies pinned `pg_dump`, `age`, and rclone tools:

```cron
CRON_TZ=Asia/Kolkata
0 1 * * * cd /opt/labsoft && /usr/bin/docker compose --profile backup run --rm backup >> /var/log/labsoft-backup.log 2>&1
```

For a manual run, execute `docker compose --profile backup run --rm backup`. Each enabled remote gets
an encrypted `.dump.age` object and an independently verified upload. The worker reports success or
failure with its Docker-secret bearer token to `/api/admin/backup-status`; the API stores the latest
attempt and last successful filename/time. SuperAdmins can see this at Administration → Registry &
Backup Status. A failed transfer or status report exits non-zero and remains visible in the worker log.

### Monthly restore drill

Perform one drill each month, rotating through configured remotes. Because the decryption identity stays
offline, an operator must retrieve it from sealed storage for the drill. Copy it temporarily into
`secrets/backup_age_identity` (the secrets directory remains root-only), then run:

```sh
./ops/restore-drill.sh gdrive:LabSoft-Backups
```

The script downloads the newest matching dump from that remote, decrypts it, restores it into a fresh
PostgreSQL 18 scratch container with no published port, and runs LabSoft's stock-ledger/conservation
integrity check against the restored database. The scratch container and plaintext restore file are
removed on exit. Record the date, remote, selected filename, and pass/fail result in the IT operations
log. After the drill, replace the contents of `secrets/backup_age_identity` with its placeholder comment
and return the private identity to offline storage.

### Restore to a replacement database

Use this procedure on a replacement server or a deliberately empty LabSoft database; do not restore over
a live database while the API is accepting requests.

1. Stop the application stack and preserve the original PostgreSQL volume for investigation. Keep the
   Compose project and secret files in place, then start only the empty PostgreSQL service:
   `docker compose down` followed by `docker compose up -d --wait postgres`.
2. Retrieve the private age identity from offline storage and temporarily place it at
   `secrets/backup_age_identity`. Download and decrypt the newest usable dump:
   `docker compose --profile backup run --rm --no-deps backup restore-download gdrive:LabSoft-Backups`.
3. Stream the plaintext archive from the protected Docker volume directly into the empty database:

   ```sh
   set -o pipefail
   docker compose --profile backup run --rm --no-deps --entrypoint cat backup \
     /var/lib/labsoft/backups/restore.dump |
     docker compose exec -T postgres pg_restore --exit-on-error --no-owner --no-acl \
       --username=labsoft_owner --dbname=labsoft -
   restore_status=$?
   docker compose --profile backup run --rm --no-deps backup cleanup-restore
   if [ "$restore_status" -ne 0 ]; then exit "$restore_status"; fi
   ```

4. Restore the full stack with `docker compose up -d --build --wait`, then run
   `docker compose run --rm --no-deps api integrity-check`. Confirm the API is healthy and check the
   backup status page before returning the service to users.
5. Replace the temporary identity file with its placeholder and return the private identity to offline
   storage. Do not keep decrypted archives on the server.

## Android staff app (T-37)

- Build and install steps: `mobile/README.md` (local Gradle build, no EAS). Phone test walkthrough: `mobile/TESTING.md`.
- Server side: set `GOOGLE_ANDROID_CLIENT_ID` in `.env` to the Android OAuth client and restart `api`.
- The app uses `https://<host>/m`; Cloudflare Access must keep `/m/api/*` as a Bypass (already in `ops/cloudflare/access-bypass.json`).
- To cut off a lost phone, disable the staff user: the API checks the user is active on every mobile request, so the phone is refused at once.

