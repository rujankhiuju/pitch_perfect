import { useEffect, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { api, unwrap } from '../api/client';
import type { ChainVerificationResult, CbmsCredentialInput, WarehouseDto } from '../api/types';
import { useAuth } from '../auth/AuthContext';
import { useToast } from '../components/Toast';
import {
  IdentityFields,
  PreferencesFields,
  identityFromDto,
  preferencesFromDto,
  toIdentityInput,
  toPreferencesInput,
  validateIdentity,
  validatePreferences,
  type IdentityFormState,
  type PreferencesFormState
} from '../components/SettingsFields';
import { errorText } from '../i18n/errorText';
import { formatDateTime } from '../lib/format';

function fiscalYearFromBsDate(bsDate: string): string {
  const parts = bsDate.split('.').map(Number);
  if (parts.length !== 3 || parts.some((value) => Number.isNaN(value))) return '';
  const [year, month] = parts;
  const start = month >= 4 ? year : year - 1;
  const end = String((start + 1) % 100).padStart(3, '0');
  return `${start}/${end}`;
}

interface WarehouseRowProps {
  warehouse: WarehouseDto;
  branchName: string;
  busy: boolean;
  onSave: (warehouse: WarehouseDto, name: string) => void;
  onToggleActive: (warehouse: WarehouseDto) => void;
  onSetDefault: (warehouse: WarehouseDto) => void;
}

function WarehouseRow({ warehouse, branchName, busy, onSave, onToggleActive, onSetDefault }: WarehouseRowProps) {
  const { t } = useTranslation();
  const [name, setName] = useState(warehouse.name);

  useEffect(() => {
    setName(warehouse.name);
  }, [warehouse.name]);

  return (
    <tr>
      <td>
        <form
          className="inline-form"
          onSubmit={(e) => {
            e.preventDefault();
            if (name.trim()) onSave(warehouse, name.trim());
          }}
        >
          <input value={name} onChange={(e) => setName(e.target.value)} maxLength={200} aria-label={t('settings.warehouseName')} />
          <button type="submit" className="btn btn--small btn--secondary" disabled={busy || !name.trim() || name.trim() === warehouse.name}>
            {t('common.save')}
          </button>
        </form>
      </td>
      <td>{branchName}</td>
      <td>
        {warehouse.isDefault ? <span className="pill pill--info">{t('settings.default')}</span> : null}
        <span className={`pill ${warehouse.isActive ? 'pill--success' : 'pill--muted'}`}>
          {warehouse.isActive ? t('settings.active') : t('settings.inactive')}
        </span>
      </td>
      <td>
        <div className="row-actions">
          {!warehouse.isDefault ? (
            <button type="button" className="btn btn--small btn--ghost" disabled={busy} onClick={() => onSetDefault(warehouse)}>
              {t('settings.setDefault')}
            </button>
          ) : null}
          <button type="button" className="btn btn--small btn--ghost" disabled={busy} onClick={() => onToggleActive(warehouse)}>
            {warehouse.isActive ? t('settings.deactivate') : t('settings.activate')}
          </button>
        </div>
      </td>
    </tr>
  );
}

export function SettingsPage() {
  const { t, i18n } = useTranslation();
  const locale = i18n.language;
  const queryClient = useQueryClient();
  const { showToast } = useToast();
  const { session, setStoreState, refreshMe, hasPermission } = useAuth();
  const canManage = hasPermission('admin.manage');

  const [identity, setIdentity] = useState<IdentityFormState>(() => identityFromDto(session?.store.identity));
  const [preferences, setPreferences] = useState<PreferencesFormState>(() => preferencesFromDto(session?.store.preferences));
  const [profileError, setProfileError] = useState<string | null>(null);

  const [cbmsForm, setCbmsForm] = useState({ endpointUrl: '', username: '', password: '', isEnabled: false });
  const [cbmsError, setCbmsError] = useState<string | null>(null);

  const [newWarehouseName, setNewWarehouseName] = useState('');
  const [newWarehouseBranchId, setNewWarehouseBranchId] = useState(session?.store.defaultBranchId ?? '');
  const [newWarehouseDefault, setNewWarehouseDefault] = useState(false);
  const [warehouseError, setWarehouseError] = useState<string | null>(null);

  const [verifyBranchId, setVerifyBranchId] = useState(session?.store.defaultBranchId ?? '');
  const [verifySeries, setVerifySeries] = useState(session?.store.preferences.defaultInvoiceSeries ?? 'INV');
  const [verifyFiscalYear, setVerifyFiscalYear] = useState('');
  const [verifyError, setVerifyError] = useState<string | null>(null);

  const settingsQuery = useQuery({
    queryKey: ['settings'],
    enabled: canManage,
    queryFn: async () => unwrap(await api.GET('/api/v1/settings'))
  });

  const cbmsQuery = useQuery({
    queryKey: ['settings', 'cbms'],
    enabled: canManage,
    queryFn: async () => unwrap(await api.GET('/api/v1/settings/cbms'))
  });

  const branchesQuery = useQuery({
    queryKey: ['branches', 'all'],
    enabled: canManage,
    queryFn: async () => unwrap(await api.GET('/api/v1/branches', { params: { query: { includeInactive: true } } }))
  });

  const warehousesQuery = useQuery({
    queryKey: ['warehouses'],
    enabled: canManage,
    queryFn: async () => unwrap(await api.GET('/api/v1/warehouses'))
  });

  const dashboardQuery = useQuery({
    queryKey: ['reports', 'dashboard'],
    enabled: canManage && hasPermission('reports.read'),
    queryFn: async () => unwrap(await api.GET('/api/v1/reports/dashboard'))
  });

  useEffect(() => {
    if (!settingsQuery.data) return;
    setIdentity(identityFromDto(settingsQuery.data.identity));
    setPreferences(preferencesFromDto(settingsQuery.data.preferences));
  }, [settingsQuery.data]);

  useEffect(() => {
    if (!cbmsQuery.data) return;
    setCbmsForm({
      endpointUrl: cbmsQuery.data.endpointUrl ?? '',
      username: cbmsQuery.data.username ?? '',
      password: '',
      isEnabled: cbmsQuery.data.isEnabled
    });
  }, [cbmsQuery.data]);

  useEffect(() => {
    const branches = branchesQuery.data;
    if (branches && branches.length > 0) {
      if (!verifyBranchId || !branches.some((b) => b.id === verifyBranchId)) setVerifyBranchId(branches[0].id);
      if (!newWarehouseBranchId || !branches.some((b) => b.id === newWarehouseBranchId)) setNewWarehouseBranchId(branches[0].id);
    }
  }, [branchesQuery.data, verifyBranchId, newWarehouseBranchId]);

  useEffect(() => {
    if (dashboardQuery.data?.bsDate) {
      const fy = fiscalYearFromBsDate(dashboardQuery.data.bsDate);
      if (fy) setVerifyFiscalYear((current) => current || fy);
    }
  }, [dashboardQuery.data?.bsDate]);

  const profileMutation = useMutation({
    mutationFn: async () => {
      const result = await api.PUT('/api/v1/settings', {
        body: { identity: toIdentityInput(identity), preferences: toPreferencesInput(preferences) }
      });
      return unwrap(result);
    },
    onSuccess: async (state) => {
      setStoreState(state);
      queryClient.setQueryData(['settings'], state);
      setProfileError(null);
      showToast(t('settings.saved'), 'success');
    },
    onError: (error) => setProfileError(errorText(error, t))
  });

  const cbmsMutation = useMutation({
    mutationFn: async (body: CbmsCredentialInput) => unwrap(await api.PUT('/api/v1/settings/cbms', { body })),
    onSuccess: async (status) => {
      queryClient.setQueryData(['settings', 'cbms'], status);
      setCbmsForm((current) => ({ ...current, password: '' }));
      setCbmsError(null);
      showToast(t('settings.cbmsSaved'), 'success');
    },
    onError: (error) => setCbmsError(errorText(error, t))
  });

  const createWarehouseMutation = useMutation({
    mutationFn: async () =>
      unwrap(
        await api.POST('/api/v1/warehouses', {
          body: { branchId: newWarehouseBranchId || null, name: newWarehouseName.trim(), isDefault: newWarehouseDefault }
        })
      ),
    onSuccess: async () => {
      setNewWarehouseName('');
      setNewWarehouseDefault(false);
      setWarehouseError(null);
      await queryClient.invalidateQueries({ queryKey: ['warehouses'] });
      await queryClient.invalidateQueries({ queryKey: ['settings'] });
      try {
        await refreshMe();
      } catch {
        // The warehouse list is already refreshed; session refresh is best-effort while offline.
      }
      showToast(t('settings.warehouseSaved'), 'success');
    },
    onError: (error) => setWarehouseError(errorText(error, t))
  });

  const updateWarehouseMutation = useMutation({
    mutationFn: async (body: { id: string; name: string; isActive: boolean; isDefault: boolean }) =>
      unwrap(
        await api.PUT('/api/v1/warehouses/{id}', {
          params: { path: { id: body.id } },
          body: { name: body.name, isActive: body.isActive, isDefault: body.isDefault }
        })
      ),
    onSuccess: async () => {
      setWarehouseError(null);
      await queryClient.invalidateQueries({ queryKey: ['warehouses'] });
      await queryClient.invalidateQueries({ queryKey: ['settings'] });
      try {
        await refreshMe();
      } catch {
        // Best-effort session refresh.
      }
      showToast(t('settings.warehouseSaved'), 'success');
    },
    onError: (error) => setWarehouseError(errorText(error, t))
  });

  const verifyMutation = useMutation({
    mutationFn: async () => {
      const result = await api.GET('/api/v1/invoice-chains/verify', {
        params: {
          query: {
            branchId: verifyBranchId,
            series: verifySeries.trim().toUpperCase(),
            fiscalYear: verifyFiscalYear.trim()
          }
        }
      });
      return unwrap(result) as ChainVerificationResult;
    },
    onSuccess: () => setVerifyError(null),
    onError: (error) => setVerifyError(errorText(error, t))
  });

  if (!canManage) {
    return (
      <div className="page">
        <div className="alert alert--error">{t('settings.noPermission')}</div>
      </div>
    );
  }

  const saveProfile = (event: FormEvent) => {
    event.preventDefault();
    const problem = validateIdentity(identity, t) ?? validatePreferences(preferences, t);
    if (problem) {
      setProfileError(problem);
      return;
    }
    setProfileError(null);
    profileMutation.mutate();
  };

  const saveCbms = (event: FormEvent) => {
    event.preventDefault();
    if (!cbmsForm.endpointUrl.trim() || !cbmsForm.username.trim()) {
      setCbmsError(t('common.required'));
      return;
    }
    const hasPassword = cbmsQuery.data?.hasPassword ?? false;
    if (!hasPassword && !cbmsForm.password) {
      setCbmsError(t('common.required'));
      return;
    }
    setCbmsError(null);
    cbmsMutation.mutate({
      endpointUrl: cbmsForm.endpointUrl.trim(),
      username: cbmsForm.username.trim(),
      password: cbmsForm.password.length > 0 ? cbmsForm.password : null,
      isEnabled: cbmsForm.isEnabled
    });
  };

  const submitVerify = (event: FormEvent) => {
    event.preventDefault();
    if (!verifyBranchId || !verifySeries.trim() || !verifyFiscalYear.trim()) {
      setVerifyError(t('common.required'));
      return;
    }
    setVerifyError(null);
    verifyMutation.mutate();
  };

  const branches = branchesQuery.data ?? [];
  const warehouses = warehousesQuery.data ?? [];
  const branchName = (id: string) => branches.find((b) => b.id === id)?.name ?? id.slice(0, 8);
  const cbmsStatus = cbmsQuery.data;
  const verifyResult = verifyMutation.data;
  const broken = verifyResult?.firstBrokenRow ?? null;
  const warehouseBusy = createWarehouseMutation.isPending || updateWarehouseMutation.isPending;

  return (
    <div className="page">
      <header className="page__header">
        <div>
          <h1>{t('settings.title')}</h1>
          <p className="muted">{t('settings.subtitle')}</p>
        </div>
      </header>

      <section className="panel">
        <div className="panel__header"><h2>{t('settings.storeProfile')}</h2></div>
        {settingsQuery.isLoading ? (
          <div className="loading">{t('common.loading')}</div>
        ) : settingsQuery.error ? (
          <div className="alert alert--error">{errorText(settingsQuery.error, t)}</div>
        ) : (
          <form onSubmit={saveProfile} className="form-stack" noValidate>
            <h3>{t('setup.stepIdentity')}</h3>
            <p className="muted small">{t('setup.identityHint')}</p>
            <IdentityFields value={identity} onChange={setIdentity} />
            <h3>{t('setup.stepPreferences')}</h3>
            <p className="muted small">{t('setup.preferencesHint')}</p>
            <PreferencesFields value={preferences} onChange={setPreferences} />
            {profileError ? <div className="alert alert--error" role="alert">{profileError}</div> : null}
            <div className="form-actions">
              <button type="submit" className="btn btn--primary" disabled={profileMutation.isPending}>
                {profileMutation.isPending ? t('common.saving') : t('settings.saveSettings')}
              </button>
            </div>
          </form>
        )}
      </section>

      <section className="panel">
        <div className="panel__header panel__header--spread">
          <div>
            <h2>{t('settings.cbms')}</h2>
            <p className="muted small">{t('settings.cbmsSubtitle')}</p>
          </div>
          <div>
            {cbmsStatus?.id ? (
              <span className={`pill ${cbmsStatus.isEnabled ? 'pill--success' : 'pill--muted'}`}>
                {cbmsStatus.isEnabled ? t('settings.active') : t('settings.inactive')}
              </span>
            ) : (
              <span className="pill pill--muted">{t('settings.cbmsNotConfigured')}</span>
            )}
          </div>
        </div>
        {cbmsQuery.isLoading ? (
          <div className="loading">{t('common.loading')}</div>
        ) : cbmsQuery.error ? (
          <div className="alert alert--error">{errorText(cbmsQuery.error, t)}</div>
        ) : (
          <form onSubmit={saveCbms} className="form-stack" noValidate>
            <div className="form-grid">
              <label className="field field--wide">
                <span>{t('settings.cbmsEndpoint')} *</span>
                <input
                  value={cbmsForm.endpointUrl}
                  onChange={(e) => setCbmsForm({ ...cbmsForm, endpointUrl: e.target.value })}
                  maxLength={500}
                  placeholder="https://..."
                  required
                />
              </label>
              <label className="field">
                <span>{t('settings.cbmsUsername')} *</span>
                <input
                  value={cbmsForm.username}
                  onChange={(e) => setCbmsForm({ ...cbmsForm, username: e.target.value })}
                  maxLength={200}
                  autoComplete="off"
                  required
                />
              </label>
              <label className="field">
                <span>{t('settings.cbmsPassword')}{cbmsStatus?.hasPassword ? '' : ' *'}</span>
                <input
                  type="password"
                  value={cbmsForm.password}
                  onChange={(e) => setCbmsForm({ ...cbmsForm, password: e.target.value })}
                  maxLength={500}
                  autoComplete="new-password"
                  placeholder={cbmsStatus?.hasPassword ? t('settings.cbmsPasswordKeep') : ''}
                  required={!cbmsStatus?.hasPassword}
                />
              </label>
              <label className="field field--checkbox field--wide">
                <input
                  type="checkbox"
                  checked={cbmsForm.isEnabled}
                  onChange={(e) => setCbmsForm({ ...cbmsForm, isEnabled: e.target.checked })}
                />
                <span>{t('settings.cbmsEnabled')}</span>
              </label>
            </div>
            <div className="cbms-status muted small">
              <span>{cbmsStatus?.hasPassword ? t('settings.cbmsHasPassword') : t('settings.cbmsNoPassword')}</span>
              {cbmsStatus?.updatedAt ? (
                <span>
                  {' · '}
                  {t('settings.cbmsUpdated')}: {formatDateTime(cbmsStatus.updatedAt, locale)}
                </span>
              ) : null}
            </div>
            {cbmsError ? <div className="alert alert--error" role="alert">{cbmsError}</div> : null}
            <div className="form-actions">
              <button type="submit" className="btn btn--primary" disabled={cbmsMutation.isPending}>
                {cbmsMutation.isPending ? t('common.saving') : t('settings.cbmsSave')}
              </button>
            </div>
          </form>
        )}
      </section>

      <div className="detail-grid">
        <section className="panel">
          <div className="panel__header"><h2>{t('settings.branches')}</h2></div>
          {branchesQuery.isLoading ? (
            <div className="loading">{t('common.loading')}</div>
          ) : branchesQuery.error ? (
            <div className="alert alert--error">{errorText(branchesQuery.error, t)}</div>
          ) : branches.length === 0 ? (
            <p className="muted">{t('common.noData')}</p>
          ) : (
            <div className="table-wrap">
              <table className="table">
                <thead>
                  <tr>
                    <th>{t('settings.branchCode')}</th>
                    <th>{t('settings.branchName')}</th>
                    <th>{t('sync.status')}</th>
                  </tr>
                </thead>
                <tbody>
                  {branches.map((branch) => (
                    <tr key={branch.id}>
                      <td className="mono">{branch.code}</td>
                      <td>{branch.name}</td>
                      <td>
                        {branch.isDefault ? <span className="pill pill--info">{t('settings.default')}</span> : null}
                        <span className={`pill ${branch.isActive ? 'pill--success' : 'pill--muted'}`}>
                          {branch.isActive ? t('settings.active') : t('settings.inactive')}
                        </span>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>

        <section className="panel">
          <div className="panel__header"><h2>{t('settings.warehouses')}</h2></div>
          <form
            className="warehouse-add"
            onSubmit={(e) => {
              e.preventDefault();
              if (!newWarehouseName.trim() || !newWarehouseBranchId) {
                setWarehouseError(t('common.required'));
                return;
              }
              setWarehouseError(null);
              createWarehouseMutation.mutate();
            }}
          >
            <label className="field field--compact">
              <span>{t('settings.warehouseName')} *</span>
              <input
                value={newWarehouseName}
                onChange={(e) => setNewWarehouseName(e.target.value)}
                maxLength={200}
                required
              />
            </label>
            <label className="field field--compact">
              <span>{t('settings.warehouseBranch')} *</span>
              <select value={newWarehouseBranchId} onChange={(e) => setNewWarehouseBranchId(e.target.value)} required>
                {branches.map((branch) => (
                  <option key={branch.id} value={branch.id}>{branch.name}</option>
                ))}
              </select>
            </label>
            <label className="checkbox-inline">
              <input type="checkbox" checked={newWarehouseDefault} onChange={(e) => setNewWarehouseDefault(e.target.checked)} />
              <span>{t('settings.isDefault')}</span>
            </label>
            <button type="submit" className="btn btn--primary btn--small" disabled={warehouseBusy}>
              {t('settings.addWarehouse')}
            </button>
          </form>
          {warehouseError ? <div className="alert alert--error" role="alert">{warehouseError}</div> : null}
          {warehousesQuery.isLoading ? (
            <div className="loading">{t('common.loading')}</div>
          ) : warehousesQuery.error ? (
            <div className="alert alert--error">{errorText(warehousesQuery.error, t)}</div>
          ) : warehouses.length === 0 ? (
            <p className="muted">{t('common.noData')}</p>
          ) : (
            <div className="table-wrap">
              <table className="table">
                <thead>
                  <tr>
                    <th>{t('settings.warehouseName')}</th>
                    <th>{t('settings.warehouseBranch')}</th>
                    <th>{t('sync.status')}</th>
                    <th>{t('common.actions')}</th>
                  </tr>
                </thead>
                <tbody>
                  {warehouses.map((warehouse) => (
                    <WarehouseRow
                      key={warehouse.id}
                      warehouse={warehouse}
                      branchName={branchName(warehouse.branchId)}
                      busy={warehouseBusy}
                      onSave={(target, name) =>
                        updateWarehouseMutation.mutate({
                          id: target.id,
                          name,
                          isActive: target.isActive,
                          isDefault: target.isDefault
                        })
                      }
                      onToggleActive={(target) =>
                        updateWarehouseMutation.mutate({
                          id: target.id,
                          name: target.name,
                          isActive: !target.isActive,
                          isDefault: target.isDefault
                        })
                      }
                      onSetDefault={(target) =>
                        updateWarehouseMutation.mutate({
                          id: target.id,
                          name: target.name,
                          isActive: target.isActive,
                          isDefault: true
                        })
                      }
                    />
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>
      </div>

      <section className="panel">
        <div className="panel__header">
          <div>
            <h2>{t('settings.integrity')}</h2>
            <p className="muted small">{t('settings.integritySubtitle')}</p>
          </div>
        </div>
        <form className="filters filters--wrap" onSubmit={submitVerify}>
          <label className="field field--inline">
            <span>{t('settings.branch')}</span>
            <select value={verifyBranchId} onChange={(e) => setVerifyBranchId(e.target.value)}>
              <option value="">{t('settings.selectBranch')}</option>
              {branches.map((branch) => (
                <option key={branch.id} value={branch.id}>{branch.name} ({branch.code})</option>
              ))}
            </select>
          </label>
          <label className="field field--inline">
            <span>{t('settings.series')}</span>
            <input value={verifySeries} onChange={(e) => setVerifySeries(e.target.value.toUpperCase())} maxLength={10} />
          </label>
          <label className="field field--inline">
            <span>{t('settings.fiscalYear')}</span>
            <input
              value={verifyFiscalYear}
              onChange={(e) => setVerifyFiscalYear(e.target.value)}
              placeholder={t('settings.fiscalYearPlaceholder')}
              maxLength={20}
            />
          </label>
          <div className="filters__actions">
            <button type="submit" className="btn btn--primary btn--small" disabled={verifyMutation.isPending}>
              {verifyMutation.isPending ? t('settings.verifying') : t('settings.verify')}
            </button>
          </div>
        </form>
        {verifyError ? <div className="alert alert--error" role="alert">{verifyError}</div> : null}
        {verifyResult ? (
          verifyResult.isValid ? (
            <div className="alert alert--success">
              {t('settings.chainValid', { count: verifyResult.checkedCount })}
            </div>
          ) : (
            <div className="alert alert--error">
              <div>
                <strong>
                  {t('settings.chainInvalid', {
                    number: broken?.documentNumber ?? '-',
                    sequence: broken?.chainSequence ?? '-'
                  })}
                </strong>
              </div>
              <dl className="kv-grid kv-grid--compact">
                <div><dt>{t('settings.checkedCount')}</dt><dd>{verifyResult.checkedCount}</dd></div>
                <div><dt>{t('settings.reason')}</dt><dd>{broken?.reason ?? '-'}</dd></div>
                <div><dt>{t('settings.expected')}</dt><dd><code className="hash-code">{broken?.expectedValue ?? '-'}</code></dd></div>
                <div><dt>{t('settings.actual')}</dt><dd><code className="hash-code">{broken?.actualValue ?? '-'}</code></dd></div>
              </dl>
            </div>
          )
        ) : null}
      </section>
    </div>
  );
}
