import { useTranslation } from 'react-i18next';
import type { StoreIdentity } from '../api/types';
import { formatDateTime, formatMoney, formatQty, num } from '../lib/format';

export interface ReceiptLineLike {
  description: string;
  sku?: string | null;
  unitName?: string | null;
  quantity: number | string;
  unitPrice: number | string;
  discountAmount?: number | string;
  vatRate?: number | string;
  lineTotal: number | string;
}

export interface ReceiptPaymentLike {
  method: string;
  amount: number | string;
  reference?: string | null;
}

export interface ReceiptLike {
  documentNumber: string;
  series?: string;
  fiscalYear: string;
  occurredAtUtc: string;
  postedAtUtc?: string | null;
  bsDate: string | null;
  source?: string;
  store: StoreIdentity;
  receiptWidthMm: number | string;
  pricesVatInclusive?: boolean;
  taxableAmount: number | string;
  vatAmount: number | string;
  totalAmount: number | string;
  paidAmount: number | string;
  changeDue: number | string;
  invoiceHash: string | null;
  identityIsSnapshot?: boolean;
  lines: ReceiptLineLike[];
  payments: ReceiptPaymentLike[];
  pendingSync?: boolean;
}

interface ReceiptDocumentProps {
  receipt: ReceiptLike;
  widthMm?: number;
}

export function ReceiptDocument({ receipt, widthMm }: ReceiptDocumentProps) {
  const { t, i18n } = useTranslation();
  const locale = i18n.language;
  const width = widthMm ?? num(receipt.receiptWidthMm) ?? 80;
  const store = receipt.store;
  const narrow = width <= 58;

  return (
    <article className={`receipt ${narrow ? 'receipt--narrow' : ''}`} style={{ width: `${width}mm` }} data-testid="receipt">
      <header className="receipt__header">
        {store.logoUrl ? <img src={store.logoUrl} alt="" className="receipt__logo" /> : null}
        <div className="receipt__store-name">{store.displayName}</div>
        {store.legalName && store.legalName !== store.displayName ? <div>{store.legalName}</div> : null}
        {store.address ? <div className="receipt__address">{store.address}</div> : null}
        <div className="receipt__contact">
          {store.phone ? <span>{t('receipt.phone')}: {store.phone}</span> : null}
          {store.email ? <span>{t('receipt.email')}: {store.email}</span> : null}
        </div>
        <div className="receipt__tax-ids">
          {store.pan ? <span>{t('receipt.pan')}: {store.pan}</span> : null}
          {store.vatRegistered && store.vatNumber ? <span>{t('receipt.vat')}: {store.vatNumber}</span> : null}
        </div>
        {store.invoiceHeaderNote ? <div className="receipt__note">{store.invoiceHeaderNote}</div> : null}
      </header>

      <hr className="receipt__divider" />

      <section className="receipt__meta">
        <div className="receipt__row">
          <span>{t('receipt.invoiceNo')}</span>
          <strong>{receipt.documentNumber}</strong>
        </div>
        <div className="receipt__row">
          <span>{t('receipt.fiscalYear')}</span>
          <span>{receipt.fiscalYear}</span>
        </div>
        <div className="receipt__row">
          <span>{t('receipt.bsDate')}</span>
          <span>{receipt.bsDate ?? t('pos.bsPendingSync')}</span>
        </div>
        <div className="receipt__row">
          <span>{t('receipt.adDate')}</span>
          <span>{formatDateTime(receipt.occurredAtUtc, locale)}</span>
        </div>
        {receipt.source === 'offline' ? (
          <div className="receipt__row">
            <span>{t('invoices.source')}</span>
            <span>{t('invoices.sourceOffline')}</span>
          </div>
        ) : null}
      </section>

      <hr className="receipt__divider" />

      <table className="receipt__lines">
        <thead>
          <tr>
            <th>{t('receipt.item')}</th>
            <th className="num">{t('receipt.qty')}</th>
            <th className="num">{t('receipt.rate')}</th>
            <th className="num">{t('receipt.amount')}</th>
          </tr>
        </thead>
        <tbody>
          {receipt.lines.map((line, index) => {
            const discount = num(line.discountAmount);
            return (
              <tr key={index}>
                <td>
                  <div>{line.description}</div>
                  {line.sku || line.unitName ? (
                    <div className="receipt__sub">
                      {[line.sku, line.unitName].filter(Boolean).join(' · ')}
                    </div>
                  ) : null}
                  {discount > 0 ? (
                    <div className="receipt__sub">
                      {t('common.discount')}: {formatMoney(discount, locale)}
                    </div>
                  ) : null}
                  {line.vatRate !== undefined && num(line.vatRate) > 0 ? (
                    <div className="receipt__sub">VAT {num(line.vatRate)}%</div>
                  ) : null}
                </td>
                <td className="num">{formatQty(line.quantity)}</td>
                <td className="num">{formatMoney(line.unitPrice, locale)}</td>
                <td className="num">{formatMoney(line.lineTotal, locale)}</td>
              </tr>
            );
          })}
        </tbody>
      </table>

      <hr className="receipt__divider" />

      <section className="receipt__totals">
        <div className="receipt__row">
          <span>{t('receipt.taxable')}</span>
          <span>{formatMoney(receipt.taxableAmount, locale)}</span>
        </div>
        <div className="receipt__row">
          <span>{t('receipt.vatAmount')}</span>
          <span>{formatMoney(receipt.vatAmount, locale)}</span>
        </div>
        <div className="receipt__row receipt__row--strong">
          <span>{t('receipt.total')}</span>
          <span>{formatMoney(receipt.totalAmount, locale)}</span>
        </div>
        <div className="receipt__row">
          <span>{t('receipt.paid')}</span>
          <span>{formatMoney(receipt.paidAmount, locale)}</span>
        </div>
        {num(receipt.changeDue) > 0 ? (
          <div className="receipt__row">
            <span>{t('receipt.change')}</span>
            <span>{formatMoney(receipt.changeDue, locale)}</span>
          </div>
        ) : null}
      </section>

      {receipt.payments.length > 0 ? (
        <>
          <hr className="receipt__divider" />
          <section className="receipt__payments">
            {receipt.payments.map((payment, index) => (
              <div className="receipt__row" key={index}>
                <span>
                  {t('receipt.payment')}: {payment.method}
                  {payment.reference ? ` (${t('receipt.reference')}: ${payment.reference})` : ''}
                </span>
                <span>{formatMoney(payment.amount, locale)}</span>
              </div>
            ))}
          </section>
        </>
      ) : null}

      {receipt.invoiceHash || receipt.pendingSync ? (
        <>
          <hr className="receipt__divider" />
          <section className="receipt__hash">
            <div>{t('receipt.hash')}</div>
            <code>{receipt.pendingSync ? t('pos.bsPendingSync') : receipt.invoiceHash}</code>
          </section>
        </>
      ) : null}

      {receipt.identityIsSnapshot ? <p className="receipt__footnote">{t('receipt.snapshotNote')}</p> : null}
    </article>
  );
}
