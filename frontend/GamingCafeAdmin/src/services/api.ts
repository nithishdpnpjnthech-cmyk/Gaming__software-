import axios from 'axios';

const configuredBase = import.meta.env.VITE_API_BASE_URL?.trim();
export const API_BASE = configuredBase ? new URL(configuredBase).origin : window.location.origin;

if (import.meta.env.PROD && !API_BASE.startsWith('https://')) {
  throw new Error('The production admin console requires an HTTPS API origin.');
}

export const apiClient = axios.create({
  baseURL: `${API_BASE}/api`,
  timeout: 15000,
  headers: {
    'Content-Type': 'application/json',
  },
});

apiClient.interceptors.request.use((config) => {
  const token = localStorage.getItem('gcms_token');
  if (token && config.headers) {
    config.headers.Authorization = `Bearer ${token}`;
  }
  return config;
});

apiClient.interceptors.response.use(
  (response) => response,
  (error) => {
    if (error.response?.status === 401 && error.config?.url !== '/auth/login') {
      localStorage.removeItem('gcms_token');
      localStorage.removeItem('gcms_user');
      const operations = window.location.pathname.endsWith('/operations.html');
      const login = operations ? `${window.location.pathname}#/login` : '/login?reason=session';
      const alreadyLogin = operations ? window.location.hash.startsWith('#/login') : window.location.pathname === '/login';
      if (!alreadyLogin) window.location.href = login;
    }
    return Promise.reject(error);
  }
);
