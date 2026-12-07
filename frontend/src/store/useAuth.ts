import { createContext, useContext } from 'react';
import type { UserInfo, OperationalMode } from '../types';

export interface LoginContextResult {
  user: UserInfo;
  operationalMode: OperationalMode;
  landingPath: string;
}

export interface AuthContextType {
  user: UserInfo | null;
  token: string | null;
  isAuthenticated: boolean;
  isLoading: boolean;
  operationalMode: OperationalMode;
  isOperationalModeReady: boolean;
  operationalModeError: Error | null;
  operationalModeVersion: number | null;
  operationalModeReasonRequired: boolean;
  landingPath: string;
  reloadOperationalMode: () => Promise<void>;
  login: (username: string, password: string) => Promise<LoginContextResult>;
  logout: () => Promise<void>;
  setOperationalMode: (mode: OperationalMode, reason?: string) => Promise<void>;
  hasPermission: (permission: string) => boolean;
  hasRole: (roleCode: string | string[]) => boolean;
  canNavigate: (pathname: string, search?: string) => boolean;
  isSessionExpired?: boolean;
  idleWarning?: boolean;
  triggerSessionExpired?: () => void;
}

export const AuthContext = createContext<AuthContextType | undefined>(undefined);

export function useOptionalAuth(): AuthContextType | undefined {
  return useContext(AuthContext);
}

export function useAuth(): AuthContextType {
  const context = useOptionalAuth();
  if (!context) {
    throw new Error('useAuth must be used within an AuthProvider');
  }
  return context;
}
