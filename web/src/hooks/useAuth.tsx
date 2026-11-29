import { createContext, useCallback, useContext, useEffect, useState, type ReactNode } from 'react';
import { api } from '../api/client';
import type { AuthResponseDto, UserProfileDto } from '../types/monitoring';

const REFRESH_STORAGE_KEY = 'dsrail_refresh_token';

interface AuthContextValue {
  user: UserProfileDto | null;
  accessToken: string | null;
  isRestoring: boolean;
  login: (email: string, password: string) => Promise<void>;
  register: (email: string, displayName: string, password: string) => Promise<void>;
  logout: () => Promise<void>;
}

const AuthContext = createContext<AuthContextValue | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState<UserProfileDto | null>(null);
  const [accessToken, setAccessToken] = useState<string | null>(null);
  const [isRestoring, setIsRestoring] = useState(true);

  const applySession = useCallback((auth: AuthResponseDto) => {
    setAccessToken(auth.accessToken);
    setUser(auth.user);
    window.localStorage.setItem(REFRESH_STORAGE_KEY, auth.refreshToken);
  }, []);

  const clearSession = useCallback(() => {
    setAccessToken(null);
    setUser(null);
    window.localStorage.removeItem(REFRESH_STORAGE_KEY);
  }, []);

  useEffect(() => {
    const storedRefresh = window.localStorage.getItem(REFRESH_STORAGE_KEY);
    if (!storedRefresh) {
      setIsRestoring(false);
      return;
    }

    let active = true;
    api
      .refresh(storedRefresh)
      .then((res) => {
        if (active) applySession(res);
      })
      .catch(() => {
        if (active) clearSession();
      })
      .finally(() => {
        if (active) setIsRestoring(false);
      });

    return () => {
      active = false;
    };
  }, [applySession, clearSession]);

  const login = useCallback(
    async (email: string, password: string) => {
      const res = await api.login(email, password);
      applySession(res);
    },
    [applySession],
  );

  const register = useCallback(
    async (email: string, displayName: string, password: string) => {
      const res = await api.register(email, displayName, password);
      applySession(res);
    },
    [applySession],
  );

  const logout = useCallback(async () => {
    const storedRefresh = window.localStorage.getItem(REFRESH_STORAGE_KEY);
    clearSession();
    if (storedRefresh) {
      try {
        await api.logout(storedRefresh);
      } catch {
        // Ignore network/revocation errors on local sign-out
      }
    }
  }, [clearSession]);

  return (
    <AuthContext.Provider value={{ user, accessToken, isRestoring, login, register, logout }}>
      {children}
    </AuthContext.Provider>
  );
}

export function useAuth(): AuthContextValue {
  const ctx = useContext(AuthContext);
  if (!ctx) {
    throw new Error('useAuth must be used inside AuthProvider');
  }
  return ctx;
}
