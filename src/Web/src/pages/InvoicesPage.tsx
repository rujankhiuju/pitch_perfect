import { useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router-dom';
import { api, unwrap } from '../api/client';
import { errorText } from '../i18n/errorText';
import { formatDateTime, formatMoney, num, toIsoDateEnd, toIsoDateStart } from '../lib/format';

interface InvoiceFilters {
  search: string;
  flaggedOnly: boolean;
  source: string;
  fromDate: string;
  toDate: string;
}

const EMPTY_FILTERS: InvoiceFilters = {
  search: '',
  flaggedOnly: false,
  source: '',
  fromDate: '',
  toDate: ''
};

export function InvoicesPage() {
  const { t, i18n } = useTranslation();
  const locale = i18n.language;
  const [draft, setDraft] = useState<InvoiceFilters>(EMPTY_FILTERS);
  const [applied, setApplied] = useState<InvoiceFilters>(EMPTY_FILTERS);
  const [page, setPage] = useState(1);

  const invoicesQuery = useQuery({
    queryKey: ['invoices', { applied, page }],
    queryFn: async () =>
      unwrap(
        await api.GET('/api/v1/invoices', {
          params: {
            query: {
              page,
              pageSize: 20,
              sort: '-occurredat',
              search: applied.search.trim() || undefined,
              fromUtc: toIsoDateStart(applied.fromDate),
              toUtc: toIsoDateEnd(applied.toDate),
              flaggedOnly: applied.flaggedOnly ? true : undefined,
              source: applied.source || undefined
            }
          }
        })
      )
  });

  const applyFilters = (event: FormEvent) => {
    event.preventDefault();
    setApplied({ ...draft, search: draft.search.trim() });
    setPage(1);
  };

  const clearFilters = () => {
    setDraft(EMPTY_FILTERS);
    setApplied(EMPTY_FILTERS);
    setPage(1);
  };

  const statusLabel = (status: string) => {
    if (status === 'posted') return t('invoices.statusPosted');
    if (status === 'voided') return t('invoices.statusVoided');
    return status;
  };

  const invoices = invoicesQuery.data?.items ?? [];
  const totalPages = Math.max(1, num(invoicesQuery.data?.totalPages ?? 1));

  return (
    <div className="page">
      <header className="page__header">
        <div>
          <h1>{t('invoices.title')}</h1>
          <p className="muted">{t('invoices.subtitle')}</p>
        </div>
      </header>

      <section className="panel">
        <form className="filters filters--wrap" onSubmit={applyFilters}>
          <input
            type="search"
            value={draft.search}
            onChange={(e) => setDraft({ ...draft, search: e.target.value })}
            placeholder={t('invoices.searchPlaceholder')}
            aria-label={t('common.search')}
          />
          <select
            value={draft.source}
            onChange={(e) => setDraft({ ...draft, source: e.target.value })}
            aria-label={t('invoices.source')}
          >
            <option value="">{t('invoices.allSources')}</option>
            <option value="online">{t('invoices.sourceOnline')}</option>
            <option value="offline">{t('invoices.sourceOffline')}</option>
          </select>
          <label className="checkbox-inline">
            <input
              type="checkbox"
              checked={draft.flaggedOnly}
              onChange={(e) => setDraft({ ...draft, flaggedOnly: e.target.checked })}
            />
            <span>{t('invoices.flaggedOnly')}</span>
          </label>
          <label className="field field--inline">
            <span>{t('invoices.fromDate')}</span>
            <input type="date" value={draft.fromDate} onChange={(e) => setDraft({ ...draft, fromDate: e.target.value })} />
          </label>
          <label className="field field--inline">
            <span>{t('invoices.toDate')}</span>
            <input type="date" value={draft.toDate} onChange={(e) => setDraft({ ...draft, toDate: e.target.value })} />
          </label>
          <div className="filters__actions">
            <button type="submit" className="btn btn--primary btn--small">{t('invoices.applyFilters')}</button>
            <button type="button" className="btn btn--ghost btn--small" onClick={clearFilters}>{t('invoices.clearFilters')}</button>
          </div>
        </form>

        {invoicesQuery.isLoading ? (
          <div className="loading">{t('common.loading')}</div>
        ) : invoicesQuery.error ? (
          <div className="alert alert--error">{errorText(invoicesQuery.error, t)}</div>
        ) : invoices.length === 0 ? (
          <p className="muted">{t('invoices.noInvoices')}</p>
        ) : (
          <>
            <div className="table-wrap">
              <table className="table">
                <thead>
                  <tr>
                    <th>{t('invoices.number')}</th>
                    <th>{t('invoices.bsDate')}</th>
                    <th>{t('common.date')}</th>
                    <th>{t('invoices.source')}</th>
                    <th>{t('invoices.status')}</th>
                    <th className="num">{t('invoices.total')}</th>
                    <th className="num">{t('invoices.paid')}</th>
                    <th>{t('invoices.flags')}</th>
                    <th>{t('common.actions')}</th>
                  </tr>
                </thead>
                <tbody>
                  {invoices.map((invoice) => (
                    <tr key={invoice.id}>
                      <td>
                        <Link to={`/invoices/${invoice.id}`} className="link mono">{invoice.documentNumber}</Link>
                      </td>
                      <td>{invoice.bsDate}</td>
                      <td>{formatDateTime(invoice.occurredAtUtc, locale)}</td>
                      <td>
                        <span className={`pill ${invoice.source === 'offline' ? 'pill--warning' : 'pill--info'}`}>
                          {invoice.source === 'offline' ? t('invoices.sourceOffline') : t('invoices.sourceOnline')}
                        </span>
                      </td>
                      <td>
                        <span className={`pill ${invoice.status === 'posted' ? 'pill--success' : 'pill--muted'}`}>
                          {statusLabel(invoice.status)}
                        </span>
                      </td>
                      <td className="num">{formatMoney(invoice.totalAmount, locale)}</td>
                      <td className="num">{formatMoney(invoice.paidAmount, locale)}</td>
                      <td>
                        {invoice.flaggedForReview && invoice.reviewReasons.length > 0 ? (
                          <div className="flag-list">
                            {invoice.reviewReasons.map((reason) => (
                              <span key={reason} className="pill pill--danger">
                                {t(`reviewReasons.${reason}`, { defaultValue: reason })}
                              </span>
                            ))}
                          </div>
                        ) : (
                          <span className="muted">-</span>
                        )}
                      </td>
                      <td>
                        <div className="row-actions">
                          <Link to={`/invoices/${invoice.id}`} className="btn btn--small btn--secondary">
                            {t('invoices.view')}
                          </Link>
                          <Link to={`/invoices/${invoice.id}/receipt`} className="btn btn--small btn--ghost">
                            {t('invoices.viewReceipt')}
                          </Link>
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div className="pagination">
              <span className="muted small">
                {t('common.pageSummary', {
                  page: page,
                  pages: Math.max(1, totalPages),
                  total: invoicesQuery.data?.totalCount ?? invoices.length
                })}
              </span>
              <div className="pagination__buttons">
                <button
                  type="button"
                  className="btn btn--small btn--secondary"
                  disabled={page <= 1}
                  onClick={() => setPage((p) => Math.max(1, p - 1))}
                >
                  {t('common.previousPage')}
                </button>
                <button
                  type="button"
                  className="btn btn--small btn--secondary"
                  disabled={page >= Math.max(1, totalPages)}
                  onClick={() => setPage((p) => p + 1)}
                >
                  {t('common.nextPage')}
                </button>
              </div>
            </div>
          </>
        )}
      </section>
    </div>
  );
}
