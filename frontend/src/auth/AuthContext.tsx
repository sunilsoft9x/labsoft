import { createContext, ReactNode, useCallback, useContext, useEffect, useMemo, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Navigate, useLocation } from 'react-router-dom';
import { fetchMe, logout as apiLogout, signInWithGoogle } from '../api/auth';
import { setUnauthorizedHandler } from '../api/client';
import { MeLab, MeResponse } from '../api/types';
import { canAccessRule, getDefaultRoute, RouteAccessRule } from './permissions';

export const ME_QUERY_KEY = ['me'] as const;

interface AuthContextValue {
  me: MeResponse | null;
  isLoading: boolean;
  activeLab: MeLab | null;
  setActiveLabId: (labId: string) => void;
  signIn: (idToken: string) => Promise<MeResponse>;
  signOut: () => Promise<void>;
}

const AuthContext = createContext<AuthContextValue | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const queryClient = useQueryClient();
  const [selectedLabId, setSelectedLabId] = useState<string | null>(null);

  const meQuery = useQuery({
    queryKey: ME_QUERY_KEY,
    queryFn: fetchMe,
    retry: false,
    staleTime: 30_000,
  });

  useEffect(() => {
    setUnauthorizedHandler(() => {
      queryClient.setQueryData(ME_QUERY_KEY, null);
    });
    return () => setUnauthorizedHandler(null);
  }, [queryClient]);

  const me = meQuery.data ?? null;

  const activeLab = useMemo(() => {
    if (!me || me.labs.length === 0) {
      return null;
    }
    if (selectedLabId) {
      const found = me.labs.find((lab) => lab.id === selectedLabId);
      if (found) {
        return found;
      }
    }
    return me.labs[0];
  }, [me, selectedLabId]);

  const signIn = useCallback(
    async (idToken: string) => {
      const result = await signInWithGoogle(idToken);
      queryClient.setQueryData(ME_QUERY_KEY, result);
      return result;
    },
    [queryClient],
  );

  const signOut = useCallback(async () => {
    await apiLogout();
    setSelectedLabId(null);
    queryClient.setQueryData(ME_QUERY_KEY, null);
    queryClient.clear();
  }, [queryClient]);

  const value = useMemo<AuthContextValue>(
    () => ({
      me,
      isLoading: meQuery.isLoading,
      activeLab,
      setActiveLabId: setSelectedLabId,
      signIn,
      signOut,
    }),
    [me, meQuery.isLoading, activeLab, signIn, signOut],
  );

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthContextValue {
  const ctx = useContext(AuthContext);
  if (!ctx) {
    throw new Error('useAuth must be used within an AuthProvider.');
  }
  return ctx;
}

export function RequireAuth({ children }: { children: ReactNode }) {
  const { me, isLoading } = useAuth();
  const location = useLocation();

  if (isLoading) {
    return (
      <div className="min-h-screen flex items-center justify-center bg-slate-50 text-slate-600 text-sm">
        Checking session...
      </div>
    );
  }

  if (!me) {
    return <Navigate to="/login" replace state={{ from: location.pathname }} />;
  }

  return <>{children}</>;
}

export function RequireAccess({ rule, children }: { rule: RouteAccessRule; children: ReactNode }) {
  const { me, activeLab } = useAuth();

  if (!canAccessRule(me, activeLab, rule)) {
    return <Navigate to="/forbidden" replace />;
  }

  return <>{children}</>;
}

export function HomeRedirect() {
  const { me, isLoading, activeLab } = useAuth();

  if (isLoading) {
    return (
      <div className="min-h-screen flex items-center justify-center bg-slate-50 text-slate-600 text-sm">
        Loading...
      </div>
    );
  }

  return <Navigate to={getDefaultRoute(me, activeLab)} replace />;
}
