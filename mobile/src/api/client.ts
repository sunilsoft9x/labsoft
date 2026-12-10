import { ApiError, ProblemDetails } from './types';

/** Tokens issued by /api/auth/mobile/google and rotated by /api/auth/mobile/refresh. */
export interface MobileTokens {
  accessToken: string;
  refreshToken: string;
}

/** Where the tokens live. The app uses expo-secure-store; tests use memory. */
export interface TokenStore {
  load(): Promise<MobileTokens | null>;
  save(tokens: MobileTokens): Promise<void>;
  clear(): Promise<void>;
}

export interface RequestOptions {
  method?: string;
  body?: unknown;
  /** Required on every mutation. Create it when the user starts the action and reuse it on retry. */
  idempotencyKey?: string;
  /** Return the body as bytes (for PDFs) instead of parsing JSON. */
  binary?: boolean;
  signal?: AbortSignal;
}

export interface ApiClientOptions {
  /** Base URL of the mobile path, for example https://labsoft.example.edu/m. No trailing /api. */
  baseUrl: string;
  tokens: TokenStore;
  fetchImpl?: typeof fetch;
  /** Called once when the session is gone (refresh failed or no tokens). The app returns to sign-in. */
  onSignedOut?: () => void;
}

const MUTATING = new Set(['POST', 'PUT', 'PATCH', 'DELETE']);
const SIGN_IN_PATH = '/auth/mobile/google';
const REFRESH_PATH = '/auth/mobile/refresh';

export interface ApiClient {
  request<T>(path: string, options?: RequestOptions): Promise<T>;
  signIn(googleIdToken: string): Promise<void>;
  signOut(): Promise<void>;
  hasSession(): Promise<boolean>;
}

export function normaliseBaseUrl(raw: string | undefined): string {
  const value = (raw ?? '').trim().replace(/\/+$/, '');
  if (!/^https:\/\/[^/\s]+(\/[^\s]*)?$/.test(value) && !/^http:\/\/(localhost|10\.0\.2\.2|127\.0\.0\.1)(:\d+)?(\/[^\s]*)?$/.test(value)) {
    throw new Error(
      'EXPO_PUBLIC_API_BASE must be an https URL such as https://labsoft.example.edu/m (http is allowed only for localhost or the Android emulator host).',
    );
  }
  return value;
}

export async function toApiError(response: Response): Promise<ApiError> {
  let problem: ProblemDetails | undefined;
  const contentType = response.headers.get('content-type') ?? '';
  if (contentType.includes('json')) {
    try {
      problem = (await response.json()) as ProblemDetails;
    } catch {
      problem = undefined;
    }
  }
  const firstValidationError = problem?.errors ? Object.values(problem.errors).flat()[0] : undefined;
  const message =
    problem?.detail ||
    firstValidationError ||
    problem?.title ||
    response.statusText ||
    `Request failed with status ${response.status}`;
  return new ApiError(response.status, message, problem);
}

export function createApiClient(options: ApiClientOptions): ApiClient {
  const baseUrl = normaliseBaseUrl(options.baseUrl);
  const doFetch = options.fetchImpl ?? ((input, init) => fetch(input, init));
  let refreshing: Promise<MobileTokens | null> | null = null;

  const url = (path: string) => `${baseUrl}/api${path}`;

  const signedOut = async () => {
    await options.tokens.clear();
    options.onSignedOut?.();
  };

  const postJson = (path: string, body: unknown) =>
    doFetch(url(path), {
      method: 'POST',
      headers: { Accept: 'application/json', 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    });

  // One refresh at a time: parallel 401s share the same rotation, because the
  // server revokes the whole token family when a refresh token is reused.
  const refresh = (stale: MobileTokens): Promise<MobileTokens | null> => {
    if (!refreshing) {
      refreshing = (async () => {
        try {
          const current = await options.tokens.load();
          if (current && current.accessToken !== stale.accessToken) {
            return current; // another request already refreshed
          }
          const response = await postJson(REFRESH_PATH, { refreshToken: stale.refreshToken });
          if (!response.ok) {
            return null;
          }
          const next = (await response.json()) as MobileTokens;
          await options.tokens.save(next);
          return next;
        } catch {
          return null;
        }
      })().finally(() => {
        refreshing = null;
      });
    }
    return refreshing;
  };

  const send = (path: string, request: RequestOptions, method: string, accessToken: string) => {
    const headers: Record<string, string> = {
      Accept: request.binary ? 'application/pdf, application/json' : 'application/json',
      Authorization: `Bearer ${accessToken}`,
    };
    if (request.idempotencyKey) {
      headers['Idempotency-Key'] = request.idempotencyKey;
    }
    let body: string | undefined;
    if (request.body !== undefined) {
      headers['Content-Type'] = 'application/json';
      body = JSON.stringify(request.body);
    }
    return doFetch(url(path), { method, headers, body, signal: request.signal });
  };

  const read = async <T>(response: Response, binary: boolean): Promise<T> => {
    if (response.status === 204) {
      return undefined as T;
    }
    if (binary) {
      return new Uint8Array(await response.arrayBuffer()) as T;
    }
    const text = await response.text();
    return (text ? JSON.parse(text) : undefined) as T;
  };

  return {
    async request<T>(path: string, request: RequestOptions = {}): Promise<T> {
      const method = (request.method ?? 'GET').toUpperCase();
      if (MUTATING.has(method) && !request.idempotencyKey) {
        throw new Error(`Idempotency-Key is required for ${method} ${path}.`);
      }
      const tokens = await options.tokens.load();
      if (!tokens) {
        await signedOut();
        throw new ApiError(401, 'Please sign in.');
      }

      let response = await send(path, request, method, tokens.accessToken);
      if (response.status === 401) {
        const next = await refresh(tokens);
        if (!next) {
          await signedOut();
          throw new ApiError(401, 'Your session has ended. Please sign in again.');
        }
        response = await send(path, request, method, next.accessToken);
        if (response.status === 401) {
          await signedOut();
          throw new ApiError(401, 'Your session has ended. Please sign in again.');
        }
      }
      if (!response.ok) {
        throw await toApiError(response);
      }
      return read<T>(response, request.binary === true);
    },

    async signIn(googleIdToken: string): Promise<void> {
      const response = await postJson(SIGN_IN_PATH, { idToken: googleIdToken });
      if (!response.ok) {
        throw await toApiError(response);
      }
      await options.tokens.save((await response.json()) as MobileTokens);
    },

    async signOut(): Promise<void> {
      await options.tokens.clear();
    },

    async hasSession(): Promise<boolean> {
      return (await options.tokens.load()) !== null;
    },
  };
}

export function memoryTokenStore(initial: MobileTokens | null = null): TokenStore & { current: MobileTokens | null } {
  const store = {
    current: initial,
    async load() {
      return store.current;
    },
    async save(tokens: MobileTokens) {
      store.current = tokens;
    },
    async clear() {
      store.current = null;
    },
  };
  return store;
}
