import createClient from 'openapi-fetch';
import {
  clearSession,
  getOrCreateDeviceId,
  loadSession,
  saveSession,
  sessionFromLogin
} from '../auth/tokenStore';
import type { LoginResponse } from './types';
import { toApiError } from '../lib/errors';
import type { paths } from './schema';

export const API_BASE = (import.meta.env.VITE_API_BASE_URL ?? '').replace(/\/$/, '');

export type RefreshOutcome = 'ok' | 'invalid' | 'network';

let refreshInFlight: Promise<RefreshOutcome> | null = null;

export async function refreshAccessToken(): Promise<RefreshOutcome> {
  if (!refreshInFlight) {
    refreshInFlight = (async (): Promise<RefreshOutcome> => {
      const current = loadSession();
      if (!current?.refreshToken) return 'invalid';
      try {
        const response = await fetch(`${API_BASE}/api/v1/auth/refresh`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ refreshToken: current.refreshToken })
        });
        if (!response.ok) {
          return response.status >= 500 ? 'network' : 'invalid';
        }
        const data = (await response.json()) as LoginResponse;
        saveSession(sessionFromLogin(data));
        return 'ok';
      } catch {
        return 'network';
      }
    })().finally(() => {
      refreshInFlight = null;
    });
  }
  return refreshInFlight;
}

function isAuthEndpoint(url: string): boolean {
  return /\/api\/v1\/auth\/(login|refresh|logout)$/.test(url);
}

/**
 * Custom fetch used by openapi-fetch. Handles device header, proactive token refresh,
 * a single reactive refresh + replay on 401 with a fresh copy of the request body,
 * and never clears the session merely because the device is offline (network failure).
 */
async function authFetch(input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
  const original = input instanceof Request ? input.clone() : new Request(input, init);
  const authRoute = isAuthEndpoint(original.url);

  const send = async (token: string | null): Promise<Response> => {
    const headers = new Headers(original.headers);
    if (token && !authRoute) headers.set('Authorization', `Bearer ${token}`);
    headers.set('X-Device-Id', getOrCreateDeviceId());
    const request = new Request(original.clone(), { headers });
    return fetch(request);
  };

  let session = loadSession();
  if (!authRoute && session && Date.now() >= session.expiresAt - 30_000) {
    const outcome = await refreshAccessToken();
    session = outcome === 'ok' ? loadSession() : null;
  }

  let response = await send(session?.accessToken ?? null);

  if (response.status === 401 && !authRoute) {
    const outcome = await refreshAccessToken();
    if (outcome === 'ok') {
      const next = loadSession();
      response = await send(next?.accessToken ?? null);
    }
    if (response.status === 401) {
      clearSession();
      window.dispatchEvent(new Event('ims:session-expired'));
    }
  }

  return response;
}

export const api = createClient<paths>({
  baseUrl: API_BASE,
  fetch: authFetch
});

export interface FetchResult<T> {
  data?: T;
  error?: unknown;
  response: Response;
}

export function unwrap<T>(result: FetchResult<T>): T {
  if (!result.response.ok || result.error !== undefined) {
    throw toApiError(result.error, result.response.status);
  }
  return result.data as T;
}

export function unwrapVoid(result: FetchResult<unknown>): void {
  if (!result.response.ok || result.error !== undefined) {
    throw toApiError(result.error, result.response.status);
  }
}
