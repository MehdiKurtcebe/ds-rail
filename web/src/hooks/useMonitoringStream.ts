import { useCallback, useEffect, useRef, useState } from 'react';
import { HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';
import { api } from '../api/client';
import type {
  DefectSummaryDto,
  RailLineDto,
  SystemDiagnosticsDto,
  TrainStateDto,
} from '../types/monitoring';

export type SignalRStatus = 'connecting' | 'connected' | 'reconnecting' | 'disconnected';

interface MonitoringStreamState {
  line: RailLineDto | null;
  train: TrainStateDto | null;
  defects: DefectSummaryDto[];
  diagnostics: SystemDiagnosticsDto | null;
  connectionStatus: SignalRStatus;
  error: string | null;
}

/**
 * Connects to `/hubs/monitoring` over SignalR for live server-pushed updates (zero REST polling).
 * Fetches initial state once on mount and upon reconnection.
 */
export function useMonitoringStream(accessToken?: string | null): MonitoringStreamState {
  const [line, setLine] = useState<RailLineDto | null>(null);
  const [train, setTrain] = useState<TrainStateDto | null>(null);
  const [defects, setDefects] = useState<DefectSummaryDto[]>([]);
  const [diagnostics, setDiagnostics] = useState<SystemDiagnosticsDto | null>(null);
  const [connectionStatus, setConnectionStatus] = useState<SignalRStatus>('connecting');
  const [error, setError] = useState<string | null>(null);

  const tokenRef = useRef(accessToken);
  tokenRef.current = accessToken;

  const hydrateSnapshot = useCallback(async (): Promise<boolean> => {
    try {
      const token = tokenRef.current;
      const [lineData, trainData, defectList, diagData] = await Promise.all([
        api.getLine(token),
        api.getTrain(token),
        api.getDefects(token),
        api.getDiagnostics(token),
      ]);
      setLine(lineData);
      setTrain(trainData);
      setDefects(defectList);
      setDiagnostics(diagData);
      setError(null);
      return true;
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to load initial monitoring snapshot');
      return false;
    }
  }, []);

  useEffect(() => {
    let disposed = false;
    let hydrated = false;

    void hydrateSnapshot().then((ok) => {
      if (!disposed && ok) hydrated = true;
    });

    const connection = new HubConnectionBuilder()
      .withUrl('/hubs/monitoring', {
        accessTokenFactory: () => tokenRef.current ?? '',
      })
      .withAutomaticReconnect([0, 1000, 2000, 5000, 10000])
      .configureLogging(LogLevel.Warning)
      .build();

    connection.on('TrainUpdated', (payload: TrainStateDto) => {
      if (!disposed) setTrain(payload);
    });

    connection.on('DefectsUpdated', (payload: DefectSummaryDto[]) => {
      if (!disposed) setDefects(payload);
    });

    connection.on('DiagnosticsUpdated', (payload: SystemDiagnosticsDto) => {
      if (!disposed) setDiagnostics(payload);
    });

    connection.onreconnecting(() => {
      if (!disposed) setConnectionStatus('reconnecting');
    });

    connection.onreconnected(() => {
      if (!disposed) {
        setConnectionStatus('connected');
        void hydrateSnapshot().then((ok) => {
          if (!disposed && ok) hydrated = true;
        });
      }
    });

    connection.onclose(() => {
      if (!disposed) setConnectionStatus('disconnected');
    });

    let retryTimer: ReturnType<typeof setTimeout> | null = null;
    let attempt = 0;

    const start = async () => {
      try {
        setConnectionStatus(attempt === 0 ? 'connecting' : 'reconnecting');
        await connection.start();
        if (!disposed) {
          const wasRetry = attempt > 0;
          attempt = 0;
          setConnectionStatus('connected');
          setError(null);
          if (wasRetry || !hydrated) {
            void hydrateSnapshot().then((ok) => {
              if (!disposed && ok) hydrated = true;
            });
          }
        }
      } catch (err) {
        if (!disposed) {
          attempt += 1;
          setConnectionStatus('reconnecting');
          setError(err instanceof Error ? err.message : 'SignalR connection failed');
          const delayMs = Math.min(10000, 1500 * attempt);
          retryTimer = setTimeout(() => {
            if (!disposed) void start();
          }, delayMs);
        }
      }
    };

    void start();

    return () => {
      disposed = true;
      if (retryTimer !== null) {
        clearTimeout(retryTimer);
      }
      if (connection.state !== HubConnectionState.Disconnected) {
        void connection.stop();
      }
    };
  }, [hydrateSnapshot]);

  return { line, train, defects, diagnostics, connectionStatus, error };
}
