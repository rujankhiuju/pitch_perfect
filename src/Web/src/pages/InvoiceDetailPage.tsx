import { useEffect, useMemo, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router-dom';
import { api, unwrap } from '../api/client';
import type { CreditNoteLineInput, PostCreditNoteInput } from '../api/types';
import { useAuth } from '../auth/AuthContext';
import { Modal } from '../components/Modal';
import { ReauthModal } from '../components/ReauthModal';
import { useToast } from '../components/Toast';
import { errorText } from '../i18n/errorText';
import { formatDateTime, formatMoney, formatQty, num } from '../lib/format';

interface CreditSelection {
  include: boolean;
  qty: string;
}

function newKey(): string {
  return typeof crypto !== 'undefined' && 'randomUUID' in crypto ? crypto.randomUUID() : `${Date.now()}-${Math.random()}`;
}

export function InvoiceDetailPage() {
  const { t, i18n } = useTranslation();
  const locale = i18n.language;
  const { id = '' } = useParams();
  const queryClient = useQueryClient();
  const { showToast } = useToast();
  const { hasPermission } = useAuth();
  const canVoid = hasPermission('sales.void');

  const [voidOpen, setVoidOpen] = useState(false);
  const [voidReason, setVoidReason] = useState('');
  const [voidError, setVoidError] = useState<string | null>(null);
  const [creditOpen, setCreditOpen] = useState(false);
  const [creditReason, setCreditReason] = useState('');
  const [creditRestock, setCreditRestock] = useState(true);
  const [creditError, setCreditError] = useState<string | null>(null);
  const [selections, setSelections] = useState<Record<string, CreditSelection>>({});
  const [reauthAction, setReauthAction] = useState<'void' | 'credit' | null>(null);
  const [pendingVoid, setPendingVoid] = useState<{ reason: string } | null>(null);
  const [pendingCredit, setPendingCredit] = useState<PostCreditNoteInput | null>(null);

  const invoiceQuery = useQuery({
    queryKey: ['invoice', id],
    enabled: id.length > 0,
    queryFn: async () => unwrap(await api.GET('/api/v1/invoices/{id}', { params: { path: { id } } }))
  });

  const customersQuery = useQuery({
    queryKey: ['customers'],
    enabled: id.length > 0,
    queryFn: async () => unwrap(await api.GET('/api/v1/customers'))
  });

  const detail = invoiceQuery.data;

  useEffect(() => {
    if (!detail) return;
    const next: Record<string, CreditSelection> = {};
    for (const line of detail.lines) next[line.id] = { include: true, qty: formatQty(line.quantity) };
    setSelections(next);
  }, [detail?.id]);

  const customerName = useMemo(() => {
    if (!detail?.customerId) return t('pos.walkIn');
    return customersQuery.data?.find((c) => c.id === detail.customerId)?.name ?? detail.customerId.slice(0, 8);
  }, [detail?.customerId, customersQuery.data, t]);

  const invalidate = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['invoice', id] }),
      queryClient.invalidateQueries({ queryKey: ['invoices'] }),
      queryClient.invalidateQueries({ queryKey: ['reports'] }),
      queryClient.invalidateQueries({ queryKey: ['stock-balances'] })
    ]);
  };

  const voidMutation = useMutation({
    mutationFn: async ({ reason, token }: { reason: string; token: string }) => {
      const result = await api.POST('/api/v1/invoices/{id}/void', {
        params: { path: { id } },
        body: { reason, idempotencyKey: newKey() },
        headers: { 'X-Reauth-Token': token }
      });
      return unwrap(result);
    },
    onSuccess: async () => {
      setPendingVoid(null);
      setReauthAction(null);
      setVoidOpen(false);
      setVoidReason('');
      setVoidError(null);
      showToast(t('invoices.voided'), 'success');
      await invalidate();
    },
    onError: (error) => {
      setPendingVoid(null);
      setReauthAction(null);
      setVoidError(errorText(error, t));
      setVoidOpen(true);
    }
  });

  const creditMutation = useMutation({
    mutationFn: async ({ body, token }: { body: PostCreditNoteInput; token: string }) => {
      const result = await api.POST('/api/v1/credit-notes', {
        body,
        headers: { 'X-Reauth-Token': token }
      });
      return unwrap(result);
    },
    onSuccess: async (result) => {
      setPendingCredit(null);
      setReauthAction(null);
      setCreditOpen(false);
      setCreditReason('');
      setCreditError(null);
      showToast(t('invoices.creditNotePosted', { number: result.documentNumber }), 'success');
      await invalidate();
    },
    onError: (error) => {
      setPendingCredit(null);
      setReauthAction(null);
      setCreditError(errorText(error, t));
      setCreditOpen(true);
    }
  });

  if (invoiceQuery.isLoading) {
    return <div className="page"><div className="loading">{t('common.loading')}</div></div>;
  }

  if (invoiceQuery.error || !detail) {
    return (
      <div className="page">
        <div className="alert alert--error">{invoiceQuery.error ? errorText(invoiceQuery.error, t) : t('invoices.loadError')}</div>
        <div className="page__actions">
          <Link to="/invoices" className="btn btn--secondary">{t('invoices.backToList')}</Link>
        </div>
      </div>
    );
  }

  const openCreditModal = () => {
    const next: Record<string, CreditSelection> = {};
    for (const line of detail.lines) next[line.id] = { include: true, qty: formatQty(line.quantity) };
    setSelections(next);
    setCreditReason('');
    setCreditRestock(true);
    setCreditError(null);
    setCreditOpen(true);
  };

  const submitVoid = (event: FormEvent) => {
    event.preventDefault();
    if (!voidReason.trim()) {
      setVoidError(t('common.required'));
      return;
    }
    setVoidError(null);
    setPendingVoid({ reason: voidReason.trim() });
    setVoidOpen(false);
    setReauthAction('void');
  };

  const submitCredit = (event: FormEvent) => {
    event.preventDefault();
    if (!creditReason.trim()) {
      setCreditError(t('common.required'));
      return;
    }
    const lines: CreditNoteLineInput[] = [];
    for (const original of detail.lines) {
      const selection = selections[original.id];
      if (!selection?.include) continue;
      const quantity = Number(selection.qty);
      if (!Number.isFinite(quantity) || quantity <= 0) {
        setCreditError(t('pos.invalidQuantity'));
        return;
      }
      lines.push({
        originalInvoiceLineId: original.id,
        productId: original.productId ?? null,
        description: original.description,
        quantity,
        unitPrice: num(original.unitPrice),
        discountAmount: num(original.discountAmount),
        vatRate: num(original.vatRate)
      });
    }
    if (lines.length === 0) {
      setCreditError(t('invoices.selectLine'));
      return;
    }
    setCreditError(null);
    setPendingCredit({
      invoiceId: detail.id,
      occurredAtUtc: null,
      lines,
      reason: creditReason.trim(),
      idempotencyKey: newKey(),
      restock: creditRestock
    });
    setCreditOpen(false);
    setReauthAction('credit');
  };

  const allSelected = detail.lines.length > 0 && detail.lines.every((line) => selections[line.id]?.include);
  const toggleAll = (checked: boolean) => {
    setSelections((current) => {
      const next: Record<string, CreditSelection> = { ...current };
      for (const line of detail.lines) {
        const existing = next[line.id] ?? { include: checked, qty: formatQty(line.quantity) };
        next[line.id] = { ...existing, include: checked };
      }
      return next;
    });
  };

  const statusLabel = detail.status === 'posted' ? t('invoices.statusPosted') : detail.status === 'voided' ? t('invoices.statusVoided') : detail.status;

  return (
    <div className="page">
      <header className="page__header">
        <div>
          <Link to="/invoices" className="btn btn--small btn--ghost page__back">← {t('invoices.backToList')}</Link>
          <h1>{t('invoices.detailTitle', { number: detail.documentNumber })}</h1>
          <p className="muted">
            {t('receipt.fiscalYear')}: {detail.fiscalYear} · {t('invoices.bsDate')}: {detail.bsDate} ·{' '}
            {formatDateTime(detail.occurredAtUtc, locale)}
          </p>
        </div>
        <div className="page__actions">
          <Link to={`/invoices/${detail.id}/receipt`} className="btn btn--secondary">{t('invoices.viewReceipt')}</Link>
          {canVoid ? (
            <>
              <button
                type="button"
                className="btn btn--secondary"
                onClick={() => {
                  setVoidError(null);
                  setVoidReason('');
                  setVoidOpen(true);
                }}
              >
                {t('invoices.voidInvoice')}
              </button>
              <button type="button" className="btn btn--primary" onClick={openCreditModal}>
                {t('invoices.issueCreditNote')}
              </button>
            </>
          ) : null}
        </div>
      </header>

      {detail.flaggedForReview && detail.reviewReasons.length > 0 ? (
        <div className="alert alert--warning">
          <strong>{t('invoices.reviewReasons')}:</strong>
          <div className="flag-list">
            {detail.reviewReasons.map((reason) => (
              <span key={reason} className="pill pill--danger">
                {t(`reviewReasons.${reason}`, { defaultValue: reason })}
              </span>
            ))}
          </div>
        </div>
      ) : null}

      <div className="detail-grid">
        <section className="panel">
          <div className="panel__header"><h2>{t('common.details')}</h2></div>
          <dl className="kv-grid">
            <div><dt>{t('invoices.status')}</dt><dd><span className="pill pill--success">{statusLabel}</span></dd></div>
            <div>
              <dt>{t('invoices.source')}</dt>
              <dd>
                <span className={`pill ${detail.source === 'offline' ? 'pill--warning' : 'pill--info'}`}>
                  {detail.source === 'offline' ? t('invoices.sourceOffline') : t('invoices.sourceOnline')}
                </span>
              </dd>
            </div>
            <div><dt>{t('invoices.customer')}</dt><dd>{customerName}</dd></div>
            <div><dt>{t('common.date')} ({t('receipt.adDate')})</dt><dd>{formatDateTime(detail.occurredAtUtc, locale)}</dd></div>
            <div><dt>{t('receipt.bsDate')}</dt><dd>{detail.bsDate}</dd></div>
            <div><dt>{t('pos.inclusive')}/{t('pos.exclusive')}</dt><dd>{detail.pricesVatInclusive ? t('pos.inclusive') : t('pos.exclusive')}</dd></div>
            <div><dt>{t('receipt.fiscalYear')}</dt><dd>{detail.fiscalYear}</dd></div>
            <div><dt>{t('receipt.invoiceNo')}</dt><dd className="mono">{detail.documentNumber}</dd></div>
          </dl>
          {detail.notes ? (
            <div className="detail-notes">
              <div className="muted small">{t('invoices.notes')}</div>
              <p>{detail.notes}</p>
            </div>
          ) : null}
        </section>

        <section className="panel">
          <div className="panel__header"><h2>{t('invoices.hashes')}</h2></div>
          <div className="hash-block">
            <div className="muted small">{t('invoices.prevHash')}</div>
            <code className="hash-code">{detail.prevHash || '—'}</code>
          </div>
          <div className="hash-block">
            <div className="muted small">{t('invoices.invoiceHash')}</div>
            <code className="hash-code">{detail.invoiceHash}</code>
          </div>
        </section>
      </div>

      <section className="panel">
        <div className="panel__header"><h2>{t('invoices.lines')}</h2></div>
        <div className="table-wrap">
          <table className="table">
            <thead>
              <tr>
                <th>#</th>
                <th>{t('invoices.description')}</th>
                <th className="num">{t('common.quantity')}</th>
                <th className="num">{t('invoices.unitPrice')}</th>
                <th className="num">{t('invoices.discount')}</th>
                <th className="num">{t('invoices.vatRate')}</th>
                <th className="num">{t('pos.taxable')}</th>
                <th className="num">{t('pos.vat')}</th>
                <th className="num">{t('pos.lineTotal')}</th>
              </tr>
            </thead>
            <tbody>
              {detail.lines.map((line) => (
                <tr key={line.id}>
                  <td>{line.lineNumber}</td>
                  <td>
                    <div>{line.description}</div>
                    {line.sku || line.unitName ? (
                      <div className="muted small">{[line.sku, line.unitName].filter(Boolean).join(' · ')}</div>
                    ) : null}
                  </td>
                  <td className="num">{formatQty(line.quantity)}</td>
                  <td className="num">{formatMoney(line.unitPrice, locale)}</td>
                  <td className="num">{formatMoney(line.discountAmount, locale)}</td>
                  <td className="num">{num(line.vatRate)}%</td>
                  <td className="num">{formatMoney(line.taxableAmount, locale)}</td>
                  <td className="num">{formatMoney(line.vatAmount, locale)}</td>
                  <td className="num strong">{formatMoney(line.lineTotal, locale)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <div className="totals-grid">
          <div className="totals-grid__spacer" />
          <div className="totals-card">
            <div className="receipt__row"><span>{t('pos.taxable')}</span><span>{formatMoney(detail.taxableAmount, locale)}</span></div>
            <div className="receipt__row"><span>{t('pos.vat')}</span><span>{formatMoney(detail.vatAmount, locale)}</span></div>
            <div className="receipt__row receipt__row--strong"><span>{t('common.total')}</span><span>{formatMoney(detail.totalAmount, locale)}</span></div>
            <div className="receipt__row"><span>{t('invoices.paid')}</span><span>{formatMoney(detail.paidAmount, locale)}</span></div>
            <div className="receipt__row"><span>{t('invoices.change')}</span><span>{formatMoney(detail.changeDue, locale)}</span></div>
          </div>
        </div>
      </section>

      <div className="detail-grid">
        <section className="panel">
          <div className="panel__header"><h2>{t('invoices.payments')}</h2></div>
          {detail.payments.length === 0 ? (
            <p className="muted">{t('common.noData')}</p>
          ) : (
            <div className="table-wrap">
              <table className="table">
                <thead>
                  <tr>
                    <th>{t('invoices.paymentMethod')}</th>
                    <th>{t('invoices.paymentReference')}</th>
                    <th className="num">{t('invoices.paymentAmount')}</th>
                  </tr>
                </thead>
                <tbody>
                  {detail.payments.map((payment) => (
                    <tr key={payment.sequence}>
                      <td>{payment.method}</td>
                      <td>{payment.reference || '-'}</td>
                      <td className="num">{formatMoney(payment.amount, locale)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>

        <section className="panel">
          <div className="panel__header"><h2>{t('invoices.creditNotes')}</h2></div>
          {detail.creditNotes.length === 0 ? (
            <p className="muted">{t('common.noData')}</p>
          ) : (
            <div className="table-wrap">
              <table className="table">
                <thead>
                  <tr>
                    <th>{t('invoices.number')}</th>
                    <th>{t('common.date')}</th>
                    <th>{t('invoices.notes')}</th>
                    <th>{t('invoices.restock')}</th>
                    <th className="num">{t('common.total')}</th>
                  </tr>
                </thead>
                <tbody>
                  {detail.creditNotes.map((note) => (
                    <tr key={note.id}>
                      <td className="mono">{note.documentNumber}</td>
                      <td>{formatDateTime(note.postedAtUtc, locale)}</td>
                      <td>{note.reason}</td>
                      <td>{note.restock ? t('common.yes') : t('common.no')}</td>
                      <td className="num">{formatMoney(note.totalAmount, locale)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>
      </div>

      <Modal
        open={voidOpen}
        title={t('invoices.voidTitle', { number: detail.documentNumber })}
        onClose={() => setVoidOpen(false)}
        size="sm"
      >
        <form onSubmit={submitVoid} className="form-stack">
          <label className="field">
            <span>{t('invoices.voidReason')} *</span>
            <textarea
              value={voidReason}
              onChange={(e) => setVoidReason(e.target.value)}
              maxLength={300}
              rows={3}
              autoFocus
              required
            />
          </label>
          {voidError ? <div className="alert alert--error" role="alert">{voidError}</div> : null}
          <div className="form-actions">
            <button type="button" className="btn btn--ghost" onClick={() => setVoidOpen(false)}>{t('common.cancel')}</button>
            <button type="submit" className="btn btn--danger">{t('invoices.voidConfirm')}</button>
          </div>
        </form>
      </Modal>

      <Modal
        open={creditOpen}
        title={t('invoices.creditNoteTitle', { number: detail.documentNumber })}
        onClose={() => setCreditOpen(false)}
        size="lg"
      >
        <form onSubmit={submitCredit} className="form-stack">
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th>
                    <label className="checkbox-inline">
                      <input
                        type="checkbox"
                        checked={allSelected}
                        onChange={(e) => toggleAll(e.target.checked)}
                        aria-label={t('invoices.selectAll')}
                      />
                      <span>{t('invoices.selectLine')}</span>
                    </label>
                  </th>
                  <th>{t('invoices.description')}</th>
                  <th className="num">{t('common.quantity')}</th>
                  <th className="num">{t('invoices.creditQty')}</th>
                  <th className="num">{t('invoices.unitPrice')}</th>
                </tr>
              </thead>
              <tbody>
                {detail.lines.map((line) => {
                  const selection = selections[line.id] ?? { include: false, qty: formatQty(line.quantity) };
                  return (
                    <tr key={line.id}>
                      <td>
                        <input
                          type="checkbox"
                          checked={selection.include}
                          onChange={(e) =>
                            setSelections((current) => ({
                              ...current,
                              [line.id]: { ...selection, include: e.target.checked }
                            }))
                          }
                          aria-label={`${t('invoices.selectLine')} ${line.description}`}
                        />
                      </td>
                      <td>
                        <div>{line.description}</div>
                        {line.sku ? <div className="muted small">{line.sku}</div> : null}
                      </td>
                      <td className="num">{formatQty(line.quantity)}</td>
                      <td className="num">
                        <input
                          type="number"
                          min={0}
                          step="0.0001"
                          max={num(line.quantity)}
                          value={selection.qty}
                          disabled={!selection.include}
                          onChange={(e) =>
                            setSelections((current) => ({
                              ...current,
                              [line.id]: { ...selection, qty: e.target.value }
                            }))
                          }
                          className="input--narrow"
                          aria-label={`${t('invoices.creditQty')} ${line.description}`}
                        />
                      </td>
                      <td className="num">{formatMoney(line.unitPrice, locale)}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
          <label className="field">
            <span>{t('invoices.creditReason')} *</span>
            <textarea value={creditReason} onChange={(e) => setCreditReason(e.target.value)} maxLength={300} rows={2} required />
          </label>
          <label className="field field--checkbox">
            <input type="checkbox" checked={creditRestock} onChange={(e) => setCreditRestock(e.target.checked)} />
            <span>{t('invoices.restock')}</span>
          </label>
          {creditError ? <div className="alert alert--error" role="alert">{creditError}</div> : null}
          <div className="form-actions">
            <button type="button" className="btn btn--ghost" onClick={() => setCreditOpen(false)}>{t('common.cancel')}</button>
            <button type="submit" className="btn btn--primary">{t('invoices.issueCreditNote')}</button>
          </div>
        </form>
      </Modal>

      <ReauthModal
        open={reauthAction !== null}
        actionLabel={reauthAction === 'void' ? t('invoices.voidInvoice') : t('invoices.issueCreditNote')}
        onCancel={() => {
          setReauthAction(null);
          setPendingVoid(null);
          setPendingCredit(null);
        }}
        onAuthorized={(token) => {
          if (reauthAction === 'void' && pendingVoid) {
            voidMutation.mutate({ reason: pendingVoid.reason, token });
          } else if (reauthAction === 'credit' && pendingCredit) {
            creditMutation.mutate({ body: pendingCredit, token });
          }
        }}
      />
    </div>
  );
}
