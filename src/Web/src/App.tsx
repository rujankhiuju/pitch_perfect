import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, Route, Routes, useLocation } from 'react-router-dom';
import { useAuth } from './auth/AuthContext';
import { Layout } from './components/Layout';
import { DashboardPage } from './pages/DashboardPage';
import { InvoiceDetailPage } from './pages/InvoiceDetailPage';
import { InvoicesPage } from './pages/InvoicesPage';
import { LoginPage } from './pages/LoginPage';
import { PosPage } from './pages/PosPage';
import { ProductsPage } from './pages/ProductsPage';
import { ReceiptPage } from './pages/ReceiptPage';
import { SettingsPage } from './pages/SettingsPage';
import { SetupWizardPage } from './pages/SetupWizardPage';
import { SyncQueuePage } from './pages/SyncQueuePage';

function FullPageLoading() {
  const { t } = useTranslation();
  return (
    <div className="full-loading">
      <div className="spinner" aria-hidden="true" />
      <span>{t('common.checkingSession')}</span>
    </div>
  );
}

function RequireSession({ children }: { children: ReactNode }) {
  const { session, ready } = useAuth();
  const location = useLocation();
  if (!ready) return <FullPageLoading />;
  if (!session) {
    return <Navigate to="/login" replace state={{ from: `${location.pathname}${location.search}` }} />;
  }
  if (session.setupRequired) {
    return <Navigate to="/setup" replace />;
  }
  return <>{children}</>;
}

function SetupRoute() {
  const { session, ready } = useAuth();
  if (!ready) return <FullPageLoading />;
  if (!session) return <Navigate to="/login" replace />;
  if (!session.setupRequired) return <Navigate to="/" replace />;
  return <SetupWizardPage />;
}

function PermissionRoute({ permission, children }: { permission: string; children: ReactNode }) {
  const { hasPermission } = useAuth();
  const { t } = useTranslation();
  if (!hasPermission(permission)) {
    return (
      <div className="page">
        <div className="alert alert--error">{t('errors.forbidden')}</div>
      </div>
    );
  }
  return <>{children}</>;
}

function HomeRedirect() {
  const { hasPermission } = useAuth();
  const { t } = useTranslation();
  if (hasPermission('reports.read')) return <Navigate to="/dashboard" replace />;
  if (hasPermission('sales.sell')) return <Navigate to="/pos" replace />;
  if (hasPermission('sales.read')) return <Navigate to="/invoices" replace />;
  if (hasPermission('sync.manage')) return <Navigate to="/sync" replace />;
  if (hasPermission('catalog.read')) return <Navigate to="/products" replace />;
  return (
    <div className="page">
      <div className="alert alert--warning">{t('errors.forbidden')}</div>
    </div>
  );
}

export default function App() {
  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route path="/setup" element={<SetupRoute />} />
      <Route
        element={
          <RequireSession>
            <Layout />
          </RequireSession>
        }
      >
        <Route index element={<HomeRedirect />} />
        <Route
          path="dashboard"
          element={
            <PermissionRoute permission="reports.read">
              <DashboardPage />
            </PermissionRoute>
          }
        />
        <Route
          path="pos"
          element={
            <PermissionRoute permission="sales.sell">
              <PosPage />
            </PermissionRoute>
          }
        />
        <Route
          path="products"
          element={
            <PermissionRoute permission="catalog.read">
              <ProductsPage />
            </PermissionRoute>
          }
        />
        <Route
          path="invoices"
          element={
            <PermissionRoute permission="sales.read">
              <InvoicesPage />
            </PermissionRoute>
          }
        />
        <Route
          path="invoices/:id"
          element={
            <PermissionRoute permission="sales.read">
              <InvoiceDetailPage />
            </PermissionRoute>
          }
        />
        <Route
          path="invoices/:id/receipt"
          element={
            <PermissionRoute permission="sales.read">
              <ReceiptPage />
            </PermissionRoute>
          }
        />
        <Route
          path="sync"
          element={
            <PermissionRoute permission="sync.manage">
              <SyncQueuePage />
            </PermissionRoute>
          }
        />
        <Route
          path="settings"
          element={
            <PermissionRoute permission="admin.manage">
              <SettingsPage />
            </PermissionRoute>
          }
        />
        <Route path="*" element={<Navigate to="/" replace />} />
      </Route>
    </Routes>
  );
}
