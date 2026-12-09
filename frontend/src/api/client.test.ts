import { beforeEach, describe, expect, it, vi } from 'vitest';
import { apiRequest, clearCsrfToken, createIdempotencyKey, setUnauthorizedHandler } from './client';
import { logout, signInWithGoogle } from './auth';
import { ApiError } from './types';

function jsonResponse(body: unknown, status = 200, contentType = 'application/json') {
  return new Response(body === undefined ? null : JSON.stringify(body), {
    status,
    headers: body === undefined ? {} : { 'Content-Type': contentType },
  });
}

describe('apiRequest and auth client', () => {
  beforeEach(() => {
    clearCsrfToken();
    setUnauthorizedHandler(null);
    localStorage.clear();
    sessionStorage.clear();
    vi.restoreAllMocks();
  });

  it('sends credentials: include on GET without CSRF or Idempotency-Key', async () => {
    const fetchMock = vi.fn().mockResolvedValueOnce(jsonResponse({ id: '1', kind: 'staff' }));
    vi.stubGlobal('fetch', fetchMock);

    await apiRequest('/me');

    expect(fetchMock).toHaveBeenCalledTimes(1);
    const [url, init] = fetchMock.mock.calls[0] as [string, RequestInit];
    expect(url).toBe('/api/me');
    expect(init.credentials).toBe('include');
    const headers = new Headers(init.headers);
    expect(headers.has('X-CSRF-TOKEN')).toBe(false);
    expect(headers.has('Idempotency-Key')).toBe(false);
  });

  it('fetches CSRF token and sends X-CSRF-TOKEN and Idempotency-Key on mutations', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse({ requestToken: 'csrf-123' }))
      .mockResolvedValueOnce(jsonResponse({ ok: true }, 201))
      .mockResolvedValueOnce(jsonResponse({ ok: true }, 200));
    vi.stubGlobal('fetch', fetchMock);

    const retryKey = createIdempotencyKey();
    await apiRequest('/labs/lab-1/issues', {
      method: 'POST',
      body: { line: 'a' },
      idempotencyKey: retryKey,
    });
    await apiRequest('/labs/lab-1/issues', {
      method: 'PATCH',
      body: { line: 'b' },
    });

    expect(fetchMock).toHaveBeenCalledTimes(3);
    expect(fetchMock.mock.calls[0][0]).toBe('/api/antiforgery');

    const postHeaders = new Headers((fetchMock.mock.calls[1][1] as RequestInit).headers);
    expect(postHeaders.get('X-CSRF-TOKEN')).toBe('csrf-123');
    expect(postHeaders.get('Idempotency-Key')).toBe(retryKey);

    const patchHeaders = new Headers((fetchMock.mock.calls[2][1] as RequestInit).headers);
    expect(patchHeaders.get('X-CSRF-TOKEN')).toBe('csrf-123');
    expect(patchHeaders.get('Idempotency-Key')).toBeTruthy();
    expect(patchHeaders.get('Idempotency-Key')).not.toBe(retryKey);
  });

  it('reuses the same Idempotency-Key when retrying the same action', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse({ requestToken: 'csrf-1' }))
      .mockResolvedValueOnce(jsonResponse({ title: 'Invalid antiforgery token.' }, 400, 'application/problem+json'))
      .mockResolvedValueOnce(jsonResponse({ requestToken: 'csrf-2' }))
      .mockResolvedValueOnce(jsonResponse({ ok: true }, 200));
    vi.stubGlobal('fetch', fetchMock);

    const actionKey = createIdempotencyKey();
    await apiRequest('/auth/logout', { method: 'POST', idempotencyKey: actionKey });

    const firstMutationHeaders = new Headers((fetchMock.mock.calls[1][1] as RequestInit).headers);
    const retryMutationHeaders = new Headers((fetchMock.mock.calls[3][1] as RequestInit).headers);
    expect(firstMutationHeaders.get('Idempotency-Key')).toBe(actionKey);
    expect(retryMutationHeaders.get('Idempotency-Key')).toBe(actionKey);
    expect(retryMutationHeaders.get('X-CSRF-TOKEN')).toBe('csrf-2');
  });

  it('clears CSRF cache after signInWithGoogle and logout and never stores tokens in Web Storage', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse({ requestToken: 'anon-csrf' }))
      .mockResolvedValueOnce(jsonResponse({ id: 'u1', kind: 'staff', email: 'a@chitkara.edu.in', name: 'A', isSuperAdmin: true, labs: [] }))
      .mockResolvedValueOnce(jsonResponse({ requestToken: 'authed-csrf' }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }));
    vi.stubGlobal('fetch', fetchMock);

    await signInWithGoogle('google-jwt-secret');
    await logout();

    const logoutHeaders = new Headers((fetchMock.mock.calls[3][1] as RequestInit).headers);
    expect(logoutHeaders.get('X-CSRF-TOKEN')).toBe('authed-csrf');
    expect(localStorage.length).toBe(0);
    expect(sessionStorage.length).toBe(0);
  });

  it('invokes unauthorized handler on 401 and parses ProblemDetails errors', async () => {
    const onUnauthorized = vi.fn();
    setUnauthorizedHandler(onUnauthorized);

    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse({ title: 'Unauthorized' }, 401, 'application/problem+json'))
      .mockResolvedValueOnce(
        jsonResponse(
          { title: 'Not registered in LabSoft. Contact your lab.', status: 403 },
          403,
          'application/problem+json',
        ),
      );
    vi.stubGlobal('fetch', fetchMock);

    await expect(apiRequest('/me')).rejects.toMatchObject({ status: 401 });
    expect(onUnauthorized).toHaveBeenCalledTimes(1);

    try {
      await apiRequest('/me');
    } catch (err) {
      expect(err).toBeInstanceOf(ApiError);
      expect((err as ApiError).status).toBe(403);
      expect((err as ApiError).message).toContain('Not registered in LabSoft');
    }
  });
});
