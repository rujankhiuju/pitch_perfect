import { useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import type { IdentityInput, PreferencesInput, StoreIdentity, StoreIdentityDto, StorePreferencesDto } from '../api/types';

export interface IdentityFormState {
  displayName: string;
  legalName: string;
  pan: string;
  vatRegistered: boolean;
  vatNumber: string;
  address: string;
  phone: string;
  email: string;
  invoiceHeaderNote: string;
  logoUrl: string;
}

export interface PreferencesFormState {
  businessType: string;
  pricesVatInclusive: boolean;
  defaultVatRate: string;
  enabledPaymentMethods: string[];
  receiptWidthMm: number;
  defaultInvoiceSeries: string;
  allowNegativeStock: boolean;
}

export function identityFromDto(dto: StoreIdentityDto | StoreIdentity | null | undefined): IdentityFormState {
  return {
    displayName: dto?.displayName ?? '',
    legalName: dto?.legalName ?? '',
    pan: dto?.pan ?? '',
    vatRegistered: dto?.vatRegistered ?? false,
    vatNumber: dto?.vatNumber ?? '',
    address: dto?.address ?? '',
    phone: dto?.phone ?? '',
    email: dto?.email ?? '',
    invoiceHeaderNote: dto?.invoiceHeaderNote ?? '',
    logoUrl: dto?.logoUrl ?? ''
  };
}

export function preferencesFromDto(dto: StorePreferencesDto | null | undefined): PreferencesFormState {
  return {
    businessType: dto?.businessType ?? 'retail',
    pricesVatInclusive: dto?.pricesVatInclusive ?? false,
    defaultVatRate: String(dto?.defaultVatRate ?? 0),
    enabledPaymentMethods: dto?.enabledPaymentMethods?.length ? [...dto.enabledPaymentMethods] : ['cash'],
    receiptWidthMm: Number(dto?.receiptWidthMm ?? 80),
    defaultInvoiceSeries: dto?.defaultInvoiceSeries ?? 'INV',
    allowNegativeStock: dto?.allowNegativeStock ?? false
  };
}

export function toIdentityInput(state: IdentityFormState): IdentityInput {
  return {
    displayName: state.displayName.trim(),
    legalName: state.legalName.trim(),
    pan: state.pan.trim() || null,
    vatRegistered: state.vatRegistered,
    vatNumber: state.vatRegistered ? state.vatNumber.trim() : null,
    address: state.address.trim(),
    phone: state.phone.trim(),
    email: state.email.trim() || null,
    invoiceHeaderNote: state.invoiceHeaderNote.trim() || null,
    logoUrl: state.logoUrl.trim() || null
  };
}

export function toPreferencesInput(state: PreferencesFormState): PreferencesInput {
  return {
    businessType: state.businessType,
    pricesVatInclusive: state.pricesVatInclusive,
    defaultVatRate: Number(state.defaultVatRate || '0'),
    enabledPaymentMethods: state.enabledPaymentMethods.map((m) => m.trim()).filter(Boolean),
    receiptWidthMm: state.receiptWidthMm,
    defaultInvoiceSeries: state.defaultInvoiceSeries.trim().toUpperCase(),
    allowNegativeStock: state.allowNegativeStock
  };
}

const PAN_RE = /^[A-Za-z0-9-]{3,30}$/;
const SERIES_RE = /^[A-Za-z0-9]{1,10}$/;

export function validateIdentity(state: IdentityFormState, t: (key: string) => string): string | null {
  if (!state.displayName.trim() || !state.legalName.trim() || !state.address.trim() || !state.phone.trim()) return t('validation.required');
  if (state.pan.trim() && !PAN_RE.test(state.pan.trim())) return t('validation.pan');
  if (state.vatRegistered && (!state.vatNumber.trim() || !PAN_RE.test(state.vatNumber.trim()))) return t('validation.vatNumber');
  if (state.email.trim() && !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(state.email.trim())) return t('validation.email');
  if (state.logoUrl.trim()) {
    const logo = state.logoUrl.trim();
    const ok = /^https?:\/\//i.test(logo) || logo.toLowerCase().startsWith('data:image/');
    if (!ok || logo.length > 1000) return t('validation.logo');
  }
  return null;
}

export function validatePreferences(state: PreferencesFormState, t: (key: string) => string): string | null {
  const rate = Number(state.defaultVatRate);
  if (state.defaultVatRate.trim() === '' || Number.isNaN(rate) || rate < 0 || rate > 100 || Math.round(rate * 100) !== rate * 100) {
    return t('validation.vatRate');
  }
  const methods = state.enabledPaymentMethods.map((m) => m.trim()).filter(Boolean);
  if (methods.length === 0 || methods.length > 10 || methods.some((m) => m.length < 2 || m.length > 30)) {
    return t('validation.paymentMethods');
  }
  if (state.receiptWidthMm !== 58 && state.receiptWidthMm !== 80) return t('validation.required');
  if (!SERIES_RE.test(state.defaultInvoiceSeries.trim())) return t('validation.series');
  return null;
}

export function validateBranchCode(code: string, t: (key: string) => string): string | null {
  return /^[A-Z0-9]{2,10}$/.test(code.trim().toUpperCase()) ? null : t('validation.branchCode');
}

interface IdentityFieldsProps {
  value: IdentityFormState;
  onChange: (next: IdentityFormState) => void;
}

export function IdentityFields({ value, onChange }: IdentityFieldsProps) {
  const { t } = useTranslation();
  const set = <K extends keyof IdentityFormState>(key: K, fieldValue: IdentityFormState[K]) =>
    onChange({ ...value, [key]: fieldValue });

  return (
    <div className="form-grid">
      <label className="field">
        <span>{t('setup.displayName')} *</span>
        <input value={value.displayName} onChange={(e) => set('displayName', e.target.value)} maxLength={200} required />
      </label>
      <label className="field">
        <span>{t('setup.legalName')} *</span>
        <input value={value.legalName} onChange={(e) => set('legalName', e.target.value)} maxLength={200} required />
      </label>
      <label className="field">
        <span>{t('setup.pan')}</span>
        <input value={value.pan} onChange={(e) => set('pan', e.target.value)} maxLength={30} placeholder={t('setup.panHint')} />
      </label>
      <label className="field field--checkbox">
        <input type="checkbox" checked={value.vatRegistered} onChange={(e) => set('vatRegistered', e.target.checked)} />
        <span>{t('setup.vatRegistered')}</span>
      </label>
      <label className="field">
        <span>{t('setup.vatNumber')}{value.vatRegistered ? ' *' : ''}</span>
        <input
          value={value.vatNumber}
          onChange={(e) => set('vatNumber', e.target.value)}
          maxLength={30}
          disabled={!value.vatRegistered}
          required={value.vatRegistered}
        />
      </label>
      <label className="field">
        <span>{t('setup.phone')} *</span>
        <input value={value.phone} onChange={(e) => set('phone', e.target.value)} maxLength={40} required />
      </label>
      <label className="field">
        <span>{t('setup.email')}</span>
        <input type="email" value={value.email} onChange={(e) => set('email', e.target.value)} maxLength={200} />
      </label>
      <label className="field field--wide">
        <span>{t('setup.address')} *</span>
        <textarea value={value.address} onChange={(e) => set('address', e.target.value)} maxLength={500} rows={2} required />
      </label>
      <label className="field field--wide">
        <span>{t('setup.invoiceHeaderNote')} <small>({t('common.optional')})</small></span>
        <textarea value={value.invoiceHeaderNote} onChange={(e) => set('invoiceHeaderNote', e.target.value)} maxLength={500} rows={2} />
        <small className="field__hint">{t('setup.invoiceHeaderNoteHint')}</small>
      </label>
      <label className="field field--wide">
        <span>{t('setup.logoUrl')} <small>({t('common.optional')})</small></span>
        <input value={value.logoUrl} onChange={(e) => set('logoUrl', e.target.value)} maxLength={1000} placeholder="https://..." />
      </label>
    </div>
  );
}

const BUSINESS_TYPES = ['retail', 'grocery', 'pharmacy', 'hardware', 'electronics', 'other'] as const;

interface PreferencesFieldsProps {
  value: PreferencesFormState;
  onChange: (next: PreferencesFormState) => void;
}

export function PreferencesFields({ value, onChange }: PreferencesFieldsProps) {
  const { t } = useTranslation();
  const [draftMethod, setDraftMethod] = useState('');
  const set = <K extends keyof PreferencesFormState>(key: K, fieldValue: PreferencesFormState[K]) =>
    onChange({ ...value, [key]: fieldValue });

  const addMethod = () => {
    const method = draftMethod.trim();
    if (!method) return;
    if (value.enabledPaymentMethods.some((m) => m.toLowerCase() === method.toLowerCase())) {
      setDraftMethod('');
      return;
    }
    set('enabledPaymentMethods', [...value.enabledPaymentMethods, method]);
    setDraftMethod('');
  };

  const onDraftKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === 'Enter') {
      event.preventDefault();
      addMethod();
    }
  };

  return (
    <div className="form-grid">
      <label className="field">
        <span>{t('setup.businessType')}</span>
        <select value={value.businessType} onChange={(e) => set('businessType', e.target.value)}>
          {BUSINESS_TYPES.map((type) => (
            <option key={type} value={type}>{t(`setup.businessTypes.${type}`)}</option>
          ))}
        </select>
      </label>
      <label className="field">
        <span>{t('setup.defaultVatRate')}</span>
        <input
          type="number"
          min={0}
          max={100}
          step="0.01"
          value={value.defaultVatRate}
          onChange={(e) => set('defaultVatRate', e.target.value)}
        />
      </label>
      <label className="field field--checkbox">
        <input type="checkbox" checked={value.pricesVatInclusive} onChange={(e) => set('pricesVatInclusive', e.target.checked)} />
        <span>{t('setup.pricesVatInclusive')}</span>
        <small className="field__hint">{t('setup.pricesVatInclusiveHint')}</small>
      </label>
      <label className="field field--checkbox">
        <input type="checkbox" checked={value.allowNegativeStock} onChange={(e) => set('allowNegativeStock', e.target.checked)} />
        <span>{t('setup.allowNegativeStock')}</span>
        <small className="field__hint">{t('setup.allowNegativeStockHint')}</small>
      </label>
      <label className="field">
        <span>{t('setup.receiptWidth')}</span>
        <select value={value.receiptWidthMm} onChange={(e) => set('receiptWidthMm', Number(e.target.value))}>
          <option value={58}>{t('setup.receiptWidthOption', { width: 58 })}</option>
          <option value={80}>{t('setup.receiptWidthOption', { width: 80 })}</option>
        </select>
      </label>
      <label className="field">
        <span>{t('setup.defaultInvoiceSeries')}</span>
        <input
          value={value.defaultInvoiceSeries}
          onChange={(e) => set('defaultInvoiceSeries', e.target.value.toUpperCase())}
          maxLength={10}
        />
        <small className="field__hint">{t('setup.defaultInvoiceSeriesHint')}</small>
      </label>
      <div className="field field--wide">
        <span>{t('setup.enabledPaymentMethods')}</span>
        <div className="chip-list">
          {value.enabledPaymentMethods.map((method) => (
            <span key={method} className="chip">
              {method}
              <button
                type="button"
                className="chip__remove"
                aria-label={t('setup.removePaymentMethod', { method })}
                onClick={() => set('enabledPaymentMethods', value.enabledPaymentMethods.filter((m) => m !== method))}
              >
                ×
              </button>
            </span>
          ))}
        </div>
        <div className="inline-add">
          <input
            value={draftMethod}
            onChange={(e) => setDraftMethod(e.target.value)}
            onKeyDown={onDraftKeyDown}
            maxLength={30}
            placeholder={t('setup.paymentMethodPlaceholder')}
          />
          <button type="button" className="btn btn--secondary" onClick={addMethod}>{t('setup.addPaymentMethod')}</button>
        </div>
      </div>
    </div>
  );
}
