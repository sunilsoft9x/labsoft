import AsyncStorage from '@react-native-async-storage/async-storage';
import { useNetInfo } from '@react-native-community/netinfo';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { createContext, ReactNode, useCallback, useContext, useEffect, useMemo, useState } from 'react';
import { createApiClient } from '../api/client';
import { labsoftApi, LabsoftApi } from '../api/endpoints';
import type { MeLab, MeResponse } from '../api/types';
import { config } from '../config';
import { persister } from './queryClient';
import { secureTokenStore } from './secureTokens';

const LAB_KEY = 'labsoft.lab.v1';

type Status = 'loading' | 'signedOut' | 'signedIn';

interface Session {
  status: Status;
  api: LabsoftApi;
  me: MeResponse | null;
  lab: MeLab | null;
  online: boolean;
  configError: string | null;
  selectLab(labId: string): void;
  signIn(googleIdToken: string): Promise<void>;
  signOut(): Promise<void>;
}

const SessionContext = createContext<Session | null>(null);

export function SessionProvider({ children }: { children: ReactNode }) {
  const queryClient = useQueryClient();
  const net = useNetInfo();
  const online = net.isConnected === true && net.isInternetReachable !== false;
  const [status, setStatus] = useState<Status>('loading');
  const [labId, setLabId] = useState<string | null>(null);

  const { client, configError } = useMemo(() => {
    try {
      return {
        client: createApiClient({
          baseUrl: config.apiBase,
          tokens: secureTokenStore,
          onSignedOut: () => setStatus('signedOut'),
        }),
        configError: null,
      };
    } catch (error) {
      return {
        client: createApiClient({ baseUrl: 'https://invalid.invalid', tokens: secureTokenStore }),
        configError: (error as Error).message,
      };
    }
  }, []);
  const api = useMemo(() => labsoftApi(client), [client]);

  useEffect(() => {
    void (async () => {
      const [hasSession, savedLab] = await Promise.all([client.hasSession(), AsyncStorage.getItem(LAB_KEY)]);
      setLabId(savedLab);
      setStatus(hasSession ? 'signedIn' : 'signedOut');
    })();
  }, [client]);

  // Signing out (or a failed refresh) also wipes the offline cache on the phone.
  useEffect(() => {
    if (status === 'signedOut') {
      queryClient.clear();
      void persister.removeClient();
    }
  }, [status, queryClient]);

  const meQuery = useQuery({ queryKey: ['me'], queryFn: api.me, enabled: status === 'signedIn' });
  const me = status === 'signedIn' ? (meQuery.data ?? null) : null;
  const lab = me?.labs.find((candidate) => candidate.id === labId) ?? (me?.labs.length === 1 ? me.labs[0] : null);

  const selectLab = useCallback((id: string) => {
    setLabId(id);
    void AsyncStorage.setItem(LAB_KEY, id);
  }, []);

  const signIn = useCallback(
    async (idToken: string) => {
      await client.signIn(idToken);
      queryClient.clear();
      setStatus('signedIn');
    },
    [client, queryClient],
  );

  const signOut = useCallback(async () => {
    await client.signOut();
    await AsyncStorage.multiRemove([LAB_KEY]);
    setLabId(null);
    setStatus('signedOut');
  }, [client, queryClient]);

  const value: Session = { status, api, me, lab, online, configError, selectLab, signIn, signOut };
  return <SessionContext.Provider value={value}>{children}</SessionContext.Provider>;
}

export function useSession(): Session {
  const session = useContext(SessionContext);
  if (!session) throw new Error('useSession outside SessionProvider');
  return session;
}
