# LabSoft Staff (Android)

Expo SDK 58 app for lab staff (Guide 6.5): scan hub, express issue, return/settle,
shelf audit (works offline), item lookup and label PDF sharing. Students do not
use it; they use the web `/student` page.

The app talks to `https://<host>/m/api/...`. nginx maps `/m/api/` to the API and
that path skips Cloudflare Access; the API accepts only mobile staff tokens there.

## Develop

```bash
cd mobile
npm ci
npm run typecheck
npm test
```

## Settings (`mobile/.env`)

Copy `.env.example` to `.env`. The values are compiled into the APK; none is secret.

| Variable | Value |
| --- | --- |
| `EXPO_PUBLIC_API_BASE` | `https://<your LabSoft host>/m` |
| `EXPO_PUBLIC_GOOGLE_ANDROID_CLIENT_ID` | the Android OAuth client ID (below) |
| `EXPO_PUBLIC_GOOGLE_HOSTED_DOMAIN` | `chitkara.edu.in` (account picker hint only; the server enforces the domain) |

## Google sign-in (one time)

1. Make a release signing key (keep it and its passwords safe; losing it means
   phones must uninstall and reinstall):
   `keytool -genkeypair -v -keystore labsoft-release.jks -alias labsoft -keyalg RSA -keysize 4096 -validity 9125`
2. Print its SHA-1: `keytool -list -v -keystore labsoft-release.jks -alias labsoft`.
3. Google Cloud Console > APIs & Services > Credentials > Create OAuth client ID >
   **Android**: package `in.edu.chitkara.labsoft`, the SHA-1 above.
   On that client, open **Advanced settings** and enable **Custom URI scheme**
   (Google turns it off for new Android clients; the sign-in redirect
   `in.edu.chitkara.labsoft:/oauthredirect` needs it).
4. Put the client ID in `mobile/.env` and in the server `.env` as
   `GOOGLE_ANDROID_CLIENT_ID` (compose passes it to `Google:ClientIds`), then
   `docker compose up -d api`.

## Build the APK locally (no EAS, no paid plan)

Needs JDK 17 and the Android SDK (Android Studio installs both), on the Mac or any PC.

```bash
cd mobile
npm ci
npx expo prebuild --platform android --clean   # generates android/ (git-ignored)
```

Point the release build at your key: add to `~/.gradle/gradle.properties`

```
LABSOFT_STORE_FILE=/absolute/path/labsoft-release.jks
LABSOFT_STORE_PASSWORD=...
LABSOFT_KEY_ALIAS=labsoft
LABSOFT_KEY_PASSWORD=...
```

and in `android/app/build.gradle`, inside `signingConfigs { }` add

```groovy
release {
    storeFile file(LABSOFT_STORE_FILE)
    storePassword LABSOFT_STORE_PASSWORD
    keyAlias LABSOFT_KEY_ALIAS
    keyPassword LABSOFT_KEY_PASSWORD
}
```

and change `buildTypes.release.signingConfig` from `signingConfigs.debug` to
`signingConfigs.release`. (Re-do this after every `prebuild --clean`.) Then:

```bash
cd android && ./gradlew assembleRelease
# APK: android/app/build/outputs/apk/release/app-release.apk
adb install -r app/build/outputs/apk/release/app-release.apk   # or copy the file to the phone
```

For a quick test on a USB-connected phone, `npx expo run:android` builds and
installs a debug build (Google sign-in then needs a second Android OAuth client
with the debug key's SHA-1).

## Offline behaviour

- The item catalogue, courses, units and profile are cached on the phone for 7
  days and shown when offline.
- Issue, return and settle are disabled offline (they change stock).
- Shelf audit stores scanned codes and counts on the phone, survives restarts,
  and uploads them as a **draft** stocktake when online. An Incharge reviews and
  applies the draft on the web.
- Signing out, or a refused token refresh, wipes the cache and tokens.
