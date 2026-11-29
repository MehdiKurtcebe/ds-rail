export interface TrainStateDto {
  timestampUtc: string;
  chainageM: number;
  lat: number;
  lon: number;
  speedKmh: number;
  direction: 'Gebze' | 'Halkalı' | string;
  source: 'gps' | 'estimate' | string;
  uncertaintyM: number;
}

export interface DefectSummaryDto {
  id: string;
  chainageM: number;
  lat: number;
  lon: number;
  confidence: number;
  passCount: number;
  firstSeenUtc: string;
  lastSeenUtc: string;
}

export interface DefectMeasurementDto {
  id: string;
  railRecordId: number;
  impactTimeUtc: string;
  estimatedChainageM: number;
  positionUncertaintyM: number;
  positionSource: 'gps' | 'estimate' | string;
  direction: 'Gebze' | 'Halkalı' | string;
  speedKmh: number;
  sessionId: number;
  passKey: string;
  peakRawZ: number;
  maxMicroRmsZ: number;
  rmsZ: number;
  impactScore: number;
  isSaturated: boolean;
}

export interface DefectDetailDto extends DefectSummaryDto {
  measurements: DefectMeasurementDto[];
}

export interface StationDto {
  index: number;
  name: string;
  chainageM: number;
  lat: number;
  lon: number;
}

export interface TunnelSectionDto {
  fromM: number;
  toM: number;
  lengthM: number;
}

export interface RailLineDto {
  name: string;
  reference: string;
  attribution: string;
  lengthM: number;
  track: [number, number][];
  stations: StationDto[];
  tunnels: TunnelSectionDto[];
}

export interface SystemDiagnosticsDto {
  isClockCalibrated: boolean;
  clockOffsetSeconds: number;
  clockDriftPpm: number;
  clockConfidence: number;
  clockSampleCount: number;
  gpsRecordsIngested: number;
  railRecordsIngested: number;
  gpsQueueDepth: number;
  railQueueDepth: number;
  confirmedDefectCount: number;
  candidateClusterCount: number;
  lastGpsUtc: string | null;
  lastRailUtc: string | null;
}

export interface UserProfileDto {
  id: string;
  email: string;
  displayName: string;
  createdAtUtc: string;
}

export interface AuthResponseDto {
  accessToken: string;
  accessTokenExpiresAtUtc: string;
  refreshToken: string;
  refreshTokenExpiresAtUtc: string;
  user: UserProfileDto;
}

export interface ProblemDetailsDto {
  title?: string;
  detail?: string;
  status?: number;
  errors?: Record<string, string[]>;
}

export type ConfidenceTier = 'high' | 'medium' | 'low';

export function getConfidenceTier(confidence: number): ConfidenceTier {
  if (confidence >= 0.85) return 'high';
  if (confidence >= 0.65) return 'medium';
  return 'low';
}

export function getConfidenceColors(confidence: number): {
  fill: string;
  stroke: string;
  badgeClass: string;
} {
  const tier = getConfidenceTier(confidence);
  if (tier === 'high') {
    return {
      fill: '#dc2626',
      stroke: '#991b1b',
      badgeClass: 'bg-red-100 text-red-800 border-red-200',
    };
  }
  if (tier === 'medium') {
    return {
      fill: '#ea580c',
      stroke: '#9a3412',
      badgeClass: 'bg-orange-100 text-orange-800 border-orange-200',
    };
  }
  return {
    fill: '#ca8a04',
    stroke: '#854d0e',
    badgeClass: 'bg-amber-100 text-amber-800 border-amber-200',
  };
}
