import { useMemo, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useLiveQuery } from 'dexie-react-hooks';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router-dom';
import { api, unwrap } from '../api/client';
import type { OfflineSaleSyncItem, SyncFailedItemDto } from '../api/types';
import { useAuth } from '../auth/AuthContext';
import { getOrCreateDeviceId } from '../auth/tokenStore';
import { useToast } from '../components/Toast';
import { useOnlineStatus } from '../hooks/useOnlineStatus';
import { errorText } from '../i18n/errorText';
import { formatDateTime, formatMoney, num } from '../lib/format';
import { offlineDb, type LocalNumberBlock, type PendingSaleRow } from '../offline/db';
import {
  cancelExpiredBlocksOnServer,
  discardLocalSale,
  fullSync,
  markLocalSaleAccepted,
  pullChanges,
  pushPendingSales,
  retryLocalSale,
  type SyncSummary
} from '../offline/queue';

function localStatusKey(status: string): string {
  switch (status) {
    case 'pending': return 'sync.statusPending';
    case 'failed': return 'sync.statusFailed';
    case 'accepted': return 'sync.statusAccepted';
    case 'replayed': return 'sync.statusReplayed';
    default: return status;
  }
}

function localStatusClass(status: string): string {
  switch (status) {
    case 'pending': return 'pill--warning';
    case 'failed': return 'pill--danger';
    case 'accepted':
    case 'replayed': return 'pill--success';
    default: return 'pill--muted';
  }
}

function failureStatusKey(status: string): string {
  if (status === 'resolved' || status === 'accepted' || status === 'replayed') return 'sync.statusResolved';
  return 'sync.statusFailed';
}

export function SyncQueuePage() {
  const { t, i18n } = useTranslation();
  const locale = i18n.language;
  const online = useOnlineStatus();
  const queryClient = useQueryClient();
  const { showToast } = useToast();
  const { session, hasPermission } = useAuth();
  const branchId = session?.store.defaultBranchId ?? null;
  const series = session?.store.preferences.defaultInvoiceSeries ?? 'INV';
  const canManage = hasPermission('sync.manage');
  const deviceId = useMemo(() => getOrCreateDeviceId(), []);

  const [includeResolved, setIncludeResolved] = useState(false);
  const [failPage, setFailPage] = useState(1);
  const [busy, setBusy] = useState<string | null>(null);
  const [retryingId, setRetryingId] = useState<string | null>(null);
  const [lastResult, setLastResult] = useState<SyncSummary | null>(null);
  const [blockCount, setBlockCount] = useState(50);

  const localSales = useLiveQuery(
    () => offlineDb.pendingSales.orderBy('createdAt').reverse().toArray(),
    [],
    [] as PendingSaleRow[]
  );
  const blocks = useLiveQuery(
    () => offlineDb.numberBlocks.orderBy('createdAt').reverse().toArray(),
    [],
    [] as LocalNumberBlock[]
  );
  const lastPullAt = useLiveQuery(
    async () => (await offlineDb.meta.get('pull.lastSyncAt'))?.value ?? null,
    [],
    null as string | null
  );

  const failuresQuery = useQuery({
    queryKey: ['sync', 'failures', { failPage, includeResolved }],
    enabled: online,
    queryFn: async () =>
      unwrap(
        await api.GET('/api/v1/sync/failures', {
          params: { query: { page: failPage, pageSize: 10, includeResolved } }
        })
      )
  });

  const invalidateAfterSync = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['sync', 'failures'] }),
      queryClient.invalidateQueries({ queryKey: ['invoices'] }),
      queryClient.invalidateQueries({ queryKey: ['reports'] }),
      queryClient.invalidateQueries({ queryKey: ['stock-balances'] })
    ]);
  };

  const reserveBlock = async () => {
    if (!branchId) {
      showToast(t('errors.missing_business_identity'), 'error');
      return;
    }
    setBusy('reserve');
    try {
      const result = await api.POST('/api/v1/sync/number-blocks', {
        body: { branchId, series, count: blockCount, ttlHours: 24 }
      });
      const block = unwrap(result);
      await offlineDb.numberBlocks.put({
        blockId: block.blockId,
        branchId: block.branchId,
        series: block.series,
        fiscalYear: block.fiscalYear,
        numbers: block.numbers,
        nextIndex: 0,
        startSequence: num(block.startSequence),
        endSequence: num(block.endSequence),
        expiresAtUtc: block.expiresAtUtc,
        createdAt: new Date().toISOString()
      });
      showToast(
        t('sync.blockReserved', { count: block.numbers.length, series: block.series, fiscalYear: block.fiscalYear }),
        'success'
      );
      window.dispatchEvent(new Event('ims:local-queue-changed'));
    } catch (error) {
      showToast(errorText(error, t), 'error');
    } finally {
      setBusy(null);
    }
  };

  const cancelExpired = async () => {
    setBusy('cancel-expired');
    try {
      await cancelExpiredBlocksOnServer();
      showToast(t('sync.cancelExpiredDone'), 'success');
      window.dispatchEvent(new Event('ims:local-queue-changed'));
    } catch (error) {
      showToast(errorText(error, t), 'error');
    } finally {
      setBusy(null);
    }
  };

  const pullNow = async () => {
    setBusy('pull');
    try {
      const pulled = await pullChanges();
      setLastResult({
        ok: true,
        pushed: 0,
        accepted: 0,
        replayed: 0,
        failed: 0,
        products: pulled.products,
        categories: pulled.categories,
        warehouses: pulled.warehouses
      });
      showToast(
        t('sync.pullDone', { products: pulled.products, categories: pulled.categories, warehouses: pulled.warehouses }),
        'success'
      );
      window.dispatchEvent(new CustomEvent('ims:sync-complete', { detail: pulled }));
    } catch (error) {
      showToast(errorText(error, t), 'error');
    } finally {
      setBusy(null);
    }
  };

  const pushPending = async () => {
    setBusy('push');
    try {
      const pushed = await pushPendingSales(deviceId);
      setLastResult({ ...pushed, products: 0, categories: 0, warehouses: 0 });
      if (pushed.ok) {
        showToast(
          t('sync.pushDone', { accepted: pushed.accepted, replayed: pushed.replayed, failed: pushed.failed }),
          pushed.failed > 0 ? 'info' : 'success'
        );
      } else {
        showToast(pushed.error ?? t('errors.network_error'), 'error');
      }
      await invalidateAfterSync();
      window.dispatchEvent(new CustomEvent('ims:sync-complete', { detail: pushed }));
    } catch (error) {
      showToast(errorText(error, t), 'error');
    } finally {
      setBusy(null);
    }
  };

  const runFullSync = async () => {
    setBusy('full');
    try {
      const result = await fullSync(deviceId);
      setLastResult(result);
      if (result.ok) {
        showToast(
          t('sync.pushDone', { accepted: result.accepted, replayed: result.replayed, failed: result.failed }),
          result.failed > 0 ? 'info' : 'success'
        );
      } else if (result.error === 'offline') {
        showToast(t('sync.offlineNotice'), 'error');
      } else {
        showToast(result.error ?? t('errors.network_error'), 'error');
      }
      await invalidateAfterSync();
      window.dispatchEvent(new CustomEvent('ims:sync-complete', { detail: result }));
    } catch (error) {
      showToast(errorText(error, t), 'error');
    } finally {
      setBusy(null);
    }
  };

  const retryServerFailure = async (item: SyncFailedItemDto) => {
    setRetryingId(item.id);
    try {
      let payload: OfflineSaleSyncItem;
      try {
        payload = JSON.parse(item.payloadJson) as OfflineSaleSyncItem;
      } catch {
        showToast(t('errors.internal_error'), 'error');
        return;
      }
      if (!payload || !payload.invoice) {
        showToast(t('errors.validation_failed'), 'error');
        return;
      }
      const body: OfflineSaleSyncItem = {
        idempotencyKey: payload.idempotencyKey || item.idempotencyKey,
        invoice: payload.invoice
      };
      const result = await api.POST('/api/v1/sync/failures/{id}/retry', {
        params: { path: { id: item.id } },
        body
      });
      const outcome = unwrap(result);
      if (outcome.status === 'accepted' || outcome.status === 'replayed') {
        await markLocalSaleAccepted(item.idempotencyKey, outcome);
        showToast(t('sync.retryDone', { number: outcome.documentNumber ?? '' }), 'success');
      } else {
        showToast(outcome.errorMessage ?? t('errors.validation_failed'), 'error');
      }
      await invalidateAfterSync();
      window.dispatchEvent(new Event('ims:local-queue-changed'));
    } catch (error) {
      showToast(errorText(error, t), 'error');
    } finally {
      setRetryingId(null);
    }
  };

  const retryLocal = async (row: PendingSaleRow) => {
    if (!online) {
      showToast(t('sync.offlineNotice'), 'error');
      return;
    }
    setBusy(`retry:${row.idempotencyKey}`);
    try {
      const summary = await retryLocalSale(row.idempotencyKey, deviceId);
      if (!summary.ok) {
        showToast(summary.error ?? t('errors.network_error'), 'error');
      } else {
        showToast(
          t('sync.pushDone', { accepted: summary.accepted, replayed: summary.replayed, failed: summary.failed }),
          summary.failed > 0 ? 'info' : 'success'
        );
      }
      await invalidateAfterSync();
      window.dispatchEvent(new Event('ims:local-queue-changed'));
    } catch (error) {
      showToast(errorText(error, t), 'error');
    } finally {
      setBusy(null);
    }
  };

  const discardLocal = async (row: PendingSaleRow) => {
    if (!window.confirm(t('sync.discardConfirm'))) return;
    try {
      await discardLocalSale(row.idempotencyKey);
      showToast(t('sync.discarded'), 'success');
      window.dispatchEvent(new Event('ims:local-queue-changed'));
    } catch (error) {
      showToast(errorText(error, t), 'error');
    }
  };

  const failures = failuresQuery.data?.items ?? [];
  const failureTotalPages = Math.max(1, num(failuresQuery.data?.totalPages ?? 1));

  return (
    <div className="page">
      <header className="page__header">
        <div>
          <h1>{t('sync.title')}</h1>
          <p className="muted">{t('sync.subtitle')}</p>
        </div>
        <div className="page__actions">
          <button type="button" className="btn btn--primary" onClick={() => void runFullSync()} disabled={busy !== null || !online}>
            {busy === 'full' ? t('sync.syncing') : t('sync.fullSync')}
          </button>
        </div>
      </header>

      {!online ? <div className="alert alert--warning">{t('sync.offlineNotice')}</div> : null}

      <section className="panel">
        <div className="sync-meta">
          <span className={`badge ${online ? 'badge--online' : 'badge--offline'}`}>
            <span className="badge__dot" />
            {online ? t('sync.connectionOnline') : t('sync.connectionOffline')}
          </span>
          <span className="muted small">
            {t('sync.deviceId')}: <code className="mono">{deviceId}</code>
          </span>
          <span className="muted small">
            {t('sync.lastPull')}: {lastPullAt ? formatDateTime(lastPullAt, locale) : t('sync.never')}
          </span>
        </div>
        <div className="toolbar">
          <button type="button" className="btn btn--secondary" onClick={() => void pullNow()} disabled={busy !== null || !online || !canManage}>
            {busy === 'pull' ? t('sync.syncing') : t('sync.pullNow')}
          </button>
          <button type="button" className="btn btn--secondary" onClick={() => void pushPending()} disabled={busy !== null || !online || !canManage}>
            {busy === 'push' ? t('sync.syncing') : t('sync.pushPending')}
          </button>
          <button type="button" className="btn btn--ghost" onClick={() => void cancelExpired()} disabled={busy !== null || !online || !canManage}>
            {t('sync.cancelExpired')}
          </button>
        </div>

        {lastResult ? (
          <div className={`alert ${lastResult.ok ? 'alert--info' : 'alert--warning'}`}>
            <strong>{t('sync.lastSyncResult')}:</strong>{' '}
            <span>
              {t('sync.syncSummary', {
                accepted: lastResult.accepted,
                replayed: lastResult.replayed,
                failed: lastResult.failed
              })}
            </span>{' '}
            <span>
              {t('sync.pulledSummary', {
                products: lastResult.products,
                categories: lastResult.categories,
                warehouses: lastResult.warehouses
              })}
            </span>
            {lastResult.error ? <div className="small">{lastResult.error}</div> : null}
          </div>
        ) : null}
      </section>

      <section className="panel">
        <div className="panel__header panel__header--spread">
          <h2>{t('sync.numberBlocks')}</h2>
          <form
            className="inline-form"
            onSubmit={(e) => {
              e.preventDefault();
              void reserveBlock();
            }}
          >
            <label className="field field--inline field--compact">
              <span>{t('sync.reserveCount')}</span>
              <input
                type="number"
                min={1}
                max={1000}
                value={blockCount}
                onChange={(e) => setBlockCount(Math.min(1000, Math.max(1, Number(e.target.value) || 1)))}
                className="input--narrow"
              />
            </label>
            <button type="submit" className="btn btn--primary btn--small" disabled={busy !== null || !online}>
              {busy === 'reserve' ? t('sync.reserving') : t('sync.reserveBlock')}
            </button>
          </form>
        </div>
        {blocks.length === 0 ? (
          <p className="muted">{t('sync.noBlocks')}</p>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th>{t('sync.blockSeries')}</th>
                  <th>{t('sync.blockNumbers')}</th>
                  <th>{t('sync.blockRemaining')}</th>
                  <th>{t('sync.blockExpires')}</th>
                  <th>{t('sync.status')}</th>
                </tr>
              </thead>
              <tbody>
                {blocks.map((block) => {
                  const remaining = Math.max(0, block.numbers.length - block.nextIndex);
                  const expired = new Date(block.expiresAtUtc).getTime() <= Date.now();
                  return (
                    <tr key={block.blockId}>
                      <td>
                        <span className="mono">{block.series}</span>
                        <div className="muted small">{block.fiscalYear}</div>
                      </td>
                      <td className="mono">{t('sync.blockRange', { start: block.startSequence, end: block.endSequence })}</td>
                      <td>
                        {t('sync.blockRemaining', { remaining, total: block.numbers.length })}
                        {remaining === 0 ? <span className="muted small"> · {t('sync.blockUsed')}</span> : null}
                      </td>
                      <td>{formatDateTime(block.expiresAtUtc, locale)}</td>
                      <td>
                        <span className={`pill ${expired || remaining === 0 ? 'pill--muted' : 'pill--success'}`}>
                          {expired ? t('sync.blockExpired') : remaining === 0 ? t('sync.blockUsed') : t('sync.blockActive')}
                        </span>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section className="panel">
        <div className="panel__header">
          <h2>{t('sync.localQueue')}</h2>
        </div>
        <p className="muted small">{t('sync.localQueueHint')}</p>
        {localSales.length === 0 ? (
          <p className="muted">{t('sync.noLocalSales')}</p>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th>{t('sync.number')}</th>
                  <th>{t('sync.createdAt')}</th>
                  <th className="num">{t('sync.total')}</th>
                  <th>{t('sync.status')}</th>
                  <th>{t('sync.attempts')}</th>
                  <th>{t('sync.errorMessage')}</th>
                  <th>{t('common.actions')}</th>
                </tr>
              </thead>
              <tbody>
                {localSales.map((row) => (
                  <tr key={row.idempotencyKey}>
                    <td className="mono">{row.documentNumber}</td>
                    <td>{formatDateTime(row.createdAt, locale)}</td>
                    <td className="num">{formatMoney(row.totalAmount, locale)}</td>
                    <td>
                      <span className={`pill ${localStatusClass(row.status)}`}>{t(localStatusKey(row.status))}</span>
                      {row.flaggedForReview && row.reviewReasons && row.reviewReasons.length > 0 ? (
                        <div className="flag-list">
                          {row.reviewReasons.map((reason) => (
                            <span key={reason} className="pill pill--danger">
                              {t(`reviewReasons.${reason}`, { defaultValue: reason })}
                            </span>
                          ))}
                        </div>
                      ) : null}
                    </td>
                    <td>{row.attempts}</td>
                    <td>
                      {row.errorCode ? <div className="mono small">{row.errorCode}</div> : null}
                      {row.errorMessage ? <div className="small">{row.errorMessage}</div> : null}
                    </td>
                    <td>
                      <div className="row-actions">
                        {row.serverInvoiceId ? (
                          <Link to={`/invoices/${row.serverInvoiceId}`} className="btn btn--small btn--secondary">
                            {t('sync.viewInvoice')}
                          </Link>
                        ) : null}
                        {row.status === 'failed' ? (
                          <>
                            <button
                              type="button"
                              className="btn btn--small btn--primary"
                              onClick={() => void retryLocal(row)}
                              disabled={!online || busy !== null}
                            >
                              {busy === `retry:${row.idempotencyKey}` ? t('sync.retrying') : t('sync.retryLocal')}
                            </button>
                            <button
                              type="button"
                              className="btn btn--small btn--danger-ghost"
                              onClick={() => void discardLocal(row)}
                              disabled={busy !== null}
                            >
                              {t('sync.discard')}
                            </button>
                          </>
                        ) : null}
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section className="panel">
        <div className="panel__header panel__header--spread">
          <div>
            <h2>{t('sync.serverFailures')}</h2>
            <p className="muted small">{t('sync.serverFailuresHint')}</p>
          </div>
          <label className="checkbox-inline">
            <input
              type="checkbox"
              checked={includeResolved}
              onChange={(e) => {
                setIncludeResolved(e.target.checked);
                setFailPage(1);
              }}
            />
            <span>{t('sync.includeResolved')}</span>
          </label>
        </div>
        {!online ? (
          <p className="muted">{t('sync.offlineNotice')}</p>
        ) : failuresQuery.isLoading ? (
          <div className="loading">{t('common.loading')}</div>
        ) : failuresQuery.error ? (
          <div className="alert alert--error">{errorText(failuresQuery.error, t)}</div>
        ) : failures.length === 0 ? (
          <p className="muted">{t('sync.noFailures')}</p>
        ) : (
          <>
            <div className="table-wrap">
              <table className="table">
                <thead>
                  <tr>
                    <th>{t('sync.createdAt')}</th>
                    <th>{t('sync.status')}</th>
                    <th>{t('sync.attempts')}</th>
                    <th>{t('sync.errorCode')}</th>
                    <th>{t('sync.errorMessage')}</th>
                    <th>{t('sync.payload')}</th>
                    <th>{t('common.actions')}</th>
                  </tr>
                </thead>
                <tbody>
                  {failures.map((item) => (
                    <tr key={item.id}>
                      <td>{formatDateTime(item.createdAt, locale)}</td>
                      <td>
                        <span className={`pill ${item.status === 'failed' ? 'pill--danger' : 'pill--success'}`}>
                          {t(failureStatusKey(item.status))}
                        </span>
                      </td>
                      <td>{item.attempts}</td>
                      <td className="mono small">{item.errorCode}</td>
                      <td>{item.errorMessage}</td>
                      <td>
                        <details>
                          <summary>{t('sync.payload')}</summary>
                          <pre className="payload-pre">{item.payloadJson}</pre>
                        </details>
                      </td>
                      <td>
                        {item.status === 'failed' ? (
                          <button
                            type="button"
                            className="btn btn--small btn--primary"
                            onClick={() => void retryServerFailure(item)}
                            disabled={retryingId !== null || !online}
                          >
                            {retryingId === item.id ? t('sync.retrying') : t('sync.retry')}
                          </button>
                        ) : (
                          <span className="muted small">{t('sync.statusResolved')}</span>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div className="pagination">
              <span className="muted small">
                {t('common.pageSummary', {
                  page: failPage,
                  pages: failureTotalPages,
                  total: failuresQuery.data?.totalCount ?? failures.length
                })}
              </span>
              <div className="pagination__buttons">
                <button
                  type="button"
                  className="btn btn--small btn--secondary"
                  disabled={failPage <= 1}
                  onClick={() => setFailPage((p) => Math.max(1, p - 1))}
                >
                  {t('common.previousPage')}
                </button>
                <button
                  type="button"
                  className="btn btn--small btn--secondary"
                  disabled={failPage >= failureTotalPages}
                  onClick={() => setFailPage((p) => p + 1)}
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
