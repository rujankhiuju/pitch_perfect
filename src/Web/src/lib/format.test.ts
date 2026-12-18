import { describe, expect, it } from 'vitest';
import { formatMoney, formatQty, num, toIsoDateEnd, toIsoDateStart, truncate } from './format';

describe('num', () => {
  it('converts numeric strings and treats nullish values as zero', () => {
    expect(num('12.5')).toBe(12.5);
    expect(num(7)).toBe(7);
    expect(num(null)).toBe(0);
    expect(num(undefined)).toBe(0);
  });
});

describe('formatQty', () => {
  it('formats integers without decimals and non-integers to 4 dp', () => {
    expect(formatQty(5)).toBe('5');
    expect(formatQty('2.5000')).toBe('2.5');
    expect(formatQty(1.23456)).toBe('1.2346');
  });
});

describe('formatMoney', () => {
  it('always shows two decimal places', () => {
    expect(formatMoney(1234.5, 'en')).toBe('1,234.50');
    expect(formatMoney('0', 'en')).toBe('0.00');
  });
});

describe('date range helpers', () => {
  it('returns undefined for empty input', () => {
    expect(toIsoDateStart('')).toBeUndefined();
    expect(toIsoDateEnd('')).toBeUndefined();
  });

  it('produces an inclusive ISO range for a date', () => {
    const start = toIsoDateStart('2026-12-17');
    const end = toIsoDateEnd('2026-12-17');
    expect(start).toBeDefined();
    expect(end).toBeDefined();
    expect(new Date(start!).getTime()).toBeLessThan(new Date(end!).getTime());
    expect(new Date(end!).getTime() - new Date(start!).getTime()).toBe(24 * 60 * 60 * 1000 - 1);
  });
});

describe('truncate', () => {
  it('keeps short strings and truncates long ones with an ellipsis', () => {
    expect(truncate('short', 10)).toBe('short');
    expect(truncate('abcdefghij', 5)).toBe('abcd…');
  });
});
