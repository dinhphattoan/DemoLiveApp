import { createContext, useCallback, useContext, useEffect, useMemo, useState, type PropsWithChildren } from 'react';
import { ApiError, api } from '../api/client';

export type AuthUser = {
  id: string;
  email: string;
  name: string;
  roles: string[];
};

type AuthState = {
  status: 'loading' | 'anonymous' | 'authenticated' | 'error';
  user: AuthUser | null;
  loadError: string | null;
  refresh: () => Promise<AuthUser | null>;
  signOut: () => Promise<void>;
};

const AuthContext = createContext<AuthState | null>(null);

export function AuthProvider({ children }: PropsWithChildren) {
  const [user, setUser] = useState<AuthUser | null>(null);
  const [status, setStatus] = useState<AuthState['status']>('loading');
  const [loadError, setLoadError] = useState<string | null>(null);

  const refresh = useCallback(async () => {
    setStatus('loading');
    setLoadError(null);
    try {
      const current = await api.get<AuthUser>('/auth/me');
      setUser(current);
      setStatus('authenticated');
      return current;
    } catch (error) {
      if (error instanceof ApiError && error.status === 401) {
        setUser(null);
        setStatus('anonymous');
        return null;
      }
      const message = error instanceof Error ? error.message : 'Unable to verify your session.';
      setLoadError(message);
      setStatus('error');
      throw error;
    }
  }, []);

  useEffect(() => {
    void refresh().catch(() => undefined);
  }, [refresh]);

  const signOut = useCallback(async () => {
    await api.post<void>('/auth/logout');
    await api.refreshAntiforgery();
    setUser(null);
    setStatus('anonymous');
  }, []);

  const value = useMemo(
    () => ({ status, user, loadError, refresh, signOut }),
    [status, user, loadError, refresh, signOut],
  );
  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthState {
  const context = useContext(AuthContext);
  if (!context) throw new Error('useAuth must be used within AuthProvider.');
  return context;
}

export function hasRole(user: AuthUser | null, role: 'Community' | 'Admin'): boolean {
  return user?.roles.includes(role) ?? false;
}
