import * as Google from 'expo-auth-session/providers/google';
import * as WebBrowser from 'expo-web-browser';
import { useEffect, useState } from 'react';
import { Text, View } from 'react-native';
import { ApiError } from '../src/api/types';
import { Banner, Button, Muted, Screen, Title } from '../src/components/ui';
import { config } from '../src/config';
import { useSession } from '../src/state/session';

WebBrowser.maybeCompleteAuthSession();

export default function SignIn() {
  const { signIn, online, configError } = useSession();
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [request, response, promptAsync] = Google.useIdTokenAuthRequest({
    androidClientId: config.googleAndroidClientId || 'missing',
    extraParams: config.googleHostedDomain ? { hd: config.googleHostedDomain } : undefined,
  });

  useEffect(() => {
    if (response?.type !== 'success') {
      if (response?.type === 'error') setError(response.error?.message ?? 'Google sign-in failed.');
      return;
    }
    const idToken = response.params.id_token;
    if (!idToken) {
      setError('Google did not return an ID token.');
      return;
    }
    setBusy(true);
    signIn(idToken)
      .catch((err: unknown) => {
        setError(
          err instanceof ApiError && err.status === 403
            ? 'This Google account is not registered as LabSoft staff. Ask your Lab Incharge.'
            : err instanceof Error
              ? err.message
              : 'Sign-in failed.',
        );
      })
      .finally(() => setBusy(false));
  }, [response, signIn]);

  const missingClient = !config.googleAndroidClientId;
  return (
    <Screen>
      <View style={{ height: 48 }} />
      <Title>LabSoft staff</Title>
      <Muted>Sign in with your university Google account. Students use the web page instead.</Muted>
      {configError ? <Banner tone="error">{configError}</Banner> : null}
      {missingClient ? <Banner tone="error">This build has no Google client ID (EXPO_PUBLIC_GOOGLE_ANDROID_CLIENT_ID).</Banner> : null}
      {!online ? <Banner tone="warn">You are offline. Sign-in needs a connection.</Banner> : null}
      {error ? <Banner tone="error">{error}</Banner> : null}
      <Button
        label="Sign in with Google"
        busy={busy}
        disabled={!request || !online || missingClient || !!configError}
        onPress={() => {
          setError(null);
          void promptAsync();
        }}
      />
      <Text style={{ color: '#5b6573', fontSize: 12 }}>Server: {config.apiBase || 'not set'}</Text>
    </Screen>
  );
}
