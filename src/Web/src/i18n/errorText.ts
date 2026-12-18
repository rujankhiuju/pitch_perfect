import type { TFunction } from 'i18next';
import { toApiError } from '../lib/errors';

const DETAIL_FIRST_CODES = new Set([
  'validation_failed',
  'conflict',
  'invalid_document_number',
  'insufficient_stock',
  'credit_limit_exceeded',
  'product_unavailable',
  'missing_business_identity',
  'invalid_bs_date',
  'bs_date_out_of_range',
  'rate_limited'
]);

export function errorText(error: unknown, t: TFunction): string {
  const apiError = toApiError(error);
  const detail = apiError.problem.detail?.trim();
  const translated = t(`errors.${apiError.code}`, { defaultValue: '' });
  if (DETAIL_FIRST_CODES.has(apiError.code) && detail) return detail;
  if (translated) return translated;
  return detail || apiError.problem.title || apiError.code;
}
