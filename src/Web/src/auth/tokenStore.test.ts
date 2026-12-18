import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { LoginResponse, StoreStateDto } from '../api/types';
import {
  applyMe,
  clearSession,
  getOrCreateDeviceId,
  loadSession,
  saveSession,
  sessionFromLogin,
  subscribeSession,
  updateStoreState,
  type StoredSession
} from './tokenStore';

const store: StoreStateDto = {
  setupComplete: true,
  defaultBranchId: '00000000-0000-4000-8000-000000000001',
  identity: {
    displayName: 'Test Store',
    legalName: 'Test Store Pvt Ltd',
    pan: '123456789',
    vatRegistered: true,
    vatNumber: '123456789',
    address: 'Kathmandu',
    phone: '9800000000',
    email: null,
    invoiceHeaderNote: null,
    logoUrl: null
  },
  preferences: {
    businessType: 'retail',
    pricesVatInclusive: true,
    defaultVatRate: 13,
    enabledPaymentMethods: ['cash'],
    receiptWidthMm: 80,
    defaultInvoiceSeries: 'INV'
  },
  defaultWarehouse: null,
  branches: []
} as unknown as StoreStateDto;

const loginResponse = {
  accessToken: 'access-1',
  refreshToken: 'refresh-1',
  expiresInSeconds: 600,
  setupRequired: false,
  store,
  user: {
    id: '00000000-0000-4000-8000-000000000010',
    orgId: '00000000-0000-4000-8000-000000000020',
    defaultBranchId: store.defaultBranchId,
    email: 'admin@example.com',
    fullName: 'Admin',
    role: 'admin',
    permissions: ['admin.manage']
  }
} as unknown as LoginResponse;

const baseSession: StoredSession = {
  accessToken: 'access-1',
  refreshToken: 'refresh-1',
  expiresAt: Date.now() + 600_000,
  user: loginResponse.user,
  setupRequired: false,
  store
};

describe('tokenStore session persistence', () => {
  beforeEach(() => {
    localStorage.clear();
  });

  afterEach(() => {
    vi.useRealTimers();
    localStorage.clear();
  });

  it('saves, loads and clears the session', () => {
    expect(loadSession()).toBeNull();
    saveSession(baseSession);
    const loaded = loadSession();
    expect(loaded?.accessToken).toBe('access-1');
    expect(loaded?.user.email).toBe('admin@example.com');
    clearSession();
    expect(loadSession()).toBeNull();
  });

  it('ignores malformed stored sessions', () => {
    localStorage.setItem('ims.session.v1', '{not-json');
    expect(loadSession()).toBeNull();
    localStorage.setItem('ims.session.v1', JSON.stringify({ accessToken: 'only-access' }));
    expect(loadSession()).toBeNull();
  });

  it('notifies subscribers until unsubscribed', () => {
    const listener = vi.fn();
    const unsubscribe = subscribeSession(listener);
    saveSession(baseSession);
    clearSession();
    expect(listener).toHaveBeenCalledTimes(2);
    unsubscribe();
    saveSession(baseSession);
    expect(listener).toHaveBeenCalledTimes(2);
  });

  it('derives expiresAt from expiresInSeconds', () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-12-17T00:00:00Z'));
    const session = sessionFromLogin(loginResponse);
    expect(session.expiresAt).toBe(Date.parse('2026-12-17T00:10:00Z'));
    expect(session.setupRequired).toBe(false);
  });

  it('applies /me updates and toggles setupRequired from store state', () => {
    const me = {
      user: { ...loginResponse.user, fullName: 'Updated Admin' },
      setupRequired: false,
      store
    };
    const afterMe = applyMe(baseSession, me as never);
    expect(afterMe.user.fullName).toBe('Updated Admin');

    const incompleteStore = { ...store, setupComplete: false } as unknown as StoreStateDto;
    const afterStore = updateStoreState(baseSession, incompleteStore);
    expect(afterStore.setupRequired).toBe(true);
    const completeAgain = updateStoreState(afterStore, store);
    expect(completeAgain.setupRequired).toBe(false);
  });

  it('creates and reuses a stable device id', () => {
    const first = getOrCreateDeviceId();
    const second = getOrCreateDeviceId();
    expect(first).toBeTruthy();
    expect(second).toBe(first);
  });
});
