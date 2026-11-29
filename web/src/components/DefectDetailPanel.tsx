import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Crosshair, Loader2, X, Zap } from 'lucide-react';
import { api } from '../api/client';
import {
  getConfidenceColors,
  type DefectDetailDto,
  type DefectSummaryDto,
} from '../types/monitoring';

interface DefectDetailPanelProps {
  selectedSummary: DefectSummaryDto;
  accessToken: string | null;
  onFocusOnMap: (lat: number, lon: number) => void;
  onClose: () => void;
}

function formatUtc(iso: string): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  return d.toISOString().replace('T', ' ').slice(0, 19) + 'Z';
}

export function DefectDetailPanel({
  selectedSummary,
  accessToken,
  onFocusOnMap,
  onClose,
}: DefectDetailPanelProps) {
  const { t } = useTranslation();
  const [detail, setDetail] = useState<DefectDetailDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  // Re-fetch details only when user selects a different defect OR SignalR pushes a newer pass/lastSeenUtc
  useEffect(() => {
    let active = true;
    setLoading(true);
    setError(null);

    api
      .getDefectDetail(selectedSummary.id, accessToken)
      .then((res) => {
        if (active) setDetail(res);
      })
      .catch((err: unknown) => {
        if (active) setError(err instanceof Error ? err.message : t('common.errorGeneric'));
      })
      .finally(() => {
        if (active) setLoading(false);
      });

    return () => {
      active = false;
    };
  }, [selectedSummary.id, selectedSummary.passCount, selectedSummary.lastSeenUtc, accessToken, t]);

  const colors = getConfidenceColors(selectedSummary.confidence);

  return (
    <section className="flex max-h-[38vh] flex-col border-t border-slate-300 bg-white shadow-lg">
      {/* Header */}
      <div className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-200 bg-slate-50 px-4 py-2.5">
        <div className="flex flex-wrap items-center gap-3">
          <h3 className="text-sm font-semibold text-slate-900">{t('defects.detailTitle')}</h3>
          <span className="font-mono text-sm font-bold text-slate-800">
            {(selectedSummary.chainageM / 1000).toFixed(3)} {t('common.km')}
          </span>
          <span className={`rounded-full border px-2 py-0.5 text-xs font-semibold ${colors.badgeClass}`}>
            {t('defects.confidence')}: {Math.round(selectedSummary.confidence * 100)}%
          </span>
          <span className="rounded-full bg-slate-200 px-2 py-0.5 text-xs font-semibold text-slate-700">
            {t('defects.passes', { count: selectedSummary.passCount })}
          </span>
          <span className="hidden font-mono text-xs text-slate-500 sm:inline">
            {selectedSummary.lat.toFixed(6)}, {selectedSummary.lon.toFixed(6)}
          </span>
        </div>

        <div className="flex items-center gap-2">
          <button
            type="button"
            onClick={() => onFocusOnMap(selectedSummary.lat, selectedSummary.lon)}
            className="inline-flex items-center gap-1 rounded-md border border-slate-300 bg-white px-2.5 py-1 text-xs font-medium text-slate-700 transition hover:bg-slate-100"
          >
            <Crosshair className="h-3.5 w-3.5 text-blue-600" />
            <span>{t('defects.focusMap')}</span>
          </button>
          <button
            type="button"
            onClick={onClose}
            aria-label={t('defects.close')}
            className="rounded-md p-1 text-slate-500 transition hover:bg-slate-200 hover:text-slate-900"
          >
            <X className="h-4 w-4" />
          </button>
        </div>
      </div>

      {/* Metadata strip + Measurements table */}
      <div className="flex-1 overflow-auto px-4 py-2.5">
        <div className="mb-2 flex flex-wrap items-center gap-x-6 gap-y-1 text-xs text-slate-600">
          <span>
            {t('defects.firstSeen')}: <strong className="font-mono text-slate-800">{formatUtc(selectedSummary.firstSeenUtc)}</strong>
          </span>
          <span>
            {t('defects.lastSeen')}: <strong className="font-mono text-slate-800">{formatUtc(selectedSummary.lastSeenUtc)}</strong>
          </span>
          {detail && (
            <span className="font-semibold text-slate-800">
              {t('defects.measurementsCount', { count: detail.measurements.length })}
            </span>
          )}
        </div>

        {loading && !detail ? (
          <div className="flex items-center gap-2 py-4 text-xs text-slate-500">
            <Loader2 className="h-4 w-4 animate-spin text-blue-600" />
            <span>{t('defects.loadingDetail')}</span>
          </div>
        ) : error ? (
          <div className="rounded-md border border-red-200 bg-red-50 px-3 py-2 text-xs text-red-700">
            {error}
          </div>
        ) : (
          detail && (
            <div className="overflow-x-auto">
              <table className="min-w-full border-collapse text-left text-xs">
                <thead>
                  <tr className="border-b border-slate-200 text-[11px] font-semibold text-slate-500 uppercase">
                    <th className="py-1.5 pr-3">{t('defects.colTime')}</th>
                    <th className="py-1.5 pr-3">{t('defects.colDirection')}</th>
                    <th className="py-1.5 pr-3">{t('defects.colSpeed')}</th>
                    <th className="py-1.5 pr-3">{t('defects.colChainage')}</th>
                    <th className="py-1.5 pr-3">{t('defects.colSource')}</th>
                    <th className="py-1.5 pr-3">{t('defects.colPeakZ')}</th>
                    <th className="py-1.5 pr-3">{t('defects.colMicroRms')}</th>
                    <th className="py-1.5 pr-3">{t('defects.colRmsZ')}</th>
                    <th className="py-1.5">{t('defects.colScore')}</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-100 font-mono">
                  {detail.measurements.map((m) => (
                    <tr key={m.id} className="hover:bg-slate-50">
                      <td className="py-1.5 pr-3 whitespace-nowrap text-slate-700">{formatUtc(m.impactTimeUtc)}</td>
                      <td className="py-1.5 pr-3 font-sans font-medium text-blue-700">→ {m.direction}</td>
                      <td className="py-1.5 pr-3 whitespace-nowrap">
                        {m.speedKmh.toFixed(1)} {t('common.kmh')}
                      </td>
                      <td className="py-1.5 pr-3 whitespace-nowrap">
                        {(m.estimatedChainageM / 1000).toFixed(3)} km{' '}
                        <span className="text-slate-400">(±{m.positionUncertaintyM.toFixed(0)}m)</span>
                      </td>
                      <td className="py-1.5 pr-3 font-sans">
                        <span
                          className={`rounded px-1.5 py-0.5 text-[10px] font-semibold ${
                            m.positionSource === 'estimate'
                              ? 'bg-amber-100 text-amber-800'
                              : 'bg-emerald-100 text-emerald-800'
                          }`}
                        >
                          {m.positionSource === 'estimate' ? t('train.sourceEstimate') : t('train.sourceGps')}
                        </span>
                      </td>
                      <td className="py-1.5 pr-3 whitespace-nowrap">
                        <span className="font-semibold text-slate-900">{m.peakRawZ.toLocaleString()}</span>
                        {m.isSaturated && (
                          <span
                            title={t('defects.saturated')}
                            className="ml-1 inline-flex items-center rounded bg-red-100 px-1 py-0.5 font-sans text-[10px] font-semibold text-red-700"
                          >
                            <Zap className="mr-0.5 h-2.5 w-2.5" />
                            CLIP
                          </span>
                        )}
                      </td>
                      <td className="py-1.5 pr-3">{m.maxMicroRmsZ.toFixed(3)} g</td>
                      <td className="py-1.5 pr-3">{m.rmsZ.toFixed(4)} g</td>
                      <td className="py-1.5 font-semibold text-slate-800">{m.impactScore.toFixed(2)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )
        )}
      </div>
    </section>
  );
}
