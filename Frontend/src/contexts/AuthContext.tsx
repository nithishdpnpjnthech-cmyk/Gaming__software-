import React, { createContext, useContext, useState, useEffect } from 'react';
import { apiClient, logoutBackendSession } from '../services/api';
import { User } from '../types';
import { stopSignalR } from '../services/signalr';

interface AuthContextType {
  user: User | null;
  token: string | null;
  login: (username: string, pass: string) => Promise<boolean>;
  logout: () => void;
  isLoading: boolean;
}

const AuthContext = createContext<AuthContextType | undefined>(undefined);

export const AuthProvider: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const [user, setUser] = useState<User | null>(null);
  const [token, setToken] = useState<string | null>(localStorage.getItem('gcms_token'));
  const [isLoading, setIsLoading] = useState(true);

  useEffect(() => {
    const initAuth = async () => {
      const savedToken = localStorage.getItem('gcms_token');
      if (savedToken) {
        try {
          const res = await apiClient.get('/auth/me');
          setUser(res.data);
          setToken(savedToken);
        } catch {
          localStorage.removeItem('gcms_token');
          localStorage.removeItem('gcms_refresh_token');
          localStorage.removeItem('gcms_user');
          setToken(null);
          setUser(null);
        }
      }
      setIsLoading(false);
    };
    initAuth();
  }, []);

  const login = async (username: string, password: string): Promise<boolean> => {
    try {
      const res = await apiClient.post('/auth/login', { username, password });
      const { token: jwtToken, refreshToken, user: userData } = res.data;
      localStorage.setItem('gcms_token', jwtToken);
      if (refreshToken) localStorage.setItem('gcms_refresh_token', refreshToken);
      localStorage.setItem('gcms_user', JSON.stringify(userData));
      if (userData?.branchId) localStorage.setItem('gcms_branch_id', userData.branchId);
      setToken(jwtToken);
      setUser(userData);
      return true;
    } catch {
      return false;
    }
  };

  const logout = () => {
    void logoutBackendSession();
    localStorage.removeItem('gcms_token');
    localStorage.removeItem('gcms_refresh_token');
    localStorage.removeItem('gcms_user');
    // Signing out must not fail or log details because the live connection was already gone.
    void stopSignalR().catch(() => undefined);
    setToken(null);
    setUser(null);
  };

  return (
    <AuthContext.Provider value={{ user, token, login, logout, isLoading }}>
      {children}
    </AuthContext.Provider>
  );
};

export const useAuth = () => {
  const context = useContext(AuthContext);
  if (!context) throw new Error('useAuth must be used within an AuthProvider');
  return context;
};
