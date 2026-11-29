import { useCallback, useEffect, useMemo, useState } from 'react';
import { AuthModal } from './components/AuthModal';
import { DefectDetailPanel } from './components/DefectDetailPanel';
import { DefectListPanel } from './components/DefectListPanel';
import { HeaderBar } from './components/HeaderBar';
import { MarmarayMap } from './components/MarmarayMap';
import { TelemetryStrip } from './components/TelemetryStrip';
import { AuthProvider, useAuth } from './hooks/useAuth';
import { useMonitoringStream } from './hooks/useMonitoringStream';
import type { DefectSummaryDto } from './types/monitoring';

function Dashboard() {
  const { user, accessToken, logout } = useAuth();
  const { line, train, defects, diagnostics, connectionStatus, error } = useMonitoringStream(accessToken);

  const [selectedDefectId, setSelectedDefectId] = useState<string | null>(null);
  const [followTrain, setFollowTrain] = useState(false);
  const [focusTarget, setFocusTarget] = useState<{ lat: number; lon: number; seq: number } | null>(null);
  const [authModalOpen, setAuthModalOpen] = useState(false);

  const selectedDefect = useMemo(
    () => defects.find((d) => d.id === selectedDefectId) ?? null,
    [defects, selectedDefectId],
  );

  const handleSelectDefectById = useCallback(
    (id: string) => {
      setSelectedDefectId(id);
      const found = defects.find((d) => d.id === id);
      if (found) {
        setFollowTrain(false);
        setFocusTarget((prev) => ({ lat: found.lat, lon: found.lon, seq: (prev?.seq ?? 0) + 1 }));
      }
    },
    [defects],
  );

  const handleSelectDefect = useCallback((defect: DefectSummaryDto) => {
    setSelectedDefectId(defect.id);
    setFollowTrain(false);
    setFocusTarget((prev) => ({ lat: defect.lat, lon: defect.lon, seq: (prev?.seq ?? 0) + 1 }));
  }, []);

  const handleFocusOnMap = useCallback((lat: number, lon: number) => {
    setFollowTrain(false);
    setFocusTarget((prev) => ({ lat, lon, seq: (prev?.seq ?? 0) + 1 }));
  }, []);

  // Keep fit-line event clean inside App/Map
  useEffect(() => {
    const handler = () => setFocusTarget(null);
    window.addEventListener('dsrail:fit-line', handler);
    return () => window.removeEventListener('dsrail:fit-line', handler);
  }, []);

  return (
    <div className="flex h-screen flex-col overflow-hidden bg-slate-100">
      <HeaderBar
        connectionStatus={connectionStatus}
        user={user}
        onOpenAuth={() => setAuthModalOpen(true)}
        onLogout={() => void logout()}
      />

      <TelemetryStrip train={train} diagnostics={diagnostics} />

      {error && (
        <div className="border-b border-amber-200 bg-amber-50 px-4 py-1.5 text-xs text-amber-800">
          {error}
        </div>
      )}

      <main className="flex min-h-0 flex-1 flex-col lg:flex-row">
        <div className="flex min-h-0 flex-1 flex-col">
          <div className="min-h-[300px] flex-1">
            <MarmarayMap
              line={line}
              train={train}
              defects={defects}
              selectedDefectId={selectedDefectId}
              focusTarget={focusTarget}
              followTrain={followTrain}
              onToggleFollowTrain={() => setFollowTrain((v) => !v)}
              onSelectDefect={handleSelectDefectById}
            />
          </div>

          {selectedDefect && (
            <DefectDetailPanel
              selectedSummary={selectedDefect}
              accessToken={accessToken}
              onFocusOnMap={handleFocusOnMap}
              onClose={() => setSelectedDefectId(null)}
            />
          )}
        </div>

        <div className="h-[34vh] w-full shrink-0 lg:h-full lg:w-[360px] xl:w-[400px]">
          <DefectListPanel
            defects={defects}
            selectedDefectId={selectedDefectId}
            onSelectDefect={handleSelectDefect}
          />
        </div>
      </main>

      {authModalOpen && <AuthModal onClose={() => setAuthModalOpen(false)} />}
    </div>
  );
}

export default function App() {
  return (
    <AuthProvider>
      <Dashboard />
    </AuthProvider>
  );
}
