import { AntiforgeryResponse, ApiError, ProblemDetails } from './types';

const API_BASE = '/api';
const MUTATING_METHODS = new Set(['POST', 'PUT', 'PATCH', 'DELETE']);

let cachedCsrfToken: string | null = null;
let pendingCsrfFetch: Promise<string> | null = null;
let unauthorizedHandler: (() => void) | null = null;

export interface ApiRequestOptions extends Omit<RequestInit, 'body' | 'method'> {
  method?: string;
  body?: unknown;
  idempotencyKey?: string;
  ignoreUnauthorized?: boolean;
}

export function setUnauthorizedHandler(handler: (() => void) | null): void {
  unauthorizedHandler = handler;
}

export function clearCsrfToken(): void {
  cachedCsrfToken = null;
  pendingCsrfFetch = null;
}

export function createIdempotencyKey(): string {
  return crypto.randomUUID();
}

export async function getCsrfToken(): Promise<string> {
  if (cachedCsrfToken) {
    return cachedCsrfToken;
  }
  if (pendingCsrfFetch) {
    return pendingCsrfFetch;
  }

  pendingCsrfFetch = (async () => {
    const response = await fetch(`${API_BASE}/antiforgery`, {
      method: 'GET',
      credentials: 'include',
      headers: {
        Accept: 'application/json',
      },
    });
    if (!response.ok) {
      throw await toApiError(response);
    }
    const data = (await response.json()) as AntiforgeryResponse;
    if (!data.requestToken) {
      throw new ApiError(500, 'Antiforgery token missing from server response.');
    }
    cachedCsrfToken = data.requestToken;
    return data.requestToken;
  })();

  try {
    return await pendingCsrfFetch;
  } finally {
    pendingCsrfFetch = null;
  }
}

async function toApiError(response: Response): Promise<ApiError> {
  let problem: ProblemDetails | undefined;
  const contentType = response.headers.get('content-type') ?? '';
  if (contentType.includes('application/json') || contentType.includes('application/problem+json')) {
    try {
      problem = (await response.json()) as ProblemDetails;
    } catch {
      problem = undefined;
    }
  }

  const firstValidationError = problem?.errors
    ? Object.values(problem.errors).flat()[0]
    : undefined;
  const message =
    problem?.detail ||
    firstValidationError ||
    problem?.title ||
    response.statusText ||
    `Request failed with status ${response.status}`;

  return new ApiError(response.status, message, problem);
}

export async function apiRequest<T>(path: string, options: ApiRequestOptions = {}): Promise<T> {
  const method = (options.method ?? 'GET').toUpperCase();
  const isMutating = MUTATING_METHODS.has(method);
  const idempotencyKey = isMutating ? (options.idempotencyKey ?? createIdempotencyKey()) : undefined;

  const execute = async (forceRefreshCsrf: boolean): Promise<Response> => {
    const headers = new Headers(options.headers);
    if (!headers.has('Accept')) {
      headers.set('Accept', 'application/json');
    }

    if (isMutating) {
      if (forceRefreshCsrf) {
        clearCsrfToken();
      }
      const csrfToken = await getCsrfToken();
      headers.set('X-CSRF-TOKEN', csrfToken);
      headers.set('Idempotency-Key', idempotencyKey!);
    }

    let requestBody: BodyInit | undefined;
    if (options.body !== undefined) {
      if (options.body instanceof FormData || typeof options.body === 'string') {
        requestBody = options.body;
      } else {
        if (!headers.has('Content-Type')) {
          headers.set('Content-Type', 'application/json');
        }
        requestBody = JSON.stringify(options.body);
      }
    }

    return fetch(`${API_BASE}${path}`, {
      ...options,
      method,
      credentials: 'include',
      headers,
      body: requestBody,
    });
  };

  let response = await execute(false);

  // If the session principal changed in another tab, refresh CSRF once and retry with the same Idempotency-Key.
  if (isMutating && response.status === 400) {
    const clone = response.clone();
    const err = await toApiError(clone);
    if (err.problem?.title?.toLowerCase().includes('antiforgery')) {
      response = await execute(true);
    }
  }

  if (response.status === 401 && !options.ignoreUnauthorized) {
    clearCsrfToken();
    unauthorizedHandler?.();
  }

  if (!response.ok) {
    throw await toApiError(response);
  }

  if (response.status === 204 || response.headers.get('content-length') === '0') {
    return undefined as T;
  }

  const contentType = response.headers.get('content-type') ?? '';
  if (contentType.includes('application/json')) {
    return (await response.json()) as T;
  }

  return undefined as T;
}

export type ExportDownloadResult =
  | { kind: 'status'; id: string; status: string }
  | { kind: 'file'; blob: Blob; filename: string };

export async function fetchExportJobResult(jobId: string): Promise<ExportDownloadResult> {
  const response = await fetch(`${API_BASE}/exports/${encodeURIComponent(jobId)}`, {
    method: 'GET',
    credentials: 'include',
  });

  if (response.status === 401) {
    clearCsrfToken();
    unauthorizedHandler?.();
  }

  if (!response.ok) {
    throw await toApiError(response);
  }

  const contentType = response.headers.get('content-type') ?? '';
  if (contentType.includes('application/json')) {
    const data = (await response.json()) as { id: string; status: string };
    return { kind: 'status', id: data.id, status: data.status };
  }

  const disposition = response.headers.get('content-disposition') ?? '';
  const match = /filename="?([^";]+)"?/i.exec(disposition);
  const filename = match?.[1] ?? `report-${jobId}`;
  const blob = await response.blob();
  return { kind: 'file', blob, filename };
}
