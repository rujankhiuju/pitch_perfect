import { describe, expect, it, beforeAll } from 'vitest';
import { render, screen } from '@testing-library/react';
import i18n from '../i18n';
import { ReceiptDocument, type ReceiptLike } from './ReceiptDocument';

beforeAll(async () => {
  await i18n.changeLanguage('en');
});

const receipt: ReceiptLike = {
  documentNumber: 'INV-2083-084-000001',
  fiscalYear: '2083/084',
  occurredAtUtc: '2026-12-17T05:00:00Z',
  postedAtUtc: '2026-12-17T05:00:01Z',
  bsDate: '2083.09.01',
  source: 'online',
  store: {
    orgId: '00000000-0000-4000-8000-000000000020',
    slug: 'himalayan-traders',
    displayName: 'Himalayan Traders',
    legalName: 'Himalayan Traders Pvt. Ltd.',
    pan: '123456789',
    vatRegistered: true,
    vatNumber: '987654321',
    address: 'Lakeside, Pokhara',
    phone: '9800000000',
    email: 'shop@example.com',
    invoiceHeaderNote: 'Thank you for shopping',
    logoUrl: null
  },
  receiptWidthMm: 80,
  pricesVatInclusive: true,
  taxableAmount: 200,
  vatAmount: 26,
  totalAmount: 226,
  paidAmount: 250,
  changeDue: 24,
  invoiceHash: 'abcdef0123456789',
  identityIsSnapshot: true,
  lines: [
    {
      description: 'Basmati Rice 5kg',
      sku: 'RICE-5',
      unitName: 'bag',
      quantity: 2,
      unitPrice: 113,
      discountAmount: 0,
      vatRate: 13,
      lineTotal: 226
    }
  ],
  payments: [{ method: 'cash', amount: 250, reference: null }]
};

describe('ReceiptDocument', () => {
  it('renders the store snapshot, lines, totals, payments and hash', () => {
    render(<ReceiptDocument receipt={receipt} />);

    expect(screen.getByText('Himalayan Traders')).toBeInTheDocument();
    expect(screen.getByText('Himalayan Traders Pvt. Ltd.')).toBeInTheDocument();
    expect(screen.getByText(/Lakeside, Pokhara/)).toBeInTheDocument();
    expect(screen.getByText('PAN: 123456789')).toBeInTheDocument();
    expect(screen.getByText('VAT No.: 987654321')).toBeInTheDocument();
    expect(screen.getByText('Thank you for shopping')).toBeInTheDocument();
    expect(screen.getByText('INV-2083-084-000001')).toBeInTheDocument();
    expect(screen.getByText('2083/084')).toBeInTheDocument();
    expect(screen.getByText('2083.09.01')).toBeInTheDocument();
    expect(screen.getByText('Basmati Rice 5kg')).toBeInTheDocument();
    expect(screen.getByText(/VAT 13%/)).toBeInTheDocument();
    expect(screen.getAllByText('226.00')).toHaveLength(2);
    expect(screen.getByText('26.00')).toBeInTheDocument();
    expect(screen.getByText('24.00')).toBeInTheDocument();
    expect(screen.getByText('abcdef0123456789')).toBeInTheDocument();
    expect(screen.getByText(/snapshot/i)).toBeInTheDocument();
    expect(screen.getByTestId('receipt').style.width).toBe('80mm');
  });

  it('marks an offline receipt as pending sync instead of showing a hash and uses the 58mm layout', () => {
    const pending: ReceiptLike = {
      ...receipt,
      receiptWidthMm: 58,
      bsDate: null,
      invoiceHash: null,
      pendingSync: true,
      identityIsSnapshot: false,
      source: 'offline'
    };
    render(<ReceiptDocument receipt={pending} />);

    const article = screen.getByTestId('receipt');
    expect(article).toHaveClass('receipt--narrow');
    expect(article.style.width).toBe('58mm');
    expect(screen.getAllByText(/Pending sync/i)).toHaveLength(2);
    expect(screen.queryByText('abcdef0123456789')).not.toBeInTheDocument();
  });

  it('hides the VAT number when the store is not VAT registered', () => {
    render(
      <ReceiptDocument
        receipt={{
          ...receipt,
          store: { ...receipt.store, vatRegistered: false, vatNumber: null, email: null, phone: null }
        }}
      />
    );
    expect(screen.queryByText(/987654321/)).not.toBeInTheDocument();
    expect(screen.queryByText(/^VAT:/)).not.toBeInTheDocument();
  });
});
