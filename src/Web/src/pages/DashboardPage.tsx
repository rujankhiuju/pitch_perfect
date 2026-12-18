import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router-dom';
import { api, unwrap } from '../api/client';
import { useAuth } from '../auth/AuthContext';
import { errorText } from '../i18n/errorText';
import { formatDate, formatMoney, formatQty, num } from '../lib/format';

export function DashboardPage() {
  const { t, i18n } = useTranslation();
  const locale = i18n.language;
  const navigate = useNavigate();
  const { hasPermission } = useAuth();

  const dashboardQuery = useQuery({
    queryKey: ['reports', 'dashboard'],
    queryFn: async () => unwrap(await api.GET('/api/v1/reports/dashboard'))
  });
  const summaryQuery = useQuery({
    queryKey: ['reports', 'sales-summary'],
    queryFn: async () => unwrap(await api.GET('/api/v1/reports/sales-summary'))
  });

  if (dashboardQuery.error) {
    const code = (dashboardQuery.error as { code?: string }).code;
    return (
      <div className="page">
        <header className="page__header">
          <div>
            <h1>{t('dashboard.title')}</h1>
          </div>
        </header>
        <div className="alert alert--error">{code === 'forbidden' ? t('dashboard.noPermission') : errorText(dashboardQuery.error, t)}</div>
      </div>
    );
  }

  if (dashboardQuery.isLoading || !dashboardQuery.data) {
    return <div className="page"><div className="loading">{t('common.loading')}</div></div>;
  }

  const data = dashboardQuery.data;

  return (
    <div className="page">
      <header className="page__header">
        <div>
          <h1>{t('dashboard.title')}</h1>
          <p className="muted">{t('dashboard.subtitle', { bsDate: data.bsDate })}</p>
        </div>
        <div className="page__actions">
          {hasPermission('sales.sell') ? (
            <button type="button" className="btn btn--primary" onClick={() => navigate('/pos')}>{t('dashboard.newSale')}</button>
          ) : null}
          {hasPermission('sales.read') ? (
            <button type="button" className="btn btn--secondary" onClick={() => navigate('/invoices')}>{t('dashboard.viewInvoices')}</button>
          ) : null}
        </div>
      </header>

      <section className="stat-grid">
        <div className="stat-card">
          <div className="stat-card__label">{t('dashboard.todayInvoices')}</div>
          <div className="stat-card__value">{data.todayInvoiceCount}</div>
        </div>
        <div className="stat-card">
          <div className="stat-card__label">{t('dashboard.todayTaxable')}</div>
          <div className="stat-card__value">{formatMoney(data.todayTaxableAmount, locale)}</div>
        </div>
        <div className="stat-card">
          <div className="stat-card__label">{t('dashboard.todayVat')}</div>
          <div className="stat-card__value">{formatMoney(data.todayVatAmount, locale)}</div>
        </div>
        <div className="stat-card stat-card--accent">
          <div className="stat-card__label">{t('dashboard.todayTotal')}</div>
          <div className="stat-card__value">{formatMoney(data.todayTotalAmount, locale)}</div>
        </div>
        <div className="stat-card">
          <div className="stat-card__label">{t('dashboard.outstandingReceivable')}</div>
          <div className="stat-card__value">{formatMoney(data.outstandingReceivableTotal, locale)}</div>
        </div>
        <div className={`stat-card ${num(data.negativeStockCount) > 0 ? 'stat-card--danger' : ''}`}>
          <div className="stat-card__label">{t('dashboard.negativeStockCount')}</div>
          <div className="stat-card__value">{data.negativeStockCount}</div>
        </div>
      </section>

      <section className="panel">
        <div className="panel__header">
          <h2>{t('dashboard.negativeStock')}</h2>
        </div>
        {data.negativeStock.length === 0 ? (
          <p className="muted">{t('dashboard.noNegativeStock')}</p>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th>{t('dashboard.product')}</th>
                  <th>{t('common.sku')}</th>
                  <th>{t('dashboard.warehouse')}</th>
                  <th className="num">{t('dashboard.balance')}</th>
                </tr>
              </thead>
              <tbody>
                {data.negativeStock.map((row) => (
                  <tr key={`${row.productId}-${row.warehouseId}`}>
                    <td>{row.productName}</td>
                    <td>{row.sku}</td>
                    <td>{row.warehouseName}</td>
                    <td className="num text-danger">{formatQty(row.quantity)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section className="panel">
        <div className="panel__header">
          <h2>{t('dashboard.last7Days')}</h2>
        </div>
        {summaryQuery.isLoading ? (
          <div className="loading">{t('common.loading')}</div>
        ) : summaryQuery.error ? (
          <div className="alert alert--error">{errorText(summaryQuery.error, t)}</div>
        ) : !summaryQuery.data || summaryQuery.data.days.length === 0 ? (
          <p className="muted">{t('dashboard.noRecentSales')}</p>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th>{t('dashboard.bsDate')}</th>
                  <th>{t('common.date')}</th>
                  <th className="num">{t('dashboard.invoices')}</th>
                  <th className="num">{t('dashboard.todayTaxable')}</th>
                  <th className="num">{t('dashboard.todayVat')}</th>
                  <th className="num">{t('dashboard.todayTotal')}</th>
                  <th className="num">{t('dashboard.paid')}</th>
                  <th className="num">{t('dashboard.credit')}</th>
                </tr>
              </thead>
              <tbody>
                {summaryQuery.data.days.map((day) => (
                  <tr key={day.adDate}>
                    <td>{day.bsDate}</td>
                    <td>{formatDate(`${day.adDate}T00:00:00`, locale)}</td>
                    <td className="num">{day.invoiceCount}</td>
                    <td className="num">{formatMoney(day.taxableAmount, locale)}</td>
                    <td className="num">{formatMoney(day.vatAmount, locale)}</td>
                    <td className="num">{formatMoney(day.totalAmount, locale)}</td>
                    <td className="num">{formatMoney(day.paidAmount, locale)}</td>
                    <td className="num">{formatMoney(day.creditAmount, locale)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
}
