import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { AlertTriangle, ArrowUpDown, ChevronRight } from 'lucide-react';
import { getConfidenceColors, type DefectSummaryDto } from '../types/monitoring';

interface DefectListPanelProps {
  defects: DefectSummaryDto[];
  selectedDefectId: string | null;
  onSelectDefect: (defect: DefectSummaryDto) => void;
}

type FilterMode = 'all' | 'high' | 'medium';
type SortMode = 'chainage' | 'confidence';

function formatShortTime(iso: string): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  return d.toISOString().slice(11, 19) + 'Z';
}

export function DefectListPanel({ defects, selectedDefectId, onSelectDefect }: DefectListPanelProps) {
  const { t } = useTranslation();
  const [filter, setFilter] = useState<FilterMode>('all');
  const [sortBy, setSortBy] = useState<SortMode>('chainage');

  const visibleDefects = useMemo(() => {
    const filtered = defects.filter((d) => {
      if (filter === 'high') return d.confidence >= 0.85;
      if (filter === 'medium') return d.confidence >= 0.65;
      return true;
    });

    return [...filtered].sort((a, b) =>
      sortBy === 'chainage' ? a.chainageM - b.chainageM : b.confidence - a.confidence,
    );
  }, [defects, filter, sortBy]);

  return (
    <aside className="flex h-full flex-col border-l border-slate-200 bg-white">
      <div className="border-b border-slate-200 px-4 py-3">
        <div className="flex items-center justify-between gap-2">
          <div className="flex items-center gap-2">
            <AlertTriangle className="h-4 w-4 text-red-600" />
            <h2 className="text-sm font-semibold text-slate-900">{t('defects.title')}</h2>
          </div>
          <span className="rounded-full bg-slate-100 px-2 py-0.5 font-mono text-xs font-semibold text-slate-700">
            {visibleDefects.length}
          </span>
        </div>

        <div className="mt-2.5 flex flex-wrap items-center justify-between gap-2">
          <div className="inline-flex rounded-md border border-slate-200 bg-slate-50 p-0.5 text-[11px] font-medium">
            {(['all', 'high', 'medium'] as const).map((mode) => (
              <button
                key={mode}
                type="button"
                onClick={() => setFilter(mode)}
                className={`rounded px-2 py-1 transition ${
                  filter === mode
                    ? 'bg-white text-slate-900 shadow-xs'
                    : 'text-slate-600 hover:text-slate-900'
                }`}
              >
                {mode === 'all'
                  ? t('defects.filterAll')
                  : mode === 'high'
                    ? t('defects.filterHigh')
                    : t('defects.filterMedium')}
              </button>
            ))}
          </div>

          <button
            type="button"
            onClick={() => setSortBy((s) => (s === 'chainage' ? 'confidence' : 'chainage'))}
            className="inline-flex items-center gap-1 rounded-md border border-slate-200 px-2 py-1 text-[11px] font-medium text-slate-600 transition hover:bg-slate-50 hover:text-slate-900"
          >
            <ArrowUpDown className="h-3 w-3" />
            <span>{sortBy === 'chainage' ? t('defects.sortChainage') : t('defects.sortConfidence')}</span>
          </button>
        </div>
      </div>

      <div className="flex-1 overflow-y-auto">
        {visibleDefects.length === 0 ? (
          <div className="p-6 text-center text-xs leading-relaxed text-slate-500">{t('defects.empty')}</div>
        ) : (
          <ul className="divide-y divide-slate-100">
            {visibleDefects.map((defect) => {
              const colors = getConfidenceColors(defect.confidence);
              const selected = defect.id === selectedDefectId;

              return (
                <li key={defect.id}>
                  <button
                    type="button"
                    onClick={() => onSelectDefect(defect)}
                    className={`flex w-full items-center justify-between gap-2 px-4 py-3 text-left transition ${
                      selected ? 'bg-blue-50/90' : 'hover:bg-slate-50'
                    }`}
                  >
                    <div className="min-w-0 flex-1">
                      <div className="flex items-center gap-2">
                        <span
                          className="h-2.5 w-2.5 shrink-0 rounded-full"
                          style={{ backgroundColor: colors.fill }}
                        />
                        <span className="font-mono text-sm font-semibold text-slate-900">
                          {(defect.chainageM / 1000).toFixed(3)} {t('common.km')}
                        </span>
                        <span
                          className={`rounded-full border px-2 py-0.5 text-[11px] font-semibold ${colors.badgeClass}`}
                        >
                          {Math.round(defect.confidence * 100)}%
                        </span>
                      </div>

                      <div className="mt-1 flex items-center gap-3 text-[11px] text-slate-500">
                        <span className="font-medium text-slate-700">
                          {t('defects.passes', { count: defect.passCount })}
                        </span>
                        <span className="font-mono">{defect.chainageM.toFixed(1)} m</span>
                        <span className="font-mono">{formatShortTime(defect.lastSeenUtc)}</span>
                      </div>
                    </div>

                    <ChevronRight
                      className={`h-4 w-4 shrink-0 ${selected ? 'text-blue-600' : 'text-slate-300'}`}
                    />
                  </button>
                </li>
              );
            })}
          </ul>
        )}
      </div>
    </aside>
  );
}
