import { useCallback, useEffect, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { NavLink, Outlet, useLocation, useNavigate } from 'react-router-dom';
import { useAuth } from '../auth/AuthContext';
import { getOrCreateDeviceId, loadSession } from '../auth/tokenStore';
import { useOnlineStatus } from '../hooks/useOnlineStatus';
import { ensureActiveBlock, fullSync } from '../offline/queue';
import { useToast } from './Toast';

interface NavItem {
  to: string;
  labelKey: string;
  permission: string;
  icon: string;
}

const NAV_ITEMS: NavItem[] = [
  { to: '/dashboard', labelKey: 'nav.dashboard', permission: 'reports.read', icon: 'M3 13h8V3H3v10zm0 8h8v-6H3v6zm10 0h8V11h-8v10zm0-18v6h8V3h-8z' },
  { to: '/pos', labelKey: 'nav.pos', permission: 'sales.sell', icon: 'M7 18c-1.1 0-2 .9-2 2s.9 2 2 2 2-.9 2-2-.9-2-2-2zm10 0c-1.1 0-2 .9-2 2s.9 2 2 2 2-.9 2-2-.9-2-2-2zM7.2 14.6l.03-.12.9-1.48h7.45c.75 0 1.41-.41 1.75-1.03L20.9 4H6.21L5.27 2H2v2h2l3.6 7.59-1.35 2.44C5.52 15.37 6.48 17 8 17h12v-2H8l-.8-1.4z' },
  { to: '/products', labelKey: 'nav.products', permission: 'catalog.read', icon: 'M21 16.5c0 .38-.21.71-.53.88l-7.9 4.44c-.16.12-.36.18-.57.18s-.41-.06-.57-.18l-7.9-4.44A.991.991 0 0 1 3 16.5v-9c0-.38.21-.71.53-.88l7.9-4.44c.16-.12.36-.18.57-.18s.41.06.57.18l7.9 4.44c.32.17.53.5.53.88v9zM12 4.15 6.04 7.5 12 10.85l5.96-3.35L12 4.15zM5 9.13v6.29l6 3.37v-6.29L5 9.13zm14 0-6 3.37v6.29l6-3.37V9.13z' },
  { to: '/invoices', labelKey: 'nav.invoices', permission: 'sales.read', icon: 'M6 2h9l5 5v15H6V2zm8 1.5V8h4.5L14 3.5zM8 12h8v2H8v-2zm0 4h8v2H8v-2zM8 8h4v2H8V8z' },
  { to: '/sync', labelKey: 'nav.sync', permission: 'sync.manage', icon: 'M12 4V1L8 5l4 4V6c3.31 0 6 2.69 6 6 0 1.01-.25 1.97-.7 2.8l1.46 1.46A7.93 7.93 0 0 0 20 12c0-4.42-3.58-8-8-8zm0 14c-3.31 0-6-2.69-6-6 0-1.01.25-1.97.7-2.8L5.24 7.74A7.93 7.93 0 0 0 4 12c0 4.42 3.58 8 8 8v3l4-4-4-4v3z' },
  { to: '/settings', labelKey: 'nav.settings', permission: 'admin.manage', icon: 'M19.14 12.94c.04-.3.06-.61.06-.94 0-.32-.02-.64-.07-.94l2.03-1.58a.49.49 0 0 0 .12-.61l-1.92-3.32a.488.488 0 0 0-.59-.22l-2.39.96c-.5-.38-1.03-.7-1.62-.94l-.36-2.54a.484.484 0 0 0-.48-.41h-3.84c-.24 0-.43.17-.47.41l-.36 2.54c-.59.24-1.13.57-1.62.94l-2.39-.96c-.22-.08-.47 0-.59.22L2.74 8.87c-.12.21-.08.47.12.61l2.03 1.58c-.05.3-.09.63-.09.94s.02.64.07.94l-2.03 1.58a.49.49 0 0 0-.12.61l1.92 3.32c.12.22.37.29.59.22l2.39-.96c.5.38 1.03.7 1.62.94l.36 2.54c.05.24.24.41.48.41h3.84c.24 0 .44-.17.47-.41l.36-2.54c.59-.24 1.13-.56 1.62-.94l2.39.96c.22.08.47 0 .59-.22l1.92-3.32c.12-.22.07-.47-.12-.61l-2.01-1.58zM12 15.6c-1.98 0-3.6-1.62-3.6-3.6s1.62-3.6 3.6-3.6 3.6 1.62 3.6 3.6-1.62 3.6-3.6 3.6z' }
];

export function Layout() {
  const { t, i18n } = useTranslation();
  const { session, logout, hasPermission } = useAuth();
  const navigate = useNavigate();
  const location = useLocation();
  const online = useOnlineStatus();
  const queryClient = useQueryClient();
  const { showToast } = useToast();
  const [menuOpen, setMenuOpen] = useState(false);
  const syncingRef = useRef(false);

  const store = session?.store;
  const branchId = store?.defaultBranchId ?? null;
  const series = store?.preferences.defaultInvoiceSeries ?? 'INV';

  useEffect(() => {
    setMenuOpen(false);
  }, [location.pathname]);

  const runSync = useCallback(async () => {
    const current = loadSession();
    if (syncingRef.current || !navigator.onLine || !current?.user.permissions.includes('sync.manage')) return;
    syncingRef.current = true;
    try {
      const summary = await fullSync(getOrCreateDeviceId());
      window.dispatchEvent(new CustomEvent('ims:sync-complete', { detail: summary }));
      await queryClient.invalidateQueries({ queryKey: ['invoices'] });
    } catch {
      // Background sync failures are surfaced on the sync page; keep the app usable offline.
    } finally {
      syncingRef.current = false;
    }
  }, [queryClient]);

  useEffect(() => {
    if (!session || session.setupRequired) return;
    let cancelled = false;

    const initialise = async () => {
      if (!navigator.onLine) return;
      if (branchId && (hasPermission('sync.manage') || hasPermission('sales.sell'))) {
        await ensureActiveBlock(branchId, series);
      }
      if (!cancelled) await runSync();
    };

    void initialise();

    const onOnline = () => {
      void initialise();
    };
    window.addEventListener('online', onOnline);
    const timer = window.setInterval(() => {
      if (navigator.onLine) void runSync();
    }, 60_000);

    return () => {
      cancelled = true;
      window.removeEventListener('online', onOnline);
      window.clearInterval(timer);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [session?.user.id, session?.setupRequired, branchId, series]);

  if (!session) return null;

  const displayName = store?.identity.displayName || t('app.name');
  const roleLabel = t(`roles.${session.user.role}`, { defaultValue: session.user.role });
  const visibleItems = NAV_ITEMS.filter((item) => hasPermission(item.permission));

  const handleLogout = async () => {
    if (!window.confirm(t('auth.logoutConfirm'))) return;
    await logout();
    showToast(t('auth.sessionExpired'), 'info');
    navigate('/login', { replace: true });
  };

  const changeLanguage = (language: string) => {
    void i18n.changeLanguage(language);
  };

  return (
    <div className="app-shell">
      <aside className={`sidebar ${menuOpen ? 'sidebar--open' : ''}`}>
        <div className="sidebar__brand">
          <div className="sidebar__logo" aria-hidden="true">I</div>
          <div>
            <div className="sidebar__store" title={displayName}>{displayName}</div>
            <div className="sidebar__tagline">{t('app.name')}</div>
          </div>
        </div>
        <nav className="sidebar__nav" aria-label="Main navigation">
          {visibleItems.map((item) => (
            <NavLink
              key={item.to}
              to={item.to}
              end={false}
              className={({ isActive }) => `sidebar__link ${isActive ? 'sidebar__link--active' : ''}`}
            >
              <svg viewBox="0 0 24 24" aria-hidden="true" className="sidebar__icon"><path d={item.icon} fill="currentColor" /></svg>
              <span>{t(item.labelKey)}</span>
            </NavLink>
          ))}
        </nav>
        <div className="sidebar__footer">
          <div className="sidebar__user">
            <div className="sidebar__user-name">{session.user.fullName}</div>
            <div className="sidebar__user-role">{roleLabel} · {session.user.email}</div>
          </div>
          <button type="button" className="btn btn--sidebar" onClick={() => void handleLogout()}>
            {t('common.logout')}
          </button>
        </div>
      </aside>
      {menuOpen ? <div className="sidebar-backdrop" onClick={() => setMenuOpen(false)} /> : null}

      <div className="app-main">
        <header className="topbar">
          <button
            type="button"
            className="icon-button topbar__menu"
            onClick={() => setMenuOpen((open) => !open)}
            aria-label={menuOpen ? t('nav.closeMenu') : t('nav.openMenu')}
          >
            ☰
          </button>
          <div className={`badge ${online ? 'badge--online' : 'badge--offline'}`}>
            <span className="badge__dot" />
            {online ? t('sync.connectionOnline') : t('sync.connectionOffline')}
          </div>
          <div className="topbar__spacer" />
          <label className="topbar__language">
            <span className="sr-only">{t('common.language')}</span>
            <select value={i18n.language.startsWith('ne') ? 'ne' : 'en'} onChange={(e) => changeLanguage(e.target.value)}>
              <option value="en">{t('common.english')}</option>
              <option value="ne">{t('common.nepali')}</option>
            </select>
          </label>
        </header>
        <main className="content">
          <Outlet />
        </main>
      </div>
    </div>
  );
}
