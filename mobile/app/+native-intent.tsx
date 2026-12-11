/**
 * Google sign-in returns to the app through in.edu.chitkara.labsoft:/oauthredirect?...
 * expo-auth-session reads that reply itself, so the router must not treat it as a page
 * (it showed "Unmatched route"). Stay on the sign-in screen; on a cold start open home.
 */
export function redirectSystemPath({ path, initial }: { path: string; initial: boolean }): string | null {
  try {
    if (path.includes('oauthredirect')) {
      return initial ? '/' : null;
    }
    return path;
  } catch {
    return '/';
  }
}
