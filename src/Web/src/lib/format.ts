export function num(value: number | string | null | undefined): number {
  if (value === null || value === undefined) return 0;
  return typeof value === 'number' ? value : Number(value);
}

/**
 * Half-away-from-zero rounding to a fixed number of decimals, tolerating binary
 * representation noise (e.g. 1.005 * 100 === 100.49999999999999) so the result
 * matches C# decimal MidpointRounding.AwayFromZero for typical money inputs.
 */
function roundAwayFromZero(value: number, digits: number): number {
  if (!Number.isFinite(value)) return value;
  const sign = value < 0 ? -1 : 1;
  const factor = 10 ** digits;
  const scaled = Math.abs(value) * factor;
  const nudged = scaled + Number.EPSILON * Math.max(1, scaled) * 2;
  return (sign * Math.round(nudged)) / factor;
}

export function round2(value: number): number {
  return roundAwayFromZero(value, 2);
}

export function round4(value: number): number {
  return roundAwayFromZero(value, 4);
}

export function formatMoney(value: number | string | null | undefined, locale = 'en'): string {
  const amount = num(value);
  return new Intl.NumberFormat(locale === 'ne' ? 'ne-NP' : 'en-US', {
    minimumFractionDigits: 2,
    maximumFractionDigits: 2
  }).format(amount);
}

export function formatMoneyWithSymbol(value: number | string | null | undefined, locale = 'en'): string {
  return `Rs. ${formatMoney(value, locale)}`;
}

export function formatQty(value: number | string | null | undefined): string {
  const n = num(value);
  if (Number.isInteger(n)) return String(n);
  return String(round4(n));
}

export function formatDateTime(iso: string | null | undefined, locale = 'en'): string {
  if (!iso) return '-';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  return new Intl.DateTimeFormat(locale === 'ne' ? 'ne-NP' : 'en-GB', {
    year: 'numeric',
    month: 'short',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit'
  }).format(d);
}

export function formatDate(iso: string | null | undefined, locale = 'en'): string {
  if (!iso) return '-';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  return new Intl.DateTimeFormat(locale === 'ne' ? 'ne-NP' : 'en-GB', {
    year: 'numeric',
    month: 'short',
    day: '2-digit'
  }).format(d);
}

export function formatTime(iso: string | null | undefined, locale = 'en'): string {
  if (!iso) return '-';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  return new Intl.DateTimeFormat(locale === 'ne' ? 'ne-NP' : 'en-GB', {
    hour: '2-digit',
    minute: '2-digit',
    second: '2-digit'
  }).format(d);
}

export function toIsoDateStart(dateInput: string): string | undefined {
  if (!dateInput) return undefined;
  const d = new Date(`${dateInput}T00:00:00`);
  return Number.isNaN(d.getTime()) ? undefined : d.toISOString();
}

export function toIsoDateEnd(dateInput: string): string | undefined {
  if (!dateInput) return undefined;
  const d = new Date(`${dateInput}T23:59:59.999`);
  return Number.isNaN(d.getTime()) ? undefined : d.toISOString();
}

export function truncate(value: string, length: number): string {
  if (value.length <= length) return value;
  return `${value.slice(0, Math.max(0, length - 1))}…`;
}
