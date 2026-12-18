import { useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, useLocation, useNavigate } from 'react-router-dom';
import { useAuth } from '../auth/AuthContext';
import { errorText } from '../i18n/errorText';

export function LoginPage() {
  const { t, i18n } = useTranslation();
  const { session, ready, login } = useAuth();
  const navigate = useNavigate();
  const location = useLocation();
  const [organizationSlug, setOrganizationSlug] = useState('');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  if (ready && session) {
    return <Navigate to={session.setupRequired ? '/setup' : '/'} replace />;
  }

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (!organizationSlug.trim() || !email.trim() || !password) {
      setError(t('common.required'));
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const response = await login({
        organizationSlug: organizationSlug.trim().toLowerCase(),
        email: email.trim(),
        password
      });
      const from = (location.state as { from?: string } | null)?.from;
      navigate(response.setupRequired ? '/setup' : from && from !== '/login' ? from : '/', { replace: true });
    } catch (err) {
      setError(errorText(err, t));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="auth-page">
      <div className="auth-page__toolbar">
        <select
          aria-label={t('common.language')}
          value={i18n.language.startsWith('ne') ? 'ne' : 'en'}
          onChange={(e) => void i18n.changeLanguage(e.target.value)}
        >
          <option value="en">{t('common.english')}</option>
          <option value="ne">{t('common.nepali')}</option>
        </select>
      </div>
      <div className="auth-card">
        <div className="auth-card__brand">
          <div className="auth-card__logo" aria-hidden="true">I</div>
          <div>
            <h1>{t('app.name')}</h1>
            <p>{t('app.tagline')}</p>
          </div>
        </div>
        <h2>{t('auth.title')}</h2>
        <p className="muted">{t('auth.subtitle')}</p>
        <form onSubmit={submit} className="form-stack">
          <label className="field">
            <span>{t('auth.organizationSlug')}</span>
            <input
              value={organizationSlug}
              onChange={(e) => setOrganizationSlug(e.target.value)}
              autoComplete="organization"
              autoCapitalize="none"
              spellCheck={false}
              required
              autoFocus
            />
          </label>
          <label className="field">
            <span>{t('auth.email')}</span>
            <input
              type="email"
              value={email}
              onChange={(e) => setEmail(e.target.value)}
              autoComplete="username"
              required
            />
          </label>
          <label className="field">
            <span>{t('auth.password')}</span>
            <input
              type="password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              autoComplete="current-password"
              required
            />
          </label>
          {error ? <div className="alert alert--error" role="alert">{error}</div> : null}
          <button type="submit" className="btn btn--primary btn--block" disabled={busy}>
            {busy ? t('auth.signingIn') : t('auth.signIn')}
          </button>
          {typeof navigator !== 'undefined' && !navigator.onLine ? (
            <p className="muted small">{t('auth.deviceOfflineHint')}</p>
          ) : null}
        </form>
      </div>
    </div>
  );
}
