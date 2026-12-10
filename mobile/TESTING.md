# Testing the Android staff app on a phone (T-37)

This runs a **throwaway test copy** of LabSoft on your Mac and makes it reachable
from the phone over the internet with a free Cloudflare *quick tunnel*. You don't
need a Cloudflare account or a domain for this. The real server and the real
tunnel come later (docs/runbook.md).

Time: about 1 hour the first time, mostly the first Android build.

## What you need

- The Mac, with **Docker Desktop** running, **Android Studio**, **Node.js 22** and **git**.
- Your `@chitkara.edu.in` Google account. It becomes the test SuperAdmin.
- An Android phone and its USB cable. An Android Studio emulator also works if it uses a
  **Google Play** system image and you sign in to Google on it.
- Access to the Google Cloud project that holds LabSoft's OAuth clients. If you don't have
  one yet, any project works if it has an OAuth consent screen, user type **Internal**.

Use one Terminal window for parts A to D, and keep a second window open for the tunnel (part E).

## A. Get the code

```bash
cd ~/path/to/labsoft                    # your clone of sunilsoft9x/labsoft
git fetch origin
git checkout claude/t37-android-1796914382   # once PR #81 is merged: git checkout main && git pull
git pull
```

## B. Prepare the Android project and read its SHA-1

```bash
export JAVA_HOME="/Applications/Android Studio.app/Contents/jbr/Contents/Home"
export ANDROID_HOME="$HOME/Library/Android/sdk"
export PATH="$JAVA_HOME/bin:$ANDROID_HOME/platform-tools:$PATH"

cd mobile
npm ci
npx expo prebuild --platform android --clean
keytool -list -v -keystore android/app/debug.keystore -alias androiddebugkey \
  -storepass android -keypass android | grep SHA1
```

Copy the `SHA1: AA:BB:...` value. This test build is signed with this debug key. The real
release key is covered in `mobile/README.md`.

## C. Create the Google Android sign-in client

1. Open Google Cloud Console and go to **APIs & Services → Credentials**. On the newer
   screen this is **Google Auth Platform → Clients**.
2. Choose **Create credentials → OAuth client ID** and set:
   - Application type: **Android**
   - Name: `LabSoft Android (test)`
   - Package name: `in.edu.chitkara.labsoft`
   - SHA-1: the value from step B
3. Click **Create**, then open the new client. Under **Advanced settings**, tick
   **Enable custom URI scheme** and click **Save**. Google switches this off for new
   Android clients, and sign-in fails with "invalid request" without it.
4. Copy the **Client ID**. It ends in `.apps.googleusercontent.com`.

The setting can take a few minutes to take effect.

## D. Start the test server on the Mac

Go back to the repository root (`cd ..`), then:

```bash
cp .env.example .env
```

Edit `.env` and set these lines. Leave the other lines as they are.

```
APP_VERSION=test
GOOGLE_WEB_CLIENT_ID=unused-web.apps.googleusercontent.com   # or your real web client id
GOOGLE_ANDROID_CLIENT_ID=<client id from step C>
SMTP_HOST=localhost                    # receipts are not emailed in this test
COMPOSE_PROFILES=                      # empty: no named tunnel in this test
CF_ACCESS_TEAM_DOMAIN=https://labsoft-test.cloudflareaccess.com
CF_ACCESS_AUD=test
```

Then run:

```bash
./ops/make-secrets.sh
docker compose up -d --build --wait          # first build takes several minutes
docker compose run --rm migrate seed --env dev --superadmin-email YOUR.NAME@chitkara.edu.in
docker compose exec postgres psql -U labsoft_owner -d labsoft -c \
  "UPDATE lab_settings SET open_time='00:00', close_time='23:59', working_days='{1,2,3,4,5,6,7}' WHERE lab_id IS NULL;"
```

- The **dev seed** creates test data and makes your address the SuperAdmin. It adds the
  sample labs, students `0000000001` to `0000000003`, *Solder wire 0.8 mm* (500 m) and
  *Resistor 10k* (1000 pcs) in the IoT lab. Never run the dev seed on the real server.
- The `UPDATE` keeps the labs open all day, every day, so that you can test in the
  evening. A real lab is open 09:00 to 17:00, Monday to Saturday, and LabSoft refuses an
  hourly issue while the lab is closed.

## E. Open the quick tunnel (second Terminal window, leave it running)

```bash
docker run --rm --network labsoft_internal cloudflare/cloudflared:2026.12.0 \
  tunnel --no-autoupdate --protocol http2 --url http://nginx:8081
```

After a few seconds it prints an address like `https://some-random-words.trycloudflare.com`.
Copy it, then check it in a browser on the Mac:

- `https://<address>/health/live` shows `Healthy`.
- `https://<address>/m/api/me` shows a 403 message that ends with "(Cloudflare Access
  bypass)". That is correct: the mobile path wants the app's own token.

The address changes every time this command restarts. If it changes, repeat step F with
the new address.

## F. Build the app and install it on the phone

1. Turn on USB debugging on the phone. Go to Settings → About phone and tap **Build number**
   seven times. Then go to Settings → System → Developer options and turn on
   **USB debugging**.
2. Connect the phone by USB, accept the "Allow USB debugging" prompt, and check that
   `adb devices` lists the phone as `device`.
3. Create `mobile/.env`:

   ```
   EXPO_PUBLIC_API_BASE=https://<address from step E>/m
   EXPO_PUBLIC_GOOGLE_ANDROID_CLIENT_ID=<client id from step C>
   EXPO_PUBLIC_GOOGLE_HOSTED_DOMAIN=chitkara.edu.in
   ```

4. Build and install:

   ```bash
   cd mobile
   npx expo run:android --variant release
   ```

   The first build takes 10 to 20 minutes. The app installs and opens as **LabSoft Staff**.
   The APK is saved at `android/app/build/outputs/apk/release/app-release.apk` if you want
   to copy it to another phone.

## G. Tests

Item labels: in the app, open **Item lookup**, choose *Solder wire 0.8 mm*, then
**Share label sheet (A4)**. Email it to yourself, then open the PDF on the Mac screen or
print it. Do the same for *Resistor 10k*. The phone can scan the QR codes straight off
the Mac screen. The seeded students have no ID cards, so type their roll numbers.

| # | Do this | Expected result |
|---|---|---|
| 1 | Open the app and tap **Sign in with Google** with your chitkara account | A list of labs appears. Choose **Internet of Things & Embedded Systems** and the scan screen opens. |
| 2 | On the scan screen, scan the solder label | The phone vibrates and a card shows *Solder wire 0.8 mm*, available 500 of 500 m |
| 3 | **Express issue**: type roll `0000000001`, tap **Find student**, scan solder and set 10, scan resistor and set 5, pick a course, tap **Issue** | Green "Issued #… Due …" message. **This is the two-item issue.** |
| 4 | Back on the scan screen, scan the solder label | Available 490 of 500 m |
| 5 | **Return / settle**: type `0000000001`. On the solder line, enter Returned `6`, tap **Settle** | "Settled Solder wire 0.8 mm: 6 m returned." **This is the consumable settlement.** |
| 6 | Scan the solder label on the scan screen | Available 496 of 496 m (4 m recorded as used) |
| 7 | On the resistor line, enter `5` and tap **Settle** | The issue disappears from the list |
| 8 | Turn on **Airplane mode** | An "Offline" banner appears. On Express issue, the button reads **Issue (needs connection)** and cannot be pressed. Item lookup still shows the saved items. |
| 9 | While still offline, open **Shelf audit**, scan the solder label and enter Counted `496`. Then turn Airplane mode off and tap **Upload as draft** | "Uploaded as draft stocktake (1 lines)…" |
| 10 | Close the app completely and reopen it | You are still signed in. **Sign out** then returns you to the sign-in screen. |

Rows 3, 5 and 8 are the T-37 "Done when" checks.

If something fails, send a screenshot and the output of:

```bash
docker compose logs api --tail 80
```

## Common problems

- **Google says "invalid request" or "custom scheme not enabled"**: redo step C.3 and wait
  a few minutes.
- **"Not registered as LabSoft staff"**: the Google account is not the address you gave
  `--superadmin-email`.
- **"Lab is closed" when issuing**: run the `UPDATE` in step D again.
- **The app cannot reach the server**: the tunnel window from step E was closed or
  restarted. Start it again, update `mobile/.env`, and rebuild (step F.4).
- **`keytool` or `adb` not found**: run the three `export` lines from step B in this
  Terminal window.

## Clean up

Press Ctrl+C in the tunnel window, then run this in the repository root:

```bash
docker compose down -v     # deletes the test database
rm .env
```

Keep `./secrets` out of git. It is already ignored.
