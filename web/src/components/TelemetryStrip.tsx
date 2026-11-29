import { useTranslation } from 'react-i18next';
import { Activity, Clock, Compass, Gauge, MapPin, Satellite, ShieldAlert } from 'lucide-react';
import type { SystemDiagnosticsDto, TrainStateDto } from '../types/monitoring';

interface TelemetryStripProps {
  train: TrainStateDto | null;
  diagnostics: SystemDiagnosticsDto | null;
}

function formatUtcTime(iso: string): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  return d.toISOString().replace('T', ' ').slice(0, 19) + 'Z';
}

export function TelemetryStrip({ train, diagnostics }: TelemetryStripProps) {
  const { t } = useTranslation();

  const isEstimate = train?.source === 'estimate';

  return (
    <section className="grid grid-cols-1 gap-2 border-b border-slate-200 bg-white px-4 py-2.5 lg:grid-cols-12">
      {/* Live Train Status */}
      <div className="flex flex-wrap items-center gap-x-5 gap-y-2 lg:col-span-8">
        {!train ? (
          <div className="flex items-center gap-2 text-sm text-slate-500">
            <Activity className="h-4 w-4 animate-pulse text-blue-500" />
            <span>{t('train.waiting')}</span>
          </div>
        ) : (
          <>
            <div className="flex items-center gap-2">
              <span
                className={`inline-flex items-center gap-1.5 rounded-full border px-2.5 py-0.5 text-xs font-semibold ${
                  isEstimate
                    ? 'border-amber-300 bg-amber-50 text-amber-800'
                    : 'border-emerald-300 bg-emerald-50 text-emerald-800'
                }`}
              >
                {isEstimate ? <ShieldAlert className="h-3.5 w-3.5" /> : <Satellite className="h-3.5 w-3.5" />}
                {isEstimate ? t('train.sourceEstimate') : t('train.sourceGps')}
              </span>
            </div>

            <div className="flex items-center gap-1.5 text-xs">
              <MapPin className="h-3.5 w-3.5 text-slate-400" />
              <span className="text-slate-500">{t('train.position')}:</span>
              <span className="font-mono font-semibold text-slate-900">
                {(train.chainageM / 1000).toFixed(2)} {t('common.km')}
              </span>
              <span className="font-mono text-[11px] text-slate-400">({train.chainageM.toFixed(0)} m)</span>
            </div>

            <div className="flex items-center gap-1.5 text-xs">
              <Gauge className="h-3.5 w-3.5 text-slate-400" />
              <span className="text-slate-500">{t('train.speed')}:</span>
              <span className="font-mono font-semibold text-slate-900">
                {train.speedKmh.toFixed(1)} {t('common.kmh')}
              </span>
            </div>

            <div className="flex items-center gap-1.5 text-xs">
              <Compass className="h-3.5 w-3.5 text-slate-400" />
              <span className="text-slate-500">{t('train.direction')}:</span>
              <span className="font-semibold text-blue-700">→ {train.direction}</span>
            </div>

            <div className="flex items-center gap-1.5 text-xs">
              <span className="text-slate-500">{t('train.uncertainty')}:</span>
              <span className={`font-mono font-semibold ${isEstimate ? 'text-amber-700' : 'text-emerald-700'}`}>
                ±{train.uncertaintyM.toFixed(1)} {t('common.m')}
              </span>
            </div>

            <div className="flex items-center gap-1.5 text-xs">
              <Clock className="h-3.5 w-3.5 text-slate-400" />
              <span className="font-mono text-slate-600">{formatUtcTime(train.timestampUtc)}</span>
            </div>
          </>
        )}
      </div>

      {/* Clock Sync & Ingestion Diagnostics */}
      <div className="flex flex-wrap items-center justify-start gap-x-4 gap-y-1 border-t border-slate-100 pt-2 text-xs text-slate-600 lg:col-span-4 lg:justify-end lg:border-t-0 lg:border-l lg:pt-0 lg:pl-4">
        {diagnostics && (
          <>
            <div className="flex items-center gap-1.5">
              <span className="text-slate-500">{t('diagnostics.clockSync')}:</span>
              <span
                className={`rounded px-1.5 py-0.5 text-[11px] font-semibold ${
                  diagnostics.isClockCalibrated
                    ? 'bg-emerald-100 text-emerald-800'
                    : 'bg-slate-100 text-slate-600'
                }`}
              >
                {diagnostics.isClockCalibrated ? t('diagnostics.calibrated') : t('diagnostics.pending')}
              </span>
              {diagnostics.isClockCalibrated && (
                <span className="font-mono text-[11px] text-slate-800">
                  {diagnostics.clockOffsetSeconds >= 0 ? '+' : ''}
                  {diagnostics.clockOffsetSeconds.toFixed(2)} {t('common.sec')} ({diagnostics.clockDriftPpm >= 0 ? '+' : ''}
                  {diagnostics.clockDriftPpm.toFixed(0)} {t('common.ppm')})
                </span>
              )}
            </div>

            <div className="flex items-center gap-2 font-mono text-[11px] text-slate-500">
              <span>
                GPS: <strong className="text-slate-800">{diagnostics.gpsRecordsIngested.toLocaleString()}</strong>
              </span>
              <span>
                RAIL: <strong className="text-slate-800">{diagnostics.railRecordsIngested.toLocaleString()}</strong>
              </span>
            </div>
          </>
        )}
      </div>
    </section>
  );
}
