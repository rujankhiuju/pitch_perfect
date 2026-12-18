import { useEffect, useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { api, unwrap } from '../api/client';
import { errorText } from '../i18n/errorText';
import { Modal } from './Modal';

interface ReauthModalProps {
  open: boolean;
  actionLabel: string;
  onCancel: () => void;
  onAuthorized: (reauthToken: string) => void;
}

export function ReauthModal({ open, actionLabel, onCancel, onAuthorized }: ReauthModalProps) {
  const { t } = useTranslation();
  const [pin, setPin] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (open) {
      setPin('');
      setError(null);
      setBusy(false);
    }
  }, [open]);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (!pin.trim()) {
      setError(t('common.required'));
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const result = await api.POST('/api/v1/auth/verify-pin', { body: { pin } });
      const data = unwrap(result);
      onAuthorized(data.reauthToken);
    } catch (err) {
      setError(errorText(err, t));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal open={open} title={t('pos.reauthTitle')} onClose={onCancel} size="sm">
      <form onSubmit={submit} className="form-stack">
        <p>{t('pos.reauthDescription', { action: actionLabel })}</p>
        <label className="field">
          <span>{t('pos.pin')}</span>
          <input
            type="password"
            inputMode="numeric"
            autoComplete="off"
            value={pin}
            onChange={(e) => setPin(e.target.value)}
            maxLength={12}
            autoFocus
          />
        </label>
        {error ? <div className="alert alert--error" role="alert">{error}</div> : null}
        <div className="form-actions">
          <button type="button" className="btn btn--ghost" onClick={onCancel} disabled={busy}>
            {t('common.cancel')}
          </button>
          <button type="submit" className="btn btn--primary" disabled={busy}>
            {busy ? t('pos.pinSubmitting') : t('pos.pinSubmit')}
          </button>
        </div>
      </form>
    </Modal>
  );
}
