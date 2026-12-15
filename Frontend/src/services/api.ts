import axios, { type InternalAxiosRequestConfig } from 'axios';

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

type RetryableConfig = InternalAxiosRequestConfig & { _retry?: boolean };

let refreshInFlight: Promise<string | null> | null = null;

function clearSessionAndRedirect() {
  localStorage.removeItem('gcms_token');
  localStorage.removeItem('gcms_refresh_token');
  localStorage.removeItem('gcms_user');
  const operations = window.location.pathname.endsWith('/operations.html');
  const login = operations ? `${window.location.pathname}#/login` : '/login?reason=session';
  const alreadyLogin = operations ? window.location.hash.startsWith('#/login') : window.location.pathname === '/login';
  if (!alreadyLogin) window.location.href = login;
}

async function refreshAccessToken(): Promise<string | null> {
  if (refreshInFlight) return refreshInFlight;

  const refreshToken = localStorage.getItem('gcms_refresh_token');
  if (!refreshToken) return null;

  refreshInFlight = (async () => {
    try {
      const response = await axios.post<{
        token: string;
        refreshToken: string;
        user: unknown;
      }>(`${API_BASE}/api/auth/refresh`, { refreshToken }, {
        timeout: 15000,
        headers: { 'Content-Type': 'application/json' },
      });
      localStorage.setItem('gcms_token', response.data.token);
      if (response.data.refreshToken) {
        localStorage.setItem('gcms_refresh_token', response.data.refreshToken);
      }
      if (response.data.user) {
        localStorage.setItem('gcms_user', JSON.stringify(response.data.user));
      }
      return response.data.token;
    } catch {
      return null;
    } finally {
      refreshInFlight = null;
    }
  })();

  return refreshInFlight;
}

export async function logoutBackendSession(): Promise<void> {
  const token = localStorage.getItem('gcms_token');
  const refreshToken = localStorage.getItem('gcms_refresh_token');
  if (!token) return;
  try {
    await axios.post(
      `${API_BASE}/api/auth/logout`,
      { refreshToken },
      {
        timeout: 5000,
        headers: {
          'Content-Type': 'application/json',
          Authorization: `Bearer ${token}`,
        },
      }
    );
  } catch {
    // Ignore logout transport failures while clearing client session state.
  }
}

declare module 'axios' {
  interface AxiosRequestConfig {
    /** A business-wide read: the selected branch is not sent. */
    allBranches?: boolean;
  }
}

apiClient.interceptors.request.use((config) => {
  const token = localStorage.getItem('gcms_token');
  if (token && config.headers) {
    config.headers.Authorization = `Bearer ${token}`;
  }
  const selectedBranchId = localStorage.getItem('gcms_branch_id');
  if (selectedBranchId && !config.allBranches && config.headers && !config.headers['X-Branch-Id']) {
    config.headers['X-Branch-Id'] = selectedBranchId;
  }
  return config;
});

apiClient.interceptors.response.use(
  (response) => response,
  async (error) => {
    const config = error.config as RetryableConfig | undefined;
    const url = config?.url ?? '';
    const isAuthEndpoint =
      url.includes('/auth/login') || url.includes('/auth/refresh') || url.includes('/auth/logout');

    if (error.response?.status === 401 && config && !config._retry && !isAuthEndpoint) {
      config._retry = true;
      const nextToken = await refreshAccessToken();
      if (nextToken) {
        config.headers = config.headers ?? {};
        config.headers.Authorization = `Bearer ${nextToken}`;
        return apiClient(config);
      }
      clearSessionAndRedirect();
    } else if (error.response?.status === 401 && !isAuthEndpoint) {
      clearSessionAndRedirect();
    }
    return Promise.reject(error);
  }
);
