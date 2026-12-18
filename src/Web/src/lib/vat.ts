import { round2 } from './format';

export interface TaxLineInput {
  quantity: number;
  unitPrice: number;
  discountAmount: number;
  vatRate: number;
}

export interface TaxLineResult {
  grossAmount: number;
  discountAmount: number;
  taxableAmount: number;
  vatAmount: number;
  lineTotal: number;
}

/**
 * Mirrors the server-side VatTaxCalculator exactly: per-line calculation, half-away-from-zero
 * rounding to 2 dp at each step, then sum of rounded line values.
 *
 * Exclusive: taxable = round(qty * price - discount); vat = round(taxable * rate / 100); total = taxable + vat.
 * Inclusive: lineTotal = round(qty * price) - discount; taxable = round(lineTotal / (1 + rate/100)); vat = lineTotal - taxable.
 */
export function calculateLineVat(input: TaxLineInput, pricesVatInclusive: boolean): TaxLineResult {
  const quantity = input.quantity;
  const unitPrice = round2(input.unitPrice);
  const discount = round2(input.discountAmount);
  const rate = round2(input.vatRate);
  const grossRaw = quantity * unitPrice;
  const gross = round2(grossRaw);
  const safeDiscount = Math.min(Math.max(discount, 0), gross);
  const factor = 1 + rate / 100;

  if (pricesVatInclusive) {
    const lineTotal = round2(gross - safeDiscount);
    const taxableAmount = round2(lineTotal / factor);
    const vatAmount = round2(lineTotal - taxableAmount);
    return { grossAmount: gross, discountAmount: safeDiscount, taxableAmount, vatAmount, lineTotal };
  }

  const taxableAmount = round2(grossRaw - safeDiscount);
  const vatAmount = round2((taxableAmount * rate) / 100);
  const lineTotal = round2(taxableAmount + vatAmount);
  return { grossAmount: gross, discountAmount: safeDiscount, taxableAmount, vatAmount, lineTotal };
}
