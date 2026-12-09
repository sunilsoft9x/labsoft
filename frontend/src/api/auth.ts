import { apiRequest, clearCsrfToken } from './client';
import { ApiError, MeResponse } from './types';

export async function fetchMe(): Promise<MeResponse | null> {
  try {
    return await apiRequest<MeResponse>('/me', {
      method: 'GET',
      ignoreUnauthorized: true,
    });
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) {
      return null;
    }
    throw error;
  }
}

export async function signInWithGoogle(idToken: string, idempotencyKey?: string): Promise<MeResponse> {
  const me = await apiRequest<MeResponse>('/auth/google', {
    method: 'POST',
    body: { idToken },
    idempotencyKey,
    ignoreUnauthorized: true,
  });
  // Session principal changed from anonymous to authenticated; clear pre-login CSRF token.
  clearCsrfToken();
  return me;
}

export async function logout(idempotencyKey?: string): Promise<void> {
  try {
    await apiRequest<void>('/auth/logout', {
      method: 'POST',
      idempotencyKey,
      ignoreUnauthorized: true,
    });
  } finally {
    clearCsrfToken();
  }
}
