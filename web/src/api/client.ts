import type {
  AuthResponseDto,
  DefectDetailDto,
  DefectSummaryDto,
  ProblemDetailsDto,
  RailLineDto,
  SystemDiagnosticsDto,
  TrainStateDto,
  UserProfileDto,
} from '../types/monitoring';

export class ApiError extends Error {
  public readonly status: number;
  public readonly problem?: ProblemDetailsDto;

  constructor(message: string, status: number, problem?: ProblemDetailsDto) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.problem = problem;
  }
}

async function parseError(response: Response): Promise<ApiError> {
  try {
    const body = (await response.json()) as ProblemDetailsDto;
    const validationMsg = body.errors
      ? Object.values(body.errors).flat().join(' ')
      : undefined;
    const message = validationMsg || body.detail || body.title || `HTTP ${response.status}`;
    return new ApiError(message, response.status, body);
  } catch {
    return new ApiError(`HTTP ${response.status}`, response.status);
  }
}

async function requestJson<T>(
  url: string,
  init?: RequestInit,
  accessToken?: string | null,
): Promise<T> {
  const headers = new Headers(init?.headers);
  if (!headers.has('Content-Type') && init?.body) {
    headers.set('Content-Type', 'application/json');
  }
  if (accessToken) {
    headers.set('Authorization', `Bearer ${accessToken}`);
  }

  const response = await fetch(url, { ...init, headers });
  if (!response.ok) {
    throw await parseError(response);
  }
  return (await response.json()) as T;
}

export const api = {
  getLine: (accessToken?: string | null) =>
    requestJson<RailLineDto>('/api/line', undefined, accessToken),

  getTrain: async (accessToken?: string | null): Promise<TrainStateDto | null> => {
    try {
      return await requestJson<TrainStateDto>('/api/train', undefined, accessToken);
    } catch (err) {
      if (err instanceof ApiError && err.status === 404) {
        return null;
      }
      throw err;
    }
  },

  getDefects: (accessToken?: string | null) =>
    requestJson<DefectSummaryDto[]>('/api/defects', undefined, accessToken),

  getDefectDetail: (id: string, accessToken?: string | null) =>
    requestJson<DefectDetailDto>(`/api/defects/${encodeURIComponent(id)}`, undefined, accessToken),

  getDiagnostics: (accessToken?: string | null) =>
    requestJson<SystemDiagnosticsDto>('/api/diagnostics', undefined, accessToken),

  register: (email: string, displayName: string, password: string) =>
    requestJson<AuthResponseDto>('/api/auth/register', {
      method: 'POST',
      body: JSON.stringify({ email, displayName, password }),
    }),

  login: (email: string, password: string) =>
    requestJson<AuthResponseDto>('/api/auth/login', {
      method: 'POST',
      body: JSON.stringify({ email, password }),
    }),

  refresh: (refreshToken: string) =>
    requestJson<AuthResponseDto>('/api/auth/refresh', {
      method: 'POST',
      body: JSON.stringify({ refreshToken }),
    }),

  logout: async (refreshToken: string): Promise<void> => {
    const response = await fetch('/api/auth/logout', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ refreshToken }),
    });
    if (!response.ok && response.status !== 204) {
      throw await parseError(response);
    }
  },

  me: (accessToken: string) =>
    requestJson<UserProfileDto>('/api/auth/me', undefined, accessToken),
};
