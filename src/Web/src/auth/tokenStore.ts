import type { AuthUserDto, LoginResponse, MeResponse, StoreStateDto } from '../api/types';

const SESSION_KEY = 'ims.session.v1';
const DEVICE_KEY = 'ims.device.v1';

export interface StoredSession {
  accessToken: string;
  refreshToken: string;
  expiresAt: number;
  user: AuthUserDto;
  setupRequired: boolean;
  store: StoreStateDto;
}

export type SessionListener = () => void;
const listeners = new Set<SessionListener>();

export function subscribeSession(listener: SessionListener): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

function notify(): void {
  for (const listener of listeners) {
    try {
      listener();
    } catch {
      // Listener failures must never break session persistence.
    }
  }
}

export function getOrCreateDeviceId(): string {
  try {
    const existing = localStorage.getItem(DEVICE_KEY);
    if (existing) return existing;
    const created = typeof crypto !== 'undefined' && 'randomUUID' in crypto
      ? crypto.randomUUID()
      : `dev-${Date.now().toString(16)}-${Math.random().toString(16).slice(2, 10)}`;
    localStorage.setItem(DEVICE_KEY, created);
    return created;
  } catch {
    return '00000000-0000-4000-8000-000000000000';
  }
}

export function loadSession(): StoredSession | null {
  try {
    const raw = localStorage.getItem(SESSION_KEY);
    if (!raw) return null;
    const parsed = JSON.parse(raw) as StoredSession;
    if (!parsed.accessToken || !parsed.refreshToken || !parsed.user) return null;
    return parsed;
  } catch {
    return null;
  }
}

export function saveSession(session: StoredSession): void {
  try {
    localStorage.setItem(SESSION_KEY, JSON.stringify(session));
  } catch {
    // Ignore storage quota/availability issues; in-memory session still works for this page load.
  }
  notify();
}

export function clearSession(): void {
  try {
    localStorage.removeItem(SESSION_KEY);
  } catch {
    // Ignore.
  }
  notify();
}

export function sessionFromLogin(response: LoginResponse): StoredSession {
  return {
    accessToken: response.accessToken,
    refreshToken: response.refreshToken,
    expiresAt: Date.now() + Number(response.expiresInSeconds) * 1000,
    user: response.user,
    setupRequired: response.setupRequired,
    store: response.store
  };
}

export function applyMe(session: StoredSession, me: MeResponse): StoredSession {
  return {
    ...session,
    user: me.user,
    setupRequired: me.setupRequired,
    store: me.store
  };
}

export function updateStoreState(session: StoredSession, store: StoreStateDto): StoredSession {
  return {
    ...session,
    store,
    setupRequired: !store.setupComplete
  };
}
