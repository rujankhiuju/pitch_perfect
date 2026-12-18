import { useMemo, useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, useNavigate } from 'react-router-dom';
import { api, unwrap } from '../api/client';
import type { CompleteSetupRequest } from '../api/types';
import { useAuth } from '../auth/AuthContext';
import { useToast } from '../components/Toast';
import {
  IdentityFields,
  PreferencesFields,
  identityFromDto,
  preferencesFromDto,
  toIdentityInput,
  toPreferencesInput,
  validateBranchCode,
  validateIdentity,
  validatePreferences,
  type IdentityFormState,
  type PreferencesFormState
} from '../components/SettingsFields';
import { errorText } from '../i18n/errorText';
import { ensureActiveBlock } from '../offline/queue';

interface DefaultsFormState {
  branchName: string;
  branchCode: string;
  warehouseName: string;
  allowNegativeStock: boolean;
}

export function SetupWizardPage() {
  const { t } = useTranslation();
  const { session, setStoreState, refreshMe } = useAuth();
  const navigate = useNavigate();
  const { showToast } = useToast();

  const initialState = useMemo(() => {
    const identity = identityFromDto(session?.store.identity);
    const preferences = preferencesFromDto(session?.store.preferences);
    if (preferences.defaultVatRate === '0' || preferences.defaultVatRate === '') preferences.defaultVatRate = '13';
    const defaults: DefaultsFormState = {
      branchName: 'Main Branch',
      branchCode: 'MAIN',
      warehouseName: 'Main Warehouse',
      allowNegativeStock: preferences.allowNegativeStock
    };
    return { identity, preferences, defaults };
  }, [session?.store.identity, session?.store.preferences]);

  const [step, setStep] = useState(0);
  const [identity, setIdentity] = useState<IdentityFormState>(initialState.identity);
  const [preferences, setPreferences] = useState<PreferencesFormState>(initialState.preferences);
  const [defaults, setDefaults] = useState<DefaultsFormState>(initialState.defaults);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  if (session && !session.setupRequired) {
    return <Navigate to="/" replace />;
  }

  const validateStep = (index: number): string | null => {
    if (index === 0) return validateIdentity(identity, t);
    if (index === 1) return validatePreferences(preferences, t);
    if (!defaults.branchName.trim() || !defaults.warehouseName.trim()) return t('common.required');
    return validateBranchCode(defaults.branchCode, t);
  };

  const next = () => {
    const problem = validateStep(step);
    if (problem) {
      setError(problem);
      return;
    }
    setError(null);
    setStep((current) => Math.min(2, current + 1));
  };

  const back = () => {
    setError(null);
    setStep((current) => Math.max(0, current - 1));
  };

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    for (let i = 0; i <= 2; i++) {
      const problem = validateStep(i);
      if (problem) {
        setError(problem);
        if (i !== step) setStep(i);
        return;
      }
    }
    setBusy(true);
    setError(null);
    try {
      const body: CompleteSetupRequest = {
        identity: toIdentityInput(identity),
        preferences: {
          ...toPreferencesInput(preferences),
          allowNegativeStock: defaults.allowNegativeStock || preferences.allowNegativeStock
        },
        defaults: {
          branchName: defaults.branchName.trim(),
          branchCode: defaults.branchCode.trim().toUpperCase(),
          warehouseName: defaults.warehouseName.trim(),
          allowNegativeStock: defaults.allowNegativeStock
        }
      };
      const result = await api.POST('/api/v1/setup/complete', { body });
      const state = unwrap(result);
      setStoreState(state);
      if (state.defaultBranchId) {
        void ensureActiveBlock(state.defaultBranchId, state.preferences.defaultInvoiceSeries);
      }
      showToast(t('setup.done'), 'success');
      navigate('/', { replace: true });
    } catch (err) {
      const message = errorText(err, t);
      setError(message);
      if (err && typeof err === 'object' && 'code' in err && (err as { code?: string }).code === 'setup_already_complete') {
        try {
          await refreshMe();
          navigate('/', { replace: true });
        } catch {
          // Keep the validation message visible if the refresh fails.
        }
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="setup-page">
      <div className="setup-card">
        <header className="setup-card__header">
          <div className="auth-card__logo" aria-hidden="true">I</div>
          <div>
            <h1>{t('setup.title')}</h1>
            <p className="muted">{t('setup.subtitle')}</p>
          </div>
        </header>

        <ol className="stepper">
          {[t('setup.stepIdentity'), t('setup.stepPreferences'), t('setup.stepDefaults')].map((label, index) => (
            <li key={label} className={`stepper__item ${index === step ? 'stepper__item--active' : ''} ${index < step ? 'stepper__item--done' : ''}`}>
              <span className="stepper__index">{index + 1}</span>
              <span>{label}</span>
            </li>
          ))}
        </ol>
        <div className="muted small">{t('setup.stepOf', { current: step + 1, total: 3 })}</div>

        <form onSubmit={submit} className="setup-card__form" noValidate>
          {step === 0 ? (
            <section>
              <p className="muted">{t('setup.identityHint')}</p>
              <IdentityFields value={identity} onChange={setIdentity} />
            </section>
          ) : null}

          {step === 1 ? (
            <section>
              <p className="muted">{t('setup.preferencesHint')}</p>
              <PreferencesFields value={preferences} onChange={setPreferences} />
            </section>
          ) : null}

          {step === 2 ? (
            <section>
              <p className="muted">{t('setup.defaultsHint')}</p>
              <div className="form-grid">
                <label className="field">
                  <span>{t('setup.branchName')} *</span>
                  <input
                    value={defaults.branchName}
                    onChange={(e) => setDefaults({ ...defaults, branchName: e.target.value })}
                    maxLength={120}
                    required
                  />
                </label>
                <label className="field">
                  <span>{t('setup.branchCode')} *</span>
                  <input
                    value={defaults.branchCode}
                    onChange={(e) => setDefaults({ ...defaults, branchCode: e.target.value.toUpperCase() })}
                    maxLength={10}
                    required
                  />
                  <small className="field__hint">{t('setup.branchCodeHint')}</small>
                </label>
                <label className="field">
                  <span>{t('setup.warehouseName')} *</span>
                  <input
                    value={defaults.warehouseName}
                    onChange={(e) => setDefaults({ ...defaults, warehouseName: e.target.value })}
                    maxLength={120}
                    required
                  />
                </label>
                <label className="field field--checkbox">
                  <input
                    type="checkbox"
                    checked={defaults.allowNegativeStock}
                    onChange={(e) => setDefaults({ ...defaults, allowNegativeStock: e.target.checked })}
                  />
                  <span>{t('setup.allowNegativeStock')}</span>
                  <small className="field__hint">{t('setup.allowNegativeStockHint')}</small>
                </label>
              </div>
            </section>
          ) : null}

          {error ? <div className="alert alert--error" role="alert">{error}</div> : null}

          <div className="form-actions form-actions--spread">
            <button type="button" className="btn btn--ghost" onClick={back} disabled={step === 0 || busy}>
              {t('common.back')}
            </button>
            {step < 2 ? (
              <button type="button" className="btn btn--primary" onClick={next}>
                {t('common.next')}
              </button>
            ) : (
              <button type="submit" className="btn btn--primary" disabled={busy}>
                {busy ? t('setup.completing') : t('setup.finish')}
              </button>
            )}
          </div>
        </form>
      </div>
    </div>
  );
}
