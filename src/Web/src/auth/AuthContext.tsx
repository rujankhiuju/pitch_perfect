import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../api/client';
import type { LoginRequest, LoginResponse, StoreStateDto } from '../api/types';
import {
  applyMe,
  clearSession,
  loadSession,
  saveSession,
  sessionFromLogin,
  subscribeSession,
  updateStoreState,
  type StoredSession
} from './tokenStore';

interface AuthContextValue {
  session: StoredSession | null;
  ready: boolean;
  login: (input: LoginRequest) => Promise<LoginResponse>;
  logout: () => Promise<void>;
  refreshMe: () => Promise<void>;
  setStoreState: (store: StoreStateDto) => void;
  hasPermission: (permission: string) => boolean;
}

const AuthContext = createContext<AuthContextValue | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const queryClient = useQueryClient();
  const [session, setSession] = useState<StoredSession | null>(() => loadSession());
  const [ready, setReady] = useState<boolean>(() => loadSession() === null);

  useEffect(() => {
    const unsubscribe = subscribeSession(() => setSession(loadSession()));
    return () => unsubscribe();
  }, []);

  const refreshMe = useCallback(async () => {
    const result = await api.GET('/api/v1/auth/me');
    const me = unwrap(result);
    const current = loadSession();
    if (current) saveSession(applyMe(current, me));
  }, []);

  useEffect(() => {
    let cancelled = false;
    const initial = loadSession();
    if (!initial) {
      setReady(true);
      return;
    }
    (async () => {
      try {
        await refreshMe();
      } catch {
        // Offline or expired: keep the stored session for offline POS when it still exists;
        // the API client clears the session only on a definitive auth failure.
      } finally {
        if (!cancelled) setReady(true);
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [refreshMe]);

  useEffect(() => {
    const onExpired = () => {
      setSession(null);
      queryClient.clear();
    };
    window.addEventListener('ims:session-expired', onExpired);
    return () => window.removeEventListener('ims:session-expired', onExpired);
  }, [queryClient]);

  const login = useCallback(async (input: LoginRequest): Promise<LoginResponse> => {
    const result = await api.POST('/api/v1/auth/login', { body: input });
    const data = unwrap(result);
    saveSession(sessionFromLogin(data));
    return data;
  }, []);

  const logout = useCallback(async () => {
    const current = loadSession();
    try {
      if (current?.refreshToken) {
        await api.POST('/api/v1/auth/logout', { body: { refreshToken: current.refreshToken } });
      }
    } catch {
      // Local logout still proceeds if the server is unreachable.
    }
    clearSession();
    queryClient.clear();
    setSession(null);
  }, [queryClient]);

  const setStoreState = useCallback((store: StoreStateDto) => {
    const current = loadSession();
    if (!current) return;
    saveSession(updateStoreState(current, store));
  }, []);

  const hasPermission = useCallback(
    (permission: string) => session?.user.permissions.includes(permission) ?? false,
    [session]
  );

  const value = useMemo<AuthContextValue>(
    () => ({ session, ready, login, logout, refreshMe, setStoreState, hasPermission }),
    [session, ready, login, logout, refreshMe, setStoreState, hasPermission]
  );

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthContextValue {
  const context = useContext(AuthContext);
  if (!context) throw new Error('useAuth must be used inside AuthProvider');
  return context;
}
