import { http, HttpResponse } from 'msw';
import { server } from '@test/setup';
import { httpRequest, onForbidden, onUnauthorized, setSessionRefresher, TRACEPARENT_HEADER } from './httpClient';
import { ApiError, errorCodeMessage, ErrorCodes, fieldErrorsFor, NetworkError } from './problemDetails';

// A token store per test file, with no expiry logic in the way.
interface StoredToken {
  accessToken: string;
  expiresAt: number;
}
let stored: StoredToken | null = null;
vi.mock('@shared/auth/tokenStorage', () => ({
  tokenStorage: {
    get: vi.fn(() => Promise.resolve(stored && stored.expiresAt - 30_000 > Date.now() ? stored : null)),
    save: vi.fn((token: StoredToken) => {
      stored = token;
      return Promise.resolve();
    }),
    clear: vi.fn(() => {
      stored = null;
      return Promise.resolve();
    }),
  },
}));

const valid = (accessToken: string): StoredToken => ({ accessToken, expiresAt: Date.now() + 15 * 60_000 });

/** A refresher like app/auth's: counts calls, then saves `next` (or ends the session when null). */
function installRefresher(next: string | null) {
  const calls = { count: 0 };
  const unregister = setSessionRefresher(async () => {
    calls.count += 1;
    await new Promise((resolve) => setTimeout(resolve, 10));
    if (!next) return false;
    stored = valid(next);
    return true;
  });
  return { calls, unregister };
}

/** A refresher that fails for a passing reason (Web.Bff answered 503) until `recover()` is called. */
function installUnavailableRefresher() {
  const calls = { count: 0 };
  let available = false;
  const unregister = setSessionRefresher(async () => {
    calls.count += 1;
    await new Promise((resolve) => setTimeout(resolve, 10));
    if (!available) throw new ApiError(503, { status: 503, title: 'Sign-in service unavailable' }, null);
    stored = valid('good');
    return true;
  });
  return {
    calls,
    unregister,
    recover: () => {
      available = true;
    },
  };
}

/** Answers 200 only with `Bearer good`. */
function protectedPing() {
  const seen: Array<string | null> = [];
  server.use(
    http.get('/api/ping', ({ request }) => {
      const authorization = request.headers.get('Authorization');
      seen.push(authorization);
      return authorization === 'Bearer good'
        ? HttpResponse.json({ ok: true })
        : HttpResponse.json({ title: 'Unauthorized', status: 401 }, { status: 401 });
    }),
  );
  return seen;
}

describe('httpClient', () => {
  it('prefixes the API base URL and starts a W3C trace on every call', async () => {
    const seen: Array<string | null> = [];
    server.use(
      http.get('/api/ping', ({ request }) => {
        seen.push(request.headers.get(TRACEPARENT_HEADER));
        return HttpResponse.json({ ok: true });
      }),
    );

    await expect(httpRequest('/ping')).resolves.toEqual({ ok: true });
    await httpRequest('/ping');

    expect(seen[0]).toMatch(/^00-[0-9a-f]{32}-[0-9a-f]{16}-01$/);
    expect(seen[0]).not.toMatch(/^00-0{32}-/);
    // A new trace per call.
    expect(seen[1]!.split('-')[1]).not.toBe(seen[0]!.split('-')[1]);
  });

  it('sends no X-Correlation-Id any more', async () => {
    let headers: Headers | null = null;
    server.use(
      http.get('/api/ping', ({ request }) => {
        headers = request.headers;
        return HttpResponse.json({ ok: true });
      }),
    );

    await httpRequest('/ping');
    expect(headers!.has('X-Correlation-Id')).toBe(false);
  });

  it('gives a 5xx ApiError the server error id and trace id', async () => {
    server.use(
      http.get('/api/ping', () =>
        HttpResponse.json(
          { title: 'An unexpected error occurred.', status: 500, errorId: '7K3Q-9XMA', traceId: '4bf92f3577b34da6a3ce929d0e0e4736' },
          { status: 500, headers: { 'Content-Type': 'application/problem+json' } },
        ),
      ),
    );

    const error = (await httpRequest('/ping').catch((e: unknown) => e)) as ApiError;
    expect(error).toBeInstanceOf(ApiError);
    expect(error.isServerError).toBe(true);
    expect(error.errorId).toBe('7K3Q-9XMA');
    expect(error.traceId).toBe('4bf92f3577b34da6a3ce929d0e0e4736');
  });

  it('keeps the trace id it sent when the answer has none, and 4xx are not server errors', async () => {
    let sent: string | null = null;
    server.use(
      http.get('/api/ping', ({ request }) => {
        sent = request.headers.get(TRACEPARENT_HEADER);
        return new HttpResponse('Bad Gateway', { status: 502 });
      }),
      http.get('/api/missing', () => HttpResponse.json({ title: 'Not found', status: 404 }, { status: 404 })),
    );

    const error = (await httpRequest('/ping').catch((e: unknown) => e)) as ApiError;
    expect(error.traceId).toBe(sent!.split('-')[1]);
    expect(error.errorId).toBeNull();
    expect(error.isServerError).toBe(true);
    const notFound = (await httpRequest('/missing').catch((e: unknown) => e)) as ApiError;
    expect(notFound.isServerError).toBe(false);
    expect(notFound.errorId).toBeNull();
  });

  it('keeps the trace id it sent on a network error', async () => {
    let sent: string | null = null;
    server.use(
      http.get('/api/ping', ({ request }) => {
        sent = request.headers.get(TRACEPARENT_HEADER);
        return HttpResponse.error();
      }),
    );

    const error = (await httpRequest('/ping').catch((e: unknown) => e)) as NetworkError;
    expect(error).toBeInstanceOf(NetworkError);
    expect(error.traceId).toBe(sent!.split('-')[1]);
  });

  it('tells the forbidden listeners about a 403 (the user permissions may have changed)', async () => {
    stored = valid('good');
    server.use(http.get('/api/ping', () => HttpResponse.json({ title: 'Forbidden', status: 403 }, { status: 403 })));
    const listener = vi.fn();
    const unsubscribe = onForbidden(listener);

    await expect(httpRequest('/ping')).rejects.toMatchObject({ status: 403 });
    unsubscribe();
    await expect(httpRequest('/ping')).rejects.toBeInstanceOf(ApiError);

    expect(listener).toHaveBeenCalledTimes(1);
  });

  it('turns RFC 9457 responses into ApiError with their details', async () => {
    server.use(
      http.post('/api/things', () =>
        HttpResponse.json(
          { title: 'Bad Request', status: 400, details: [{ code: ErrorCodes.Sales.Customer.Name.Required, field: 'Name' }] },
          { status: 400, headers: { 'Content-Type': 'application/problem+json' } },
        ),
      ),
    );

    const error = await httpRequest('/things', { method: 'POST', body: '{}' }).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).status).toBe(400);
    expect((error as ApiError).details).toEqual([{ code: ErrorCodes.Sales.Customer.Name.Required, field: 'Name' }]);
    expect(fieldErrorsFor(error)).toEqual({ name: errorCodeMessage(ErrorCodes.Sales.Customer.Name.Required) });
  });

  describe('silent refresh', () => {
    let refresher: ReturnType<typeof installRefresher> | null = null;

    afterEach(() => {
      refresher?.unregister();
      refresher = null;
      stored = null;
    });

    it('refreshes once on the first 401 and retries the request with the new token', async () => {
      stored = valid('revoked');
      refresher = installRefresher('good');
      const seen = protectedPing();

      await expect(httpRequest('/ping')).resolves.toEqual({ ok: true });
      expect(seen).toEqual(['Bearer revoked', 'Bearer good']);
      expect(refresher.calls.count).toBe(1);
    });

    it('retries after the refresh in the same trace with a new span', async () => {
      stored = valid('revoked');
      refresher = installRefresher('good');
      const traces: string[] = [];
      server.use(
        http.get('/api/ping', ({ request }) => {
          traces.push(request.headers.get(TRACEPARENT_HEADER) ?? '');
          return request.headers.get('Authorization') === 'Bearer good'
            ? HttpResponse.json({ ok: true })
            : HttpResponse.json({ title: 'Unauthorized', status: 401 }, { status: 401 });
        }),
      );

      await expect(httpRequest('/ping')).resolves.toEqual({ ok: true });
      expect(traces).toHaveLength(2);
      const [first, retry] = traces.map((value) => value.split('-'));
      expect(retry![1]).toBe(first![1]);
      expect(retry![2]).not.toBe(first![2]);
    });

    it('refreshes before sending when the stored token is about to expire', async () => {
      stored = { accessToken: 'old', expiresAt: Date.now() + 10_000 };
      refresher = installRefresher('good');
      const seen = protectedPing();

      await expect(httpRequest('/ping')).resolves.toEqual({ ok: true });
      expect(seen).toEqual(['Bearer good']);
    });

    it('runs a single refresh for parallel requests', async () => {
      refresher = installRefresher('good');
      protectedPing();

      await Promise.all([httpRequest('/ping'), httpRequest('/ping'), httpRequest('/ping')]);
      expect(refresher.calls.count).toBe(1);
    });

    it('signs out (one retry only) when the session cannot be refreshed', async () => {
      stored = valid('revoked');
      refresher = installRefresher(null);
      const seen = protectedPing();
      const signedOut = vi.fn();
      const unsubscribe = onUnauthorized(signedOut);

      const error = await httpRequest('/ping').catch((e: unknown) => e);
      unsubscribe();
      expect((error as ApiError).status).toBe(401);
      expect(seen).toEqual(['Bearer revoked']);
      expect(signedOut).toHaveBeenCalledTimes(1);
      expect(stored).toBeNull();
    });

    it('keeps the session when the refresh after a 401 is temporarily unavailable (503), and recovers', async () => {
      stored = valid('revoked');
      const unavailable = installUnavailableRefresher();
      const seen = protectedPing();
      const signedOut = vi.fn();
      const unsubscribe = onUnauthorized(signedOut);

      const error = await httpRequest('/ping').catch((e: unknown) => e);
      expect(error).toBeInstanceOf(ApiError);
      expect((error as ApiError).status).toBe(503);
      expect(signedOut).not.toHaveBeenCalled();

      // The next attempt (React Query retries 5xx) refreshes again and goes through.
      unavailable.recover();
      await expect(httpRequest('/ping')).resolves.toEqual({ ok: true });
      unsubscribe();
      unavailable.unregister();
      expect(seen).toEqual(['Bearer revoked', 'Bearer good']);
      expect(signedOut).not.toHaveBeenCalled();
      expect(unavailable.calls.count).toBe(2);
    });

    it('fails the call with the 503 (no request without a token) when the token expired and the refresh is unavailable', async () => {
      stored = { accessToken: 'old', expiresAt: Date.now() + 10_000 };
      const unavailable = installUnavailableRefresher();
      const seen = protectedPing();
      const signedOut = vi.fn();
      const unsubscribe = onUnauthorized(signedOut);

      const errors = await Promise.all([httpRequest('/ping'), httpRequest('/ping')].map((call) => call.catch((e: unknown) => e)));
      unsubscribe();
      unavailable.unregister();
      expect(errors.map((e) => (e as ApiError).status)).toEqual([503, 503]);
      expect(unavailable.calls.count).toBe(1); // still a single refresh for parallel calls
      expect(seen).toEqual([]);
      expect(signedOut).not.toHaveBeenCalled();
    });
  });
});
