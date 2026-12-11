import AsyncStorage from '@react-native-async-storage/async-storage';
import { createAsyncStoragePersister } from '@tanstack/query-async-storage-persister';
import { onlineManager, QueryClient } from '@tanstack/react-query';
import NetInfo from '@react-native-community/netinfo';

const WEEK = 7 * 24 * 60 * 60 * 1000;

/** Keys of read-only data kept on the phone for offline use (catalogue, courses, units, profile). */
export const PERSISTED_ROOTS = new Set(['me', 'items', 'courses', 'units']);

export const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      gcTime: WEEK,
      staleTime: 60_000,
      retry: (failureCount, error) =>
        failureCount < 2 && !(error instanceof Error && 'status' in error && Number(error.status) < 500),
    },
    mutations: { retry: false },
  },
});

export const persister = createAsyncStoragePersister({ storage: AsyncStorage, key: 'labsoft.query-cache.v1' });

export const persistOptions = {
  persister,
  maxAge: WEEK,
  buster: 'v1',
  dehydrateOptions: {
    // Only successful read-only lists; manifests of open issues are fetched live.
    shouldDehydrateQuery: (query: { queryKey: readonly unknown[]; state: { status: string } }) =>
      query.state.status === 'success' && PERSISTED_ROOTS.has(String(query.queryKey[0])),
  },
};

// Tell TanStack Query when the phone is offline so it pauses fetches instead of failing.
onlineManager.setEventListener((setOnline) =>
  NetInfo.addEventListener((state) => setOnline(state.isConnected === true && state.isInternetReachable !== false)),
);
