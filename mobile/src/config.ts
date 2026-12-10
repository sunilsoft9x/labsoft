/**
 * Build-time settings. Expo inlines EXPO_PUBLIC_* values when the APK is built,
 * so set them in mobile/.env (see .env.example) before `npx expo run:android`.
 * Nothing here is secret: Google OAuth client IDs are public identifiers.
 */
export const config = {
  /** The mobile path of the server, e.g. https://labsoft.example.edu/m (nginx maps /m/api to /api). */
  apiBase: process.env.EXPO_PUBLIC_API_BASE ?? '',
  /** OAuth client of type "Android" (package name + SHA-1 of the signing key). */
  googleAndroidClientId: process.env.EXPO_PUBLIC_GOOGLE_ANDROID_CLIENT_ID ?? '',
  /** Optional: Google Workspace domain hint shown on the account picker. */
  googleHostedDomain: process.env.EXPO_PUBLIC_GOOGLE_HOSTED_DOMAIN ?? '',
};
