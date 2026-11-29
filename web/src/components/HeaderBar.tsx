import { useTranslation } from 'react-i18next';
import { LogIn, LogOut, Radio, TrainFront, User as UserIcon } from 'lucide-react';
import { setAppLanguage } from '../i18n';
import type { SignalRStatus } from '../hooks/useMonitoringStream';
import type { UserProfileDto } from '../types/monitoring';

interface HeaderBarProps {
  connectionStatus: SignalRStatus;
  user: UserProfileDto | null;
  onOpenAuth: () => void;
  onLogout: () => void;
}

export function HeaderBar({ connectionStatus, user, onOpenAuth, onLogout }: HeaderBarProps) {
  const { t, i18n } = useTranslation();
  const currentLang = i18n.language === 'en' ? 'en' : 'tr';

  const statusConfig: Record<SignalRStatus, { dot: string; text: string; label: string }> = {
    connected: {
      dot: 'bg-emerald-400',
      text: 'text-emerald-200 bg-emerald-950/70 border-emerald-700/60',
      label: t('connection.connected'),
    },
    connecting: {
      dot: 'bg-sky-400 animate-pulse',
      text: 'text-sky-200 bg-sky-950/70 border-sky-700/60',
      label: t('connection.connecting'),
    },
    reconnecting: {
      dot: 'bg-amber-400 animate-pulse',
      text: 'text-amber-200 bg-amber-950/70 border-amber-700/60',
      label: t('connection.reconnecting'),
    },
    disconnected: {
      dot: 'bg-red-400',
      text: 'text-red-200 bg-red-950/70 border-red-700/60',
      label: t('connection.disconnected'),
    },
  };

  const status = statusConfig[connectionStatus];

  return (
    <header className="flex flex-wrap items-center justify-between gap-3 bg-slate-900 px-4 py-2.5 text-white shadow-md">
      <div className="flex items-center gap-3">
        <div className="flex h-9 w-9 items-center justify-center rounded-lg bg-blue-600/90 text-white shadow-inner">
          <TrainFront className="h-5 w-5" />
        </div>
        <div>
          <h1 className="text-sm font-semibold tracking-tight sm:text-base">{t('app.title')}</h1>
          <p className="text-xs text-slate-400">{t('app.subtitle')}</p>
        </div>
      </div>

      <div className="flex flex-wrap items-center gap-2.5">
        <div
          className={`inline-flex items-center gap-1.5 rounded-full border px-2.5 py-1 text-xs font-medium ${status.text}`}
        >
          <Radio className="h-3.5 w-3.5" />
          <span className={`h-2 w-2 rounded-full ${status.dot}`} />
          <span>{status.label}</span>
        </div>

        <div
          className="inline-flex overflow-hidden rounded-md border border-slate-700 bg-slate-800 text-xs font-semibold"
          role="group"
          aria-label="Language"
        >
          <button
            type="button"
            onClick={() => setAppLanguage('tr')}
            className={`px-2.5 py-1 transition ${
              currentLang === 'tr' ? 'bg-blue-600 text-white' : 'text-slate-300 hover:bg-slate-700'
            }`}
          >
            TR
          </button>
          <button
            type="button"
            onClick={() => setAppLanguage('en')}
            className={`px-2.5 py-1 transition ${
              currentLang === 'en' ? 'bg-blue-600 text-white' : 'text-slate-300 hover:bg-slate-700'
            }`}
          >
            EN
          </button>
        </div>

        {user ? (
          <div className="flex items-center gap-2 rounded-md border border-slate-700 bg-slate-800 px-2.5 py-1 text-xs">
            <UserIcon className="h-3.5 w-3.5 text-blue-400" />
            <span className="max-w-[140px] truncate font-medium text-slate-100" title={user.email}>
              {user.displayName}
            </span>
            <button
              type="button"
              onClick={onLogout}
              className="ml-1 inline-flex items-center gap-1 rounded bg-slate-700 px-2 py-0.5 text-slate-200 transition hover:bg-slate-600"
            >
              <LogOut className="h-3 w-3" />
              <span>{t('auth.signOut')}</span>
            </button>
          </div>
        ) : (
          <button
            type="button"
            onClick={onOpenAuth}
            className="inline-flex items-center gap-1.5 rounded-md border border-slate-700 bg-slate-800 px-3 py-1.5 text-xs font-medium text-slate-100 transition hover:bg-slate-700"
          >
            <LogIn className="h-3.5 w-3.5 text-blue-400" />
            <span>{t('auth.signIn')}</span>
          </button>
        )}
      </div>
    </header>
  );
}
