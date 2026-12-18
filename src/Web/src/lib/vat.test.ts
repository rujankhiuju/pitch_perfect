import { describe, expect, it } from 'vitest';
import { calculateLineVat } from './vat';
import { round2, round4 } from './format';

describe('round2 / round4', () => {
  it('rounds half away from zero, including negative values and binary noise', () => {
    expect(round2(1.005)).toBe(1.01);
    expect(round2(2.675)).toBe(2.68);
    expect(round2(-1.005)).toBe(-1.01);
    expect(round2(10.004)).toBe(10);
    expect(round4(1.00005)).toBe(1.0001);
    expect(round4(2.00004)).toBe(2);
  });
});

describe('calculateLineVat (VAT exclusive)', () => {
  it('computes taxable, VAT and total for a simple line', () => {
    const result = calculateLineVat({ quantity: 2, unitPrice: 100, discountAmount: 0, vatRate: 13 }, false);
    expect(result).toEqual({ grossAmount: 200, discountAmount: 0, taxableAmount: 200, vatAmount: 26, lineTotal: 226 });
  });

  it('applies discount before VAT and rounds VAT half away from zero', () => {
    const result = calculateLineVat({ quantity: 1, unitPrice: 100.05, discountAmount: 0, vatRate: 13 }, false);
    expect(result.taxableAmount).toBe(100.05);
    expect(result.vatAmount).toBe(13.01);
    expect(result.lineTotal).toBe(113.06);
  });

  it('caps the discount at the gross amount', () => {
    const result = calculateLineVat({ quantity: 1, unitPrice: 50, discountAmount: 80, vatRate: 13 }, false);
    expect(result.discountAmount).toBe(50);
    expect(result.taxableAmount).toBe(0);
    expect(result.vatAmount).toBe(0);
    expect(result.lineTotal).toBe(0);
  });

  it('handles zero-rated lines', () => {
    const result = calculateLineVat({ quantity: 3, unitPrice: 19.99, discountAmount: 0, vatRate: 0 }, false);
    expect(result.taxableAmount).toBe(59.97);
    expect(result.vatAmount).toBe(0);
    expect(result.lineTotal).toBe(59.97);
  });
});

describe('calculateLineVat (VAT inclusive)', () => {
  it('extracts VAT from an inclusive price', () => {
    const result = calculateLineVat({ quantity: 1, unitPrice: 113, discountAmount: 0, vatRate: 13 }, true);
    expect(result.taxableAmount).toBe(100);
    expect(result.vatAmount).toBe(13);
    expect(result.lineTotal).toBe(113);
  });

  it('rounds taxable half away from zero and derives VAT as the remainder', () => {
    const result = calculateLineVat({ quantity: 1, unitPrice: 100, discountAmount: 0, vatRate: 13 }, true);
    expect(result.taxableAmount).toBe(88.5);
    expect(result.vatAmount).toBe(11.5);
    expect(result.lineTotal).toBe(100);
  });

  it('subtracts discount from the inclusive gross before extracting VAT', () => {
    const result = calculateLineVat({ quantity: 1, unitPrice: 113, discountAmount: 13, vatRate: 13 }, true);
    expect(result.lineTotal).toBe(100);
    expect(result.taxableAmount).toBe(88.5);
    expect(result.vatAmount).toBe(11.5);
  });
});

describe('per-line VAT rounding (round-then-sum)', () => {
  it('sums rounded per-line VAT rather than VAT on the summed taxable', () => {
    const line = { quantity: 1, unitPrice: 10.05, discountAmount: 0, vatRate: 13 };
    const first = calculateLineVat(line, false);
    const second = calculateLineVat(line, false);
    expect(first.vatAmount).toBe(1.31);
    expect(second.vatAmount).toBe(1.31);
    const summedVat = round2(first.vatAmount + second.vatAmount);
    const vatOnSummedTaxable = round2((first.taxableAmount + second.taxableAmount) * 13 / 100);
    expect(summedVat).toBe(2.62);
    expect(vatOnSummedTaxable).toBe(2.61);
    expect(summedVat).not.toBe(vatOnSummedTaxable);
  });
});
