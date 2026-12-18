import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useLiveQuery } from 'dexie-react-hooks';
import { useTranslation } from 'react-i18next';
import { api, unwrap } from '../api/client';
import type {
  CustomerDto,
  InvoiceLineInput,
  OfflineSaleSyncItem,
  PaymentInput,
  PostInvoiceInput,
  ProductDto,
  ReceiptDto
} from '../api/types';
import { useAuth } from '../auth/AuthContext';
import { getOrCreateDeviceId } from '../auth/tokenStore';
import { Modal } from '../components/Modal';
import { ReceiptDocument, type ReceiptLike } from '../components/ReceiptDocument';
import { ReauthModal } from '../components/ReauthModal';
import { useToast } from '../components/Toast';
import { useOnlineStatus } from '../hooks/useOnlineStatus';
import { errorText } from '../i18n/errorText';
import { formatMoney, num, round2, round4 } from '../lib/format';
import { calculateLineVat } from '../lib/vat';
import { offlineDb, type LocalProduct, type OfflineInvoicePayload } from '../offline/db';
import {
  consumeNextNumber,
  ensureActiveBlock,
  listBlocks,
  pushPendingSales,
  savePendingSale
} from '../offline/queue';

interface CartLine {
  key: string;
  productId: string | null;
  description: string;
  sku: string | null;
  unitName: string | null;
  quantity: number;
  unitPrice: number;
  discountAmount: number;
  vatRate: number;
  catalogPrice: number;
}

interface PaymentRow {
  id: string;
  method: string;
  amount: number;
  reference: string;
}

function toLocalProduct(p: ProductDto): LocalProduct {
  return {
    id: p.id,
    sku: p.sku,
    name: p.name,
    barcode: p.barcode ?? null,
    categoryId: p.categoryId ?? null,
    unitName: p.unitName,
    salePrice: num(p.salePrice),
    purchasePrice: num(p.purchasePrice),
    vatRate: num(p.vatRate),
    isActive: p.isActive,
    trackStock: p.trackStock,
    updatedAt: p.updatedAt
  };
}

function newKey(): string {
  return typeof crypto !== 'undefined' && 'randomUUID' in crypto ? crypto.randomUUID() : `${Date.now()}-${Math.random()}`;
}

export function PosPage() {
  const { t, i18n } = useTranslation();
  const locale = i18n.language;
  const online = useOnlineStatus();
  const { session, hasPermission } = useAuth();
  const queryClient = useQueryClient();
  const { showToast } = useToast();
  const store = session!.store;
  const branchId = store.defaultBranchId;
  const warehouseId = store.defaultWarehouseId;
  const series = store.preferences.defaultInvoiceSeries;
  const inclusive = store.preferences.pricesVatInclusive;
  const methods = store.preferences.enabledPaymentMethods.length > 0 ? store.preferences.enabledPaymentMethods : ['cash'];
  const deviceId = useMemo(() => getOrCreateDeviceId(), []);
  const canOverride = hasPermission('sales.price_override');

  const [search, setSearch] = useState('');
  const [barcode, setBarcode] = useState('');
  const [lines, setLines] = useState<CartLine[]>([]);
  const [customerId, setCustomerId] = useState('');
  const [notes, setNotes] = useState('');
  const [payments, setPayments] = useState<PaymentRow[]>(() => [{ id: 'p1', method: methods[0], amount: 0, reference: '' }]);
  const [submitting, setSubmitting] = useState(false);
  const [receiptView, setReceiptView] = useState<(ReceiptLike & { offlinePreview?: boolean }) | null>(null);
  const [pendingOnline, setPendingOnline] = useState<PostInvoiceInput | null>(null);
  const [reauthOpen, setReauthOpen] = useState(false);
  const [customerModalOpen, setCustomerModalOpen] = useState(false);
  const [customerForm, setCustomerForm] = useState({ name: '', phone: '', creditLimit: '0' });
  const [customerError, setCustomerError] = useState<string | null>(null);
  const [blockRemaining, setBlockRemaining] = useState<number>(0);
  const prevTotalRef = useRef(0);

  const productsQuery = useQuery({
    queryKey: ['pos-products', search],
    enabled: online,
    queryFn: async () => {
      const page = unwrap(
        await api.GET('/api/v1/products', {
          params: {
            query: { search: search.trim() || undefined, activeOnly: true, page: 1, pageSize: 200 }
          }
        })
      );
      const mapped = page.items.map(toLocalProduct);
      void offlineDb.products.bulkPut(mapped).catch(() => undefined);
      return mapped;
    }
  });

  const offlineProducts = useLiveQuery(
    () => offlineDb.products.filter((p) => p.isActive).toArray(),
    [],
    [] as LocalProduct[]
  );

  const customersQuery = useQuery({
    queryKey: ['customers'],
    enabled: online,
    queryFn: async () => unwrap(await api.GET('/api/v1/customers'))
  });

  const refreshBlocks = useCallback(async () => {
    if (!branchId) return;
    const blocks = await listBlocks(branchId, series);
    const remaining = blocks.filter((b) => !b.expired).reduce((sum, b) => sum + b.remaining, 0);
    setBlockRemaining(remaining);
  }, [branchId, series]);

  useEffect(() => {
    void refreshBlocks();
    const onChange = () => void refreshBlocks();
    window.addEventListener('ims:local-queue-changed', onChange);
    window.addEventListener('ims:sync-complete', onChange);
    return () => {
      window.removeEventListener('ims:local-queue-changed', onChange);
      window.removeEventListener('ims:sync-complete', onChange);
    };
  }, [refreshBlocks]);

  useEffect(() => {
    if (online && branchId && navigator.onLine) {
      void ensureActiveBlock(branchId, series).then(refreshBlocks);
    }
  }, [online, branchId, series, refreshBlocks]);

  // Keep payment method choices in sync with store settings.
  useEffect(() => {
    setPayments((rows) =>
      rows.map((row) => (methods.includes(row.method) ? row : { ...row, method: methods[0] }))
    );
  }, [methods.join('|')]);

  const products = useMemo(() => {
    const source = online && productsQuery.data ? productsQuery.data : offlineProducts;
    const term = search.trim().toLowerCase();
    if (!term) return source;
    return source.filter(
      (p) =>
        p.name.toLowerCase().includes(term) ||
        p.sku.toLowerCase().includes(term) ||
        (p.barcode ?? '').toLowerCase().includes(term)
    );
  }, [online, productsQuery.data, offlineProducts, search]);

  const lineResults = useMemo(
    () => lines.map((line) => ({ line, tax: calculateLineVat(line, inclusive) })),
    [lines, inclusive]
  );

  const totals = useMemo(() => {
    const taxable = round2(lineResults.reduce((sum, x) => sum + x.tax.taxableAmount, 0));
    const vat = round2(lineResults.reduce((sum, x) => sum + x.tax.vatAmount, 0));
    const total = round2(lineResults.reduce((sum, x) => sum + x.tax.lineTotal, 0));
    return { taxable, vat, total };
  }, [lineResults]);

  const paidTotal = round2(payments.reduce((sum, p) => sum + (Number.isFinite(p.amount) ? p.amount : 0), 0));
  const changeDue = round2(Math.max(0, paidTotal - totals.total));
  const remaining = round2(Math.max(0, totals.total - paidTotal));

  // Default single payment follows the cart total until the user edits amounts or splits payments.
  useEffect(() => {
    const previous = prevTotalRef.current;
    setPayments((rows) => {
      if (rows.length === 1 && Math.abs(rows[0].amount - previous) < 0.005) {
        return [{ ...rows[0], amount: totals.total }];
      }
      return rows;
    });
    prevTotalRef.current = totals.total;
  }, [totals.total]);

  const addProduct = (product: LocalProduct) => {
    setLines((current) => {
      const existing = current.find((line) => line.productId === product.id);
      if (existing) {
        return current.map((line) => (line.key === existing.key ? { ...line, quantity: round4(line.quantity + 1) } : line));
      }
      return [
        ...current,
        {
          key: newKey(),
          productId: product.id,
          description: product.name,
          sku: product.sku,
          unitName: product.unitName,
          quantity: 1,
          unitPrice: product.salePrice,
          discountAmount: 0,
          vatRate: product.vatRate,
          catalogPrice: product.salePrice
        }
      ];
    });
  };

  const addByCode = (event: FormEvent) => {
    event.preventDefault();
    const code = barcode.trim().toLowerCase();
    if (!code) return;
    const match = products.find((p) => (p.barcode ?? '').toLowerCase() === code || p.sku.toLowerCase() === code);
    if (!match) {
      showToast(t('pos.noProductsFound'), 'error');
      return;
    }
    addProduct(match);
    setBarcode('');
  };

  const updateLine = (key: string, patch: Partial<CartLine>) => {
    setLines((current) => current.map((line) => (line.key === key ? { ...line, ...patch } : line)));
  };

  const removeLine = (key: string) => setLines((current) => current.filter((line) => line.key !== key));

  const clearSale = () => {
    setLines([]);
    setCustomerId('');
    setNotes('');
    setPayments([{ id: newKey(), method: methods[0], amount: 0, reference: '' }]);
    prevTotalRef.current = 0;
  };

  const validateCart = (requireOnlineCustomer: boolean): string | null => {
    if (lines.length === 0) return t('pos.addAtLeastOneLine');
    for (const { line, tax } of lineResults) {
      if (!Number.isFinite(line.quantity) || line.quantity <= 0) return t('pos.invalidQuantity');
      if (!Number.isFinite(line.unitPrice) || line.unitPrice < 0) return t('pos.invalidPrice');
      if (!Number.isFinite(line.discountAmount) || line.discountAmount < 0 || line.discountAmount > tax.grossAmount + 0.0001) {
        return t('pos.discountTooLarge');
      }
    }
    if (paidTotal > totals.total + 0.005) return t('pos.paymentExceedsTotal');
    if (remaining > 0.005) {
      if (requireOnlineCustomer && !customerId) return t('pos.creditRequiresCustomer');
    } else if (totals.total > 0 && paidTotal < 0.005) {
      return t('pos.noPayment');
    }
    return null;
  };

  const buildInvoiceFields = () => {
    const invoiceLines: InvoiceLineInput[] = lineResults.map(({ line }) => ({
      productId: line.productId,
      description: line.description,
      quantity: round4(line.quantity),
      unitPrice: round2(line.unitPrice),
      discountAmount: round2(line.discountAmount),
      vatRate: round2(line.vatRate),
      unitName: line.unitName,
      sku: line.sku
    }));
    const invoicePayments: PaymentInput[] = payments
      .filter((p) => Number.isFinite(p.amount) && p.amount > 0)
      .map((p) => ({ method: p.method, amount: round2(p.amount), reference: p.reference.trim() || null }));
    const hasOverride = canOverride && lines.some((line) => Math.abs(round2(line.unitPrice) - round2(line.catalogPrice)) > 0.0001);
    const idempotencyKey = newKey();
    const payload: OfflineInvoicePayload = {
      branchId,
      series,
      documentNumber: null,
      occurredAtUtc: null,
      customerId: customerId || null,
      warehouseId,
      lines: invoiceLines.map((l) => ({
        productId: l.productId,
        description: l.description,
        quantity: Number(l.quantity),
        unitPrice: Number(l.unitPrice),
        discountAmount: Number(l.discountAmount),
        vatRate: Number(l.vatRate),
        unitName: l.unitName ?? null,
        sku: l.sku ?? null
      })),
      payments: invoicePayments.map((p) => ({ method: p.method, amount: Number(p.amount), reference: p.reference ?? null })),
      notes: notes.trim() || null,
      idempotencyKey,
      source: 'online',
      deviceId,
      allowOversell: false,
      preferInclusivePricing: inclusive,
      numberBlockId: null,
      priceOverrideAuthorized: false
    };
    return { payload: payload as PostInvoiceInput, hasOverride };
  };

  const buildReceiptLines = () =>
    lineResults.map(({ line, tax }) => ({
      description: line.description,
      sku: line.sku,
      unitName: line.unitName,
      quantity: line.quantity,
      unitPrice: line.unitPrice,
      discountAmount: line.discountAmount,
      vatRate: line.vatRate,
      lineTotal: tax.lineTotal
    }));

  const buildReceiptPayments = () =>
    payments
      .filter((p) => p.amount > 0)
      .map((p) => ({ method: p.method, amount: p.amount, reference: p.reference.trim() || null }));

  const invalidateAfterSale = async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['invoices'] }),
      queryClient.invalidateQueries({ queryKey: ['reports'] }),
      queryClient.invalidateQueries({ queryKey: ['stock-balances'] }),
      queryClient.invalidateQueries({ queryKey: ['products'] })
    ]);
  };

  const submitOnline = async (body: PostInvoiceInput, reauthToken?: string) => {
    setSubmitting(true);
    try {
      const result = await api.POST('/api/v1/invoices', {
        body,
        headers: reauthToken ? { 'X-Reauth-Token': reauthToken } : undefined
      });
      const posted = unwrap(result);
      setPendingOnline(null);
      setReauthOpen(false);

      let receipt: ReceiptDto | null = null;
      try {
        receipt = unwrap(await api.GET('/api/v1/invoices/{id}/receipt', { params: { path: { id: posted.invoiceId } } }));
      } catch {
        receipt = null;
      }
      if (receipt) {
        setReceiptView(receipt);
      } else {
        setReceiptView({
          documentNumber: posted.documentNumber,
          series: posted.series,
          fiscalYear: posted.fiscalYear,
          occurredAtUtc: posted.postedAtUtc,
          postedAtUtc: posted.postedAtUtc,
          bsDate: null,
          source: 'online',
          store: {
            orgId: store.identity.orgId,
            slug: store.identity.slug,
            displayName: store.identity.displayName,
            legalName: store.identity.legalName,
            pan: store.identity.pan,
            vatRegistered: store.identity.vatRegistered,
            vatNumber: store.identity.vatNumber,
            address: store.identity.address,
            phone: store.identity.phone,
            email: store.identity.email,
            invoiceHeaderNote: store.identity.invoiceHeaderNote,
            logoUrl: store.identity.logoUrl
          },
          receiptWidthMm: store.preferences.receiptWidthMm,
          pricesVatInclusive: inclusive,
          taxableAmount: posted.taxableAmount,
          vatAmount: posted.vatAmount,
          totalAmount: posted.totalAmount,
          paidAmount: posted.paidAmount,
          changeDue: Math.max(0, num(posted.paidAmount) - num(posted.totalAmount)),
          invoiceHash: posted.invoiceHash,
          identityIsSnapshot: true,
          lines: buildReceiptLines(),
          payments: buildReceiptPayments()
        });
      }
      if (posted.flaggedForReview) {
        const reasons = posted.reviewReasons.map((r) => t(`reviewReasons.${r}`, { defaultValue: r })).join(', ');
        showToast(t('pos.flagged', { reasons }), 'info');
      } else {
        showToast(t('pos.onlineSubmitted', { number: posted.documentNumber }), 'success');
      }
      clearSale();
      await invalidateAfterSale();
    } catch (err) {
      setPendingOnline(null);
      setReauthOpen(false);
      showToast(errorText(err, t), 'error');
    } finally {
      setSubmitting(false);
    }
  };

  const submitOffline = async () => {
    const problem = validateCart(false);
    if (problem) {
      showToast(problem, 'error');
      return;
    }
    if (!branchId) {
      showToast(t('errors.missing_business_identity'), 'error');
      return;
    }
    setSubmitting(true);
    try {
      let usable = await ensureActiveBlock(branchId, series);
      if (!usable) {
        showToast(t('pos.offlineNoBlock'), 'error');
        return;
      }
      const consumed = await consumeNextNumber(branchId, series);
      if (!consumed) {
        showToast(t('pos.offlineNoBlock'), 'error');
        return;
      }
      const occurredAtUtc = new Date().toISOString();
      const payload: OfflineInvoicePayload = {
        branchId,
        series,
        documentNumber: consumed.documentNumber,
        occurredAtUtc,
        customerId: customerId || null,
        warehouseId,
        lines: lineResults.map(({ line }) => ({
          productId: line.productId,
          description: line.description,
          quantity: round4(line.quantity),
          unitPrice: round2(line.unitPrice),
          discountAmount: round2(line.discountAmount),
          vatRate: round2(line.vatRate),
          unitName: line.unitName,
          sku: line.sku
        })),
        payments: payments
          .filter((p) => Number.isFinite(p.amount) && p.amount > 0)
          .map((p) => ({ method: p.method, amount: round2(p.amount), reference: p.reference.trim() || null })),
        notes: notes.trim() || null,
        idempotencyKey: newKey(),
        source: 'offline',
        deviceId,
        allowOversell: true,
        preferInclusivePricing: inclusive,
        numberBlockId: consumed.block.blockId,
        priceOverrideAuthorized: false
      };
      await savePendingSale(payload, consumed.documentNumber, branchId, deviceId, totals.total);
      setReceiptView({
        documentNumber: consumed.documentNumber,
        series,
        fiscalYear: consumed.fiscalYear,
        occurredAtUtc,
        postedAtUtc: null,
        bsDate: null,
        source: 'offline',
        store: {
          orgId: store.identity.orgId,
          slug: store.identity.slug,
          displayName: store.identity.displayName,
          legalName: store.identity.legalName,
          pan: store.identity.pan,
          vatRegistered: store.identity.vatRegistered,
          vatNumber: store.identity.vatNumber,
          address: store.identity.address,
          phone: store.identity.phone,
          email: store.identity.email,
          invoiceHeaderNote: store.identity.invoiceHeaderNote,
          logoUrl: store.identity.logoUrl
        },
        receiptWidthMm: store.preferences.receiptWidthMm,
        pricesVatInclusive: inclusive,
        taxableAmount: totals.taxable,
        vatAmount: totals.vat,
        totalAmount: totals.total,
        paidAmount: paidTotal,
        changeDue,
        invoiceHash: null,
        identityIsSnapshot: false,
        lines: buildReceiptLines(),
        payments: buildReceiptPayments(),
        pendingSync: true,
        offlinePreview: true
      });
      showToast(t('pos.offlineSaved', { number: consumed.documentNumber }), 'success');
      clearSale();
      await refreshBlocks();
      window.dispatchEvent(new Event('ims:local-queue-changed'));
      if (navigator.onLine) {
        const pending = await pushPendingSales(deviceId);
        window.dispatchEvent(new CustomEvent('ims:sync-complete', { detail: pending }));
        await invalidateAfterSale();
      }
    } catch (err) {
      showToast(errorText(err, t), 'error');
    } finally {
      setSubmitting(false);
    }
  };

  const handleCheckout = () => {
    if (online) {
      const problem = validateCart(true);
      if (problem) {
        showToast(problem, 'error');
        return;
      }
      const { payload, hasOverride } = buildInvoiceFields();
      if (hasOverride) {
        setPendingOnline(payload);
        setReauthOpen(true);
        return;
      }
      void submitOnline(payload);
    } else {
      void submitOffline();
    }
  };

  const saveCustomer = async (event: FormEvent) => {
    event.preventDefault();
    if (!customerForm.name.trim()) {
      setCustomerError(t('common.required'));
      return;
    }
    try {
      const created: CustomerDto = unwrap(
        await api.POST('/api/v1/customers', {
          body: {
            name: customerForm.name.trim(),
            phone: customerForm.phone.trim() || null,
            creditLimit: Number(customerForm.creditLimit || '0'),
            isActive: true
          }
        })
      );
      await queryClient.invalidateQueries({ queryKey: ['customers'] });
      setCustomerId(created.id);
      setCustomerModalOpen(false);
      setCustomerForm({ name: '', phone: '', creditLimit: '0' });
      setCustomerError(null);
      showToast(t('pos.customerSaved'), 'success');
    } catch (err) {
      setCustomerError(errorText(err, t));
    }
  };

  const addPaymentRow = () => {
    setPayments((rows) => [...rows, { id: newKey(), method: methods[0], amount: remaining > 0 ? remaining : 0, reference: '' }]);
  };

  return (
    <div className="page page--pos">
      <header className="page__header">
        <div>
          <h1>{t('pos.title')}</h1>
          <p className="muted">{t('pos.subtitle')}</p>
        </div>
        <div className="page__actions">
          <span className="pill pill--muted">{inclusive ? t('pos.inclusive') : t('pos.exclusive')}</span>
        </div>
      </header>

      {!online ? (
        <div className="alert alert--warning">
          <span>{t('pos.offlineBanner')}</span>
          <strong>{blockRemaining > 0 ? t('pos.offlineBlocksRemaining', { count: blockRemaining }) : t('pos.offlineNoBlock')}</strong>
        </div>
      ) : null}

      <div className="pos-layout">
        <section className="pos-products panel">
          <form className="pos-search" onSubmit={addByCode}>
            <input
              type="search"
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              placeholder={t('pos.searchPlaceholder')}
              aria-label={t('common.search')}
            />
            <input
              value={barcode}
              onChange={(e) => setBarcode(e.target.value)}
              placeholder={t('pos.searchBarcodePlaceholder')}
              aria-label={t('products.barcode')}
            />
          </form>

          {productsQuery.isLoading && online && offlineProducts.length === 0 ? (
            <div className="loading">{t('common.loading')}</div>
          ) : products.length === 0 ? (
            <p className="muted">{t('pos.noProductsFound')}</p>
          ) : (
            <div className="product-grid">
              {products.map((product) => (
                <button key={product.id} type="button" className="product-tile" onClick={() => addProduct(product)}>
                  <span className="product-tile__name">{product.name}</span>
                  <span className="product-tile__meta">{product.sku}{product.unitName ? ` · ${product.unitName}` : ''}</span>
                  <span className="product-tile__price">{formatMoney(product.salePrice, locale)}</span>
                  {product.vatRate > 0 ? <span className="product-tile__vat">VAT {product.vatRate}%</span> : null}
                </button>
              ))}
            </div>
          )}
        </section>

        <section className="pos-cart panel">
          <div className="panel__header panel__header--spread">
            <h2>{t('pos.cart')}</h2>
            {lines.length > 0 ? (
              <button type="button" className="btn btn--small btn--ghost" onClick={clearSale}>{t('pos.clearCart')}</button>
            ) : null}
          </div>

          {lines.length === 0 ? (
            <p className="muted pos-cart__empty">{t('pos.emptyCart')}</p>
          ) : (
            <div className="cart-lines">
              {lineResults.map(({ line, tax }) => {
                const override = canOverride && Math.abs(round2(line.unitPrice) - round2(line.catalogPrice)) > 0.0001;
                return (
                  <div className="cart-line" key={line.key}>
                    <div className="cart-line__head">
                      <div>
                        <strong>{line.description}</strong>
                        <div className="muted small">{line.sku}{line.unitName ? ` · ${line.unitName}` : ''}</div>
                      </div>
                      <button type="button" className="btn btn--small btn--danger-ghost" onClick={() => removeLine(line.key)} aria-label={t('pos.remove')}>
                        ×
                      </button>
                    </div>
                    <div className="cart-line__grid">
                      <label className="field field--compact">
                        <span>{t('pos.quantity')}</span>
                        <input
                          type="number"
                          min={0}
                          step="0.0001"
                          value={line.quantity}
                          onChange={(e) => updateLine(line.key, { quantity: Number(e.target.value) })}
                        />
                      </label>
                      <label className="field field--compact">
                        <span>{t('pos.unitPrice')}{override ? ` (${t('pos.priceOverrideBadge')})` : ''}</span>
                        <input
                          type="number"
                          min={0}
                          step="0.01"
                          value={line.unitPrice}
                          disabled={!canOverride}
                          title={!canOverride ? t('pos.priceOverrideNote') : undefined}
                          onChange={(e) => updateLine(line.key, { unitPrice: Number(e.target.value) })}
                        />
                      </label>
                      <label className="field field--compact">
                        <span>{t('pos.discount')}</span>
                        <input
                          type="number"
                          min={0}
                          step="0.01"
                          value={line.discountAmount}
                          onChange={(e) => updateLine(line.key, { discountAmount: Number(e.target.value) })}
                        />
                      </label>
                      <div className="cart-line__total">
                        <span className="muted small">{t('pos.lineTotal')}</span>
                        <strong>{formatMoney(tax.lineTotal, locale)}</strong>
                      </div>
                    </div>
                  </div>
                );
              })}
            </div>
          )}

          <div className="cart-section">
            <label className="field">
              <span>{t('pos.customer')}</span>
              <div className="inline-add">
                <select
                  value={customerId}
                  onChange={(e) => setCustomerId(e.target.value)}
                  disabled={!online}
                  aria-label={t('pos.customer')}
                >
                  <option value="">{t('pos.walkIn')}</option>
                  {(customersQuery.data ?? []).filter((c) => c.isActive).map((customer) => (
                    <option key={customer.id} value={customer.id}>
                      {customer.name}{customer.phone ? ` · ${customer.phone}` : ''}
                    </option>
                  ))}
                </select>
                {online ? (
                  <button type="button" className="btn btn--small btn--secondary" onClick={() => setCustomerModalOpen(true)}>
                    {t('pos.newCustomer')}
                  </button>
                ) : null}
              </div>
            </label>
          </div>

          <div className="cart-totals">
            <div className="receipt__row">
              <span>{t('pos.taxable')}</span>
              <span>{formatMoney(totals.taxable, locale)}</span>
            </div>
            <div className="receipt__row">
              <span>{t('pos.vat')}</span>
              <span>{formatMoney(totals.vat, locale)}</span>
            </div>
            <div className="receipt__row receipt__row--strong">
              <span>{t('pos.grandTotal')}</span>
              <span>{formatMoney(totals.total, locale)}</span>
            </div>
            <div className="receipt__row">
              <span>{t('pos.paid')}</span>
              <span>{formatMoney(paidTotal, locale)}</span>
            </div>
            {remaining > 0.005 ? (
              <div className="receipt__row text-warning">
                <span>{remaining > 0.005 && paidTotal > 0 ? t('pos.remaining') : t('pos.creditSale')}</span>
                <span>{formatMoney(remaining, locale)}</span>
              </div>
            ) : null}
            {changeDue > 0.005 ? (
              <div className="receipt__row">
                <span>{t('pos.changeDue')}</span>
                <span>{formatMoney(changeDue, locale)}</span>
              </div>
            ) : null}
          </div>

          <div className="cart-section">
            <div className="panel__header panel__header--spread">
              <h3>{t('pos.payments') ?? t('invoices.payments')}</h3>
              <button type="button" className="btn btn--small btn--secondary" onClick={addPaymentRow}>{t('pos.addPayment')}</button>
            </div>
            <div className="payment-rows">
              {payments.map((payment, index) => (
                <div className="payment-row" key={payment.id}>
                  <label className="field field--compact">
                    <span>{t('pos.paymentMethod')}</span>
                    <select
                      value={payment.method}
                      onChange={(e) => setPayments((rows) => rows.map((r) => (r.id === payment.id ? { ...r, method: e.target.value } : r)))}
                    >
                      {methods.map((method) => (
                        <option key={method} value={method}>{method}</option>
                      ))}
                    </select>
                  </label>
                  <label className="field field--compact">
                    <span>{t('pos.paymentAmount')}</span>
                    <input
                      type="number"
                      min={0}
                      step="0.01"
                      value={payment.amount}
                      onChange={(e) => setPayments((rows) => rows.map((r) => (r.id === payment.id ? { ...r, amount: Number(e.target.value) } : r)))}
                    />
                  </label>
                  <label className="field field--compact">
                    <span>{t('pos.reference')}</span>
                    <input
                      value={payment.reference}
                      onChange={(e) => setPayments((rows) => rows.map((r) => (r.id === payment.id ? { ...r, reference: e.target.value } : r)))}
                      maxLength={100}
                    />
                  </label>
                  <div className="payment-row__actions">
                    <button
                      type="button"
                      className="btn btn--small btn--ghost"
                      onClick={() => setPayments((rows) => rows.map((r) => (r.id === payment.id ? { ...r, amount: totals.total } : r)))}
                    >
                      {t('pos.exact')}
                    </button>
                    {payments.length > 1 ? (
                      <button
                        type="button"
                        className="btn btn--small btn--danger-ghost"
                        onClick={() => setPayments((rows) => rows.filter((r) => r.id !== payment.id))}
                        aria-label={t('pos.remove')}
                      >
                        ×
                      </button>
                    ) : null}
                  </div>
                  {index === 0 && remaining > 0.005 && !customerId ? (
                    <div className="payment-row__hint text-warning small">{online ? t('pos.creditRequiresCustomer') : ''}</div>
                  ) : null}
                </div>
              ))}
            </div>
          </div>

          <label className="field">
            <span>{t('common.notes')}</span>
            <textarea value={notes} onChange={(e) => setNotes(e.target.value)} maxLength={500} rows={2} />
          </label>

          <div className="cart-actions">
            <button type="button" className="btn btn--primary btn--block btn--large" onClick={handleCheckout} disabled={submitting || lines.length === 0}>
              {submitting ? t('pos.saving') : online ? t('pos.checkout') : t('pos.offlineCheckout')}
            </button>
            {online ? (
              <button type="button" className="btn btn--secondary btn--block" onClick={() => void submitOffline()} disabled={submitting || lines.length === 0}>
                {t('pos.offlineCheckout')}
              </button>
            ) : null}
          </div>
        </section>
      </div>

      <Modal
        open={receiptView !== null}
        title={t('pos.receiptTitle')}
        onClose={() => setReceiptView(null)}
        size="md"
        footer={
          <>
            <button type="button" className="btn btn--ghost" onClick={() => setReceiptView(null)}>{t('common.close')}</button>
            <button type="button" className="btn btn--secondary" onClick={() => window.print()}>{t('pos.printReceipt')}</button>
            <button type="button" className="btn btn--primary" onClick={() => setReceiptView(null)}>{t('pos.newSale')}</button>
          </>
        }
      >
        {receiptView ? (
          <div className="receipt-modal">
            <div className="receipt-print-area">
              <ReceiptDocument receipt={receiptView} />
            </div>
            {receiptView.offlinePreview ? <p className="muted small">{t('pos.offlinePreviewNote')}</p> : null}
          </div>
        ) : null}
      </Modal>

      <ReauthModal
        open={reauthOpen}
        actionLabel={t('pos.priceOverrideBadge')}
        onCancel={() => { setReauthOpen(false); setPendingOnline(null); }}
        onAuthorized={(token) => {
          if (pendingOnline) void submitOnline({ ...pendingOnline, priceOverrideAuthorized: true }, token);
        }}
      />

      <Modal open={customerModalOpen} title={t('pos.newCustomer')} onClose={() => setCustomerModalOpen(false)} size="sm">
        <form onSubmit={saveCustomer} className="form-stack">
          <label className="field">
            <span>{t('pos.customerName')} *</span>
            <input value={customerForm.name} onChange={(e) => setCustomerForm({ ...customerForm, name: e.target.value })} maxLength={200} required autoFocus />
          </label>
          <label className="field">
            <span>{t('pos.customerPhone')}</span>
            <input value={customerForm.phone} onChange={(e) => setCustomerForm({ ...customerForm, phone: e.target.value })} maxLength={40} />
          </label>
          <label className="field">
            <span>{t('pos.creditLimit')}</span>
            <input type="number" min={0} step="0.01" value={customerForm.creditLimit} onChange={(e) => setCustomerForm({ ...customerForm, creditLimit: e.target.value })} />
          </label>
          {customerError ? <div className="alert alert--error" role="alert">{customerError}</div> : null}
          <div className="form-actions">
            <button type="button" className="btn btn--ghost" onClick={() => setCustomerModalOpen(false)}>{t('common.cancel')}</button>
            <button type="submit" className="btn btn--primary">{t('pos.saveCustomer')}</button>
          </div>
        </form>
      </Modal>
    </div>
  );
}
