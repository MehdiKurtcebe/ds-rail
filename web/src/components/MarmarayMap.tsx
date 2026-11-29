import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import L from 'leaflet';
import {
  Circle,
  CircleMarker,
  MapContainer,
  Marker,
  Polyline,
  TileLayer,
  Tooltip,
  useMap,
} from 'react-leaflet';
import { Crosshair, Maximize2 } from 'lucide-react';
import {
  getConfidenceColors,
  type DefectSummaryDto,
  type RailLineDto,
  type TrainStateDto,
} from '../types/monitoring';

interface MarmarayMapProps {
  line: RailLineDto | null;
  train: TrainStateDto | null;
  defects: DefectSummaryDto[];
  selectedDefectId: string | null;
  focusTarget: { lat: number; lon: number; seq: number } | null;
  followTrain: boolean;
  onToggleFollowTrain: () => void;
  onSelectDefect: (id: string) => void;
}

const ISTANBUL_CENTER: [number, number] = [40.96, 29.04];
const EARTH_RADIUS_M = 6371008.8;

function haversineM(a: [number, number], b: [number, number]): number {
  const rad = Math.PI / 180;
  const p1 = a[0] * rad;
  const p2 = b[0] * rad;
  const dp = p2 - p1;
  const dl = (b[1] - a[1]) * rad;
  const h = Math.sin(dp / 2) ** 2 + Math.cos(p1) * Math.cos(p2) * Math.sin(dl / 2) ** 2;
  return 2 * EARTH_RADIUS_M * Math.asin(Math.sqrt(Math.min(1, h)));
}

function buildTunnelPolylines(line: RailLineDto | null): [number, number][][] {
  if (!line || line.track.length < 2 || line.tunnels.length === 0) return [];

  const cumulative: number[] = [0];
  for (let i = 1; i < line.track.length; i++) {
    cumulative.push(cumulative[i - 1] + haversineM(line.track[i - 1], line.track[i]));
  }

  return line.tunnels
    .map((tunnel) => {
      const seg: [number, number][] = [];
      for (let i = 0; i < line.track.length; i++) {
        if (cumulative[i] >= tunnel.fromM && cumulative[i] <= tunnel.toM) {
          seg.push(line.track[i]);
        }
      }
      return seg;
    })
    .filter((pts) => pts.length >= 2);
}

function createTrainIcon(isEstimate: boolean): L.DivIcon {
  const ringColor = isEstimate ? 'border-amber-500 border-dashed' : 'border-emerald-500';
  const dotColor = isEstimate ? 'bg-amber-500' : 'bg-emerald-600';

  return L.divIcon({
    className: '',
    iconSize: [28, 28],
    iconAnchor: [14, 14],
    html: `
      <div style="position:relative;width:28px;height:28px;display:flex;align-items:center;justify-content:center;">
        <span class="train-pulse-ring ${dotColor}" style="position:absolute;width:26px;height:26px;border-radius:9999px;opacity:0.35;"></span>
        <span class="${dotColor} ${ringColor}" style="position:relative;width:18px;height:18px;border-radius:9999px;border-width:3px;box-shadow:0 2px 6px rgba(0,0,0,0.45);outline:2px solid white;"></span>
      </div>
    `,
  });
}

function MapCameraController({
  line,
  train,
  followTrain,
  focusTarget,
  fitTrigger,
}: {
  line: RailLineDto | null;
  train: TrainStateDto | null;
  followTrain: boolean;
  focusTarget: { lat: number; lon: number; seq: number } | null;
  fitTrigger: number;
}) {
  const map = useMap();

  useEffect(() => {
    if (!line || line.track.length < 2) return;
    const bounds = L.latLngBounds(line.track.map(([lat, lon]) => L.latLng(lat, lon)));
    map.fitBounds(bounds, { padding: [28, 28] });
  }, [line, fitTrigger, map]);

  useEffect(() => {
    if (!focusTarget) return;
    map.setView([focusTarget.lat, focusTarget.lon], Math.max(map.getZoom(), 14), { animate: true });
  }, [focusTarget, map]);

  useEffect(() => {
    if (!followTrain || !train) return;
    map.panTo([train.lat, train.lon], { animate: true, duration: 0.25 });
  }, [followTrain, train, map]);

  return null;
}

export function MarmarayMap({
  line,
  train,
  defects,
  selectedDefectId,
  focusTarget,
  followTrain,
  onToggleFollowTrain,
  onSelectDefect,
}: MarmarayMapProps) {
  const { t } = useTranslation();

  const tunnelPolylines = useMemo(() => buildTunnelPolylines(line), [line]);
  const gpsIcon = useMemo(() => createTrainIcon(false), []);
  const estimateIcon = useMemo(() => createTrainIcon(true), []);

  const [fitTrigger, setFitTrigger] = useState(0);

  const isEstimate = train?.source === 'estimate';

  return (
    <div className="relative h-full w-full overflow-hidden bg-slate-200">
      <MapContainer center={ISTANBUL_CENTER} zoom={11} scrollWheelZoom className="h-full w-full">
        <TileLayer
          attribution='&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors &copy; CARTO'
          url="https://{s}.basemaps.cartocdn.com/light_all/{z}/{x}/{y}{r}.png"
        />

        <MapCameraController
          line={line}
          train={train}
          followTrain={followTrain}
          focusTarget={focusTarget}
          fitTrigger={fitTrigger}
        />

        {/* Marmaray Main Track */}
        {line && (
          <Polyline
            positions={line.track}
            pathOptions={{ color: '#2563eb', weight: 4, opacity: 0.85 }}
          />
        )}

        {/* Tunnel Sections (highlighted dashed indigo, including 12.4 km Bosphorus Tube) */}
        {tunnelPolylines.map((positions, idx) => (
          <Polyline
            key={idx}
            positions={positions}
            pathOptions={{
              color: '#7c3aed',
              weight: 6,
              opacity: 0.9,
              dashArray: '8 6',
            }}
          />
        ))}

        {/* 43 Marmaray Stations */}
        {line?.stations.map((station) => (
          <CircleMarker
            key={station.index}
            center={[station.lat, station.lon]}
            radius={4}
            pathOptions={{
              color: '#1e3a8a',
              weight: 1.5,
              fillColor: '#ffffff',
              fillOpacity: 1,
            }}
          >
            <Tooltip direction="top" offset={[0, -4]}>
              <div className="text-xs">
                <div className="font-semibold">{station.name}</div>
                <div className="font-mono text-slate-500">
                  {(station.chainageM / 1000).toFixed(2)} {t('common.km')}
                </div>
              </div>
            </Tooltip>
          </CircleMarker>
        ))}

        {/* Confirmed Rail Defects colored by confidence */}
        {defects.map((defect) => {
          const colors = getConfidenceColors(defect.confidence);
          const isSelected = defect.id === selectedDefectId;
          return (
            <CircleMarker
              key={defect.id}
              center={[defect.lat, defect.lon]}
              radius={isSelected ? 10 : 7}
              pathOptions={{
                color: isSelected ? '#0f172a' : colors.stroke,
                weight: isSelected ? 3 : 2,
                fillColor: colors.fill,
                fillOpacity: 0.92,
              }}
              eventHandlers={{
                click: () => onSelectDefect(defect.id),
              }}
            >
              <Tooltip direction="top" offset={[0, -6]}>
                <div className="text-xs">
                  <div className="font-semibold">
                    {(defect.chainageM / 1000).toFixed(3)} {t('common.km')}
                  </div>
                  <div>
                    {t('defects.confidence')}: <strong>{Math.round(defect.confidence * 100)}%</strong> ·{' '}
                    {t('defects.passes', { count: defect.passCount })}
                  </div>
                </div>
              </Tooltip>
            </CircleMarker>
          );
        })}

        {/* Live Train Marker + Uncertainty Halo */}
        {train && (
          <>
            <Circle
              center={[train.lat, train.lon]}
              radius={Math.max(train.uncertaintyM, 10)}
              pathOptions={{
                color: isEstimate ? '#d97706' : '#059669',
                weight: 1.5,
                dashArray: isEstimate ? '5 5' : undefined,
                fillColor: isEstimate ? '#f59e0b' : '#10b981',
                fillOpacity: 0.2,
              }}
            />
            <Marker
              position={[train.lat, train.lon]}
              icon={isEstimate ? estimateIcon : gpsIcon}
              zIndexOffset={1000}
            >
              <Tooltip direction="top" offset={[0, -12]}>
                <div className="text-xs">
                  <div className="font-semibold">
                    → {train.direction} · {train.speedKmh.toFixed(1)} {t('common.kmh')}
                  </div>
                  <div>
                    {isEstimate ? t('train.sourceEstimate') : t('train.sourceGps')} (±
                    {train.uncertaintyM.toFixed(1)} m)
                  </div>
                  <div className="font-mono text-slate-500">
                    {(train.chainageM / 1000).toFixed(2)} {t('common.km')}
                  </div>
                </div>
              </Tooltip>
            </Marker>
          </>
        )}
      </MapContainer>

      {/* Top-right Map Controls */}
      <div className="pointer-events-auto absolute top-3 right-3 z-[400] flex flex-col gap-2">
        <button
          type="button"
          onClick={onToggleFollowTrain}
          disabled={!train}
          className={`inline-flex items-center gap-1.5 rounded-md border px-3 py-1.5 text-xs font-semibold shadow-sm transition disabled:opacity-50 ${
            followTrain
              ? 'border-blue-600 bg-blue-600 text-white'
              : 'border-slate-300 bg-white/95 text-slate-700 hover:bg-slate-50'
          }`}
        >
          <Crosshair className="h-3.5 w-3.5" />
          <span>{followTrain ? t('train.following') : t('train.follow')}</span>
        </button>

        {line && (
          <button
            type="button"
            onClick={() => {
              if (followTrain) onToggleFollowTrain();
              setFitTrigger((n) => n + 1);
              window.dispatchEvent(new CustomEvent('dsrail:fit-line'));
            }}
            className="inline-flex items-center gap-1.5 rounded-md border border-slate-300 bg-white/95 px-3 py-1.5 text-xs font-semibold text-slate-700 shadow-sm transition hover:bg-slate-50"
          >
            <Maximize2 className="h-3.5 w-3.5" />
            <span>{t('map.fitTrack')}</span>
          </button>
        )}
      </div>

      {/* Bottom-left Compact Operational Legend */}
      <div className="pointer-events-auto absolute bottom-4 left-3 z-[400] rounded-lg border border-slate-200 bg-white/95 p-2.5 text-[11px] shadow-md backdrop-blur-xs">
        <div className="mb-1.5 font-semibold text-slate-800">{t('map.legend')}</div>
        <div className="grid grid-cols-2 gap-x-4 gap-y-1 text-slate-700">
          <div className="flex items-center gap-1.5">
            <span className="inline-block h-1 w-4 rounded bg-blue-600" />
            <span>{t('map.track')}</span>
          </div>
          <div className="flex items-center gap-1.5">
            <span className="inline-block h-0.5 w-4 border-t-2 border-dashed border-violet-600" />
            <span>{t('map.tunnel')}</span>
          </div>
          <div className="flex items-center gap-1.5">
            <span className="inline-block h-2.5 w-2.5 rounded-full bg-emerald-600 ring-2 ring-white" />
            <span>{t('map.trainGps')}</span>
          </div>
          <div className="flex items-center gap-1.5">
            <span className="inline-block h-2.5 w-2.5 rounded-full border border-dashed border-amber-700 bg-amber-500" />
            <span>{t('map.trainEstimate')}</span>
          </div>
          <div className="flex items-center gap-1.5">
            <span className="inline-block h-2.5 w-2.5 rounded-full bg-red-600" />
            <span>{t('map.confidenceHigh')}</span>
          </div>
          <div className="flex items-center gap-1.5">
            <span className="inline-block h-2.5 w-2.5 rounded-full bg-orange-600" />
            <span>{t('map.confidenceMedium')}</span>
          </div>
          <div className="flex items-center gap-1.5">
            <span className="inline-block h-2.5 w-2.5 rounded-full bg-amber-500" />
            <span>{t('map.confidenceLow')}</span>
          </div>
          <div className="flex items-center gap-1.5">
            <span className="inline-block h-2.5 w-2.5 rounded-full border border-blue-900 bg-white" />
            <span>{t('map.station')}</span>
          </div>
        </div>
      </div>
    </div>
  );
}
