import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router-dom';
import { api, unwrap } from '../api/client';
import { ReceiptDocument } from '../components/ReceiptDocument';
import { errorText } from '../i18n/errorText';
import { num } from '../lib/format';

export function ReceiptPage() {
  const { t } = useTranslation();
  const { id = '' } = useParams();

  const receiptQuery = useQuery({
    queryKey: ['receipt', id],
    enabled: id.length > 0,
    queryFn: async () => unwrap(await api.GET('/api/v1/invoices/{id}/receipt', { params: { path: { id } } }))
  });

  if (receiptQuery.isLoading) {
    return <div className="page"><div className="loading">{t('common.loading')}</div></div>;
  }

  if (receiptQuery.error || !receiptQuery.data) {
    return (
      <div className="page">
        <div className="alert alert--error">{receiptQuery.error ? errorText(receiptQuery.error, t) : t('errors.not_found')}</div>
        <div>
          <Link to={`/invoices/${id}`} className="btn btn--secondary">{t('receipt.backToInvoice')}</Link>
        </div>
      </div>
    );
  }

  const receipt = receiptQuery.data;

  return (
    <div className="page receipt-page">
      <header className="page__header no-print">
        <div>
          <Link to={`/invoices/${receipt.invoiceId}`} className="btn btn--small btn--ghost page__back">← {t('receipt.backToInvoice')}</Link>
          <h1>{t('receipt.title')}</h1>
          <p className="muted">{t('receipt.widthLabel', { width: num(receipt.receiptWidthMm) })}</p>
        </div>
        <div className="page__actions">
          <button type="button" className="btn btn--primary" onClick={() => window.print()}>{t('common.print')}</button>
        </div>
      </header>
      <div className="receipt-print-area">
        <ReceiptDocument receipt={receipt} />
      </div>
    </div>
  );
}
