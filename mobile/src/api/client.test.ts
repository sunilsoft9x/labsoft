import { createApiClient, memoryTokenStore, normaliseBaseUrl } from './client';
import { ApiError } from './types';

type Call = { url: string; init: RequestInit };

function json(status: number, body: unknown): Response {
  return new Response(body === undefined ? null : JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json' },
  });
}

function setup(responses: Array<(call: Call) => Response>, tokens = memoryTokenStore({ accessToken: 'a1', refreshToken: 'r1' })) {
  const calls: Call[] = [];
  let signedOut = 0;
  const fetchImpl = jest.fn(async (url: RequestInfo | URL, init?: RequestInit) => {
    const call = { url: String(url), init: init ?? {} };
    calls.push(call);
    const next = responses.shift();
    if (!next) throw new Error(`unexpected request ${call.url}`);
    return next(call);
  }) as unknown as typeof fetch;
  const client = createApiClient({ baseUrl: 'https://labsoft.example.edu/m/', tokens, fetchImpl, onSignedOut: () => signedOut++ });
  return { client, calls, tokens, signedOut: () => signedOut };
}

const header = (call: Call, name: string) => (call.init.headers as Record<string, string>)[name];

describe('normaliseBaseUrl', () => {
  it('accepts https and trims the trailing slash', () => {
    expect(normaliseBaseUrl('https://labsoft.example.edu/m/')).toBe('https://labsoft.example.edu/m');
  });
  it('rejects plain http except for local development hosts', () => {
    expect(() => normaliseBaseUrl('http://labsoft.example.edu/m')).toThrow(/https/);
    expect(normaliseBaseUrl('http://10.0.2.2:8081/m')).toBe('http://10.0.2.2:8081/m');
    expect(() => normaliseBaseUrl('')).toThrow();
  });
});

describe('api client', () => {
  it('sends the bearer token to <base>/api<path>', async () => {
    const { client, calls } = setup([() => json(200, { ok: true })]);
    await expect(client.request('/me')).resolves.toEqual({ ok: true });
    expect(calls[0].url).toBe('https://labsoft.example.edu/m/api/me');
    expect(header(calls[0], 'Authorization')).toBe('Bearer a1');
    expect(header(calls[0], 'Cookie')).toBeUndefined();
  });

  it('requires an Idempotency-Key on every mutation and sends it', async () => {
    const { client, calls } = setup([() => json(200, { id: 'x' })]);
    await expect(client.request('/labs/1/issues', { method: 'POST', body: {} })).rejects.toThrow(/Idempotency-Key/);
    await client.request('/labs/1/issues', { method: 'POST', body: { a: 1 }, idempotencyKey: 'k-1' });
    expect(calls).toHaveLength(1);
    expect(header(calls[0], 'Idempotency-Key')).toBe('k-1');
    expect(calls[0].init.body).toBe('{"a":1}');
  });

  it('refreshes once on 401 and retries with the new token and the same Idempotency-Key', async () => {
    const { client, calls, tokens } = setup([
      () => json(401, undefined),
      () => json(200, { accessToken: 'a2', refreshToken: 'r2' }),
      () => json(200, { id: 'issue' }),
    ]);
    await expect(client.request('/labs/1/issues', { method: 'POST', body: {}, idempotencyKey: 'k-7' })).resolves.toEqual({ id: 'issue' });
    expect(calls[1].url).toBe('https://labsoft.example.edu/m/api/auth/mobile/refresh');
    expect(JSON.parse(String(calls[1].init.body))).toEqual({ refreshToken: 'r1' });
    expect(header(calls[2], 'Authorization')).toBe('Bearer a2');
    expect(header(calls[2], 'Idempotency-Key')).toBe('k-7');
    expect(tokens.current).toEqual({ accessToken: 'a2', refreshToken: 'r2' });
  });

  it('returns to sign-in when the refresh is refused', async () => {
    const { client, tokens, signedOut } = setup([() => json(401, undefined), () => json(401, undefined)]);
    await expect(client.request('/me')).rejects.toMatchObject({ status: 401 });
    expect(tokens.current).toBeNull();
    expect(signedOut()).toBe(1);
  });

  it('does not refresh a second time when the retried request is also 401', async () => {
    const { client, calls, signedOut } = setup([
      () => json(401, undefined),
      () => json(200, { accessToken: 'a2', refreshToken: 'r2' }),
      () => json(401, undefined),
    ]);
    await expect(client.request('/me')).rejects.toBeInstanceOf(ApiError);
    expect(calls).toHaveLength(3);
    expect(signedOut()).toBe(1);
  });

  it('shares one refresh between parallel requests (refresh tokens are single use)', async () => {
    let refreshes = 0;
    const responder = (call: Call) => {
      if (call.url.endsWith('/auth/mobile/refresh')) {
        refreshes++;
        return json(200, { accessToken: 'a2', refreshToken: 'r2' });
      }
      return header(call, 'Authorization') === 'Bearer a2' ? json(200, { ok: 1 }) : json(401, undefined);
    };
    const { client } = setup(Array.from({ length: 6 }, () => responder));
    await Promise.all([client.request('/me'), client.request('/units')]);
    expect(refreshes).toBe(1);
  });

  it('signs out without calling the server when there are no tokens', async () => {
    const { client, calls, signedOut } = setup([], memoryTokenStore(null));
    await expect(client.request('/me')).rejects.toMatchObject({ status: 401 });
    expect(calls).toHaveLength(0);
    expect(signedOut()).toBe(1);
  });

  it('maps problem details to ApiError messages', async () => {
    const { client } = setup([() => json(409, { title: 'limit_exceeded', detail: 'Limit is 2 per student.' })]);
    await expect(client.request('/labs/1/issues', { method: 'POST', idempotencyKey: 'k' })).rejects.toMatchObject({
      status: 409,
      message: 'Limit is 2 per student.',
    });
  });

  it('signIn posts the Google ID token and stores both tokens', async () => {
    const { client, calls, tokens } = setup([() => json(200, { accessToken: 'n1', refreshToken: 'nr1' })], memoryTokenStore(null));
    await client.signIn('google-id-token');
    expect(calls[0].url).toBe('https://labsoft.example.edu/m/api/auth/mobile/google');
    expect(JSON.parse(String(calls[0].init.body))).toEqual({ idToken: 'google-id-token' });
    expect(tokens.current).toEqual({ accessToken: 'n1', refreshToken: 'nr1' });
  });

  it('returns PDF bytes for binary requests', async () => {
    const { client } = setup([() => new Response(new Uint8Array([37, 80, 68, 70]), { status: 200, headers: { 'content-type': 'application/pdf' } })]);
    const bytes = await client.request<Uint8Array>('/labels', { method: 'POST', body: {}, idempotencyKey: 'k', binary: true });
    expect(Array.from(bytes)).toEqual([37, 80, 68, 70]);
  });
});
